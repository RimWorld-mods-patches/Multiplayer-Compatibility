using System.Text.Json.Nodes;

namespace LiveTests.Runner;

internal sealed class RunAndGunSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "run-and-gun", "RunAndGun: fire while moving",
        [
            HugsLib,
            // The ranked original stops at 1.5. Continued has its own package and patch.
            new("roolo.RunAndGun", "RunAndGun",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=1204108550", AnyGameVersion: true),
            Compat,
        ],
        (h, c, t) => new RunAndGunSuite(h, c, t));

    protected override string Prefix => "RAG";
    protected override string[] CompatFor => ["roolo.runandgun"];
    protected override bool ResyncAfterFailure => true;
    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("RAG01", "Client changes firing mode and keeps it after rejoining", ToggleAsync),
        new("RAG02", "Client orders a move past a stationary enemy", ShootAsync),
        new("RAG04", "Client raises the movement penalty in HugsLib's settings window; a move while firing stays the same for both", PenaltyAsync) { NeedsWindow = true },
        new("RAG05", "Client forbids the gunner's weapon in the window; firing goes off for both, also after a rejoin",
            () => WithOrdinaryPauseAsync(ForbidAsync)) { NeedsWindow = true },
        new("RAG06", "Client resets all settings in the window; both have the defaults and the gunner may fire again", ResetAsync) { NeedsWindow = true },
        new("RAG03", "Panic re-enables firing with the shared game random stream", PanicAsync),
        new("RAG07", "Client leaves after a change: its settings and its file are its own again, and the game's return as it rejoins", OwnSettingsAsync) { NeedsWindow = true },
    ];

    private const string Revolver = "Gun_Revolver";

    private static JsonNode Settings(JsonObject r) => r["state"]!["rag_settings"]!;

    private Task<JsonObject> UseWindowAsync(params string[] steps) => UseSettingsAsync(client, "roolo.RunAndGun",
        steps.Select(s => (s, (JsonNode)true)).ToArray(), window: "RunAndGun");

    // The mod's settings must be the same on both peers, and what the case expects.
    private Task<JsonObject[]> CheckSettings(Func<JsonNode, bool> expected) =>
        WaitPeersAsync(new JsonObject { ["rag_settings"] = new JsonObject() }, [], r => expected(Settings(r)));

    private static bool Forbids(JsonNode settings, string weapon) =>
        settings["forbidden"] is JsonArray list && list.Any(w => (string?)w == weapon);

    private static JsonNode State(JsonObject r) => r["state"]!["rag"]!;

    private Task<JsonObject[]> Check(bool? enabled) =>
        WaitPeersAsync(new JsonObject { ["rag"] = new JsonObject() }, [],
            r => (enabled == null || (bool?)State(r)["enabled"] == enabled) &&
                 (bool?)State(r)["drafted"] == true && (bool?)State(r)["fire"] == true);

    private async Task<JsonNode> ToggleAsync()
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = "gunner", ["violent"] = true, ["weapon"] = "Gun_Revolver",
        }, ct);
        await BothHaveAsync();
        await host.RequestAsync("rag range", "range", new JsonObject(), ct);
        await BothHaveAsync();
        await client.RequestAsync("draft", "draft", new JsonObject { ["pawn"] = "gunner", ["drafted"] = true }, ct);
        var initial = await Check(null);
        if ((bool)State(initial[0])["enabled"]!)
            await PressLabel(client, "gunner", "RG_Action_Enable_Label");
        var before = await Check(false);
        await PressLabel(client, "gunner", "RG_Action_Enable_Label");
        var after = await Check(true);
        // The mod saves isEnabled on the pawn. Reload the host's save before using it.
        var join = await WarmJoinAsync();
        return new JsonArray(Arr(before), Arr(after), join, Arr(await Check(true)));
    }

    private async Task<JsonNode> ShootAsync()
    {
        var before = State((await Check(true))[0]);
        await client.RequestAsync("rag move", "moving", new JsonObject(), ct);
        // The stop comes at most 14 ticks after the shot, and the revolver's cooldown, in which it still aims, lasts 96.
        await RunAndStopAsync("moving shot", new JsonObject { ["within"] = 600 });
        var pair = await Check(true);
        var after = State(pair[0]);
        if ((double)after["shots"]! <= (double)before["shots"]! ||
            (int)after["x"]! <= (int)before["x"]! || (bool?)after["moving"] != true ||
            (bool?)after["aimed"] != true || (string?)before["target"] != (string?)after["target"])
            throw new CaseFailure("Expected a shot at the stationary scyther while moving", Arr(pair));
        return Arr(pair);
    }

    // Back to the start, with a scyther nobody shot at yet.
    private async Task NewRangeAsync()
    {
        await host.RequestAsync("rag range", "range", new JsonObject(), ct);
        await BothHaveAsync();
    }

    private async Task<JsonNode> PenaltyAsync()
    {
        await NewRangeAsync();
        var before = State((await Check(true))[0]);
        // One click is one percent, from the default of 10. The revolver is a light weapon.
        var used = await UseWindowAsync(Enumerable.Repeat("movementPenaltyLight +", 30).ToArray());
        var settings = await CheckSettings(s => (int)s["lightPenalty"]! == 40);
        await client.RequestAsync("rag move", "moving", new JsonObject(), ct);
        await RunAndStopAsync("ticks", new JsonObject { ["count"] = 200 });
        var pair = await Check(true);
        var after = State(pair[0]);
        if ((double)after["shots"]! <= (double)before["shots"]! || (int)after["x"]! <= (int)before["x"]!)
            throw new CaseFailure("The gunner did not both move and shoot in 200 ticks, so the penalty was never used", Arr(pair));
        return new JsonArray(used, Arr(settings), Arr(pair));
    }

    private async Task<JsonNode> ForbidAsync()
    {
        await NewRangeAsync();
        await Check(true);
        var used = await UseWindowAsync("button Forbid weapons", "icon " + Revolver);
        var settings = await CheckSettings(s => Forbids(s, Revolver));
        // The mod looks every 250 ticks.
        await RunAndStopAsync("ticks", new JsonObject { ["count"] = 260 });
        var off = await Check(false);
        var join = await WarmJoinAsync();
        return new JsonArray(used, Arr(settings), Arr(off), join, Arr(await CheckSettings(s => Forbids(s, Revolver))));
    }

    private async Task<JsonNode> ResetAsync()
    {
        await NewRangeAsync();
        if ((int)Settings((await CheckSettings(_ => true))[0])["accuracy"]! == 10)
        {
            await UseWindowAsync("accuracyPenalty +");
        }

        await CheckSettings(s => (int)s["accuracy"]! == 11);
        var used = await UseWindowAsync("button Reset all", "dialog");
        // The mod's own reset leaves no weapon lists until its window draws them again.
        var settings = await CheckSettings(s => (int)s["accuracy"]! == 10 && (int)s["lightPenalty"]! == 10
            && s["forbidden"] is JsonArray && !Forbids(s, Revolver) && s["heavy"] is JsonArray { Count: > 0 });
        if (!(bool)State((await Check(null))[0])["enabled"]!)
        {
            await PressLabel(client, "gunner", "RG_Action_Enable_Label");
        }

        await Check(true);
        await RunAndStopAsync("ticks", new JsonObject { ["count"] = 260 });
        return new JsonArray(used, Arr(settings), Arr(await Check(true)));
    }

    private async Task<JsonNode> OwnSettingsAsync()
    {
        var before = (JsonObject)(await client.EventAsync("rag own settings", "rag_own_settings", ct)).DeepClone();
        // The open tab is only this player's, but HugsLib keeps it in the same file.
        var used = await UseWindowAsync([.. Enumerable.Repeat("movementPenaltyHeavy +", 5), "button Set heavy"]);
        await CheckSettings(s => (int)s["heavyPenalty"]! == 45);
        await client.EventAsync("disconnect", "disconnected", ct);
        JsonObject own = [];
        await Until(async () =>
        {
            own = (JsonObject)(await client.EventAsync("rag own settings", "rag_own_settings", ct)).DeepClone();
            return (int)own["settings"]!["heavyPenalty"]! == 40;
        }, 30, "The client's own movement penalty (40) did not come back after it left");
        if ((string?)own["file"] != (string?)before["file"] || ((string)own["file"]!).Contains("<tabs>"))
            throw new CaseFailure("What the client did in the game reached its own settings file", new JsonArray(before, own));
        await client.RequestAsync("join", "join_requested", new JsonObject(), ct);
        var pair = await WaitPair(timeoutSeconds: 180);
        return new JsonArray(used, own, Arr(pair), Arr(await CheckSettings(s => (int)s["heavyPenalty"]! == 45)));
    }

    private async Task<JsonNode> PanicAsync()
    {
        await PressLabel(client, "gunner", "RG_Action_Enable_Label");
        var before = await Check(false);
        await client.RequestAsync("rag panic", "panic", new JsonObject(), ct);
        var pair = await WaitPeersAsync(new JsonObject { ["rag"] = new JsonObject() }, [],
            r => (bool?)State(r)["fleeing"] == true && (bool?)State(r)["enabled"] == true);
        if ((bool?)State(pair[0])["sharedRoll"] != true)
            throw new CaseFailure("Fleeing enabled firing, but the chance roll bypassed the game random stream", Arr(pair));
        return new JsonArray(Arr(before), Arr(pair));
    }
}
