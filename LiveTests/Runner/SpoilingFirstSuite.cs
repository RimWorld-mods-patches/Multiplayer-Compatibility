using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Butcher Spoiling First and Cook Spoiling First: a butcher or a cook picks the corpse or the food that rots first.
/// Both mods keep, in a static field the game does not save, the pick of each worker and bill for 600 ticks, keyed by
/// the worker and the bill. A client that joins mid-game starts with an empty cache, a right-click menu fills the cache
/// of the peer that opens it only, and Cook Spoiling First reuses a pick without checking it still exists. Compat has
/// no patch for either mod.
/// </summary>
internal sealed class SpoilingFirstSuite : CompatSuite
{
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

    // Compat has no patch for either mod, so it logs no initialization for them.
    protected override string[] CompatFor => [];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("SF01", "After a warm join, the butcher picks the same corpse on both peers", ButcherAfterWarmJoinAsync),
            new("SF02", "After a warm join, the cook picks the same food on both peers", CookAfterWarmJoinAsync),
            new("SF03", "After the client opens the stove's right-click menu, the cook picks the same food on both peers",
                CookAfterRightClickAsync),
            new("SF04", "A cook whose cached food is destroyed logs no error and picks the same food on both peers",
                CookAfterDestroyAsync),
        ];
    }

    // The host's cache is warm when the client leaves; a corpse that rots sooner is spawned while the client is away.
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
        var state = Jobs(worker);
        // The first pick fills both peers' caches; the worker then works it.
        var first = Pick(await RunUntilStateAsync(state, r => Pick(r, worker, station) != null, WorkSeconds), worker, station);
        var warm = await WaitPeersAsync(state, []);
        var sooner = await spawn("sooner " + n, station, 6, 0.8f);
        var join = await WarmJoinAsync();
        var next = await RunUntilStateAsync(state, r => Pick(r, worker, station) is { } p && p != first, WorkSeconds);
        var after = await WaitPeersAsync(state, []);
        return new JsonObject
        {
            ["first"] = first, ["warm"] = Arr(warm), ["sooner"] = sooner.DeepClone(), ["warm_join"] = join,
            ["next"] = Pick(next, worker, station), ["after"] = Arr(after),
        };
    }

    // The menu asks the work giver for a job, which runs the ingredient search on the client only and fills its cache.
    // Food that rots sooner then appears; within the cache's 600 ticks the client's cook keeps the cached pick.
    private async Task<JsonNode> CookAfterRightClickAsync()
    {
        var (cook, stove) = await KitchenAsync(3, "ElectricStove", "CookMealSimple", Potatoes,
            (name, near, distance, rot) => SpawnRottingAsync(name, near, distance, rot, def: Potatoes));
        await Select(client, cook);
        var menu = await OpenRightClickMenu(client, stove);
        await Select(client);
        var sooner = await SpawnRottingAsync("sooner 3", stove, 6, 0.8f, def: Potatoes);
        var state = Jobs(cook);
        var picked = await RunUntilStateAsync(state, r => Pick(r, cook, stove) != null, WorkSeconds);
        var after = await WaitPeersAsync(state, []);
        return new JsonObject
        {
            ["menu"] = menu.DeepClone(), ["sooner"] = sooner.DeepClone(), ["pick"] = Pick(picked, cook, stove),
            ["after"] = Arr(after),
        };
    }

    // The cook picks the food that rots first and starts the bill; the food is destroyed, so the job ends, and the next
    // search within 600 ticks gets the destroyed stack back from the cache. Whatever the cook already carries goes too:
    // by the time the runner pauses it may have picked up part of the stack, and would otherwise cook that part without a
    // new search. So the next pick always comes from a search, and only "near 4" is left for a fresh one to find.
    private async Task<JsonNode> CookAfterDestroyAsync()
    {
        var (cook, stove) = await KitchenAsync(4, "ElectricStove", "CookMealSimple", Potatoes,
            (name, near, distance, rot) => SpawnRottingAsync(name, near, distance, rot, def: Potatoes));
        var state = Jobs(cook);
        var picked = await RunUntilStateAsync(state, r => Pick(r, cook, stove) != null, WorkSeconds);
        // "far 4" rots first, so the mod picks it; once the cook carries part of it, the job names that part instead.
        var first = Pick(picked, cook, stove);
        var offsets = Peers.ToDictionary(p => p, p => LogLength(p));
        var destroyed = await host.RequestAsync("destroy", "destroyed", new JsonObject
        {
            ["names"] = new JsonArray("far 4"), ["carried_by"] = new JsonArray(cook),
        }, ct);
        var next = await RunUntilStateAsync(state, r => Pick(r, cook, stove) is { } p && p != "far 4" && p != first, WorkSeconds);
        var after = await WaitPeersAsync(state, []);
        var errors = Peers.SelectMany(p => NewErrors(p, offsets[p]).Select(e => $"[{p.Role}] {e}")).ToList();
        if (errors.Count > 0)
        {
            throw new CaseFailure($"{errors.Count} error(s) after the cached food was destroyed: " + string.Join(" | ", errors.Take(3)));
        }

        var nextPick = Pick(next, cook, stove);
        if (nextPick != "near 4")
        {
            throw new CaseFailure($"After far 4 was destroyed the cook picked {nextPick}, not the only food left, near 4");
        }

        return new JsonObject
        {
            ["picked"] = Job(picked, cook), ["destroyed"] = destroyed.DeepClone(), ["next"] = nextPick, ["after"] = Arr(after),
        };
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

    // The first ingredient of the worker's bill job at the station: still queued, or the one it carries now.
    private static string? Pick(JsonObject report, string worker, string station)
    {
        var job = (report["state"] ?? report)["jobs"]?[worker];
        if (((string?)job?["def"] != "DoBill") || ((string?)job?["targets"]?[0] != station))
        {
            return null;
        }

        var queued = (job?["queue_b"] as JsonArray)?.FirstOrDefault();
        return (string?)queued ?? (string?)(job?["targets"] as JsonArray)?.ElementAtOrDefault(1);
    }

    // The worker's job in a state report, for the evidence: its def, targets and queue.
    private static JsonNode? Job(JsonObject report, string worker)
    {
        return ((report["state"] ?? report)["jobs"]?[worker])?.DeepClone();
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
