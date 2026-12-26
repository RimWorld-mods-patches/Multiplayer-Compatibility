using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-318: nice to have with the next update of this suite: wait and pause in one request
// (RunUntilStoppedAsync). Don't run the suite only for this.
/// <summary>
/// Vehicle Framework, mostly with the Highwayman of Vanilla Vehicles Expanded: a driver's, a gunner's and a passenger's
/// seat, a chemfuel tank, a cargo hold and a turret. That mod also supplies the flying vehicle, the boat and the turret
/// with two fire modes. Every case starts from a new vehicle on open ground, alike on both peers,
/// and the client alone uses it, with the mod's own buttons, menus, tabs and windows. Only the slider for how much to
/// refuel from the cargo is skipped: the count goes straight to what the slider calls.
/// </summary>
internal sealed class VehicleFrameworkSuite : CompatSuite
{
    private const string ModId = "smashphil.vehicleframework";

    private const string Fuel = "Chemfuel";

    private const string Steel = "Steel";

    // Not steel, which colonists also bring to the turret, as its ammunition.
    private const string Wood = "WoodLog";

    private const string Hauling = "Hauling";

    private const double Tank = 80;

    // Facings as the mod numbers them.
    private const int North = 0, East = 1, South = 2;

    // What the boat catches. Any item can be a fish.
    private const string Fish = "RawRice";

    // In the mod's settings window, whose sliders carry no label a request could name.
    private const string RangedDamageSlider = "slider 6";
    private const string RoadCheckbox = "Ignore Biomes on Roads";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vehicle-framework",
        "Vehicle Framework, with a vehicle of Vanilla Vehicles Expanded",
        [
            VanillaExpandedFramework,
            new(ModId, "Vehicle Framework", "https://steamcommunity.com/sharedfiles/filedetails/?id=3014915404"),
            new("oskarpotocki.vanillavehiclesexpanded", "Vanilla Vehicles Expanded",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3014906877"),
            Compat,
        ],
        (h, c, t) => new VehicleFrameworkSuite(h, c, t));

    // Multiplayer's default for a host. With it a joining player whose settings files differ is told so.
    protected override ConfigSync JoinConfigs => ConfigSync.Accept;

