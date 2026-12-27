using TimeTrace.Core;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class TimelineTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ObservationsSplitAtShortForegroundSwitchesAndDoNotBridgeAnUnexpectedGap()
    {
        var observer = new TimelineObserver();
        var first = Assert.Single(observer.Observe(Start, 0, "UTC", ActivityStatuses.Unknown, 1, "editor"));
        var switched = observer.Observe(Start.AddMilliseconds(150), 150, "UTC", ActivityStatuses.Unknown, 2, "editor", boundary: true);
        Assert.Equal(first.Id, switched[0].Id);
        Assert.Equal(TimeSpan.FromMilliseconds(150), switched[0].End - switched[0].Start);
        Assert.NotEqual(first.Id, switched[1].Id);

        Assert.Empty(observer.Observe(Start.AddSeconds(1), 1000, "UTC", ActivityStatuses.Unknown, 2, "editor"));
        var afterGap = observer.Observe(Start.AddSeconds(20), 20000, "UTC", ActivityStatuses.Unknown, 2, "editor");
        Assert.Equal(Start.AddSeconds(1), afterGap[0].End);
        Assert.Equal(Start.AddSeconds(20), afterGap[1].Start);
    }

    [Fact]
    public void AClockRollbackDoesNotStartAnOverlappingObservation()
    {
        var observer = new TimelineObserver();
        var original = Assert.Single(observer.Observe(Start, 0, "UTC", ActivityStatuses.Unknown));
        Assert.Empty(observer.Observe(Start.AddSeconds(4), 4000, "UTC", ActivityStatuses.Unknown));
        var closed = Assert.Single(observer.Observe(Start.AddSeconds(1), 5000, "UTC", ActivityStatuses.Unknown));
        Assert.Equal(original.Id, closed.Id);
        Assert.Equal(Start.AddSeconds(4), closed.End);
        Assert.Null(observer.CurrentId);
        Assert.Empty(observer.Observe(Start.AddSeconds(3), 7000, "UTC", ActivityStatuses.Unknown));
        var resumed = Assert.Single(observer.Observe(Start.AddSeconds(4), 8000, "UTC", ActivityStatuses.Unknown));
        Assert.Equal(closed.End, resumed.Start);
    }

    [Fact]
    public void ClosedObservationsAreRetriedAfterAWriteFailure()
    {
        var buffer = new TimelineObservationWrites();
        var first = new TimelineObservation("first", Start, Start.AddSeconds(2), "UTC", ActivityStatuses.Unknown, "editor");
        var next = first with { Id = "next", Start = first.End, End = first.End };
        Assert.Throws<IOException>(() => buffer.Save([first, next], _ => throw new IOException()));
        var extended = next with { End = next.End.AddSeconds(5) };
        Assert.True(buffer.Save([extended], writes => Assert.Equal([first, extended], writes)));
        Assert.False(buffer.Save([], _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void ExplicitSleepEndsAtResumeEvenWhenTheMonotonicClockStops()
    {
        var observer = new TimelineObserver();
        observer.Observe(Start, 0, "UTC", ActivityStatuses.Unknown, 1, "editor");
        observer.Observe(Start.AddSeconds(1), 1000, "UTC", ActivityStatuses.Suspended);
        var resumed = observer.Observe(Start.AddHours(2), 1500, "UTC", ActivityStatuses.Unknown, 1, "editor");
        Assert.Equal(ActivityStatuses.Suspended, resumed[0].Status);
        Assert.Equal(Start.AddHours(2), resumed[0].End);
        Assert.Equal(resumed[0].End, resumed[1].Start);
        Assert.Single(observer.Observe(Start.AddHours(2).AddSeconds(1), 2500, "UTC", null));
        Assert.Null(observer.CurrentId);
    }

    [Fact]
    public void TwoScreensAndTwoActionsUseOneCoverageWithAdjacentEvidenceMerged()
    {
        var observation = Observation("editor", 0, 6);
        var a = Point("a", 1);
        var b = Point("b", 3);
        var slices = TimelineStatistics.Project(Start, Start.AddMinutes(6), [observation],
            [new("editor", a.Start, a.Status, a), new("editor", a.Start, a.Status, a), new("editor", b.Start, b.Status, b)], [a, b]);
        Assert.Collection(slices,
            slice => Assert.Equal(ActivityStatuses.Unknown, slice.Status),
            slice =>
            {
                Assert.Equal(TimeSpan.FromMinutes(5), slice.End - slice.Start);
                Assert.Equal(["a", "b"], slice.ActivityIds);
                Assert.Equal(2, slice.Tags.Count);
            });
        var day = new TimelineDay(new DateOnly(2026, 12, 8), slices);
        Assert.Equal(TimeSpan.FromMinutes(5), day.ByCategory[ActivityCategories.Work]);
    }

    [Fact]
    public void FirstForegroundEvidenceCanEstimateAcrossMidnightWithoutCrossingAnObservationBoundary()
    {
        var observedFrom = Start.AddMinutes(-1);
        var capture = Point("foreground", 0) with { Start = Start.AddSeconds(30), End = Start.AddSeconds(30) };
        var observations = new[]
        {
            new TimelineObservation("previous", Start.AddMinutes(-2), observedFrom, "UTC", ActivityStatuses.Unknown, "other"),
            new TimelineObservation("foreground", observedFrom, Start.AddMinutes(1), "UTC", ActivityStatuses.Unknown, "editor")
        };
        var anchor = new TimelineAnchor("foreground", capture.Start, capture.Status, capture, IsScheduledForeground: true);
        var slices = TimelineStatistics.Project(Start.AddMinutes(-2), Start, observations, [anchor], [capture]);
        Assert.Collection(slices,
            slice => Assert.Equal(ActivityStatuses.Unknown, slice.Status),
            slice =>
            {
                Assert.Equal(ActivityStatuses.Completed, slice.Status);
                Assert.Equal(observedFrom, slice.Start);
                Assert.Equal(Start, slice.End);
            });

        var skipped = new TimelineAnchor("foreground", observedFrom.AddSeconds(15), ActivityStatuses.PrivacyBlocked);
        slices = TimelineStatistics.Project(Start.AddMinutes(-2), Start, observations, [skipped, anchor], [capture]);
        Assert.DoesNotContain(slices, slice => slice.Status == ActivityStatuses.Completed);
    }

    [Fact]
    public void FailedAndExpiredEvidenceCannotFillKnownTimeAcrossBoundaries()
    {
        var work = Point("work", 1);
        var slices = TimelineStatistics.Project(Start, Start.AddMinutes(26),
            [Observation("first", 0, 16), Observation("sleep", 16, 20, ActivityStatuses.Suspended),
                Observation("next", 21, 26), Observation("review", 25, 26)],
            [new("first", work.Start, work.Status, work),
                new("first", Start.AddMinutes(3), ActivityStatuses.AnalysisFailed)], []);
        Assert.Equal(TimeSpan.FromMinutes(2), new TimelineDay(default, slices).ByCategory[ActivityCategories.Work]);
        Assert.Contains(slices, slice => slice.Status == ActivityStatuses.AnalysisFailed && slice.End == Start.AddMinutes(13));
        Assert.Contains(slices, slice => slice.Status == ActivityStatuses.Suspended);
        Assert.Contains(slices, slice => slice.Status == ActivityStatuses.Unobserved && slice.Start == Start.AddMinutes(20));
        Assert.All(slices.Where(slice => slice.Start >= Start.AddMinutes(13)), slice => Assert.NotEqual(ActivityStatuses.Completed, slice.Status));
    }

    [Fact]
    public void ExplicitEditsWinOverManualAndAutomaticCoverageDeterministically()
    {
        var a = Point("a", 0) with { End = Start.AddHours(1), Origin = ActivityOrigins.Manual, Category = ActivityCategories.Study };
        var b = a with { Id = "b", Category = ActivityCategories.Life };
        var edit = Point("e", 10) with { End = Start.AddMinutes(20), IsUserRevised = true };
        var day = new TimelineDay(default, TimelineStatistics.Project(Start, Start.AddHours(1),
            [Observation("pause", 0, 60, ActivityStatuses.Paused)], [], [b, a, edit]));
        Assert.Equal(TimeSpan.FromMinutes(50), day.ByCategory[ActivityCategories.Study]);
        Assert.Equal(TimeSpan.FromMinutes(10), day.ByCategory[ActivityCategories.Work]);
        Assert.Equal(2, day.ByCategory.Count);
    }

    [Theory]
    [InlineData(3, 8, 23)]
    [InlineData(11, 1, 25)]
    public void LocalDayHonorsDaylightSavingTime(int month, int day, int hours)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var (start, end) = TimelineStatistics.GetDayRange(new DateOnly(2026, month, day), zone);
        Assert.Equal(TimeSpan.FromHours(hours), end - start);
    }

    [Theory]
    [InlineData(false, 2, 3)]
    [InlineData(true, 1, 3)]
    public void SqliteReopensAndSplitsOneObservedActivityAtLocalMidnight(bool foreground, double yesterday, double today)
    {
        var path = Path.Combine(Path.GetTempPath(), $"TimeTrace-p17-{Guid.NewGuid():N}.db");
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
            var (_, midnight) = TimelineStatistics.GetDayRange(new DateOnly(2026, 12, 8), zone);
            var store = new SqliteHistory(path);
            var start = midnight.AddMinutes(foreground ? -1 : -3);
            var end = midnight.AddMinutes(3);
            store.SaveTimelineObservations([new("obs", start, start, zone.Id, ActivityStatuses.Unknown, "editor")]);
            store.SaveTimelineObservations([new("obs", start, end, zone.Id, ActivityStatuses.Unknown, "editor")]);
            var capture = new CaptureEvent("sample", midnight.AddMinutes(foreground ? 0.5 : -2), zone.Id, CaptureEventTypes.Sample,
                ActivityOrigins.Screenshot, "editor", "screen", foreground ? "ScheduledForeground" : null)
                { ObservationId = "obs" };
            Assert.True(store.TryAddRecognition("activity", [new(capture, new ActivityRecognition(
                ActivityCategories.Work, [], "编辑代码", "编辑客户任务", false))]));
            var reopened = new SqliteHistory(path);
            Assert.Equal("obs", reopened.GetCaptureEvent("sample")!.ObservationId);
            Assert.Equal(TimeSpan.FromMinutes(yesterday), reopened.GetTimelineDay(new DateOnly(2026, 12, 8), zone).ByCategory[ActivityCategories.Work]);
            Assert.Equal(TimeSpan.FromMinutes(today), reopened.GetTimelineDay(new DateOnly(2026, 12, 9), zone).ByCategory[ActivityCategories.Work]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static TimelineObservation Observation(string id, int start, int end, string status = ActivityStatuses.Unknown) =>
        new(id, Start.AddMinutes(start), Start.AddMinutes(end), "UTC", status, "editor");

    private static ActivityRecord Point(string id, int minute) => new(id, Start.AddMinutes(minute), Start.AddMinutes(minute),
        "UTC", ActivityOrigins.Screenshot, ActivityCategories.Work, "编辑代码", ActivityStatuses.Completed,
        BuiltInActivityTags.All.Take(2).ToArray());
}
