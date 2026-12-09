using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Access;
using PerfSentinelHub.Api;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;

namespace PerfSentinelHub.Storage;

public sealed partial class HubDatabase(IOptions<HubOptions> options, TimeProvider timeProvider)
{
    private const int PurgeChunkSize = 5_000;
    private const string SourceIdParameter = "$source_id";
    private const string SourceIdsParameter = "$source_ids";
    private const string ServiceParameter = "$service";
    private const string SignatureParameter = "$signature";
    private const string ObservedAtParameter = "$observed_at";
    private const string FirstSeenParameter = "$first_seen";
    private const string FindingTypeParameter = "$finding_type";
    private const string EndpointParameter = "$endpoint";

    // The CTE ScopedFindings defines, the row a scoped read selects from.
    private const string ScopedRow = "scoped";

    // An observation day is a whole day on the Hub clock.
    private const long DayMs = 86_400_000;

    // The scope of a read, one bound parameter in the shape json_each reads.
    private const string InScope = "IN (SELECT value FROM json_each($source_ids))";

    // A scoped status only trusts the heartbeats of its own scope.
    private const string HeartbeatInScope = $" AND eh.source_id {InScope}";

    // With access patterns, a scope is a set of copies rather than of sources.
    private const string Visible = "IN (SELECT signature, source_id FROM visible)";

    // An ack with no expiry is permanent, and one expiring now has expired.
    // The read's now is the one its status is judged at.
    private const string ActiveAck = "(sa.expires_at_ms IS NULL OR sa.expires_at_ms > $status_now)";

    // The active ack each listed source holds, from a mirror whose last read
    // listed it. A failed read leaves its rows behind and nothing says they
    // still hold. One row per source at most, so the join fans nothing out.
    private const string MirroredAcks = $"""
                                         LEFT JOIN ack_reads AS ar ON ar.source_id = fs.source_id
                                           AND ar.state IN ('{AckReadStates.Ok}', '{AckReadStates.Truncated}')
                                         LEFT JOIN source_acks AS sa ON sa.source_id = ar.source_id
                                           AND sa.signature = f.signature AND {ActiveAck}
                                         """;

    // One source holds one copy of a finding, so its scope is its copies as they stand: no window to
    // rank, and a newest-first page walks ix_finding_sources_recent and stops at its limit, as the
    // fleet's walks ix_findings_last_seen. The window version sorted every copy first. scoped
    // reads scope.signature, not findings.signature: the joined one hid the signature tie-break
    // from the index, and a push writes one last_seen_ms for all its copies, so it sorted them all.
    private const string OneSourceCopies = """
                                           scope AS (
                                             SELECT fs.signature, fs.first_seen_ms, fs.last_seen_ms,
                                                    fs.source_id AS copy_source_id, fs.severity, fs.service,
                                                    fs.finding_type, fs.endpoint, fs.sample_trace_id
                                             FROM finding_sources AS fs
                                             WHERE fs.source_id = $scope_source_id
                                           ),
                                           """;

    private static readonly TimeSpan WriteGateWait = TimeSpan.FromSeconds(5);

    // A predecessor must still be a live problem when its successor appears:
    // an endpoint whose finding died out months ago is a new story, not a
    // template mutation.
    private static readonly long LineageWindowMs = (long)TimeSpan.FromDays(30).TotalMilliseconds;

    // The write path's own observation, in the shape FindingAttributesFrom reads.
    private static readonly string FindingAttributesUpsert =
        FindingAttributesFrom("SELECT $finding_json, $signature, $source_id, $observed_at");

    private readonly string _databasePath = options.Value.DatabasePath;
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private readonly int _maxReadLimit = options.Value.MaxReadLimit;

    private readonly long _resolutionGraceMs = (long)options.Value.ResolutionGrace.TotalMilliseconds;
    private readonly TimeSpan _retention = options.Value.Retention;

    // Names a source that only counted a finding, since it holds no copy that would.
    private readonly IReadOnlyList<SourceOptions> _sources = options.Value.Sources;

    // Never disposed, and the class is deliberately not IDisposable. A
    // SemaphoreSlim only holds a wait handle once AvailableWaitHandle is read,
    // which nothing here does, so disposing would free nothing and would arm an
    // ObjectDisposedException for any poll still in flight when the host stops.
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private int _ready;

    // Moves on every write a recap reads besides the findings themselves: finding_actions (with its
    // events), endpoint_labels and service_labels, a real change of source_acks or of ack_reads'
    // state, jira_links (save a read that only dates a link) and action_members; a recap reads neither
    // jira_routes nor jira_comments. A recap computed before it moved is not reused. Each writer moves it twice, before its
    // write and after its commit, so a recap started in between holds a version already gone. A new
    // writer of one of those tables must do the same. In memory: a restart forgets the recaps it
    // guards along with it.
    private long _recapInputsVersion;

    /// <summary>The version <see cref="Recaps.RecapJobs" /> reuses a computed recap under.</summary>
    public long RecapInputsVersion => Interlocked.Read(ref _recapInputsVersion);

    public bool IsReady => Volatile.Read(ref _ready) == 1;

    private void TouchRecapInputs()
    {
        Interlocked.Increment(ref _recapInputsVersion);
    }

    // The envelopes live apart from the rows a read filters and sorts on (version 22), and are
    // looked up for the rows that need one only.
    private static string SharedEnvelope(string signature)
    {
        return $"(SELECT e.finding_json FROM finding_envelopes AS e WHERE e.signature = {signature})";
    }

    private static string CopyEnvelope(string signature, string sourceId)
    {
        return $"(SELECT e.finding_json FROM finding_source_envelopes AS e "
               + $"WHERE e.signature = {signature} AND e.source_id = {sourceId})";
    }

    // The words RecapEnvelope reads for ranking and movements, built from the row's own columns
    // (copy-aware on a scoped read), so a slim read never looks an envelope up.
    private const string SlimEnvelope =
        "json_object('finding', json_object('type', f.finding_type, 'severity', f.severity, "
        + "'service', f.service, 'source_endpoint', f.endpoint, 'confidence', f.max_confidence))";

    // The one source a read without access patterns is scoped to, null for none or several.
    private static string? OneSource(FindingQuery query)
    {
        return query is { Access: null, SourceIds: [var only] } ? only : null;
    }

