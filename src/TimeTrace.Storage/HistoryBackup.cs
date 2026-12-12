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

    public bool HasPendingRestore => File.Exists(Pending);

    public void Export(string destination)
    {
        var path = Path.GetFullPath(destination);
        if (!Path.GetExtension(path).Equals(".timetrace-backup", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("备份文件必须使用 .timetrace-backup 扩展名。");
        WriteSnapshot(database, path, overwrite: true);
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
            File.Move(temporary, Pending, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public void CancelRestore() => File.Delete(Pending);

    // Call after acquiring the application instance lock, before opening the activity store.
    public string? ApplyPendingRestore()
    {
        if (!HasPendingRestore) return null;
        var operation = Guid.NewGuid().ToString("N");
        var inputPath = database + $".restore-{operation}.timetrace-backup";
        File.Move(Pending, inputPath);

        var rollback = File.Exists(database)
            ? Path.Combine(Path.GetDirectoryName(database)!, $"TimeTrace-before-restore-{operation}.timetrace-backup") : null;
        using (var input = Connect(inputPath, SqliteOpenMode.ReadOnly))
        {
            Validate(input);
            if (rollback is not null) WriteSnapshot(database, rollback, overwrite: false);
            using var output = Connect(database, SqliteOpenMode.ReadWriteCreate);
            input.BackupDatabase(output);
        }
        try { File.Delete(inputPath); }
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
