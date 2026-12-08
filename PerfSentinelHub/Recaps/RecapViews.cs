using PerfSentinelHub.Jira;
using PerfSentinelHub.Localization;

namespace PerfSentinelHub.Recaps;

public static class RecapViews
{
    public const int PilotagePriorities = 5;
    public const int ListedMoves = 50;
    public const int PilotageSuspects = 3;

    /// <summary>
    ///     The screen's cut of either view: each move list stops at its first <see cref="ListedMoves" />, in
    ///     ranking order, and says how long it was. A week of churn listed thousands, megabytes nobody reads.
    /// </summary>
    public static RecapSnapshot Listed(RecapSnapshot view)
    {
        var moves = view.Movements;
        return view with
        {
            Movements = moves with
            {
                New = [.. moves.New.Take(ListedMoves)],
                Gone = [.. moves.Gone.Take(ListedMoves)],
                Up = [.. moves.Up.Take(ListedMoves)],
                Down = [.. moves.Down.Take(ListedMoves)],
                CameBack = [.. moves.CameBack.Take(ListedMoves)],
                DoneStillDetected = [.. moves.DoneStillDetected.Take(ListedMoves)],
                Counts = WholeCounts(moves)
            }
        };
    }

    /// <summary>
    ///     Each list's whole length: the counts of a list the Hub already kept the costliest of, else the
    ///     lists' own lengths.
    /// </summary>
    public static RecapMoveCounts WholeCounts(RecapMovements moves)
    {
        return moves.Counts ?? new RecapMoveCounts(moves.New.Count, moves.Gone.Count, moves.Up.Count,
            moves.Down.Count, moves.CameBack.Count, moves.DoneStillDetected.Count);
    }

    /// <summary>
    ///     The management view of a tech snapshot: top five, the plain sentence, no technical key. The
    ///     endpoint stays only where no label names it, so two rows of one type stay apart.
    /// </summary>
    public static RecapSnapshot Pilotage(RecapSnapshot tech)
    {
        return tech with
        {
            View = "pilotage",
            Priorities = [.. tech.Priorities.Take(PilotagePriorities).Select(Plain)],
            // The tiles count every active finding, the tech list only the costliest MaxFindings.
            MorePriorities = Math.Max(0, tech.Tiles.ActiveFindings - PilotagePriorities),
            Incidents = tech.Incidents is { } incidents
                ? incidents with
                {
                    Suspects = [.. incidents.Suspects.Take(PilotageSuspects).Select(suspect => suspect with { Signature = null })],
                    MoreSuspects = incidents.MoreSuspects + Math.Max(0, incidents.Suspects.Count - PilotageSuspects)
                }
                : null,
            // with, not a new record: the counts of a cut snapshot ride through.
            Movements = tech.Movements with
            {
                New = Plain(tech.Movements.New),
                Gone = Plain(tech.Movements.Gone),
                Up = Plain(tech.Movements.Up),
                Down = Plain(tech.Movements.Down),
                CameBack = Plain(tech.Movements.CameBack),
                DoneStillDetected = Plain(tech.Movements.DoneStillDetected)
            }
        };
    }

    /// <summary>
    ///     The management view a frozen report and its webhook carry: as <see cref="Pilotage" />, but a
    ///     row no label names loses its endpoint too, so the report reads "an unnamed step" there.
    ///     An action owner is the name a person reads, never the identity behind it, and a Jira ticket shows by its key and category only.
    /// </summary>
    public static RecapSnapshot Frozen(RecapSnapshot tech)
    {
        var view = Pilotage(tech);
        var moves = view.Movements;
        return view with
        {
            Priorities = [.. view.Priorities.Select(priority => ByName(priority with { Endpoint = null }))],
            Incidents = view.Incidents is { } incidents
                ? incidents with { Suspects = [.. incidents.Suspects.Select(suspect => suspect with { Endpoint = null })] }
                : null,
            Movements = moves with
            {
                New = Unnamed(moves.New),
                Gone = Unnamed(moves.Gone),
                Up = Unnamed(moves.Up),
                Down = Unnamed(moves.Down),
                CameBack = Unnamed(moves.CameBack),
                DoneStillDetected = Unnamed(moves.DoneStillDetected)
            }
        };
    }

