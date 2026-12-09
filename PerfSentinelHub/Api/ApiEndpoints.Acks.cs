using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Access;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Api;

public static partial class ApiEndpoints
{
    private const int MaxAckBodyBytes = 8 * 1024;

    // The daemon's own listing stops there, and the report says so past it.
    private const int MaxListedAcks = 1000;

    /// <summary>
    ///     The daemon acks the Hub mirrors at one source, for a report the Hub serves:
    ///     the list its Ack and Revoke buttons start from. Read from the mirror, which the
    ///     relay refreshes after each write, so the daemon is not asked. With access on, an
    ///     ack shows when the caller reads its copy there, or the whole source when the Hub
    ///     no longer holds the finding, the rule a revoke of it follows.
    /// </summary>
    private static async Task<IResult> GetSourceAcksAsync(
        string sourceId,
        HttpContext context,
        HubDatabase database,
        AccessPolicy access,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var reads = access.Scope(context, AccessPermissions.FindingsRead);
        if (access.Sources(context, options.Value.Sources).FirstOrDefault(candidate =>
                    string.Equals(candidate.Id, sourceId, StringComparison.Ordinal))
                is not { Kind: SourceKinds.Daemon, HasAckCredential: true } source || !reads.ReachesSource(source.Id))
            return Problem(StatusCodes.Status404NotFound, ProblemCodes.AcksNotRelayed,
                "This source relays no acknowledgments.");

        var listed = await database.ReadSourceAcksAsync(
            source.Id, timeProvider.GetUtcNow().ToUnixTimeMilliseconds(), MaxListedAcks, cancellationToken);
        IReadOnlyList<SourceAckResponse> visible =
        [
            .. listed
                .Where(ack => ack.Held
                    ? reads.Reads(new AccessCopy(source.Id, ack.Service, ack.Rows))
                    : reads.HoldsAtSource(source.Id))
                .Select(ack => new SourceAckResponse(ack.Signature, ack.By, ack.Reason, ack.At, ack.ExpiresAt, ack.Kind))
        ];
        return TypedResults.Json(visible, HubJsonContext.Default.IReadOnlyListSourceAckResponse);
    }

    private static Task<IResult> CreateAckAsync(
        string sourceId,
        HttpRequest request,
        AckRelay relay,
        AccessPolicy access,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        return RelayAckAsync(sourceId, false, request, relay, access, options.Value, timeProvider, cancellationToken);
    }

    // A POST of its own rather than a DELETE on the route above: the signature
    // travels in a body, which a DELETE is not sure to keep through a proxy.
    private static Task<IResult> RevokeAckAsync(
        string sourceId,
        HttpRequest request,
        AckRelay relay,
        AccessPolicy access,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        return RelayAckAsync(sourceId, true, request, relay, access, options.Value, timeProvider, cancellationToken);
    }

