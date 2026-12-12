using Microsoft.Data.Sqlite;
using TimeTrace.Core;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class HistoryBackupTests
{
    [Fact]
    public void RestoresSnapshotAndKeepsThePreviousDatabaseAsAUsableBackup()
    {
        using var directory = new TemporaryDirectory();
        var source = Path.Combine(directory.Path, "history.db");
        var archive = Path.Combine(directory.Path, "export.timetrace-backup");
        var history = new SqliteHistory(source);
        var backup = new HistoryBackup(source);
        var start = DateTimeOffset.UtcNow;
        var tag = BuiltInActivityTags.All.First();
        Assert.True(history.TryAddManualActivity("original", new(start, start.AddMinutes(5),
            TimeZoneInfo.Utc.Id, ActivityCategories.Work, "原活动", [tag])));
        Assert.True(history.TryAddReport(new ReportRecord("report", start, start.AddMinutes(10), TimeZoneInfo.Utc.Id,
            "{}", "Work/1", "原报告", ReportStatuses.Completed), ["original"]));
        backup.Export(archive);
        Assert.True(history.TryAddManualActivity("later", new(start.AddMinutes(5), start.AddMinutes(10),
            TimeZoneInfo.Utc.Id, ActivityCategories.Study, "后续活动", [])));
        backup.StageRestore(archive);
        Assert.NotNull(history.GetActivity("later"));
        var rollback = Assert.IsType<string>(backup.ApplyPendingRestore());
        Assert.False(backup.HasPendingRestore);
        Assert.Null(history.GetActivity("later"));
        Assert.Equal(tag, Assert.Single(history.GetActivity("original")!.Tags));
        var report = history.GetReport("report")!;
        Assert.Equal("原报告", report.Report.Body);
        Assert.Equal("original", Assert.Single(report.Sources).OriginalActivityId);
        backup.StageRestore(rollback);
        backup.ApplyPendingRestore();
        Assert.NotNull(history.GetActivity("later"));
    }

    [Fact]
    public void RejectsUnexpectedSchemaWithoutReplacingAnAlreadyStagedRestore()
    {
        using var directory = new TemporaryDirectory();
        var source = Path.Combine(directory.Path, "history.db");
        var archive = Path.Combine(directory.Path, "export.timetrace-backup");
        _ = new SqliteHistory(source);
        var backup = new HistoryBackup(source);
        backup.Export(archive);
        backup.StageRestore(archive);
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = archive, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE unexpected (id INTEGER);";
            command.ExecuteNonQuery();
        }
        Assert.Throws<System.IO.InvalidDataException>(() => backup.StageRestore(archive));
        Assert.True(backup.HasPendingRestore);
        backup.CancelRestore();
        Assert.Null(backup.ApplyPendingRestore());
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("timetrace-backup-test-").FullName;

        public void Dispose()
        {
            foreach (var file in Directory.EnumerateFiles(Path)) File.Delete(file);
            Directory.Delete(Path);
        }
    }
}