    public VehicleFrameworkSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VF";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    // The mod works out the world's costs in the background, and logs errors when its game is replaced meanwhile.
    protected override Task BeforeHostingAsync()
    {
        var request = new JsonObject { ["vehicle_world_ready"] = true };
        return Until(async () => (bool)(await host.RequestAsync("state", "state", request.DeepClone().AsObject(), ct))["vehicle_world_ready"]!,
            60, "Vehicle Framework did not finish the world's costs for vehicles");
    }

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VF01", "Client sets the fuel target to half; a colonist fills the tank to just that on both peers", FuelTargetAsync) { NeedsWindow = true },
            new("VF02", "Client turns auto-refuel off and on; the colonist refuels only while it is on, alike on both peers", AutoRefuelAsync),
            new("VF03", "Client refuels from the cargo; fuel and cargo change alike on both peers", RefuelFromCargoAsync),
            new("VF04", "Client has a colonist board as driver, starts the engine and drives; the vehicle arrives alike on both peers",
                DriveAsync),
            new("VF05", "Client picks the facing to arrive in, then turns the vehicle where it stands; both peers have it face so",
                FacingAsync),
            new("VF06", "Client queues a second drive; the vehicle makes both on both peers", QueuedDriveAsync),
            new("VF07", "Client stops the vehicle on its way; it stops short at the same cell on both peers", StopAsync),
            new("VF08", "Client has two colonists board together; both take the same seats on both peers", BoardTogetherAsync),
            new("VF09", "Client has one get out, then everyone; both peers have them out", DisembarkAsync),
            new("VF10", "Client loads cargo through the window, after cancelling once, then drops it in the Cargo tab; alike on both peers", LoadCargoAsync) { NeedsWindow = true },
            new("VF11", "Client orders a stack loaded with the stack's own button, cancels, and orders it again; alike on both peers",
                LoadOrderAsync),
            new("VF12", "Client drags a passenger to the driver's seat; both peers have them there, and the vehicle drives", MoveSeatAsync),
            new("VF13", "Client can use the turret only with a gunner; a burst does the same damage on both peers, and one stopped in time none",
                TurretAsync) { NeedsWindow = true },
            new("VF14", "Client rejoins with a crewed, part-fuelled, loaded vehicle; it is unchanged, and the client can drive it", RejoinAsync) { NeedsWindow = true },
            new("VF15", "Client has a colonist under anesthetic carried into the vehicle; both peers have them in a seat", HaulAsync),
            new("VF16", "Client picks a new colour; a colonist paints the vehicle in it on both peers", PaintAsync),
            new("VF17", "Client marks cells for vehicles to avoid, then to prefer, then clears them; both peers have the same",
                RoadAsync),
            new("VF19", "Client deploys the turret with its button, and packs it up again; both peers have it deployed and packed alike",
                DeployAsync),
            new("VF20", "Client sends a vehicle caravan off on the world map, pauses it and lets it go on; it leaves, stops and arrives alike on both peers",
                CaravanAsync),
            new("VF21", "Client leaves the caravan's vehicle behind, then recovers it; both peers have the same caravan and vehicle",
                LeaveVehicleAsync),
            new("VF22", "Client forms a vehicle caravan in the window, with seats and a route; it leaves the map on the same tick on both peers",
                FormVehicleCaravanAsync),
            new("VF23", "Client forms a caravan without a vehicle; it leaves the map on the same tick on both peers", FormCaravanAsync) { NeedsWindow = true },
            new("VF24", "Client launches a flying vehicle while the host has its load window open; it flies on both peers, and the client can load another",
                LaunchWhileLoadingAsync) { NeedsWindow = true },
            new("VF25", "Client reforms the caravan of a vehicle and its crew at a camp; both peers have it back on the world map", ReformAsync),
            new("VF26", "Client reforms with one of two vehicles; the other stays behind on both peers", ReformLeavingAsync) { NeedsWindow = true },
            new("VF27", "Client picks seats while the host has the same window open, rejoins and sends; both see the seats, and the crew leaves aboard",
                SharedFormWindowAsync),
            new("VF28", "Client cancels a vehicle caravan that gathers, then has one leave at once; both peers follow", GatheringAsync),
            new("VF29", "Client has a flying vehicle land at a chosen cell of an open map; it lands there on the same tick on both peers", LandAsync),
            new("VF30", "Client drops cargo in flight and picks another goal; both peers have the same cargo, flight and arrival", InFlightAsync),
            new("VF31", "Client attacks a settlement, rejoins while the vehicle waits, and picks the landing place; it lands there on both peers",
                AttackAsync),
            new("VF32", "Client switches the turret to bursts; the next order fires a burst on both peers", FireModeAsync),
            new("VF33", "Client changes what roads save in the mod's settings; vehicles need the new time on both peers, also after a rejoin",
                RoadSettingAsync) { NeedsWindow = true },
            new("VF39", "Client uses the mod's settings window, leaves and joins again; their settings file still matches the host's",
                SettingsFileAsync) { NeedsWindow = true },
            new("VF35", "Client attacks a settlement and lands at its edge, as the mods' own flying vehicles can; it lands alike on both peers",
                AttackEdgeAsync),
            new("VF38", "Client flies to a friendly settlement to trade and buys one thing; both peers have the same trade, cargo, silver and stock",
                TradeAsync),
            new("VF40", "Client flies to visit a friendly settlement, then gives it all their gold as a gift; both peers have the same goodwill and cargo",
                VisitAndGiveAsync),
            new("VF41", "Client flies to a site and lands at its edge; its map opens and the vehicle lands alike on both peers", LandAtSiteAsync),
            new("VF43", "Client flies to a site and views another map than the host; the vehicle lands at the same cell on both peers",
                LandWhileViewingAnotherMapAsync),
            new("VF36", "Client has a boat fish, and stop; both peers have the same catch at the same tick, and none after the stop", FishAsync),
            new("VF37", "A fishing boat that only the client has selected loses its crew; it stops on both peers", FishWithoutCrewAsync),
            // After the cases on the world map: it leaves the world's date ahead of the maps'.
            new("VF42", "A new day changes what the world costs vehicles; both peers have the new costs at the same tick", DayChangeAsync),
            // Last: a failure would leave the damage changed.
            new("VF18", "Client doubles ranged damage in the mod's settings; a hit costs both peers' vehicles twice as much, until a reset",
                DamageSettingAsync) { NeedsWindow = true },
            // Last: the client's settings file differs from the host's from here on.
            new("VF34", "Client saves a colour in the painter during the game; their settings file has it, and not the colony's settings; "
                + "they join again with a file that differs from the host's",
                PaletteAsync) { NeedsWindow = true },
        ];
    }

    private async Task<JsonNode> FuelTargetAsync()
    {
        await LayOutAsync(new JsonObject { ["items"] = new JsonArray(Stack("fuel", Fuel, 75, 5, 3)), ["work"] = Hauling });
        // The host only looks at the vehicle. Its fuel gauge, first drawn with the old target, must not write that back.
        await host.RequestAsync("use vehicle", "vehicle_used", new JsonObject { ["do"] = "select" }, ct);
        await Task.Delay(500, ct);
        await UseAsync("fuel target", new JsonObject { ["value"] = 0.5 });
        var set = await PeersAsync(v => (double)v["fuel_target"]! == 0.5 && (double)v["fuel"]! == 0);
        await RunAsync(v => (double)v["fuel"]! > 0);
        await RunForAsync(300);
        var after = await PeersAsync();
        return Check((double)after["fuel_target"]! == 0.5 && (double)after["fuel"]! == Tank / 2 && Ground(after, Fuel) == 75 - (Tank / 2),
            "The tank was not filled to half", ("set", set), ("after", after));
    }

    private async Task<JsonNode> AutoRefuelAsync()
    {
        await LayOutAsync(new JsonObject { ["fuel"] = 5, ["items"] = new JsonArray(Stack("fuel", Fuel, 75, 5, 3)), ["work"] = Hauling });
        await UseAsync("auto refuel");
        var off = await PeersAsync(v => !(bool)v["auto_refuel"]!);
        // Long enough to refuel several times over: the mod looks for vehicles to refuel every 250 ticks.
        await RunForAsync(1200);
        var idle = await PeersAsync();
        await UseAsync("auto refuel");
        var on = await PeersAsync(v => (bool)v["auto_refuel"]!);
        await RunAsync(v => (double)v["fuel"]! > 5);
        var after = await PeersAsync();
        return Check((double)idle["fuel"]! == 5 && Ground(idle, Fuel) == 75 && (double)after["fuel"]! == Tank && Ground(after, Fuel) == 0,
            "The colonist did not refuel only while it was on", ("off", off), ("idle", idle), ("on", on), ("after", after));
    }

    private async Task<JsonNode> RefuelFromCargoAsync()
    {
        await LayOutAsync(new JsonObject { ["fuel"] = 10, ["cargo"] = new JsonObject { [Fuel] = 50 } });
        var before = await PeersAsync(v => (double)v["fuel"]! == 10 && Cargo(v, Fuel) == 50);
        await UseAsync("refuel from cargo", new JsonObject { ["count"] = 30 });
        var after = await PeersAsync(v => (double)v["fuel"]! == 40 && Cargo(v, Fuel) == 20);
        return Evidence(("before", before), ("after", after));
    }

    private async Task<JsonNode> DriveAsync()
    {
        await LayOutAsync(new JsonObject { ["fuel"] = Tank });
        var before = await PeersAsync();
        await UseAsync("board", new JsonObject { ["pawn"] = "driver", ["seat"] = "driver" });
        await PeersAsync(v => v["boarding"]!.AsArray().Count == 1);
        await RunAsync(v => Sits(v, "driver", "driver"));
        var boarded = await PeersAsync(v => Sits(v, "driver", "driver") && v["boarding"]!.AsArray().Count == 0);
        await StartEngineAsync();
        await UseAsync("drive", new JsonObject { ["dx"] = 8 });
        await RunToAsync(before, 8, 0);
        var arrived = await PeersAsync();
        await UseAsync("engine");
        var off = await PeersAsync(v => !(bool)v["engine_on"]!);
        return Check(CellFrom(before, 8, 0) == Cell(arrived) && (double)arrived["fuel"]! < Tank,
            "The vehicle did not drive there", ("before", before), ("boarded", boarded), ("arrived", arrived), ("off", off));
    }

    private async Task<JsonNode> FacingAsync()
    {
        await LayOutAsync(Crewed());
        var before = await PeersAsync(v => Facing(v) == North);
        await StartEngineAsync();
        await UseAsync("drive", new JsonObject { ["dx"] = 8, ["facing"] = "South" });
        await RunToAsync(before, 8, 0);
        var arrived = await PeersAsync(v => Facing(v) == South);
        await UseAsync("drive", new JsonObject { ["facing"] = "East" });
        var turned = await PeersAsync(v => Facing(v) == East);
        await RunForAsync(60);
        var after = await PeersAsync();
        return Check(Cell(arrived) == CellFrom(before, 8, 0) && Cell(after) == Cell(arrived) && Facing(after) == East,
            "The vehicle does not stand as the client asked", ("before", before), ("arrived", arrived), ("turned", turned), ("after", after));
    }

    private async Task<JsonNode> QueuedDriveAsync()
    {
        await LayOutAsync(Crewed());
        var before = await PeersAsync();
        await StartEngineAsync();
        await UseAsync("drive", new JsonObject { ["dx"] = 7 });
        // The mod forgets what is queued before the first drive has its path, also in single player: queue on the way.
        var start = Coordinates(before);
        await RunUntilStoppedAsync("vehicle at", new JsonObject { ["x"] = start[0] + 1 });
        var driving = await PeersAsync(v => (bool)v["moving"]! && Coordinates(v)[0] < start[0] + 7);
        await UseAsync("drive", new JsonObject { ["dx"] = start[0] - 7 - Coordinates(driving)[0], ["queue"] = true });
        var queued = await PeersAsync(v => (int)v["queued_moves"]! == 1);
        // Towards the first stop, which a second order that replaced the first would never do, then on to the second.
        await RunUntilStoppedAsync("vehicle at", new JsonObject { ["x"] = start[0] + 5 });
        await RunToAsync(before, -7, 0);
        await RunForAsync(120);
        var after = await PeersAsync();
        return Check(Cell(after) == CellFrom(before, -7, 0) && !(bool)after["moving"]!,
            "The vehicle did not end at the queued cell", ("before", before), ("queued", queued), ("after", after));
    }

    private async Task<JsonNode> StopAsync()
    {
        await LayOutAsync(Crewed());
        var before = await PeersAsync();
        await StartEngineAsync();
        await UseAsync("drive", new JsonObject { ["dx"] = 12 });
        await RunUntilStoppedAsync("vehicle at", new JsonObject { ["x"] = Coordinates(before)[0] + 1 });
        var moving = await PeersAsync(v => (bool)v["moving"]! && Cell(v) != CellFrom(before, 12, 0));
        await UseAsync("engine");
        await RunAsync(v => !(bool)v["moving"]!);
        var stopped = await PeersAsync();
        await RunForAsync(200);
        var after = await PeersAsync();
        return Check(Cell(stopped) != CellFrom(before, 12, 0) && Cell(stopped) != Cell(before) && Cell(after) == Cell(stopped) && (bool)after["engine_on"]!,
            "The vehicle did not stop on its way", ("before", before), ("moving", moving), ("stopped", stopped), ("after", after));
    }

    private async Task<JsonNode> BoardTogetherAsync()
    {
        await LayOutAsync(new JsonObject { ["fuel"] = Tank });
        await UseAsync("board together", new JsonObject { ["pawns"] = new JsonArray("driver", "gunner") });
        var ordered = await PeersAsync(v => v["boarding"]!.AsArray().Count == 2);
        await RunAsync(v => Aboard(v) == 2);
        var after = await PeersAsync();
        return Check(Aboard(after) == 2 && HasSeat(after, "driver") && HasSeat(after, "gunner"),
            "They did not both take a seat", ("ordered", ordered), ("after", after));

        static bool HasSeat(JsonNode v, string pawn) => v["seats"]!.AsObject().Any(s => s.Value!.AsArray().Any(p => (string?)p == pawn));
    }

    private async Task<JsonNode> DisembarkAsync()
    {
        await LayOutAsync(new JsonObject
        {
            ["seated"] = new JsonObject { ["driver"] = "driver", ["gunner"] = "gunner", ["passenger"] = "passenger" },
        });
        var before = await PeersAsync(v => Aboard(v) == 3);
        await UseAsync("disembark", new JsonObject { ["pawn"] = "gunner" });
        var one = await PeersAsync(v => Aboard(v) == 2 && v["crew"]!["gunner"] is not null && Sits(v, "driver", "driver") && Sits(v, "passenger", "passenger"));
        await PressLabel(client, "vehicle", "VF_DisembarkAllPawns");
        var all = await PeersAsync(v => Aboard(v) == 0 && v["crew"]!.AsObject().All(c => c.Value is not null));
        return Evidence(("before", before), ("one", one), ("all", all));
    }

    private async Task<JsonNode> LoadCargoAsync()
    {
        await LayOutAsync(new JsonObject { ["items"] = new JsonArray(Stack("wood", Wood, 60, 5, 3)), ["work"] = Hauling });
        await UseAsync("load dialog", new JsonObject { ["thing"] = "wood", ["count"] = 40 });
        await PeersAsync(v => ToLoad(v, "wood") == 40);
        await PressLabel(client, "vehicle", "DesignatorCancel");
        await PeersAsync(v => ToLoad(v, "wood") == 0);
        await UseAsync("load dialog", new JsonObject { ["thing"] = "wood", ["count"] = 40 });
        var accepted = await PeersAsync(v => ToLoad(v, "wood") == 40);
        await RunAsync(v => Cargo(v, Wood) == 40);
        await RunForAsync(200);
        var loaded = await PeersAsync();
        await UseAsync("drop", new JsonObject { ["def"] = Wood });
        var dropped = await PeersAsync(v => Cargo(v, Wood) == 0);
        return Check(Cargo(loaded, Wood) == 40 && Ground(loaded, Wood) == 20 && Ground(dropped, Wood) == 60,
            "The vehicle did not take and give back what the client asked", ("accepted", accepted), ("loaded", loaded), ("dropped", dropped));
    }

    private async Task<JsonNode> LoadOrderAsync()
    {
        await LayOutAsync(new JsonObject { ["items"] = new JsonArray(Stack("wood", Wood, 30, 5, 3)), ["work"] = Hauling });
        await UseAsync("load", new JsonObject { ["thing"] = "wood" });
        var ordered = await PeersAsync(v => ToLoad(v, "wood") == 30);
        await UseAsync("cancel load", new JsonObject { ["thing"] = "wood" });
        var cancelled = await PeersAsync(v => ToLoad(v, "wood") == 0);
        await RunForAsync(600);
        var idle = await PeersAsync();
        await UseAsync("load", new JsonObject { ["thing"] = "wood" });
        await PeersAsync(v => ToLoad(v, "wood") == 30);
        await RunAsync(v => Cargo(v, Wood) == 30);
        var loaded = await PeersAsync();
        return Check(Cargo(idle, Wood) == 0 && Ground(idle, Wood) == 30 && Cargo(loaded, Wood) == 30 && Ground(loaded, Wood) == 0,
            "The wood was not loaded only while it was ordered", ("ordered", ordered), ("cancelled", cancelled), ("idle", idle), ("loaded", loaded));
    }

    private async Task<JsonNode> MoveSeatAsync()
    {
        await LayOutAsync(new JsonObject { ["fuel"] = Tank, ["seated"] = new JsonObject { ["passenger"] = "passenger" } });
        var before = await PeersAsync(v => Sits(v, "passenger", "passenger"));
        await UseAsync("move", new JsonObject { ["pawn"] = "passenger", ["seat"] = "driver" });
        var moved = await PeersAsync(v => Sits(v, "driver", "passenger") && Aboard(v) == 1);
        await StartEngineAsync();
        await UseAsync("drive", new JsonObject { ["dx"] = 6 });
        await RunToAsync(before, 6, 0);
        var after = await PeersAsync();
        return Check(Cell(after) == CellFrom(before, 6, 0), "The passenger does not drive", ("before", before), ("moved", moved), ("after", after));
    }

    private async Task<JsonNode> TurretAsync()
    {
        await LayOutAsync(Crewed());
        var unmanned = await PeersAsync(v => !(bool)v["turret_usable"]!);
        await LayOutAsync(new JsonObject
        {
            ["fuel"] = Tank, ["cargo"] = new JsonObject { [Steel] = 60 }, ["ammo"] = Steel,
            ["seated"] = new JsonObject { ["driver"] = "driver", ["gunner"] = "gunner" },
        });
        var loaded = await PeersAsync(v => (int)v["shells"]! > 0 && v["turret_target"] is null && (bool)v["turret_usable"]!);
        // Reloading takes a moment.
        await RunForAsync(200);
        await StartEngineAsync();
        await UseAsync("aim");
        var aimed = await PeersAsync(v => v["turret_target"] is not null);
        // One order is one burst, after which the turret drops its target.
        await RunAsync(v => (int)v["shells"]! < (int)loaded["shells"]! && v["turret_target"] is null);
        await RunForAsync(120);
        var fired = await PeersAsync();
        await UseAsync("aim");
        await PeersAsync(v => v["turret_target"] is not null);
        await UseAsync("halt");
        var halted = await PeersAsync(v => v["turret_target"] is null);
        await RunForAsync(400);
        var after = await PeersAsync();
        // It could have fired all along: the same order, not stopped, does.
        await UseAsync("aim");
        await RunAsync(v => (int)v["shells"]! < (int)after["shells"]!);
        return Check((int?)fired["wall"] < (int?)loaded["wall"] && (int)after["shells"]! == (int)fired["shells"]!
                && (int?)after["wall"] == (int?)fired["wall"],
            "The turret did not fire a burst, or fired after the stop",
            ("unmanned", unmanned), ("loaded", loaded), ("aimed", aimed), ("fired", fired), ("halted", halted), ("after", after));
    }

    private async Task<JsonNode> RejoinAsync()
    {
        await LayOutAsync(new JsonObject
        {
            ["fuel"] = 33, ["cargo"] = new JsonObject { [Steel] = 25, [Fuel] = 12 },
            ["seated"] = new JsonObject { ["driver"] = "driver", ["passenger"] = "passenger" },
        });
        await UseAsync("fuel target", new JsonObject { ["value"] = 0.75 });
        // Everyone takes up their idle job, which the rejoin's first tick would otherwise give them.
        await RunForAsync(30);
        var before = await PeersAsync(v => (double)v["fuel_target"]! == 0.75 && Aboard(v) == 2);
        // The game draws once more after it began to quit, when the map's memory is freed, and a selected vehicle's buttons
        // read the map: an AccessViolationException in the log of a client that is leaving anyway.
        await client.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray() }, ct);
        var join = await WarmJoinAsync();
        var joined = await PeersAsync();
        if (!JsonNode.DeepEquals(before, joined))
        {
            return Check(false, "The rejoin changed the vehicle", ("before", before), ("joined", joined));
        }

        await StartEngineAsync();
        await UseAsync("drive", new JsonObject { ["dx"] = 8 });
        await RunToAsync(before, 8, 0);
        var after = await PeersAsync();
        return Check(Cell(after) == CellFrom(before, 8, 0), "The client cannot drive after the rejoin",
            ("before", before), ("join", join), ("joined", joined), ("after", after));
    }

    private async Task<JsonNode> HaulAsync()
    {
        await LayOutAsync(new JsonObject { ["asleep"] = "passenger", ["work"] = Hauling });
        await UseAsync("haul", new JsonObject { ["pawn"] = "passenger" });
        var ordered = await PeersAsync(v => ToLoad(v, "passenger") == 1 && Aboard(v) == 0);
        await RunAsync(v => Aboard(v) == 1);
        var after = await PeersAsync();
        return Check(Sits(after, "passenger", "passenger") && ToLoad(after, "passenger") == 0,
            "The colonist was not put in the passenger's seat", ("ordered", ordered), ("after", after));
    }

    private async Task<JsonNode> PaintAsync()
    {
        await LayOutAsync(new JsonObject { ["work"] = "Construction" });
        var before = await PeersAsync(v => v["color_to_paint"] is null);
        await UseAsync("paint", new JsonObject { ["red"] = 0.75, ["green"] = 0.25, ["blue"] = 0.5 });
        var picked = await PeersAsync(v => v["color_to_paint"] is not null && Color(v) == Color(before));
        await RunAsync(v => v["color_to_paint"] is null);
        var after = await PeersAsync();
        return Check(Color(after) == (string?)picked["color_to_paint"] && Color(after) != Color(before),
            "The vehicle was not painted", ("before", before), ("picked", picked), ("after", after));

        static string? Color(JsonNode v) => (string?)v["color"];
    }

    private async Task<JsonNode> RoadAsync()
    {
        await LayOutAsync([]);
        var before = await PeersAsync(v => Roads(v) == (0, 0));
        // Avoid first: prefer is what the tool starts with, so it would not show a choice that is lost.
        await MarkAsync("Avoid");
        var avoided = await PeersAsync(v => Roads(v) == (0, 3));
        await MarkAsync("Prioritize");
        var preferred = await PeersAsync(v => Roads(v) == (3, 0));
        await MarkAsync(null);
        var cleared = await PeersAsync(v => Roads(v) == (0, 0));
        return Evidence(("before", before), ("avoided", avoided), ("preferred", preferred), ("cleared", cleared));

        Task MarkAsync(string? type) => UseAsync("road", new JsonObject { ["type"] = type, ["dx"] = 5, ["dz"] = 3 });

        static (int, int) Roads(JsonNode v) => ((int)v["road"]!, (int)v["road_avoided"]!);
    }

    private async Task<JsonNode> DamageSettingAsync()
    {
        await LayOutAsync([]);
        var before = await PeersAsync(v => (double)v["ranged_damage_setting"]! == 1);
        await HitAsync();
        var hit = await PeersAsync(v => Health(v) < Health(before));
        var used = await UseSettingsAsync(client, ModId, [(RangedDamageSlider, 2)]);
        await LayOutAsync([]);
        var again = await PeersAsync();
        await HitAsync();
        var after = await PeersAsync();
        await UseAsync("reset settings");
        var reset = await PeersAsync(v => (double)v["ranged_damage_setting"]! == 1);
        await UseAsync("close settings");
        var (once, twice) = (Health(before) - Health(hit), Health(again) - Health(after));
        return Check(Math.Abs(twice - (2 * once)) < 0.1, $"A hit cost {once} before the change and {twice} after it",
            ("before", before), ("hit", hit), ("settings", used), ("again", again), ("after", after), ("reset", reset));
    }

    private async Task<JsonNode> DeployAsync()
    {
        var layout = Crewed();
        layout["deploy_time"] = 2;
        await LayOutAsync(layout);
        var before = await PeersAsync(v => !(bool)v["deployed"]!);
        await StartEngineAsync();
        await UseAsync("deploy");
        await RunAsync(v => (bool)v["deployed"]!);
        var deployed = await PeersAsync(v => (bool)v["deployed"]!);
        await RunForAsync(120);
        var held = await PeersAsync();
        await UseAsync("deploy");
        await RunAsync(v => !(bool)v["deployed"]!);
        var packed = await PeersAsync(v => !(bool)v["deployed"]!);
        await UseAsync("drive", new JsonObject { ["dx"] = 6 });
        await RunToAsync(before, 6, 0);
        var after = await PeersAsync();
        return Check((bool)held["deployed"]! && Cell(held) == Cell(before) && Cell(after) == CellFrom(before, 6, 0),
            "The turret did not stay deployed, or the vehicle could not drive afterwards",
            ("before", before), ("deployed", deployed), ("held", held), ("packed", packed), ("after", after));
    }

    private async Task<JsonNode> CaravanAsync()
    {
        await LayOutAsync(new JsonObject
        {
            ["fuel"] = Tank, ["seated"] = new JsonObject { ["driver"] = "driver", ["passenger"] = "passenger" },
        });
        await HitAsync();
        await VehicleToWorldAsync();
        var before = await WorldAsync(w => Caravan(w) is { } c && !(bool)c["moving"]!);
        await UseWorldAsync("go", new JsonObject { ["steps"] = 2 });
        var ordered = await WorldAsync(w => (bool)Caravan(w)!["moving"]!);
        var goal = (int)Caravan(ordered)!["destination"]!;
        await RunUntilStoppedAsync("vehicle caravan left", new JsonObject { ["tile"] = Tile(before) }, "Superfast");
        await UseWorldAsync("pause");
        var paused = await WorldAsync(w => (bool)Caravan(w)!["paused"]!);
        await RunWorldAsync(_ => false, ticks: 300);
        var waited = await WorldAsync();
        await UseWorldAsync("pause");
        await WorldAsync(w => !(bool)Caravan(w)!["paused"]!);
        await RunWorldAsync(w => Tile(w) == goal && !(bool)Caravan(w)!["moving"]!);
        var arrived = await WorldAsync();
        await UseWorldAsync("repair");
        await WorldAsync(w => (bool)Caravan(w)!["repairing"]!);
        await RunWorldAsync(w => WorldHealth(w) > WorldHealth(arrived));
        var after = await WorldAsync();
        return Check(Tile(paused) != goal && (double)Caravan(waited)!["cost_left"]! == (double)Caravan(paused)!["cost_left"]!
                && Tile(arrived) == goal && WorldHealth(after) > WorldHealth(arrived),
            "The caravan did not stop and arrive as asked",
            ("before", before), ("ordered", ordered), ("paused", paused), ("waited", waited), ("arrived", arrived), ("after", after));
    }

    private async Task<JsonNode> LeaveVehicleAsync()
    {
        await LayOutAsync(new JsonObject
        {
            // Not steel, which the gunner would load into the turret.
            ["fuel"] = Tank, ["cargo"] = new JsonObject { [Wood] = 20 }, ["seated"] = new JsonObject { ["driver"] = "driver", ["passenger"] = "passenger" },
        });
        await VehicleToWorldAsync();
        var before = await WorldAsync(w => Caravan(w) is not null);
        await UseWorldAsync("leave vehicle");
        var left = await WorldAsync(w => Caravan(w) is null && w["left_vehicles"]!.AsArray().Count == 1
            && w["caravans"]!.AsArray().Count == 1 && w["caravans"]![0]!["on_foot"]!.AsArray().Count == 2);
        await UseWorldAsync("recover vehicle");
        await RunWorldAsync(w => Caravan(w) is not null);
        var recovered = await WorldAsync(w => w["left_vehicles"]!.AsArray().Count == 0 && w["caravans"]!.AsArray().Count == 1);
        await UseWorldAsync("go", new JsonObject { ["steps"] = 1 });
        await WorldAsync(w => (bool)Caravan(w)!["moving"]!);
        await RunWorldAsync(w => Tile(w) != Tile(before));
        var after = await WorldAsync();
        return Check((int)Caravan(after)!["vehicles"]![0]!["cargo"]![Wood]! == 20, "The vehicle did not come back as it was left",
            ("before", before), ("left", left), ("recovered", recovered), ("after", after));
    }

    private async Task<JsonNode> FormVehicleCaravanAsync()
    {
        await LayOutAsync(new JsonObject { ["fuel"] = Tank, ["undrafted"] = new JsonArray("driver", "passenger") });
        await UseWorldAsync("form");
        await WorldAsync(w => w["forming"]!.AsArray().Count == 1);
        await UseWorldAsync("seats", new JsonObject { ["seats"] = new JsonObject { ["driver"] = "driver", ["passenger"] = "passenger" } });
        var seats = await WorldAsync(w => Chosen(w) == "driver passenger vehicle");
        await ChooseRouteAsync();
        await SendAsync();
        var sent = await WorldAsync(w => w["forming"]!.AsArray().Count == 0);
        await RunUntilStoppedAsync("vehicle caravan", speed: "Superfast");
        var formed = await WorldAsync();
        await RunWorldAsync(w => Tile(w) != Tile(formed) || !(bool)Caravan(w)!["moving"]!);
        var after = await WorldAsync();
        var vehicle = Caravan(formed)!["vehicles"]![0]!;
        return Check(Sits(vehicle, "driver", "driver") && Sits(vehicle, "passenger", "passenger") && Tile(after) != Tile(formed),
            "The caravan did not leave with the seats and route the client chose",
            ("seats", seats), ("sent", sent), ("formed", formed), ("after", after));
    }

    private async Task<JsonNode> FormCaravanAsync()
    {
        await LayOutAsync(new JsonObject { ["undrafted"] = new JsonArray("driver", "passenger") });
        await UseWorldAsync("form");
        await WorldAsync(w => w["forming"]!.AsArray().Count == 1);
        await UseWorldAsync("pawns", new JsonObject { ["pawn"] = "driver" });
        await WorldAsync(w => Chosen(w) == "driver");
        await UseWorldAsync("pawns", new JsonObject { ["pawn"] = "passenger" });
        var chosen = await WorldAsync(w => Chosen(w) == "driver passenger");
        await ChooseRouteAsync();
        await SendAsync();
        var sent = await WorldAsync(w => w["forming"]!.AsArray().Count == 0);
        await RunWorldAsync(w => w["caravans"]!.AsArray().Count == 1);
        var after = await WorldAsync();
        return Check(after["caravans"]![0]!["on_foot"]!.AsArray().Count == 2 && !(bool)after["caravans"]![0]!["vehicle_caravan"]!,
            "The two did not leave as a caravan", ("chosen", chosen), ("sent", sent), ("after", after));
    }

    private async Task<JsonNode> LaunchWhileLoadingAsync()
    {
        await LayOutAsync(new JsonObject
        {
            ["flyer"] = "VVE_Frog", ["pilot"] = "gunner", ["items"] = new JsonArray(Stack("wood", Wood, 60, 5, 3)), ["work"] = Hauling,
        });
        await host.RequestAsync("use vehicle", "vehicle_used", new JsonObject { ["do"] = "open load dialog", ["vehicle"] = "flyer" }, ct);
        var loading = await WorldAsync(w => (int)w["loading"]! == 1 && (bool)w["flyer_on_map"]!);
        var windows = await HostWindowsAsync();
        await UseWorldAsync("launch", new JsonObject { ["steps"] = 5 });
        var launched = await WorldAsync(w => !(bool)w["flyer_on_map"]!);
        await RunUntilStoppedAsync("flying");
        var flying = await WorldAsync();
        var windowsAfter = await HostWindowsAsync();
        // The window of another vehicle on the map: the client's count and accept reach its own cargo.
        await UseAsync("load dialog", new JsonObject { ["thing"] = "wood", ["count"] = 40 });
        await PeersAsync(v => ToLoad(v, "wood") == 40);
        await RunAsync(v => Cargo(v, Wood) == 40);
        var loaded = await PeersAsync();
        return Check(windows.AsArray().Count == 1 && windowsAfter.AsArray().Count == 0 && (int)flying["loading"]! == 0 && Cargo(loaded, Wood) == 40,
            "The host's window, or its hold on the map, outlived the launch",
            ("loading", loading), ("windows", windows), ("launched", launched), ("flying", flying), ("windows_after", windowsAfter), ("loaded", loaded));
    }

    private async Task<JsonNode> ReformAsync()
    {
        await LayOutAsync(new JsonObject
        {
            // Not steel, which the gunner would load into the turret.
            ["fuel"] = Tank, ["cargo"] = new JsonObject { [Wood] = 20 }, ["seated"] = new JsonObject { ["driver"] = "driver", ["passenger"] = "passenger" },
        });
        var home = (int)(await WorldAsync())["maps"]!;
        await VehicleToWorldAsync();
        await WorldAsync(w => Caravan(w) is not null);
        await host.RequestAsync("vehicle camp", "vehicle_camped", [], ct, 180);
        var camped = await WorldAsync(w => (int)w["maps"]! == home + 1 && Caravan(w) is null);
        await UseWorldAsync("reform");
        var chosen = await WorldAsync(w => Chosen(w) == "driver passenger vehicle");
        await SendAsync();
        await LeftCampAsync();
        var after = await WorldAsync(w => Caravan(w) is not null && w["forming"]!.AsArray().Count == 0);
        var vehicle = Caravan(after)!["vehicles"]![0]!;
        return Check(Sits(vehicle, "driver", "driver") && Sits(vehicle, "passenger", "passenger") && (int?)vehicle["cargo"]![Wood] == 20
                && (int)after["maps"]! == home,
            "The caravan is not as it was before the camp", ("camped", camped), ("chosen", chosen), ("after", after));
    }

    private async Task<JsonNode> ReformLeavingAsync()
    {
        await LayOutAsync(new JsonObject
        {
            ["fuel"] = Tank, ["seated"] = new JsonObject { ["driver"] = "driver", ["passenger"] = "passenger" },
        });
        await VehicleToWorldAsync();
        await WorldAsync(w => Caravan(w) is not null);
        await host.RequestAsync("vehicle camp", "vehicle_camped", new JsonObject { ["second"] = "VVE_Highwayman" }, ct, 180);
        await UseWorldAsync("reform");
        var all = await WorldAsync(w => Chosen(w).Contains("vehicle"));
        if (Chosen(all).Contains("spare"))
        {
            await UseWorldAsync("vehicle row", new JsonObject { ["vehicle"] = "spare" });
        }

        var chosen = await WorldAsync(w => Chosen(w) == "driver passenger vehicle");
        await SendAsync();
        await LeftCampAsync();
        var after = await WorldAsync(w => Caravan(w) is not null && w["forming"]!.AsArray().Count == 0);
        return Check(Caravan(after)!["vehicles"]!.AsArray().Count == 1 && Sits(Caravan(after)!["vehicles"]![0]!, "driver", "driver"),
            "The caravan is not the one vehicle with its crew", ("all", all), ("chosen", chosen), ("after", after));
    }

    private async Task<JsonNode> SharedFormWindowAsync()
    {
        await LayOutAsync(new JsonObject { ["fuel"] = Tank, ["undrafted"] = new JsonArray("driver", "passenger") });
        await UseWorldAsync("form");
        await WorldAsync(w => w["forming"]!.AsArray().Count == 1);
        await host.RequestAsync("use vehicle world", "vehicle_world_used", new JsonObject { ["do"] = "form" }, ct);
        await UseWorldAsync("seats", new JsonObject { ["seats"] = new JsonObject { ["driver"] = "driver", ["passenger"] = "passenger" } });
        await WorldAsync(w => Chosen(w) == "driver passenger vehicle");
        var hostWindow = await FormWindowAsync(host);
        var clientWindow = await FormWindowAsync(client);
        // The host's window stays open. A client that quits with it open only adds an error to its log.
        await UseWorldAsync("close window");
        await client.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray() }, ct);
        await WarmJoinAsync();
        await ClearLogAsync();
        await UseWorldAsync("form");
        var rejoined = await WorldAsync(w => Chosen(w) == "driver passenger vehicle");
        var rejoinedWindow = await FormWindowAsync(client);
        await ChooseRouteAsync();
        await SendAsync();
        await RunWorldAsync(w => Caravan(w) is not null);
        var after = await WorldAsync();
        var vehicle = Caravan(after)!["vehicles"]![0]!;
        return Check(hostWindow["seats"]!.AsArray().Count == 2 && JsonNode.DeepEquals(hostWindow, clientWindow)
                && JsonNode.DeepEquals(hostWindow, rejoinedWindow) && Sits(vehicle, "driver", "driver") && Sits(vehicle, "passenger", "passenger"),
            "The windows showed different seats, or the crew did not leave in them",
            ("host_window", hostWindow), ("client_window", clientWindow), ("rejoined", rejoined), ("rejoined_window", rejoinedWindow), ("after", after));
    }

    private async Task<JsonNode> GatheringAsync()
    {
        await LayOutAsync(new JsonObject { ["fuel"] = Tank, ["undrafted"] = new JsonArray("driver", "passenger") });
        await FormWithCrewAsync();
        var gathering = await WorldAsync(w => w["gathering"]!.AsArray().Count == 1);
        await UseWorldAsync("cancel forming");
        var cancelled = await WorldAsync(w => w["gathering"]!.AsArray().Count == 0);
        await RunForAsync(300);
        var stayed = await WorldAsync();
        await FormWithCrewAsync();
        var again = await WorldAsync(w => w["gathering"]!.AsArray().Count == 1);
        await UseWorldAsync("leave now");
        var leaving = await WorldAsync(w => w["gathering"]!.AsArray().Count == 1
            && (string)w["gathering"]![0]! != (string)again["gathering"]![0]!);
        await RunWorldAsync(w => Caravan(w) is not null);
        var after = await WorldAsync();
        return Check(Caravan(stayed) is null, "The cancelled caravan left",
            ("gathering", gathering), ("cancelled", cancelled), ("stayed", stayed), ("again", again), ("leaving", leaving), ("after", after));
    }

    private async Task FormWithCrewAsync()
    {
        await UseWorldAsync("form");
        await WorldAsync(w => w["forming"]!.AsArray().Count == 1);
        await UseWorldAsync("seats", new JsonObject { ["seats"] = new JsonObject { ["driver"] = "driver", ["passenger"] = "passenger" } });
        await WorldAsync(w => Chosen(w) == "driver passenger vehicle");
        await ChooseRouteAsync();
        await SendAsync();
        await WorldAsync(w => w["forming"]!.AsArray().Count == 0);
    }

    private async Task<JsonNode> LandAsync()
    {
        var layout = Flying();
        layout["fuel"] = Tank;
        layout["seated"] = new JsonObject { ["driver"] = "driver" };
        await LayOutAsync(layout);
        await VehicleToWorldAsync();
        await WorldAsync(w => Caravan(w) is not null);
        await host.RequestAsync("vehicle camp", "vehicle_camped", [], ct, 180);
        var before = await WorldAsync(w => (bool)w["flyer_on_map"]!);
        await UseWorldAsync("launch", new JsonObject { ["to"] = "camp", ["option"] = "LandInExistingMap" });
        await UseWorldAsync("landing place");
        await WorldAsync(w => !(bool)w["flyer_on_map"]!);
        await RunWorldAsync(w => (bool)w["flyer_on_map"]!);
        var after = await WorldAsync();
        return Check((string?)after["flyer_at"] != (string?)before["flyer_at"], "The vehicle is still where it was", ("before", before), ("after", after));
    }

    private async Task<JsonNode> InFlightAsync()
    {
        var layout = Flying(controlInFlight: true);
        layout["flyer_cargo"] = new JsonObject { [Steel] = 30, [Wood] = 20 };
        await LayOutAsync(layout);
        await UseWorldAsync("launch", new JsonObject { ["steps"] = 14 });
        await RunUntilStoppedAsync("flying");
        var flying = await WorldAsync();
        await UseWorldAsync("drop in flight", new JsonObject { ["def"] = Steel, ["count"] = 10 });
        await WorldAsync(w => (int?)w["flying"]![0]!["vehicle"]!["cargo"]![Steel] == 20);
        await UseWorldAsync("drop in flight", new JsonObject { ["def"] = Wood });
        var dropped = await WorldAsync(w => w["flying"]![0]!["vehicle"]!["cargo"]![Wood] is null);
        await UseWorldAsync("launch", new JsonObject { ["steps"] = 10 });
        var turned = await WorldAsync(w => !JsonNode.DeepEquals(w["flying"]![0]!["to"], flying["flying"]![0]!["to"]));
        await RunWorldAsync(w => w["flying"]!.AsArray().Count == 0);
        var after = await WorldAsync();
        return Check(after["caravans"]!.AsArray().Count == 1
                && (int)after["caravans"]![0]!["tile"]! == (int)turned["flying"]![0]!["to"]!.AsArray().Last()!,
            "The vehicle did not land at its new goal",
            ("flying", flying), ("dropped", dropped), ("turned", turned), ("after", after));
    }

    private async Task<JsonNode> AttackAsync()
    {
        await LayOutAsync(Flying(controlInFlight: true));
        await host.RequestAsync("place settlement", "settlement_placed", new JsonObject { ["steps"] = 3 }, ct);
        await WorldAsync(w => w["settlement_tile"] is not null);
        await UseWorldAsync("launch", new JsonObject { ["to"] = "settlement", ["option"] = "VF_AttackAndTargetLanding" });
        await RunWorldAsync(w => (int)w["waiting_to_land"]! == 1);
        var waiting = await WorldAsync();
        await client.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray() }, ct);
        await WarmJoinAsync();
        await ClearLogAsync();
        await WorldAsync(w => (int)w["waiting_to_land"]! == 1);
        await UseWorldAsync("land");
        await UseWorldAsync("landing place");
        await WorldAsync(w => (int)w["waiting_to_land"]! == 0);
        await RunWorldAsync(w => (bool)w["flyer_on_map"]!);
        var after = await WorldAsync();
        return Check((int)after["maps"]! == (int)waiting["maps"]!, "The settlement's map is gone", ("waiting", waiting), ("after", after));
    }

    private async Task<JsonNode> AttackEdgeAsync()
    {
        await LayOutAsync(Flying());
        await host.RequestAsync("place settlement", "settlement_placed", new JsonObject { ["steps"] = 3 }, ct);
        var before = await WorldAsync(w => (bool)w["flyer_on_map"]! && w["settlement_tile"] is not null);
        await UseWorldAsync("launch", new JsonObject { ["to"] = "settlement", ["option"] = "AttackAndDropAtEdge" });
        await WorldAsync(w => !(bool)w["flyer_on_map"]!);
        // The settlement's map starts paused.
        await RunWorldAsync(w => (int)w["maps"]! > (int)before["maps"]!);
        await RunWorldAsync(w => (bool)w["flyer_on_map"]!);
        var after = await WorldAsync();
        return Check((int)after["maps"]! == (int)before["maps"]! + 1, "The vehicle did not land at the settlement", ("before", before), ("after", after));
    }

    private async Task<JsonNode> TradeAsync()
    {
        const string silver = "Silver";
        var layout = Flying();
        layout["flyer_cargo"] = new JsonObject { [silver] = 500 };
        await LayOutAsync(layout);
        await host.RequestAsync("place settlement", "settlement_placed", new JsonObject { ["steps"] = 3, ["friendly"] = true }, ct);
        await WorldAsync(w => w["settlement_tile"] is not null);
        await UseWorldAsync("launch", new JsonObject { ["to"] = "settlement", ["option"] = "TradeWith" });
        await RunWorldAsync(w => w["trades"]!.AsArray().Count == 1);
        var trading = await WorldAsync(w => w["trades"]!.AsArray().Count == 1);
        var bought = (string)(await UseWorldAsync("buy"))!;
        var chosen = await WorldAsync(w => w["trades"]![0]!["chosen"]!.AsArray().Count == 1);
        await UseWorldAsync("accept trade");
        var after = await WorldAsync(w => w["trades"]!.AsArray().Count == 0);
        var cargo = Caravan(after)!["vehicles"]![0]!["cargo"]!;
        int Stock(JsonNode world, string def) => (int?)world["settlement_stock"]![def] ?? 0;
        return Check((int?)cargo[bought] == 1 && (int)cargo[silver]! < 500 && Stock(after, bought) == Stock(trading, bought) - 1
                && Stock(after, silver) == Stock(trading, silver) + 500 - (int)cargo[silver]!,
            $"The trade did not move one {bought} for silver", ("trading", trading), ("chosen", chosen), ("after", after));
    }

    // The mod's own order to fly there with gifts is only offered at settlements that are hostile and can be visited, and none
    // is both. What is left is the button of the caravan that landed.
    private async Task<JsonNode> VisitAndGiveAsync()
    {
        const string gold = "Gold";
        var layout = Flying();
        layout["flyer_cargo"] = new JsonObject { [gold] = 50, [Wood] = 20 };
        await LayOutAsync(layout);
        await host.RequestAsync("place settlement", "settlement_placed", new JsonObject { ["steps"] = 3, ["friendly"] = true }, ct);
        var before = await WorldAsync(w => w["goodwill"] is not null);
        await UseWorldAsync("launch", new JsonObject { ["to"] = "settlement", ["option"] = "VisitSettlement" });
        await RunUntilStoppedAsync("vehicle caravan", speed: "Superfast");
        var visiting = await WorldAsync(w => Tile(w) == (int)w["settlement_tile"]! && w["trades"]!.AsArray().Count == 0);
        await UseWorldAsync("trade");
        await WorldAsync(w => w["trades"]!.AsArray().Count == 1);
        await UseWorldAsync("gift mode");
        await WorldAsync(w => (bool)w["trades"]![0]!["gifts"]!);
        await UseWorldAsync("give", new JsonObject { ["def"] = gold });
        var chosen = await WorldAsync(w => w["trades"]![0]!["chosen"]!.AsArray().Count == 1);
        await UseWorldAsync("accept trade");
        var after = await WorldAsync(w => w["trades"]!.AsArray().Count == 0);
        var cargo = Caravan(after)!["vehicles"]![0]!["cargo"]!;
        return Check(cargo[gold] is null && (int?)cargo[Wood] == 20 && (int)after["goodwill"]! > (int)before["goodwill"]!
                && (int)visiting["goodwill"]! == (int)before["goodwill"]!,
            "The gift did not turn the gold into goodwill", ("before", before), ("visiting", visiting), ("chosen", chosen), ("after", after));
    }

    private async Task<JsonNode> LandAtSiteAsync()
    {
        await LayOutAsync(Flying());
        await host.RequestAsync("place site", "site_placed", new JsonObject { ["steps"] = 3 }, ct);
        var before = await WorldAsync(w => (bool)w["flyer_on_map"]! && w["site_tile"] is not null);
        await UseWorldAsync("launch", new JsonObject { ["to"] = "site", ["option"] = "VF_LandVehicleEdge" });
        await WorldAsync(w => !(bool)w["flyer_on_map"]!);
        await RunUntilStoppedAsync("new map", speed: "Superfast");
        // The new map has a clock of its own, which starts paused.
        await RunUntilStoppedAsync("flyer on another map", speed: "Superfast");
        var after = await WorldAsync();
        return Check((int)after["maps"]! == (int)before["maps"]! + 1 && (string?)after["flyer_at"] != (string?)before["flyer_at"],
            "The vehicle did not land at the site", ("before", before), ("after", after));
    }

    // The mod's search for a landing cell looked at the map the player views. The client views one whose edge is blocked.
    private async Task<JsonNode> LandWhileViewingAnotherMapAsync()
    {
        var layout = Flying();
        layout["fuel"] = Tank;
        layout["seated"] = new JsonObject { ["driver"] = "driver" };
        await LayOutAsync(layout);
        await VehicleToWorldAsync();
        await WorldAsync(w => Caravan(w) is not null);
        await host.RequestAsync("vehicle camp", "vehicle_camped", [], ct, 180);
        await host.RequestAsync("block camp edge", "camp_edge_blocked", [], ct, 60);
        await host.RequestAsync("place site", "site_placed", new JsonObject { ["steps"] = 3 }, ct);
        var before = await WorldAsync(w => (bool)w["flyer_on_map"]! && w["site_tile"] is not null);
        await UseWorldAsync("launch", new JsonObject { ["to"] = "site", ["option"] = "VF_LandVehicleEdge" });
        await WorldAsync(w => !(bool)w["flyer_on_map"]!);
        await client.RequestAsync("look at camp", "looking_at_camp", [], ct);
        var viewed = await ViewedMapsAsync();
        await RunUntilStoppedAsync("new map", speed: "Superfast");
        await RunUntilStoppedAsync("flyer on another map", speed: "Superfast");
        var after = await WorldAsync();
        var viewedAfter = await ViewedMapsAsync();
        return Check((int)after["maps"]! == (int)before["maps"]! + 1 && (string?)after["flyer_at"] != (string?)before["flyer_at"]
                && (int)after["waiting_to_land"]! == 0 && (int)viewed[0]! != (int)viewed[1]! && JsonNode.DeepEquals(viewed, viewedAfter),
            "The vehicle did not land at the site while the players viewed different maps",
            ("before", before), ("after", after), ("viewed", viewed), ("viewed_after", viewedAfter));
    }

    // The tile of the map that the host views, then the client's.
    private async Task<JsonArray> ViewedMapsAsync()
    {
        var viewed = new JsonArray();
        foreach (var peer in new[] { host, client })
        {
            viewed.Add((await peer.RequestAsync("state", "state", new JsonObject { ["viewed_map"] = true }, ct))["viewed_map"]!.DeepClone());
        }

        return viewed;
    }

    private async Task<JsonNode> DayChangeAsync()
    {
        await LayOutAsync([]);
        var costs = new JsonObject { ["vehicle_world_costs"] = true };
        await host.RequestAsync("approach midnight", "approached_midnight", [], ct);
        await WaitPeersAsync(costs, [], r => Changes(r).Count == 0);
        // Well past the change, so that costs which come late on one peer are there too.
        await RunUntilStoppedAsync("ticks", new JsonObject { ["count"] = 600 });
        var after = (await WaitPeersAsync(costs, []))[0];
        return Check(Changes(after).Count == 1, "The costs did not change once", ("after", after));

        static JsonArray Changes(JsonObject report) => report["state"]!["vehicle_world_costs"]!.AsArray();
    }

    private async Task<JsonNode> FishAsync()
    {
        await LayOutAsync(Fishing());
        var before = await PeersAsync(v => !(bool)v["fishing"]!);
        await UseAsync("fish");
        await PeersAsync(v => (bool)v["fishing"]!);
        await RunCatchAsync(v => Catch(v) > 0);
        var caught = await PeersAsync(v => Catch(v) > 0);
        await UseAsync("fish");
        var stopped = await PeersAsync(v => !(bool)v["fishing"]!);
        await RunCatchAsync(v => false, 7000);
        var after = await PeersAsync();
        return Check(Catch(before) == 0 && Catch(after) == Catch(stopped), "The boat went on catching after the stop",
            ("before", before), ("caught", caught), ("stopped", stopped), ("after", after));
    }

    private async Task<JsonNode> FishWithoutCrewAsync()
    {
        await LayOutAsync(Fishing());
        await host.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray() }, ct);
        await UseAsync("fish");
        await PeersAsync(v => (bool)v["fishing"]!);
        // The client has the boat selected from here on; the host has nothing selected.
        await UseAsync("disembark", new JsonObject { ["pawn"] = "driver" });
        var empty = await PeersAsync(v => Aboard(v) == 0);
        await RunCatchAsync(v => false, 7000);
        var after = await PeersAsync();
        return Check(!(bool)after["fishing"]! && Catch(after) == 0, "An empty boat fishes", ("empty", empty), ("after", after));
    }

    private static JsonObject Fishing()
    {
        return new JsonObject
        {
            ["def"] = "VVE_Dinghy", ["fuel"] = Tank, ["fish"] = Fish, ["seated"] = new JsonObject { ["driver"] = "driver" },
        };
    }

    // The catch lands in the hold, or around the boat.
    private static int Catch(JsonNode vehicle) => ((int?)vehicle["cargo"]![Fish] ?? 0) + ((int?)vehicle["ground"]![Fish] ?? 0);

    // A catch takes hours: runs fast until the condition holds, or for that many ticks.
    private Task RunCatchAsync(Func<JsonObject, bool> condition, int? ticks = null) =>
        RunFastAsync(new JsonObject { ["vehicle"] = true }, r => condition(r["vehicle"]!.AsObject()), "Superfast", ticks);

    private async Task<JsonNode> FireModeAsync()
    {
        await LayOutAsync(new JsonObject
        {
            ["def"] = "VVE_Tango", ["fuel"] = Tank, ["cargo"] = new JsonObject { [Steel] = 60 }, ["ammo"] = Steel,
            ["seated"] = new JsonObject { ["driver"] = "driver", ["gunner"] = "gunner" },
        });
        await RunForAsync(400);
        await StartEngineAsync();
        var before = await PeersAsync(v => (int)v["shells"]! > 6 && (bool)v["turret_usable"]!);
        await UseAsync("aim");
        await RunAsync(v => (int)v["shells"]! < (int)before["shells"]! && v["turret_target"] is null);
        await RunForAsync(200);
        var single = await PeersAsync();
        await UseAsync("fire mode");
        var switched = await PeersAsync(v => (string?)v["fire_mode"] != (string?)before["fire_mode"]);
        await UseAsync("aim");
        await RunAsync(v => (int)v["shells"]! < (int)single["shells"]! && v["turret_target"] is null);
        await RunForAsync(200);
        var burst = await PeersAsync();
        var (one, many) = ((int)before["shells"]! - (int)single["shells"]!, (int)single["shells"]! - (int)burst["shells"]!);
        return Check(many > one, $"An order fired {one} shells, and {many} as a burst",
            ("before", before), ("single", single), ("switched", switched), ("burst", burst));
    }

    private async Task<JsonNode> RoadSettingAsync()
    {
        await LayOutAsync([]);
        var before = await WorldAsync();
        var used = await UseSettingsAsync(client, ModId, [(RoadCheckbox, false)]);
        await RunForAsync(30);
        var changed = await WorldAsync(w => (double)w["road_cost"]! != (double)before["road_cost"]!);
        await client.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray() }, ct);
        await WarmJoinAsync();
        await ClearLogAsync();
        var joined = await WorldAsync();
        await UseSettingsAsync(client, ModId, [(RoadCheckbox, true)]);
        await RunForAsync(30);
        var after = await WorldAsync(w => (double)w["road_cost"]! == (double)before["road_cost"]!);
        return Check((double)joined["road_cost"]! == (double)changed["road_cost"]!, "The rejoin changed the cost",
            ("before", before), ("settings", used), ("changed", changed), ("joined", joined), ("after", after));
    }

    private async Task<JsonNode> SettingsFileAsync()
    {
        await LayOutAsync([]);
        await UseSettingsAsync(client, ModId, [(RangedDamageSlider, 2)]);
        await PeersAsync(v => (double)v["ranged_damage_setting"]! == 2);
        await UseAsync("reset settings");
        await PeersAsync(v => (double)v["ranged_damage_setting"]! == 1);
        await UseAsync("close settings");
        var joined = await LeaveAndJoinAsync();
        return Check(joined["differing"]!.AsArray().Count == 0, "The client's settings differ from the host's", ("joined", joined));
    }

    private async Task<JsonNode> PaletteAsync()
    {
        await LayOutAsync([]);
        await UseSettingsAsync(client, ModId, [(RangedDamageSlider, 2)]);
        await PeersAsync(v => (double)v["ranged_damage_setting"]! == 2);
        await UseWorldAsync("save colour");
        var file = await client.RequestAsync("state", "state", new JsonObject { ["vehicle_settings_file"] = true }, ct);
        var during = await PeersAsync();
        await UseAsync("reset settings");
        await PeersAsync(v => (double)v["ranged_damage_setting"]! == 1);
        await UseAsync("close settings");
        // The colour is in the settings file, so Multiplayer finds a difference. The client keeps their own settings.
        var joined = await LeaveAndJoinAsync();
        await PeersAsync();
        var saved = file["vehicle_settings_file"]!;
        return Check((bool)saved["has_colour"]! && !(bool)saved["has_double_damage"]! && (double)during["ranged_damage_setting"]! == 2,
            "The file does not have the player's colour with their own settings", ("file", saved), ("during", during), ("joined", joined));
    }

    // The client leaves the game and joins again. The answer has the mods whose settings files differ from the host's;
    // then Multiplayer shows its window, where the client connects with their own.
    private async Task<JsonNode> LeaveAndJoinAsync()
    {
        // The mod logs an error when a player leaves with a vehicle selected.
        await client.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray() }, ct);
        await client.EventAsync("disconnect", "disconnected", ct);
        // A fresh join point, as Multiplayer makes for a joining player unless the last one is less than 30 ticks old, which
        // it is in a paused game. Then the client replays the commands since that one, and can run two commands of the same
        // tick in another order than the host did, which Multiplayer takes for a desync.
        await Until(async () => ((await host.SnapshotAsync(ct))["players"] as JsonArray)?.Count == 1, 60,
            "The host still lists the client after it disconnected");
        await host.EventAsync("arm reload", "reload_armed", ct);
        await host.InvokeAsync("save reload", ct);
        await Until(async () => await host.SnapshotAsync(ct) is var v
            && (bool?)v["reload_reconstructed"] == true && (bool?)v["connected"] == true, 90, "The host made no join point");
        var configs = await client.RequestAsync("join", "join_configs", new JsonObject { ["configs"] = "decline" }, ct, 60);
        await WaitPair();
        return configs.DeepClone();
    }

    // The camp's map closes under its viewers, which leaves them with the world.
    private async Task LeftCampAsync()
    {
        foreach (var peer in Peers)
        {
            for (var tries = 0; (int)(await peer.RequestAsync("look at colony", "looking_at_colony", [], ct))["maps"]! > 1; tries++)
            {
                if (tries == 30)
                {
                    throw new CaseFailure($"The camp is still there for the {peer.Role}");
                }

                await Task.Delay(500, ct);
            }
        }
    }

    private async Task LookAtColonyAsync()
    {
        await host.RequestAsync("look at colony", "looking_at_colony", [], ct);
        await client.RequestAsync("look at colony", "looking_at_colony", [], ct);
    }

    // The mod's flying vehicles take no new goal in the air, and no choice of where to land in an attack, though the
    // framework allows both. Cases that need them switch them on.
    private static JsonObject Flying(bool controlInFlight = false)
    {
        return new JsonObject { ["flyer"] = "VVE_Frog", ["pilot"] = "gunner", ["control_in_flight"] = controlInFlight };
    }

    // Each player's own window.
    private async Task<JsonNode> FormWindowAsync(Peer peer)
    {
        // The window opens a moment after the click.
        JsonNode? window = null;
        await Until(async () => (window = (await peer.RequestAsync("state", "state", new JsonObject { ["form_window"] = true }, ct))["form_window"]) != null,
            20, "The caravan window did not open");
        return window!.DeepClone();
    }

    private async Task ClearLogAsync()
    {
        await host.RequestAsync("clear vehicle log", "vehicle_log_cleared", [], ct);
    }

    private async Task ChooseRouteAsync()
    {
        await UseWorldAsync("route", new JsonObject { ["steps"] = 2 });
        await WorldAsync(w => (int)w["forming"]![0]!["destination"]! >= 0);
    }

    private Task SendAsync() => UseWorldAsync("send");

    private async Task VehicleToWorldAsync()
    {
        await host.RequestAsync("vehicle to world", "vehicle_to_world", [], ct);
    }

    private async Task<JsonNode?> UseWorldAsync(string action, JsonObject? with = null)
    {
        var request = with ?? [];
        request["do"] = action;
        return (await client.RequestAsync("use vehicle world", "vehicle_world_used", request, ct))["done"];
    }

    private async Task<JsonNode> HostWindowsAsync()
    {
        var report = await host.RequestAsync("state", "state", new JsonObject { ["vehicle_windows"] = true }, ct);
        return report["vehicle_windows"]!.DeepClone();
    }

    // The vehicles in the world on both peers, with the ticks they moved at, once the peers agree and the condition holds.
    private async Task<JsonObject> WorldAsync(Func<JsonObject, bool>? condition = null)
    {
        var pair = await WaitPeersAsync(WorldRequest(), [], condition == null ? null : r => condition(World(r)));
        return World(pair[0]);
    }

    // Hours of travel, so at the game's highest speed.
    private Task RunWorldAsync(Func<JsonObject, bool> condition, int? ticks = null) =>
        RunFastAsync(WorldRequest(), r => condition(r["vehicle_world"]!.AsObject()), "Superfast", ticks);

    // Until the condition holds on the host, or for that many ticks.
    private async Task RunFastAsync(JsonObject request, Func<JsonNode, bool> condition, string speed, int? ticks)
    {
        var deadline = DateTime.UtcNow.AddSeconds(180);
        int? start = null;
        await host.RequestAsync("resume at", "speed_requested", new JsonObject { ["speed"] = speed }, ct);
        try
        {
            while (true)
            {
                var report = await host.RequestAsync("state", "state", request.DeepClone().AsObject(), ct);
                var tick = (int)report["tick"]!;
                start ??= tick;
                if (condition(report) || tick >= start + ticks)
                {
                    return;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    throw new CaseFailure("The host's state did not reach the condition: " + report.ToJsonString());
                }

                await Task.Delay(300, ct);
            }
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
            await WaitPair();
        }
    }

    private static JsonObject WorldRequest() => new() { ["vehicle_world"] = true };

    private static JsonObject World(JsonObject report) => report["state"]!["vehicle_world"]!.DeepClone().AsObject();

    private static JsonNode? Caravan(JsonNode world) => world["caravans"]!.AsArray().FirstOrDefault(c => (bool)c!["vehicle_caravan"]!);

    private static int Tile(JsonNode world) => (int)Caravan(world)!["tile"]!;

    private static double WorldHealth(JsonNode world) => (double)Caravan(world)!["vehicles"]![0]!["health"]!;

    private static string Chosen(JsonNode world) =>
        string.Join(' ', world["forming"]!.AsArray().SelectMany(s => s!["chosen"]!.AsArray()).Select(n => (string?)n));

    private async Task LayOutAsync(JsonObject layout)
    {
        // The game stops logging after 10000 messages, and with it the events the cases read. The suite is longer than that.
        foreach (var peer in new[] { host, client })
        {
            await peer.RequestAsync("renew log", "log_renewed", new JsonObject(), ct);
        }

        // Runs also after a case that failed on a map that has since closed.
        await LookAtColonyAsync();
        await host.InvokeAsync("pause", ct);
        layout["def"] ??= "VVE_Highwayman";
        await host.RequestAsync("vehicle layout", "vehicle_layout", layout, ct);
        await PeersAsync();
    }

    private static JsonObject Crewed()
    {
        return new JsonObject { ["fuel"] = Tank, ["seated"] = new JsonObject { ["driver"] = "driver" } };
    }

    private static JsonObject Stack(string name, string def, int count, int dx, int dz)
    {
        return new JsonObject { ["name"] = name, ["def"] = def, ["count"] = count, ["dx"] = dx, ["dz"] = dz };
    }

    private async Task UseAsync(string action, JsonObject? with = null)
    {
        var request = with ?? [];
        request["do"] = action;
        await client.RequestAsync("use vehicle", "vehicle_used", request, ct);
    }

    private async Task StartEngineAsync()
    {
        await UseAsync("engine");
        await PeersAsync(v => (bool)v["engine_on"]!);
    }

    private async Task HitAsync()
    {
        await host.RequestAsync("hit vehicle", "vehicle_hit", new JsonObject { ["amount"] = 10 }, ct);
    }

    // The vehicle on both peers, once they agree on it and the condition holds.
    private async Task<JsonObject> PeersAsync(Func<JsonObject, bool>? condition = null)
    {
        var pair = await WaitPeersAsync(VehicleRequest(), [], condition == null ? null : r => condition(State(r)));
        return State(pair[0]);
    }

    // Runs until the vehicle stands at an offset from where it was.
    private Task RunToAsync(JsonObject from, int dx, int dz)
    {
        var goal = CellFrom(from, dx, dz);
        return RunAsync(v => Cell(v) == goal && !(bool)v["moving"]!);
    }

    private async Task RunForAsync(int ticks)
    {
        var start = (int)(await host.SnapshotAsync(ct))["game_tick"]!;
        await RunReportAsync(r => (int)r["tick"]! >= start + ticks);
    }

    private Task RunAsync(Func<JsonObject, bool> condition)
    {
        return RunReportAsync(r => condition(r["vehicle"]!.AsObject()));
    }

    // Multiplayer stops a desynced game, so the wait then ends by its timeout; the failure names the desync instead.
    private async Task RunReportAsync(Func<JsonObject, bool> condition)
    {
        try
        {
            await RunUntilStateAsync(VehicleRequest(), condition, timeoutSeconds: 60);
        }
        catch (CaseFailure)
        {
            await WaitPair();
            throw;
        }
    }

    private static JsonObject VehicleRequest() => new() { ["vehicle"] = true };

    private static JsonObject State(JsonObject report) => report["state"]!["vehicle"]!.DeepClone().AsObject();

    private static string? Cell(JsonNode vehicle) => (string?)vehicle["cell"];

    // A cell reads "(x, 0, z)".
    private static string CellFrom(JsonNode vehicle, int dx, int dz)
    {
        var parts = Coordinates(vehicle);
        return $"({parts[0] + dx}, {parts[1]}, {parts[2] + dz})";
    }

    private static int[] Coordinates(JsonNode vehicle) => Cell(vehicle)!.Trim('(', ')').Split(',').Select(int.Parse).ToArray();

    private static int Facing(JsonNode vehicle) => (int)vehicle["facing"]!;

    private static double Health(JsonNode vehicle) => (double)vehicle["health"]!;

    private static int Aboard(JsonNode vehicle) => vehicle["seats"]!.AsObject().Sum(s => s.Value!.AsArray().Count);

    private static bool Sits(JsonNode vehicle, string seat, string pawn) => vehicle["seats"]![seat]!.AsArray().Any(p => (string?)p == pawn);

    private static int Cargo(JsonNode vehicle, string def) => (int?)vehicle["cargo"]![def] ?? 0;

    private static int Ground(JsonNode vehicle, string def) => (int?)vehicle["ground"]![def] ?? 0;

    private static int ToLoad(JsonNode vehicle, string thing) =>
        vehicle["to_load"]!.AsArray().Where(t => (string?)t!["thing"] == thing).Sum(t => (int)t!["count"]!);

    private static JsonObject Evidence(params (string Name, JsonNode Value)[] parts)
    {
        return new JsonObject(parts.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)p.Value.DeepClone())));
    }

    private static JsonNode Check(bool passed, string failure, params (string Name, JsonNode Value)[] parts)
    {
        var evidence = Evidence(parts);
        return passed ? evidence : throw new CaseFailure(failure + ": " + parts[^1].Value.ToJsonString(), evidence);
    }
}
