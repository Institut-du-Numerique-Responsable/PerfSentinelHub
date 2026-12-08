using Microsoft.Extensions.Options;
using PerfSentinelHub.Access;
using PerfSentinelHub.Api;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Jira;
using PerfSentinelHub.Localization;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Recaps;

/// <summary>What one recap is asked: the period, the filters and the sources and scope the caller reads.</summary>
public sealed record RecapRequest(
    RecapPeriodKind Kind,
    DateOnly At,
    IReadOnlyList<string>? SourceIds, // resolved environment/source_id filter, null = every source in Sources
    IReadOnlyList<string>? Services, // the services chosen, canonical (RecapFilterValues), null = any
    IReadOnlyList<string>? Groupings, // the namespaces chosen, likewise
    AccessScope? Access, // null = unrestricted (a worker); else the narrowed findings.read scope
    IReadOnlyList<SourceOptions> Sources, // the sources the caller may see
    RecapFilters Filters, // echoed as asked
    IReadOnlyList<string>? ExcludedServices = null); // the services left out, canonical, null = none

/// <summary>
///     Computes the review recap from three windowed findings reads, so scope, filters, access and
///     the per-finding volume are the ones of GET /api/findings. Always the tech view; the
///     management view is a projection of it.
/// </summary>
public sealed class RecapService(HubDatabase database, IOptions<HubOptions> options, TimeProvider timeProvider)
{
    // The priorities a snapshot keeps, the costliest first, and the moves each of its lists keeps: a
    // kept recap stays a few MB.
    public const int MaxFindings = 5000;

    // Each read loads its whole window slim, up to this bound, so the tiles count every finding.
    // shortcut: the volume fold still holds every count row of the window, read an aggregate if one
    // scope ever nears this bound in one period.
    public const int MaxRead = 50_000;

    private const long DayMs = 86_400_000;
    private const string Unknown = "unknown";

    public Task<RecapSnapshot> ComputeAsync(RecapRequest request, CancellationToken cancellationToken)
    {
        return ComputeAsync(request, null, cancellationToken);
    }

    /// <summary>The same computation, telling <paramref name="progress" /> each stage it starts or passes over.</summary>
    public async Task<RecapSnapshot> ComputeAsync(
        RecapRequest request,
        IRecapProgress? progress,
        CancellationToken cancellationToken)
    {
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var span = Span.Of(request, (int)(nowMs / DayMs));
        var scope = ScopeSourceIds(request);
        var reads = await ReadFindingsAsync(request, span, progress, cancellationToken);
        progress?.Enter(RecapStage.Coverage);
        var coverage = await JudgeCoverageAsync(span, scope, cancellationToken);
        progress?.Enter(RecapStage.Carbon);
        var current = await CarbonAsync(reads.Ranked, span.Period, scope, cancellationToken);
        // The trend sets the closed days against the same days before: the open day stays out of both sides.
        var closed = span.InProgress
            ? await CarbonAsync(reads.Ranked, span.ClosedWindow, scope, cancellationToken)
            : current;
        var previous = await CarbonAsync(reads.Previous, span.PreviousWindow, scope, cancellationToken);
        progress?.Enter(RecapStage.Actions);
        var actions = await ReadActionsAsync(reads, scope, cancellationToken);
        progress?.Enter(RecapStage.Labels);
        var labels = await ReadLabelsAsync(reads, cancellationToken);

        progress?.Enter(RecapStage.Incidents);
        var incidents = await ReadIncidentsAsync(request, span, scope, cancellationToken);

        progress?.Enter(RecapStage.Assemble);
        var trends = await TrendsAsync(reads, span, scope, cancellationToken);
        var priorities = PrioritiesOf(reads, trends, current, actions, labels);
        var movements = MovementsOf(reads, trends, actions, labels);
        return new RecapSnapshot(
            1,
            "tech",
            nowMs,
            coverage.Current,
            coverage.Previous,
            request.Filters with { ServiceLabel = labels.OfService(request.Filters.Service) },
            coverage.Current.Incomplete.Count == 0 && coverage.Previous.Incomplete.Count == 0,
            TilesOf(reads, span, current, closed, previous, actions),
            priorities,
            reads.Ranked.Count - priorities.Count,
            movements,
            RecapMoves.NothingMoved(movements, priorities),
            SourcesWithoutVolume(request, reads, coverage.Covered),
            reads.Truncated,
            NamesOf(request, coverage.Late),
            incidents,
            RecapSnapshot.RateTrendRule);
    }

