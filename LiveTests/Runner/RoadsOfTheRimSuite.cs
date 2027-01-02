using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Roads of the Rim: a caravan's construction site, the road picked in the construction menu, stopping and removing it,
/// an ally's help from the comms console, two players who plan at once, and the mod's settings. Each case lays out its
/// own caravan, and RR03 and RR04 a site that both peers have, so a case fails for what it tests rather than for an
/// earlier step. The builders need no rest, so the time of day changes nothing, except in RR11.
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

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("RR01", "Client adds a construction site from a caravan; both peers have it with the same ID", AddSiteAsync),
            new("RR03", "Client stops work on a site, then the host removes it", StopAndRemoveAsync),
            new("RR04", "Client asks an ally for help from the comms console; the help and its work are equal, and so is help "
                + "asked for after a rejoin during the call; a site removed during a call gets none", AskForHelpAsync),
            new("RR05", "Client plans a road of two tiles and ends with a right click; the caravan builds both", BuildTwoTilesAsync),
            new("RR06", "Esc, and a click on the site, end the client's planning", EndPlanningAsync),
            new("RR07", "Both players plan a road at once; the client's end leaves the host's plan open", PlanAtOnceAsync),
            new("RR08", "Client changes the mod's settings; a road planned then costs the same for both", ChangeSettingsAsync),
            new("RR09", "Host cannot work on a site that the client still plans, and can remove it", RemovePlannedAsync),
            new("RR11", "Client's caravan works on a dirt road for a day; its progress and the wood it takes are equal", WorkADayAsync),
            // The last two need the game windows visible. Without them they are BLOCKED, which ends the suite.
            new("RR02", "Client picks a dirt path to the next tile and starts work; progress is equal for a day", BuildPathAsync) { NeedsWindow = true },
            new("RR10", "Client drags a slider in the mod's settings window; both get the value from one command", DragSliderAsync) { NeedsWindow = true },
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
        await ClickNextTileAsync(client, 1);
        await EndPlanAsync(client, "right click");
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
        await RunAndStopAsync("powered", new JsonObject { ["thing"] = CommsConsole });
        await CallAllyAsync();
        await AskForSiteAsync();
        var asked = await WaitRoadsAsync(r => Sites(r).Any(s => s["help_from"] is not null) && IsHelping(r));
        var lettersBefore = Letters(asked[0]);
        var evidence = new JsonObject { ["asked"] = Arr(asked) };

        // No caravan works on the site, so what gets done is the ally's work.
        await RunAndStopAsync("site progress", new JsonObject { ["within"] = 30000 }, timeoutSeconds: 900);
        evidence["helped"] = Arr(await WaitRoadsAsync(r => Sites(r).Any(s => Left(s, "Work") < Cost(s, "Work"))));
        await UntilSiteGoneAsync();
        var built = await WaitRoadsAsync(r => Sites(r).Count == 0 && Built(r, DirtPath) && !IsHelping(r)
            && Letters(r) == lettersBefore + 1);
        evidence["built"] = Arr(built);

        // The ally needs a rest before it helps again.
        await LayOutAsync("next builders", DirtPath);
        await CallAllyAsync();
        await WaitPlayerAsync(client, "a refusal for the cooldown", p => ((string)p["comms"]![0]!) == "Can't help build roads");
        await client.RequestAsync("comms option", "comms_option", new JsonObject { ["last"] = true }, ct);
        await WaitPlayerAsync(client, "the end of the call", p => p["comms"] is null);
        await client.RequestAsync("road cooldown over", "road_cooldown_over", [], ct);
        evidence["asked for a removed site"] = await AskForRemovedSiteAsync();
        await LayOutAsync("last builders", DirtPath);
        await CallAllyAsync();
        // The client's game is loaded again during the call, and has not looked for the settlements around the site since.
        evidence["join"] = await WarmJoinAsync();
        await WaitPlayerAsync(client, "the comms dialog after the rejoin", p => p["comms"] is not null);
        await AskForSiteAsync();
        evidence["asked again"] = Arr(await WaitRoadsAsync(r => Sites(r).Any(s => s["help_from"] is not null) && IsHelping(r)));
        return evidence;
    }

    // The ally must not count as helping then, or it would refuse every later call.
    private async Task<JsonNode> AskForRemovedSiteAsync()
    {
        await CallAllyAsync();
        await ListSitesAsync();
        await PressAsync(host, Site, "RoadsOfTheRimRemoveConstructionSite");
        await WaitRoadsAsync(r => Sites(r).Count == 0);
        await client.RequestAsync("comms option", "comms_option", new JsonObject { ["first"] = true }, ct);
        await WaitPlayerAsync(client, "the end of the call", p => p["comms"] is null);
        return Arr(await WaitRoadsAsync(r => !IsHelping(r)));
    }

    private async Task CallAllyAsync()
    {
        await client.RequestAsync("call ally", "ally_called", new JsonObject { ["pawn"] = Negotiator, ["console"] = CommsConsole }, ct);
        await RunAndStopAsync("comms dialog");
        await WaitPlayerAsync(client, "the comms dialog", p => p["comms"] is not null);
    }

    private async Task ListSitesAsync()
    {
        await client.RequestAsync("comms option", "comms_option", new JsonObject { ["option_key"] = "RoadsOfTheRim_commsAskHelp" }, ct);
        await WaitPlayerAsync(client, "the list of sites", p => p["comms"] is JsonArray { Count: 2 });
    }

    private async Task AskForSiteAsync()
    {
        await ListSitesAsync();
        await client.RequestAsync("comms option", "comms_option", new JsonObject { ["site"] = true }, ct);
    }

    private async Task<JsonNode> BuildTwoTilesAsync()
    {
        const string caravan = "long road builders";
        await LayOutAsync(caravan);
        await StartPlanAsync(client, caravan, DirtPath);
        await ClickNextTileAsync(client, 1);
        await ClickNextTileAsync(client, 2);
        await EndPlanAsync(client, "right click");
        var evidence = new JsonObject
        {
            ["planned"] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 1 && Legs(r).Count == 2 && IsWorking(r))),
        };
        await host.RequestAsync("name world object", "world_object_named",
            new JsonObject { ["name"] = Site, ["def"] = "RoadConstructionSite" }, ct);
        // The caravan moves on to the second leg by itself.
        await UntilSiteGoneAsync();
        evidence["built"] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 0 && Legs(r).Count == 0 && Built(r, DirtPath)));
        return evidence;
    }

    private async Task<JsonNode> WorkADayAsync()
    {
        const string caravan = "day builders";
        // This builder rests at night. From the evening on, the wood lasts into the next morning.
        await LayOutAsync(caravan, wood: Wood, rests: true);
        await RunAndStopAsync("evening", new JsonObject { ["caravan"] = caravan, ["within"] = 70000 }, timeoutSeconds: 1200);
        await StartPlanAsync(client, caravan, DirtRoad);
        await ClickNextTileAsync(client, 1);
        await EndPlanAsync(client, "right click");
        await WaitRoadsAsync(r => Sites(r).Count == 1 && Legs(r).Count == 1 && IsWorking(r) && WoodCarried(r) == Wood);
        var evidence = new JsonObject();
        int? woodAtNight = null;
        var woodLeft = Wood;
        for (var part = 1; part <= DayParts; part++)
        {
            await RunTicksAsync(DayTicks / DayParts);
            var state = await WaitRoadsAsync(r => WoodCarried(r) < Wood);
            evidence[$"after {part} of {DayParts} parts of a day"] = Arr(state);
            woodLeft = WoodCarried(state[0]);
            if (IsResting(state[0]))
            {
                woodAtNight = woodLeft;
            }
        }

        return woodLeft < woodAtNight
            ? evidence
            : throw new CaseFailure("The caravan did not stop for the night and go on in the morning", evidence);
    }

    private async Task<JsonNode> EndPlanningAsync()
    {
        var evidence = new JsonObject();
        foreach (var end in new[] { "escape", "site" })
        {
            var caravan = $"{end} builders";
            await LayOutAsync(caravan);
            await StartPlanAsync(client, caravan, DirtPath);
            await ClickNextTileAsync(client, 1);
            await EndPlanAsync(client, end);
            evidence[end] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 1 && Legs(r).Count == 1 && IsWorking(r)));
        }

        // Without a tile there is no road, so the site goes.
        const string idle = "idle builders";
        await LayOutAsync(idle);
        await StartPlanAsync(client, idle, DirtPath);
        await EndPlanAsync(client, "right click");
        evidence["no tile"] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 0));
        return evidence;
    }

    private async Task<JsonNode> PlanAtOnceAsync()
    {
        const string clients = "client's builders", hosts = "host's builders";
        await LayOutAsync(clients);
        await host.RequestAsync("road layout", "road_layout", new JsonObject { ["caravan"] = hosts, ["beside"] = true }, ct);
        await WaitRoadsAsync(r => Roads(r)["caravans"]!.AsObject().Count == 2);
        await StartPlanAsync(client, clients, DirtPath);
        await StartPlanAsync(host, hosts, DirtPath);
        await ClickNextTileAsync(client, 1);
        await ClickNextTileAsync(host, 2);
        await EndPlanAsync(client, "right click");
        var evidence = new JsonObject
        {
            ["client ended"] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 2 && Legs(r).Count == 2 && Workers(r) == 1
                && Sites(r).Count(IsPlanned) == 1)),
        };
        var hostsPlan = await PlayerAsync(host);
        if (!(bool)hostsPlan["targeting"]! || hostsPlan["planning"] is null)
        {
            throw new CaseFailure($"The client's end of planning ended the host's: {hostsPlan.ToJsonString()}", evidence);
        }

        await ClickNextTileAsync(host, 3);
        await EndPlanAsync(host, "escape");
        evidence["both ended"] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 2 && Workers(r) == 2 && Sites(r).All(IsPlanned)));
        await RunTicksAsync(HourTicks);
        evidence["after an hour"] = Arr(await WaitRoadsAsync(r => Sites(r).All(s => Left(s, "Work") < Cost(s, "Work"))));
        return evidence;
    }

    private async Task<JsonNode> ChangeSettingsAsync()
    {
        const string caravan = "thrifty builders";
        await LayOutAsync("costly builders", DirtRoad);
        var before = await WaitRoadsAsync(r => Sites(r).Count == 1);
        await SetSettingsAsync(5, 50, 0, false);
        await LayOutAsync(caravan);
        await StartPlanAsync(client, caravan, DirtRoad);
        await ClickNextTileAsync(client, 1);
        await EndPlanAsync(client, "right click");
        var after = await WaitRoadsAsync(r => Sites(r).Count == 1 && Sites(r).All(IsPlanned));
        await SetSettingsAsync(10, 30, 1000, true);
        var evidence = new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
        return Cost(Sites(before[0])[0], "Work") > Cost(Sites(after[0])[0], "Work")
            ? evidence
            : throw new CaseFailure("The road costs as much work as before the change", evidence);
    }

    private async Task SetSettingsAsync(int effort, int rebate, int threshold, bool inSitu)
    {
        await client.RequestAsync("colony settings", "colony_settings", new JsonObject
        {
            ["mod"] = ModId,
            ["values"] = new JsonObject
            {
                ["BaseEffort"] = $"{effort}",
                ["CostUpgradeRebate"] = $"{rebate}",
                ["CostIncreaseElevationThreshold"] = $"{threshold}",
                ["useISR2G"] = $"{inSitu}",
            },
        }, ct);
        await WaitRoadsAsync(r => (int)Setting(r, "BaseEffort") == effort && (int)Setting(r, "CostUpgradeRebate") == rebate
            && (int)(float)Setting(r, "CostIncreaseElevationThreshold") == threshold && (bool)Setting(r, "useISR2G") == inSitu);
    }

    private async Task<JsonNode> RemovePlannedAsync()
    {
        const string caravan = "patient builders";
        await LayOutAsync(caravan);
        await StartPlanAsync(client, caravan, DirtPath);
        await ClickNextTileAsync(client, 1);
        await WaitRoadsAsync(r => Legs(r).Count == 1);
        var hostSees = await PlayerAsync(host);
        if ((bool)hostSees["can_work"]!)
        {
            throw new CaseFailure($"The host can work on a site that is not planned yet: {hostSees.ToJsonString()}");
        }

        await PressAsync(host, caravan, "RoadsOfTheRimRemoveConstructionSite");
        var evidence = new JsonObject
        {
            ["host sees"] = hostSees,
            ["removed"] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 0 && Legs(r).Count == 0)),
        };
        await EndPlanAsync(client, "site");
        await RunTicksAsync(HourTicks / 5);
        evidence["ended"] = Arr(await WaitRoadsAsync(r => Sites(r).Count == 0 && Legs(r).Count == 0 && !IsWorking(r)));
        return evidence;
    }

    private async Task<JsonNode> DragSliderAsync()
    {
        const int threshold = 2500;
        var before = await SettingsCommandsAsync();
        var used = await UseSettingsAsync(client, ModId, [("slider 1", 1500), ("slider 1", 2000), ("slider 1", threshold)], hold: true);
        var evidence = new JsonObject
        {
            ["used"] = used,
            ["changed"] = Arr(await WaitRoadsAsync(r => (int)(float)Setting(r, "CostIncreaseElevationThreshold") == threshold)),
            ["commands"] = await SettingsCommandsAsync() - before,
        };
        return (int)evidence["commands"]! == 1 ? evidence : throw new CaseFailure("The drag was not one command", evidence);
    }

    private async Task<int> SettingsCommandsAsync()
    {
        return (int)(await host.EventAsync("settings commands", "settings_commands", ct))["count"]!;
    }

    // Adds a site from the caravan and picks its road. The menu's own button needs a draw, which RR02 tests.
    private async Task StartPlanAsync(Peer peer, string caravan, string road)
    {
        await PressAsync(peer, caravan, "RoadsOfTheRimAddConstructionSite");
        await WaitPlayerAsync(peer, "the construction menu", p => (bool)p["menu"]!);
        await peer.RequestAsync("start road plan", "road_plan_started", new JsonObject { ["road"] = road }, ct);
        await WaitPlayerAsync(peer, "the choice of a tile", p => (bool)p["targeting"]!);
    }

    // Once the click has run, the player goes on choosing tiles from the new leg, one of "legs" in the world.
    private async Task ClickNextTileAsync(Peer peer, int legs)
    {
        await peer.RequestAsync("plan road", "road_planned", [], ct);
        await WaitPlayerAsync(peer, "the choice of a next tile", p => (bool)p["targeting"]!, p => Legs(p).Count == legs);
    }

    private async Task EndPlanAsync(Peer peer, string end)
    {
        var planned = await peer.RequestAsync("plan road", "road_planned", new JsonObject { ["end"] = end }, ct);
        if ((bool)planned["targeting"]!)
        {
            throw new CaseFailure($"The {peer.Role}'s planning did not end with: {end}");
        }
    }

    private async Task LayOutAsync(string caravan, string? road = null, int wood = 0, bool work = false, bool rests = false)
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
            ["rests"] = rests,
        }, ct);
        await WaitRoadsAsync(r => Roads(r)["caravans"]!.AsObject().Count == 1 && Sites(r).Count == (road == null ? 0 : 1)
            && IsWorking(r) == work);
    }

    // The button opens the world. A game that shows it for the first time draws the planet, during which a player can't click.
    private async Task PressAsync(Peer peer, string worldObject, string labelKey)
    {
        await peer.RequestAsync("press", "pressed", new JsonObject { ["world_object"] = worldObject, ["label_key"] = labelKey }, ct);
        await WaitPair(p => p.All(v => !(bool)v["loading"]!));
    }

    // Measured: some 22,200 ticks.
    private Task UntilSiteGoneAsync() => RunAndStopAsync("site gone", new JsonObject { ["within"] = 60000 }, timeoutSeconds: 900);

    private async Task RunTicksAsync(int ticks)
    {
        await RunAndStopAsync("ticks", new JsonObject { ["count"] = ticks }, timeoutSeconds: 1200);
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
        return Workers(state) > 0;
    }

    // Stopped for the night, to go on with the work in the morning.
    private static bool IsResting(JsonObject state)
    {
        return Roads(state)["caravans"]!.AsObject().Any(c => (bool)c.Value!["work_on_wake_up"]!);
    }

    private static int Workers(JsonObject state)
    {
        return Roads(state)["caravans"]!.AsObject().Count(c => (bool)c.Value!["working"]!);
    }

    // The end of the planning sets a site's costs.
    private static bool IsPlanned(JsonNode site)
    {
        return Cost(site, "Work") > 0;
    }

    // The mod's letters about a finished road.
    private static int Letters(JsonObject state)
    {
        return Roads(state)["letters"]!.AsArray().Count;
    }

    private static JsonNode Setting(JsonObject state, string name)
    {
        return Roads(state)["settings"]![name]!;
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
