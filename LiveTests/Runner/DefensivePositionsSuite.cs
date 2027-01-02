using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-300: nice to have with the next update of this suite: wait and pause in one request
// (RunAndStopAsync). Don't run the suite only for this.
/// <summary>
/// Defensive Positions: saving and clearing a colonist's positions, advanced mode and squads. The mod's button and
/// hotkeys change its map and world components from the interface; compat syncs saving and clearing a position, the
/// advanced-mode toggle and assigning or clearing a squad, so what one player sets exists in both games. Sending pawns
/// starts a vanilla ordered job, which Multiplayer syncs, so a pawn sent to a position the other player saved goes to
/// that cell on both peers. Selecting a squad and moving the camera stay local.
/// </summary>
internal sealed class DefensivePositionsSuite : CompatSuite
{
    private const string Alice = "alice";

    private const string Bob = "bob";

    private const string Drafted = "drafter.Drafted";

    private const string AssignKey = "DefPos_context_assignPosition";

    private const string ToggleKey = "DefPos_context_toggleAdvanced";

    // Alice walks 3 cells back to her saved one: ample at normal speed.
    private const int ArriveSeconds = 60;

    // Names are saved in the host's game, so a warm join after a failed case keeps them.
    private bool _named;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "defensive-positions",
        "Defensive Positions: saved positions, advanced mode and squads set by one player",
        [
            new("gondragon.defensivepositions", "Defensive Positions - Forked",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3550360467", AnyGameVersion: true),
            Compat,
        ],
        (h, c, t) => new DefensivePositionsSuite(h, c, t));

    public DefensivePositionsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "DP";