    /// <summary>
    ///     The snapshot with the ticket of each action it shows as the Hub holds it now: a kept recap lives up to a
    ///     day, and a sync read that found a ticket as it was dates the link without computing the recap again.
    ///     For the live screen only, and only over the rows already in the answer, so the scope stays the
    ///     snapshot's.
    /// </summary>
    public async Task<RecapSnapshot> WithCurrentJiraAsync(RecapSnapshot snapshot, CancellationToken cancellationToken)
    {
        List<string> shown =
        [
            .. snapshot.Priorities.Where(priority => priority.Action is not null)
                .Select(priority => priority.Signature).OfType<string>()
        ];
        if (options.Value.Jira is not { } jira || shown.Count == 0)
            return snapshot;
        var links = await database.ReadFollowedJiraLinksAsync(shown, cancellationToken);
        return snapshot with
        {
            Priorities =
            [
                .. snapshot.Priorities.Select(priority => priority is { Action: { } action, Signature: { } signature }
                    ? priority with
                    {
                        Action = action with { Jira = JiraLinkView.Of(links.GetValueOrDefault(signature), jira) }
                    }
                    : priority)
            ]
        };
    }

    /// <summary>
    ///     The names a reader may filter this recap on, for the period and sources of
    ///     <paramref name="request" />, whatever it has already chosen: the list never narrows itself.
    ///     No count: the findings read behind one takes seconds under a narrowed scope.
    /// </summary>
    public async Task<RecapFilterOptions> FilterOptionsAsync(
        RecapRequest request,
        CancellationToken cancellationToken)
    {
        var window = RecapPeriod.Of(request.Kind, request.At);
        var services =
            await database.QueryRecapServicesAsync(window, request.SourceIds, request.Access, cancellationToken);
        var groupings =
            await database.QueryRecapGroupingsAsync(window, request.SourceIds, request.Access, cancellationToken);
        return new RecapFilterOptions(
            [.. services.Where(RecapFilterValues.CanOffer)], [.. groupings.Where(RecapFilterValues.CanOffer)]);
    }

    // ------------------------------------------------------------ reads

    private async Task<Reads> ReadFindingsAsync(
        RecapRequest request,
        Span span,
        IRecapProgress? progress,
        CancellationToken cancellationToken)
    {
        progress?.Enter(RecapStage.FindingsPeriod);
        var all = await ReadAsync(request, span.Period, true, cancellationToken);
        progress?.Enter(RecapStage.FindingsOpen);
        var unacked = await ReadAsync(request, span.Period, false, cancellationToken);
        // A closed period compares as it stands; one in progress compares its closed days only.
        var closed = unacked;
        if (span is { InProgress: true, ClosedWindow: { } window })
        {
            progress?.Enter(RecapStage.FindingsClosed);
            closed = await ReadAsync(request, window, false, cancellationToken);
        }
        else
        {
            progress?.Skip(RecapStage.FindingsClosed);
            if (span.InProgress)
                closed = Read.None;
        }

        Read? previous = null;
        if (span.PreviousWindow is { } before)
        {
            progress?.Enter(RecapStage.FindingsPrevious);
            previous = await ReadAsync(request, before, false, cancellationToken);
        }
        else
        {
            progress?.Skip(RecapStage.FindingsPrevious);
        }

        var ranked = RecapRanking.Order(unacked.Findings);
        var words = await WordsAsync(request, span.Period, ranked, cancellationToken);
        return new Reads(
            all.Findings,
            // Only the words: the volume and sources stay those the ranking and the tiles were read on.
            [
                .. ranked.Select(finding => words.GetValueOrDefault(finding.Signature) is { } full
                    ? finding with
                    {
                        Template = full.Template,
                        Suggestion = full.Suggestion,
                        SuggestedFix = full.SuggestedFix,
                        CodeLocation = full.CodeLocation,
                        Confidence = full.Confidence
                    }
                    : finding)
            ],
            closed.Findings.ToDictionary(finding => finding.Signature, StringComparer.Ordinal),
            previous?.Findings,
            all.Over || unacked.Over || closed.Over || previous?.Over == true);
    }

