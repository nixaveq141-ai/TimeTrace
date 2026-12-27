using Microsoft.Data.Sqlite;

namespace TimeTrace.Storage;

public sealed class HistoryBackup(string databasePath)
{
    private const int BackupId = 0x54545243;
    private const string ReadSchema = """
        SELECT group_concat(sql, char(10)) FROM
          (SELECT sql FROM sqlite_schema WHERE sql IS NOT NULL ORDER BY type, name);
        """;
    private static readonly Lazy<object?> ExpectedSchema = new(() =>
    {
        using var reference = Connect(":memory:", SqliteOpenMode.Memory);
        HistorySchema.Upgrade(reference);
        return Execute(reference, ReadSchema);
    });
    private readonly string database = Path.GetFullPath(databasePath);
    private string Pending => database + ".restore-pending";
    private string RestoreId => Pending + ".id";

    public bool HasPendingRestore => File.Exists(Pending);

    public void Export(string destination)
    {
        var path = Path.GetFullPath(destination);
        if (!Path.GetExtension(path).Equals(".timetrace-backup", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("备份文件必须使用 .timetrace-backup 扩展名。");
        WriteSnapshot(database, path, overwrite: true);
    }

    public void ArchiveAndPrune(string destination, DateTimeOffset cutoff)
    {
        using var connection = Connect(database, SqliteOpenMode.ReadWrite);
        Execute(connection, "PRAGMA foreign_keys = ON;");
        // A reserved SQLite write lock blocks other writers while the separate backup connection reads.
        using var transaction = connection.BeginTransaction(deferred: false);
        Export(destination);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM reports WHERE end_utc < $cut;
            DELETE FROM capture_events WHERE occurred_utc < $cut;
            DELETE FROM activities WHERE end_utc < $cut;
            DELETE FROM timeline_observations WHERE end_utc < $cut AND NOT EXISTS
              (SELECT 1 FROM capture_events WHERE observation_id=timeline_observations.id);
            """;
        command.Parameters.AddWithValue("$cut", cutoff.UtcTicks);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public void StageRestore(string source)
    {
        var path = Path.GetFullPath(source);
        Directory.CreateDirectory(Path.GetDirectoryName(database)!);
        var temporary = Pending + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var input = Connect(path, SqliteOpenMode.ReadOnly))
            {
                Validate(input);
                using var output = Connect(temporary, SqliteOpenMode.ReadWriteCreate);
                input.BackupDatabase(output);
                Validate(output);
            }
            File.Delete(RestoreId);
            File.Move(temporary, Pending, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public void CancelRestore()
    {
        File.Delete(Pending);
        File.Delete(RestoreId);
    }

    // Call after acquiring the application instance lock, before opening the activity store.
    public string? ApplyPendingRestore()
    {
        if (!HasPendingRestore) return null;
        using (var input = Connect(Pending, SqliteOpenMode.ReadOnly))
        {
            Validate(input);
        }

        string? rollback = null;
        if (File.Exists(database))
        {
            if (!File.Exists(RestoreId))
            {
                var temporary = RestoreId + ".tmp";
                File.WriteAllText(temporary, Guid.NewGuid().ToString("N"));
                File.Move(temporary, RestoreId);
            }
            if (!Guid.TryParseExact(File.ReadAllText(RestoreId), "N", out var operation))
                throw new InvalidDataException("无法读取待恢复任务状态。");
            rollback = Path.Combine(Path.GetDirectoryName(database)!, $"TimeTrace-before-restore-{operation:N}.timetrace-backup");
            if (!File.Exists(rollback)) WriteSnapshot(database, rollback, overwrite: false);

            // Close SQLite and settle any journal before replacing the standalone database file.
            using var current = Connect(database, SqliteOpenMode.ReadWrite);
            if (!Equals(Execute(current, "PRAGMA journal_mode = DELETE;"), "delete"))
                throw new IOException("无法关闭历史数据库日志。");
        }
        if (File.Exists(database + "-wal") || File.Exists(database + "-shm") || File.Exists(database + "-journal"))
            throw new IOException("历史数据库仍有活动日志。");

        // The same-directory rename replaces the database and consumes the pending snapshot together.
        File.Move(Pending, database, overwrite: true);
        try { File.Delete(RestoreId); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return rollback ?? "";
    }

    private static void WriteSnapshot(string source, string destination, bool overwrite)
    {
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var input = Connect(source, SqliteOpenMode.ReadOnly))
            using (var output = Connect(temporary, SqliteOpenMode.ReadWriteCreate))
            {
                input.BackupDatabase(output);
                Execute(output, $"PRAGMA application_id = {BackupId};");
                Validate(output);
            }
            File.Move(temporary, destination, overwrite);
        }
        finally { File.Delete(temporary); }
    }

    private static SqliteConnection Connect(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            Execute(connection, "PRAGMA trusted_schema = OFF;");
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static void Validate(SqliteConnection connection)
    {
        if (Execute(connection, "PRAGMA application_id;") is not long id || id != BackupId ||
            Execute(connection, "PRAGMA user_version;") is not long version || version != HistorySchema.LatestVersion ||
            !Equals(Execute(connection, ReadSchema), ExpectedSchema.Value) ||
            !Equals(Execute(connection, "PRAGMA quick_check;"), "ok") ||
            Execute(connection, "PRAGMA foreign_key_check;") is not null)
            throw new InvalidDataException("无法验证备份，或该备份的数据库版本与当前版本不同。");
    }

    private static object? Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
