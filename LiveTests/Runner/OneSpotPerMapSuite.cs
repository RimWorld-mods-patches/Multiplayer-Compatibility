using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-304: nice to have with the next update of this suite: wait and pause in one request
// (RunAndStopAsync). Don't run the suite only for this.
/// <summary>
/// Trading Spot and Trade Ships Drop Spot allow one spot per map: a new spot's constructor destroys the old one. The
/// constructor runs when a colonist finishes the frame, in the game tick on both peers, but looks for the old spot on
/// the map each player is viewing, so with the players on different maps each peer would destroy a different spot.
/// Compat skips that lookup in multiplayer and destroys the old spot on the new spot's own map once it spawns.
/// </summary>
internal sealed class OneSpotPerMapSuite : CompatSuite
{
    private const string TradingSpot = "TradingSpot";

    private const string DropSpot = "DropSpotTradeShip";

    private const string MapB = "B";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "one-spot-per-map",
        "Trading Spot and Drop Spot keep one spot per map, with the players on different maps",
        [
            new("tradingpost.programmerlily.com", "[PL] Trading Spot",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3507108484", AnyGameVersion: true),
            new("smashphil.dropspot", "Trade Ships Drop Spot",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=1969732297", AnyGameVersion: true),
            Compat,
        ],
        (h, c, t) => new OneSpotPerMapSuite(h, c, t));

    // The second map is saved in the host's game, so a warm join after a failed case keeps it.
    private int? _mapB;

    public OneSpotPerMapSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "OS";

    protected override string[] CompatFor => ["tradingpost.programmerlily.com", "smashphil.dropspot"];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("OS01", "A trading spot finished on map A while the client views map B", () => SplitViewAsync("os1", TradingSpot)),
            new("OS02", "A drop spot finished on map A while the client views map B", () => SplitViewAsync("os2", DropSpot)),
            new("OS03", "Control: with one spot and both players on map A, a new spot replaces it on both peers", OneMapAsync),
        ];
    }

    // Host on A, client on B: the new spot on A replaces A's old spot on both peers, and B's stays. Without compat, the
    // host's game destroys A's old spot and the client's destroys B's.
    private async Task<JsonNode> SplitViewAsync(string prefix, string def)
    {
        var oldA = prefix + " a";
        var oldB = prefix + " b";
        await SpotsAsync(def, oldA, oldB);
        try
        {
            await ViewAsync(client, MapB);
            await WaitPair(p => (int?)p[1]["current_map"] == _mapB && (int?)p[0]["current_map"] != _mapB);
            await FinishFrameAsync(prefix + " new", def);
            return await CompareAsync(def, oldA, oldB, "the new spot destroyed the old one on the map each player views");
        }
        finally
        {
            await ViewAsync(client, null);
        }
    }

    private async Task<JsonNode> OneMapAsync()
    {
        await host.InvokeAsync("pause", ct);
        await ViewAsync(host, null);
        await ViewAsync(client, null);
        await WaitPair(p => p.All(v => (int?)v["current_map"] != _mapB));
        await host.RequestAsync("remove buildings", "buildings_removed", new JsonObject { ["def"] = TradingSpot }, ct);
        await host.RequestAsync("spawn", "spawned", new JsonObject { ["name"] = "os3 old", ["def"] = TradingSpot }, ct);
        await WaitInspect(i => Spawned(i, "os3 old") && (Count(i, "counts", TradingSpot) == 1), [TradingSpot]);
        await FinishFrameAsync("os3 new", TradingSpot);
        return await CompareAsync(TradingSpot, "os3 old", null, "the new spot destroyed the old one");
    }

    /// <summary>
    /// One spot of the def on each map, on both peers. Spawning a spot runs the mod's constructor too, so each is
    /// spawned while both players view its map. Any other spot of the def an earlier case left is removed first.
    /// </summary>
    private async Task SpotsAsync(string def, string onA, string onB)
    {
        await host.InvokeAsync("pause", ct);
        if (_mapB == null)
        {
            var made = await host.RequestAsync("new map", "map_created", new JsonObject { ["name"] = MapB }, ct, 180);
            _mapB = (int)made["id"]!;
            await BothHaveAsync(180);
        }

        await host.RequestAsync("remove buildings", "buildings_removed", new JsonObject { ["def"] = def }, ct);
        foreach (var (name, map) in new[] { (onB, MapB), (onA, (string?)null) })
        {
            await ViewAsync(host, map);
            await ViewAsync(client, map);
            await WaitPair(p => p.All(v => ((int?)v["current_map"] == _mapB) == (map != null)));
            await host.RequestAsync("spawn", "spawned", new JsonObject { ["name"] = name, ["def"] = def, ["map"] = map }, ct);
            // The next turn has the client look at the other map, which must not happen before its game has this spot.
            await BothHaveAsync();
        }

        var pair = await WaitInspect(i => Spawned(i, onA) && Spawned(i, onB), [def]);
        foreach (var inspected in pair)
        {
            if ((Count(inspected, "counts", def) != 1) || (CountOnB(inspected, def) != 1))
            {
                throw new CaseFailure($"setup: wanted one {def} on each map, found {Count(inspected, "counts", def)} on A and "
                    + $"{CountOnB(inspected, def)} on B: " + SpotsSummary(inspected));
            }
        }
    }

    /// <summary>
    /// A frame of the spot on map A near the colonists, with its materials delivered. The game runs until a colonist
    /// finishes it on the host, then pauses, and the client catches up.
    /// </summary>
    private async Task FinishFrameAsync(string frame, string def)
    {
        await SpawnFrames((frame, def));
        await host.InvokeAsync("resume", ct);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(120);
            var looks = new Looks();
            while (Spawned(await host.RequestAsync("inspect", "inspected", new JsonObject(), ct), frame))
            {
                if (DateTime.UtcNow >= deadline)
                {
                    throw new CaseFailure($"No colonist finished {frame} in 120 s");
                }

                await looks.NextAsync(ct);
            }
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }

        // The client runs a few ticks behind; a desync stops it, so wait for either.
        var settle = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var hostTick = (int?)(await host.SnapshotAsync(ct))["game_tick"];
            var clientSnapshot = await client.SnapshotAsync(ct);
            if (((bool?)clientSnapshot["desynced"] == true) || ((int?)clientSnapshot["game_tick"] >= hostTick))
            {
                return;
            }

            if (DateTime.UtcNow >= settle)
            {
                throw new CaseFailure($"The client did not catch up to tick {hostTick} in 30 s (at {clientSnapshot["game_tick"]})");
            }

            await Task.Delay(250, ct);
        }
    }

    /// <summary>
    /// Compares, peer by peer, whether the old spots are still spawned and how many spots of the def each map holds.
    /// Each peer is read on its own, so a desync the difference causes does not hide it. With the mod working, the new
    /// spot on map A replaced <paramref name="replaced"/>, A's old one, and <paramref name="kept"/>, B's, is still there.
    /// </summary>
    private async Task<JsonNode> CompareAsync(string def, string replaced, string? kept, string why)
    {
        var request = new JsonObject { ["count"] = new JsonArray(def) };
        var pair = new[]
        {
            await host.RequestAsync("inspect", "inspected", (JsonObject)request.DeepClone(), ct),
            await client.RequestAsync("inspect", "inspected", (JsonObject)request.DeepClone(), ct),
        };
        var desynced = new[] { await host.SnapshotAsync(ct), await client.SnapshotAsync(ct) }.Any(s => (bool?)s["desynced"] == true);
        var spots = kept == null ? new[] { replaced } : new[] { replaced, kept };
        var differences = new List<string>();
        foreach (var spot in spots)
        {
            if (Spawned(pair[0], spot) != Spawned(pair[1], spot))
            {
                differences.Add($"{spot}: host {State(pair[0], spot)}, client {State(pair[1], spot)}");
            }
        }

        if (Count(pair[0], "counts", def) != Count(pair[1], "counts", def))
        {
            differences.Add($"{def} on map A: host {Count(pair[0], "counts", def)}, client {Count(pair[1], "counts", def)}");
        }

        if (CountOnB(pair[0], def) != CountOnB(pair[1], def))
        {
            differences.Add($"{def} on map B: host {CountOnB(pair[0], def)}, client {CountOnB(pair[1], def)}");
        }

        var evidence = new JsonObject { ["inspect"] = Arr(pair), ["desynced"] = desynced };
        var also = desynced ? " (Multiplayer also reported a desync)" : "";
        if (differences.Count > 0)
        {
            throw new CaseFailure(string.Join("; ", differences) + $"; {why}{also}", evidence);
        }

        if (desynced)
        {
            throw new CaseFailure("Multiplayer reported a desync, though the spots are equal on both peers", evidence);
        }

        // Equal on both peers; now the mod's own rule.
        if (Spawned(pair[0], replaced) || (Count(pair[0], "counts", def) != 1) || ((kept != null) && !Spawned(pair[0], kept)))
        {
            throw new CaseFailure($"On both peers, wanted {replaced} destroyed, one {def} on map A"
                + (kept == null ? "" : $" and {kept} kept on map B") + ": " + SpotsSummary(pair[0]), evidence);
        }

        return evidence;
    }

    private static string State(JsonObject inspected, string name)
    {
        return Spawned(inspected, name) ? "spawned" : "destroyed";
    }

    private int CountOnB(JsonObject inspected, string def)
    {
        return (int?)inspected["other_maps"]?[_mapB.ToString()!]?["counts"]?[def] ?? 0;
    }

    private static string SpotsSummary(JsonObject inspected)
    {
        return new JsonObject
        {
            ["things"] = inspected["things"]?.DeepClone(),
            ["counts"] = inspected["counts"]?.DeepClone(),
            ["other_maps"] = inspected["other_maps"]?.DeepClone(),
        }.ToJsonString();
    }

    private Task ViewAsync(Peer peer, string? map)
    {
        return peer.RequestAsync("view", "view_requested", map == null ? new JsonObject() : new JsonObject { ["map"] = map }, ct);
    }
}