    private async Task<Read> ReadAsync(
        RecapRequest request,
        RecapPeriod window,
        bool includeAcked,
        CancellationToken cancellationToken)
    {
        // Slim: the whole window costs its volumes and a few words per finding, not its envelopes.
        var rows = await database.QueryFindingsAsync(
            QueryOf(request, window, includeAcked, MaxRead + 1) with { Slim = true }, cancellationToken);
        return new Read([.. rows.Take(MaxRead).Select(RecapEnvelope.Read)], rows.Count > MaxRead);
    }

    // The kept priorities in full: a slim read leaves out the pattern, the suggestion and the fix.
    private async Task<Dictionary<string, RecapFinding>> WordsAsync(
        RecapRequest request,
        RecapPeriod window,
        IReadOnlyList<RecapFinding> ranked,
        CancellationToken cancellationToken)
    {
        if (ranked.Count == 0)
            return [];

        var rows = await database.QueryFindingsAsync(
            // Acked too: an ack landing between the two reads must not strip a kept priority of its words.
            QueryOf(request, window, true, MaxFindings) with
            {
                Signatures = [.. ranked.Take(MaxFindings).Select(finding => finding.Signature)]
            },
            cancellationToken);
        return rows.Select(RecapEnvelope.Read).ToDictionary(finding => finding.Signature, StringComparer.Ordinal);
    }

    private static FindingQuery QueryOf(RecapRequest request, RecapPeriod window, bool includeAcked, int limit)
    {
        return new FindingQuery(
            null, null, null, limit, includeAcked, null, 0, request.SourceIds,
            window.FromMs, window.ToMs, null, null, request.Access, request.Services, request.Groupings,
            request.ExcludedServices);
    }

    private static IReadOnlyList<string> ScopeSourceIds(RecapRequest request)
    {
        var ids = request.SourceIds ?? [.. request.Sources.Select(source => source.Id)];
        return [.. ids.Where(id => request.Access is null || request.Access.ReachesSource(id))];
    }

    // ------------------------------------------------------------ incidents

    public const int TechSuspects = 10;

    // Incidents of the sources and filters the findings are read from. A suspect's type and endpoint
    // come from the findings store, read for the kept suspects only, so no frozen findings are parsed.
    private async Task<RecapIncidents> ReadIncidentsAsync(
        RecapRequest request,
        Span span,
        IReadOnlyList<string> scope,
        CancellationToken cancellationToken)
    {
        // One read of the strong and medium links, with a bare row for an incident that has none so the
        // counts still see it: the ranking and Latest come from the same rows, so a link replaced
        // meanwhile cannot unsettle a suspect.
        var rows = await Read(span.Period, 2, null);
        var previous = span.PreviousWindow is { } before ? await Read(before, 2, []) : [];
        var ranked = RecapIncidentSuspects.Rank(rows);
        var kept = ranked.Take(TechSuspects).ToList();
        // No services filter here on purpose: the signatures already come from the filtered incidents.
        var found = kept.Count == 0
            ? []
            : (await database.QueryFindingsAsync(
                new FindingQuery(null, null, null, kept.Count, true, null, 0, scope, null, null, null, null,
                    request.Access)
                {
                    Signatures = [.. kept.Select(item => item.Signature)],
                    Slim = true
                },
                cancellationToken)).Select(RecapEnvelope.Read).ToDictionary(f => f.Signature, StringComparer.Ordinal);
        return new RecapIncidents(
            rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count(),
            previous.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count(),
            rows.GroupBy(row => row.Id, StringComparer.Ordinal).Select(group => group.First().Kind)
                .GroupBy(kind => kind, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal),
            RecapIncidentSuspects.Named(kept, rows, found, Unknown),
            ranked.Count - kept.Count);

        Task<IReadOnlyList<RecapIncidentRow>> Read(
            RecapPeriod window, int minRank, IReadOnlyList<string>? signatures)
        {
            return database.ReadRecapIncidentsAsync(
                window.FromMs, window.ToMs, scope, request.Services, request.ExcludedServices, request.Groupings,
                request.Access, minRank, signatures, cancellationToken);
        }
    }

