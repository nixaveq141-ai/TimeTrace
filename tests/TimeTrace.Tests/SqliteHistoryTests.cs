using Microsoft.Data.Sqlite;
using TimeTrace.Core;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class SqliteHistoryTests : IDisposable
{
    private readonly string databasePath = Path.Combine(Path.GetTempPath(), $"TimeTrace-p08-{Guid.NewGuid():N}.db");
    private static readonly DateTimeOffset Start = new(2026, 12, 8, 9, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void BatchRevisionIsAtomicAndLeavesUnselectedActivitiesUntouched()
    {
        var history = new SqliteHistory(databasePath);
        var original = Activity();
        Assert.True(history.TryAddActivity(original));
        Assert.True(history.TryAddActivity(original with { Id = "A2" }));
        Assert.True(history.TryAddActivity(original with { Id = "A3" }));
        var changes = new ActivityChanges(original.Start, original.End, original.TimeZone,
            ActivityCategories.Study, "新摘要", []);
        var first = new ActivityRevision(original.Id, original.Revision, changes, changes.Status);
        var second = first with { Id = "A2" };

        Assert.False(history.TryReviseActivities([first, second with { ExpectedRevision = -1 }]));
        var rolledBack = history.GetActivity(original.Id)!;
        Assert.Equal(original.Revision, rolledBack.Revision);
        Assert.Equal(original.Tags, rolledBack.Tags);
        Assert.True(history.TryReviseActivities([first, second]));
        foreach (var id in new[] { original.Id, "A2" })
        {
            var record = history.GetActivity(id)!;
            Assert.Equal(original.Revision + 1, record.Revision);
            Assert.Equal(ActivityCategories.Study, record.Category);
            Assert.Empty(record.Tags);
            Assert.True(record.IsUserRevised);
        }
        Assert.Equal(original.Revision, history.GetActivity("A3")!.Revision);
        Assert.Equal(original.Summary, history.GetActivity("A3")!.Summary);
    }

    [Fact]
    public void ReopenPreservesActivityTagsReportAndSources()
    {
        var history = new SqliteHistory(databasePath);
        Assert.True(history.TryAddActivity(Activity()));
        Assert.True(history.TryAddReport(Report(), ["A1", "A1"]));

        var reopened = new SqliteHistory(databasePath);
        var activity = Assert.IsType<ActivityRecord>(reopened.GetActivity("A1"));
        Assert.Equal(Start.ToUniversalTime(), activity.Start);
        Assert.Equal(TimeSpan.Zero, activity.Start.Offset);
        Assert.Equal("Asia/Shanghai", activity.TimeZone);
        Assert.Equal("编辑了一段代码", activity.Summary);
        Assert.Equal(new ActivityTag("coding", "写代码", true), Assert.Single(activity.Tags));
        Assert.Equal(Report(), reopened.GetReport("R1")!.Report);
        Assert.Equal(new ReportSource("A1", "A1", 3) { CurrentRevision = 3, CurrentSummary = activity.Summary },
            Assert.Single(reopened.GetReport("R1")!.Sources));
    }

    [Fact]
    public async Task ConcurrentRetriesPreserveOneActivityAndDuplicateReportDoesNotOverwrite()
    {
        var history = new SqliteHistory(databasePath);
        var cancellation = TestContext.Current.CancellationToken;
        var writes = await Task.WhenAll(
            Task.Run(() => history.TryAddActivity(Activity()), cancellation),
            Task.Run(() => history.TryAddActivity(Activity()), cancellation));
        Assert.Single(writes, result => result);
        Assert.False(history.TryAddActivity(Activity() with { Summary = "不应覆盖", Tags = [] }));
        Assert.Equal("编辑了一段代码", history.GetActivity("A1")!.Summary);
        Assert.Single(history.GetActivity("A1")!.Tags);
        Assert.True(history.TryAddReport(Report(), ["A1"]));
        Assert.False(history.TryAddReport(Report() with { Body = "不应覆盖" }, ["missing"]));
        Assert.Equal(Report().Body, history.GetReport("R1")!.Report.Body);
    }

    [Fact]
    public void FailedMultirowWritesRollBackAllRows()
    {
        var history = new SqliteHistory(databasePath);
        var invalid = Activity() with { Tags = [new("valid", "有效", true), new("invalid", null!, false)] };
        Assert.Throws<SqliteException>(() => history.TryAddActivity(invalid));
        Assert.Null(history.GetActivity("A1"));
        using var connection = OpenRaw();
        Assert.Equal(0L, ExecuteScalar(connection, "SELECT COUNT(*) FROM tags;"));

        Assert.True(history.TryAddActivity(Activity()));
        Assert.Throws<InvalidOperationException>(() => history.TryAddReport(Report(), ["A1", "missing"]));
        Assert.Null(history.GetReport("R1"));
        Assert.Equal(0L, ExecuteScalar(connection, "SELECT COUNT(*) FROM report_sources;"));
    }

    [Fact]
    public void DeletingActivityKeepsReportAndAnInvalidatedHistoricalReference()
    {
        var history = new SqliteHistory(databasePath);
        history.TryAddActivity(Activity());
        history.TryAddReport(Report(), ["A1"]);
        Assert.True(history.DeleteActivity("A1"));
        Assert.False(history.DeleteActivity("A1"));
        Assert.True(history.TryAddActivity(Activity() with { Revision = 4 }));
        var report = Assert.IsType<StoredReport>(history.GetReport("R1"));
        Assert.Equal(Report().Body, report.Report.Body);
        Assert.Equal(new ReportSource("A1", null, 3), Assert.Single(report.Sources));
    }

    [Fact]
    public void UpgradesPopulatedVersionOneExactlyOnce()
    {
        using (var connection = OpenRaw())
        {
            HistorySchema.Upgrade(connection, targetVersion: 1);
            ExecuteScalar(connection, """
                INSERT INTO activities VALUES ('old', 1, 2, 'UTC', 'Manual', 'Study', '旧记录', 'Completed');
                INSERT INTO tags VALUES ('study', '学习', 1);
                INSERT INTO activity_tags VALUES ('old', 'study');
                INSERT INTO reports VALUES ('old-report', 1, 2, 'UTC', '{}', 'daily/1', '旧报告', 'Completed');
                INSERT INTO report_sources VALUES ('old-report', 'old', 'old');
                """);
            Assert.Equal(1L, ExecuteScalar(connection, "PRAGMA user_version;"));
        }

        var upgraded = new SqliteHistory(databasePath);
        var activity = upgraded.GetActivity("old")!;
        Assert.Equal("旧记录", activity.Summary);
        Assert.Equal(1, activity.Revision);
        Assert.Equal("学习", Assert.Single(activity.Tags).Name);
        var reopened = new SqliteHistory(databasePath);
        var report = reopened.GetReport("old-report")!;
        Assert.Equal("旧报告", report.Report.Body);
        Assert.Equal(new ReportSource("old", "old", 1) { CurrentRevision = 1, CurrentSummary = "旧记录" },
            Assert.Single(report.Sources));
        using var inspection = OpenRaw();
        Assert.Equal((long)HistorySchema.LatestVersion, ExecuteScalar(inspection, "PRAGMA user_version;"));
    }

    [Fact]
    public void FailedUpgradeKeepsOldSchemaVersionAndRollsBackEarlierAlter()
    {
        using var connection = OpenRaw();
        HistorySchema.Upgrade(connection, targetVersion: 1);
        using var damage = connection.CreateCommand();
        damage.CommandText = "DROP TABLE report_sources;";
        damage.ExecuteNonQuery();
        Assert.Equal(0L, ExecuteScalar(connection, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'report_sources';"));

        Assert.Throws<SqliteException>(() => new SqliteHistory(databasePath));
        Assert.Equal(1L, ExecuteScalar(connection, "PRAGMA user_version;"));
        Assert.Equal(0L, ExecuteScalar(connection, "SELECT COUNT(*) FROM pragma_table_info('activities') WHERE name = 'revision';"));
    }

    [Fact]
    public void FutureSchemaIsNotDowngraded()
    {
        using var connection = OpenRaw();
        ExecuteScalar(connection, "PRAGMA user_version = 99;");
        Assert.Throws<InvalidOperationException>(() => new SqliteHistory(databasePath));
        Assert.Equal(99L, ExecuteScalar(connection, "PRAGMA user_version;"));
    }

    [Fact]
    public void ReportAttemptsKeepFrozenNumbersAndVersionsAndIgnoreStaleCompletion()
    {
        var history = new SqliteHistory(databasePath);
        var first = Activity();
        var second = Activity() with { Id = "A0" };
        Assert.True(history.TryAddActivity(first));
        Assert.True(history.TryAddActivity(second));
        ReportEvidence[] snapshot = [new(first, Start, TimeSpan.Zero), new(second, Start, TimeSpan.Zero)];
        var report = Report();
        Assert.True(history.TryBeginReport(report, "attempt1", Start, snapshot));
        Assert.False(history.TryBeginReport(report, "duplicate", Start, snapshot));
        var changes = new ActivityChanges(first.Start, first.End, first.TimeZone, first.Category, "新版摘要", first.Tags);
        Assert.True(history.TryReviseActivities([new(first.Id, first.Revision, changes, changes.Status)]));
        Assert.True(history.DeleteActivity(second.Id));
        Assert.False(history.TryBeginReport(report with { Id = "stale" }, "stale-attempt", Start, snapshot));
        Assert.False(history.TryBeginReport(report with { Id = "deleted" }, "deleted-attempt", Start, [snapshot[1]]));
        Assert.Null(history.GetReport("stale"));
        Assert.Null(history.GetReport("deleted"));

        var reopened = new SqliteHistory(databasePath);
        Assert.Equal(ReportStatuses.Generating, Assert.Single(reopened.ListReports()).Status);
        var pending = reopened.GetReport(report.Id)!;
        Assert.Equal("", pending.Report.Body);
        Assert.Equal(1, pending.Sources[0].Number);
        Assert.Equal(3, pending.Sources[0].ActivityRevision);
        Assert.Equal(4, pending.Sources[0].CurrentRevision);
        Assert.Equal("新版摘要", pending.Sources[0].CurrentSummary);
        Assert.Equal(2, pending.Sources[1].Number);
        Assert.Null(pending.Sources[1].ActivityId);

        Assert.True(reopened.TryFinishReport(report.Id, "attempt1", null, Start.AddMinutes(1)));
        Assert.Equal(ReportStatuses.Failed, Assert.Single(reopened.ListReports()).Status);
        Assert.False(reopened.TryBeginReport(report, "stale-retry", Start.AddMinutes(2), [snapshot[0]], "attempt1"));
        Assert.Equal(2, reopened.GetReport(report.Id)!.Sources.Count);
        var current = reopened.GetActivity(first.Id)!;
        Assert.True(reopened.TryBeginReport(report, "attempt2", Start.AddMinutes(2), [new(current, Start, TimeSpan.Zero)], "attempt1"));
        Assert.False(history.TryFinishReport(report.Id, "attempt1", "迟到结果", Start.AddMinutes(3)));
        Assert.True(reopened.TryFinishReport(report.Id, "attempt2", report.Body, Start.AddMinutes(4)));
        Assert.False(reopened.TryBeginReport(report, "attempt3", Start, snapshot, "attempt2"));

        var item = Assert.Single(reopened.ListReports());
        Assert.Equal(ReportStatuses.Completed, item.Status);
        Assert.Equal(Start, item.CreatedAt);
        Assert.Equal(Start.AddMinutes(4), item.GeneratedAt);
        Assert.True(reopened.DeleteActivity(first.Id));
        var completed = reopened.GetReport(item.Id)!;
        Assert.Equal(report.Body, completed.Report.Body);
        Assert.Null(Assert.Single(completed.Sources).ActivityId);
    }

    [Fact]
    public void ReportManagementFiltersEditsAndDeletesWithoutChangingSources()
    {
        var store = new SqliteHistory(databasePath);
        Assert.True(store.TryAddActivity(Activity()));
        var original = Report();
        Assert.True(store.TryAddReport(original, ["A1"]));
        Assert.True(store.TryBeginReport(original with { Id = "pending", TemplateVersion = "Study/1", Title = "复盘任务" },
            "pending-attempt", Start, []));
        Assert.True(store.TryEditReport(original, "  ÉTUDE 复盘  ", "调整后的正文\n第二段"));
        Assert.False(store.TryEditReport(original, "过期的修改", "不应覆盖"));
        Assert.False(store.TryDeleteReport(original));

        var reopened = new SqliteHistory(databasePath);
        var query = new ReportHistoryQuery(Start, Start.AddMinutes(1), original.TemplateVersion, "étude", ReportStatuses.Completed);
        Assert.Equal(original.Id, Assert.Single(reopened.ListReports(query)).Id);
        Assert.Empty(reopened.ListReports(query with { Start = original.End, End = original.End.AddHours(1) }));
        Assert.Empty(reopened.ListReports(query with { Start = null, End = original.Start }));
        Assert.Empty(reopened.ListReports(query with { TemplateVersion = "Study/1" }));
        Assert.Empty(reopened.ListReports(query with { Status = ReportStatuses.Failed }));
        Assert.Single(reopened.ListReports(query with { Keyword = "调整后的正文" }));
        Assert.Equal("pending", Assert.Single(reopened.ListReports(new(Status: ReportStatuses.Generating))).Id);

        var saved = reopened.GetReport(original.Id)!;
        Assert.Equal(original with { Title = "ÉTUDE 复盘", Body = "调整后的正文\n第二段" }, saved.Report);
        Assert.Equal(new ReportSource("A1", "A1", 3) { CurrentRevision = 3, CurrentSummary = Activity().Summary },
            Assert.Single(saved.Sources));
        Assert.True(reopened.TryDeleteReport(saved.Report));
        Assert.Null(reopened.GetReport(original.Id));
        Assert.NotNull(reopened.GetActivity("A1"));
        using var inspection = OpenRaw();
        Assert.Equal(0L, ExecuteScalar(inspection, "SELECT COUNT(*) FROM report_sources;"));
    }

    private static ActivityRecord Activity() => new(
        "A1", Start, Start.AddMinutes(10), "Asia/Shanghai", "Screenshot", "Work",
        "编辑了一段代码", "Completed", [new("coding", "写代码", true)], Revision: 3);

    private static ReportRecord Report() => new(
        "R1", Start, Start.AddHours(1), "Asia/Shanghai", """{"category":"Work"}""", "daily/1", "示例日报", "Completed");

    private SqliteConnection OpenRaw()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Pooling = false, ForeignKeys = true
        }.ToString());
        connection.Open();
        return connection;
    }

    private static object? ExecuteScalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public void Dispose() => File.Delete(databasePath);
}
