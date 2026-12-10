using TimeTrace.Core;

namespace TimeTrace.Storage;

public sealed partial class SqliteHistory
{
    public void SaveTimelineObservations(IReadOnlyList<TimelineObservation> observations)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        foreach (var observation in observations)
        {
            using var command = Command(connection, transaction, """
                INSERT INTO timeline_observations (id, start_utc, end_utc, time_zone, status, application)
                VALUES ($id, $start, $end, $zone, $status, $application)
                ON CONFLICT(id) DO UPDATE SET end_utc = MAX(end_utc, excluded.end_utc);
                """, ("$id", observation.Id), ("$start", observation.Start.UtcTicks), ("$end", observation.End.UtcTicks),
                ("$zone", observation.TimeZone), ("$status", observation.Status), ("$application", observation.Application));
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public TimelineDay GetTimelineDay(DateOnly date, TimeZoneInfo zone) => ReadTimeline(date, zone, includeActivities: false).Day;

    public ActivityDay GetActivityDay(DateOnly date, TimeZoneInfo zone) => ReadTimeline(date, zone, includeActivities: true);

    public TodayOverview GetTodayOverview(DateTimeOffset now, TimeZoneInfo zone)
    {
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var (start, _) = TimelineStatistics.GetDayRange(date, zone);
        return TodayOverview.Create(ReadTimeline(date, zone, includeActivities: true, cutoff: now), start, now);
    }

    private ActivityDay ReadTimeline(DateOnly date, TimeZoneInfo zone, bool includeActivities, DateTimeOffset? cutoff = null)
    {
        var (start, end) = TimelineStatistics.GetDayRange(date, zone);
        if (cutoff is { } limit && limit < end) end = limit < start ? start : limit;
        var (observations, anchors, activities) = ReadTimelineEvidence(start, end, includeActivities, allowLeading: cutoff is null);
        var day = new TimelineDay(date, TimelineStatistics.Project(start, end, observations, anchors, activities));
        return new ActivityDay(day, activities, includeActivities && cutoff is null
            ? TimelineStatistics.Project(start, end, observations, anchors, activities, mergeActivities: false) : []);
    }

    public ReportPreview GetReportPreview(ReportRange range, string? category = null, string? tagId = null, bool? includePending = null)
    {
        var (observations, anchors, activities) = ReadTimelineEvidence(range.Start, range.End, includePoints: true, allowLeading: true);
        var slices = TimelineStatistics.Project(range.Start, range.End, observations, anchors, activities, mergeActivities: false);
        return ReportPreview.Create(range, activities, slices, category, tagId, includePending ?? category is null);
    }

    private (List<TimelineObservation> Observations, List<TimelineAnchor> Anchors, IReadOnlyList<ActivityRecord> Activities)
        ReadTimelineEvidence(DateTimeOffset start, DateTimeOffset end, bool includePoints, bool allowLeading)
    {
        using var connection = Open();
        using var read = connection.BeginTransaction(deferred: true);
        (string Name, object? Value)[] range = [("$start", start.UtcTicks), ("$end", end.UtcTicks)];
        var observations = new List<TimelineObservation>();
        using (var command = Command(connection, read, """
            SELECT id, start_utc, end_utc, time_zone, status, application
            FROM timeline_observations WHERE start_utc < $end AND end_utc > $start;
            """, range))
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read())
                observations.Add(new TimelineObservation(rows.GetString(0), ReadUtc(rows, 1), ReadUtc(rows, 2),
                    rows.GetString(3), rows.GetString(4), ReadOptionalText(rows, 5)));
        }

        const string anchorFilter = """
            FROM capture_events e JOIN timeline_observations o ON o.id = e.observation_id
            WHERE o.end_utc > $start AND o.start_utc < $end AND e.occurred_utc >= $since AND e.occurred_utc < $anchorEnd
            """;
        var since = new DateTimeOffset(Math.Max(0, start.UtcTicks - TimelineStatistics.MaximumEvidenceAge.Ticks), TimeSpan.Zero);
        var anchorEnd = allowLeading
            ? Math.Min(DateTimeOffset.MaxValue.UtcTicks, end.UtcTicks + TimelineStatistics.MaximumLeadingEstimate.Ticks)
            : end.UtcTicks;
        var anchorRange = range.Append(("$since", (object?)since.UtcTicks))
            .Append(("$anchorEnd", anchorEnd)).ToArray();
        var pointFilter = includePoints ? " OR (a.start_utc = a.end_utc AND a.start_utc >= $start AND a.start_utc < $end)" : "";
        var activities = ReadActivities(connection, read, """
            (a.end_utc > a.start_utc AND a.start_utc < $end AND a.end_utc > $start) OR
            a.id IN (SELECT e.activity_id
            """ + "\n" + anchorFilter + ")" + pointFilter, anchorRange);
        var byId = activities.ToDictionary(activity => activity.Id, StringComparer.Ordinal);
        var anchors = new List<TimelineAnchor>();
        using (var command = Command(connection, read,
            "SELECT e.observation_id, MIN(e.occurred_utc), e.activity_id, e.reason_code, e.suppress_coverage\n" + anchorFilter + """

            AND (e.activity_id IS NOT NULL OR e.suppress_coverage = 1 OR e.reason_code IN ('PrivacyBlocked', 'CaptureFailed'))
            GROUP BY e.observation_id, e.activity_id, CASE WHEN e.activity_id IS NULL THEN e.id END;
            """, anchorRange))
        using (var rows = command.ExecuteReader())
        {
            while (rows.Read())
            {
                if (ReadOptionalText(rows, 2) is { } id && byId.TryGetValue(id, out var activity))
                    anchors.Add(new TimelineAnchor(rows.GetString(0), ReadUtc(rows, 1), activity.Status, activity,
                        ReadOptionalText(rows, 3) == "ScheduledForeground"));
                else if (rows.GetBoolean(4))
                    anchors.Add(new TimelineAnchor(rows.GetString(0), ReadUtc(rows, 1), ActivityStatuses.Unknown));
                else if (ReadOptionalText(rows, 3) is ActivityStatuses.PrivacyBlocked or ActivityStatuses.CaptureFailed)
                    anchors.Add(new TimelineAnchor(rows.GetString(0), ReadUtc(rows, 1), rows.GetString(3)));
            }
        }

        return (observations, anchors, activities);
    }
}