    // ------------------------------------------------------------ coverage

    private async Task<Coverage> JudgeCoverageAsync(
        Span span,
        IReadOnlyList<string> scope,
        CancellationToken cancellationToken)
    {
        var (now, late) = RecapCoverage.SplitLate(
            await database.ReadRecapCoverageAsync(scope, span.Period.FromDay, span.Period.ToDay, cancellationToken),
            span.Period);
        // A source late for the period is out of both sides; one that started during it leaves the
        // period before uncovered, since the comparison would set it against nothing.
        var before = (await database.ReadRecapCoverageAsync(scope, span.PreviousFull.FromDay,
                span.PreviousFull.ToDay, cancellationToken))
            .Where(source => !late.Contains(source.SourceId, StringComparer.Ordinal)).ToList();
        return new Coverage(
            RecapCoverage.Judge(span.Period, span.Today, now, null),
            RecapCoverage.Judge(span.PreviousFull, span.Today, before, span.TruncatedToDays),
            [.. now.Concat(before).Select(source => source.SourceId)],
            late);
    }

    private static List<string> NamesOf(RecapRequest request, IEnumerable<string> ids)
    {
        var names = request.Sources.ToDictionary(source => source.Id, source => source.Name, StringComparer.Ordinal);
        return [.. ids.Select(id => names.GetValueOrDefault(id) ?? id).Order(StringComparer.Ordinal)];
    }

    // A source that holds findings in the recap and no ledger: its volume is unknown, not zero.
    private static List<string> SourcesWithoutVolume(RecapRequest request, Reads reads, HashSet<string> covered)
    {
        var names = request.Sources.ToDictionary(source => source.Id, source => source.Name, StringComparer.Ordinal);
        return
        [
            .. reads.All.Concat(reads.Previous ?? [])
                .SelectMany(finding => finding.SourceIds)
                .Distinct(StringComparer.Ordinal)
                .Where(id => !covered.Contains(id) && names.ContainsKey(id))
                .Select(id => names[id])
                .Order(StringComparer.Ordinal)
        ];
    }

    // ------------------------------------------------------------ carbon

    private async Task<Carbon?> CarbonAsync(
        IReadOnlyList<RecapFinding>? findings,
        RecapPeriod? window,
        IReadOnlyList<string> scope,
        CancellationToken cancellationToken)
    {
        if (findings is null || window is not { } period)
            return null;

        var rows = await database.ReadCarbonDaysAsync(
            [.. findings.Select(finding => finding.Signature)], scope, period.FromDay, period.ToDay,
            cancellationToken);
        var bySignature = rows.ToLookup(row => row.Signature, row => row.Day, StringComparer.Ordinal);
        // A finding is priced on its own copies' sources only, as its volume is.
        var perFinding = findings.ToDictionary(
            finding => finding.Signature,
            finding => bySignature[finding.Signature].Where(day => finding.SourceIds.Contains(day.SourceId)).ToList(),
            StringComparer.Ordinal);
        return new Carbon(
            perFinding.ToDictionary(item => item.Key, item => RecapCo2.Estimate(item.Value), StringComparer.Ordinal),
            RecapCo2.Estimate([.. perFinding.Values.SelectMany(days => days)]));
    }

    // ------------------------------------------------------------ actions

