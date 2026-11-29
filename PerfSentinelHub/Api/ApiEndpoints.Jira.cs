using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using PerfSentinelHub.Access;
using PerfSentinelHub.Configuration;
using PerfSentinelHub.Jira;
using PerfSentinelHub.Recaps;
using PerfSentinelHub.Storage;

namespace PerfSentinelHub.Api;

public static partial class ApiEndpoints
{
    private const long JiraDayMs = 86_400_000;
    private const int MaxAssignableQueryChars = 64;

    private const string JiraCallerDetail =
        "The Hub does not know who is asking, and an action is taken in somebody's name.";

    private static readonly LabelTarget JiraRoutes = new(
        false,
        new LabelRefusal(ProblemCodes.JiraRoutesForbidden, "You may not choose the Jira project of services."),
        new LabelRefusal(ProblemCodes.UnknownService, "The Hub holds no finding of this service."),
        new LabelRefusal(ProblemCodes.JiraRouteReadOnly, "You can read this service but not choose its Jira project."));

    // shortcut: one Hub process holds this guard against a double resume, a database reservation if it ever runs replicas.
    private static readonly ConcurrentDictionary<string, bool> Resuming = new(StringComparer.Ordinal);

    /// <summary>The Jira routes, mapped with Hub:Jira only: without it they do not exist.</summary>
    private static void MapJiraApi(WebApplication app)
    {
        // Never anonymous: a ticket is opened in somebody's name.
        app.MapPost("/api/actions/jira", WriteJiraActionAsync);
        app.MapGet("/api/jira/assignable", FindAssignableAsync);
        app.MapGet("/api/jira/routes", GetJiraRoutesAsync);
        app.MapPut("/api/jira/routes", SetJiraRouteAsync);
    }

    /// <summary>
    ///     A Jira gesture on a finding, checked as <see cref="WriteActionAsync" /> checks an action and in the same
    ///     order, before the body names the gesture and long before Jira is called.
    /// </summary>
    // Every parameter is the route's own or a collaborator the router injects.
#pragma warning disable S107
    private static async Task<IResult> WriteJiraActionAsync(
        HttpRequest request,
        HubDatabase database,
        AccessPolicy access,
        IJiraClient jira,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        IHostApplicationLifetime lifetime,
        CancellationToken cancellationToken)
#pragma warning restore S107
    {
        if (RelayIdentity(request, options.Value) is not { } identity)
            return Problem(StatusCodes.Status403Forbidden, ProblemCodes.UnknownCaller, JiraCallerDetail);
        if (RefuseForeignRequest(request) is { } refusal)
            return refusal;
        var writes = access.Scope(request.HttpContext, AccessPermissions.ActionsWrite);
        if (writes.IsNothing)
            return Problem(StatusCodes.Status403Forbidden, ProblemCodes.ActionsForbidden,
                "You may not act on findings.");
        var payload = await ReadBodyAsync(request, cancellationToken, MaxAckBodyBytes);
        if (payload is null)
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        if (JiraWrite.TryParse(payload, out var error) is not { } write)
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest,
                error ?? "The request is invalid.");

        var reads = access.Scope(request.HttpContext, AccessPermissions.FindingsRead);
        var copies = await database.ReadFindingCopiesAsync(write.Signature, cancellationToken);
        if (RefuseCopies(copies, reads, writes) is { } refused)
            return refused;

