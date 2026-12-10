using TimeTrace.Core;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class ReportPreviewTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"TimeTrace-p21-{Guid.NewGuid():N}.db");
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");
    private static readonly ActivityTag Coding = new("coding", "写代码", true);
    private static readonly ActivityTag Notes = new("note-taking", "做笔记", true);

    [Theory]
    [InlineData(ReportPeriod.Day, 2026, 12, 31, 2027, 1, 1)]
    [InlineData(ReportPeriod.Week, 2026, 12, 28, 2027, 1, 4)]
    [InlineData(ReportPeriod.Month, 2026, 12, 1, 2027, 1, 1)]
    public void PresetsUseLocalBoundariesAcrossYearEnd(ReportPeriod period, int firstYear, int firstMonth, int firstDay,
        int lastYear, int lastMonth, int lastDay)
    {
        var range = ReportRange.ForDate(period, new DateOnly(2026, 12, 31), Zone);
        Assert.Equal(new DateTimeOffset(firstYear, firstMonth, firstDay, 0, 0, 0, TimeSpan.FromHours(8)), range.Start);
        Assert.Equal(new DateTimeOffset(lastYear, lastMonth, lastDay, 0, 0, 0, TimeSpan.FromHours(8)), range.End);
    }

    [Fact]
    public void CustomRangeCanDisambiguateARepeatedLocalHour()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
        var repeated = new DateTime(2026, 11, 1, 1, 30, 0);
        Assert.Throws<ArgumentException>(() => ReportRange.FromLocal(repeated, repeated, zone));
        var range = ReportRange.FromLocal(repeated, repeated, zone, TimeSpan.FromHours(-4), TimeSpan.FromHours(-5));
        Assert.Equal(TimeSpan.FromHours(1), range.End - range.Start);
    }

    [Fact]
    public void TodayWorkAndWeeklyStudyUseIndependentActionAndPendingFilters()
    {
        var date = new DateOnly(2026, 12, 31);
        var day = ReportRange.ForDate(ReportPeriod.Day, date, Zone);
        var week = ReportRange.ForDate(ReportPeriod.Week, date, Zone);
        var history = new SqliteHistory(path);
        Add(history, "work", day.Start.AddHours(1), day.Start.AddHours(2), ActivityCategories.Work, Coding);
        Add(history, "study", week.Start.AddHours(1), week.Start.AddHours(2), ActivityCategories.Study, Coding);
        Add(history, "notes", day.Start.AddHours(3), day.Start.AddHours(4), ActivityCategories.Study, Notes);
        Add(history, "pending", day.Start.AddHours(4), day.Start.AddHours(5), ActivityCategories.Unclassified, Coding);
        Add(history, "end", day.End, day.End.AddHours(1), ActivityCategories.Work, Coding);

        var work = history.GetReportPreview(day, ActivityCategories.Work, Coding.Id);
        Assert.Equal("work", Assert.Single(work.Evidence).Activity.Id);
        Assert.Equal(1, work.PendingCount);
        Assert.Equal(0, work.IncludedPendingCount);
        Assert.Equal(TimeSpan.FromHours(1), work.ByCategory[ActivityCategories.Work]);

        var study = history.GetReportPreview(week, ActivityCategories.Study, Coding.Id, includePending: true);
        Assert.Equal(["study", "pending"], study.Evidence.Select(item => item.Activity.Id));
        Assert.Equal(1, study.IncludedPendingCount);
        Assert.Equal(TimeSpan.FromHours(1), study.ByCategory[ActivityCategories.Study]);
        Assert.Contains(study.ActionTags, tag => tag.Id == Notes.Id);
    }

    [Fact]
    public void CustomRangeClipsOverlapAndIncludesPointOnlyAtTheStartBoundary()
    {
        var range = ReportRange.FromLocal(new DateTime(2026, 12, 31, 23, 45, 0), new DateTime(2027, 1, 1, 0, 15, 0), Zone);
        var history = new SqliteHistory(path);
        Assert.Empty(history.GetReportPreview(range).Evidence);
        Add(history, "work", range.Start.AddMinutes(-15), range.End.AddMinutes(15), ActivityCategories.Work, Coding);
        Add(history, "study", range.Start.AddMinutes(10), range.Start.AddMinutes(20), ActivityCategories.Study, Notes);
        Assert.True(history.TryReviseActivity("study", 1, new ActivityChanges(range.Start.AddMinutes(10),
            range.Start.AddMinutes(20), Zone.Id, ActivityCategories.Study, "修订课程", [Notes])));
        AddPoint(history, "first", range.Start);
        AddPoint(history, "last", range.End);

        var preview = history.GetReportPreview(range);
        Assert.Equal(["first", "work", "study"], preview.Evidence.Select(item => item.Activity.Id));
        Assert.Equal(TimeSpan.Zero, preview.Evidence[0].EstimatedDuration);
        Assert.Equal(TimeSpan.FromMinutes(20), preview.ByCategory[ActivityCategories.Work]);
        Assert.Equal(TimeSpan.FromMinutes(10), preview.ByCategory[ActivityCategories.Study]);
        Assert.Equal(TimeSpan.FromMinutes(20), history.GetReportPreview(range, ActivityCategories.Work).ByCategory[ActivityCategories.Work]);
    }

    private static void Add(SqliteHistory history, string id, DateTimeOffset start, DateTimeOffset end, string category, ActivityTag tag) =>
        Assert.True(history.TryAddManualActivity(id, new ActivityChanges(start, end, Zone.Id, category, id, [tag])));

    private static void AddPoint(SqliteHistory history, string id, DateTimeOffset at)
    {
        var source = new CaptureEvent(id + "-sample", at, Zone.Id, CaptureEventTypes.Sample, ActivityOrigins.Screenshot);
        Assert.True(history.TryAddRecognition(id, [new(source, new(ActivityCategories.Life, [], "观看电视剧", "播放进度", false))]));
    }

    public void Dispose() => File.Delete(path);
}
