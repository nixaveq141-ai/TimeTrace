using TimeTrace.Core;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class TodayOverviewTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"TimeTrace-p19-{Guid.NewGuid():N}.db");
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
    private static readonly DateOnly Date = new(2026, 12, 8);
    private static readonly DateTimeOffset Midnight = TimelineStatistics.GetDayRange(Date, Zone).Start;

    [Fact]
    public void OverviewUsesLocalMidnightAndDoesNotIncludeFutureActivityOrCoverage()
    {
        var history = new SqliteHistory(path);
        Assert.True(history.TryAddManualActivity("work", Changes(-5, 5, ActivityCategories.Work)));
        Assert.True(history.TryAddManualActivity("review", Changes(10, 40, ActivityCategories.Unclassified)));
        Assert.True(history.TryAddManualActivity("future", Changes(50, 55, ActivityCategories.Life)));

        var overview = history.GetTodayOverview(Midnight.AddMinutes(30), Zone);
        Assert.Equal(Date, overview.Timeline.Date);
        Assert.Equal(2, overview.ActivityCount);
        Assert.Equal(1, overview.NeedsReviewCount);
        Assert.Equal(TimeSpan.FromMinutes(5), overview.Timeline.ByCategory[ActivityCategories.Work]);
        Assert.Equal(TimeSpan.FromMinutes(20), overview.Timeline.ByStatus[ActivityStatuses.NeedsReview]);
        Assert.Equal(TimeSpan.FromMinutes(5), overview.Timeline.ByStatus[ActivityStatuses.Unobserved]);
        Assert.False(overview.Timeline.ByCategory.ContainsKey(ActivityCategories.Life));
        Assert.Equal(Midnight.AddMinutes(30), overview.Timeline.Slices[^1].End);
    }

    [Fact]
    public void ReviewCountsDistinctRecordsAcrossClippedAndSplitCoverageAndUpdatesAfterWrites()
    {
        var history = new SqliteHistory(path);
        Assert.True(history.TryAddManualActivity("review", Changes(2, 12, ActivityCategories.Unclassified)));
        Assert.True(history.TryAddManualActivity("work", Changes(4, 7, ActivityCategories.Work)));
        Assert.True(history.TryReviseActivity("work", 1, Changes(4, 7, ActivityCategories.Work)));
        var now = Midnight.AddMinutes(20);

        var before = history.GetTodayOverview(now, Zone);
        Assert.Equal(2, before.ActivityCount);
        Assert.Equal(1, before.NeedsReviewCount);
        Assert.Equal(2, before.Timeline.Slices.Count(slice => slice.Status == ActivityStatuses.NeedsReview));

        Assert.True(history.TryReviseActivity("review", 1, Changes(2, 12, ActivityCategories.Other)));
        var edited = history.GetTodayOverview(now, Zone);
        Assert.Equal(0, edited.NeedsReviewCount);
        Assert.Equal(TimeSpan.FromMinutes(10), edited.Timeline.ByCategory[ActivityCategories.Other]);
        Assert.Single(history.QueryActivities(category: ActivityCategories.Other));

        Assert.True(history.TryDeleteActivity("review", 2));
        Assert.Equal(1, history.GetTodayOverview(now, Zone).ActivityCount);
    }

    [Fact]
    public void OverviewCountsOneActivityFromMultipleCaptureSourcesIncludingAnUnlinkedPoint()
    {
        var history = new SqliteHistory(path);
        var source = new CaptureEvent("a", Midnight.AddMinutes(3), Zone.Id,
            CaptureEventTypes.Sample, ActivityOrigins.Screenshot, ScreenId: "first");
        var point = new ActivityRecognition(ActivityCategories.Unclassified, [], "等待确认", "任务用途不明", true);
        Assert.True(history.TryAddRecognition("batch", [new(source, point), new(source with { Id = "b", ScreenId = "second" }, point)]));
        var overview = history.GetTodayOverview(Midnight.AddMinutes(4), Zone);
        Assert.Equal(1, overview.ActivityCount);
        Assert.Equal(1, overview.NeedsReviewCount);
        Assert.Empty(overview.Timeline.ByCategory);
        Assert.Equal(TimeSpan.FromMinutes(4), overview.Timeline.ByStatus[ActivityStatuses.Unobserved]);
    }

    private static ActivityChanges Changes(int start, int end, string category) =>
        new(Midnight.AddMinutes(start), Midnight.AddMinutes(end), Zone.Id, category, "测试活动", []);

    public void Dispose() => File.Delete(path);
}