    private async Task<IReadOnlyDictionary<string, RecapAction>> ReadActionsAsync(
        Reads reads,
        IReadOnlyList<string> scope,
        CancellationToken cancellationToken)
    {
        var sources = reads.All.Concat(reads.Previous ?? [])
            .GroupBy(finding => finding.Signature, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.SelectMany(finding => finding.SourceIds).ToHashSet(StringComparer.Ordinal),
                StringComparer.Ordinal);
        // A member of an action shows that action, so its row names the ticket and offers no control of it.
        var resolved = await database.ResolveActionSignaturesAsync(sources.Keys, cancellationToken);
        var stored = await database.ReadActionsAsync([.. resolved.Values.Distinct(StringComparer.Ordinal)],
            cancellationToken);
        var confirmations = await ConfirmAsync(stored, sources, scope, cancellationToken);
        var jira = options.Value.Jira;
        var links = jira is null
            ? new Dictionary<string, JiraLinkRow>(StringComparer.Ordinal)
            : await database.ReadJiraLinksAsync([.. stored.Select(action => action.Signature)], cancellationToken);
        var actions = stored.ToDictionary(
            action => action.Signature,
            action => ActionOf(action, confirmations.GetValueOrDefault(action.Signature),
                JiraLinkView.Of(links.GetValueOrDefault(action.Signature), jira)),
            StringComparer.Ordinal);
        var held = resolved.Where(pair => actions.ContainsKey(pair.Value)).ToList();
        var reasons = jira is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : await database.ReadMemberReasonsAsync(
                [.. held.Where(pair => pair.Key != pair.Value).Select(pair => pair.Key)], cancellationToken);
        return held.ToDictionary(pair => pair.Key,
            pair => pair.Key == pair.Value
                ? actions[pair.Value]
                : actions[pair.Value] with { Member = true, MemberOf = MemberOf(pair.Value, reasons.GetValueOrDefault(pair.Key)) },
            StringComparer.Ordinal);
    }

    // The type the member's action is on, from the front of its signature: the one thing a twin does not
    // share with the member, and no more of the signature than the caller reads.
    private static RecapMemberOf? MemberOf(string action, string? reason)
    {
        var colon = action.IndexOf(':', StringComparison.Ordinal);
        return reason is null || colon <= 0 ? null : new RecapMemberOf(action[..colon], reason);
    }

    private async Task<Dictionary<string, string>> ConfirmAsync(
        IReadOnlyList<StoredAction> stored,
        Dictionary<string, HashSet<string>> sources,
        IReadOnlyList<string> scope,
        CancellationToken cancellationToken)
    {
        var done = stored.Where(action => action.DoneAtMs is not null).ToList();
        if (done.Count == 0)
            return [];

        var bases = await ActionVerdict.BasesAsync(
            database, [.. done.Select(action => (action.Signature, action.DoneAtMs!.Value))],
            options.Value.Jira?.GraceDays ?? 0, cancellationToken);
        var evidence = await database.ReadActionEvidenceAsync(
            [.. bases.Values.SelectMany(basis => basis.Signatures).Distinct(StringComparer.Ordinal)], scope,
            bases.Values.Min(basis => basis.ReferenceDay), ActionVerdict.FromDay(bases.Values), cancellationToken);
        return bases.ToDictionary(
            pair => pair.Key,
            pair => ActionVerdict.Judge(pair.Value, SourcesOf(pair.Value, sources), evidence),
            StringComparer.Ordinal);
    }

    // The sources the recap saw any of the action's signatures at.
    private static HashSet<string> SourcesOf(ActionBasis basis, Dictionary<string, HashSet<string>> sources)
    {
        return basis.Signatures
            .SelectMany(signature => sources.GetValueOrDefault(signature) ?? [])
            .ToHashSet(StringComparer.Ordinal);
    }

    private static RecapAction ActionOf(StoredAction action, string? confirmation, JiraLinkView? jira)
    {
        return new RecapAction(
            action.Status,
            action.Owner,
            action.OwnerDisplay,
            action.UpdatedAtMs,
            action.DoneAtMs,
            confirmation,
            [
                .. action.Events.Select(item =>
                    new RecapActionEvent(item.FromStatus, item.ToStatus, item.Owner, item.OwnerDisplay, item.By,
                        item.AtMs))
            ],
            jira,
            RateTested: confirmation is null ? null : true);
    }

    // ------------------------------------------------------------ labels

    // One read per table over everything the snapshot names, gone included: the (service, endpoint)
    // pairs, then the services. Only services of findings the caller reads: a typed service filter
    // never fetches a name, since names are Hub-wide and would reveal a service outside the scope.
    private async Task<Labels> ReadLabelsAsync(Reads reads, CancellationToken cancellationToken)
    {
        var named = reads.All.Concat(reads.Previous ?? []).ToList();
        var pairs = named.Select(finding => (finding.Service, finding.Endpoint)).Distinct().ToList();
        var services = named.Select(finding => finding.Service)
            .Distinct(StringComparer.Ordinal).ToList();
        return new Labels(
            await database.ReadEndpointLabelsAsync(pairs, cancellationToken),
            await database.ReadServiceLabelsAsync(services, cancellationToken));
    }

