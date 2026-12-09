using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Access;
using PerfSentinelHub.Analysis;
using PerfSentinelHub.Collection;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Jira;
using PerfSentinelHub.Links;
using PerfSentinelHub.Recaps;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Api;

public static partial class ApiEndpoints
{
    // A deep OFFSET is a scan: SQLite steps over every skipped row.
    private const string ImportLogCategory = "ImportApi";

    private const int MaxFindingOffset = 1_000_000;

    // What a body read is capped at unless its route says otherwise.
    private const int MaxBodyBytes = 2 * 1024 * 1024;

    // One incident carries up to a thousand frozen findings: the cap of one daemon page.
    private const int IncidentImportMaxBytes = 4 * 1024 * 1024;

    // A hundred episodes of two templates each: the daemon's own cap per batch.
    private const int CorrelationImportMaxBytes = 1024 * 1024;

    // Twice the daemon's own 4 MiB bound on a ledger page.
    private const int DetectionImportMaxBytes = 8 * 1024 * 1024;

    // Under the engine's default max_signatures_per_day; the daemon caps again at its own value.
    private const int MaxWatchSignatures = 10_000;

    // An import slot is held across its body read: a daemon on a working link sends 8 MiB in
    // seconds, so a read this long is a trickle, and it gives the slot back.
    private static readonly TimeSpan ImportBodyDeadline = TimeSpan.FromSeconds(60);

