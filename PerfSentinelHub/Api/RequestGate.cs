using Microsoft.Extensions.Options;
using PerfSentinelHub.Configuration;

namespace PerfSentinelHub.Api;

/// <summary>
///     Bounds how many requests of one kind run at once. Refusal is TryEnter
///     answering false, which callers turn into a 503 with Retry-After: the work
///     behind each gate buffers real memory, so waiting in line would only move
///     the pressure inside.
/// </summary>
public abstract class RequestGate(int maxConcurrent) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(maxConcurrent, maxConcurrent);

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    public bool TryEnter()
    {
        return _gate.Wait(0);
    }

    public void Exit()
    {
        _gate.Release();
    }

    // The hook exists because the class is inheritable, not because a subclass
    // needs it today: none of the gates below holds a field of its own. Without
    // it, one that did could only hide this Dispose, and its own field would leak.
    // ReSharper disable once VirtualMemberNeverOverridden.Global
    protected virtual void Dispose(bool disposing)
    {
        if (disposing) _gate.Dispose();
    }
}

// Bounds how many import bodies may be buffered at once (MaxImports * 2 MiB). It is not a write
// lock -- HubDatabase serializes writes -- so one slow uploader must not stall the whole fleet.
public sealed class ImportGate() : RequestGate(MaxImports)
{
    public const int MaxImports = 4;

    // One slot per source: a key holder trickling uploads leaves the other slots to the fleet.
    private readonly HashSet<string> _held = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    /// <summary>A slot for this source, refused while it already holds one or the gate is full.</summary>
    public bool TryEnter(string sourceId)
    {
        lock (_lock)
        {
            if (_held.Contains(sourceId) || !TryEnter())
                return false;
            _held.Add(sourceId);
            return true;
        }
    }

    public void Exit(string sourceId)
    {
        lock (_lock)
        {
            _held.Remove(sourceId);
            Exit();
        }
    }
}

/// <summary>
///     Each relay holds a daemon connection for up to three client timeouts, and
///     every one of them spends that daemon's write key, so a burst is refused
///     rather than queued.
/// </summary>
public sealed class AckRelayGate() : RequestGate(MaxRelays)
{
    // Public because AckRelayApiTests pins it, as IncidentRefreshGate.MaxReads is.
    public const int MaxRelays = 2;
}

/// <summary>
///     Each daemon read buffers a report snapshot, so a burst of folds on the
///     Sources screen is real memory rather than a few cheap requests.
/// </summary>
public sealed class DaemonViewGate() : RequestGate(MaxReads)
{
    // Public because DaemonViewApiTests pins it, the same reason
    // ImportGate.MaxImports is: the cap is a contract, not a detail.
    public const int MaxReads = 2;
}

/// <summary>
///     Each refresh reads the whole daemon fleet, and every page it pulls is
///     buffered under the client's 4 MiB cap, so a burst of screen opens is real
///     memory and real load on the daemons rather than a few cheap requests.
/// </summary>
public sealed class IncidentRefreshGate() : RequestGate(MaxReads)
{
    // Public because IncidentRefreshApiTests pins it, the same reason
    // DaemonViewGate.MaxReads is: the cap is a contract, not a detail.
    public const int MaxReads = 2;
}

/// <summary>
///     Each card render holds an engine process and a full-size image for seconds, so a burst is
///     refused rather than queued. Sized by configuration, unlike the gates above: the cost of a
///     render depends on the host, its CPU count and the memory limit of its pod.
/// </summary>
public sealed class CardRenderGate(IOptions<HubOptions> options)
    : RequestGate(options.Value.Cards.MaxConcurrentRenders);

/// <summary>One publication at a time: each runs the engine, and two would race on the same uuid.</summary>
public sealed class DisclosureImportGate() : RequestGate(1);

/// <summary>Anonymous share downloads at once: each holds a file of up to the PDF's size in memory.</summary>
public sealed class ShareGate() : RequestGate(4);

/// <summary>
///     The recap computations a request runs itself: GET /api/recap, its filters and an on-demand report.
///     Each reads up to 50,000 findings per pass, so a burst is refused rather than queued.
/// </summary>
public sealed class RecapComputeGate() : RequestGate(MaxRunning)
{
    public const int MaxRunning = 4;

    // Two, not one: the recap screen asks for a recap and its filters at once. A caller with no
    // identity, a Hub without sign-in, is held by MaxRunning alone. The key is ApiEndpoints.RecapGateCaller.
    public const int MaxRunningPerCaller = 2;

    private readonly Dictionary<string, int> _held = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public bool TryEnter(string? caller)
    {
        lock (_lock)
        {
            var held = caller is null ? 0 : _held.GetValueOrDefault(caller);
            if (held >= MaxRunningPerCaller || !TryEnter())
                return false;
            if (caller is not null) _held[caller] = held + 1;
            return true;
        }
    }

    public void Exit(string? caller)
    {
        lock (_lock)
        {
            if (caller is not null && _held.TryGetValue(caller, out var held))
            {
                if (held <= 1) _held.Remove(caller);
                else _held[caller] = held - 1;
            }

            Exit();
        }
    }
}
