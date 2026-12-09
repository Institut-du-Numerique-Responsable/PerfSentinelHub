using PerfSentinelHub.Access;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Storage;

// The observed precision of each detector: per finding type, the findings observed in the window at
// the sources counted, and what the ack mirror says of them now.
public sealed partial class HubDatabase
{
    /// <summary>
    ///     One row per finding type, sorted by it. A finding counts once however many sources hold it,
    ///     acked when one of its copies has an active ack, under the first kind among them in this order:
    ///     false_positive, intentional, other. The window is the observed days of /api/findings,
    ///     without its detection count branch.
    /// </summary>
    public async Task<IReadOnlyList<PrecisionCounts>> ReadDetectorPrecisionAsync(
        IReadOnlyList<string> sourceIds,
        long fromMs,
        long toMs,
        long nowMs,
        AccessScope? access,
        CancellationToken cancellationToken)
    {
        if (sourceIds.Count == 0)
            return [];

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = PrecisionSql(access is not null);
        command.Parameters.AddWithValue("$source_ids", JsonArray(sourceIds));
        command.Parameters.AddWithValue("$from_ms", fromMs);
        command.Parameters.AddWithValue("$to_ms", toMs);
        command.Parameters.AddWithValue("$from_day", fromMs / DayMs);
        command.Parameters.AddWithValue("$to_day", toMs / DayMs);
        command.Parameters.AddWithValue("$now", nowMs);
        BindAccess(command, access);

        var rows = new List<PrecisionCounts>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            rows.Add(new PrecisionCounts(
                reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3),
                reader.GetInt64(4), reader.GetInt64(5), reader.GetInt64(6)));
        return rows;
    }

    // Built per call, as the recap name reads are: VisibleCopiesCte is a static field of another file,
    // which a field initializer here could read before it is set. The kind literals are the AckKinds
    // constants, fixed at compile time.
    private static string PrecisionSql(bool access)
    {
#pragma warning disable S2077
        return $"""
                WITH {(access ? $"{AccessPatternsCte}, {VisibleCopiesCte}," : "")}
                copies AS MATERIALIZED (
                  SELECT fs.signature, fs.source_id FROM finding_sources AS fs
                  WHERE {Copies(access, "fs")} AND {ObservedInWindow("fs")}),
                verdicts AS (
                  SELECT c.signature,
                         max(sa.signature IS NOT NULL) AS acked,
                         max(CASE sa.kind WHEN '{AckKinds.FalsePositive}' THEN 3
                                          WHEN '{AckKinds.Intentional}' THEN 2
                                          WHEN '{AckKinds.Other}' THEN 1 ELSE 0 END) AS kind_rank
                  FROM copies AS c
                  LEFT JOIN source_acks AS sa
                    ON sa.source_id = c.source_id AND sa.signature = c.signature
                   AND (sa.expires_at_ms IS NULL OR sa.expires_at_ms > $now)
                  GROUP BY c.signature)
                SELECT f.finding_type, count(*), sum(v.acked), sum(v.acked AND v.kind_rank = 0),
                       sum(v.kind_rank = 3), sum(v.kind_rank = 2), sum(v.kind_rank = 1)
                FROM verdicts AS v JOIN findings AS f ON f.signature = v.signature
                GROUP BY f.finding_type ORDER BY f.finding_type;
                """;
#pragma warning restore S2077
    }
}