    /// <summary>
    ///     A request whose write found the lock held past WriteGateWait answers what the bounded
    ///     writes answer: 503 with Retry-After: 1 and no body. Nothing was written.
    /// </summary>
    public static void UseWriteGateBusy(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (WriteGateBusyException) when (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                context.Response.Headers.RetryAfter = "1";
            }
        });
    }

    public static void MapHubApi(this WebApplication app)
    {
        app.MapGet("/api/status", GetStatusAsync);
        app.MapGet("/api/sources", GetSourcesAsync);
        app.MapGet("/api/sources/{sourceId}/daemon", GetDaemonViewAsync);
        // Never anonymous: each of the two spends a daemon's write key in the caller's name.
        app.MapGet("/api/sources/{sourceId}/acks", GetSourceAcksAsync);
        app.MapPost("/api/sources/{sourceId}/acks", CreateAckAsync);
        app.MapPost("/api/sources/{sourceId}/acks/revoke", RevokeAckAsync);
        // Never anonymous: an action is taken in somebody's name.
        app.MapPost("/api/actions", CreateActionAsync);
        app.MapPatch("/api/actions", UpdateActionAsync);
        if (app.Services.GetRequiredService<IOptions<HubOptions>>().Value.Jira is not null)
            MapJiraApi(app);
        // Never anonymous: a label is set in somebody's name.
        app.MapPut("/api/labels", SetLabelAsync);
        app.MapPut("/api/labels/services", SetServiceLabelAsync);
        // Never anonymous: the recap is built from the copies the caller reads, as the findings are.
        app.MapGet("/api/recap", GetRecapAsync);
        app.MapGet("/api/recap/filters", GetRecapFiltersAsync);
        // Never anonymous: ack kinds are served only by the never-anonymous /api/sources/{id}/acks,
        // and the panel that reads this route lives in the recap.
        app.MapGet("/api/detectors/precision", GetDetectorPrecisionAsync);
        // Never anonymous: a job is read only by the audience it was computed for.
        app.MapPost("/api/recap/jobs", StartRecapJob);
        app.MapGet("/api/recap/jobs/{id}", GetRecapJob);
        app.MapGet("/api/recap/jobs/{id}/result", GetRecapJobResult);
        app.MapDelete("/api/recap/jobs/{id}", CancelRecapJob);
        // Never anonymous: a frozen report is read by who made it or by a recaps.read holder, and made in a name.
        // The page sits outside /api so a browser that follows the mailed link is signed in by redirect.
        app.MapGet("/api/recap/reports", GetRecapReportsAsync);
        app.MapPost("/api/recap/reports", CreateRecapReportAsync);
        app.MapGet("/api/recap/reports/{id}", GetRecapReportAsync);
        app.MapGet("/recaps/{id}/{view}.html", GetRecapReportHtmlAsync);
        // Never anonymous: a key is managed in somebody's name.
        app.MapGet("/api/cards/keys", GetCardKeysAsync);
        app.MapPost("/api/cards/keys/rotate", RotateCardKeyAsync);
        app.MapPost("/api/cards/keys/revoke", RevokeCardKeyAsync);
        // Never anonymous: a card is made in somebody's name. Only the attachment check reaches the network.
        app.MapGet("/api/cards/options", GetCardOptionsAsync);
        app.MapPost("/api/cards/render", RenderCardAsync);
        app.MapPost("/api/cards/attachment", CheckCardAttachmentAsync);
        // AllowAnonymous is inert without Hub:Auth. With it, these are the routes a
        // machine calls: IDE plugins and CI read findings, a dashboard reads incidents and
        // correlations, a daemon pushes with its key. With Hub:Access the reads need a
        // caller too, a machine token for a machine.
        var findings = app.MapGet("/api/findings", GetFindingsAsync);
        var byTrace = app.MapGet("/api/findings/{traceId}", GetFindingsByTraceAsync);
        var incidents = app.MapGet("/api/incidents", GetIncidentsAsync);
        var incident = app.MapGet("/api/incidents/{id}", GetIncidentAsync);
        var correlations = app.MapGet("/api/correlations", GetCorrelationsAsync);
        if (app.Services.GetRequiredService<AccessPolicy>().Enabled)
        {
            // Any caller, even one no grant reaches. With access off it is not mapped.
            app.MapGet("/api/access", GetAccessAsync);
        }
        else
        {
            findings.AllowAnonymous();
            byTrace.AllowAnonymous();
            incidents.AllowAnonymous();
            incident.AllowAnonymous();
            correlations.AllowAnonymous();
        }

        app.MapPost("/api/incidents/refresh", RefreshIncidentsAsync);
        app.MapPost("/api/import/findings", ImportFindingsAsync).AllowAnonymous();
        app.MapPost("/api/import/incidents", ImportIncidentsAsync).AllowAnonymous();
        app.MapPost("/api/import/correlations", ImportCorrelationsAsync).AllowAnonymous();
        app.MapPost("/api/import/detections", ImportDetectionsAsync).AllowAnonymous();
        app.MapPost("/api/import/detections/by-grouping", ImportDetectionsByGroupingAsync).AllowAnonymous();
        app.MapPost("/api/import/disclosures", ImportDisclosuresAsync).AllowAnonymous();
        app.MapGet("/api/disclosures", GetDisclosuresAsync);
        app.MapGet("/api/disclosures/{id}", GetDisclosureAsync);
        app.MapGet("/api/disclosures/{id}/files/{name}", GetDisclosureFileAsync);
        app.MapPost("/api/disclosures/{id}/share-links", CreateShareLinkAsync);
        app.MapDelete("/api/disclosures/{id}/share-links/{linkId}", RevokeShareLinkAsync);
        app.MapPost("/api/disclosures/{id}/withdraw", WithdrawDisclosureAsync);
        app.MapPost("/api/disclosures/{id}/deliveries/{deliveryId}/retry", RetryDeliveryAsync);
        app.MapPost("/api/disclosures/{id}/render", RenderDisclosureAsync);
        app.MapGet("/health/live", TypedResults.Ok).AllowAnonymous();
        app.MapGet("/health/ready", (HubDatabase database) =>
                database.IsReady ? Results.Ok() : Results.StatusCode(StatusCodes.Status503ServiceUnavailable))
            .AllowAnonymous();
    }

    // Every parameter is the route's own or a collaborator the router injects.
#pragma warning disable S107
    private static async Task<IResult> GetStatusAsync(
        HttpRequest request,
        EngineProbe engine,
        UpdateChecker updates,
        HubDatabase database,
        AccessPolicy access,
        IOptions<HubOptions> hubOptions,
        JiraHealth jiraHealth,
        CancellationToken cancellationToken)