    // ------------------------------------------------------------ priorities and movements

    private static IReadOnlyList<RecapPriority> PrioritiesOf(
        Reads reads,
        Dictionary<string, RecapTrend> trends,
        Carbon? carbon,
        IReadOnlyDictionary<string, RecapAction> actions,
        Labels labels)
    {
        return
        [
            .. reads.Ranked.Take(MaxFindings).Select((finding, index) =>
            {
                var trend = trends[finding.Signature];
                var co2 = carbon?.PerFinding.GetValueOrDefault(finding.Signature);
                return new RecapPriority(
                    index + 1,
                    finding.FindingType,
                    finding.Severity,
                    finding.Service,
                    // The API's plain stays English; a page reads its own language from the type.
                    RecapSentences.For(finding.FindingType, HubLang.En),
                    finding.Detections,
                    finding.AvoidableIoOps,
                    co2?.Grams,
                    co2 is { SourcesWithoutCoefficient: > 0 },
                    finding.VolumeKnown,
                    trend.Trend,
                    trend.Change,
                    labels.Of(finding),
                    labels.OfService(finding),
                    actions.GetValueOrDefault(finding.Signature),
                    finding.Signature,
                    finding.Endpoint,
                    finding.Template,
                    finding.Suggestion,
                    finding.SuggestedFix,
                    finding.CodeLocation,
                    finding.Confidence,
                    trend.RateRatio,
                    trend.CiLow,
                    trend.CiHigh,
                    trend.PValue,
                    trend.Normalized,
                    trend.Exposure);
            })
        ];
    }

    // Every active finding's move, not only the kept priorities': one ranked past the cap still moved.
    // One read of the ledger days from the start of the previous period to today, for the findings both
    // reads hold: a finding only the current one holds is new and needs no count.
    private async Task<Dictionary<string, RecapTrend>> TrendsAsync(
        Reads reads,
        Span span,
        IReadOnlyList<string> scope,
        CancellationToken cancellationToken)
    {
        if (span.TrendWindows is not { } windows)
            return reads.Ranked.ToDictionary(
                finding => finding.Signature, _ => new RecapTrend(Unknown), StringComparer.Ordinal);

        var compared = reads.Ranked.Where(finding => reads.PreviousBySignature.ContainsKey(finding.Signature))
            .ToList();
        var days = await database.ReadTrendDaysAsync(
            [.. compared.Select(finding => finding.Signature)],
            [.. compared.Select(finding => finding.Service).Distinct(StringComparer.Ordinal)],
            scope, span.PreviousFull.FromDay, Math.Min(span.Period.ToDay, span.Today), cancellationToken);
        var index = TrendIndex.Of(days);
        return reads.Ranked.ToDictionary(
            finding => finding.Signature,
            finding => RecapTrends.Of(
                finding, reads.PreviousBySignature.GetValueOrDefault(finding.Signature),
                reads.Closed.ContainsKey(finding.Signature), windows, index),
            StringComparer.Ordinal);
    }

    // Each list keeps its MaxFindings first in ranking order, as the priorities do, and Counts says
    // how long it was once one is cut.
    private static RecapMovements MovementsOf(
        Reads reads,
        Dictionary<string, RecapTrend> trends,
        IReadOnlyDictionary<string, RecapAction> actions,
        Labels labels)
    {
        var current = reads.All.Select(finding => finding.Signature).ToHashSet(StringComparer.Ordinal);
        var gone = RecapRanking.Order((reads.Previous ?? []).Where(finding => !current.Contains(finding.Signature)));
        var byTrend = reads.Ranked.ToLookup(finding => trends[finding.Signature].Trend, StringComparer.Ordinal);
        List<RecapFinding> news = [.. byTrend["new"]], ups = [.. byTrend["up"]], downs = [.. byTrend["down"]];
        var cameBack = Confirmed(reads, actions, "came_back");
        var contradicted = Confirmed(reads, actions, "contradicted");

        var whole = new RecapMoveCounts(
            news.Count, gone.Count, ups.Count, downs.Count, cameBack.Count, contradicted.Count);
        return new RecapMovements(
            Kept(news),
            [.. gone.Take(MaxFindings).Select(finding => Move(finding, new RecapTrend("gone"), labels))],
            gone.Count(finding => actions.GetValueOrDefault(finding.Signature)?.Confirmation == "confirmed"),
            Kept(ups),
            Kept(downs),
            Kept(cameBack),
            Kept(contradicted),
            new[] { whole.New, whole.Gone, whole.Up, whole.Down, whole.CameBack, whole.DoneStillDetected }
                .Any(count => count > MaxFindings)
                ? whole
                : null);

        List<RecapMove> Kept(IEnumerable<RecapFinding> findings)
        {
            return
            [
                .. findings.Take(MaxFindings).Select(finding =>
                    Move(finding, trends.GetValueOrDefault(finding.Signature) ?? new RecapTrend(Unknown), labels))
            ];
        }
    }

