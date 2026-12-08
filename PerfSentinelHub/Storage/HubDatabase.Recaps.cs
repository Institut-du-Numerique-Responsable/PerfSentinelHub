using Microsoft.Data.Sqlite;
using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Storage;

// The reads a review recap adds to the findings read: how well the ledgers cover a period, the
// carbon inputs behind a finding's extra I/O, the days a fixed finding was or was not detected,
// and the daily counts, traffic and thresholds a trend compares. Every list is bound as one JSON
// array.
public sealed partial class HubDatabase
{
    private const string SourceIdsParam = "$source_ids";
    private const string FromDayParam = "$from_day";

    /// <summary>
    ///     One entry per source holding a live ledger: the days of those ledgers in the range. A
    ///     ledger last read before the range starts is retired and not judged, so a dead
    ///     source does not mark every period incomplete until the retention purges it.
    /// </summary>
    public async Task<IReadOnlyList<SourceCoverage>> ReadRecapCoverageAsync(
        IReadOnlyList<string> sourceIds,
        int fromDay,
        int toDay,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT dl.source_id, dl.ledger_id, dl.started_ms, dl.last_read_ms, dl.polled
                              FROM detection_ledgers AS dl
                              WHERE dl.source_id IN (SELECT value FROM json_each($source_ids))
                                AND dl.last_read_ms >= $from_ms;
                              SELECT dd.source_id, dd.ledger_id, dd.day, dd.sealed, dd.gap, dd.overflow_detections,
                                     dd.shed_traces, dd.ingest_rejected, dd.sampling_rate
                              FROM detection_days AS dd
                              JOIN detection_ledgers AS dl
                                ON dl.source_id = dd.source_id AND dl.ledger_id = dd.ledger_id
                              WHERE dd.source_id IN (SELECT value FROM json_each($source_ids))
                                AND dl.last_read_ms >= $from_ms
                                AND dd.day BETWEEN $from_day AND $to_day;
                              """;
        command.Parameters.AddWithValue(SourceIdsParam, JsonArray(sourceIds));
        command.Parameters.AddWithValue("$from_ms", fromDay * DayMs);
        command.Parameters.AddWithValue(FromDayParam, fromDay);
        command.Parameters.AddWithValue("$to_day", toDay);

        var ledgers = new Dictionary<string, List<LedgerLife>>(StringComparer.Ordinal);
        var days = new Dictionary<string, List<DayCoverage>>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            Entry(ledgers, reader.GetString(0)).Add(
                new LedgerLife(reader.GetInt64(2), reader.GetInt64(3), reader.GetBoolean(4)));
        await reader.NextResultAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            Entry(days, reader.GetString(0)).Add(new DayCoverage(
                reader.GetString(1), reader.GetInt32(2), reader.GetBoolean(3), reader.GetBoolean(4),
                reader.GetInt64(5), reader.GetInt64(6), reader.GetInt64(7), reader.GetDouble(8)));

        return
        [
            .. ledgers.OrderBy(entry => entry.Key, StringComparer.Ordinal)
                .Select(entry => new SourceCoverage(entry.Key, days.GetValueOrDefault(entry.Key) ?? [], entry.Value))
        ];
    }

    /// <summary>
    ///     The extra I/O each signature counted per source, ledger and day, with that day's
    ///     carbon inputs. A count of unknown I/O (green off) is left out.
    /// </summary>
    public async Task<IReadOnlyList<(string Signature, CarbonDay Day)>> ReadCarbonDaysAsync(
        IReadOnlyList<string> signatures,
        IReadOnlyList<string> sourceIds,
        int fromDay,
        int toDay,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT dc.signature, dc.source_id, dc.ledger_id, dc.day, dc.extra_io_ops,
                                     dd.avoidable_gco2, dd.avoidable_io_ops, dd.avoidable_gco2_low,
                                     dd.avoidable_gco2_high, dd.energy_models
                              FROM detection_counts AS dc
                              LEFT JOIN detection_days AS dd
                                ON dd.source_id = dc.source_id AND dd.ledger_id = dc.ledger_id AND dd.day = dc.day
                              WHERE dc.signature IN (SELECT value FROM json_each($signatures))
                                AND dc.source_id IN (SELECT value FROM json_each($source_ids))
                                AND dc.day BETWEEN $from_day AND $to_day
                                AND dc.detections > 0
                                AND dc.extra_io_ops IS NOT NULL;
                              """;
        command.Parameters.AddWithValue("$signatures", JsonArray(signatures));
        command.Parameters.AddWithValue(SourceIdsParam, JsonArray(sourceIds));
        command.Parameters.AddWithValue(FromDayParam, fromDay);
        command.Parameters.AddWithValue("$to_day", toDay);

        var rows = new List<(string, CarbonDay)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            rows.Add((reader.GetString(0), new CarbonDay(
                reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetInt64(4),
                reader.IsDBNull(5) ? null : reader.GetDouble(5), reader.IsDBNull(6) ? null : reader.GetInt64(6),
                reader.IsDBNull(7) ? null : reader.GetDouble(7), reader.IsDBNull(8) ? null : reader.GetDouble(8),
                reader.IsDBNull(9) ? null : reader.GetString(9).Split(',', StringSplitOptions.RemoveEmptyEntries))));
        return rows;
    }

