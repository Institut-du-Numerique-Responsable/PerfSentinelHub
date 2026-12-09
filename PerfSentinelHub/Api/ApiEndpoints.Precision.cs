using Microsoft.Extensions.Options;
using PerfSentinelHub.Access;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Recaps;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Api;

public static partial class ApiEndpoints
{
    /// <summary>
    ///     The observed precision of each detector, from the copies the caller reads under findings.read,
    ///     as the findings list is. Only the daemons whose last ack read is ok are counted: any other
    ///     state says the mirror is not the daemon's whole truth.
    /// </summary>
    private static async Task<IResult> GetDetectorPrecisionAsync(
        HttpContext context,
        HubDatabase database,
        AccessPolicy access,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var scope = access.Scope(context, AccessPermissions.FindingsRead);
        if (scope.IsNothing)
            return NoFindingsRead();

        var sources = access.Sources(context, options.Value.Sources);
        if (!TryParsePrecisionQuery(context.Request, sources, out var sourceIds, out var fromMs, out var toMs))
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest,
                "The precision query is invalid.");

        var daemons = sources
            .Where(source => source.Kind == SourceKinds.Daemon && (sourceIds is null || sourceIds.Contains(source.Id)))
            .Select(source => source.Id)
            .ToList();
        var reads = await database.QueryAckReadsAsync(cancellationToken);
        List<string> counted =
            [.. daemons.Where(id => reads.TryGetValue(id, out var read) && read.State == AckReadStates.Ok)];

        var rows = await database.ReadDetectorPrecisionAsync(
            counted, fromMs ?? 0, toMs ?? long.MaxValue, timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
            Narrowing(scope), cancellationToken);
        return TypedResults.Json(
            new DetectorPrecisionResponse(
                fromMs, toMs, counted.Count, daemons.Count - counted.Count, [.. rows.Select(DetectorPrecision.Of)]),
            HubJsonContext.Default.DetectorPrecisionResponse);
    }

    // One value per key, as a findings listing takes it.
    private static bool TryParsePrecisionQuery(
        HttpRequest request,
        IReadOnlyList<SourceOptions> sources,
        out IReadOnlyList<string>? sourceIds,
        out long? fromMs,
        out long? toMs)
    {
        sourceIds = null;
        fromMs = null;
        toMs = null;
        return HasValidUtf8(request.QueryString.Value) &&
               request.Query.All(item => item.Value.Count == 1) &&
               TryReadSourceScope(request, sources, out sourceIds) &&
               TryReadEpochMs(request, "from", out fromMs) &&
               TryReadEpochMs(request, "to", out toMs) &&
               (fromMs is null || toMs is null || fromMs <= toMs);
    }
}
