using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-323: nice to have with the next update of this suite: wait and pause in one request
// (RunUntilStoppedAsync). Don't run the suite only for this.
/// <summary>
/// The player's default mod list through a working day with the client leaving and joining again three times, at
/// points drawn from a fixed seed: each join is a warm join, so the host saves and reloads and the client loads the join
/// point mid-day. The day fails at the first desync. Nuzzle Me keeps its petting cooldowns in an unsaved static that a
/// load clears; the evidence records them on both peers around each join, a known difference that does not reach the
/// simulation.
/// </summary>
internal sealed class WarmJoinSuite : CompatSuite
{
    private const int DayTicks = 60000;

    private const int Joins = 3;

    private const int Seed = 30;

    private const string Speed = "Ultrafast";

    private const string HareMeat = "Meat_Hare";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "warm-join",
        "A working colony on the default mod list survives three mid-day rejoins without a desync",
        DefaultModsSuite.Definition.Mods,
        (h, c, t) => new WarmJoinSuite(h, c, t));

    public WarmJoinSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "WJ";

    // default-mods checks compat's initialization on this list; this suite checks the day.
    protected override string[] CompatFor => [];

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("WJ01", "The colony works a day while the client rejoins three times at seeded points", () => AttributedAsync(DayAsync)),
        ];
    }

    private async Task<JsonNode> DayAsync()
    {
        var setup = await ColonyAsync();
        var start = (int)(await host.SnapshotAsync(ct))["game_tick"]!;
        var points = Points(start);
        // The butcher's bill first, watched at normal speed: hungry colonists eat the raw meat within hours, so it is
        // counted as soon as the corpse is gone.
        // Until the meat appears: the corpse also leaves the map while a pawn carries it to the spot.
        var butchered = await RunUntil(i => (((int?)i["counts"]?[HareMeat] ?? 0) > 0) || ((int)i["tick"]! >= (start + 10000)), [HareMeat], 600);
        var meatAfterButcher = (int?)butchered[0]["counts"]?[HareMeat] ?? 0;
        var joins = new JsonArray();
        var meatSeen = new List<int> { meatAfterButcher };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var point in points)
        {
            await RunPairUntil(p => p.All(s => (int?)s["game_tick"] >= point), timeoutSeconds: 900, speed: Speed);
            var meatHere = (int?)(await WaitInspect(count: [HareMeat]))[0]["counts"]?[HareMeat] ?? 0;
            meatSeen.Add(meatHere);
            var before = await CooldownsAsync();
            var join = await WarmJoinAsync();
            joins.Add(new JsonObject
            {
                ["point"] = point,
                ["real_seconds"] = (int)clock.Elapsed.TotalSeconds,
                ["join"] = join,
                ["nuzzle_before"] = before,
                ["nuzzle_after"] = await CooldownsAsync(),
            });
        }

        await RunPairUntil(p => p.All(s => (int?)s["game_tick"] >= (start + DayTicks)), timeoutSeconds: 900, speed: Speed);
        var end = await WaitInspect(count: [HareMeat]);
        var evidence = new JsonObject
        {
            ["seed"] = Seed,
            ["start"] = start,
            ["points"] = new JsonArray(points.Select(p => (JsonNode)p).ToArray()),
            ["setup"] = setup,
            ["joins"] = joins,
            ["day_real_seconds"] = (int)clock.Elapsed.TotalSeconds,
            ["end"] = Arr(end),
            ["nuzzle_note"] = "Nuzzle Me's cooldowns are an unsaved static cleared when a game loads: a warm join loads both "
                + "games, so both lose them alike. They are read only by the pet menu, not the simulation.",
        };

        // The day counts as a working one only if the work got done; say which did not.
        var steelBefore = Pos(setup, "wj steel");
        var shelf = Pos(setup, "wj shelf");
        var steelAfter = Pos(end[0], "wj steel");
        var undone = new List<string>();
        // The product, not the corpse's absence: a corpse can also be hauled away or eaten.
        meatSeen.Add((int?)end[0]["counts"]?[HareMeat] ?? 0);
        var meat = meatSeen.Max();
        if (meat == 0)
        {
            undone.Add($"the hare was not butchered (no {HareMeat}; the corpse is {(Spawned(end[0], "wj hare") ? "still there" : "gone")})");
        }

        if (Spawned(end[0], "wj wall"))
        {
            undone.Add("the wall frame was not built");
        }

        if (Spawned(end[0], "wj dirt"))
        {
            undone.Add("the dirt was not cleaned");
        }

        if (steelAfter == null || steelAfter == steelBefore || shelf == null
            || Math.Abs(steelAfter.Value.X - shelf.Value.X) > 1 || Math.Abs(steelAfter.Value.Z - shelf.Value.Z) > 1)
        {
            undone.Add($"the steel was not hauled to the shelf (at {steelAfter}, shelf at {shelf})");
        }

        evidence["hare_meat_at_points"] = new JsonArray(meatSeen.Select(m => (JsonNode)m).ToArray());
        evidence["undone"] = new JsonArray(undone.Select(u => (JsonNode)u).ToArray());
        if (undone.Count > 0)
        {
            throw new CaseFailure($"No desync through the day and its {Joins} rejoins, but the colony did not work: {string.Join("; ", undone)}",
                evidence);
        }

        return evidence;
    }

    // A named thing's cell in an inspect, from its saved XML.
    private static (int X, int Z)? Pos(JsonNode? inspected, string name)
    {
        var saved = (string?)inspected?["things"]?[name]?["saved"];
        var match = saved == null ? null : System.Text.RegularExpressions.Regex.Match(saved, @"<pos>\((-?\d+), -?\d+, (-?\d+)\)</pos>");
        return match is { Success: true } ? (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value)) : null;
    }

    // Three join points from the seed, in the day's middle, at least 5000 ticks apart.
    private static List<int> Points(int start)
    {
        var random = new Random(Seed);
        while (true)
        {
            var points = Enumerable.Range(0, Joins).Select(_ => start + random.Next(5000, 55000)).OrderBy(p => p).ToList();
            if (points.Zip(points.Skip(1), (a, b) => b - a).All(gap => gap >= 5000))
            {
                return points;
            }
        }
    }

    private async Task<JsonObject> CooldownsAsync()
    {
        return new JsonObject
        {
            ["host"] = (await host.RequestAsync("nuzzle cooldowns", "nuzzle_cooldowns", new JsonObject(), ct)).DeepClone(),
            ["client"] = (await client.RequestAsync("nuzzle cooldowns", "nuzzle_cooldowns", new JsonObject(), ct)).DeepClone(),
        };
    }

    // Work for the day: a butcher with a bill and corpses, steel to haul to a shelf, a wall frame with its materials, and
    // dirt to clean, all next to the colony.
    private async Task<JsonNode> ColonyAsync()
    {
        await host.InvokeAsync("pause", ct);
        // The spot last and on its own: a building spawned over a spot wipes it.
        await Spawn(("wj shelf", "Shelf"), ("wj steel", "Steel"), ("wj dirt", "Filth_Dirt"));
        await SpawnFrames(5, ("wj wall", "Wall"));
        await Spawn(("wj butcher spot", "ButcherSpot"));
        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = "wj butcher", ["near"] = "wj butcher spot", ["work"] = new JsonArray("Cooking"), ["only"] = true, ["joy"] = 1,
        }, ct);
        await host.RequestAsync("spawn rotting", "spawned", new JsonObject
        {
            ["name"] = "wj hare", ["near"] = "wj butcher spot", ["distance"] = 2, ["rot"] = 0f, ["kind"] = "Hare", ["count"] = 1,
        }, ct);
        await host.RequestAsync("add bill", "bill_added", new JsonObject
        {
            ["on"] = "wj butcher spot", ["recipe"] = "ButcherCorpseFlesh", ["pawn"] = "wj butcher",
        }, ct);
        await host.RequestAsync("storage", "storage_set", new JsonObject { ["on"] = "wj shelf", ["allow"] = "Steel", ["priority"] = "Important" }, ct);
        var inspected = await WaitInspect(i => Spawned(i, "wj butcher") && Spawned(i, "wj hare"));
        return inspected[0].DeepClone();
    }
}
