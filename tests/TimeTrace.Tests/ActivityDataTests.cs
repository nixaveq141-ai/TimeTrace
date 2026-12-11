using Microsoft.Data.Sqlite;
using TimeTrace.Core;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class ActivityDataTests : IDisposable
{
    private readonly string databasePath = Path.Combine(Path.GetTempPath(), $"TimeTrace-p11-{Guid.NewGuid():N}.db");
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 9, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void ReopenPreservesCaptureEventMetadataAndRetriesKeepTheOriginal()
    {
        var history = new SqliteHistory(databasePath);
        var sample = new CaptureEvent("sample", Start, "Asia/Shanghai", CaptureEventTypes.Sample,
            ActivityOrigins.Screenshot, Application: "synthetic-editor", ScreenId: "example-display");
        var skipped = new CaptureEvent("skipped", Start.AddMinutes(2), "Asia/Shanghai", CaptureEventTypes.Skipped,
            ActivityOrigins.Screenshot, ReasonCode: "ExcludedApplication");
        Assert.True(history.TryAddCaptureEvent(sample));
        Assert.True(history.TryAddCaptureEvent(skipped));
        Assert.False(history.TryAddCaptureEvent(sample with { Type = CaptureEventTypes.Failed }));

        var reopened = new SqliteHistory(databasePath);
        var stored = Assert.IsType<CaptureEvent>(reopened.GetCaptureEvent(sample.Id));
        Assert.Equal(sample, stored);
        Assert.Equal(TimeSpan.Zero, stored.OccurredAt.Offset);
        Assert.Equal(skipped, reopened.GetCaptureEvent(skipped.Id));
        Assert.Null(reopened.GetCaptureEvent("missing"));
    }

    [Fact]
    public void FiltersAreIndependentAndRetainSharedTagsAndUserRevision()
    {
        var history = new SqliteHistory(databasePath);
        var coding = BuiltInActivityTags.All.Single(tag => tag.Id == "coding");
        var notes = BuiltInActivityTags.All.Single(tag => tag.Id == "note-taking");
        var work = new ActivityRecord("work", Start, Start.AddMinutes(3), "Asia/Shanghai",
            ActivityOrigins.Screenshot, ActivityCategories.Work, "编辑代码", ActivityStatuses.NeedsReview, [coding]);
        var study = work with
        {
            Id = "study", Start = Start.AddMinutes(1), Category = ActivityCategories.Study,
            Origin = ActivityOrigins.Manual, Status = ActivityStatuses.Completed, Tags = [coding, notes],
            Revision = 2, IsUserRevised = true
        };
        var life = work with
        {
            Id = "life", Start = Start.AddMinutes(2), Category = ActivityCategories.Life, Tags = []
        };
        Assert.True(history.TryAddActivity(work));
        Assert.True(history.TryAddActivity(study));
        Assert.True(history.TryAddActivity(life));
        Assert.False(history.TryAddActivity(study with { IsUserRevised = false, Revision = 3 }));

        string[] gapStatuses = [ActivityStatuses.Unknown, ActivityStatuses.Idle, ActivityStatuses.Paused, ActivityStatuses.CaptureFailed];
        foreach (var status in gapStatuses)
        {
            Assert.True(history.TryAddActivity(work with
            {
                Id = status, Start = Start.AddMinutes(3), End = Start.AddMinutes(4),
                Category = ActivityCategories.Unclassified, Status = status, Tags = []
            }));
        }

        var reopened = new SqliteHistory(databasePath);
        Assert.Equal(7, reopened.QueryActivities().Count);
        Assert.Equal("work", Assert.Single(reopened.QueryActivities(category: ActivityCategories.Work)).Id);
        Assert.Equal(["work", "life"], reopened.QueryActivities(status: ActivityStatuses.NeedsReview).Select(activity => activity.Id));
        Assert.Equal("life", Assert.Single(reopened.QueryActivities(ActivityCategories.Life, ActivityStatuses.NeedsReview)).Id);
        Assert.Empty(reopened.QueryActivities(ActivityCategories.Study, ActivityStatuses.NeedsReview));
        Assert.Equal(4, reopened.QueryActivities(category: ActivityCategories.Unclassified).Count);
        foreach (var status in gapStatuses)
        {
            Assert.Equal(status, Assert.Single(reopened.QueryActivities(status: status)).Id);
        }

        var stored = Assert.Single(reopened.QueryActivities(status: ActivityStatuses.Completed));
        Assert.Equal(study.Id, stored.Id);
        Assert.Equal(TimeSpan.Zero, stored.Start.Offset);
        Assert.Equal(TimeSpan.Zero, stored.End.Offset);
        Assert.Equal(study.TimeZone, stored.TimeZone);
        Assert.Equal(study.Origin, stored.Origin);
        Assert.True(stored.IsUserRevised);
        Assert.Equal(2, stored.Revision);
        Assert.Equal([coding, notes], stored.Tags);
        Assert.Equal(coding, Assert.Single(reopened.GetActivity(work.Id)!.Tags));
        Assert.Empty(reopened.GetActivity(life.Id)!.Tags);
    }

    [Fact]
    public void UpgradeFromVersionTwoPreservesRevisionAndReportSource()
    {
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Pooling = false, ForeignKeys = true
        }.ToString()))
        {
            connection.Open();
            HistorySchema.Upgrade(connection, targetVersion: 2);
            using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO activities VALUES ('old', 1, 2, 'UTC', 'Manual', 'Study', '旧记录', 'Completed', 5);
                INSERT INTO reports VALUES ('report', 1, 2, 'UTC', '{}', 'daily/1', '旧报告', 'Completed');
                INSERT INTO report_sources VALUES ('report', 'old', 'old', 4);
                """;
            insert.ExecuteNonQuery();
        }

        var history = new SqliteHistory(databasePath);
        var old = Assert.Single(history.QueryActivities(ActivityCategories.Study, ActivityStatuses.Completed));
        Assert.Equal("旧记录", old.Summary);
        Assert.Equal(5, old.Revision);
        Assert.False(old.IsUserRevised);
        var report = Assert.IsType<StoredReport>(history.GetReport("report"));
        Assert.Equal("旧报告", report.Report.Body);
        Assert.Equal(new ReportSource("old", "old", 4) { CurrentRevision = 5, CurrentSummary = "旧记录" },
            Assert.Single(report.Sources));
    }

    public void Dispose() => File.Delete(databasePath);
}