    /// <summary>
    ///     Writes an ack, or revokes one, at the daemon behind a source, with
    ///     that daemon's own write key. Every check comes before the daemon is
    ///     called, the caller first: nobody unnamed learns which sources relay.
    ///     With access on, a record outside the caller's read scope answers the 404 a
    ///     missing one does, and a readable one it may not write answers 403.
    /// </summary>
    // Every parameter is the route's own or a collaborator the router injects.
#pragma warning disable S107
    private static async Task<IResult> RelayAckAsync(
        string sourceId,
        bool revoke,
        HttpRequest request,
        AckRelay relay,
        AccessPolicy access,
        HubOptions options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
#pragma warning restore S107
    {
        if (RelayIdentity(request, options) is not { } identity)
            return Problem(
                StatusCodes.Status403Forbidden,
                ProblemCodes.UnknownCaller,
                "The Hub does not know who is asking, and an ack is taken in somebody's name.");
        // One answer for an unknown source, a trace backend and a daemon with
        // no ack credential, so the route tells nothing /api/sources does not.
        if (access.Sources(request.HttpContext, options.Sources).FirstOrDefault(candidate =>
                string.Equals(candidate.Id, sourceId, StringComparison.Ordinal))
            is not { Kind: SourceKinds.Daemon, HasAckCredential: true } source)
            return Problem(StatusCodes.Status404NotFound, ProblemCodes.AcksNotRelayed,
                "This source relays no acknowledgments.");
        if (RefuseForeignRequest(request) is { } refusal)
            return refusal;
        // From the configuration alone and before a slot is taken, so a caller who may ack
        // nothing here cannot hold both slots with slow bodies. It names no finding.
        var acks = access.Scope(request.HttpContext, AccessPermissions.AcksWrite);
        if (!acks.ReachesSource(source.Id))
            return Problem(StatusCodes.Status403Forbidden, ProblemCodes.AcksForbidden,
                "You may not acknowledge findings at this source.");
        if (!relay.Gate.TryEnter())
        {
            request.HttpContext.Response.Headers.RetryAfter = "1";
            return TypedResults.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        try
        {
            var payload = await ReadBodyAsync(request, cancellationToken, MaxAckBodyBytes);
            if (payload is null)
                return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
            if (AckWrite.TryParse(payload, revoke, nowMs, out var error) is not { } write)
                return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest,
                    error ?? "The request is invalid.");
            // The daemon acks any canonical signature. The Hub only spends the
            // key on one it holds at that source, which bounds what a caller
            // can grow the daemon's ack store by.
            var target = await relay.ReadTargetAsync(source, write, cancellationToken);
            if (Refuse(target, revoke, source.Id, access.Scope(request.HttpContext, AccessPermissions.FindingsRead),
                    acks) is { } refused)
                return refused;

            var answer = await relay.SendAsync(source, write, identity, cancellationToken);
            return answer.Detail is null
                ? TypedResults.NoContent()
                : Problem(answer.Status, answer.Code!, answer.Detail);
        }
        finally
        {
            relay.Gate.Exit();
        }
    }

    // Copies at other sources are ignored: the ack is taken at this one. A finding the Hub no
    // longer holds here, revoked through its mirrored ack, is judged on the source as a whole.
    private static JsonHttpResult<AnalysisProblem>? Refuse(AckTarget target, bool revoke, string sourceId,
        AccessScope reads, AccessScope acks)
    {
        const string readOnly = "You can read this finding at this source but not acknowledge it there.";
        // The cases read top to bottom; a switch on true would only hide them.
        // ReSharper disable once ConvertIfStatementToSwitchExpression
        if (target.Held && reads.Reads(new AccessCopy(sourceId, target.Service, target.Rows)))
            return acks.Writes(new AccessCopy(sourceId, target.Service, target.Rows))
                ? null
                : Problem(StatusCodes.Status403Forbidden, ProblemCodes.AckReadOnly, readOnly);
        if (!target.Held && revoke && target.Mirrored && reads.HoldsAtSource(sourceId))
            return acks.HoldsAtSource(sourceId)
                ? null
                : Problem(StatusCodes.Status403Forbidden, ProblemCodes.AckReadOnly, readOnly);
        return revoke
            ? Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownAckAtSource,
                "The Hub holds no such finding at this source and mirrors no ack of it.")
            : Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownFindingAtSource,
                "The Hub holds no such finding at this source.");
    }

    /// <summary>
    ///     A Hub:Auth session, or the header a proxy sets once the relay opted
    ///     in to it. POST /api/analyses records that header as an unverified
    ///     claim, and a claim is not enough to spend a daemon's write key on.
    /// </summary>
    private static string? RelayIdentity(HttpRequest request, HubOptions options)
    {
        return Sanitized(
            SessionName(request) ??
            (options.AckRelay.TrustIdentityHeader ? ProxyIdentity(request, options.Analysis) : null));
    }

    /// <summary>
    ///     The Hub has no antiforgery token and no CORS policy, so a write is
    ///     held by what the caller says about itself. Three cases. A browser
    ///     that sends <c>same-origin</c> passes. Every other value is refused,
    ///     <c>cross-site</c> and <c>same-site</c> and the <c>none</c> a typed
    ///     address carries alike. A caller that sends no such header at all
    ///     passes, because curl, a CI job and an IDE plugin do not set it, and
    ///     it is then held by the JSON content type alone, which a cross-origin
    ///     form cannot produce and a cross-origin fetch cannot send without a
    ///     preflight nothing here answers. The comparison is on the whole
    ///     header value, so a duplicated or oddly cased one falls on the
    ///     refusing side rather than through.
    /// </summary>
    private static IResult? RefuseForeignRequest(HttpRequest request)
    {
        if (request.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site != "same-origin")
            return Problem(StatusCodes.Status403Forbidden, ProblemCodes.ForeignOrigin,
                "A request from another site is refused.");
        return request.HasJsonContentType()
            ? null
            : TypedResults.StatusCode(StatusCodes.Status415UnsupportedMediaType);
    }
}
