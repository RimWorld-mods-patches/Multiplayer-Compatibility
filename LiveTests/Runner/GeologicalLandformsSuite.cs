using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Geological Landforms, which replaces parts of the game's map generator: a map made during the game must be the same on
/// both peers, whatever each player looks at. Both games compute a tile's landform and generate its map by themselves.
/// Its settings, which also shape maps, are covered by the mod-settings suite.
/// </summary>
internal sealed class GeologicalLandformsSuite : CompatSuite
{
    private const string Landforms = "m00nl1ght.geologicallandforms";

    private const string Valley = "GL_Valley";

    private const string Cliff = "GL_Cliff";

    // For a difference to show as a desync.
    private const int TicksAfter = 1000;

    // Up to this size the game lets a raid only walk in from the map's edge, in one group. Several, for several entries.
    private const int RaidPoints = 100;

    private const int Raids = 3;

    private const int GenerateSeconds = 180;

    // The game is paused, so a difference stays.
    private const int CompareSeconds = 20;

    private static readonly string[] Arrivals =
        ["TraderCaravanArrival", .. Enumerable.Repeat("RaidEnemy", Raids)];

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "geological-landforms",
        "Maps with Geological Landforms' landforms, made during the game",
        [],
        (h, c, t) => new GeologicalLandformsSuite(h, c, t),
        // Not the sterile map of the other suites: it has neither landforms nor things to compare.
        startingGame: new StartingGame("geological-landforms", NoThreats: true)) with
    {
        // It asks to load before Multiplayer, which otherwise misses the types that it loads itself.
        Mods =
        [
            new(Landforms, "Geological Landforms", "https://steamcommunity.com/sharedfiles/filedetails/?id=2773943594"),
            Multiplayer,
            Compat,
        ],
    };

    public GeologicalLandformsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "GL";

    protected override string[] CompatFor => [Landforms];

    protected override bool ResyncAfterFailure => true;

    protected override bool DesyncTraces => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("GL01", "A map with a landform is generated while the client views the home map; terrain, roofs and things are equal",
                () => AttributedAsync(GenerateAsync)),
            new("GL02", "A trader caravan and raids arrive on a cliff map; their entry cells are equal",
                () => AttributedAsync(ArriveAsync)),
        ];
    }

    private async Task<JsonNode> GenerateAsync()
    {
        await host.RequestAsync("view", "view_requested", new JsonObject { ["world"] = true }, ct);
        await client.RequestAsync("view", "view_requested", [], ct);
        var home = (int)(await WaitPair(p => ((string?)p[0]["view"] == "world") && ((string?)p[1]["view"] == "map")))[1]["current_map"]!;
        var evidence = new JsonObject { ["generated"] = await MakeMapAsync("valley", Valley) };
        await RequireViewAsync(client, home);

        // The players then look at different maps while both run.
        await host.RequestAsync("view", "view_requested", new JsonObject { ["map"] = "valley" }, ct);
        evidence["after"] = await RunOnAsync("valley");
        await RequireViewAsync(client, home);
        return evidence;
    }

    private async Task<JsonNode> ArriveAsync()
    {
        // Whatever GL01 left them at.
        await Both(p => p.RequestAsync("view", "view_requested", [], ct));
        await WaitPair(p => p.All(v => (string?)v["view"] == "map"));
        var entries = new JsonArray();
        var evidence = new JsonObject { ["generated"] = await MakeMapAsync("cliff", Cliff), ["entries"] = entries };
        // Whoever walks in must be able to reach the colony.
        await host.RequestAsync("colonist", "spawned", new JsonObject { ["name"] = "settler", ["map"] = "cliff" }, ct);
        await WaitInspect(i => Spawned(i, "settler"));
        var before = await CompareMapAsync("cliff");
        foreach (var incident in Arrivals)
        {
            var fired = await FireIncident(client, incident, map: "cliff", points: RaidPoints);
            if ((bool?)fired["fired"] != true)
            {
                throw new CaseFailure($"setup: {incident} did not happen on the cliff map", evidence);
            }

            // The game is paused, so they are still where they came in.
            var after = await CompareMapAsync("cliff");
            var known = before["pawns"]!.AsObject();
            var arrived = after["pawns"]!.AsObject().Where(p => !known.ContainsKey(p.Key)).ToList();
            if (arrived.Count == 0)
            {
                throw new CaseFailure($"setup: nobody came with {incident}", evidence);
            }

            entries.Add((JsonNode)new JsonObject
            {
                ["incident"] = incident,
                ["pawns"] = new JsonObject(arrived.Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone()))),
            });
            before = after;
        }

        evidence["after"] = await RunOnAsync("cliff");
        return evidence;
    }

    // The client asks for the map, as a player who settles there.
    private async Task<JsonObject> MakeMapAsync(string name, string landform)
    {
        var made = await client.RequestAsync("landform map", "landform_map_made",
            new JsonObject { ["name"] = name, ["landform"] = landform }, ct, GenerateSeconds);
        // The host may still be generating its own.
        await WaitPair(p => p.All(v => v["maps"]!.AsArray().Any(m => (int)m!["id"]! == (int)made["id"]!)), GenerateSeconds);
        return new JsonObject { ["made"] = made.DeepClone(), ["contents"] = await CompareMapAsync(name) };
    }

    private async Task RequireViewAsync(Peer peer, int map)
    {
        var snapshot = await peer.SnapshotAsync(ct);
        if (((string?)snapshot["view"] != "map") || ((int?)snapshot["current_map"] != map))
        {
            throw new CaseFailure($"setup: the {peer.Role} no longer views map {map}, but {snapshot["view"]} {snapshot["current_map"]}");
        }
    }

    // Every map runs, not only the ones that the players look at.
    private async Task<JsonNode> RunOnAsync(string map)
    {
        await RunAndStopAsync("ticks", new JsonObject { ["count"] = TicksAfter }, "Superfast");
        var contents = await CompareMapAsync(map);
        return new JsonObject { ["clocks"] = (await host.SnapshotAsync(ct))["maps"]!.DeepClone(), ["contents"] = contents };
    }

    /// <summary>What a map holds, once it is equal on both peers. A failure names the first things that differ.</summary>
    private async Task<JsonObject> CompareMapAsync(string map)
    {
        var request = new JsonObject { ["map_contents"] = new JsonObject { ["map"] = map } };
        try
        {
            return (await WaitState(request, timeoutSeconds: CompareSeconds))[0]["map_contents"]!.DeepClone().AsObject();
        }
        catch (CaseFailure failure)
        {
            var pair = await Both(p => p.RequestAsync("state", "state", (JsonObject)request.DeepClone(), ct));
            var (ours, theirs) = (ThingsOf(pair[0]), ThingsOf(pair[1]));
            var def = ours.Select(t => t.Key).Union(theirs.Select(t => t.Key)).Order(StringComparer.Ordinal)
                .FirstOrDefault(d => !JsonNode.DeepEquals(ours[d], theirs[d]));
            if (def == null)
            {
                throw;
            }

            var things = await Both(p => p.RequestAsync("state", "state",
                new JsonObject { ["map_things"] = new JsonObject { ["map"] = map, ["def"] = def } }, ct));
            var differences = Acceptance.Differences(things[0], things[1], host.Role, client.Role);
            throw new CaseFailure($"{failure.Message}; the first {def} that differ: {string.Join("; ", differences.Take(3))}", failure.Evidence);
        }
    }

    private static JsonObject ThingsOf(JsonObject state)
    {
        return state["map_contents"]?["things"]?.AsObject() ?? [];
    }
}
