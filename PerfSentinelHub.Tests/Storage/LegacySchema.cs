namespace PerfSentinelHub.Tests.Storage;

internal static class LegacySchema
{
    // The finding tables as a build before version 22 left them, each envelope inline, for a test
    // that seeds what an older build wrote: the next boot moves the envelopes out. Run on an empty
    // database, since the envelopes already stored are dropped with their tables.
    internal const string InlineEnvelopes = """
                                            DROP TABLE finding_source_envelopes;
                                            DROP TABLE finding_envelopes;
                                            ALTER TABLE findings ADD COLUMN finding_json TEXT NOT NULL DEFAULT '{}';
                                            ALTER TABLE finding_sources ADD COLUMN finding_json TEXT;
                                            DELETE FROM schema_migrations WHERE version = 22;
                                            """;

    // A version 23 database: the links table and its version row are not there yet.
    internal const string WithoutLinks = """
                                         DROP TABLE incident_finding_links;
                                         DROP TRIGGER incident_signatures_insert;
                                         DROP TRIGGER incident_signatures_update;
                                         DROP TRIGGER incident_signatures_delete;
                                         DROP TABLE incident_signatures;
                                         DELETE FROM schema_migrations WHERE version = 24;
                                         """;

    // A version 24 database: detection_counts keyed without its grouping, no split day anywhere.
    internal const string WithoutGroupings = """
                                             DROP TABLE detection_counts;
                                             CREATE TABLE detection_counts (
                                               signature TEXT NOT NULL,
                                               source_id TEXT NOT NULL,
                                               ledger_id TEXT NOT NULL,
                                               day INTEGER NOT NULL,
                                               detections INTEGER NOT NULL,
                                               extra_io_ops INTEGER,
                                               below_threshold_passes INTEGER,
                                               PRIMARY KEY(signature, source_id, ledger_id, day)
                                             );
                                             CREATE INDEX ix_detection_counts_day ON detection_counts(day);
                                             DROP TABLE detection_split_days;
                                             ALTER TABLE detection_ledgers DROP COLUMN split;
                                             DELETE FROM schema_migrations WHERE version IN (25, 26);
                                             """;

    // A version 26 database: no Jira tables yet, no version 27 row.
    internal const string WithoutJira = """
                                        DROP TABLE jira_routes;
                                        DROP TABLE jira_links;
                                        DROP TABLE action_members;
                                        DROP TABLE jira_comments;
                                        DELETE FROM schema_migrations WHERE version = 27;
                                        """;

    // A version 28 database: correlation_episodes without the episode statistics, no version 29 row.
    internal const string WithoutCorrelationStatistics = """
                                                         ALTER TABLE correlation_episodes DROP COLUMN peak_lift;
                                                         ALTER TABLE correlation_episodes DROP COLUMN last_lift;
                                                         ALTER TABLE correlation_episodes DROP COLUMN min_q_value;
                                                         ALTER TABLE correlation_episodes DROP COLUMN last_q_value;
                                                         ALTER TABLE correlation_episodes DROP COLUMN last_approximate;
                                                         DELETE FROM schema_migrations WHERE version = 29;
                                                         """;

    // A version 29 database: source_acks without the kind, no version 30 row.
    internal const string WithoutAckKind = """
                                           ALTER TABLE source_acks DROP COLUMN kind;
                                           DELETE FROM schema_migrations WHERE version = 30;
                                           """;

    // A version 30 database: no index of the on-demand recap reports, no version 31 row.
    internal const string WithoutOnDemandRecapIndex = """
                                                      DROP INDEX ix_recap_reports_on_demand;
                                                      DELETE FROM schema_migrations WHERE version = 31;
                                                      """;
}
