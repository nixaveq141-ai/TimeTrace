using TimeTrace.Core;

namespace TimeTrace.Storage;

public sealed partial class SqliteHistory
{
    public bool TryAddManualActivity(string id, ActivityChanges changes)
    {
        changes.Validate(allowPoint: false);
        return TryAddActivity(new ActivityRecord(id, changes.Start, changes.End, changes.TimeZone,
            ActivityOrigins.Manual, changes.Category, changes.Summary.Trim(), changes.Status, changes.Tags));
    }

    public bool TryReviseActivity(string id, int expectedRevision, ActivityChanges changes)
    {
        changes.Validate(allowPoint: true);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var update = Command(connection, transaction, """
            UPDATE activities SET start_utc = $start, end_utc = $end, time_zone = $zone, category = $category,
                summary = $summary, status = $status, is_user_revised = 1, revision = revision + 1
            WHERE id = $id AND revision = $expected
              AND ($end > $start OR (end_utc = start_utc AND start_utc = $start));
            """, ("$id", id), ("$expected", expectedRevision), ("$start", changes.Start.UtcTicks),
            ("$end", changes.End.UtcTicks), ("$zone", changes.TimeZone), ("$category", changes.Category),
            ("$summary", changes.Summary.Trim()), ("$status", changes.Status));
        if (update.ExecuteNonQuery() != 1) return false;

        using var clear = Command(connection, transaction, "DELETE FROM activity_tags WHERE activity_id = $id;", ("$id", id));
        clear.ExecuteNonQuery();
        InsertActivityTags(connection, transaction, id, changes.Tags);
        transaction.Commit();
        return true;
    }

    public bool TryDeleteActivity(string id, int expectedRevision)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var remember = Command(connection, transaction, """
            INSERT INTO deleted_activities (id) SELECT id FROM activities WHERE id = $id AND revision = $expected;
            """, ("$id", id), ("$expected", expectedRevision));
        if (remember.ExecuteNonQuery() != 1) return false;

        using var suppress = Command(connection, transaction, """
            UPDATE capture_events SET suppress_coverage = 1 WHERE activity_id = $id;
            """, ("$id", id));
        suppress.ExecuteNonQuery();
        using var delete = Command(connection, transaction, "DELETE FROM activities WHERE id = $id;", ("$id", id));
        delete.ExecuteNonQuery();
        transaction.Commit();
        return true;
    }
}