    // The findings of the current read whose done action came back or was contradicted, in ranking order.
    private static IReadOnlyList<RecapFinding> Confirmed(
        Reads reads,
        IReadOnlyDictionary<string, RecapAction> actions,
        string confirmation)
    {
        return RecapRanking.Order(reads.All.Where(finding =>
            actions.GetValueOrDefault(finding.Signature)?.Confirmation == confirmation));
    }

    private static RecapMove Move(RecapFinding finding, RecapTrend trend, Labels labels)
    {
        return new RecapMove(
            finding.FindingType, finding.Service, RecapSentences.For(finding.FindingType, HubLang.En), trend.Trend,
            trend.Change, labels.Of(finding), labels.OfService(finding), finding.Signature, finding.Endpoint,
            trend.RateRatio, trend.CiLow, trend.CiHigh, trend.PValue, trend.Normalized, trend.Exposure);
    }

    // ------------------------------------------------------------ tiles

    private static RecapTiles TilesOf(
        Reads reads,
        Span span,
        Carbon? current,
        Carbon? closed,
        Carbon? previous,
        IReadOnlyDictionary<string, RecapAction> actions)
    {
        var estimate = current?.Total;
        var before = previous?.Total;
        var (trend, change) = Co2Move(closed?.Total, before);
        return new RecapTiles(
            SumIo(reads.Ranked),
            reads.Previous is null ? null : SumIo(reads.Previous),
            estimate?.Grams,
            previous?.Total.Grams,
            estimate?.SourcesWithoutCoefficient ?? 0,
            estimate?.MissingReason,
            reads.Ranked.Count,
            reads.Previous?.Count ?? 0,
            reads.All.Count - reads.Ranked.Count,
            // A member row is a copy of its action with the member marks on: without them it equals the action's
            // own row (same events list), so an action counts once however many rows show it.
            CountsOf(reads.All.Select(finding => actions.GetValueOrDefault(finding.Signature)).OfType<RecapAction>()
                .Select(action => action with { Member = null, MemberOf = null }).Distinct()),
            estimate?.DaysWithoutCoefficient ?? 0,
            estimate?.LowGrams,
            estimate?.HighGrams,
            before?.LowGrams,
            before?.HighGrams,
            estimate?.Basis,
            trend,
            change,
            // The previous side is cut to the closed days, so the figure to set against it leaves today out.
            span is { InProgress: true, PreviousWindow: not null } ? SumIo(reads.Closed.Values) : null);
    }

    // Whole against whole, and only with a range on both sides: up or down when the closed days' range clears
    // the previous period's, flat when they overlap. The change is that of the unrounded central grams.
    private static (string? Trend, double? Change) Co2Move(Co2Estimate? now, Co2Estimate? then)
    {
        if (now is not { SourcesWithoutCoefficient: 0, RawGrams: { } grams, LowGrams: { } low, HighGrams: { } high } ||
            then is not
            {
                SourcesWithoutCoefficient: 0, RawGrams: { } before, LowGrams: { } beforeLow, HighGrams: { } beforeHigh
            })
            return (null, null);
        var change = before > 0 ? (grams - before) / before : (double?)null;
        if (low > beforeHigh) return ("up", change);
        return (high < beforeLow ? "down" : "flat", change);
    }