    /// <summary>
    ///     The days after <paramref name="afterDay" /> a signature was detected or observed at a
    ///     source, and from <paramref name="fromDay" /> the sealed ledger days of the reachable sources
    ///     with their traffic and thresholds, the traffic of the signatures' services (and the
    ///     <c>_other</c> overflow) on those days, the detections counted on them, and the service of each
    ///     signature the Hub still holds. A source whose last poll failed proves nothing, so it contributes
    ///     no sealed day.
    /// </summary>
    public async Task<ActionEvidence> ReadActionEvidenceAsync(
        IReadOnlyList<string> signatures,
        IReadOnlyList<string> sourceIds,
        int afterDay,
        int fromDay,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT signature, source_id, day FROM detection_counts
                              WHERE signature IN (SELECT value FROM json_each($signatures))
                                AND source_id IN (SELECT value FROM json_each($source_ids))
                                AND detections > 0 AND day > $after_day
                              UNION
                              SELECT signature, source_id, day FROM finding_observations
                              WHERE signature IN (SELECT value FROM json_each($signatures))
                                AND source_id IN (SELECT value FROM json_each($source_ids))
                                AND day > $after_day;
                              SELECT dd.source_id, dd.ledger_id, dd.day, dd.traces_analyzed, dd.slow_query_threshold_ms,
                                     dd.slow_http_threshold_ms, dd.max_fanout, dd.chatty_threshold,
                                     dd.pool_saturation_threshold, dd.serialized_min_calls, dd.n_plus_one_threshold,
                                     dd.n_plus_one_window_ms
                              FROM detection_days AS dd
                              LEFT JOIN source_state AS ss ON ss.source_id = dd.source_id
                              WHERE dd.sealed = 1 AND dd.day >= $from_day
                                AND dd.source_id IN (SELECT value FROM json_each($source_ids))
                                AND ss.unreachable_since_ms IS NULL;
                              SELECT dc.signature, dc.source_id, dc.day, SUM(dc.detections)
                              FROM detection_counts AS dc
                              JOIN detection_days AS dd
                                ON dd.source_id = dc.source_id AND dd.ledger_id = dc.ledger_id AND dd.day = dc.day
                              WHERE dd.sealed = 1 AND dc.day >= $from_day
                                AND dc.signature IN (SELECT value FROM json_each($signatures))
                                AND dc.source_id IN (SELECT value FROM json_each($source_ids))
                              GROUP BY dc.signature, dc.source_id, dc.day;
                              SELECT ds.source_id, ds.ledger_id, ds.day, ds.service, ds.traces
                              FROM detection_day_services AS ds
                              JOIN detection_days AS dd
                                ON dd.source_id = ds.source_id AND dd.ledger_id = ds.ledger_id AND dd.day = ds.day
                              WHERE dd.sealed = 1 AND ds.day >= $from_day
                                AND ds.source_id IN (SELECT value FROM json_each($source_ids))
                                AND (ds.service = '_other' OR ds.service IN (
                                  SELECT service FROM findings
                                  WHERE signature IN (SELECT value FROM json_each($signatures))));
                              SELECT signature, service FROM findings
                              WHERE signature IN (SELECT value FROM json_each($signatures));
                              """;
        command.Parameters.AddWithValue("$signatures", JsonArray(signatures));
        command.Parameters.AddWithValue(SourceIdsParam, JsonArray(sourceIds));
        command.Parameters.AddWithValue("$after_day", afterDay);
        command.Parameters.AddWithValue(FromDayParam, fromDay);

        var detected = new List<(string, string, int)>();
        var sealedReachable = new List<TrendLedgerDay>();
        var counts = new List<(string, string, int, long)>();
        var services = new List<TrendServiceDay>();
        var serviceOf = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            detected.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2)));
        await reader.NextResultAsync(cancellationToken);
        // The overflow is not read: an overflowed day counts in a confirmation (see LIMITATIONS).
        while (await reader.ReadAsync(cancellationToken))
            sealedReachable.Add(new TrendLedgerDay(reader.GetString(0), reader.GetString(1), reader.GetInt32(2),
                NullableInt64(reader, 3), Thresholds(reader, 4)));
        await reader.NextResultAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            counts.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3)));
        await reader.NextResultAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            services.Add(new TrendServiceDay(
                reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.GetInt64(4)));
        await reader.NextResultAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            serviceOf[reader.GetString(0)] = reader.GetString(1);
        return new ActionEvidence(detected, sealedReachable, counts, services, serviceOf);
    }

    /// <summary>
    ///     The days of the sources' ledgers in the range with their traffic and thresholds, the traffic of
    ///     the asked services (and the <c>_other</c> overflow) on those days, and the detections of the
    ///     signatures summed over groupings per ledger day. A count on a day its own ledger has no row for
    ///     is left out: that ledger did not cover the day.
    /// </summary>
    public async Task<TrendDays> ReadTrendDaysAsync(
        IReadOnlyList<string> signatures,
        IReadOnlyList<string> services,
        IReadOnlyList<string> sourceIds,
        int fromDay,
        int toDay,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT source_id, ledger_id, day, traces_analyzed, slow_query_threshold_ms,
                                     slow_http_threshold_ms, max_fanout, chatty_threshold, pool_saturation_threshold,
                                     serialized_min_calls, n_plus_one_threshold, n_plus_one_window_ms,
                                     overflow_detections
                              FROM detection_days
                              WHERE source_id IN (SELECT value FROM json_each($source_ids))
                                AND day BETWEEN $from_day AND $to_day
                              ORDER BY source_id, ledger_id, day;
                              SELECT source_id, ledger_id, day, service, traces
                              FROM detection_day_services
                              WHERE source_id IN (SELECT value FROM json_each($source_ids))
                                AND day BETWEEN $from_day AND $to_day
                                AND (service IN (SELECT value FROM json_each($services)) OR service = '_other')
                              ORDER BY source_id, ledger_id, day, service;
                              SELECT dc.signature, dc.source_id, dc.ledger_id, dc.day, SUM(dc.detections)
                              FROM detection_counts AS dc
                              JOIN detection_days AS dd
                                ON dd.source_id = dc.source_id AND dd.ledger_id = dc.ledger_id AND dd.day = dc.day
                              WHERE dc.signature IN (SELECT value FROM json_each($signatures))
                                AND dc.source_id IN (SELECT value FROM json_each($source_ids))
                                AND dc.day BETWEEN $from_day AND $to_day
                                AND dc.detections > 0
                              GROUP BY dc.signature, dc.source_id, dc.ledger_id, dc.day
                              ORDER BY dc.signature, dc.source_id, dc.ledger_id, dc.day;
                              """;
        command.Parameters.AddWithValue("$signatures", JsonArray(signatures));
        command.Parameters.AddWithValue("$services", JsonArray(services));
        command.Parameters.AddWithValue(SourceIdsParam, JsonArray(sourceIds));
        command.Parameters.AddWithValue(FromDayParam, fromDay);
        command.Parameters.AddWithValue("$to_day", toDay);

        var days = new List<TrendLedgerDay>();
        var serviceDays = new List<TrendServiceDay>();
        var counts = new List<TrendCount>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            days.Add(new TrendLedgerDay(
                reader.GetString(0), reader.GetString(1), reader.GetInt32(2), NullableInt64(reader, 3),
                Thresholds(reader, 4), reader.GetInt64(12)));
        await reader.NextResultAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            serviceDays.Add(new TrendServiceDay(
                reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.GetInt64(4)));
        await reader.NextResultAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            counts.Add(new TrendCount(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3), reader.GetInt64(4)));
        return new TrendDays(days, serviceDays, counts);
    }

    // The eight threshold columns from this ordinal on, in the order of DetectionThresholds.
    private static DetectionThresholds Thresholds(SqliteDataReader reader, int first)
    {
        return new DetectionThresholds(
            NullableInt64(reader, first), NullableInt64(reader, first + 1), NullableInt64(reader, first + 2),
            NullableInt64(reader, first + 3), NullableInt64(reader, first + 4), NullableInt64(reader, first + 5),
            NullableInt64(reader, first + 6), NullableInt64(reader, first + 7));
    }

    private static List<T> Entry<T>(Dictionary<string, List<T>> map, string key)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        return list;
    }
}