    protected override string[] CompatFor => ["gondragon.defensivepositions"];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("DP01", "Client saves a position for a drafted colonist", SavePositionAsync),
            new("DP02", "Host sends the colonist to the position the client saved", SendToSavedAsync),
            new("DP03", "Client switches to advanced mode and saves slot 3", AdvancedSlotAsync),
            new("DP04", "Client assigns two colonists to squad 1; host selects squad 1", SquadAsync) { NeedsWindow = true },
        ];
    }

    // The client's assign option saves the cell; both peers must have it.
    private async Task<JsonNode> SavePositionAsync()
    {
        await DraftedColonistsAsync();
        await LandedAsync(() => DpGizmoAsync(client, Alice, 0, AssignKey));
        return await SameStateAsync();
    }

    // The host sends alice to the slot the client saved: on both peers she must walk back to that cell.
    private async Task<JsonNode> SendToSavedAsync()
    {
        await DraftedColonistsAsync();
        // The save reads alice's cell when its command runs: it must have run before she is moved.
        await LandedAsync(() => DpGizmoAsync(client, Alice, 0, AssignKey));
        var savedOn = new[] { await DpStateAsync(host), await DpStateAsync(client) }
            .Select(s => s["positions"]?[Alice]?["0"]?.DeepClone()).ToArray();
        var saved = savedOn[1] ?? throw new CaseFailure("The client's assign option saved no position for alice");
        if (!JsonNode.DeepEquals(savedOn[0], saved))
        {
            throw new CaseFailure($"alice's slot 0 differs: host {savedOn[0]?.ToJsonString() ?? "missing"}, client {saved.ToJsonString()}");
        }
        await host.RequestAsync("teleport", "teleported", new JsonObject { ["thing"] = Alice, ["dx"] = 3, ["dz"] = 0 }, ct);
        await WaitPair();
        var sent = await DpGizmoAsync(host, Alice, 0, click: "left");
        if ((bool?)sent["had_position"] != true)
        {
            throw new CaseFailure($"The host's slot 0 for alice is empty, so its send moves no one; the client saved {saved.ToJsonString()}");
        }

        // The outcome only: the game runs until alice stands on the saved cell on both peers, then pauses, and the
        // paused peers must agree on where she stands. The mod walks her to the standable cell nearest the saved one
        // (RCellFinder.BestOrderedGotoDestNear), which is the saved cell itself: she stood there when it was saved, and
        // nothing has been placed on it since.
        var request = new JsonObject { ["cells"] = new JsonArray(Alice), ["jobs"] = new JsonArray(Alice) };
        await host.InvokeAsync("resume", ct);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(ArriveSeconds);
            var looks = new Looks();
            while (true)
            {
                var states = new[]
                {
                    await host.RequestAsync("state", "state", (JsonObject)request.DeepClone(), ct),
                    await client.RequestAsync("state", "state", (JsonObject)request.DeepClone(), ct),
                };
                if (states.All(st => JsonNode.DeepEquals(st["cells"]?[Alice], saved)))
                {
                    break;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    throw new CaseFailure($"alice did not reach the saved cell {saved.ToJsonString()} on both peers in {ArriveSeconds} s: "
                        + $"host {Where(states[0])}, client {Where(states[1])}");
                }

                await looks.NextAsync(ct);
            }
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }

        var evidence = new JsonObject { ["saved"] = saved, ["arrived"] = Arr(await WaitState(request)) };
        return evidence;
    }

    // Where alice stands on a peer and what she is doing, for a failure.
    private static string Where(JsonObject state)
    {
        var cell = state["cells"]?[Alice]?.ToJsonString() ?? "not spawned";
        var job = (string?)state["jobs"]?[Alice]?["def"] ?? "no job";
        return $"at {cell}, {job}";
    }

    // The client's mode toggle is scheduled and applied in the map component's next tick; both peers must switch.
    private async Task<JsonNode> AdvancedSlotAsync()
    {
        await DraftedColonistsAsync();
        await LandedAsync(() => DpGizmoAsync(client, Alice, 0, ToggleKey));
        await RunUntilModeSwitchedAsync();
        // The panel's slots count from 0; the one labelled 3 is slot 2.
        var saved = await LandedAsync(() => DpGizmoAsync(client, Alice, 2, AssignKey));
        if ((string?)saved["gizmo"] != "Gizmo_QuadButtonPanel")
        {
            throw new CaseFailure("The client's button stayed in basic mode after the toggle: " + saved.ToJsonString());
        }

        return await SameStateAsync();
    }

    // Ctrl+1 stores the squad from the client's selection; the host's 1 must then select the same two.
    private async Task<JsonNode> SquadAsync()
    {
        await DraftedColonistsAsync();
        await Select(client, Alice, Bob);
        await LandedAsync(() => client.RequestAsync("dp squad key", "dp_squad_key", new JsonObject { ["squad"] = 1, ["control"] = true }, ct));
        // The host may have received the command without having run it yet. If the squad never comes, the case fails below.
        for (var tries = 0; tries < 20 && (await DpStateAsync(host))["squads"]?["1"] == null; tries++)
        {
            await Task.Delay(250, ct);
        }

        await Select(host);
        var pressed = await host.RequestAsync("dp squad key", "dp_squad_key", new JsonObject { ["squad"] = 1, ["control"] = false }, ct);
        var states = new[] { await DpStateAsync(host), await DpStateAsync(client) };
        var differences = Acceptance.Differences(states[0], states[1], host.Role, client.Role);
        var selected = pressed["selected"]?.ToJsonString();
        if (selected != new JsonArray(Alice, Bob).ToJsonString())
        {
            differences.Add($"the host's squad 1 selected {selected}, not [\"{Alice}\",\"{Bob}\"]");
        }

        if (differences.Count > 0)
        {
            throw new CaseFailure("Defensive Positions differs: " + string.Join("; ", differences.Take(10)), Arr(states));
        }

        return Arr(states);
    }

    /// <summary>
    /// Names the first two colonists alice and bob, once a run, and drafts them from the host, so both stand idle in
    /// their drafted job (a drafted pawn on its way somewhere saves where it goes, not where it stands). The game is
    /// paused.
    /// </summary>
    private async Task DraftedColonistsAsync()
    {
        await host.InvokeAsync("pause", ct);
        if (!_named)
        {
            await NameColonistAsync(Alice, 0);
            await NameColonistAsync(Bob, 1);
            await BothHaveAsync();
            _named = true;
        }

        foreach (var pawn in new[] { Alice, Bob })
        {
            if (ReadValue((await WaitPeersAsync(null, [(pawn, Drafted)]))[0], pawn, Drafted) != "True")
            {
                await PressLabel(host, pawn, "CommandDraftLabel");
            }
        }

        await WaitPeersAsync(null, [(Alice, Drafted), (Bob, Drafted)],
            r => ReadValue(r, Alice, Drafted) == "True" && ReadValue(r, Bob, Drafted) == "True");
    }

    /// <summary>Runs the game until the client's scheduled mode switch has happened, then pauses.</summary>
    private async Task RunUntilModeSwitchedAsync()
    {
        await host.InvokeAsync("resume", ct);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((bool?)(await DpStateAsync(client))["mode_switch_scheduled"] == true)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    throw new CaseFailure("The client's mode switch stayed scheduled for 30 s of play");
                }

                await Task.Delay(250, ct);
            }
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }

        await WaitPair(p => p.All(MultiplayerAcceptance.Paused));
    }

    /// <summary>Fails naming each entry where the two peers' Defensive Positions state differs.</summary>
    private async Task<JsonNode> SameStateAsync()
    {
        await WaitPair();
        var states = new[] { await DpStateAsync(host), await DpStateAsync(client) };
        var differences = Acceptance.Differences(states[0], states[1], host.Role, client.Role);
        if (differences.Count > 0)
        {
            throw new CaseFailure("Defensive Positions differs: " + string.Join("; ", differences.Take(10)), Arr(states));
        }

        return Arr(states);
    }

    // Runs a client action that sends a synced command, and waits until both peers have received a command since, so
    // both have run it: the host gets the client's command from the server a moment after the client sends it. Any
    // command counts, as in ReplaceStuffSuite; if a background one ever lands in between, match the sync method instead.
    private async Task<JsonObject> LandedAsync(Func<Task<JsonObject>> act)
    {
        var before = (await WaitPair()).Select(v => (int?)v["received_commands"] ?? 0).ToArray();
        var result = await act();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var pair = new[] { await host.SnapshotAsync(ct), await client.SnapshotAsync(ct) };
            var missing = new[] { host.Role, client.Role }.Where((_, i) => ((int?)pair[i]["received_commands"] ?? 0) <= before[i]).ToList();
            if (missing.Count == 0)
            {
                return result;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new CaseFailure($"The client's command was not received by the {string.Join(" and the ", missing)} in 30 s");
            }

            await Task.Delay(250, ct);
        }
    }

    private Task<JsonObject> DpStateAsync(Peer peer)
    {
        return peer.EventAsync("dp state", "dp_state", ct);
    }

    private Task<JsonObject> DpGizmoAsync(Peer peer, string thing, int slot, string? optionKey = null, string? click = null)
    {
        var request = new JsonObject { ["thing"] = thing, ["slot"] = slot, ["option_key"] = optionKey, ["click"] = click };
        return peer.RequestAsync("dp gizmo", "dp_gizmo", request, ct);
    }
}