    // Null when no finding has a known I/O: an unknown volume is not a zero.
    private static long? SumIo(IEnumerable<RecapFinding> findings)
    {
        return findings.Any(finding => finding.AvoidableIoOps is not null)
            ? findings.Sum(finding => finding.AvoidableIoOps ?? 0)
            : null;
    }

    private static RecapActionCounts CountsOf(IEnumerable<RecapAction> actions)
    {
        var list = actions.ToList();
        return new RecapActionCounts(
            list.Count(action => action.Status == ActionStatuses.Todo),
            list.Count(action => action.Status == ActionStatuses.InProgress),
            list.Count(action => action.Status == ActionStatuses.Done),
            list.Count(action => action.Confirmation == "confirmed"),
            list.Count(action => action.Confirmation == "contradicted"),
            list.Count(action => action.Confirmation == "came_back"));
    }

    // ------------------------------------------------------------ working types

    private sealed record Span(int Today, RecapPeriod Period, bool InProgress, int ClosedDays)
    {
        public RecapPeriod PreviousFull => Period.Previous();

        // The closed days of the period (the whole of it once over), none on its first day.
        public RecapPeriod? ClosedWindow => Window(Period);

        // The previous period cut to the same number of days, not read at all on the first day.
        public RecapPeriod? PreviousWindow => Window(PreviousFull);

        public int? TruncatedToDays => InProgress ? ClosedDays : null;

        // A trend over traffic counts today too, against as many days of the previous period; one over
        // covered days reads the closed windows. None on the first day of a period.
        public TrendWindows? TrendWindows
        {
            get
            {
                if (ClosedWindow is not { } closed || PreviousWindow is not { } previous)
                    return null;
                var (current, before) = InProgress
                    ? (Period.Truncated(ClosedDays + 1), PreviousFull.Truncated(ClosedDays + 1))
                    : (Period, PreviousFull);
                return new TrendWindows(VolumeOf(current), VolumeOf(before), VolumeOf(closed), VolumeOf(previous));
            }
        }

        private RecapPeriod? Window(RecapPeriod whole)
        {
            if (!InProgress)
                return whole;
            return ClosedDays >= 1 ? whole.Truncated(ClosedDays) : null;
        }

        private static VolumeWindow VolumeOf(RecapPeriod period)
        {
            return new VolumeWindow(period.FromDay, period.ToDay);
        }

        public static Span Of(RecapRequest request, int today)
        {
            var period = RecapPeriod.Of(request.Kind, request.At);
            var inProgress = period.ToDay >= today;
            var closed = inProgress ? today - period.FromDay : period.ToDay - period.FromDay + 1;
            return new Span(today, period, inProgress, Math.Max(0, closed));
        }
    }

    private sealed record Read(IReadOnlyList<RecapFinding> Findings, bool Over)
    {
        public static readonly Read None = new([], false);
    }

    private sealed record Reads(
        IReadOnlyList<RecapFinding> All,
        IReadOnlyList<RecapFinding> Ranked,
        IReadOnlyDictionary<string, RecapFinding> Closed,
        IReadOnlyList<RecapFinding>? Previous,
        bool Truncated)
    {
        public IReadOnlyDictionary<string, RecapFinding> PreviousBySignature { get; } =
            (Previous ?? []).ToDictionary(finding => finding.Signature, StringComparer.Ordinal);
    }

    private sealed record Coverage(
        RecapPeriodInfo Current,
        RecapPeriodInfo Previous,
        HashSet<string> Covered,
        IReadOnlyList<string> Late);

    // The business names of the endpoints and of the services the snapshot names.
    private sealed record Labels(
        IReadOnlyDictionary<(string Service, string Endpoint), string> Endpoints,
        IReadOnlyDictionary<string, string> Services)
    {
        public string? Of(RecapFinding finding)
        {
            return Endpoints.GetValueOrDefault((finding.Service, finding.Endpoint));
        }

        public string? OfService(RecapFinding finding)
        {
            return OfService(finding.Service);
        }

        public string? OfService(string? service)
        {
            return service is null ? null : Services.GetValueOrDefault(service);
        }
    }

    private sealed record Carbon(IReadOnlyDictionary<string, Co2Estimate> PerFinding, Co2Estimate Total);
}
