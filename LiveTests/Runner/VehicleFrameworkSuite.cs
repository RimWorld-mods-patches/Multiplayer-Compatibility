using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Vehicle Framework, with the Highwayman of Vanilla Vehicles Expanded: a driver's, a gunner's and a passenger's seat,
/// a chemfuel tank, a cargo hold and a turret. Every case starts from a new vehicle on open ground, alike on both peers,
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

    // In the mod's settings window, whose sliders carry no label a request could name.
    private const string RangedDamageSlider = "slider 6";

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

    public VehicleFrameworkSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VF";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VF01", "Client sets the fuel target to half; a colonist fills the tank to just that on both peers", FuelTargetAsync),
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
            new("VF10", "Client loads cargo through the window, after cancelling once, then drops it in the Cargo tab; alike on both peers", LoadCargoAsync),
            new("VF11", "Client orders a stack loaded with the stack's own button, cancels, and orders it again; alike on both peers",
                LoadOrderAsync),
            new("VF12", "Client drags a passenger to the driver's seat; both peers have them there, and the vehicle drives", MoveSeatAsync),
            new("VF13", "Client can use the turret only with a gunner; a burst does the same damage on both peers, and one stopped in time none",
                TurretAsync),
            new("VF14", "Client rejoins with a crewed, part-fuelled, loaded vehicle; it is unchanged, and the client can drive it", RejoinAsync),
            new("VF15", "Client has a colonist under anesthetic carried into the vehicle; both peers have them in a seat", HaulAsync),
            new("VF16", "Client picks a new colour; a colonist paints the vehicle in it on both peers", PaintAsync),
            new("VF17", "Client marks cells for vehicles to avoid, then to prefer, then clears them; both peers have the same",
                RoadAsync),
            // Last: a failure would leave the damage changed.
            new("VF18", "Client doubles ranged damage in the mod's settings; a hit costs both peers' vehicles twice as much, until a reset",
                DamageSettingAsync),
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
        await RunAsync(v => Coordinates(v)[0] > start[0]);
        var driving = await PeersAsync(v => (string?)v["job"] == "Goto");
        await UseAsync("drive", new JsonObject { ["dx"] = start[0] - 7 - Coordinates(driving)[0], ["queue"] = true });
        var queued = await PeersAsync(v => (int)v["queued_moves"]! == 1);
        // Towards the first stop, which a second order that replaced the first would never do, then on to the second.
        await RunAsync(v => Coordinates(v)[0] >= start[0] + 5);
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
        await RunAsync(v => (bool)v["moving"]! && Cell(v) != Cell(before));
        var moving = await PeersAsync(v => (bool)v["moving"]!);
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

    private async Task LayOutAsync(JsonObject layout)
    {
        await host.InvokeAsync("pause", ct);
        layout["def"] = "VVE_Highwayman";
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