        var gesture = new JiraGesture(write, identity,
            request.HttpContext.User.FindFirstValue(AccessCaller.DisplayNameClaim), database, jira, options.Value,
            timeProvider.GetUtcNow().ToUnixTimeMilliseconds(), reads, writes,
            reads.Patterns is null ? null : [.. copies.Where(reads.Reads).Select(copy => copy.Source)],
            request.HttpContext.Response,
            // Jira's answer and the writes after it outlive the request: a closed tab must not lose a ticket.
            lifetime.ApplicationStopping, cancellationToken);
        return write.Mode switch
        {
            JiraWrite.Link => await LinkTicketAsync(gesture),
            JiraWrite.Resume => await ResumeTicketAsync(gesture),
            JiraWrite.Join => await JoinTwinAsync(gesture),
            _ => await OpenTicketAsync(gesture)
        };
    }

    // ------------------------------------------------------------ take and assign

    /// <summary>
    ///     Opens the finding's ticket: for a new action, or for one of its own with no link or a broken one, which
    ///     keeps its status. A done action, a linked one and one whose ticket is being created are refused before
    ///     Jira is asked.
    /// </summary>
    private static async Task<IResult> OpenTicketAsync(JiraGesture gesture)
    {
        var (write, database) = (gesture.Write, gesture.Database);
        var holder = (await database.ResolveActionSignaturesAsync([write.Signature], gesture.Request))
            .GetValueOrDefault(write.Signature);
        // A member of another action is covered by it already.
        if (holder is not null && holder != write.Signature)
            return ActionExistsProblem();
        var existing = holder is not null;
        if (existing && await RefuseLinkAsync(gesture) is { } refused)
            return refused;
        // A twin's ticket is joined only by a finding with no action: one of its own gets its own ticket.
        if (!existing && !write.CreateAnyway && await ReadableTwinAsync(gesture) is { } twin)
            return TypedResults.Json(
                new JiraTwinProblem("A twin of this finding already has a Jira ticket; join it or create another one.",
                    ProblemCodes.JiraTwinLinked, twin.IssueKey, twin.Signature),
                HubJsonContext.Default.JiraTwinProblem, statusCode: StatusCodes.Status409Conflict);
        if (await gesture.FactsAsync(null) is not { } facts)
            return UnknownFindingProblem();
        if (await gesture.ProjectAsync(facts.Service) is not { } project)
            return NoProjectProblem();
        return existing
            ? await TicketExistingAsync(gesture, facts, project)
            : await TicketNewAsync(gesture, facts, project);
    }

    private static async Task<IResult> TicketNewAsync(JiraGesture gesture, JiraTicketFacts facts, string project)
    {
        var (write, database) = (gesture.Write, gesture.Database);
        var take = write.Mode == JiraWrite.Take;
        if (!await database.TryReserveJiraActionAsync(write.Signature,
                take ? ActionStatuses.InProgress : ActionStatuses.Todo, take ? gesture.Caller : null,
                take ? gesture.DisplayName : null, gesture.Caller, gesture.NowMs, gesture.FreezeFrom, gesture.Request))
            return ActionExistsProblem();

        var created = await gesture.Jira.CreateIssueAsync(Draft(project, facts, write.AssigneeId), gesture.Stopping);
        if (created.Value is not { } key)
        {
            // Unreachable covers a timeout and a 5xx, after which the ticket may exist: the reservation stays
            // pending, the sweep marks it broken and the person links the ticket by hand if Jira made one. A 429
            // is Jira processing nothing, abandoned as a refusal is.
            if (created.Failure != JiraFailure.Unreachable)
                await database.AbandonJiraReservationAsync(write.Signature, CancellationToken.None);
            return JiraProblem(created, gesture.Response);
        }

        await database.CompleteJiraLinkAsync(write.Signature, key, project, gesture.Caller, gesture.NowMs,
            CancellationToken.None);
        return await JiraActionAnswerAsync(gesture, write.Signature, StatusCodes.Status201Created);
    }

    // The action stays as it is but for its owner, which a take sets as a take over does.
    private static async Task<IResult> TicketExistingAsync(JiraGesture gesture, JiraTicketFacts facts, string project)
    {
        var (write, database) = (gesture.Write, gesture.Database);
        var previous = await database.ReadJiraLinkAsync(write.Signature, gesture.Request);
        if (!await database.TryReserveJiraLinkAsync(write.Signature, gesture.Caller, gesture.NowMs, gesture.Request))
            return await RefuseLinkAsync(gesture) ?? LinkPendingProblem();

        var created = await gesture.Jira.CreateIssueAsync(Draft(project, facts, write.AssigneeId), gesture.Stopping);
        if (created.Value is not { } key)
        {
            // As for a new action, but the action was there before: only its link goes back.
            if (created.Failure != JiraFailure.Unreachable)
                await database.RestoreJiraReservationAsync(write.Signature, previous, CancellationToken.None);
            return JiraProblem(created, gesture.Response);
        }

        await database.CompleteJiraLinkAsync(write.Signature, key, project, gesture.Caller, gesture.NowMs,
            CancellationToken.None);
        // A busy lock leaves the owner as it was; the ticket is linked either way.
        if (write.Mode == JiraWrite.Take)
            await database.UpdateActionAsync(write.Signature, null, gesture.Caller, true, gesture.DisplayName,
                gesture.Caller, gesture.NowMs, null, CancellationToken.None);
        return await JiraActionAnswerAsync(gesture, write.Signature, StatusCodes.Status201Created);
    }

    // The oldest linked twin the caller reads; one it cannot read is as if there were none.
    private static async Task<JiraLinkRow?> ReadableTwinAsync(JiraGesture gesture)
    {
        foreach (var twin in await gesture.Database.ReadLinkedTwinsAsync(gesture.Write.Signature, gesture.Request))
            if (await gesture.ReadsAsync(twin.Signature))
                return twin;
        return null;
    }

    private static JiraIssueDraft Draft(string project, JiraTicketFacts facts, string? assigneeId)
    {
        return new JiraIssueDraft(project, JiraTicketWriter.Summary(facts), JiraTicketWriter.Description(facts),
            assigneeId);
    }

    // ------------------------------------------------------------ link

    /// <summary>
    ///     Ties the finding to a ticket somebody opened by hand, once Jira says it exists. A done action, a linked
    ///     one and one whose ticket is being created are refused before Jira is asked, but for a done one the
    ///     engine contradicts or that came back: that is a resume whose ticket Jira made without answering, and
    ///     it takes the ticket as a resume does, back to do.
    /// </summary>
    private static async Task<IResult> LinkTicketAsync(JiraGesture gesture)
    {
        var (write, database) = (gesture.Write, gesture.Database);
        var holder = (await database.ResolveActionSignaturesAsync([write.Signature], gesture.Request))
            .GetValueOrDefault(write.Signature);
        if (holder is not null && holder != write.Signature)
            return ActionExistsProblem();
        if (holder is null || !await ResumesByLinkAsync(gesture))
            return await LinkHeldAsync(gesture, holder, false);

        // As a resume, it takes the action's turn: of the two, the second would orphan the first's ticket.
        if (!Resuming.TryAdd(holder, true))
            return LinkPendingProblem();
        try
        {
            // Judged again, as the resume that held the turn may have made the ticket this one would replace.
            return await LinkHeldAsync(gesture, holder, await ResumesByLinkAsync(gesture));
        }
        finally
        {
            Resuming.TryRemove(holder, out _);
        }
    }

    private static async Task<IResult> LinkHeldAsync(JiraGesture gesture, string? holder, bool resumed)
    {
        var (write, database) = (gesture.Write, gesture.Database);
        if (holder is not null && !resumed && await RefuseLinkAsync(gesture) is { } refused)
            return refused;

        var read = await gesture.Jira.ReadIssueAsync(write.IssueKey!, gesture.Stopping);
        if (read.Value is not { } issue)
            return read.Failure == JiraFailure.NotFound
                ? Problem(StatusCodes.Status422UnprocessableEntity, ProblemCodes.JiraIssueNotFound,
                    "Jira knows no such ticket, or the Hub's account cannot see it.")
                : JiraProblem(read, gesture.Response);

        var status = JiraRules.ActionStatus(issue.Category);
        if (!await TieTicketAsync(gesture, holder is not null, resumed, issue.Key, status))
            return holder is null ? ActionExistsProblem() : await RefuseLinkAsync(gesture) ?? LinkPendingProblem();

        // The action takes the ticket's state now rather than at the next sync.
        await database.ApplyJiraReadAsync(write.Signature, issue.Key, issue.Key, issue.Category,
            issue.AssigneeDisplay, status, JiraRules.DoneAtMs(issue, null, gesture.NowMs), gesture.NowMs,
            CancellationToken.None);
        return await JiraActionAnswerAsync(gesture, write.Signature, StatusCodes.Status200OK);
    }

    // A done action the engine contradicts or that came back is linked as it is resumed; a pending one is not.
    private static async Task<bool> ResumesByLinkAsync(JiraGesture gesture)
    {
        var link = await gesture.Database.ReadJiraLinkAsync(gesture.Write.Signature, gesture.Request);
        return link is not { State: JiraLinkStates.Pending } &&
               await ResumableDoneAtAsync(gesture, gesture.Write.Signature, link) is not null;
    }

    // False when another request filed the finding's action first, or linked it or reserved its ticket while
    // Jira was read.
    private static async Task<bool> TieTicketAsync(
        JiraGesture gesture,
        bool existing,
        bool resumed,
        string issueKey,
        string status)
    {
        var (write, database) = (gesture.Write, gesture.Database);
        var project = issueKey[..issueKey.LastIndexOf('-')];
        if (existing && !resumed)
            return await database.LinkExistingActionAsync(write.Signature, issueKey, project, gesture.Caller,
                gesture.NowMs, gesture.Request);
        if (existing)
        {
            // A resume replaces the old ticket, under the turn it holds; as a resume leaves it, with its event,
            // and a busy lock leaves it to the read below.
            await database.RelinkJiraActionAsync(write.Signature, issueKey, project, gesture.Caller,
                gesture.NowMs, gesture.Request);
            await database.UpdateActionAsync(write.Signature, ActionStatuses.Todo, null, false, null,
                gesture.Caller, gesture.NowMs, null, CancellationToken.None);
            return true;
        }

        if (!await database.TryReserveJiraActionAsync(write.Signature, status, null, null, gesture.Caller,
                gesture.NowMs, gesture.FreezeFrom, gesture.Request))
            return false;
        await database.CompleteJiraLinkAsync(write.Signature, issueKey, project, gesture.Caller, gesture.NowMs,
            CancellationToken.None);
        return true;
    }

    // A done fix keeps its verdict and is resumed instead: a ticket to do would bring it back to do.
    private static async Task<IResult?> RefuseLinkAsync(JiraGesture gesture)
    {
        var signature = gesture.Write.Signature;
        // None when a refused reservation was abandoned since the action was resolved.
        var action = (await gesture.Database.ReadActionsAsync([signature], gesture.Request)).SingleOrDefault();
        if (action?.Status == ActionStatuses.Done)
            return Problem(StatusCodes.Status409Conflict, ProblemCodes.ActionDone,
                "This action is done; resume it if the finding comes back.");
        return (await gesture.Database.ReadJiraLinkAsync(signature, gesture.Request))?.State switch
        {
            JiraLinkStates.Linked => ActionLinkedProblem(),
            JiraLinkStates.Pending => LinkPendingProblem(),
            _ => null
        };
    }

    // ------------------------------------------------------------ resume

    private static async Task<IResult> ResumeTicketAsync(JiraGesture gesture)
    {
        var signature = gesture.Write.Signature;
        if ((await gesture.Database.ResolveActionSignaturesAsync([signature], gesture.Request))
            .GetValueOrDefault(signature) is not { } action)
            return Problem(StatusCodes.Status404NotFound, ProblemCodes.NoAction, "This finding has no action yet.");
        if (action != signature && await gesture.RefuseOtherAsync(action) is { } refused)
            return refused;
        if (!Resuming.TryAdd(action, true))
            return LinkPendingProblem();
        try
        {
            return await ResumeHeldAsync(gesture, action);
        }
        finally
        {
            Resuming.TryRemove(action, out _);
        }
    }

    /// <summary>
    ///     A new ticket for a fix the engine contradicts or that came back, related to the old one, which the action
    ///     leaves for it, back to do. The old key stays in the events the sync wrote under it. A fix done in the Hub
    ///     before Jira, or whose ticket broke, has no old ticket to relate to: its new one says when it was done.
    /// </summary>
    private static async Task<IResult> ResumeHeldAsync(JiraGesture gesture, string action)
    {
        var database = gesture.Database;
        var link = await database.ReadJiraLinkAsync(action, gesture.Request);
        // A ticket being created, or linked and never read, is one the sync has yet to bring back to do: resumed
        // now, it would be a third. A broken link keeps the unread mark of the reservation it was restored from.
        if (link is { State: JiraLinkStates.Pending } or { State: JiraLinkStates.Linked, ReadAtMs: null } ||
            await ResumableDoneAtAsync(gesture, action, link) is not { } doneAtMs)
            return Problem(StatusCodes.Status409Conflict, ProblemCodes.ActionNotResumable,
                "Only a done action that the engine contradicts or that came back can be resumed.");

        var doneDay = (int)(doneAtMs / JiraDayMs);
        var since = await database.CountDetectionsAfterAsync(
            [action, .. await database.ReadActionMembersAsync(action, gesture.Request)], doneDay, gesture.Request);
        var previousKey = link is { State: JiraLinkStates.Linked } ? link.IssueKey : null;
        var resume = new JiraResumeFacts(previousKey, doneDay, (int)Math.Min(since, int.MaxValue));
        if (await gesture.FactsAsync(resume) is not { } facts)
            return UnknownFindingProblem();
        if ((await gesture.ProjectAsync(facts.Service) ?? (previousKey is null ? null : link!.ProjectKey))
            is not { } project)
            return NoProjectProblem();

        var created = await gesture.Jira.CreateIssueAsync(Draft(project, facts, gesture.Write.AssigneeId),
            gesture.Stopping);
        if (created.Value is not { } key)
            return JiraProblem(created, gesture.Response);
        // Recorded before the best-effort call below, whose cancellation at shutdown would otherwise lose the ticket.
        await database.RelinkJiraActionAsync(action, key, project, gesture.Caller, gesture.NowMs,
            CancellationToken.None);
        // A busy lock leaves the action done, which the sync then reads back to do from the new ticket.
        await database.UpdateActionAsync(action, ActionStatuses.Todo, null, false, null, gesture.Caller,
            gesture.NowMs, null, CancellationToken.None);
        // Best effort: the new ticket names the old one in its text whatever Jira answers here.
        if (previousKey is not null)
            await gesture.Jira.LinkRelatesAsync(key, previousKey, gesture.Stopping);
        return await JiraActionAnswerAsync(gesture, action, StatusCodes.Status201Created);
    }

    /// <summary>
    ///     The done date of an action the engine contradicts or that came back, judged as the recap judges it,
    ///     with the grace only while a ticket is linked; null for any other action.
    /// </summary>
    private static async Task<long?> ResumableDoneAtAsync(JiraGesture gesture, string action, JiraLinkRow? link)
    {
        var stored = (await gesture.Database.ReadActionsAsync([action], gesture.Request)).SingleOrDefault();
        if (stored is not { Status: ActionStatuses.Done, DoneAtMs: { } doneAtMs })
            return null;
        return await ActionVerdict.JudgeAsync(gesture.Database, action, doneAtMs,
            link is { State: JiraLinkStates.Linked }, gesture.Settings.GraceDays, gesture.Request)
            is "contradicted" or "came_back"
            ? doneAtMs
            : null;
    }

    // ------------------------------------------------------------ join

    /// <summary>Makes the finding a member of its twin's action, so it follows that ticket.</summary>
    private static async Task<IResult> JoinTwinAsync(JiraGesture gesture)
    {
        var (write, database) = (gesture.Write, gesture.Database);
        var action = write.ActionSignature!;
        if (!JiraRules.AreTwins(write.Signature, action))
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest,
                "signature and action_signature must be twins: the same finding under another type.");
        if (await gesture.RefuseOtherAsync(action) is { } refused)
            return refused;
        var resolved = await database.ResolveActionSignaturesAsync([write.Signature, action], gesture.Request);
        if (resolved.GetValueOrDefault(action) != action)
            return Problem(StatusCodes.Status404NotFound, ProblemCodes.NoAction, "This finding has no action yet.");
        if (resolved.TryGetValue(write.Signature, out var holder))
            return holder == action
                ? await JiraActionAnswerAsync(gesture, action, StatusCodes.Status200OK)
                : ActionExistsProblem();
        if (await RefuseUnlinkedAsync(gesture, action) is { } unlinked)
            return unlinked;

        if (!await database.AttachActionMemberAsync(action, write.Signature, "twin", gesture.Caller,
                gesture.NowMs, gesture.Request))
        {
            // A no-op: the twin filed an action of its own meanwhile, or a join of this one beat this join to it.
            var now = await database.ResolveActionSignaturesAsync([write.Signature], gesture.Request);
            if (now.GetValueOrDefault(write.Signature) != action)
                return ActionExistsProblem();
        }

        return await JiraActionAnswerAsync(gesture, action, StatusCodes.Status200OK);
    }

    // A member follows a ticket: one still being created could be refused and leave it in no action at all.
    private static async Task<IResult?> RefuseUnlinkedAsync(JiraGesture gesture, string action)
    {
        return (await gesture.Database.ReadJiraLinkAsync(action, gesture.Request))?.State switch
        {
            JiraLinkStates.Linked => null,
            JiraLinkStates.Pending => LinkPendingProblem(),
            _ => Problem(StatusCodes.Status409Conflict, ProblemCodes.ActionNotLinked,
                "This action has no Jira ticket to join.")
        };
    }

    // ------------------------------------------------------------ answers

    private static async Task<IResult> JiraActionAnswerAsync(JiraGesture gesture, string signature, int statusCode)
    {
        var action = (await gesture.Database.ReadActionsAsync([signature], CancellationToken.None)).Single();
        var link = await gesture.Database.ReadJiraLinkAsync(signature, CancellationToken.None);
        return TypedResults.Json(
            new ActionResponse(action.Signature, action.Status, action.Owner, action.OwnerDisplay, action.CreatedBy,
                action.CreatedAtMs, action.UpdatedAtMs, action.DoneAtMs, JiraLinkView.Of(link, gesture.Settings)),
            HubJsonContext.Default.ActionResponse, statusCode: statusCode);
    }

    // What Jira answered, as the caller reads it: the Hub's own trouble with Jira is a 502, a rate limit a 503
    // with Jira's own Retry-After, what Jira refused a 422.
    private static JsonHttpResult<AnalysisProblem> JiraProblem<T>(JiraResult<T> result, HttpResponse response)
    {
        if (result.RetryAfterSeconds is { } seconds)
            response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        return result.Failure switch
        {
            JiraFailure.Unauthorized => Problem(StatusCodes.Status502BadGateway, ProblemCodes.JiraUnauthorized,
                "Jira refused the Hub's token, which may have expired."),
            JiraFailure.Forbidden => Problem(StatusCodes.Status502BadGateway, ProblemCodes.JiraForbidden,
                "The Hub's Jira account may not do this."),
            JiraFailure.Unreachable => Problem(StatusCodes.Status502BadGateway, ProblemCodes.JiraUnreachable,
                "Jira could not be reached."),
            JiraFailure.RateLimited => Problem(StatusCodes.Status503ServiceUnavailable, ProblemCodes.JiraRateLimited,
                "Jira limits the number of requests; try again in a moment."),
            _ => Problem(StatusCodes.Status422UnprocessableEntity, ProblemCodes.JiraRejected,
                result.Detail ?? "Jira refused the request.")
        };
    }

    private static JsonHttpResult<AnalysisProblem> ActionExistsProblem()
    {
        return Problem(StatusCodes.Status409Conflict, ProblemCodes.ActionExists,
            "This finding already has an action; change it with PATCH.");
    }

    private static JsonHttpResult<AnalysisProblem> LinkPendingProblem()
    {
        return Problem(StatusCodes.Status409Conflict, ProblemCodes.JiraLinkPending,
            "A Jira ticket is being created for this action; try again in a moment.");
    }

    private static JsonHttpResult<AnalysisProblem> ActionLinkedProblem()
    {
        return Problem(StatusCodes.Status409Conflict, ProblemCodes.ActionLinked,
            "This action follows its Jira ticket; change it in Jira.");
    }

    private static JsonHttpResult<AnalysisProblem> UnknownFindingProblem()
    {
        return Problem(StatusCodes.Status404NotFound, ProblemCodes.UnknownFinding, "The Hub holds no such finding.");
    }

    private static JsonHttpResult<AnalysisProblem> NoProjectProblem()
    {
        return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest,
            "project is required: the service has no Jira route and Hub:Jira:DefaultProject is unset.");
    }

    // ------------------------------------------------------------ assignable people and routes

    /// <summary>The people a ticket of the project can go to, for whoever may act on findings.</summary>
    private static async Task<IResult> FindAssignableAsync(
        HttpRequest request,
        AccessPolicy access,
        IJiraClient jira,
        IOptions<HubOptions> options,
        CancellationToken cancellationToken)
    {
        if (RelayIdentity(request, options.Value) is null)
            return Problem(StatusCodes.Status403Forbidden, ProblemCodes.UnknownCaller, JiraCallerDetail);
        if (access.Scope(request.HttpContext, AccessPermissions.ActionsWrite).IsNothing)
            return Problem(StatusCodes.Status403Forbidden, ProblemCodes.ActionsForbidden,
                "You may not act on findings.");
        var project = ReadOptional(request, "project");
        var query = ReadOptional(request, "query");
        if (!HasValidUtf8(request.QueryString.Value) || !JiraOptions.IsProjectKey(project) ||
            query is not { Length: <= MaxAssignableQueryChars } || query.Any(char.IsControl))
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest,
                "project must be a Jira project key and query 1 to 64 characters with no control character.");

        var found = await jira.FindAssignableAsync(project!, query, cancellationToken);
        return found.Value is { } people
            ? TypedResults.Json(people, HubJsonContext.Default.IReadOnlyListJiraPerson)
            : JiraProblem(found, request.HttpContext.Response);
    }

    /// <summary>
    ///     The project of each service the caller may route, with the same permission as naming services, and the
    ///     default a service without one falls back on.
    /// </summary>
    private static async Task<IResult> GetJiraRoutesAsync(
        HttpRequest request,
        HubDatabase database,
        AccessPolicy access,
        IOptions<HubOptions> options,
        CancellationToken cancellationToken)
    {
        var writes = access.Scope(request.HttpContext, AccessPermissions.LabelsWrite);
        if (writes.IsNothing)
            return Problem(StatusCodes.Status403Forbidden, JiraRoutes.MayNot.Code, JiraRoutes.MayNot.Detail);
        var reads = access.Scope(request.HttpContext, AccessPermissions.FindingsRead);
        var unscoped = reads.Patterns is null && writes.Patterns is null;
        var routes = new List<JiraRouteView>();
        foreach (var (service, project) in (await database.ReadJiraRoutesAsync(cancellationToken))
                 .OrderBy(route => route.Key, StringComparer.Ordinal))
            // Routes are Hub-wide, like service names: a scoped caller sees those of the services it may route.
            if (unscoped || (await database.ReadLabelCopiesAsync(service, null, Routable, cancellationToken))
                .Any(Routable))
                routes.Add(new JiraRouteView(service, project));
        return TypedResults.Json(new JiraRoutesResponse(options.Value.Jira!.DefaultProject, routes),
            HubJsonContext.Default.JiraRoutesResponse);

        bool Routable(AccessCopy copy)
        {
            return reads.Reads(copy) && writes.Writes(copy);
        }
    }

    /// <summary>Routes a service's tickets to a project, or back to the default for a null project.</summary>
    private static async Task<IResult> SetJiraRouteAsync(
        HttpRequest request,
        HubDatabase database,
        AccessPolicy access,
        IOptions<HubOptions> options,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (RelayIdentity(request, options.Value) is not { } identity)
            return Problem(StatusCodes.Status403Forbidden, ProblemCodes.UnknownCaller,
                "The Hub does not know who is asking, and a label is set in somebody's name.");
        if (RefuseForeignRequest(request) is { } refusal)
            return refusal;
        var writes = access.Scope(request.HttpContext, AccessPermissions.LabelsWrite);
        if (writes.IsNothing)
            return Problem(StatusCodes.Status403Forbidden, JiraRoutes.MayNot.Code, JiraRoutes.MayNot.Detail);
        var payload = await ReadBodyAsync(request, cancellationToken, MaxAckBodyBytes);
        if (payload is null)
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        if (JiraWrite.TryParseRoute(payload, out var error) is not { } route)
            return Problem(StatusCodes.Status400BadRequest, ProblemCodes.InvalidRequest,
                error ?? "The request is invalid.");

        var reads = access.Scope(request.HttpContext, AccessPermissions.FindingsRead);
        var copies = await database.ReadLabelCopiesAsync(route.Service, null,
            copy => reads.Reads(copy) && writes.Writes(copy), cancellationToken);
        if (RefuseLabel(copies, reads, writes, JiraRoutes) is { } refused)
            return refused;

        await database.SetJiraRouteAsync(route.Service, route.Project, identity,
            timeProvider.GetUtcNow().ToUnixTimeMilliseconds(), cancellationToken);
        return TypedResults.NoContent();
    }

    /// <summary>One gesture's request, caller and collaborators, handed from the checks to the mode that runs it.</summary>
    private sealed record JiraGesture(
        JiraWrite Write,
        string Caller,
        string? DisplayName,
        HubDatabase Database,
        IJiraClient Jira,
        HubOptions Options,
        long NowMs,
        AccessScope Reads,
        AccessScope Writes,
        IReadOnlyList<string>? FreezeFrom,
        HttpResponse Response,
        CancellationToken Stopping,
        CancellationToken Request)
    {
        public JiraOptions Settings => Options.Jira!;

        // Another finding the gesture reaches, an action or a twin, judged as the gesture's own: unreadable
        // answers as unknown, so the caller learns nothing of it.
        public async Task<IResult?> RefuseOtherAsync(string signature)
        {
            return RefuseCopies(await Database.ReadFindingCopiesAsync(signature, Request), Reads, Writes);
        }

        public async Task<bool> ReadsAsync(string signature)
        {
            return (await Database.ReadFindingCopiesAsync(signature, Request)).Any(Reads.Reads);
        }

        public Task<JiraTicketFacts?> FactsAsync(JiraResumeFacts? resume)
        {
            return JiraFacts.ReadAsync(Database, Options, Write.Signature, Narrowing(Reads),
                DisplayName ?? Caller, resume, NowMs, Request);
        }

        // The body's project, else the service's route, else the default.
        public async Task<string?> ProjectAsync(string service)
        {
            return Write.Project ??
                   (await Database.ReadJiraRoutesAsync(Request)).GetValueOrDefault(service) ??
                   Settings.DefaultProject;
        }
    }
}
