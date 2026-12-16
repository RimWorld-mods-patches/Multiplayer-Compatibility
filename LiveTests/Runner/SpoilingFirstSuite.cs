using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Butcher Spoiling First and Cook Spoiling First: a butcher or a cook picks the corpse or the food that rots first.
/// Both mods keep, in a static field the game does not save, the pick of each worker and bill for 600 ticks, keyed by
/// the worker and the bill. A client that joins mid-game starts with an empty cache, but the join point reloads the
/// host's game, whose new worker and bill objects no longer match the keys, so both peers search afresh. A right-click
/// menu fills the cache of the peer that opens it only, and Cook Spoiling First reuses a pick without checking it
/// still exists. In multiplayer compat keeps searches from the interface out of the cache, and drops a cook's cached
/// pick that is gone. The cases judge each peer's own ingredient searches, logged with their tick and where the pick
/// came from, and each makes its worker search again within the 600 ticks.
/// </summary>
internal sealed class SpoilingFirstSuite : CompatSuite
{
    // How long the mods answer a worker's searches with its cached pick.
    private const int CacheTicks = 600;

    // Wall-clock seconds a case lets a worker reach a pick at normal speed.
    private const int WorkSeconds = 180;

    private const string Powered = "PowerComp.PowerOn";

    private const string Potatoes = "RawPotatoes";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "spoiling-first",
        "Butcher and Cook Spoiling First: the same pick on both peers after a warm join and a right-click menu",
        [
            // Both mods list RimWorld 1.6 only; the game loads their 1.6 folder.
            new("dogard.butcherspoilingfirst", "Butcher Spoiling First",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3603496749", AnyGameVersion: true),
            new("dogard.cookspoilingfirst", "Cook Spoiling First",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3613496333", AnyGameVersion: true),
            Compat,
        ],
        (h, c, t) => new SpoilingFirstSuite(h, c, t));

    public SpoilingFirstSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "SF";

    protected override string[] CompatFor => ["dogard.butcherspoilingfirst", "dogard.cookspoilingfirst"];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("SF01",
                "After a warm join, the butcher's next search within the cache's 600 ticks picks the same corpse on both peers",
                ButcherAfterWarmJoinAsync),
            new("SF02",
                "After a warm join, the cook's next search within the cache's 600 ticks picks the same food on both peers",
                CookAfterWarmJoinAsync),
            new("SF03", "After the client opens the stove's right-click menu, the cook picks the same food on both peers",
                CookAfterRightClickAsync),
            new("SF04", "A cook whose cached food is destroyed logs no error and picks the same food on both peers",
                CookAfterDestroyAsync),
        ];
    }

    // The first pick fills both peers' caches. The worker's job is ended after the warm join, so it searches again
    // within the cache's 600 ticks with food or a corpse that rots sooner on the map: a peer that kept the first pick in
    // its cache answers with it, a peer whose cache is empty picks the sooner one. The warm join reloads the host's game
    // too, and the mods key their caches by the worker and bill objects, which a reload makes anew.
    private Task<JsonNode> ButcherAfterWarmJoinAsync()
    {
        return AfterWarmJoinAsync(1, "ButcherSpot", "ButcherCorpseFlesh", "Corpse_Hare", (name, near, distance, rot) =>
            SpawnRottingAsync(name, near, distance, rot, kind: "Hare"));
    }

    private Task<JsonNode> CookAfterWarmJoinAsync()
    {
        return AfterWarmJoinAsync(2, "ElectricStove", "CookMealSimple", Potatoes, (name, near, distance, rot) =>
            SpawnRottingAsync(name, near, distance, rot, def: Potatoes));
    }

    private async Task<JsonNode> AfterWarmJoinAsync(int n, string bench, string recipe, string ingredient,
        Func<string, string, int, float, Task<JsonObject>> spawn)
    {
        var (worker, station) = await KitchenAsync(n, bench, recipe, ingredient, spawn);
        var first = await NextSearchAsync(await CheckpointAsync(), worker);
        RequireSamePick(first, "far " + n, "first");
        var sooner = await spawn("sooner " + n, station, 6, 0.8f);
        var join = await WarmJoinAsync();
        var step = await CheckpointAsync();
        var ended = await host.RequestAsync("end job", "job_ended", new JsonObject { ["pawn"] = worker }, ct);
        var next = await NextSearchAsync(step, worker);
        var evidence = new JsonObject
        {
            ["first"] = Arr(first), ["sooner"] = sooner.DeepClone(), ["warm_join"] = join, ["ended"] = ended.DeepClone(),
            ["next"] = Arr(next),
        };
        RequireInWindow(first, next, "the first pick", evidence);
        if (Pick(next[0]) != Pick(next[1]))
        {
            throw new CaseFailure($"After the warm join the peers picked differently: the host {Describe(next[0])}, the "
                + $"client {Describe(next[1])}", evidence);
        }

        RequireSamePick(next, "sooner " + n, "after the warm join", evidence);
        evidence["after"] = Arr(await WaitPeersAsync(Jobs(worker), []));
        return evidence;
    }

    // The menu asks the work giver for a job, which runs the ingredient search on the client only and fills its cache
    // with the stove's food at the menu's tick. Food that rots sooner then appears; the cook's next search, within the
    // cache's 600 ticks, gets the cached pick on the client and the sooner food on the host.
    private async Task<JsonNode> CookAfterRightClickAsync()
    {
        var (cook, stove) = await KitchenAsync(3, "ElectricStove", "CookMealSimple", Potatoes,
            (name, near, distance, rot) => SpawnRottingAsync(name, near, distance, rot, def: Potatoes));
        var menuTail = new LogTail(client.LogPath);
        await Select(client, cook);
        var menu = await OpenRightClickMenu(client, stove);
        await Select(client);
        var menuSearch = await MenuSearchAsync(menuTail, cook);
        var sooner = await SpawnRottingAsync("sooner 3", stove, 6, 0.8f, def: Potatoes);
        var spawnTick = (int?)(await host.SnapshotAsync(ct))["game_tick"];
        var next = await NextSearchAsync(await CheckpointAsync(), cook);
        var evidence = new JsonObject
        {
            ["menu"] = menu.DeepClone(), ["menu_search"] = menuSearch.DeepClone(), ["sooner"] = sooner.DeepClone(),
            ["spawn_tick"] = spawnTick, ["next"] = Arr(next),
        };
        RequireInWindow([menuSearch, menuSearch], next, "the menu", evidence);
        if (Pick(next[0]) != Pick(next[1]))
        {
            throw new CaseFailure($"The cook picked differently after the client's menu at tick {Tick(menuSearch)}: the host "
                + $"{Describe(next[0])}, the client {Describe(next[1])}", evidence);
        }

        RequireSamePick(next, "sooner 3", "after the menu", evidence);
        evidence["after"] = Arr(await WaitPeersAsync(Jobs(cook), []));
        return evidence;
    }

    // The cook picks the food that rots first and starts the bill; the food is destroyed, and what the cook carries of
    // it, so the job ends and the cook searches again within the cache's 600 ticks. Only "near 4" is left for a fresh
    // search to find; the cache answers with the destroyed stack.
    private async Task<JsonNode> CookAfterDestroyAsync()
    {
        var (cook, stove) = await KitchenAsync(4, "ElectricStove", "CookMealSimple", Potatoes,
            (name, near, distance, rot) => SpawnRottingAsync(name, near, distance, rot, def: Potatoes));
        var first = await NextSearchAsync(await CheckpointAsync(), cook);
        RequireSamePick(first, "far 4", "first");
        var offsets = Peers.ToDictionary(p => p, p => LogLength(p));
        var step = await CheckpointAsync();
        var destroyed = await host.RequestAsync("destroy", "destroyed", new JsonObject
        {
            ["names"] = new JsonArray("far 4"), ["carried_by"] = new JsonArray(cook),
        }, ct);
        var next = await NextSearchAsync(step, cook);
        var evidence = new JsonObject { ["first"] = Arr(first), ["destroyed"] = destroyed.DeepClone(), ["next"] = Arr(next) };
        RequireInWindow(first, next, "the first pick", evidence);
        var stale = next.Where(s => Pick(s) == "far 4").ToList();
        if (stale.Count > 0)
        {
            throw new CaseFailure($"After far 4 was destroyed the cook picked it again: the host {Describe(next[0])}, "
                + $"the client {Describe(next[1])}", evidence);
        }

        RequireSamePick(next, "near 4", "after far 4 was destroyed", evidence);
        evidence["after"] = Arr(await WaitPeersAsync(Jobs(cook), []));
        var errors = Peers.SelectMany(p => NewErrors(p, offsets[p]).Select(e => $"[{p.Role}] {e}")).ToList();
        if (errors.Count > 0)
        {
            throw new CaseFailure($"{errors.Count} error(s) after the cached food was destroyed: " + string.Join(" | ", errors.Take(3)),
                evidence);
        }

        return evidence;
    }

    // A step of a case, taken with the game paused: each peer's log from now, host first, and the host's tick. Only
    // searches at or after the tick count, so nothing logged before the step can stand in for a search after it.
    private async Task<(LogTail[] Tails, int Tick)> CheckpointAsync()
    {
        LogTail[] tails = [new LogTail(host.LogPath), new LogTail(client.LogPath)];
        return (tails, (int)(await host.SnapshotAsync(ct))["game_tick"]!);
    }

    /// <summary>
    /// Runs the game until each peer logs the worker's first ingredient search that found ingredients and that the
    /// game tick or a command ran, not a player's interface, then pauses; a search a paused command runs counts too.
    /// Returns the host's bill_search event, then the client's. Reading the search itself, rather than the worker's job
    /// once the game pauses, keeps what the case judges the same however far the game runs before it pauses.
    /// </summary>
    private async Task<JsonObject[]> NextSearchAsync((LogTail[] Tails, int Tick) step, string worker)
    {
        var tails = step.Tails;
        var found = new JsonObject?[2];
        var deadline = DateTime.UtcNow.AddSeconds(WorkSeconds);
        await host.InvokeAsync("resume", ct);
        try
        {
            while (true)
            {
                for (var i = 0; i < 2; i++)
                {
                    found[i] ??= tails[i].ReadNewLines().Select(SearchEvent)
                        .FirstOrDefault(e => e != null && (string?)e["pawn"] == worker && (bool?)e["interface"] != true
                            && (bool?)e["result"] == true && Tick(e) >= step.Tick);
                }

                if (found[0] != null && found[1] != null)
                {
                    return [found[0]!, found[1]!];
                }

                if (DateTime.UtcNow >= deadline)
                {
                    throw new CaseFailure($"{worker} searched for no ingredients in {WorkSeconds} s: host "
                        + $"{found[0]?.ToJsonString() ?? "none"}, client {found[1]?.ToJsonString() ?? "none"}");
                }

                await Task.Delay(50, ct);
            }
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }
    }

    // The search the client's right-click menu ran for the worker, with the game paused.
    private async Task<JsonObject> MenuSearchAsync(LogTail tail, string worker)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            var search = tail.ReadNewLines().Select(SearchEvent)
                .FirstOrDefault(e => e != null && (string?)e["pawn"] == worker && (bool?)e["interface"] == true);
            if (search != null)
            {
                return search;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new CaseFailure($"The client's right-click menu ran no ingredient search for {worker}");
            }

            await Task.Delay(100, ct);
        }
    }

    private static JsonObject? SearchEvent(string line) =>
        Peer.ParseEvent(line) is JsonObject e && (string?)e["phase"] == "bill_search" ? e["data"]?.AsObject() : null;

    private static string? Pick(JsonObject search) => (string?)search["pick"];

    private static int Tick(JsonObject search) => (int)search["tick"]!;

    // A search for a failure message: the pick, the tick and where the pick came from.
    private static string Describe(JsonObject search) => (string?)search["source"] == "cache"
        ? $"got {Pick(search)} at tick {Tick(search)} from its cache, picked there at tick {(int?)search["cached_at"]}"
        : $"picked {Pick(search)} at tick {Tick(search)} ({(string?)search["source"]})";

    // The cache answers for 600 ticks after a fresh search. A later search finds afresh on every peer, so the case
    // could not tell a fix from a missed window: it fails instead.
    private static void RequireInWindow(JsonObject[] cached, JsonObject[] next, string what, JsonObject? evidence = null)
    {
        for (var i = 0; i < 2; i++)
        {
            var ticks = Tick(next[i]) - Tick(cached[i]);
            if (ticks >= CacheTicks)
            {
                throw new CaseFailure($"The case missed the cache's window: the {(i == 0 ? "host" : "client")} searched "
                    + $"{ticks} ticks after {what} (tick {Tick(cached[i])}), not within {CacheTicks}", evidence);
            }
        }
    }

    private static void RequireSamePick(JsonObject[] searches, string expected, string when, JsonObject? evidence = null)
    {
        if (searches.Any(s => Pick(s) != expected))
        {
            throw new CaseFailure($"The {when} pick is not {expected}: the host {Describe(searches[0])}, the client "
                + Describe(searches[1]), evidence ?? new JsonObject { ["searches"] = Arr(searches) });
        }
    }

    // A workbench with a bill only a new cooking colonist does, taking only the case's own ingredient, near food or a corpse that keeps fresh and far from one
    // that rots sooner: the mods pick the far one, where the game alone picks the nearest. The game stays paused.
    private async Task<(string Worker, string Station)> KitchenAsync(int n, string bench, string recipe, string ingredient,
        Func<string, string, int, float, Task<JsonObject>> spawn)
    {
        var station = "station " + n;
        var worker = "worker " + n;
        await host.InvokeAsync("pause", ct);
        await ClearEarlierKitchensAsync(n, ingredient);
        if (bench == "ElectricStove")
        {
            // A stove spawned while paused gets power once the game runs; unpowered, it offers its cook no job.
            await SpawnPowered((station, bench));
            await host.InvokeAsync("resume", ct);
            await WaitPeersAsync(null, [(station, Powered)], r => ReadValue(r, station, Powered) == "True", 60);
            await host.InvokeAsync("pause", ct);
        }
        else
        {
            await Spawn((station, bench));
        }

        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = worker, ["near"] = station, ["work"] = new JsonArray("Cooking"), ["only"] = true, ["joy"] = 1,
        }, ct);
        await spawn("near " + n, station, 2, 0f);
        await spawn("far " + n, station, 10, 0.5f);
        await host.RequestAsync("add bill", "bill_added", new JsonObject { ["on"] = station, ["recipe"] = recipe, ["pawn"] = worker, ["only"] = ingredient }, ct);
        await WaitInspect(i => Spawned(i, worker));
        return (worker, station);
    }

    // Removes what is left of the earlier cases' fixtures, so this case's worker finds none of their food or corpses
    // and no earlier worker takes this case's. Every item of the case's ingredient goes too, named or not: a worker
    // that takes part of a stack leaves the rest behind as a new, unnamed stack. Done when a case starts rather than
    // when it ends, so a failed case's fixtures go once the session is whole again.
    private async Task ClearEarlierKitchensAsync(int n, string ingredient)
    {
        var names = Enumerable.Range(1, n - 1)
            .SelectMany(i => new[] { "station ", "worker ", "near ", "far ", "sooner " }.Select(p => (JsonNode)(p + i)))
            .ToArray();
        await host.RequestAsync("destroy", "destroyed", new JsonObject
        {
            ["names"] = new JsonArray(names), ["if_present"] = true, ["defs"] = new JsonArray(ingredient),
        }, ct);
    }

    private async Task<JsonObject> SpawnRottingAsync(string name, string near, int distance, float rot, string? def = null,
        string? kind = null)
    {
        var request = new JsonObject
        {
            ["name"] = name, ["near"] = near, ["distance"] = distance, ["rot"] = rot, ["def"] = def, ["kind"] = kind, ["count"] = 20,
        };
        var spawned = await host.RequestAsync("spawn rotting", "spawned", request, ct);
        await WaitInspect(i => Spawned(i, name));
        return spawned;
    }

    private static JsonObject Jobs(string worker)
    {
        return new JsonObject { ["jobs"] = new JsonArray(worker) };
    }

    private static long LogLength(Peer peer)
    {
        return File.Exists(peer.LogPath) ? new FileInfo(peer.LogPath).Length : 0;
    }

    private static IEnumerable<string> NewErrors(Peer peer, long offset)
    {
        if (!File.Exists(peer.LogPath))
        {
            return [];
        }

        using var stream = new FileStream(peer.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Seek(Math.Min(offset, stream.Length), SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        return Acceptance.LoggedErrors(reader.ReadToEnd(), []).ToList();
    }
}
