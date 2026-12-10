using Microsoft.Data.Sqlite;

namespace TimeTrace.Storage;

internal static class HistorySchema
{
    internal const int LatestVersion = 8;

    private static readonly string[][] Migrations =
    [
        [
            """
            CREATE TABLE activities (
                id TEXT PRIMARY KEY NOT NULL,
                start_utc INTEGER NOT NULL, end_utc INTEGER NOT NULL CHECK (end_utc >= start_utc),
                time_zone TEXT NOT NULL, origin TEXT NOT NULL, category TEXT NOT NULL,
                summary TEXT NOT NULL, status TEXT NOT NULL
            );
            """,
            """
            CREATE TABLE tags (
                id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, is_built_in INTEGER NOT NULL
            );
            """,
            """
            CREATE TABLE activity_tags (
                activity_id TEXT NOT NULL REFERENCES activities(id) ON DELETE CASCADE,
                tag_id TEXT NOT NULL REFERENCES tags(id),
                PRIMARY KEY (activity_id, tag_id)
            );
            """,
            """
            CREATE TABLE reports (
                id TEXT PRIMARY KEY NOT NULL,
                start_utc INTEGER NOT NULL, end_utc INTEGER NOT NULL CHECK (end_utc >= start_utc),
                time_zone TEXT NOT NULL, filter_json TEXT NOT NULL, template_version TEXT NOT NULL,
                body TEXT NOT NULL, status TEXT NOT NULL
            );
            """,
            """
            CREATE TABLE report_sources (
                report_id TEXT NOT NULL REFERENCES reports(id) ON DELETE CASCADE,
                original_activity_id TEXT NOT NULL,
                activity_id TEXT REFERENCES activities(id) ON DELETE SET NULL,
                PRIMARY KEY (report_id, original_activity_id)
            );
            """,
            "CREATE INDEX report_sources_activity ON report_sources(activity_id);"
        ],
        [
            "ALTER TABLE activities ADD COLUMN revision INTEGER NOT NULL DEFAULT 1 CHECK (revision >= 1);",
            "ALTER TABLE report_sources ADD COLUMN activity_revision INTEGER NOT NULL DEFAULT 1 CHECK (activity_revision >= 1);"
        ],
        [
            """
            ALTER TABLE activities ADD COLUMN is_user_revised INTEGER NOT NULL DEFAULT 0
                CHECK (is_user_revised IN (0, 1));
            """,
            """
            CREATE TABLE capture_events (
                id TEXT PRIMARY KEY NOT NULL, occurred_utc INTEGER NOT NULL, time_zone TEXT NOT NULL,
                type TEXT NOT NULL, origin TEXT NOT NULL, application TEXT, screen_id TEXT, reason_code TEXT
            );
            """,
            "CREATE INDEX activities_by_category ON activities(category, start_utc, id);",
            "CREATE INDEX activities_by_status ON activities(status, start_utc, id);"
        ],
        [
            "ALTER TABLE activities ADD COLUMN evidence TEXT;",
            "ALTER TABLE capture_events ADD COLUMN activity_id TEXT REFERENCES activities(id) ON DELETE SET NULL;",
            "CREATE INDEX capture_events_activity ON capture_events(activity_id, occurred_utc, id);",
            "CREATE INDEX capture_events_recent_application ON capture_events(application, occurred_utc DESC);"
        ],
        [
            """
            CREATE TABLE timeline_observations (
                id TEXT PRIMARY KEY NOT NULL, start_utc INTEGER NOT NULL, end_utc INTEGER NOT NULL CHECK(end_utc >= start_utc),
                time_zone TEXT NOT NULL, status TEXT NOT NULL, application TEXT
            );
            """,
            "CREATE INDEX timeline_observations_end ON timeline_observations(end_utc);",
            "ALTER TABLE capture_events ADD COLUMN observation_id TEXT REFERENCES timeline_observations(id);",
            "CREATE INDEX capture_events_observation ON capture_events(observation_id, occurred_utc);"
        ],
        [
            "CREATE TABLE deleted_activities (id TEXT PRIMARY KEY NOT NULL);",
            "ALTER TABLE capture_events ADD COLUMN suppress_coverage INTEGER NOT NULL DEFAULT 0;"
        ],
        [
            "ALTER TABLE reports ADD COLUMN created_utc INTEGER;",
            "ALTER TABLE reports ADD COLUMN generated_utc INTEGER;",
            "ALTER TABLE reports ADD COLUMN attempt_id TEXT;",
            "ALTER TABLE report_sources ADD COLUMN source_number INTEGER CHECK (source_number > 0);",
            "CREATE UNIQUE INDEX report_sources_number ON report_sources(report_id, source_number);"
        ],
        [
            "ALTER TABLE reports ADD COLUMN title TEXT;"
        ]
    ];

    internal static void Upgrade(SqliteConnection connection, int targetVersion = LatestVersion)
    {
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";
        var currentVersion = (long)command.ExecuteScalar()!;
        if (currentVersion < 0 || currentVersion > targetVersion)
        {
            throw new InvalidOperationException($"Unsupported TimeTrace database schema version {currentVersion}.");
        }

        for (var version = (int)currentVersion; version < targetVersion; version++)
        {
            foreach (var statement in Migrations[version])
            {
                command.CommandText = statement;
                command.ExecuteNonQuery();
            }
            command.CommandText = $"PRAGMA user_version = {version + 1};";
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }
}
