using Microsoft.Data.Sqlite;
using TimeTrace.Core;
using TimeTrace.Desktop;
using TimeTrace.Storage;
using Xunit;

namespace TimeTrace.Tests;

public sealed class HistoryBackupTests
{
    [Fact]
    public void MigrationRetryUsesCurrentSourceAfterInterruptedPublication()
    {
        using var directory = new TemporaryDirectory();
        var source = Path.Combine(directory.Path, "history.db");
        var location = Path.Combine(directory.Path, "location.txt");
        var targetDirectory = Directory.CreateDirectory(Path.Combine(directory.Path, "target")).FullName;
        var target = Path.Combine(targetDirectory, "history.db");
        var staging = Directory.CreateDirectory(Path.Combine(targetDirectory, $".timetrace-migration-{Guid.NewGuid():N}")).FullName;
        var history = new SqliteHistory(source);
        new HistoryBackup(source).Export(Path.ChangeExtension(target, ".timetrace-backup"));
        File.Move(Path.ChangeExtension(target, ".timetrace-backup"), target);
        File.WriteAllText(Path.Combine(staging, "ready"), "0");
        File.WriteAllText(location + ".migration", staging);
        File.WriteAllText(location + ".next", target);
        var start = DateTimeOffset.UtcNow;
        Assert.True(history.TryAddManualActivity("later", new(start, start.AddMinutes(5),
            TimeZoneInfo.Utc.Id, ActivityCategories.Work, "后续活动", [])));

        MainWindow.ApplyLocation(location);

        Assert.Equal(target, File.ReadAllText(location));
        Assert.False(Directory.Exists(staging));
        Assert.NotNull(new SqliteHistory(target).GetActivity("later"));
        Assert.NotNull(history.GetActivity("later"));
    }

    [Fact]
    public void ArchiveAndPruneKeepsDeletedActivitiesInTheArchive()
    {
        using var directory = new TemporaryDirectory();
        var source = Path.Combine(directory.Path, "history.db");
        var archive = Path.Combine(directory.Path, "export.timetrace-backup");
        var history = new SqliteHistory(source);
        var start = DateTimeOffset.UtcNow;
        Assert.True(history.TryAddManualActivity("expired", new(start.AddDays(-2), start.AddDays(-1),
            TimeZoneInfo.Utc.Id, ActivityCategories.Work, "到期活动", [])));
        Assert.True(history.TryAddManualActivity("current", new(start, start.AddMinutes(5),
            TimeZoneInfo.Utc.Id, ActivityCategories.Work, "当前活动", [])));

        new HistoryBackup(source).ArchiveAndPrune(archive, start);

        Assert.Null(history.GetActivity("expired"));
        Assert.NotNull(history.GetActivity("current"));
        Assert.NotNull(new SqliteHistory(archive).GetActivity("expired"));
    }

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
    public void RestorePreservesItsFirstRollbackWhenTheDatabaseCannotBeReplaced()
    {
        using var directory = new TemporaryDirectory();
        var source = Path.Combine(directory.Path, "history.db");
        var archive = Path.Combine(directory.Path, "export.timetrace-backup");
        var history = new SqliteHistory(source);
        var backup = new HistoryBackup(source);
        backup.Export(archive);
        var start = DateTimeOffset.UtcNow;
        Assert.True(history.TryAddManualActivity("later", new(start, start.AddMinutes(5),
            TimeZoneInfo.Utc.Id, ActivityCategories.Work, "后续活动", [])));
        backup.StageRestore(archive);

        using (File.Open(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var failure = Record.Exception(() => backup.ApplyPendingRestore());
            Assert.True(failure is IOException or UnauthorizedAccessException);
            Assert.True(backup.HasPendingRestore);
            Assert.NotNull(history.GetActivity("later"));
        }

        var rollback = Assert.Single(Directory.GetFiles(directory.Path, "TimeTrace-before-restore-*.timetrace-backup"));
        Assert.Equal(rollback, backup.ApplyPendingRestore());
        Assert.Null(history.GetActivity("later"));
        Assert.NotNull(new SqliteHistory(rollback).GetActivity("later"));
    }

    [Fact]
    public void RestoreCanRetryAfterRollbackPublicationFails()
    {
        using var directory = new TemporaryDirectory();
        var source = Path.Combine(directory.Path, "history.db");
        var archive = Path.Combine(directory.Path, "export.timetrace-backup");
        var history = new SqliteHistory(source);
        var backup = new HistoryBackup(source);
        backup.Export(archive);
        var start = DateTimeOffset.UtcNow;
        Assert.True(history.TryAddManualActivity("later", new(start, start.AddMinutes(5),
            TimeZoneInfo.Utc.Id, ActivityCategories.Work, "后续活动", [])));
        backup.StageRestore(archive);
        var operation = Guid.NewGuid();
        File.WriteAllText(source + ".restore-pending.id", operation.ToString("N"));
        var rollback = Path.Combine(directory.Path, $"TimeTrace-before-restore-{operation:N}.timetrace-backup");
        Directory.CreateDirectory(rollback);
        try
        {
            var failure = Record.Exception(() => backup.ApplyPendingRestore());
            Assert.True(failure is IOException or UnauthorizedAccessException);
            Assert.True(backup.HasPendingRestore);
            Assert.NotNull(history.GetActivity("later"));
        }
        finally { Directory.Delete(rollback); }

        Assert.Equal(rollback, backup.ApplyPendingRestore());
        Assert.Null(backup.ApplyPendingRestore());
        Assert.Null(history.GetActivity("later"));
        Assert.NotNull(new SqliteHistory(rollback).GetActivity("later"));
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
            Directory.Delete(Path, recursive: true);
        }
    }
}