    /// <summary>
    ///     <see cref="Frozen(RecapSnapshot)" /> with each plain sentence in <paramref name="lang" />, for the webhook:
    ///     the snapshot stores English, and a type this Hub has no sentence for keeps its own.
    /// </summary>
    public static RecapSnapshot Frozen(RecapSnapshot tech, string lang)
    {
        var view = Frozen(tech);
        if (lang == HubLang.En)
            return view;
        var moves = view.Movements;
        return view with
        {
            Priorities =
            [
                .. view.Priorities.Select(priority =>
                    priority with { Plain = In(lang, priority.FindingType, priority.Plain) })
            ],
            Movements = moves with
            {
                New = In(lang, moves.New),
                Gone = In(lang, moves.Gone),
                Up = In(lang, moves.Up),
                Down = In(lang, moves.Down),
                CameBack = In(lang, moves.CameBack),
                DoneStillDetected = In(lang, moves.DoneStillDetected)
            }
        };
    }

    /// <summary>
    ///     The engineering view of a frozen report: the snapshot as it holds it, but for the person Jira assigned
    ///     a ticket to, who reads by name as an owner does in <see cref="Frozen(RecapSnapshot)" />.
    /// </summary>
    public static RecapSnapshot FrozenTech(RecapSnapshot tech)
    {
        return tech with
        {
            Priorities =
            [
                .. tech.Priorities.Select(priority => priority.Action?.Jira is { AssigneeDisplay: { } assignee } jira
                    ? priority with
                    {
                        Action = priority.Action with { Jira = jira with { AssigneeDisplay = NameOrNull(assignee) } }
                    }
                    : priority)
            ]
        };
    }

    private static string In(string lang, string findingType, string stored)
    {
        return RecapSentences.Knows(findingType) ? RecapSentences.For(findingType, lang) : stored;
    }

    private static List<RecapMove> In(string lang, IReadOnlyList<RecapMove> moves)
    {
        return [.. moves.Select(move => move with { Plain = In(lang, move.FindingType, move.Plain) })];
    }

    // A frozen report and its webhook leave the Hub: an owner is the name a person reads, never the
    // identity behind it, not in a title, the data island or the webhook body.
    private static RecapPriority ByName(RecapPriority priority)
    {
        if (priority.Action is not { } action)
            return priority;
        // The ticket keeps its key and category: a reader finds it in their Jira, and the mail names neither
        // the Jira site nor the person it is assigned to.
        return priority with
        {
            Action = action with
            {
                Owner = null,
                OwnerDisplay = NameOrNull(RecapText.Owner(action.Owner, action.OwnerDisplay).Text),
                Events = null,
                Jira = action.Jira is { } ticket
                    ? new JiraLinkView(ticket.IssueKey, null, null, ticket.Category, null, null)
                    : null
            }
        };
    }

    private static string? NameOrNull(string text)
    {
        var name = NameOnly(text);
        return name.Length > 0 ? name : null;
    }

    // Owner keeps a mixed-case or hand-typed identity as it is. Here a name beside an e-mail stays, and
    // a bare e-mail or local: identity becomes the name built from it, else no owner shows.
    private static string NameOnly(string text)
    {
        var local = text.StartsWith("local:", StringComparison.OrdinalIgnoreCase);
        if (!local && !text.Contains('@'))
            return text;
        var words = (local ? text["local:".Length..] : text).Split([' ', '<'], StringSplitOptions.RemoveEmptyEntries);
        var kept = words.Where(word => !word.Contains('@')).ToList();
        if (words.Length > 1 && kept.Count > 0)
            return string.Join(' ', kept);
        var identity = words.FirstOrDefault(word => word.Contains('@'), words.FirstOrDefault(""))
            .Trim('<', '>', '(', ')', '"').ToLowerInvariant();
        var name = RecapText.Owner(identity, null).Text;
        return name.Contains('@') ? "" : name;
    }

    private static List<RecapMove> Unnamed(IReadOnlyList<RecapMove> moves)
    {
        return [.. moves.Select(move => move with { Endpoint = null })];
    }

    private static RecapPriority Plain(RecapPriority priority)
    {
        return priority with
        {
            Signature = null,
            Endpoint = priority.Label is null ? priority.Endpoint : null,
            Template = null,
            Suggestion = null,
            SuggestedFix = null,
            CodeLocation = null,
            Confidence = null,
            Action = priority.Action is null ? null : priority.Action with { Events = null, MemberOf = null },
            RateRatio = null,
            CiLow = null,
            CiHigh = null,
            PValue = null,
            Normalized = null,
            Exposure = null
        };
    }

    private static List<RecapMove> Plain(IReadOnlyList<RecapMove> moves)
    {
        return
        [
            .. moves.Select(move => move with
            {
                Signature = null,
                Endpoint = move.Label is null ? move.Endpoint : null,
                RateRatio = null,
                CiLow = null,
                CiHigh = null,
                PValue = null,
                Normalized = null,
                Exposure = null
            })
        ];
    }
}
