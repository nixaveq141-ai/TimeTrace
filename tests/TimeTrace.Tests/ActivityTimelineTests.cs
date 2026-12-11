using TimeTrace.Core;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class ActivityTimelineTests : IDisposable
{
    private static readonly DateOnly Date = new(2026, 12, 8);
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);
    private readonly string path = Path.Combine(Path.GetTempPath(), $"TimeTrace-p18-{Guid.NewGuid():N}.db");
    private static readonly ActivityTag Coding = BuiltInActivityTags.All.Single(tag => tag.Id == "coding");
    private static readonly ActivityTag Practice = BuiltInActivityTags.All.Single(tag => tag.Id == "practice");

    [Fact]
    public void RevisionsRetainSourceEvidenceAndReportReferencesAndRejectStaleWrites()
    {
        var store = new SqliteHistory(path);
        var input = Source("source", 5);
        Assert.True(store.TryAddRecognition("capture", [new(input, Work())]));
        Assert.False(store.TryReviseActivity("capture", 1, Changes(8, 8, ActivityCategories.Study, "移到另一个时刻")));
        var report = new ReportRecord("report", Start, Start.AddHours(1), "UTC", "{}", "daily/1", "旧报告", "Completed");
        Assert.True(store.TryAddReport(report, ["capture"]));
        var edit = Changes(4, 24, ActivityCategories.Study, "修订后的课程练习", Practice);
        Assert.True(store.TryReviseActivity("capture", 1, edit));
        Assert.False(store.TryReviseActivity("capture", 1, edit with { Summary = "旧版本" }));
        Assert.False(store.TryDeleteActivity("capture", 1));
        Assert.False(store.TryAddRecognition("capture", [new(input, Work())]));

        var reopened = new SqliteHistory(path);
        var current = reopened.GetActivity("capture")!;
        Assert.Equal(2, current.Revision);
        Assert.True(current.IsUserRevised);
        Assert.Equal(edit.Summary, current.Summary);
        Assert.Equal(edit.Start, current.Start);
        Assert.Equal(edit.End, current.End);
        Assert.Equal(Practice, Assert.Single(current.Tags));
        Assert.Equal(Work().Evidence, current.Evidence);
        Assert.Equal(ActivityOrigins.Screenshot, current.Origin);
        Assert.Equal("capture", reopened.GetCaptureEvent(input.Id)!.ActivityId);
        Assert.Equal(new ReportSource("capture", "capture", 1) { CurrentRevision = 2, CurrentSummary = edit.Summary },
            Assert.Single(reopened.GetReport("report")!.Sources));
        Assert.Equal(TimeSpan.FromMinutes(20), reopened.GetTimelineDay(Date, TimeZoneInfo.Utc).ByCategory[ActivityCategories.Study]);
    }

    [Fact]
    public void DeletingAnAnchorLeavesUnknownCoverageAndCannotBeUndoneByAnAutomaticRetry()
    {
        var store = new SqliteHistory(path);
        store.SaveTimelineObservations([new("observation", Start, Start.AddMinutes(10), "UTC", ActivityStatuses.Unknown, "editor")]);
        var first = Source("first", 1) with { ObservationId = "observation" };
        var next = Source("next", 4) with { ObservationId = "observation" };
        Assert.True(store.TryAddRecognition("first", [new(first, Work())]));
        Assert.True(store.TryAddRecognition("next", [new(next, Work())]));
        Assert.Equal(TimeSpan.FromMinutes(9), store.GetTimelineDay(Date, TimeZoneInfo.Utc).ByCategory[ActivityCategories.Work]);
        Assert.True(store.TryAddReport(new("report", Start, Start.AddMinutes(10), "UTC", "{}", "t/1", "旧内容", "Completed"), ["next"]));

        Assert.True(store.TryDeleteActivity("next", 1));
        Assert.False(store.TryDeleteActivity("next", 1));
        Assert.False(store.TryAddRecognition("next", [new(next, Work())]));
        Assert.False(store.TryAddManualActivity("next", Changes(2, 3, ActivityCategories.Work, "再次写入")));
        Assert.Null(store.GetCaptureEvent("next")!.ActivityId);
        Assert.Equal(new ReportSource("next", null, 1), Assert.Single(store.GetReport("report")!.Sources));
        var day = store.GetTimelineDay(Date, TimeZoneInfo.Utc);
        Assert.Equal(TimeSpan.FromMinutes(3), day.ByCategory[ActivityCategories.Work]);
        Assert.Contains(day.Slices, slice => slice.Status == ActivityStatuses.Unknown && slice.Start == Start.AddMinutes(4));
    }

    [Fact]
    public void FiltersFindMixedActivitiesIncludingUnlinkedPointsAndExcludeTheNextMidnight()
    {
        var store = new SqliteHistory(path);
        Assert.True(store.TryAddRecognition("work", [new(Source("work", 5), Work())]));
        Assert.True(store.TryAddManualActivity("study", Changes(10, 35, ActivityCategories.Study, "纸面 STACK 练习", Practice)));
        Assert.True(store.TryAddManualActivity("life", Changes(38, 40, ActivityCategories.Life, "阅读小说")));
        Assert.True(store.TryAddManualActivity("review", Changes(41, 42, ActivityCategories.Unclassified, "补记事项")));
        Assert.True(store.TryAddRecognition("tomorrow", [new(Source("tomorrow", 1440), Work())]));
        var day = store.GetActivityDay(Date, TimeZoneInfo.Utc);

        Assert.Equal(4, ActivityTimeline.Build(day, TimeZoneInfo.Utc, new()).Count);
        var matches = ActivityTimeline.Build(day, TimeZoneInfo.Utc,
            new(ActivityCategories.Study, Practice.Id, ActivityOrigins.Manual, Keyword: "stack"));
        Assert.Equal("study", Assert.Single(Assert.Single(matches).Records).Id);
        var point = Assert.Single(ActivityTimeline.Build(day, TimeZoneInfo.Utc, new(Origin: ActivityOrigins.Screenshot)));
        Assert.False(point.IsCounted);
        Assert.Equal(point.Start, point.End);
        var review = Assert.Single(ActivityTimeline.Build(day, TimeZoneInfo.Utc, new(NeedsReview: true)));
        Assert.Equal("review", Assert.Single(review.Records).Id);
        Assert.Empty(ActivityTimeline.Build(day, TimeZoneInfo.Utc, new(ActivityCategories.Life, TagId: Practice.Id)));
        Assert.Equal(TimeSpan.FromMinutes(25), day.Day.ByCategory[ActivityCategories.Study]);
    }

    [Fact]
    public void AdjacentActivityPresentationRetainsEachEditableOriginal()
    {
        var store = new SqliteHistory(path);
        store.SaveTimelineObservations([new("obs", Start, Start.AddMinutes(8), "UTC", ActivityStatuses.Unknown, "editor")]);
        foreach (var minute in new[] { 1, 3 })
            Assert.True(store.TryAddRecognition($"activity-{minute}", [new(Source($"source-{minute}", minute) with { ObservationId = "obs" }, Work())]));

        var day = store.GetActivityDay(Date, TimeZoneInfo.Utc);
        var group = Assert.Single(ActivityTimeline.Build(day, TimeZoneInfo.Utc, new()), row => row.Records.Count > 0);
        Assert.Equal(["activity-1", "activity-3"], group.Records.Select(record => record.Id));
        Assert.Equal(2, ActivityTimeline.Build(day, TimeZoneInfo.Utc, new(Origin: ActivityOrigins.Screenshot)).Count);
    }

    [Fact]
    public void InvalidManualIntervalsAreRejectedBeforeWriting()
    {
        var store = new SqliteHistory(path);
        Assert.Throws<ArgumentException>(() => store.TryAddManualActivity("zero", Changes(5, 5, ActivityCategories.Work, "事项")));
        Assert.Throws<ArgumentException>(() => store.TryAddManualActivity("reverse", Changes(6, 5, ActivityCategories.Work, "事项")));
        Assert.Empty(store.GetActivityDay(Date, TimeZoneInfo.Utc).Activities);
    }

    private static ActivityChanges Changes(int start, int end, string category, string summary, params ActivityTag[] tags) =>
        new(Start.AddMinutes(start), Start.AddMinutes(end), "UTC", category, summary, tags);

    private static CaptureEvent Source(string id, int minute) =>
        new(id, Start.AddMinutes(minute), "UTC", CaptureEventTypes.Sample, ActivityOrigins.Screenshot, "editor");

    private static ActivityRecognition Work() => new(ActivityCategories.Work, [Coding], "编辑项目", "可见客户任务", false);

    public void Dispose() => File.Delete(path);
}
