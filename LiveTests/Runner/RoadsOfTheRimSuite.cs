using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Roads of the Rim: a caravan's construction site, the road picked in the construction menu, stopping and removing it,
/// and an ally's help from the comms console. No compat patch covers the mod yet (RIMW-261), so what the client does in
/// RR01 to RR03 changes its own game only. Each case lays out its own caravan, and RR03 and RR04 a site that both peers
/// have, so a case fails for what it tests rather than for an earlier step.
/// </summary>
internal sealed class RoadsOfTheRimSuite : CompatSuite
{
    private const string ModId = "mlie.roadsoftherim";

    private const string DirtPath = "DirtPathBuilt";

    private const string DirtRoad = "DirtRoadBuilt";

    private const string Site = "site";

    private const string Negotiator = "negotiator";

    private const string CommsConsole = "console";

    private const int HourTicks = 2500;

    private const int DayTicks = 60000;

    // The day in parts, so that a difference is found near the tick where it began.
    private const int DayParts = 6;

    private const int Wood = 60;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "roads-of-the-rim",
        "Roads of the Rim's construction sites, menu, work and faction help",
        [
            new(ModId, "Roads of the Rim (Continued)", "https://steamcommunity.com/sharedfiles/filedetails/?id=2280318231"),
            Compat,
        ],
        (h, c, t) => new RoadsOfTheRimSuite(h, c, t));

    public RoadsOfTheRimSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "RR";

    // TODO RIMW-261: name the mod here once compat has a patch for it.
    protected override string[] CompatFor => [];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("RR01", "Client adds a construction site from a caravan; both peers have it with the same ID", AddSiteAsync),
            new("RR02", "Client picks a dirt path to the next tile and starts work; progress is equal for a day", BuildPathAsync) { NeedsWindow = true },
            new("RR03", "Client stops work on a site, then the host removes it", StopAndRemoveAsync),
            new("RR04", "Client asks an ally for help from the comms console; the help and its work are equal", AskForHelpAsync),
        ];
    }

    private async Task<JsonNode> AddSiteAsync()
    {
        const string caravan = "surveyors";
        await LayOutAsync(caravan);
        await PressAsync(client, caravan, "RoadsOfTheRimAddConstructionSite");
        await WaitPlayerAsync(client, "the construction menu", p => (bool)p["menu"]!);
        var added = await WaitRoadsAsync(r => Sites(r).Count == 1);

        // A menu closed without a road takes the site back.
        await client.RequestAsync("close road menu", "road_menu_closed", [], ct);
        var closed = await WaitRoadsAsync(r => Sites(r).Count == 0);
        return new JsonObject { ["added"] = Arr(added), ["closed"] = Arr(closed) };
    }

    private async Task<JsonNode> BuildPathAsync()
    {
        const string caravan = "path builders";
        await LayOutAsync(caravan);
        await PressAsync(client, caravan, "RoadsOfTheRimAddConstructionSite");
        await WaitPlayerAsync(client, "the construction menu", p => (bool)p["menu"]!);
        await DrawnAsync(client, "pick road", "road_picked", new JsonObject { ["road"] = DirtPath });
        await WaitPlayerAsync(client, "the choice of a tile", p => (bool)p["targeting"]!);
        await client.RequestAsync("plan road", "road_planned", [], ct);
        // Once the click has run, the player goes on choosing tiles from the new leg.
        await WaitPlayerAsync(client, "the choice of a next tile", p => (bool)p["targeting"]!, p => Legs(p).Count == 1);
        await client.RequestAsync("plan road", "road_planned", new JsonObject { ["done"] = true }, ct);
        var evidence = new JsonObject
        {
            ["started"] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 1 && Legs(r).Count == 1 && IsWorking(r))),
        };

        await RunTicksAsync(HourTicks);
        evidence["after an hour"] = Arr(await WaitRoadsAsync(r => Sites(r).Any(s => Left(s, "Work") < Cost(s, "Work"))));
        for (var part = 1; part <= DayParts; part++)
        {
            await RunTicksAsync(DayTicks / DayParts);
            evidence[$"after {part} of {DayParts} parts of a day"] = Arr(await WaitRoadsAsync());
        }

        // The path takes the builder three to four hours of work.
        evidence["built"] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 0 && Legs(r).Count == 0 && Built(r, DirtPath)));
        return evidence;
    }

    // Both steps run even when the first one fails, so the case reports the state of each button.
    private async Task<JsonNode> StopAndRemoveAsync()
    {
        const string caravan = "road builders";
        await LayOutAsync(caravan, DirtRoad, Wood, work: true);
        await RunTicksAsync(HourTicks);
        // A dirt path takes work alone; this road takes wood too.
        var worked = await WaitRoadsAsync(r => IsWorking(r) && WoodCarried(r) < Wood
            && Sites(r).Any(s => Left(s, "Work") < Cost(s, "Work") && Left(s, "WoodLog") < Cost(s, "WoodLog")));
        var evidence = new JsonObject { ["worked"] = Arr(worked) };
        var failures = new List<string>();

        await PressAsync(client, caravan, "RoadsOfTheRimStopWorkingOnSite");
        try
        {
            var stopped = await WaitRoadsAsync(r => !IsWorking(r));
            evidence["stopped"] = Arr(stopped);
            await RunTicksAsync(HourTicks / 5);
            evidence["idle"] = Arr(await WaitRoadsAsync(r => JsonNode.DeepEquals(Roads(r)["sites"], Roads(stopped[0])["sites"])));
        }
        catch (CaseFailure e)
        {
            failures.Add("After the client's Stop: " + e.Message);
        }

        await PressAsync(host, Site, "RoadsOfTheRimRemoveConstructionSite");
        // The site has used resources, so the mod asks the player who removes it, and no one else.
        await WaitPlayerAsync(host, "the question whether to remove the site", p => p["confirm"] is not null);
        if ((await PlayerAsync(client))["confirm"] is { } asked)
        {
            failures.Add($"The host's Cancel construction asked the client: {asked}");
        }

        await host.RequestAsync("confirm box", "box_confirmed", [], ct);
        try
        {
            evidence["removed"] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 0 && Legs(r).Count == 0));
        }
        catch (CaseFailure e)
        {
            failures.Add("After the host's Cancel construction: " + e.Message);
        }

        return failures.Count == 0 ? evidence : throw new CaseFailure(string.Join(" | ", failures), evidence);
    }

    private async Task<JsonNode> AskForHelpAsync()
    {
        // Before the site, which looks for the settlements around it only once.
        await host.RequestAsync("road ally", "road_ally", [], ct);
        await LayOutAsync("helped builders", DirtPath);
        await host.RequestAsync("colonist", "spawned", new JsonObject { ["name"] = Negotiator, ["work"] = new JsonArray("Warden") }, ct);
        await SpawnPowered((CommsConsole, "CommsConsole"));
        // The console takes a moment to get its power.
        await RunTicksAsync(120);
        await client.RequestAsync("call ally", "ally_called", new JsonObject { ["pawn"] = Negotiator, ["console"] = CommsConsole }, ct);
        await RunUntilStoppedAsync("comms dialog");
        await WaitPlayerAsync(client, "the comms dialog", p => p["comms"] is not null);
        await client.RequestAsync("comms option", "comms_option", new JsonObject { ["option_key"] = "RoadsOfTheRim_commsAskHelp" }, ct);
        await WaitPlayerAsync(client, "the list of sites", p => p["comms"] is JsonArray { Count: 2 });
        await client.RequestAsync("comms option", "comms_option", new JsonObject { ["site"] = true }, ct);
        var evidence = new JsonObject
        {
            ["asked"] = Arr(await WaitRoadsAsync(r => Sites(r).Any(s => s["help_from"] is not null) && IsHelping(r))),
        };

        // No caravan works on the site, so what gets done is the ally's work.
        await RunUntilStoppedAsync("site progress", speed: "Superfast", timeoutSeconds: 900);
        evidence["helped"] = Arr(await WaitRoadsAsync(r => Sites(r).Any(s => Left(s, "Work") < Cost(s, "Work"))));
        await RunUntilStoppedAsync("site gone", speed: "Superfast", timeoutSeconds: 900);
        evidence["built"] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 0 && Built(r, DirtPath) && !IsHelping(r)));
        return evidence;
    }

    private async Task LayOutAsync(string caravan, string? road = null, int wood = 0, bool work = false)
    {
        await host.InvokeAsync("pause", ct);
        // An earlier case's button left a player at the world.
        foreach (var peer in Peers)
        {
            await peer.RequestAsync("view", "view_requested", [], ct);
        }

        await host.RequestAsync("road layout", "road_layout", new JsonObject
        {
            ["caravan"] = caravan,
            ["road"] = road,
            ["wood"] = wood,
            ["work"] = work,
        }, ct);
        await WaitRoadsAsync(r => Roads(r)["caravans"]!.AsObject().Count == 1 && Sites(r).Count == (road == null ? 0 : 1)
            && IsWorking(r) == work);
    }

    private async Task PressAsync(Peer peer, string worldObject, string labelKey)
    {
        await peer.RequestAsync("press", "pressed", new JsonObject { ["world_object"] = worldObject, ["label_key"] = labelKey }, ct);
    }

    private async Task RunTicksAsync(int ticks)
    {
        await RunUntilStoppedAsync("ticks", new JsonObject { ["count"] = ticks }, "Ultrafast", timeoutSeconds: 1200);
    }

    // The state both peers must agree on.
    private Task<JsonObject[]> WaitRoadsAsync(Func<JsonObject, bool>? condition = null)
    {
        return WaitPeersAsync(new JsonObject { ["roads"] = true }, [], condition == null ? null : r => condition(r["state"]!.AsObject()));
    }

    private async Task<JsonObject> PlayerAsync(Peer peer)
    {
        var state = await peer.RequestAsync("state", "state", new JsonObject { ["road_player"] = true }, ct);
        return state["road_player"]!.DeepClone().AsObject();
    }

    // Waits for what a click opens for the player who made it: with compat, a command may have to run first.
    private async Task WaitPlayerAsync(Peer peer, string what, Func<JsonObject, bool> isOpen, Func<JsonObject, bool>? roads = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var state = await peer.RequestAsync("state", "state", new JsonObject { ["road_player"] = true, ["roads"] = true }, ct);
            if (isOpen(state["road_player"]!.AsObject()) && (roads == null || roads(state)))
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new CaseFailure($"The {peer.Role} did not get {what}: {state.ToJsonString()}");
            }

            await Task.Delay(250, ct);
        }
    }

    private static JsonObject Roads(JsonObject state)
    {
        return (state["roads"] ?? state["state"]!["roads"])!.AsObject();
    }

    private static List<JsonNode> Sites(JsonObject state)
    {
        return Roads(state)["sites"]!.AsObject().Select(s => s.Value!).ToList();
    }

    private static List<JsonNode> Legs(JsonObject state)
    {
        return Roads(state)["legs"]!.AsObject().Select(l => l.Value!).ToList();
    }

    private static bool IsWorking(JsonObject state)
    {
        return Roads(state)["caravans"]!.AsObject().Any(c => (bool)c.Value!["working"]!);
    }

    private static int WoodCarried(JsonObject state)
    {
        return Roads(state)["caravans"]!.AsObject().Sum(c => (int)c.Value!["wood"]!);
    }

    private static bool Built(JsonObject state, string road)
    {
        return Roads(state)["built"]!.AsArray().Count(r => ((string)r!).EndsWith(road, StringComparison.Ordinal)) >= 2;
    }

    private static bool IsHelping(JsonObject state)
    {
        return Roads(state)["help"]!.AsObject().Any(f => (bool)f.Value!["helping"]!);
    }

    private static float Left(JsonNode site, string resource)
    {
        return (float?)site["left"]![resource] ?? 0f;
    }

    private static float Cost(JsonNode site, string resource)
    {
        return (float?)site["costs"]![resource] ?? 0f;
    }
}
