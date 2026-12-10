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
            INSERT INTO reports (id, start_utc, end_utc, time_zone, filter_json, template_version, body, status, title)
            VALUES ($id, $start, $end, $zone, $filter, $template, $body, $status, $title)
            ON CONFLICT(id) DO NOTHING;
            """, ("$id", report.Id), ("$start", report.Start.UtcTicks), ("$end", report.End.UtcTicks),
            ("$zone", report.TimeZone), ("$filter", report.FilterJson), ("$template", report.TemplateVersion),
            ("$body", report.Body), ("$status", report.Status), ("$title", report.Title));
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
                created_utc, generated_utc, attempt_id, title FROM reports WHERE id = $id;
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
                AttemptId = ReadOptionalText(row, 9),
                Title = ReadOptionalText(row, 10)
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

    public IReadOnlyList<ReportListItem> ListReports(ReportHistoryQuery? query = null)
    {
        query ??= new ReportHistoryQuery();
        using var connection = Open();
        connection.CreateFunction<string?, string?, string, bool>("report_matches_keyword", (title, body, keyword) =>
            title?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true ||
            body?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true, isDeterministic: true);
        using var command = Command(connection, null, """
            SELECT id, start_utc, end_utc, time_zone, template_version, status, created_utc, generated_utc, title
            FROM reports
            WHERE ($start IS NULL OR end_utc > $start OR (end_utc = start_utc AND start_utc = $start))
              AND ($end IS NULL OR start_utc < $end)
              AND ($template IS NULL OR template_version = $template)
              AND ($status IS NULL OR status = $status)
              AND ($keyword IS NULL OR report_matches_keyword(title, body, $keyword))
            ORDER BY COALESCE(generated_utc, created_utc, end_utc) DESC, id;
            """, ("$start", query.Start?.UtcTicks), ("$end", query.End?.UtcTicks), ("$template", query.TemplateVersion),
            ("$status", query.Status), ("$keyword", string.IsNullOrWhiteSpace(query.Keyword) ? null : query.Keyword.Trim()));
        using var rows = command.ExecuteReader();
        var reports = new List<ReportListItem>();
        while (rows.Read())
            reports.Add(new ReportListItem(rows.GetString(0), ReadUtc(rows, 1), ReadUtc(rows, 2), rows.GetString(3),
                rows.GetString(4), rows.GetString(5), ReadOptionalUtc(rows, 6), ReadOptionalUtc(rows, 7))
            { Title = ReadOptionalText(rows, 8) });
        return reports;
    }

    public bool TryEditReport(ReportRecord original, string title, string body)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 120 || title.Contains('\r') || title.Contains('\n'))
            throw new ArgumentException("请输入 1 至 120 个字符的单行标题。", nameof(title));
        ArgumentException.ThrowIfNullOrWhiteSpace(body);

        using var connection = Open();
        using var command = Command(connection, null, """
            UPDATE reports SET title = $title, body = $body
            WHERE id = $id AND status = $completed AND title IS $originalTitle AND body = $originalBody;
            """, ("$id", original.Id), ("$title", title.Trim()), ("$body", body), ("$completed", ReportStatuses.Completed),
            ("$originalTitle", original.Title), ("$originalBody", original.Body));
        return command.ExecuteNonQuery() == 1;
    }

    public bool TryDeleteReport(ReportRecord original)
    {
        using var connection = Open();
        using var command = Command(connection, null, """
            DELETE FROM reports
            WHERE id = $id AND status = $status AND attempt_id IS $attempt AND title IS $title AND body = $body;
            """, ("$id", original.Id), ("$status", original.Status), ("$attempt", original.AttemptId),
            ("$title", original.Title), ("$body", original.Body));
        return command.ExecuteNonQuery() == 1;
    }

    public bool TryBeginReport(ReportRecord request, string attemptId, DateTimeOffset createdAt,
        IReadOnlyList<ReportEvidence> evidence, string? previousAttemptId = null)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var start = previousAttemptId is null
            ? Command(connection, transaction, """
                INSERT INTO reports (id, start_utc, end_utc, time_zone, filter_json, template_version,
                    body, status, created_utc, attempt_id, title)
                VALUES ($id, $start, $end, $zone, $filter, $template, '', $generating, $created, $attempt, $title)
                ON CONFLICT(id) DO NOTHING;
                """, ("$id", request.Id), ("$start", request.Start.UtcTicks), ("$end", request.End.UtcTicks),
                ("$zone", request.TimeZone), ("$filter", request.FilterJson), ("$template", request.TemplateVersion),
                ("$generating", ReportStatuses.Generating), ("$created", createdAt.UtcTicks), ("$attempt", attemptId), ("$title", request.Title))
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
