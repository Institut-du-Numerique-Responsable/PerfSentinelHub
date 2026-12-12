using Microsoft.Data.Sqlite;

namespace PerfSentinelHub.Storage;

// Frozen recap reports and the deliveries that carry them out. A report row is written once,
// together with its delivery rows, and only the delivery rows change afterwards.
public sealed partial class HubDatabase
{
    private const string SelectRecapSummary = """
                                              SELECT id, subscription, period_kind, period_from, period_to, views,
                                                     complete, nothing_moved, created_by, generated_at_ms, language
                                              FROM recap_reports
                                              """;

    private const string SelectRecapDeliveries = """
                                                 SELECT id, report_id, channel, target, state, attempts,
                                                        last_attempt_ms, next_attempt_ms, last_status
                                                 FROM recap_deliveries
                                                 """;

    /// <summary>Stores a report and its pending deliveries, due at once.</summary>
    public Task<bool> InsertRecapReportAsync(
        RecapReportRecord report,
        IReadOnlyList<(string Channel, string Target)> deliveries,
        CancellationToken cancellationToken)
    {
        return InsertRecapReportAsync(report, deliveries, report.Summary.GeneratedAtMs, cancellationToken);
    }

    /// <summary>
    ///     Stores a report and its pending deliveries, due at dueAtMs, in one transaction. False when
    ///     the subscription already holds a report for that cadence and period: nothing is written.
    ///     It waits for the write lock even from a request: the report it stores can take minutes to
    ///     compute, and giving up would throw that work away.
    /// </summary>
    public Task<bool> InsertRecapReportAsync(
        RecapReportRecord report,
        IReadOnlyList<(string Channel, string Target)> deliveries,
        long dueAtMs,
        CancellationToken cancellationToken)
    {
        return WriteTransactionAsync(false, async (connection, transaction) =>
        {
            if (!await InsertRecapReportRowAsync(connection, transaction, report, cancellationToken))
                return false;
            foreach (var (channel, target) in deliveries)
                await InsertRecapDeliveryRowAsync(
                    connection, transaction, report.Summary, channel, target, dueAtMs, cancellationToken);
            return true;
        }, cancellationToken);
    }

