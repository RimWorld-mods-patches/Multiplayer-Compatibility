using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// TD Find Lib's auto-refresh, as Ctrl F starts it from its list: a game component remakes each registered search every
/// 60 ticks, inside the game tick, on the peer that registered it only. A search reads needs, health and stats, the
/// last through stat and room caches, so a refresh on one peer can make that peer's simulation drift. Permanent
/// refreshers are saved with the game. Compat has no patch for either mod. The suite records desync traces, so a
/// desync names the diverging frame.
/// </summary>
internal sealed class FindLibRefreshSuite : CompatSuite
{
    // A day, run fast.
    private const int DayTicks = 60000;

    private const string Speed = "Ultrafast";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "find-lib-refresh",
        "Continuous Ctrl F searches on one peer do not desync the game",
        [
            new("memegoddess.tdsbugfixes", "TDS Bug Fixes - Continued",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3529433984"),
            new("memegoddess.tdfindlib", "TD Find Lib - Continued",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3529443295"),
            new("memegoddess.ctrlf", "Ctrl F - Continued",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3529520961"),
            Compat,
        ],
        (h, c, t) => new FindLibRefreshSuite(h, c, t));

    private bool _colony;

    public FindLibRefreshSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "TDF";

    // Compat has no patch for either mod, so it logs no initialization for them.
    protected override string[] CompatFor => [];

    protected override bool ResyncAfterFailure => true;

    protected override bool DesyncTraces => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("TDF01", "The client refreshes searches over needs, health and rooms continuously while the colony works a day",
                () => AttributedAsync(ClientRefreshAsync)),
            new("TDF02", "The host saves with permanent refreshers and the client joins again", () => AttributedAsync(PermanentAsync)),
        ];
    }

    private async Task<JsonNode> ClientRefreshAsync()
    {
        await ColonyAsync();
        var started = await client.RequestAsync("ctrlf refresh", "ctrlf_refresh", new JsonObject(), ct);
        var hostBefore = await host.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var start = (int)(await host.SnapshotAsync(ct))["game_tick"]!;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var ran = await RunPairUntil(p => p.All(s => (int?)s["game_tick"] >= (start + DayTicks)), timeoutSeconds: 2400, speed: Speed);
        var seconds = (int)clock.Elapsed.TotalSeconds;
        var clientAfter = await client.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var hostAfter = await host.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var evidence = new JsonObject
        {
            ["started"] = started.DeepClone(),
            ["host_before"] = hostBefore.DeepClone(),
            ["client_after"] = clientAfter.DeepClone(),
            ["host_after"] = hostAfter.DeepClone(),
            ["ran"] = Arr(ran),
            ["day_real_seconds"] = seconds,
        };

        // The case means something only if the client's searches kept remaking in the tick and the host had none.
        var refreshers = clientAfter["refreshers"] as JsonArray ?? [];
        var stale = refreshers.Where(r => (int?)r?["last_remake_tick"] < (start + DayTicks - 120)).Select(r => (string?)r?["name"]).ToList();
        if (refreshers.Count != 3 || stale.Count > 0 || (hostAfter["refreshers"] as JsonArray)?.Count != 0)
        {
            throw new CaseFailure($"The refresh did not run as set up: client refreshers {refreshers.ToJsonString()}, "
                + $"host {hostAfter["refreshers"]?.ToJsonString()}", evidence);
        }

        return evidence;
    }

    private async Task<JsonNode> PermanentAsync()
    {
        await ColonyAsync();
        var started = await host.RequestAsync("ctrlf refresh", "ctrlf_refresh", new JsonObject { ["permanent"] = true }, ct);
        var permanent = (started["refreshers"] as JsonArray ?? []).Count(r => (bool?)r?["permanent"] == true);
        if (permanent != 3)
        {
            throw new CaseFailure($"The host has {permanent} permanent refreshers, not 3: {started.ToJsonString()}");
        }

        var join = await WarmJoinAsync();
        var hostAfter = await host.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var clientAfter = await client.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var start = (int)(await host.SnapshotAsync(ct))["game_tick"]!;
        var ran = await RunPairUntil(p => p.All(s => (int?)s["game_tick"] >= (start + 5000)), timeoutSeconds: 300, speed: Speed);
        var evidence = new JsonObject
        {
            ["started"] = started.DeepClone(),
            ["join"] = join,
            ["host_after_join"] = hostAfter.DeepClone(),
            ["client_after_join"] = clientAfter.DeepClone(),
            ["ran"] = Arr(ran),
        };

        // No desync either way; a refresher that does not survive the save is TD Find Lib's own bug, reported here.
        var hostCount = (hostAfter["refreshers"] as JsonArray)?.Count;
        var clientCount = (clientAfter["refreshers"] as JsonArray)?.Count;
        if (hostCount != clientCount)
        {
            throw new CaseFailure($"After the join the host has {hostCount} refreshers and the client {clientCount}", evidence);
        }

        // TD Find Lib's own bug, which no compat change can fix: it saves the refreshers as a list but loads them as a
        // group, whose ExposeData looks for a <searches> node the save does not have, so both games load none. Both stay
        // equal, so there is nothing to desync; the evidence keeps the finding.
        if (hostCount != 3)
        {
            // The join point is saved in memory, so the save itself cannot be read; its errors, one per refresher, show
            // that it went through them.
            evidence["finding"] = $"TD Find Lib: the host saved {permanent} permanent refreshers, and both peers loaded {hostCount} "
                + "(it saves them as a list but loads a group, whose ExposeData needs a <searches> node)";
        }

        return evidence;
    }

    // Beds, whose surgery factor reads their room, and goods to haul, once per run.
    private async Task ColonyAsync()
    {
        if (_colony)
        {
            return;
        }

        await Spawn(("tdf bed a", "Bed"), ("tdf bed b", "Bed"), ("tdf steel", "Steel"), ("tdf wood", "WoodLog"));
        _colony = true;
    }
}
