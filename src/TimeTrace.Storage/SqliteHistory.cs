using Microsoft.Data.Sqlite;
using TimeTrace.Core;

namespace TimeTrace.Storage;

public sealed partial class SqliteHistory
{
    private readonly string connectionString;

    public SqliteHistory(string databasePath, int commandTimeout = 30)
    {
        var path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = commandTimeout
        }.ToString();

        using var connection = Open();
        HistorySchema.Upgrade(connection);
    }

    public bool TryAddActivity(ActivityRecord activity)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        if (!InsertActivity(connection, transaction, activity)) return false;
        transaction.Commit();
        return true;
    }

    public bool TryAddRecognition(string id, IReadOnlyList<RecognizedSample> samples)
    {
        var activity = RecognitionBatch.CreateActivity(id, samples);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        if (!InsertActivity(connection, transaction, activity)) return false;
        foreach (var sample in samples)
        {
            if (!InsertCaptureEvent(connection, transaction, sample.Source with { ActivityId = id }))
            {
                return false;
            }
        }
        transaction.Commit();
        return true;
    }

    private static bool InsertActivity(SqliteConnection connection, SqliteTransaction transaction, ActivityRecord activity)
    {
        using var insert = Command(connection, transaction, """
            INSERT INTO activities (id, start_utc, end_utc, time_zone, origin, category, summary, status, revision, is_user_revised, evidence)
            SELECT $id, $start, $end, $zone, $origin, $category, $summary, $status, $revision, $userRevised, $evidence
            WHERE NOT EXISTS (SELECT 1 FROM deleted_activities WHERE id = $id)
            ON CONFLICT(id) DO NOTHING;
            """, ("$id", activity.Id), ("$start", activity.Start.UtcTicks), ("$end", activity.End.UtcTicks),
            ("$zone", activity.TimeZone), ("$origin", activity.Origin), ("$category", activity.Category),
            ("$summary", activity.Summary), ("$status", activity.Status), ("$revision", activity.Revision),
            ("$userRevised", activity.IsUserRevised), ("$evidence", activity.Evidence));
        if (insert.ExecuteNonQuery() == 0)
        {
            return false;
        }

        InsertActivityTags(connection, transaction, activity.Id, activity.Tags);
        return true;
    }

    private static void InsertActivityTags(SqliteConnection connection, SqliteTransaction transaction,
        string activityId, IReadOnlyList<ActivityTag> tags)
    {
        foreach (var tag in tags)
        {
            using var createTag = Command(connection, transaction, """
                INSERT INTO tags (id, name, is_built_in) VALUES ($id, $name, $builtIn)
                ON CONFLICT(id) DO NOTHING;
                """, ("$id", tag.Id), ("$name", tag.Name), ("$builtIn", tag.IsBuiltIn));
            createTag.ExecuteNonQuery();
            using var link = Command(connection, transaction, """
                INSERT INTO activity_tags (activity_id, tag_id) VALUES ($activity, $tag)
                ON CONFLICT(activity_id, tag_id) DO NOTHING;
                """, ("$activity", activityId), ("$tag", tag.Id));
            link.ExecuteNonQuery();
        }

    }

    public ActivityRecord? GetActivity(string id) =>
        ReadActivities("a.id = $id", [("$id", id)]).SingleOrDefault();

    public IReadOnlyList<ActivityRecord> QueryActivities(string? category = null, string? status = null)
    {
        var filters = new List<string>();
        var parameters = new List<(string Name, object? Value)>();
        if (category is not null)
        {
            filters.Add("a.category = $category");
            parameters.Add(("$category", category));
        }

        if (status is not null)
        {
            filters.Add("a.status = $status");
            parameters.Add(("$status", status));
        }

        return ReadActivities(filters.Count == 0 ? "1 = 1" : string.Join(" AND ", filters), parameters.ToArray());
    }

    private IReadOnlyList<ActivityRecord> ReadActivities(string filter, (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        return ReadActivities(connection, null, filter, parameters);
    }

    private static IReadOnlyList<ActivityRecord> ReadActivities(SqliteConnection connection, SqliteTransaction? transaction,
        string filter, (string Name, object? Value)[] parameters)
    {
        using var select = Command(connection, transaction, $"""
            SELECT a.id, a.start_utc, a.end_utc, a.time_zone, a.origin, a.category, a.summary, a.status,
                a.revision, a.is_user_revised, t.id, t.name, t.is_built_in, a.evidence
            FROM activities a
            LEFT JOIN activity_tags link ON link.activity_id = a.id
            LEFT JOIN tags t ON t.id = link.tag_id
            WHERE {filter}
            ORDER BY a.start_utc, a.id, t.id;
            """, parameters);
        using var rows = select.ExecuteReader();
        var activities = new List<ActivityRecord>();
        ActivityRecord? activity = null;
        List<ActivityTag> tags = [];
        while (rows.Read())
        {
            var id = rows.GetString(0);
            if (activity?.Id != id)
            {
                tags = [];
                activity = new ActivityRecord(id, ReadUtc(rows, 1), ReadUtc(rows, 2), rows.GetString(3),
                    rows.GetString(4), rows.GetString(5), rows.GetString(6), rows.GetString(7), tags, rows.GetInt32(8))
                {
                    IsUserRevised = rows.GetBoolean(9),
                    Evidence = ReadOptionalText(rows, 13)
                };
                activities.Add(activity);
            }

            if (!rows.IsDBNull(10))
            {
                tags.Add(new ActivityTag(rows.GetString(10), rows.GetString(11), rows.GetBoolean(12)));
            }
        }

        return activities;
    }

    public bool TryAddCaptureEvent(CaptureEvent captureEvent)
    {
        using var connection = Open();
        return InsertCaptureEvent(connection, null, captureEvent);
    }

    private static bool InsertCaptureEvent(SqliteConnection connection, SqliteTransaction? transaction, CaptureEvent captureEvent)
    {
        using var insert = Command(connection, transaction, """
            INSERT INTO capture_events (id, occurred_utc, time_zone, type, origin, application, screen_id, reason_code, activity_id, observation_id)
            VALUES ($id, $occurred, $zone, $type, $origin, $application, $screen, $reason, $activity, $observation)
            ON CONFLICT(id) DO NOTHING;
            """, ("$id", captureEvent.Id), ("$occurred", captureEvent.OccurredAt.UtcTicks),
            ("$zone", captureEvent.TimeZone), ("$type", captureEvent.Type), ("$origin", captureEvent.Origin),
            ("$application", captureEvent.Application), ("$screen", captureEvent.ScreenId),
            ("$reason", captureEvent.ReasonCode), ("$activity", captureEvent.ActivityId), ("$observation", captureEvent.ObservationId));
        return insert.ExecuteNonQuery() != 0;
    }

    public CaptureEvent? GetCaptureEvent(string id)
    {
        using var connection = Open();
        using var select = Command(connection, null, """
            SELECT occurred_utc, time_zone, type, origin, application, screen_id, reason_code, activity_id, observation_id
            FROM capture_events WHERE id = $id;
            """, ("$id", id));
        using var row = select.ExecuteReader();
        return row.Read()
            ? new CaptureEvent(id, ReadUtc(row, 0), row.GetString(1), row.GetString(2), row.GetString(3),
                ReadOptionalText(row, 4), ReadOptionalText(row, 5), ReadOptionalText(row, 6))
                { ActivityId = ReadOptionalText(row, 7), ObservationId = ReadOptionalText(row, 8) }
            : null;
    }

    public IReadOnlyList<ActivityRecord> GetRecentRecognition(string application, DateTimeOffset before) =>
        ReadActivities("""
            a.id IN (
                SELECT a2.id FROM activities a2
                WHERE a2.start_utc >= $since AND a2.start_utc < $before AND a2.status = $completed
                  AND EXISTS (SELECT 1 FROM capture_events e
                      WHERE e.activity_id = a2.id AND e.application = $application AND e.type = $sample)
                ORDER BY a2.start_utc DESC, a2.id DESC LIMIT 3
            )
            """, [("$application", application), ("$since", before.AddMinutes(-15).UtcTicks), ("$before", before.UtcTicks),
                ("$completed", ActivityStatuses.Completed), ("$sample", CaptureEventTypes.Sample)]);

    public IReadOnlyList<string> GetRecognitionSourceIds(string activityId)
    {
        using var connection = Open();
        using var select = Command(connection, null,
            "SELECT id FROM capture_events WHERE activity_id = $id ORDER BY occurred_utc, id;", ("$id", activityId));
        using var rows = select.ExecuteReader();
        var sources = new List<string>();
        while (rows.Read()) sources.Add(rows.GetString(0));
        return sources;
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

    private static string? ReadOptionalText(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : reader.GetString(column);
}
