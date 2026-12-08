using System.Text.Json;
using PerfSentinelHub.Recaps;

namespace PerfSentinelHub.Tests.Recaps;

public sealed class RecapViewsTests
{
    // HubJsonContext is internal to the Hub; its options are snake_case_lower, which these mirror.
    private static readonly JsonSerializerOptions Wire = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
    };

    private static RecapPriority Priority(int rank, string? label = "Showing a cart")
    {
        return new RecapPriority(
            rank, "n_plus_one_sql", "warning", "svc", "plain", 3, 40, null, false, true, "flat", 0.0, label, null,
            new RecapAction("done", "ana", "Ana", 1, 2, "confirmed",
                [new RecapActionEvent(null, "done", "ana", "Ana", "me", 2)]),
            $"sig-{rank}", "GET /x", "SELECT ?", "batch it", new RecapFix("do it", "ef", "https://e.x"),
            new RecapCodeLocation("F", "a.cs", 3, "N"), "daemon_production", 1.5, 1.1, 2.0, 0.01, true, "service");
    }

    private static RecapMove Move(string? label = "Placing an order")
    {
        return new RecapMove("n_plus_one_sql", "svc", "plain", "up", 0.5, label, null, "sig-m", "GET /m",
            1.5, 1.1, 2.0, 0.01, true, "service");
    }

    private static RecapSnapshot Tech(int priorities)
    {
        var period = new RecapPeriodInfo("week", "2026-10-26", "2026-11-01", true, [], [], 1.0, null);
        return new RecapSnapshot(
            1, "tech", 0, period, period, new RecapFilters(null, null, null, null), true,
            new RecapTiles(1, 1, null, null, 0, null, priorities, 0, 0, new RecapActionCounts(0, 0, 0, 0, 0, 0)),
            [.. Enumerable.Range(1, priorities).Select(rank => Priority(rank))], 0,
            new RecapMovements([Move()], [Move()], 0, [Move()], [Move()], [Move()], [Move()]), false, [], false);
    }

    [Fact]
    public void Pilotage_keeps_three_suspects_and_counts_the_rest()
    {
        var suspects = Enumerable.Range(1, 8).Select(rank => new RecapSuspect(
            rank, $"s{rank}", "slow_sql", "svc", "GET /x", 9 - rank, 0, new Dictionary<string, int>(), "i", "a")).ToList();
        var tech = Tech(1) with { Incidents = new RecapIncidents(4, 2, new Dictionary<string, int>(), suspects, 2) };

        var pilotage = RecapViews.Pilotage(tech).Incidents!;

        Assert.Equal(["s1", "s2", "s3"], pilotage.Suspects.Select(suspect => "s" + suspect.Rank));
        Assert.All(pilotage.Suspects, suspect => Assert.Null(suspect.Signature));
        Assert.Equal(7, pilotage.MoreSuspects);
        Assert.Equal(10, tech.Incidents.Suspects.Count + tech.Incidents.MoreSuspects);
        Assert.All(RecapViews.Frozen(tech).Incidents!.Suspects, suspect => Assert.Null(suspect.Endpoint));
    }

    [Fact]
    public void A_frozen_report_without_incidents_still_reads()
    {
        var json = JsonSerializer.Serialize(Tech(1), Wire);
        Assert.Contains("\"incidents\":null", json, StringComparison.Ordinal);
        var old = json.Replace(",\"incidents\":null", "", StringComparison.Ordinal);

        Assert.Null(JsonSerializer.Deserialize<RecapSnapshot>(old, Wire)!.Incidents);
        Assert.Null(RecapViews.Frozen(Tech(1)).Incidents);
    }

    // A week of churn listed thousands of moves: the screen reads the first of each list and its count.
    [Fact]
    public void Listed_cuts_each_move_list_and_keeps_its_count()
    {
        var many = Enumerable.Range(0, RecapViews.ListedMoves + 7).Select(index => Move($"m{index}")).ToList();
        var tech = Tech(1) with { Movements = Tech(1).Movements with { New = many, Gone = [] } };

        var listed = RecapViews.Listed(tech);

        Assert.Equal(many.Take(RecapViews.ListedMoves), listed.Movements.New);
        Assert.Empty(listed.Movements.Gone);
        Assert.Single(listed.Movements.Up);
        Assert.Equal(new RecapMoveCounts(RecapViews.ListedMoves + 7, 0, 1, 1, 1, 1), listed.Movements.Counts);
        Assert.Contains("\"counts\":{\"new\":57,", JsonSerializer.Serialize(listed, Wire));
    }

    // The cut and the management view compose in either order: the counts ride through Pilotage.
    [Fact]
    public void Pilotage_keeps_the_counts_of_a_cut_snapshot()
    {
        var many = Enumerable.Range(0, RecapViews.ListedMoves + 7).Select(index => Move($"m{index}")).ToList();
        var listed = RecapViews.Listed(Tech(1) with { Movements = Tech(1).Movements with { New = many } });

        var view = RecapViews.Pilotage(listed);

        Assert.Equal(listed.Movements.Counts, view.Movements.Counts);
        Assert.Equal(RecapViews.ListedMoves, view.Movements.New.Count);
    }

    // A frozen report and its webhook keep every move, and their JSON gains no key.
    [Fact]
    public void Frozen_keeps_every_move_and_no_count()
    {
        var many = Enumerable.Range(0, RecapViews.ListedMoves + 7).Select(index => Move($"m{index}")).ToList();
        var tech = Tech(1) with { Movements = Tech(1).Movements with { New = many } };

        var frozen = RecapViews.Frozen(tech);

        Assert.Equal(RecapViews.ListedMoves + 7, frozen.Movements.New.Count);
        Assert.DoesNotContain("\"counts\"", JsonSerializer.Serialize(frozen, Wire));
    }

    // A list the Hub kept the costliest of carries its whole length: the screen's cut and a report keep it.
    [Fact]
    public void A_kept_list_keeps_its_whole_length_through_every_view()
    {
        var whole = new RecapMoveCounts(9000, 1, 1, 1, 1, 1);
        var tech = Tech(1) with { Movements = Tech(1).Movements with { Counts = whole } };

        Assert.Equal(whole, RecapViews.Listed(tech).Movements.Counts);
        Assert.Equal(whole, RecapViews.Frozen(tech).Movements.Counts);
        Assert.Equal(whole, RecapViews.Listed(RecapViews.Pilotage(tech)).Movements.Counts);
    }

    [Fact]
    public void Pilotage_json_carries_no_tech_key()
    {
        var json = JsonSerializer.Serialize(RecapViews.Pilotage(Tech(3)), Wire);

        Assert.Contains("\"view\":\"pilotage\"", json);
        foreach (var key in new[]
                 {
                     "signature", "endpoint", "template", "suggestion", "suggested_fix", "code_location",
                     "confidence", "events", "rate_ratio", "ci_low", "ci_high", "p_value", "normalized", "exposure"
                 })
            Assert.DoesNotContain($"\"{key}\"", json);
        // The frozen report and its webhook read the same projection.
        var frozen = JsonSerializer.Serialize(RecapViews.Frozen(Tech(3)), Wire);
        foreach (var key in new[] { "rate_ratio", "ci_low", "ci_high", "p_value", "normalized", "exposure" })
            Assert.DoesNotContain($"\"{key}\"", frozen);
        Assert.Contains("\"rate_ratio\"", JsonSerializer.Serialize(Tech(3), Wire));
    }

    [Fact]
    public void Pilotage_keeps_the_endpoint_only_without_a_label()
    {
        var tech = Tech(2) with
        {
            Priorities = [Priority(1), Priority(2, null)],
            Movements = Tech(2).Movements with { New = [Move(), Move(null)] }
        };

        var view = RecapViews.Pilotage(tech);

        Assert.Null(view.Priorities[0].Endpoint);
        Assert.Equal("GET /x", view.Priorities[1].Endpoint);
        Assert.Null(view.Movements.New[0].Endpoint);
        Assert.Equal("GET /m", view.Movements.New[1].Endpoint);
        var json = JsonSerializer.Serialize(view, Wire);
        Assert.Equal(2, json.Split("\"endpoint\"").Length - 1);
        Assert.Contains("\"label\":\"Showing a cart\"", json);
        Assert.Contains("\"label\":null", json);
    }

    [Fact]
    public void Frozen_drops_the_endpoint_of_an_unlabelled_row_too()
    {
        var tech = Tech(2) with
        {
            Priorities = [Priority(1), Priority(2, null)],
            Movements = Tech(2).Movements with { New = [Move(), Move(null)] }
        };

        var view = RecapViews.Frozen(tech);

        Assert.Equal("pilotage", view.View);
        Assert.All(view.Priorities, priority => Assert.Null(priority.Endpoint));
        Assert.All(view.Movements.New, move => Assert.Null(move.Endpoint));
        Assert.Null(view.Priorities[1].Label);
        Assert.Equal("svc", view.Priorities[1].Service);
        var json = JsonSerializer.Serialize(view, Wire);
        Assert.DoesNotContain("\"endpoint\"", json);
        Assert.DoesNotContain("GET /", json);
        Assert.Contains("\"label\":null", json);
    }

    [Fact]
    public void Both_management_views_keep_the_service_beside_its_name()
    {
        var tech = Tech(1) with { Priorities = [Priority(1) with { ServiceLabel = "Payment" }] };
        tech = tech with
        {
            Movements = tech.Movements with { Gone = [Move(null) with { ServiceLabel = "Payment" }] }
        };

        foreach (var view in new[] { RecapViews.Pilotage(tech), RecapViews.Frozen(tech) })
        {
            var json = JsonSerializer.Serialize(view, Wire);
            Assert.Contains("\"service\":\"svc\",", json, StringComparison.Ordinal);
            Assert.Contains("\"service_label\":\"Payment\"", json, StringComparison.Ordinal);
            Assert.Equal("Payment", Assert.Single(view.Movements.Gone).ServiceLabel);
        }

        // Always there, null while nobody has named the service.
        Assert.Contains("\"service_label\":null", JsonSerializer.Serialize(RecapViews.Frozen(Tech(1)), Wire),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Frozen_carries_an_owner_by_name_only()
    {
        var owned = Priority(1) with
        {
            Action = new RecapAction("in_progress", "alice.martin@acme.com", null, 1, null, null, null)
        };

        var view = RecapViews.Frozen(Tech(1) with { Priorities = [owned] });

        var action = view.Priorities[0].Action!;
        Assert.Null(action.Owner);
        Assert.Equal("Alice Martin", action.OwnerDisplay);
        var json = JsonSerializer.Serialize(view, Wire);
        Assert.DoesNotContain("@", json);
        Assert.DoesNotContain("acme", json);
    }

    [Fact]
    public void Frozen_keeps_the_ticket_key_and_category_and_the_frozen_tech_view_names_its_assignee_only()
    {
        var tech = RecapSnapshots.WithTicket();

        var frozen = RecapViews.Frozen(tech, "fr");
        var engineering = RecapViews.FrozenTech(tech);

        Assert.Contains("\"jira\":{\"issue_key\":\"OPS-7\",\"category\":\"indeterminate\"}",
            JsonSerializer.Serialize(frozen, Wire), StringComparison.Ordinal);
        Assert.Equal(tech.Priorities[0].Action!.Jira! with { AssigneeDisplay = "Dev One" },
            engineering.Priorities[0].Action!.Jira);
        Assert.Equal(tech.Priorities[0].Action!.Owner, engineering.Priorities[0].Action!.Owner);
    }

    [Fact]
    public void Only_the_tech_views_say_which_action_a_member_follows()
    {
        var tech = RecapSnapshots.WithTicket();
        var priority = tech.Priorities[0];
        tech = tech with
        {
            Priorities =
            [
                priority with
                {
                    Action = priority.Action! with { Member = true, MemberOf = new RecapMemberOf("redundant_sql", "twin") }
                }
            ]
        };

        Assert.Equal(new RecapMemberOf("redundant_sql", "twin"), tech.Priorities[0].Action!.MemberOf);
        Assert.Equal(tech.Priorities[0].Action!.MemberOf, RecapViews.FrozenTech(tech).Priorities[0].Action!.MemberOf);
        foreach (var view in new[] { RecapViews.Pilotage(tech), RecapViews.Frozen(tech), RecapViews.Frozen(tech, "fr") })
        {
            Assert.True(view.Priorities[0].Action!.Member);
            Assert.Null(view.Priorities[0].Action!.MemberOf);
        }
    }

    [Fact]
    public void Pilotage_keeps_five_and_counts_the_rest()
    {
        var view = RecapViews.Pilotage(Tech(12));

        Assert.Equal(5, view.Priorities.Count);
        Assert.Equal(7, view.MorePriorities);
        Assert.Equal(0, RecapViews.Pilotage(Tech(3)).MorePriorities);
    }

    [Fact]
    public void Tech_keeps_everything()
    {
        var json = JsonSerializer.Serialize(Tech(2), Wire);

        foreach (var key in new[]
                 {
                     "signature", "endpoint", "template", "suggestion", "suggested_fix", "code_location",
                     "confidence", "events"
                 })
            Assert.Contains($"\"{key}\"", json);
    }
}
