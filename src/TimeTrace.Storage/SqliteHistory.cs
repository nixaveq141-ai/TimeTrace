using Microsoft.Data.Sqlite;
using TimeTrace.Core;

namespace TimeTrace.Storage;

public sealed class SqliteHistory
{
    private readonly string connectionString;

    public SqliteHistory(string databasePath)
    {
        var path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            Pooling = false
        }.ToString();

        using var connection = Open();
        HistorySchema.Upgrade(connection);
    }

    public bool TryAddActivity(ActivityRecord activity)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var insert = Command(connection, transaction, """
            INSERT INTO activities (id, start_utc, end_utc, time_zone, origin, category, summary, status, revision)
            VALUES ($id, $start, $end, $zone, $origin, $category, $summary, $status, $revision)
            ON CONFLICT(id) DO NOTHING;
            """, ("$id", activity.Id), ("$start", activity.Start.UtcTicks), ("$end", activity.End.UtcTicks),
            ("$zone", activity.TimeZone), ("$origin", activity.Origin), ("$category", activity.Category),
            ("$summary", activity.Summary), ("$status", activity.Status), ("$revision", activity.Revision));
        if (insert.ExecuteNonQuery() == 0)
        {
            return false;
        }

        foreach (var tag in activity.Tags)
        {
            using var createTag = Command(connection, transaction, """
                INSERT INTO tags (id, name, is_built_in) VALUES ($id, $name, $builtIn)
                ON CONFLICT(id) DO NOTHING;
                """, ("$id", tag.Id), ("$name", tag.Name), ("$builtIn", tag.IsBuiltIn));
            createTag.ExecuteNonQuery();
            using var link = Command(connection, transaction, """
                INSERT INTO activity_tags (activity_id, tag_id) VALUES ($activity, $tag)
                ON CONFLICT(activity_id, tag_id) DO NOTHING;
                """, ("$activity", activity.Id), ("$tag", tag.Id));
            link.ExecuteNonQuery();
        }

        transaction.Commit();
        return true;
    }

    public ActivityRecord? GetActivity(string id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        var tags = new List<ActivityTag>();
        using var select = Command(connection, transaction, """
            SELECT start_utc, end_utc, time_zone, origin, category, summary, status, revision
            FROM activities WHERE id = $id;
            """, ("$id", id));
        ActivityRecord activity;
        using (var row = select.ExecuteReader())
        {
            if (!row.Read()) return null;
            activity = new ActivityRecord(id, ReadUtc(row, 0), ReadUtc(row, 1), row.GetString(2),
                row.GetString(3), row.GetString(4), row.GetString(5), row.GetString(6), tags, row.GetInt32(7));
        }

        using var selectTags = Command(connection, transaction, """
            SELECT t.id, t.name, t.is_built_in FROM tags t
            JOIN activity_tags a ON a.tag_id = t.id WHERE a.activity_id = $id ORDER BY t.id;
            """, ("$id", id));
        using var rows = selectTags.ExecuteReader();
        while (rows.Read()) tags.Add(new ActivityTag(rows.GetString(0), rows.GetString(1), rows.GetBoolean(2)));
        return activity;
    }

    public bool DeleteActivity(string id)
    {
        using var connection = Open();
        using var command = Command(connection, null, "DELETE FROM activities WHERE id = $id;", ("$id", id));
        return command.ExecuteNonQuery() != 0;
    }

    public bool TryAddReport(ReportRecord report, IEnumerable<string> activityIds)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var insert = Command(connection, transaction, """
            INSERT INTO reports (id, start_utc, end_utc, time_zone, filter_json, template_version, body, status)
            VALUES ($id, $start, $end, $zone, $filter, $template, $body, $status)
            ON CONFLICT(id) DO NOTHING;
            """, ("$id", report.Id), ("$start", report.Start.UtcTicks), ("$end", report.End.UtcTicks),
            ("$zone", report.TimeZone), ("$filter", report.FilterJson), ("$template", report.TemplateVersion),
            ("$body", report.Body), ("$status", report.Status));
        if (insert.ExecuteNonQuery() == 0)
        {
            return false;
        }

        foreach (var activityId in activityIds.Distinct(StringComparer.Ordinal))
        {
            using var link = Command(connection, transaction, """
                INSERT INTO report_sources (report_id, original_activity_id, activity_id, activity_revision)
                SELECT $report, id, id, revision FROM activities WHERE id = $activity;
                """, ("$report", report.Id), ("$activity", activityId));
            if (link.ExecuteNonQuery() != 1)
            {
                throw new InvalidOperationException("A source activity no longer exists.");
            }
        }

        transaction.Commit();
        return true;
    }

    public StoredReport? GetReport(string id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: true);
        using var select = Command(connection, transaction, """
            SELECT start_utc, end_utc, time_zone, filter_json, template_version, body, status
            FROM reports WHERE id = $id;
            """, ("$id", id));
        ReportRecord report;
        using (var row = select.ExecuteReader())
        {
            if (!row.Read()) return null;
            report = new ReportRecord(id, ReadUtc(row, 0), ReadUtc(row, 1), row.GetString(2),
                row.GetString(3), row.GetString(4), row.GetString(5), row.GetString(6));
        }

        using var selectSources = Command(connection, transaction, """
            SELECT original_activity_id, activity_id, activity_revision FROM report_sources
            WHERE report_id = $id ORDER BY original_activity_id;
            """, ("$id", id));
        using var rows = selectSources.ExecuteReader();
        var sources = new List<ReportSource>();
        while (rows.Read())
        {
            sources.Add(new ReportSource(rows.GetString(0), rows.IsDBNull(1) ? null : rows.GetString(1), rows.GetInt32(2)));
        }

        return new StoredReport(report, sources);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction,
        string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
        return command;
    }

    private static DateTimeOffset ReadUtc(SqliteDataReader reader, int column) =>
        new(reader.GetInt64(column), TimeSpan.Zero);
}
