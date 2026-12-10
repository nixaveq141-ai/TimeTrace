using Microsoft.Data.Sqlite;
using TimeTrace.Core;

namespace TimeTrace.Storage;

public sealed partial class SqliteHistory
{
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
            SELECT start_utc, end_utc, time_zone, filter_json, template_version, body, status,
                created_utc, generated_utc, attempt_id FROM reports WHERE id = $id;
            """, ("$id", id));
        ReportRecord report;
        using (var row = select.ExecuteReader())
        {
            if (!row.Read()) return null;
            report = new ReportRecord(id, ReadUtc(row, 0), ReadUtc(row, 1), row.GetString(2),
                row.GetString(3), row.GetString(4), row.GetString(5), row.GetString(6))
            {
                CreatedAt = ReadOptionalUtc(row, 7),
                GeneratedAt = ReadOptionalUtc(row, 8),
                AttemptId = ReadOptionalText(row, 9)
            };
        }

        using var selectSources = Command(connection, transaction, """
            SELECT s.original_activity_id, s.activity_id, s.activity_revision, s.source_number, a.revision, a.summary
            FROM report_sources s LEFT JOIN activities a ON a.id = s.activity_id
            WHERE s.report_id = $id ORDER BY s.source_number, s.original_activity_id;
            """, ("$id", id));
        using var rows = selectSources.ExecuteReader();
        var sources = new List<ReportSource>();
        while (rows.Read())
        {
            var source = new ReportSource(rows.GetString(0), ReadOptionalText(rows, 1), rows.GetInt32(2));
            if (!rows.IsDBNull(3))
            {
                source = source with
                {
                    Number = rows.GetInt32(3),
                    CurrentRevision = rows.IsDBNull(4) ? null : rows.GetInt32(4),
                    CurrentSummary = ReadOptionalText(rows, 5)
                };
            }
            sources.Add(source);
        }

        return new StoredReport(report, sources);
    }

    public IReadOnlyList<ReportListItem> ListReports()
    {
        using var connection = Open();
        using var command = Command(connection, null, """
            SELECT id, start_utc, end_utc, time_zone, template_version, status, created_utc, generated_utc
            FROM reports ORDER BY COALESCE(generated_utc, created_utc, end_utc) DESC, id;
            """);
        using var rows = command.ExecuteReader();
        var reports = new List<ReportListItem>();
        while (rows.Read())
            reports.Add(new ReportListItem(rows.GetString(0), ReadUtc(rows, 1), ReadUtc(rows, 2), rows.GetString(3),
                rows.GetString(4), rows.GetString(5), ReadOptionalUtc(rows, 6), ReadOptionalUtc(rows, 7)));
        return reports;
    }

    public bool TryBeginReport(ReportRecord request, string attemptId, DateTimeOffset createdAt,
        IReadOnlyList<ReportEvidence> evidence, string? previousAttemptId = null)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var start = previousAttemptId is null
            ? Command(connection, transaction, """
                INSERT INTO reports (id, start_utc, end_utc, time_zone, filter_json, template_version,
                    body, status, created_utc, attempt_id)
                VALUES ($id, $start, $end, $zone, $filter, $template, '', $generating, $created, $attempt)
                ON CONFLICT(id) DO NOTHING;
                """, ("$id", request.Id), ("$start", request.Start.UtcTicks), ("$end", request.End.UtcTicks),
                ("$zone", request.TimeZone), ("$filter", request.FilterJson), ("$template", request.TemplateVersion),
                ("$generating", ReportStatuses.Generating), ("$created", createdAt.UtcTicks), ("$attempt", attemptId))
            : Command(connection, transaction, """
                UPDATE reports SET status = $generating, attempt_id = $attempt
                WHERE id = $id AND attempt_id = $previous AND status IN ($generating, $failed);
                """, ("$id", request.Id), ("$attempt", attemptId), ("$previous", previousAttemptId),
                ("$generating", ReportStatuses.Generating), ("$failed", ReportStatuses.Failed));
        if (start.ExecuteNonQuery() != 1) return false;

        if (previousAttemptId is not null)
        {
            using var clear = Command(connection, transaction, "DELETE FROM report_sources WHERE report_id = $id;", ("$id", request.Id));
            clear.ExecuteNonQuery();
        }

        using var source = Command(connection, transaction, """
            INSERT INTO report_sources (report_id, original_activity_id, activity_id, activity_revision, source_number)
            VALUES ($report, $activity, (SELECT id FROM activities WHERE id = $activity), $revision, $number);
            """, ("$report", request.Id), ("$activity", null), ("$revision", null), ("$number", null));
        for (var index = 0; index < evidence.Count; index++)
        {
            var activity = evidence[index].Activity;
            source.Parameters["$activity"].Value = activity.Id;
            source.Parameters["$revision"].Value = activity.Revision;
            source.Parameters["$number"].Value = index + 1;
            source.ExecuteNonQuery();
        }

        transaction.Commit();
        return true;
    }

    public bool TryFinishReport(string id, string attemptId, string? body, DateTimeOffset at)
    {
        using var connection = Open();
        using var command = Command(connection, null, """
            UPDATE reports SET body = $body, status = $status, generated_utc = $generated
            WHERE id = $id AND attempt_id = $attempt AND status = $generating;
            """, ("$id", id), ("$attempt", attemptId), ("$generating", ReportStatuses.Generating),
            ("$body", body ?? ""), ("$status", body is null ? ReportStatuses.Failed : ReportStatuses.Completed),
            ("$generated", body is null ? null : at.UtcTicks));
        return command.ExecuteNonQuery() == 1;
    }

    private static DateTimeOffset? ReadOptionalUtc(SqliteDataReader row, int ordinal) =>
        row.IsDBNull(ordinal) ? null : ReadUtc(row, ordinal);
}