    // A scoped read describes its scope: each finding as the freshest source in
    // scope reported it, first and last seen over those sources alone. The
    // partition and the pick share one sort. A source row written before the
    // per-source columns has no copy of its own yet and serves the shared one.
    // max_confidence stays fleet-wide, a source row carries no confidence of its own.
    // Every row of a several-source scope is read and sorted before any filter or
    // LIMIT, so that read costs the scope and not the page; a one-source scope does not.
    // The copy's own service, type, endpoint and sample trace too: any source's newer
    // push rewrites the shared row's, and a scope must not move with another source's
    // key. A copy an older build wrote reads the shared ones until the version 23
    // catch-up fills it, its type standing for all three since a NULL trace is a value.
    // The ack filter cannot move, it judges every source of the scope.
    private static string ScopedFindings(string copies, bool oneSource = false)
    {
        var scope = oneSource ? OneSourceCopies : RankedCopies(copies);
        return $"""
                {scope}
                scoped AS (
                  SELECT scope.signature, scope.copy_source_id,
                         COALESCE(scope.service, findings.service) AS service,
                         COALESCE(scope.finding_type, findings.finding_type) AS finding_type,
                         COALESCE(scope.severity, findings.severity) AS severity,
                         IIF(scope.finding_type IS NULL, findings.endpoint, scope.endpoint) AS endpoint,
                         IIF(scope.finding_type IS NULL, findings.sample_trace_id, scope.sample_trace_id)
                           AS sample_trace_id,
                         scope.first_seen_ms, scope.last_seen_ms, findings.max_confidence
                  FROM scope
                  JOIN findings ON findings.signature = scope.signature
                )
                """;
    }

    private static string RankedCopies(string copies)
    {
        return $"""
                scope AS (
                  SELECT signature, first_seen_ms, last_seen_ms, copy_source_id, severity, service,
                         finding_type, endpoint, sample_trace_id
                  FROM (
                    SELECT fs.signature, fs.source_id AS copy_source_id, fs.severity, fs.service,
                           fs.finding_type, fs.endpoint, fs.sample_trace_id,
                           MIN(fs.first_seen_ms) OVER w AS first_seen_ms,
                           MAX(fs.last_seen_ms) OVER w AS last_seen_ms,
                           ROW_NUMBER() OVER (
                             PARTITION BY fs.signature
                             ORDER BY fs.last_seen_ms DESC, fs.source_id ASC) AS pick
                    FROM finding_sources AS fs
                    WHERE {copies}
                    WINDOW w AS (PARTITION BY fs.signature)
                  )
                  WHERE pick = 1
                ),
                """;
    }

    // Every pair a finding copy carries, each under the grouping identity of the
    // first entry, or the marker row alone when that entry is not a well-formed
    // pair. `source` yields (doc, signature, source_id, seen), doc an envelope or
    // NULL, which writes nothing. The engine sends eight entries at most. heads is
    // materialized because both arms read it: inlined, the backfill scanned and
    // probed every copy twice.
    private static string FindingAttributesFrom(string source)
    {
        const string first = "doc -> '$.finding.grouping[0]'";
        const string entry = "CASE WHEN e.type = 'object' THEN e.value END";
#pragma warning disable S2077
        return $"""
                WITH src(doc, signature, source_id, seen) AS ({source}),
                heads AS MATERIALIZED (
                  SELECT doc, signature, source_id, seen,
                         {EntryField(first, "key")} AS gk, {EntryField(first, "value")} AS gv
                  FROM src WHERE doc IS NOT NULL)
                INSERT INTO finding_attributes(
                  signature, source_id, grouping_key, grouping_value, attr_key, attr_value, last_seen_ms)
                SELECT signature, source_id, gk, gv, ak, av, seen FROM (
                  SELECT h.signature, h.source_id, h.gk, h.gv, h.seen,
                         {EntryField(entry, "key")} AS ak, {EntryField(entry, "value")} AS av
                  FROM heads AS h, json_each(h.doc, '$.finding.grouping') AS e
                  WHERE h.gk IS NOT NULL AND h.gv IS NOT NULL AND CAST(e.key AS INTEGER) < 8
                  UNION ALL
                  SELECT signature, source_id, '', '', seen, '', '' FROM heads WHERE gk IS NULL OR gv IS NULL)
                WHERE ak IS NOT NULL AND av IS NOT NULL
                ON CONFLICT(signature, source_id, grouping_key, grouping_value, attr_key, attr_value) DO UPDATE SET
                  last_seen_ms = MAX(finding_attributes.last_seen_ms, excluded.last_seen_ms);
                """;
#pragma warning restore S2077
    }