#pragma warning restore S107
    {
        if (!access.ReachesAnything(request.HttpContext))
            return NoGrant();
        var analysis = hubOptions.Value.Analysis;
        var jira = hubOptions.Value.Jira;
        return TypedResults.Ok(new StatusResponse(
            "perf-sentinel-hub",
            HubVersion.Current,
            KnownIdentity(request, analysis),
            engine.Version,
            updates.LatestEngineVersion,
            updates.LatestHubVersion,
            await database.CountPendingRunsAsync(cancellationToken),
            analysis.Workers,
            new StatusLimits(
                analysis.MaxTracesCap,
                (int)analysis.Timeout.TotalSeconds,
                (int)analysis.ReportRetention.TotalHours,
                analysis.MaxTracesEmbedded,
                hubOptions.Value.MaxReadLimit,
                analysis.FetchConcurrencyWarn,
                analysis.FetchConcurrencyMax,
                DetectionOverrides.ReadsFetchConcurrency(engine.Version),
                analysis.EngineMemoryLimitMiB,
                DetectionOverrides.ReadsMemoryLimit(engine.Version)),
            [.. DetectionOverrides.SchemaFor(engine.Version)],
            hubOptions.Value.Disclosures.Enabled &&
            !access.Scope(request.HttpContext, AccessPermissions.DisclosuresRead).IsNothing
                ? true
                : null,
            hubOptions.Value.Cards.Enabled &&
            !access.Scope(request.HttpContext, AccessPermissions.CardsWrite).IsNothing
                ? engine.SupportsCard
                : null,
            jira?.Site is { } site
                ? new JiraStatus(true, site, jiraHealth.LastError, jiraHealth.LastSuccessAtMs)
                : null,
            jira is null ? null : SessionEmail(request, hubOptions.Value.Auth)));
    }

    // The e-mail a provider session carries, which the take dialog looks the caller up in Jira by: an e-mail
    // claim, or the identity itself when Hub:Auth records the provider's email field as the identity.
    private static string? SessionEmail(HttpRequest request, AuthOptions auth)
    {
        var user = request.HttpContext.User;
        return Sanitized(user.FindFirst(ClaimTypes.Email)?.Value ??
                         (auth.IdentityClaim == "email" ? SessionName(request) : null));
    }

    // Who the caller is, rather than any record, is refused: no permission anywhere.
    private static JsonHttpResult<AnalysisProblem> NoGrant()
    {
        return Problem(StatusCodes.Status403Forbidden, ProblemCodes.NoGrant, "No grant on this Hub reaches you.");
    }

    // A listing answers 403 rather than [] when its permission is held nowhere: a CI gate
    // whose token has no grant must fail loudly, not pass on an empty page.
    private static JsonHttpResult<AnalysisProblem> NoFindingsRead()
    {
        return Problem(StatusCodes.Status403Forbidden, ProblemCodes.NoFindingsRead,
            "No grant gives you findings.read on this Hub.");
    }

    private static async Task<IResult> GetSourcesAsync(
        HttpContext context,
        HubDatabase database,
        AccessPolicy access,
        IOptions<HubOptions> options,
        SignatureRate rate,
        CancellationToken cancellationToken)
    {
        if (!access.ReachesAnything(context))
            return NoGrant();
        var states = await database.QuerySourceStatesAsync(cancellationToken);
        var reads = await database.QueryIncidentReadsAsync(cancellationToken);
        var ackReads = await database.QueryAckReadsAsync(cancellationToken);
        IReadOnlyList<SourceResponse> sources =
        [
            .. access.Sources(context, options.Value.Sources).Select(source =>
            {
                states.TryGetValue(source.Id, out var state);
                reads.TryGetValue(source.Id, out var read);
                ackReads.TryGetValue(source.Id, out var ackRead);
                return new SourceResponse(
                    source.Id,
                    source.Name,
                    source.Environment,
                    source.Kind,
                    source.RetentionHours,
                    // A source that has never failed is reachable, including one
                    // that has never been observed at all: the Hub has no evidence
                    // against it, and a trace backend is never polled.
                    state?.UnreachableSinceMs is null,
                    state?.LastAttemptMs,
                    state?.LastSuccessMs,
                    state?.UnreachableSinceMs,
                    state?.ProducerVersion,
                    state?.LastErrorCode,
                    source.PublicEndpointArgument,
                    source.EngineSubcommand,
                    source.PublishedAuthHeaderName,
                    read?.State,
                    read?.LastReadMs,
                    ackRead?.State,
                    ackRead?.LastReadMs,
                    source.HasAckCredential,
                    rate.NewSignaturesLastHour(source.Id),
                    rate.IsAbnormal(source.Id),
                    access.Permissions(context, source));
            })
        ];
        return TypedResults.Ok(sources);
    }

    private static async Task<IResult> ImportFindingsAsync(
        HttpRequest request,
        HubDatabase database,
        ImportAdmission<ImportMetrics> admission,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (AdmitImport(request, options, admission.Gate, admission.Refuse, out var source) is { } refused)
            return refused;

        try
        {
            var payload = await ReadImportBodyAsync(request, admission.Clock, MaxBodyBytes, cancellationToken);
            if (payload is null)
                return admission.Refuse(ImportRejection.TooLarge,
                    TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge));

            ParsedImport import;
            try
            {
                import = FindingParser.ParseImport(payload);
            }
            catch (ImportBatchTooLargeException)
            {
                return admission.Refuse(ImportRejection.TooLarge,
                    TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge));
            }
            catch (InvalidDataException)
            {
                return admission.Refuse(ImportRejection.BadRequest, TypedResults.BadRequest());
            }

            if (import.Batch.Findings.Count == 0)
                return admission.Refuse(ImportRejection.BadRequest, TypedResults.BadRequest());
            var stored = await database.TryUpsertBatchAsync(
                new SourceSnapshot(source.Id, source.Name, source.Environment, import.ProducerVersion),
                import.Batch,
                timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
                cancellationToken);
            if (!stored)
            {
                request.HttpContext.Response.Headers.RetryAfter = "1";
                return admission.Refuse(ImportRejection.WriteTimeout,
                    TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable));
            }

            if (import.Batch.RejectedCount > 0)
                LogRejectedImportedFindings(
                    loggerFactory.CreateLogger(ImportLogCategory),
                    source.Id,
                    import.Batch.RejectedCount);
            return TypedResults.Ok(new ImportResponse(import.Batch.Findings.Count, import.Batch.RejectedCount));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TypedResults.StatusCode(StatusCodes.Status408RequestTimeout);
        }
        finally
        {
            admission.Gate.Exit(source.Id);
        }
    }

    /// <summary>
    ///     What every import checks before reading its body: the query names one
    ///     source, the key is that source's, and a gate slot is free. Null when
    ///     the request may proceed, the refusal otherwise, already counted. The
    ///     caller owns the slot and exits it.
    /// </summary>
    private static IResult? AdmitImport(
        HttpRequest request,
        IOptions<HubOptions> options,
        ImportGate gate,
        Func<ImportRejection, IResult, IResult> refuse,
        out SourceOptions source)
    {
        source = null!;
        if (!HasValidUtf8(request.QueryString.Value) ||
            request.Query.Count != 1 ||
            !request.Query.TryGetValue("source_id", out var sourceIds) ||
            sourceIds.Count != 1 ||
            string.IsNullOrEmpty(sourceIds[0]))
            return refuse(ImportRejection.BadRequest, TypedResults.BadRequest());
        var match = options.Value.Sources.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, sourceIds[0], StringComparison.Ordinal));
        if (match is null || !IsAuthorized(request, match.ImportApiKey))
            return refuse(ImportRejection.Unauthorized, TypedResults.Unauthorized());
        if (!gate.TryEnter(match.Id))
        {
            request.HttpContext.Response.Headers.RetryAfter = "1";
            return refuse(ImportRejection.GateFull,
                TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable));
        }

        source = match;
        return null;
    }

    /// <summary>
    ///     An admitted import's body, read under its cap and parsed, or the refusal it earned,
    ///     already counted: 413 past the cap or the batch limit, 400 for what the parser
    ///     refuses. The incident, correlation and detection imports share it, their parsers differ.
    /// </summary>
    private static async Task<(T Import, IResult? Rejected)> ReadImportAsync<T>(
        HttpRequest request,
        int maxBytes,
        Func<ReadOnlyMemory<byte>, T> parse,
        Func<ImportRejection, IResult, IResult> refuse,
        TimeProvider clock,
        CancellationToken cancellationToken)
        where T : class
    {
        var payload = await ReadImportBodyAsync(request, clock, maxBytes, cancellationToken);
        if (payload is null)
            return (null!, refuse(ImportRejection.TooLarge,
                TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge)));
        try
        {
            return (parse(payload), null);
        }
        catch (ImportBatchTooLargeException)
        {
            return (null!, refuse(ImportRejection.TooLarge,
                TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge)));
        }
        // The second is an unpaired surrogate or invalid UTF-8 in a string, which the reader cannot hand over.
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
        {
            return (null!, refuse(ImportRejection.BadRequest, TypedResults.BadRequest()));
        }
    }

    /// <summary>
    ///     What the incident, correlation and detection pushes share: admission, the body read
    ///     and parsed under its cap, then <paramref name="store" />, which answers null when the
    ///     write lock was not taken (503 with Retry-After). The gate slot is always freed.
    /// </summary>
    private static async Task<IResult> PushImportAsync<TMetrics, T>(
        HttpRequest request,
        IOptions<HubOptions> options,
        ImportAdmission<TMetrics> admission,
        int maxBytes,
        Func<ReadOnlyMemory<byte>, T> parse,
        Func<SourceOptions, T, Task<IResult?>> store,
        CancellationToken cancellationToken)
        where TMetrics : ImportMetrics
        where T : class
    {
        if (AdmitImport(request, options, admission.Gate, admission.Refuse, out var source) is { } refused)
            return refused;
        try
        {
            var (import, rejected) =
                await ReadImportAsync(request, maxBytes, parse, admission.Refuse, admission.Clock, cancellationToken);
            if (rejected is not null)
                return rejected;
            if (await store(source, import) is { } stored)
                return stored;
            request.HttpContext.Response.Headers.RetryAfter = "1";
            return admission.Refuse(ImportRejection.WriteTimeout,
                TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return TypedResults.StatusCode(StatusCodes.Status408RequestTimeout);
        }
        finally
        {
            admission.Gate.Exit(source.Id);
        }
    }

    private static Task<IResult> ImportIncidentsAsync(
        HttpRequest request,
        HubDatabase database,
        ImportAdmission<IncidentImportMetrics> admission,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        IncidentLinkQueue links)
    {
        // The token minimal APIs bind is this one, read here to keep the parameter list short.
        var cancellationToken = request.HttpContext.RequestAborted;
        return PushImportAsync(request, options, admission, IncidentImportMaxBytes, IncidentParser.ParseImport,
            async (source, import) =>
            {
                if (import.Page.Incidents.Count == 0)
                    return admission.Refuse(ImportRejection.BadRequest, TypedResults.BadRequest());
                if (await database.TryUpsertPushedIncidentsAsync(source.Id, import.Page.Incidents,
                        timeProvider.GetUtcNow().ToUnixTimeMilliseconds(), cancellationToken) is not { } changed)
                    return null;
                foreach (var id in changed)
                    links.Enqueue(new IncidentKey(id, source.Id));
                if (import.Page.RejectedCount > 0)
                    LogRejectedImportedIncidents(loggerFactory.CreateLogger(ImportLogCategory), source.Id,
                        import.Page.RejectedCount);
                return TypedResults.Ok(new ImportResponse(import.Page.Incidents.Count, import.Page.RejectedCount));
            }, cancellationToken);
    }

    private static Task<IResult> ImportCorrelationsAsync(
        HttpRequest request,
        HubDatabase database,
        ImportAdmission<CorrelationImportMetrics> admission,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        return PushImportAsync(request, options, admission, CorrelationImportMaxBytes, CorrelationParser.ParseImport,
            async (source, import) =>
            {
                if (import.Episodes.Count == 0)
                    return admission.Refuse(ImportRejection.BadRequest, TypedResults.BadRequest());
                if (!await database.TryUpsertEpisodesAsync(source.Id, import.Episodes,
                        timeProvider.GetUtcNow().ToUnixTimeMilliseconds(), cancellationToken))
                    return null;
                if (import.RejectedCount > 0)
                    LogRejectedImportedEpisodes(loggerFactory.CreateLogger(ImportLogCategory), source.Id,
                        import.RejectedCount);
                return TypedResults.Ok(new ImportResponse(import.Episodes.Count, import.RejectedCount));
            }, cancellationToken);
    }

    private static Task<IResult> ImportDetectionsAsync(
        HttpRequest request,
        HubDatabase database,
        ImportAdmission<DetectionImportMetrics> admission,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory)
    {
        // A split page has a route of its own.
        return PushDetectionsAsync(request, database, admission, options, timeProvider, loggerFactory, false);
    }

    private static Task<IResult> ImportDetectionsByGroupingAsync(
        HttpRequest request,
        HubDatabase database,
        ImportAdmission<DetectionImportMetrics> admission,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory)
    {
        return PushDetectionsAsync(request, database, admission, options, timeProvider, loggerFactory, true);
    }

    private static Task<IResult> PushDetectionsAsync(
        HttpRequest request,
        HubDatabase database,
        ImportAdmission<DetectionImportMetrics> admission,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        bool split)
    {
        // The token minimal APIs bind is this one, read here to keep the parameter list short.
        var cancellationToken = request.HttpContext.RequestAborted;
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        // No refusal for an empty page: the midnight seal often arrives as a day with no rows.
        return PushImportAsync(request, options, admission, DetectionImportMaxBytes,
            payload => DetectionLedgerParser.ParsePage(payload, nowMs),
            async (source, page) =>
            {
                if (page.Split != split)
                    return admission.Refuse(ImportRejection.BadRequest, TypedResults.BadRequest());
                var result = await database.TryMergeDetectionPageAsync(source.Id, page, nowMs, cancellationToken);
                if (!result.Merged)
                    return null;
                if (result.Foreign)
                    LogForeignDetectionPage(loggerFactory.CreateLogger(ImportLogCategory), source.Id, page.LedgerId,
                        result.SkippedCounts);
                // Read outside the write gate, and always sent: the daemon replaces its list on every answer.
                var watch = await database.ReadWatchAsync(source.Id, MaxWatchSignatures, cancellationToken);
                // Rows left out for the ledger's other form are not accepted, and not rejected either.
                return TypedResults.Ok(new DetectionImportResponse(page.Counts.Count - result.SkippedCounts, 0,
                    watch, result.LedgerSplit switch { true => "split", false => "unsplit", null => null }));
            },
            cancellationToken);
    }

    private static async Task GetFindingsAsync(
        HttpContext context,
        HubDatabase database,
        AccessPolicy access,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        var scope = access.Scope(context, AccessPermissions.FindingsRead);
        if (scope.IsNothing)
        {
            await NoFindingsRead().ExecuteAsync(context);
            return;
        }

        if (!TryParseQuery(context.Request, options.Value, access.Sources(context, options.Value.Sources),
                out var query))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var rows = await database.QueryFindingsAsync(query with { Access = Narrowing(scope) }, cancellationToken);
        await FindingEnvelopeWriter.WriteArrayAsync(
            context.Response,
            rows,
            timeProvider.GetUtcNow(),
            loggerFactory.CreateLogger("FindingsApi"),
            cancellationToken);
    }

    private static async Task GetFindingsByTraceAsync(
        string traceId,
        HttpContext context,
        HubDatabase database,
        AccessPolicy access,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory)
    {
        // The token minimal APIs bind is this one, read here to keep the parameter list short.
        var cancellationToken = context.RequestAborted;
        var scope = access.Scope(context, AccessPermissions.FindingsRead);
        if (scope.IsNothing)
        {
            await NoFindingsRead().ExecuteAsync(context);
            return;
        }

        // A scope matches the trace each copy in it reported, which another source's push cannot move.
        if (!HasValidUtf8(context.Request.QueryString.Value) ||
            context.Request.Query.Any(item => item.Value.Count != 1) ||
            !TryReadSourceScope(context.Request, access.Sources(context, options.Value.Sources), out var sourceIds))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var rows = await database.FindByTraceAsync(traceId, sourceIds, Narrowing(scope), cancellationToken);
        await FindingEnvelopeWriter.WriteArrayAsync(
            context.Response,
            rows,
            timeProvider.GetUtcNow(),
            loggerFactory.CreateLogger("FindingsApi"),
            cancellationToken);
    }

    // Null for an unrestricted scope, which keeps today's SQL.
    private static AccessScope? Narrowing(AccessScope scope)
    {
        return scope.Patterns is null ? null : scope;
    }

    private static bool TryParseQuery(
        HttpRequest request,
        HubOptions options,
        IReadOnlyList<SourceOptions> sources,
        out FindingQuery query)
    {
        query = null!;
        if (!HasValidUtf8(request.QueryString.Value) || request.Query.Any(item => item.Value.Count != 1))
            return false;

        if (!TryReadBounded(request, "limit", options.DefaultReadLimit, 1, options.MaxReadLimit, out var limit) ||
            !TryReadBounded(request, "offset", 0, 0, MaxFindingOffset, out var offset) ||
            !TryReadSourceScope(request, sources, out var sourceIds) ||
            !TryReadEpochMs(request, "from", out var fromMs) ||
            !TryReadEpochMs(request, "to", out var toMs) ||
            fromMs > toMs ||
            !TryReadSignature(request, out var signature))
            return false;

        var includeAcked = true;
        if (request.Query.TryGetValue("include_acked", out var rawIncludeAcked) &&
            !bool.TryParse(rawIncludeAcked[0], out includeAcked))
            return false;

        var status = ReadOptional(request, "status");
        if (status is not null and not ("active" or "likely_resolved" or "not_observed"))
            return false;

        query = new FindingQuery(
            ReadOptional(request, "service"),
            ReadOptional(request, "finding_type"),
            ReadOptional(request, "severity"),
            limit,
            includeAcked,
            status,
            offset,
            sourceIds,
            fromMs,
            toMs,
            signature,
            ReadOptional(request, "grouping"));
        return true;
    }

    // The rule lives in RecapSchedule.TryScope, which the scheduled reports share.
    private static bool TryReadSourceScope(
        HttpRequest request,
        IReadOnlyList<SourceOptions> sources,
        out IReadOnlyList<string>? sourceIds)
    {
        return RecapSchedule.TryScope(
            ReadOptional(request, "environment"), ReadOptional(request, "source_id"), sources, out sourceIds);
    }

    // Null when absent or blank. The shape of a signature is the daemon's rule,
    // the Hub bounds what it binds as it bounds what it mirrors.
    private static bool TryReadSignature(HttpRequest request, out string? signature)
    {
        signature = ReadOptional(request, "signature");
        return signature is null ||
               (signature.Length <= AckParser.MaxSignatureLength && !signature.Any(char.IsControl));
    }

    // Null when absent or blank. No sign and no padding: a dashboard passes its
    // time range as plain epoch milliseconds, and anything else is a mistake.
    private static bool TryReadEpochMs(HttpRequest request, string name, out long? value)
    {
        value = null;
        var raw = ReadOptional(request, name);
        if (raw is null)
            return true;
        if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
            return false;
        value = parsed;
        return true;
    }

    // A blank value reads as absent: Grafana sends a single space for its All
    // choice, which would otherwise empty the page of a free filter and answer
    // 400 on a closed set.
    private static string? ReadOptional(HttpRequest request, string name)
    {
        return request.Query.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value[0])
            ? value[0]
            : null;
    }

    private static bool HasValidUtf8(string? rawQuery)
    {
        if (string.IsNullOrEmpty(rawQuery))
            return true;

        var bytes = new List<byte>(rawQuery.Length);
        var index = 0;
        while (index < rawQuery.Length)
            if (rawQuery[index] == '%')
            {
                if (index + 2 >= rawQuery.Length ||
                    !byte.TryParse(rawQuery.AsSpan(index + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture,
                        out var value))
                    return false;
                bytes.Add(value);
                index += 3;
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(rawQuery[index].ToString()));
                index++;
            }

        try
        {
            _ = new UTF8Encoding(false, true).GetString(bytes.ToArray());
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool IsAuthorized(HttpRequest request, string? apiKey)
    {
        if (apiKey is null)
            return false;
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(request.Headers["X-API-Key"].ToString()));
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>
    ///     An admitted import's body, read under a deadline as well as the request's token: Kestrel's
    ///     minimum rate lets a trickled 8 MiB body take hours, and the read holds a shared gate slot.
    ///     The deadline's cancellation reaches the caller, which answers 408.
    /// </summary>
    private static async Task<byte[]?> ReadImportBodyAsync(
        HttpRequest request,
        TimeProvider clock,
        int maxBodyBytes,
        CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(ImportBodyDeadline, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        return await ReadBodyAsync(request, linked.Token, maxBodyBytes);
    }

    private static async Task<byte[]?> ReadBodyAsync(
        HttpRequest request,
        CancellationToken cancellationToken,
        int maxBodyBytes = MaxBodyBytes)
    {
        if (request.ContentLength > maxBodyBytes)
            return null;

        using var body = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (true)
        {
            var read = await request.Body.ReadAsync(buffer, cancellationToken);
            if (read == 0)
                return body.ToArray();
            if (body.Length + read > maxBodyBytes)
                return null;
            await body.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    // Every [LoggerMessage] of this class stays in this file: see LoggerMessageLayoutTests.
    [LoggerMessage(1301, LogLevel.Warning, "Source {SourceId} rejected {RejectedCount} imported findings.")]
    private static partial void LogRejectedImportedFindings(
        ILogger logger,
        string sourceId,
        int rejectedCount);

    [LoggerMessage(1302, LogLevel.Warning, "Source {SourceId} rejected {RejectedCount} imported incidents.")]
    private static partial void LogRejectedImportedIncidents(
        ILogger logger,
        string sourceId,
        int rejectedCount);

    [LoggerMessage(1303, LogLevel.Warning,
        "Source {SourceId} rejected {RejectedCount} imported correlation episodes.")]
    private static partial void LogRejectedImportedEpisodes(
        ILogger logger,
        string sourceId,
        int rejectedCount);

    [LoggerMessage(1304, LogLevel.Warning,
        "Source {SourceId} pushed a detection page in the other form than its ledger {LedgerId} is stored in, split by grouping or not; its {Skipped} counts were left out for the poll to read.")]
    private static partial void LogForeignDetectionPage(
        ILogger logger,
        string sourceId,
        string ledgerId,
        int skipped);

    [LoggerMessage(2010, LogLevel.Information,
        "Terminal sign-in approved by {Identity} ({Subject}) for {ClientAddress}, from another network: {OtherNetwork}.")]
    private static partial void LogDeviceApproved(
        ILogger logger, string identity, string subject, string clientAddress, bool otherNetwork);

    [LoggerMessage(2015, LogLevel.Information,
        "Terminal token {TokenId} issued to {ClientAddress} for {Identity} ({Subject}).")]
    private static partial void LogTokenIssued(ILogger logger, string tokenId, string? clientAddress, string identity,
        string subject);

    [LoggerMessage(2011, LogLevel.Information,
        "Terminal sign-in denied by {Identity} ({Subject}) for {ClientAddress}.")]
    private static partial void LogDeviceDenied(ILogger logger, string identity, string subject, string clientAddress);

    [LoggerMessage(2012, LogLevel.Information, "Terminal token {TokenId} of {Owner} revoked by {Actor}.")]
    private static partial void LogTokenRevoked(ILogger logger, string actor, string owner, string tokenId);

    [LoggerMessage(2013, LogLevel.Warning,
        "Terminal sign-in refused for {ClientAddress}: too many codes pending, from this address or in all.")]
    private static partial void LogDeviceCap(ILogger logger, string clientAddress);

    [LoggerMessage(2014, LogLevel.Warning,
        "Terminal sign-in is off: Hub:Auth:TrustedProxyNetworks is empty, so the Hub cannot tell clients apart behind a proxy.")]
    private static partial void LogTerminalSignInOff(ILogger logger);
}