    private static async Task<bool> InsertRecapReportRowAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RecapReportRecord report,
        CancellationToken cancellationToken)
    {
        var summary = report.Summary;
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
                              INSERT INTO recap_reports(
                                id, subscription, period_kind, period_from, period_to, views, complete,
                                nothing_moved, created_by, created_by_subject, generated_at_ms, snapshot_json, language)
                              VALUES ($id, $subscription, $kind, $from, $to, $views, $complete,
                                      $nothing_moved, $created_by, $created_by_subject, $generated_at_ms, $snapshot,
                                      $language)
                              ON CONFLICT DO NOTHING;
                              """;
        command.Parameters.AddWithValue("$id", summary.Id);
        command.Parameters.AddWithValue("$subscription", Nullable(summary.Subscription));
        command.Parameters.AddWithValue("$kind", summary.PeriodKind);
        command.Parameters.AddWithValue("$from", summary.PeriodFrom);
        command.Parameters.AddWithValue("$to", summary.PeriodTo);
        command.Parameters.AddWithValue("$views", string.Join(',', summary.Views));
        command.Parameters.AddWithValue("$complete", summary.Complete);
        command.Parameters.AddWithValue("$nothing_moved", summary.NothingMoved);
        command.Parameters.AddWithValue("$created_by", Nullable(summary.CreatedBy));
        command.Parameters.AddWithValue("$created_by_subject", Nullable(report.CreatorSubject));
        command.Parameters.AddWithValue("$generated_at_ms", summary.GeneratedAtMs);
        command.Parameters.AddWithValue("$snapshot", report.SnapshotJson);
        command.Parameters.AddWithValue("$language", summary.Language);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static async Task InsertRecapDeliveryRowAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RecapReportSummary report,
        string channel,
        string target,
        long dueAtMs,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
                              INSERT INTO recap_deliveries(
                                id, report_id, channel, target, state, created_at_ms, next_attempt_ms)
                              VALUES ($id, $report_id, $channel, $target, $state, $at_ms, $due_ms);
                              """;
        command.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("N"));
        command.Parameters.AddWithValue("$report_id", report.Id);
        command.Parameters.AddWithValue("$channel", channel);
        command.Parameters.AddWithValue("$target", target);
        command.Parameters.AddWithValue("$state", DeliveryStates.Pending);
        command.Parameters.AddWithValue("$at_ms", report.GeneratedAtMs);
        command.Parameters.AddWithValue("$due_ms", dueAtMs);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    ///     Drops a creator's on-demand reports other than <c>$new</c> past the newest <c>$keep</c>, by
    ///     subject when the caller has one. Each form finds them in ix_recap_reports_on_demand alone, so no
    ///     snapshot is read. Reports of the same millisecond part on their id, an arbitrary but stable order.
    /// </summary>
    internal const string TrimOnDemandBySubjectSql = """
                                                     DELETE FROM recap_reports WHERE id IN (
                                                       SELECT id FROM recap_reports
                                                       WHERE subscription IS NULL AND created_by_subject = $subject AND id <> $new
                                                       ORDER BY generated_at_ms DESC, id DESC
                                                       LIMIT -1 OFFSET $keep);
                                                     """;

    /// <summary>The same, by the name a Hub without sign-in knows the creator by.</summary>
    internal const string TrimOnDemandByNameSql = """
                                                  DELETE FROM recap_reports WHERE id IN (
                                                    SELECT id FROM recap_reports
                                                    WHERE subscription IS NULL AND created_by_subject IS NULL AND created_by = $by
                                                      AND id <> $new
                                                    ORDER BY generated_at_ms DESC, id DESC
                                                    LIMIT -1 OFFSET $keep);
                                                  """;

    /// <summary>
    ///     Stores an on-demand report, and in the same transaction drops its creator's oldest ones so
    ///     that at most <paramref name="maxPerCreator" /> remain with it.
    /// </summary>
    public Task<bool> InsertOnDemandRecapReportAsync(
        RecapReportRecord report,
        int maxPerCreator,
        CancellationToken cancellationToken)
    {
        return WriteTransactionAsync(false, async (connection, transaction) =>
        {
            if (!await InsertRecapReportRowAsync(connection, transaction, report, cancellationToken))
                return false;
            // An on-demand report has no delivery, so the report rows are all there is to drop.
            await using var trim = connection.CreateCommand();
            trim.Transaction = transaction;
            var subject = report.CreatorSubject;
            trim.CommandText = subject is not null ? TrimOnDemandBySubjectSql : TrimOnDemandByNameSql;
            trim.Parameters.AddWithValue("$subject", (object?)subject ?? DBNull.Value);
            trim.Parameters.AddWithValue("$by", (object?)report.Summary.CreatedBy ?? DBNull.Value);
            trim.Parameters.AddWithValue("$new", report.Summary.Id);
            // The report just stored is never the one dropped, whatever its millisecond.
            trim.Parameters.AddWithValue("$keep", maxPerCreator - 1);
            await trim.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }

    public async Task<bool> RecapReportExistsAsync(
        string subscription,
        string periodKind,
        string periodFrom,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT EXISTS(
                                SELECT 1 FROM recap_reports
                                WHERE subscription = $subscription AND period_kind = $kind AND period_from = $from);
                              """;
        command.Parameters.AddWithValue("$subscription", subscription);
        command.Parameters.AddWithValue("$kind", periodKind);
        command.Parameters.AddWithValue("$from", periodFrom);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))! == 1;
    }

    /// <summary>
    ///     Newest first, optionally the ones one account generated, by its subject. Never reads a snapshot.
    /// </summary>
    public async Task<IReadOnlyList<RecapReportSummary>> ListRecapReportsAsync(
        string? creatorSubject,
        int limit,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = SelectRecapSummary + """

                                                   WHERE ($by IS NULL OR created_by_subject = $by)
                                                   ORDER BY generated_at_ms DESC, id
                                                   LIMIT $limit;
                                                   """;
        command.Parameters.AddWithValue("$by", Nullable(creatorSubject));
        command.Parameters.AddWithValue("$limit", limit);
        var reports = new List<RecapReportSummary>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            reports.Add(ReadRecapSummary(reader));
        return reports;
    }

    public async Task<RecapReportRecord?> GetRecapReportAsync(string id, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT id, subscription, period_kind, period_from, period_to, views,
                                     complete, nothing_moved, created_by, generated_at_ms, language, snapshot_json,
                                     created_by_subject
                              FROM recap_reports WHERE id = $id;
                              """;
        command.Parameters.AddWithValue("$id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new RecapReportRecord(ReadRecapSummary(reader), reader.GetString(11), NullableString(reader, 12))
            : null;
    }

    private static RecapReportSummary ReadRecapSummary(SqliteDataReader reader)
    {
        return new RecapReportSummary(
            reader.GetString(0), NullableString(reader, 1), reader.GetString(2), reader.GetString(3),
            reader.GetString(4), reader.GetString(5).Split(','), reader.GetBoolean(6), reader.GetBoolean(7),
            NullableString(reader, 8), reader.GetInt64(9), reader.GetString(10));
    }

    public Task<IReadOnlyList<RecapDeliveryRecord>> ListRecapDeliveriesAsync(
        IReadOnlyList<string> reportIds,
        CancellationToken cancellationToken)
    {
        return ReadRecapDeliveriesAsync(
            SelectRecapDeliveries +
            " WHERE report_id IN (SELECT value FROM json_each($key)) ORDER BY created_at_ms, rowid;",
            JsonArray(reportIds), cancellationToken);
    }

    /// <summary>Pending deliveries whose next attempt has come, oldest first. Survives a restart.</summary>
    public Task<IReadOnlyList<RecapDeliveryRecord>> DueRecapDeliveriesAsync(
        long nowMs,
        CancellationToken cancellationToken)
    {
        return ReadRecapDeliveriesAsync(
            SelectRecapDeliveries +
            " WHERE state = 'pending' AND next_attempt_ms <= $key ORDER BY next_attempt_ms, id;",
            nowMs, cancellationToken);
    }

    private async Task<IReadOnlyList<RecapDeliveryRecord>> ReadRecapDeliveriesAsync(
        string query,
        object key,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = query;
        command.Parameters.AddWithValue("$key", key);
        var deliveries = new List<RecapDeliveryRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            deliveries.Add(new RecapDeliveryRecord(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), reader.GetInt32(5), NullableInt64(reader, 6), NullableInt64(reader, 7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8)));
        return deliveries;
    }

    /// <summary>One attempt's outcome: the status the receiver answered, or none when nothing did.</summary>
    public Task RecordRecapDeliveryAttemptAsync(
        string id,
        int? status,
        string state,
        long attemptMs,
        long? nextAttemptMs,
        CancellationToken cancellationToken)
    {
        return WriteAsync(false, async command =>
        {
            command.CommandText = """
                                  UPDATE recap_deliveries
                                  SET attempts = attempts + 1, last_attempt_ms = $attempt, last_status = $status,
                                      state = $state, next_attempt_ms = $next
                                  WHERE id = $id;
                                  """;
            command.Parameters.AddWithValue("$id", id);
            command.Parameters.AddWithValue("$attempt", attemptMs);
            command.Parameters.AddWithValue("$status", Nullable(status));
            command.Parameters.AddWithValue("$state", state);
            command.Parameters.AddWithValue("$next", Nullable(nextAttemptMs));
            return await command.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Drops the reports generated before the cutoff, then the deliveries whose report is gone.</summary>
    public Task PurgeRecapReportsAsync(long cutoffMs, long onDemandCutoffMs, CancellationToken cancellationToken)
    {
        return WriteAsync(false, async command =>
        {
            command.CommandText = """
                                  DELETE FROM recap_reports
                                  WHERE generated_at_ms < $cutoff
                                     OR (subscription IS NULL AND generated_at_ms < $on_demand_cutoff);
                                  DELETE FROM recap_deliveries WHERE report_id NOT IN (SELECT id FROM recap_reports);
                                  """;
            command.Parameters.AddWithValue("$cutoff", cutoffMs);
            command.Parameters.AddWithValue("$on_demand_cutoff", onDemandCutoffMs);
            return await command.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
    }
}