    // A grouping entry's key or value when it is a string of 1 to 256 characters,
    // else NULL. `entry` is a JSON object or NULL, never the bare text json_each
    // gives a string element, so a malformed entry is skipped and never raises.
    private static string EntryField(string entry, string field)
    {
        return $"""
                CASE WHEN json_type({entry}, '$.{field}') = 'text'
                       AND length(json_extract({entry}, '$.{field}')) BETWEEN 1 AND 256
                  THEN json_extract({entry}, '$.{field}') END
                """;
    }

    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true
        }.ToString());

        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        // journal_mode is persisted in the file header; the others are per-connection settings.
        command.CommandText =
            "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA synchronous=NORMAL;";
        await command.ExecuteNonQueryAsync(cancellationToken);
        return connection;
    }

    /// <summary>
    ///     Takes the write lock. A write a request makes gives up after WriteGateWait, as an import
    ///     does, rather than hold the request open behind a long purge or an index build: the
    ///     request then answers 503 (see ApiEndpoints.UseWriteGateBusy). A background write waits
    ///     its turn, since some, like the download counts, are lost when they give up.
    /// </summary>
    private async Task EnterWriteGateAsync(bool request, CancellationToken cancellationToken)
    {
        if (!request)
            await _writeGate.WaitAsync(cancellationToken);
        else if (!await _writeGate.WaitAsync(WriteGateWait, cancellationToken))
            throw new WriteGateBusyException();
    }

    public async Task UpsertBatchAsync(
        SourceSnapshot source,
        ParsedBatch batch,
        long observedAtMs,
        CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await UpsertBatchCoreAsync(source, batch, observedAtMs, true, cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<bool> TryUpsertBatchAsync(
        SourceSnapshot source,
        ParsedBatch batch,
        long observedAtMs,
        CancellationToken cancellationToken)
    {
        // Wait out a short write rather than rejecting the push: only genuine contention 503s.
        if (!await _writeGate.WaitAsync(WriteGateWait, cancellationToken))
            return false;
        try
        {
            await UpsertBatchCoreAsync(source, batch, observedAtMs, false, cancellationToken);
            return true;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task UpsertBatchCoreAsync(
        SourceSnapshot source,
        ParsedBatch batch,
        long observedAtMs,
        bool fromPoll,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(false);
        var batchSignatures = JsonArray([.. batch.Findings.Select(finding => finding.Signature)]);

        foreach (var finding in batch.Findings)
        {
            var seenAtMs = ClampedSeen(finding, observedAtMs);
            var firstSeenMs = ClampedFirstSeen(finding, seenAtMs);
            // Resolved before the upsert: a predecessor only exists for a
            // signature the Hub has never stored, and the upsert would hide
            // that distinction.
            var predecessor = await FindLineagePredecessorAsync(
                connection, transaction, finding, batchSignatures, observedAtMs, cancellationToken);
            await UpsertFindingAsync(connection, transaction, finding, firstSeenMs, seenAtMs, cancellationToken);
            if (predecessor is not null)
                await InsertLineageAsync(
                    connection, transaction, finding.Signature, predecessor, observedAtMs, cancellationToken);

            await UpsertFindingSourceAsync(
                connection, transaction, source, finding, firstSeenMs, seenAtMs, cancellationToken);
            await UpsertHeartbeatAsync(connection, transaction, source, finding, seenAtMs, cancellationToken);
        }

        await using (var state = connection.CreateCommand())
        {
            state.Transaction = transaction;
            // A push may refresh the version of an existing poll state, but it must not create
            // one: that would report a successful poll before the Hub ever reached the daemon.
            state.CommandText = fromPoll
                ? """
                  INSERT INTO source_state(
                    source_id, last_attempt_ms, last_success_ms, unreachable_since_ms,
                    producer_version, last_error_code)
                  VALUES ($source_id, $observed_at, $observed_at, NULL, $producer_version, NULL)
                  ON CONFLICT(source_id) DO UPDATE SET
                    last_attempt_ms = excluded.last_attempt_ms,
                    last_success_ms = excluded.last_success_ms,
                    unreachable_since_ms = NULL,
                    producer_version = excluded.producer_version,
                    last_error_code = NULL;
                  """
                : "UPDATE source_state SET producer_version = $producer_version WHERE source_id = $source_id;";
            state.Parameters.AddWithValue(SourceIdParameter, source.SourceId);
            state.Parameters.AddWithValue(ObservedAtParameter, observedAtMs);
            state.Parameters.AddWithValue("$producer_version", source.ProducerVersion);
            await state.ExecuteNonQueryAsync(cancellationToken);
        }

        if (!fromPoll)
        {
            await RecordImportAsync(connection, transaction, source.SourceId, observedAtMs, cancellationToken);
            // A batch with no accepted finding delivered none of what a poll may miss.
            if (batch.Findings.Count > 0)
                await RecordImportAsync(
                    connection, transaction, source.SourceId, observedAtMs, cancellationToken,
                    "source_finding_imports");
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    ///     When this source last pushed: findings or incidents alike in source_imports,
    ///     findings alone in source_finding_imports. The table is always a constant.
    /// </summary>
    private static async Task RecordImportAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sourceId,
        long observedAtMs,
        CancellationToken cancellationToken,
        string table = "source_imports")
    {
        await using var imported = connection.CreateCommand();
        imported.Transaction = transaction;
        imported.CommandText = $"""
                                INSERT INTO {table}(source_id, last_import_ms)
                                VALUES ($source_id, $observed_at)
                                ON CONFLICT(source_id) DO UPDATE SET last_import_ms = excluded.last_import_ms;
                                """;
        imported.Parameters.AddWithValue(SourceIdParameter, sourceId);
        imported.Parameters.AddWithValue(ObservedAtParameter, observedAtMs);
        await imported.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task MarkSourceAttemptAsync(
        string sourceId,
        long attemptedAtMs,
        CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                                  INSERT INTO source_state(source_id, last_attempt_ms)
                                  VALUES ($source_id, $attempted_at)
                                  ON CONFLICT(source_id) DO UPDATE SET last_attempt_ms = excluded.last_attempt_ms;
                                  """;
            command.Parameters.AddWithValue(SourceIdParameter, sourceId);
            command.Parameters.AddWithValue("$attempted_at", attemptedAtMs);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task MarkSourceFailureAsync(
        string sourceId,
        long failedAtMs,
        string errorCode,
        CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                                  INSERT INTO source_state(
                                    source_id, last_attempt_ms, unreachable_since_ms, last_error_code)
                                  VALUES ($source_id, $failed_at, $failed_at, $error_code)
                                  ON CONFLICT(source_id) DO UPDATE SET
                                    last_attempt_ms = excluded.last_attempt_ms,
                                    unreachable_since_ms = COALESCE(source_state.unreachable_since_ms, excluded.unreachable_since_ms),
                                    last_error_code = excluded.last_error_code;
                                  """;
            command.Parameters.AddWithValue(SourceIdParameter, sourceId);
            command.Parameters.AddWithValue("$failed_at", failedAtMs);
            command.Parameters.AddWithValue("$error_code", errorCode);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task PurgeAsync(
        long cutoffMs, long detectionCutoffMs, long runCutoffMs, long nowMs, CancellationToken cancellationToken)
    {
        // Chunked: holding the write gate for one whole multi-GB delete would 503 every daemon
        // import for the duration of the purge.
        while (await PurgeChunkAsync(cutoffMs, detectionCutoffMs, runCutoffMs, nowMs, cancellationToken) > 0)
        {
            // Every chunk is deleted by the call in the condition itself.
        }
    }

    private async Task<int> PurgeChunkAsync(
        long cutoffMs, long detectionCutoffMs, long runCutoffMs, long nowMs, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = connection.BeginTransaction(false);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            // findings.last_seen_ms is the MAX across sources, so stale per-source observations and
            // retired sources outlive the window unless they are purged on their own timestamps.
            // Interpolated for the status names only: a raw interpolated string uses
            // braces for its holes, so the $cutoff SQL parameters stay literal.
            command.CommandText = $"""
                                   DELETE FROM finding_sources WHERE rowid IN (
                                     SELECT rowid FROM finding_sources WHERE last_seen_ms < $cutoff LIMIT $chunk);
                                   DELETE FROM findings WHERE rowid IN (
                                     SELECT rowid FROM findings WHERE last_seen_ms < $cutoff LIMIT $chunk);
                                   DELETE FROM endpoint_heartbeats WHERE rowid IN (
                                     SELECT rowid FROM endpoint_heartbeats WHERE last_seen_any_ms < $cutoff LIMIT $chunk);
                                   DELETE FROM source_state WHERE rowid IN (
                                     SELECT rowid FROM source_state WHERE last_attempt_ms < $cutoff LIMIT $chunk);
                                   DELETE FROM incidents WHERE rowid IN (
                                     SELECT rowid FROM incidents WHERE last_seen_ms < $cutoff LIMIT $chunk);
                                   DELETE FROM incident_finding_links WHERE rowid IN (
                                     SELECT l.rowid FROM incident_finding_links AS l
                                     WHERE NOT EXISTS (
                                       SELECT 1 FROM incidents AS i WHERE i.id = l.incident_id AND i.source_id = l.source_id)
                                     LIMIT $chunk);
                                   DELETE FROM incident_attributes WHERE rowid IN (
                                     SELECT ia.rowid FROM incident_attributes AS ia
                                     WHERE NOT EXISTS (
                                       SELECT 1 FROM incidents AS i WHERE i.id = ia.id AND i.source_id = ia.source_id)
                                     LIMIT $chunk);
                                   DELETE FROM correlation_episodes WHERE rowid IN (
                                     SELECT rowid FROM correlation_episodes WHERE last_seen_ms < $cutoff LIMIT $chunk);
                                   DELETE FROM finding_observations WHERE rowid IN (
                                     SELECT rowid FROM finding_observations WHERE day < $cutoff_day LIMIT $chunk);
                                   DELETE FROM detection_counts WHERE rowid IN (
                                     SELECT rowid FROM detection_counts WHERE day < $detection_cutoff_day LIMIT $chunk);
                                   DELETE FROM detection_days WHERE rowid IN (
                                     SELECT rowid FROM detection_days WHERE day < $detection_cutoff_day LIMIT $chunk);
                                   DELETE FROM detection_split_days WHERE rowid IN (
                                     SELECT rowid FROM detection_split_days WHERE day < $detection_cutoff_day LIMIT $chunk);
                                   DELETE FROM detection_day_services WHERE rowid IN (
                                     SELECT rowid FROM detection_day_services WHERE day < $detection_cutoff_day LIMIT $chunk);
                                   DELETE FROM detection_ledgers WHERE rowid IN (
                                     SELECT rowid FROM detection_ledgers WHERE last_read_ms < $detection_cutoff LIMIT $chunk);
                                   DELETE FROM finding_groupings WHERE rowid IN (
                                     SELECT rowid FROM finding_groupings WHERE last_seen_ms < $cutoff LIMIT $chunk);
                                   DELETE FROM finding_attributes WHERE rowid IN (
                                     SELECT rowid FROM finding_attributes WHERE last_seen_ms < $cutoff LIMIT $chunk);
                                   DELETE FROM source_acks WHERE rowid IN (
                                     SELECT rowid FROM source_acks WHERE read_at_ms < $cutoff LIMIT $chunk);
                                   DELETE FROM analysis_runs WHERE rowid IN (
                                     SELECT rowid FROM analysis_runs
                                     WHERE status NOT IN ('{AnalysisStatuses.Pending}', '{AnalysisStatuses.Running}')
                                       AND COALESCE(finished_at_ms, created_at_ms) < $run_cutoff LIMIT $chunk);
                                   DELETE FROM terminal_tokens WHERE rowid IN (
                                     SELECT rowid FROM terminal_tokens WHERE expires_at_ms <= $now_ms LIMIT $chunk);
                                   """;
            command.Parameters.AddWithValue("$cutoff", cutoffMs);
            // Floored, so the day the cutoff falls in is kept whole.
            command.Parameters.AddWithValue("$cutoff_day", cutoffMs / DayMs);
            command.Parameters.AddWithValue("$detection_cutoff", detectionCutoffMs);
            command.Parameters.AddWithValue("$detection_cutoff_day", detectionCutoffMs / DayMs);
            command.Parameters.AddWithValue("$run_cutoff", runCutoffMs);
            command.Parameters.AddWithValue("$now_ms", nowMs);
            command.Parameters.AddWithValue("$chunk", PurgeChunkSize);
            var deleted = await command.ExecuteNonQueryAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return deleted;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task<IReadOnlyList<StoredFinding>> QueryFindingsAsync(
        FindingQuery query,
        CancellationToken cancellationToken)
    {
        return QueryAsync(query, null, cancellationToken);
    }

    public Task<IReadOnlyList<StoredFinding>> FindByTraceAsync(
        string traceId,
        IReadOnlyList<string>? sourceIds,
        AccessScope? access,
        CancellationToken cancellationToken)
    {
        return QueryAsync(new FindingQuery(null, null, null, _maxReadLimit, SourceIds: sourceIds, Access: access),
            traceId, cancellationToken);
    }

    /// <summary>
    ///     The distinct signatures of one scope by type, severity and status, each
    ///     judged as a scoped read judges it, so a count equals the number of rows
    ///     that read lists over all its pages for the same scope and status.
    /// </summary>
    public async Task<IReadOnlyList<FindingCount>> CountFindingsAsync(
        IReadOnlyList<string> sourceIds,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = FindingCountsSql();
        command.Parameters.AddWithValue("$source_ids", JsonArray(sourceIds));
        command.Parameters.AddWithValue("$status_now", timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$status_grace", _resolutionGraceMs);

        var counts = new List<FindingCount>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            counts.Add(new FindingCount(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3)));
        return counts;
    }

    /// <summary>
    ///     How many signatures this source first saw at or after sinceMs, on its own
    ///     clock as stored. Null when it holds none from before: a source met within
    ///     the window has only new signatures, which says nothing about a rate.
    /// </summary>
    public async Task<int?> CountNewSignaturesAsync(
        string sourceId,
        long sinceMs,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT
                                (SELECT MIN(first_seen_ms) FROM finding_sources WHERE source_id = $source_id),
                                (SELECT COUNT(*) FROM finding_sources
                                 WHERE source_id = $source_id AND first_seen_ms >= $since_ms);
                              """;
        command.Parameters.AddWithValue("$source_id", sourceId);
        command.Parameters.AddWithValue("$since_ms", sinceMs);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        if (reader.IsDBNull(0) || reader.GetInt64(0) >= sinceMs)
            return null;
        return reader.GetInt32(1);
    }

    /// <summary>
    ///     Collection state for every source that has one, keyed by source id.
    ///     A configured source missing from the result has never been observed.
    /// </summary>
    public async Task<Dictionary<string, SourceState>> QuerySourceStatesAsync(
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        return await ReadSourceStatesAsync(connection, cancellationToken);
    }

    /// <summary>
    ///     The poll state and the push timestamp together, on one connection. The
    ///     two tables hold disjoint row sets, a push-only source having no poll
    ///     state, so this is two reads rather than a join: SQLite grew FULL OUTER
    ///     JOIN only in 3.39 and a LEFT JOIN would drop exactly those sources.
    /// </summary>
    public async Task<(Dictionary<string, SourceState> States, Dictionary<string, long> Imports)>
        QuerySourceObservationsAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var states = await ReadSourceStatesAsync(connection, cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_id, last_import_ms FROM source_imports;";
        var imports = new Dictionary<string, long>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            imports[reader.GetString(0)] = reader.GetInt64(1);
        return (states, imports);
    }

    /// <summary>When this source last pushed findings, or null if it never did.</summary>
    public async Task<long?> QueryLastFindingsImportAsync(string sourceId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT last_import_ms FROM source_finding_imports WHERE source_id = $source_id;";
        command.Parameters.AddWithValue(SourceIdParameter, sourceId);
        return await command.ExecuteScalarAsync(cancellationToken) is long at ? at : null;
    }

    private static async Task<Dictionary<string, SourceState>> ReadSourceStatesAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
                              SELECT source_id, last_attempt_ms, last_success_ms,
                                     unreachable_since_ms, producer_version, last_error_code
                              FROM source_state;
                              """;

        var states = new Dictionary<string, SourceState>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            states[reader.GetString(0)] = new SourceState(
                reader.IsDBNull(1) ? null : reader.GetInt64(1),
                reader.IsDBNull(2) ? null : reader.GetInt64(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5));

        return states;
    }

    private async Task<IReadOnlyList<StoredFinding>> QueryAsync(
        FindingQuery query,
        string? traceId,
        CancellationToken cancellationToken)
    {
        var where = new StringBuilder("WHERE 1 = 1");
        var parameters = new List<(string Name, object Value)>();
        if (query.ServiceValues is { } services)
        {
            where.Append(" AND service IN (SELECT value FROM json_each($services))");
            parameters.Add(("$services", JsonArray(services)));
        }

        if (query.ExcludedServices is { Count: > 0 } excluded)
        {
            where.Append(" AND service NOT IN (SELECT value FROM json_each($excluded_services))");
            parameters.Add(("$excluded_services", JsonArray(excluded)));
        }

        AddFilter(where, parameters, "finding_type", FindingTypeParameter, query.FindingType);
        AddFilter(where, parameters, "severity", "$severity", query.Severity);
        AddFilter(where, parameters, "sample_trace_id", "$trace_id", traceId);
        AddFilter(where, parameters, "signature", SignatureParameter, query.Signature);
        if (query.Signatures is { } signatures)
        {
            where.Append(" AND signature IN (SELECT value FROM json_each($signatures))");
            parameters.Add(("$signatures", JsonArray(signatures)));
        }

        var windowed = AddWindow(parameters, query);
        var (volumeWindow, today) = AddVolumeWindow(parameters, query, windowed);

        if (query.GroupingValues is { } groupings)
            parameters.Add(("$groupings", JsonArray(groupings)));
        if (OneSource(query) is { } sourceId)
            parameters.Add(("$scope_source_id", sourceId));

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = FindingsSql(where, query, windowed);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.Parameters.AddWithValue(
            "$source_ids",
            query.SourceIds is null ? DBNull.Value : JsonArray(query.SourceIds));
        command.Parameters.AddWithValue("$limit", query.Limit);
        command.Parameters.AddWithValue("$offset", query.Offset);
        command.Parameters.AddWithValue("$status", (object?)query.Status ?? DBNull.Value);
        command.Parameters.AddWithValue("$status_now", timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$status_grace", _resolutionGraceMs);
        if (query.Access is { } access)
            command.Parameters.AddWithValue("$access_patterns", access.ToJson());

        var rows = new List<StoredFinding>();
        var bySignature = new Dictionary<string, StoredFinding>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            FoldFindingRow(reader, rows, bySignature);

        // The page's reader is drained, and SQLite runs the next statement on the same connection.
        await AttachVolumesAsync(connection, rows, query, volumeWindow, today, cancellationToken);
        return rows;
    }

    // A finding comes back as one row per source: the first creates it, each adds its source.
    private static void FoldFindingRow(
        SqliteDataReader reader,
        List<StoredFinding> rows,
        Dictionary<string, StoredFinding> bySignature)
    {
        var signature = reader.GetString(0);
        if (!bySignature.TryGetValue(signature, out var finding))
        {
            var sources = new List<FindingSourceObservation>();
            finding = new StoredFinding(
                signature,
                reader.GetString(1),
                reader.GetInt64(2),
                reader.GetInt64(3),
                reader.GetString(4),
                reader.GetString(11),
                sources);
            if (!reader.IsDBNull(12))
                finding.Lineage = new LineageInfo(reader.GetInt64(12), reader.GetInt32(13));
            bySignature.Add(signature, finding);
            rows.Add(finding);
        }

        if (!reader.IsDBNull(5))
            finding.Sources.Add(new FindingSourceObservation(
                reader.GetString(5),
                reader.GetString(6),
                reader.GetString(7),
                reader.GetString(8),
                reader.GetInt64(9),
                reader.IsDBNull(10) ? null : reader.GetInt64(10),
                ReadAck(reader)));
    }

    // Only a windowed read has volumes to count, and the window reaches back by the retention.
    private (VolumeWindow? Window, int Today) AddVolumeWindow(
        List<(string Name, object Value)> parameters,
        FindingQuery query,
        bool windowed)
    {
        if (!windowed)
            return (null, 0);

        var (window, today) = VolumeWindowOf(query);
        parameters.Add(("$vol_from_day", window.FromDay));
        parameters.Add(("$vol_to_day", window.ToDay));
        return (window, today);
    }

    // The last five columns of the findings read, null on a source holding no active ack.
    private static MirroredAck? ReadAck(SqliteDataReader reader)
    {
        if (reader.IsDBNull(14))
            return null;

        return new MirroredAck(
            reader.GetString(14),
            reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.GetString(17),
            reader.IsDBNull(18) ? null : reader.GetString(18));
    }

    // The status is computed before LIMIT so a status filter fills its page
    // instead of returning whatever survived a post-filter, and a scope is
    // resolved before it for the same reason, as are the window and the ack
    // filter. A read of the whole fleet keeps its CTE free of any scope. Every
    // interpolated fragment is assembled from private constants. External
    // values remain bound parameters.
    private static string FindingsSql(StringBuilder where, FindingQuery query, bool windowed)
    {
        // Access patterns always take the scoped branch: every place a scope tests a
        // source then tests the copy, so pages, statuses and filters see the same copies.
        var access = query.Access is not null;
        var (with, row, heartbeatScope, sourceScope) = (access, query.SourceIds is not null) switch
        {
            (true, _) => (
                $"WITH {AccessPatternsCte}, {VisibleCopiesCte}, {ScopedFindings($"(fs.signature, fs.source_id) {Visible}")},",
                ScopedRow, $" AND (scoped.signature, eh.source_id) {Visible}",
                $" AND (fs.signature, fs.source_id) {Visible}"),
            (false, true) => ($"WITH {ScopedFindings($"fs.source_id {InScope}", OneSource(query) is not null)},",
                ScopedRow, HeartbeatInScope, $" AND fs.source_id {InScope}"),
            _ => ("WITH", "findings", "", "")
        };
        var envelope = row == ScopedRow
            ? $"COALESCE({CopyEnvelope("f.signature", "f.copy_source_id")}, {SharedEnvelope("f.signature")})"
            : SharedEnvelope("f.signature");
        if (query.Slim)
            envelope = SlimEnvelope;
        var window = windowed ? InWindow(row, Copies(access, "p"), Copies(access, "dc")) : "";
        var grouped = query.GroupingValues is null ? "" : InGrouping(row, Copies(access, "g"));
        var unacked = query.IncludeAcked ? "" : Unacked(row, Copies(access, "u"));
#pragma warning disable S2077
        return $"""
                {with} statused AS (
                  SELECT {row}.*, {StatusCase(row, heartbeatScope)} AS status
                  FROM {row}
                  {where}{window}{grouped}{unacked}
                ),
                selected AS (
                  SELECT * FROM statused
                  WHERE $status IS NULL OR status = $status
                  ORDER BY last_seen_ms DESC, signature ASC
                  LIMIT $limit OFFSET $offset
                )
                SELECT
                  f.signature, {envelope}, f.first_seen_ms, f.last_seen_ms, f.max_confidence,
                  fs.source_id, fs.source_name, fs.environment, fs.producer_version,
                  fs.last_seen_ms, ss.unreachable_since_ms, f.status,
                  fl.origin_first_seen_ms, fl.depth,
                  sa.origin, sa.acked_by, sa.reason, sa.acked_at, sa.expires_at
                FROM selected AS f
                LEFT JOIN finding_sources AS fs ON fs.signature = f.signature{sourceScope}
                LEFT JOIN source_state AS ss ON ss.source_id = fs.source_id
                LEFT JOIN finding_lineage AS fl ON fl.successor_signature = f.signature
                {MirroredAcks}
                ORDER BY f.last_seen_ms DESC, f.signature ASC, fs.source_id ASC;
                """;
#pragma warning restore S2077
    }

    // The scope and the status of the scoped read above, grouped instead of
    // paged. It costs the whole scope, as that read does.
    private static string FindingCountsSql()
    {
#pragma warning disable S2077
        return $"""
                WITH {ScopedFindings($"fs.source_id {InScope}")}
                SELECT finding_type, severity, status, COUNT(*)
                FROM (
                  SELECT scoped.finding_type, scoped.severity,
                         {StatusCase(ScopedRow, HeartbeatInScope)} AS status
                  FROM scoped
                )
                GROUP BY finding_type, severity, status
                ORDER BY finding_type, severity, status;
                """;
#pragma warning restore S2077
    }

    // Derived at read time, never stored: a finding whose endpoint still
    // heartbeats from a reachable source while the finding itself went
    // quiet has presumably been fixed. A quiet endpoint or an unreachable
    // fleet proves nothing, so those stay `not_observed`.
    // The heartbeat must come from a source that observed THIS finding: a
    // sibling source running the same endpoint without ever carrying the
    // finding proves nothing about the source that did. The LEFT JOIN on
    // source_state is load-bearing: a push-only source that never failed
    // has no row there, and an INNER JOIN would wrongly demote it.
    // `row` names the relation the CASE judges and `heartbeatScope` is a
    // further predicate on the heartbeats, empty for the whole fleet.
    private static string StatusCase(string row, string heartbeatScope)
    {
        return $"""
                CASE
                  WHEN {row}.last_seen_ms >= $status_now - $status_grace THEN 'active'
                  WHEN EXISTS (
                    SELECT 1 FROM endpoint_heartbeats AS eh
                    LEFT JOIN source_state AS hs ON hs.source_id = eh.source_id
                    WHERE eh.service = {row}.service
                      AND eh.endpoint = {row}.endpoint
                      AND eh.last_seen_any_ms >= {row}.last_seen_ms + $status_grace
                      AND hs.unreachable_since_ms IS NULL{heartbeatScope}
                      AND EXISTS (
                        SELECT 1 FROM finding_sources AS fs
                        WHERE fs.signature = {row}.signature
                          AND fs.source_id = eh.source_id
                      )
                  ) THEN 'likely_resolved'
                  ELSE 'not_observed'
                END
                """;
    }

    // The copies a read covers through one alias: the $source_ids it names, or the ones
    // its access patterns see (which already apply $source_ids).
    private static string Copies(bool access, string alias)
    {
        return access
            ? $"({alias}.signature, {alias}.source_id) {Visible}"
            : $"($source_ids IS NULL OR {alias}.source_id {InScope})";
    }

    // A finding counted in the volume window is present too, observed or not: the ring may
    // have turned between two polls, or the listing hit its cap. A row with zero detections
    // (a watched signature seen only below its threshold) is no detection.
    private static string InWindow(string row, string copies, string countCopies)
    {
        return $"""
                 AND (EXISTS (
                    SELECT 1 FROM finding_sources AS p
                    WHERE p.signature = {row}.signature
                      AND {copies}
                      AND {ObservedInWindow("p")})
                  OR EXISTS (
                    SELECT 1 FROM detection_counts AS dc
                    WHERE dc.signature = {row}.signature
                      AND dc.day BETWEEN $vol_from_day AND $vol_to_day
                      AND dc.detections > 0
                      AND {countCopies}))
                """;
    }

    // A (finding, source) pair is present on its observation days, whole days on
    // the Hub clock. Before its first recorded day it is assumed present from its
    // first_seen on, and up to its last_seen when it has no recorded day at all,
    // so a database that predates the observation days does not read as empty.
    // first_observed_day is stored: a MIN(day) would move with the purge and
    // fill the gaps it leaves. The scope decides whose presence counts.
    private static string ObservedInWindow(string copy)
    {
        return $"""
                (EXISTS (
                   SELECT 1 FROM finding_observations AS o
                   WHERE o.signature = {copy}.signature AND o.source_id = {copy}.source_id
                     AND o.day BETWEEN $from_day AND $to_day)
                 OR ({copy}.first_seen_ms <= $to_ms
                     AND COALESCE({copy}.first_observed_day * 86400000, {copy}.last_seen_ms) >= $from_ms))
                """;
    }

    // Any grouping a source in scope saw the finding in, not only the one its
    // envelope names: the signature is grouping-blind.
    private static string InGrouping(string row, string copies)
    {
        return $"""
                 AND EXISTS (
                    SELECT 1 FROM finding_groupings AS g
                    WHERE g.signature = {row}.signature
                      AND g.grouping IN (SELECT value FROM json_each($groupings))
                      AND {copies})
                """;
    }

    // include_acked=false, judged per source by whichever view was read last.
    // The mirror decides for a source whose last ack read was whole and is no
    // older than its copy of the finding, which is how a relay or a revoke
    // shows at once. Its envelope decides otherwise, so a source never read, a
    // failed read and a truncated listing keep what the envelope alone said.
    // A source row with no copy of its own reads the shared one, in a scope
    // too, so a source is judged the same whatever scope it is read through.
    // A finding stays listed while one source of the scope holds it un-acked.
    private static string Unacked(string row, string copies)
    {
        return $"""
                 AND EXISTS (
                    SELECT 1 FROM finding_sources AS u
                    LEFT JOIN ack_reads AS ur ON ur.source_id = u.source_id
                      AND ur.state = '{AckReadStates.Ok}' AND ur.last_read_ms >= u.last_seen_ms
                    WHERE u.signature = {row}.signature
                      AND {copies}
                      AND CASE
                            WHEN ur.source_id IS NULL THEN json_extract(
                              COALESCE({CopyEnvelope("u.signature", "u.source_id")},
                                {SharedEnvelope("u.signature")}), '$.acknowledged_by') IS NULL
                            ELSE NOT EXISTS (
                              SELECT 1 FROM source_acks AS sa
                              WHERE sa.source_id = u.source_id AND sa.signature = u.signature
                                AND {ActiveAck})
                          END)
                """;
    }

    // Binds the window when either bound is set, an absent one leaving its side open.
    private static bool AddWindow(List<(string Name, object Value)> parameters, FindingQuery query)
    {
        if (query.FromMs is null && query.ToMs is null)
            return false;

        var fromMs = query.FromMs ?? 0;
        var toMs = query.ToMs ?? long.MaxValue;
        parameters.Add(("$from_ms", fromMs));
        parameters.Add(("$to_ms", toMs));
        parameters.Add(("$from_day", fromMs / DayMs));
        parameters.Add(("$to_day", toMs / DayMs));
        return true;
    }

    private static void AddFilter(
        StringBuilder where,
        List<(string Name, object Value)> parameters,
        string column,
        string parameter,
        string? value)
    {
        if (value is null)
            return;

        where.Append(" AND ").Append(column).Append(" = ").Append(parameter);
        parameters.Add((parameter, value));
    }

    // The daemon-reported birth wins over the Hub clock, clamped so a clock
    // running ahead cannot mint future observations.
    private static long ClampedFirstSeen(ParsedFinding finding, long seenAtMs)
    {
        return Math.Min(finding.FirstSeenMs ?? seenAtMs, seenAtMs);
    }

    // The daemon's last detection, not the poll that read it: a finding the daemon
    // still holds but no longer detects must age. Clamped to the Hub clock so a
    // daemon clock running ahead cannot keep it fresh; the poll time without one.
    private static long ClampedSeen(ParsedFinding finding, long observedAtMs)
    {
        return Math.Min(finding.StoredAtMs ?? observedAtMs, observedAtMs);
    }

    /// <summary>
    ///     The lone stored finding the incoming one most likely mutated from:
    ///     same service, detector and endpoint, different template hash, seen
    ///     within the lineage window. Null for an already-known signature (the
    ///     steady-state path, answered by a cheap primary-key probe before any
    ///     candidate scan), and null with several candidates, where naming one
    ///     would be a guess.
    /// </summary>
    private static async Task<LineageCandidate?> FindLineagePredecessorAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ParsedFinding finding,
        string batchSignatures,
        long observedAtMs,
        CancellationToken cancellationToken)
    {
        await using (var known = connection.CreateCommand())
        {
            known.Transaction = transaction;
            known.CommandText = "SELECT 1 FROM findings WHERE signature = $signature;";
            known.Parameters.AddWithValue(SignatureParameter, finding.Signature);
            if (await known.ExecuteScalarAsync(cancellationToken) is not null)
                return null;
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
                              SELECT candidate.signature, candidate.first_seen_ms,
                                     lineage.origin_first_seen_ms, lineage.depth
                              FROM findings AS candidate
                              LEFT JOIN finding_lineage AS lineage
                                ON lineage.successor_signature = candidate.signature
                              WHERE candidate.service = $service
                                AND candidate.finding_type = $finding_type
                                AND candidate.endpoint = $endpoint
                                AND candidate.template_hash <> $template_hash
                                AND candidate.last_seen_ms >= $window_start
                                -- Strictly before this poll: a finding seen at or after it is still current.
                                AND candidate.last_seen_ms < $observed_at
                                -- Two findings of the same batch are two current problems, not a
                                -- mutation. last_seen alone cannot tell: it is the daemon's
                                -- detection, older than this poll.
                                AND candidate.signature NOT IN (SELECT value FROM json_each($batch_signatures))
                                -- Already superseded: without this, the second mutation in a
                                -- chain always sees two candidates and never links.
                                AND candidate.signature NOT IN (SELECT predecessor_signature FROM finding_lineage)
                              LIMIT 2;
                              """;
        command.Parameters.AddWithValue(ServiceParameter, finding.Service);
        command.Parameters.AddWithValue(FindingTypeParameter, finding.FindingType);
        command.Parameters.AddWithValue(EndpointParameter, finding.Endpoint);
        command.Parameters.AddWithValue("$template_hash", finding.TemplateHash);
        command.Parameters.AddWithValue("$batch_signatures", batchSignatures);
        command.Parameters.AddWithValue("$window_start", observedAtMs - LineageWindowMs);
        command.Parameters.AddWithValue(ObservedAtParameter, observedAtMs);

        LineageCandidate? candidate = null;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (candidate is not null)
                return null;
            var firstSeen = reader.GetInt64(1);
            // Inherit the predecessor's own chain when it has one, so the
            // origin and depth live on this row and survive every purge.
            var origin = reader.IsDBNull(2) ? firstSeen : Math.Min(reader.GetInt64(2), firstSeen);
            var depth = reader.IsDBNull(3) ? 1 : reader.GetInt32(3) + 1;
            candidate = new LineageCandidate(reader.GetString(0), firstSeen, origin, depth);
        }

        return candidate;
    }

    private static async Task InsertLineageAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string successorSignature,
        LineageCandidate predecessor,
        long observedAtMs,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // OR IGNORE: a replayed import must not fail on the existing link.
        command.CommandText = """
                              INSERT OR IGNORE INTO finding_lineage(
                                successor_signature, predecessor_signature, predecessor_first_seen_ms,
                                origin_first_seen_ms, depth, linked_at_ms, method)
                              VALUES ($successor, $predecessor, $predecessor_first_seen,
                                $origin_first_seen, $depth, $linked_at, 'endpoint_template');
                              """;
        command.Parameters.AddWithValue("$successor", successorSignature);
        command.Parameters.AddWithValue("$predecessor", predecessor.Signature);
        command.Parameters.AddWithValue("$predecessor_first_seen", predecessor.FirstSeenMs);
        command.Parameters.AddWithValue("$origin_first_seen", predecessor.OriginFirstSeenMs);
        command.Parameters.AddWithValue("$depth", predecessor.Depth);
        command.Parameters.AddWithValue("$linked_at", observedAtMs);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task UpsertFindingAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ParsedFinding finding,
        long firstSeenMs,
        long seenAtMs,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
                              INSERT INTO findings(
                                signature, service, finding_type, severity, endpoint,
                                template_hash, sample_trace_id, first_seen_ms, last_seen_ms,
                                max_confidence, max_confidence_rank)
                              VALUES (
                                $signature, $service, $finding_type, $severity, $endpoint,
                                $template_hash, $sample_trace_id, $first_seen, $observed_at,
                                $confidence, $confidence_rank)
                              ON CONFLICT(signature) DO UPDATE SET
                                -- Only a newer observation may replace the envelope and its indexed columns:
                                -- a slower source polled earlier must not overwrite a fresher severity or trace.
                                service = IIF(excluded.last_seen_ms >= findings.last_seen_ms,
                                  excluded.service, findings.service),
                                finding_type = IIF(excluded.last_seen_ms >= findings.last_seen_ms,
                                  excluded.finding_type, findings.finding_type),
                                severity = IIF(excluded.last_seen_ms >= findings.last_seen_ms,
                                  excluded.severity, findings.severity),
                                endpoint = IIF(excluded.last_seen_ms >= findings.last_seen_ms,
                                  excluded.endpoint, findings.endpoint),
                                template_hash = IIF(excluded.last_seen_ms >= findings.last_seen_ms,
                                  excluded.template_hash, findings.template_hash),
                                sample_trace_id = IIF(excluded.last_seen_ms >= findings.last_seen_ms,
                                  excluded.sample_trace_id, findings.sample_trace_id),
                                first_seen_ms = MIN(findings.first_seen_ms, excluded.first_seen_ms),
                                last_seen_ms = MAX(findings.last_seen_ms, excluded.last_seen_ms),
                                max_confidence = CASE
                                  WHEN excluded.max_confidence_rank > findings.max_confidence_rank
                                  THEN excluded.max_confidence ELSE findings.max_confidence END,
                                max_confidence_rank = MAX(findings.max_confidence_rank, excluded.max_confidence_rank);
                              -- After the row: last_seen_ms is now the newer of the two, which this
                              -- observation reaches only when it is not older than the stored one.
                              INSERT INTO finding_envelopes(signature, finding_json)
                              SELECT $signature, $finding_json
                              WHERE $observed_at >= (SELECT last_seen_ms FROM findings WHERE signature = $signature)
                              ON CONFLICT(signature) DO UPDATE SET finding_json = excluded.finding_json;
                              """;
        command.Parameters.AddWithValue(SignatureParameter, finding.Signature);
        command.Parameters.AddWithValue("$finding_json", finding.EnvelopeJson);
        command.Parameters.AddWithValue(ServiceParameter, finding.Service);
        command.Parameters.AddWithValue(FindingTypeParameter, finding.FindingType);
        command.Parameters.AddWithValue("$severity", finding.Severity);
        command.Parameters.AddWithValue(EndpointParameter, finding.Endpoint);
        command.Parameters.AddWithValue("$template_hash", finding.TemplateHash);
        command.Parameters.AddWithValue("$sample_trace_id", (object?)finding.TraceId ?? DBNull.Value);
        command.Parameters.AddWithValue(FirstSeenParameter, firstSeenMs);
        command.Parameters.AddWithValue(ObservedAtParameter, seenAtMs);
        command.Parameters.AddWithValue("$confidence", finding.Confidence);
        command.Parameters.AddWithValue("$confidence_rank", finding.ConfidenceRank);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task UpsertFindingSourceAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        SourceSnapshot source,
        ParsedFinding finding,
        long firstSeenMs,
        long seenAtMs,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
                              INSERT INTO finding_sources(
                                signature, source_id, source_name, environment, producer_version,
                                first_seen_ms, last_seen_ms, severity, first_observed_day, service,
                                finding_type, endpoint, sample_trace_id)
                              VALUES (
                                $signature, $source_id, $source_name, $environment, $producer_version,
                                $first_seen, $observed_at, $severity, $day, $service,
                                $finding_type, $endpoint, $sample_trace_id)
                              ON CONFLICT(signature, source_id) DO UPDATE SET
                                source_name = excluded.source_name,
                                environment = excluded.environment,
                                producer_version = excluded.producer_version,
                                -- A push and a poll of one source each read the clock before waiting on the
                                -- write gate, so the older observation can commit last and must not win.
                                severity = IIF(excluded.last_seen_ms >= finding_sources.last_seen_ms,
                                  excluded.severity, finding_sources.severity),
                                service = IIF(excluded.last_seen_ms >= finding_sources.last_seen_ms,
                                  excluded.service, finding_sources.service),
                                finding_type = IIF(excluded.last_seen_ms >= finding_sources.last_seen_ms,
                                  excluded.finding_type, finding_sources.finding_type),
                                endpoint = IIF(excluded.last_seen_ms >= finding_sources.last_seen_ms,
                                  excluded.endpoint, finding_sources.endpoint),
                                sample_trace_id = IIF(excluded.last_seen_ms >= finding_sources.last_seen_ms,
                                  excluded.sample_trace_id, finding_sources.sample_trace_id),
                                -- Set once: a MIN(day) read later would move with the purge.
                                first_observed_day = COALESCE(
                                  finding_sources.first_observed_day, excluded.first_observed_day),
                                first_seen_ms = MIN(finding_sources.first_seen_ms, excluded.first_seen_ms),
                                last_seen_ms = MAX(finding_sources.last_seen_ms, excluded.last_seen_ms);
                              -- The copy's envelope, on the rule of findings' own.
                              INSERT INTO finding_source_envelopes(signature, source_id, finding_json)
                              SELECT $signature, $source_id, $finding_json
                              WHERE $observed_at >= (SELECT last_seen_ms FROM finding_sources
                                                     WHERE signature = $signature AND source_id = $source_id)
                              ON CONFLICT(signature, source_id) DO UPDATE SET finding_json = excluded.finding_json;
                              -- The WHERE keeps the worst severity of the day and makes a repeated
                              -- observation a true no-op.
                              INSERT INTO finding_observations(signature, source_id, day, severity, severity_rank)
                              VALUES ($signature, $source_id, $day, $severity, $severity_rank)
                              ON CONFLICT(signature, source_id, day) DO UPDATE SET
                                severity = excluded.severity,
                                severity_rank = excluded.severity_rank
                              WHERE excluded.severity_rank > finding_observations.severity_rank;
                              INSERT INTO finding_groupings(signature, source_id, grouping, last_seen_ms)
                              SELECT $signature, $source_id, $grouping, $observed_at WHERE $grouping IS NOT NULL
                              ON CONFLICT(signature, source_id, grouping) DO UPDATE SET
                                last_seen_ms = MAX(finding_groupings.last_seen_ms, excluded.last_seen_ms);
                              """ + FindingAttributesUpsert;
        command.Parameters.AddWithValue(SignatureParameter, finding.Signature);
        command.Parameters.AddWithValue(SourceIdParameter, source.SourceId);
        command.Parameters.AddWithValue("$source_name", source.SourceName);
        command.Parameters.AddWithValue("$environment", source.Environment);
        command.Parameters.AddWithValue("$producer_version", source.ProducerVersion);
        command.Parameters.AddWithValue(FirstSeenParameter, firstSeenMs);
        command.Parameters.AddWithValue(ObservedAtParameter, seenAtMs);
        command.Parameters.AddWithValue("$finding_json", finding.EnvelopeJson);
        command.Parameters.AddWithValue(ServiceParameter, finding.Service);
        command.Parameters.AddWithValue("$severity", finding.Severity);
        command.Parameters.AddWithValue(FindingTypeParameter, finding.FindingType);
        command.Parameters.AddWithValue(EndpointParameter, finding.Endpoint);
        command.Parameters.AddWithValue("$sample_trace_id", (object?)finding.TraceId ?? DBNull.Value);
        command.Parameters.AddWithValue("$severity_rank", FindingParser.SeverityRank(finding.Severity));
        command.Parameters.AddWithValue("$day", seenAtMs / DayMs);
        command.Parameters.AddWithValue("$grouping", (object?)finding.Grouping ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task UpsertHeartbeatAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        SourceSnapshot source,
        ParsedFinding finding,
        long seenAtMs,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
                              INSERT INTO endpoint_heartbeats(source_id, service, endpoint, last_seen_any_ms)
                              VALUES ($source_id, $service, $endpoint, $observed_at)
                              ON CONFLICT(source_id, service, endpoint) DO UPDATE SET
                                last_seen_any_ms = MAX(endpoint_heartbeats.last_seen_any_ms, excluded.last_seen_any_ms);
                              """;
        command.Parameters.AddWithValue(SourceIdParameter, source.SourceId);
        command.Parameters.AddWithValue(ServiceParameter, finding.Service);
        command.Parameters.AddWithValue(EndpointParameter, finding.Endpoint);
        command.Parameters.AddWithValue(ObservedAtParameter, seenAtMs);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed record LineageCandidate(string Signature, long FirstSeenMs, long OriginFirstSeenMs, int Depth);
}

/// <summary>A request's write found the write lock held past WriteGateWait; nothing was written.</summary>
public sealed class WriteGateBusyException() : Exception("The write lock is held by a long write.");
