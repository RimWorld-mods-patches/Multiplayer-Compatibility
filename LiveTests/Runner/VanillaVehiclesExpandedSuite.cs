using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Vanilla Vehicles Expanded, apart from what <see cref="VehicleFrameworkSuite"/> already does with its vehicles: garage
/// doors, the handbrake and its setting, the flamethrower that fires fuel, and the refuelling pump. No vehicle of the mod
/// has a fridge, a reloadable launcher or a wreck to restore, though it has code for them and other mods can use it, so the
/// test mod gives these to defs no other suite uses. The client alone acts, with the mod's own buttons and settings window.
/// </summary>
internal sealed class VanillaVehiclesExpandedSuite : VehicleSuite
{
    private const string ModId = "oskarpotocki.vanillavehiclesexpanded";

    private const string Fuel = "Chemfuel";
    private const string HandbrakeCheckbox = "Handbrake deals damage";

    // Opening and closing garage doors is this work.
    private const string Basic = "BasicWorker";

    private const string OpenOrder = "VVE_Open", CloseOrder = "VVE_Close", RestoreOrder = "VVE_RestoreWreck";
    private const string OpenJob = "VVE_OpenGarage";

    private const string ManualDoor = "VVE_GarageDoor", WideDoor = "VVE_GarageDoorLarge", PoweredDoor = "VVE_GarageAutoDoor";

    // How long a door takes to open or close.
    private const int DoorTicks = 120;

    // What a shot of the flamethrower takes, and what filling both charges of the launcher takes.
    private const double ShotFuel = 5, LauncherFuel = 10;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vanilla-vehicles-expanded",
        "Vanilla Vehicles Expanded",
        [
            VanillaExpandedFramework,
            new("smashphil.vehicleframework", "Vehicle Framework", "https://steamcommunity.com/sharedfiles/filedetails/?id=3014915404"),
            new(ModId, "Vanilla Vehicles Expanded", "https://steamcommunity.com/sharedfiles/filedetails/?id=3014906877"),
            Compat,
        ],
        (h, c, t) => new VanillaVehiclesExpandedSuite(h, c, t));

    public VanillaVehiclesExpandedSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VVE";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VVE01", "Client orders a garage door opened, cancels while a colonist is on the way, then has it opened and closed; alike on both peers",
                ManualDoorAsync),
            new("VVE02", "Client opens and closes a powered garage door with its button; it moves at the same ticks on both peers", PoweredDoorAsync),
            new("VVE03", "Client cannot drive out of a closed garage, and can once the door is open; alike on both peers", DriveOutAsync),
            new("VVE04", "Client rejoins while one door opens and another is ordered open; both open on both peers", RejoinAsync),
            new("VVE05", "A vehicle brakes without the handbrake's damage; client switches that off, and both games have it off, also after the client joins again",
                HandbrakeAsync),
            new("VVE06", "Client unloads the flamethrower into the tank, loads it from the tank and fires; both peers have the same fuel and shells",
                FlamethrowerAsync),
            new("VVE07", "Client drives a vehicle to the refuelling pump; it takes the pump's fuel alike on both peers", PumpAsync),
            new("VVE08", "Client switches a vehicle's fridge on and off; it takes fuel and keeps the cargo fresh on both peers", FridgeAsync),
            new("VVE09", "Client fires a vehicle's smoke launcher empty and reloads it from the tank; alike on both peers", LauncherAsync),
            new("VVE10", "Client orders a wreck restored, cancels, orders it again, then cancels the frame; both peers have the wreck back",
                WreckAsync),
        ];
    }

    private async Task<JsonNode> ManualDoorAsync()
    {
        const int far = 14;
        await LayOutAsync(new JsonObject { ["work"] = Basic });
        await BuildAsync(Doors((ManualDoor, far)));
        await GarageAsync(g => Closed(g, far) && Orders(g, far) == "");
        await PressAsync("open", far);
        var ordered = await GarageAsync(g => Orders(g, far) == OpenOrder);
        await RunUntilStoppedAsync("worker job", new JsonObject { ["job"] = OpenJob, ["within"] = 2000 });
        await PressAsync("cancel", far);
        var cancelled = await GarageAsync(g => Orders(g, far) == "" && Closed(g, far));
        // Longer than the walk to the door and its opening take.
        await RunFastAsync(900);
        var idle = await GarageAsync();
        await PressAsync("open", far);
        await UntilMovingAsync(far);
        var opening = await GarageAsync();
        await RunFastAsync("garage door", DoorTicks + 60, new JsonObject { ["dx"] = far, ["opened"] = true });
        var opened = await GarageAsync();
        await PressAsync("close", far);
        await GarageAsync(g => Orders(g, far) == CloseOrder);
        await PressAsync("cancel", far);
        await GarageAsync(g => Orders(g, far) == "");
        await PressAsync("close", far);
        await UntilMovingAsync(far);
        var closing = await GarageAsync();
        await RunFastAsync("garage door", DoorTicks + 60, new JsonObject { ["dx"] = far, ["opened"] = false });
        var closed = await GarageAsync();
        return Check(Closed(idle, far) && (string?)idle["worker"]!["job"] != OpenJob
                && !Opened(opening, far) && Left(opening, far, "opens_in") > 0 && Opened(opened, far) && Orders(opened, far) == ""
                && Opened(closing, far) && Left(closing, far, "closes_in") > 0 && Closed(closed, far),
            "The door did not open and close only as ordered", ("ordered", ordered), ("cancelled", cancelled), ("idle", idle),
            ("opening", opening), ("opened", opened), ("closing", closing), ("closed", closed));
    }

    private async Task<JsonNode> PoweredDoorAsync()
    {
        const int near = 6;
        await LayOutAsync([]);
        await BuildAsync(Doors((PoweredDoor, near)));
        await RunFastAsync("garage powered", 1000, new JsonObject { ["dx"] = near });
        var before = await GarageAsync(g => Closed(g, near));
        await PressAsync("open", near);
        var opening = await GarageAsync(g => Left(g, near, "opens_in") > 0);
        await RunFastAsync("garage door", DoorTicks + 60, new JsonObject { ["dx"] = near, ["opened"] = true });
        var opened = await GarageAsync();
        // The opened door is a new one, which has to get its power.
        await RunFastAsync("garage powered", 1000, new JsonObject { ["dx"] = near });
        await PressAsync("close", near);
        var closing = await GarageAsync(g => Left(g, near, "closes_in") > 0);
        await RunFastAsync("garage door", DoorTicks + 60, new JsonObject { ["dx"] = near, ["opened"] = false });
        var closed = await GarageAsync();
        return Check(!Opened(opening, near) && Opened(opened, near) && Opened(closing, near) && Closed(closed, near),
            "The powered door did not open and close", ("before", before), ("opening", opening), ("opened", opened), ("closing", closing), ("closed", closed));
    }

    private async Task<JsonNode> DriveOutAsync()
    {
        const int near = 6, outside = 12;
        await LayOutAsync(Crewed());
        var garage = Doors((WideDoor, near));
        garage["room"] = true;
        await BuildAsync(garage);
        var before = await PeersAsync();
        await StartEngineAsync();
        await UseAsync("drive", new JsonObject { ["dx"] = outside });
        await RunFastAsync(400);
        var blocked = await PeersAsync();
        // The worker, who had no work until now, stands inside.
        await PressAsync("open", near);
        await WorkAsync();
        await RunFastAsync("garage door", 3000, new JsonObject { ["dx"] = near, ["opened"] = true });
        var open = await GarageAsync();
        await UseAsync("drive", new JsonObject { ["dx"] = Coordinates(before)[0] + outside - Coordinates(blocked)[0] });
        await RunFastAsync("vehicle at", 3000, new JsonObject { ["x"] = Coordinates(before)[0] + outside });
        var after = await PeersAsync();
        return Check(!(bool)blocked["moving"]! && Coordinates(blocked)[0] < Coordinates(before)[0] + near && Coordinates(after)[0] == Coordinates(before)[0] + outside,
            "The vehicle did not leave the garage only once it was open",
            ("before", before), ("blocked", blocked), ("open", open), ("after", after));
    }

    private async Task<JsonNode> RejoinAsync()
    {
        const int powered = 6, manual = 10;
        await LayOutAsync([]);
        await BuildAsync(Doors((PoweredDoor, powered), (ManualDoor, manual)));
        await RunFastAsync("garage powered", 1000, new JsonObject { ["dx"] = powered });
        await PressAsync("open", manual);
        await PressAsync("open", powered);
        await GarageAsync(g => Left(g, powered, "opens_in") > 0);
        await RunForAsync(30);
        var before = await GarageAsync(g => Left(g, powered, "opens_in") > 0 && Orders(g, manual) == OpenOrder);
        // See the vehicle-framework suite: a client that leaves with a building selected still draws its buttons.
        await client.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray() }, ct);
        var join = await WarmJoinAsync();
        var joined = await GarageAsync(g => Left(g, powered, "opens_in") > 0 && Orders(g, manual) == OpenOrder);
        await RunFastAsync("garage door", DoorTicks + 60, new JsonObject { ["dx"] = powered, ["opened"] = true });
        var first = await GarageAsync();
        await WorkAsync();
        await RunFastAsync("garage door", 3000, new JsonObject { ["dx"] = manual, ["opened"] = true });
        var both = await GarageAsync();
        // The door still opens at the tick it was going to.
        return Check(OpensAt(joined) == OpensAt(before) && Closed(first, manual) && Opened(first, powered) && Opened(both, manual) && Opened(both, powered),
            "The doors did not open after the rejoin", ("before", before), ("join", join), ("joined", joined), ("first", first), ("both", both));

        static int OpensAt(JsonNode g) => (int)g["tick"]! + Left(g, powered, "opens_in");
    }

    // The setting belongs to the game. On 1.7 it does nothing: Vehicle Framework has its own acceleration and handbrake,
    // and takes the mod's away from every vehicle (its RemoveVVEAcceleration.xml). The mod warns and does the damage only
    // with the setting on, so the vehicle brakes before the client switches it off.
    private async Task<JsonNode> HandbrakeAsync()
    {
        await LayOutAsync(Crewed());
        await SettingAsync(true);
        var start = await PeersAsync();
        await StartEngineAsync();
        await UseAsync("drive", new JsonObject { ["dx"] = 12 });
        await RunUntilStoppedAsync("vehicle at", new JsonObject { ["x"] = Coordinates(start)[0] + 5, ["within"] = 2000 });
        var (driving, warned) = (await PeersAsync(v => (bool)v["moving"]!), await WarningsAsync());
        await UseAsync("engine");
        await RunUntilStoppedAsync("vehicle stopped", new JsonObject { ["within"] = 2000 });
        var (stopped, after) = (await PeersAsync(), await WarningsAsync());
        if (after != warned)
        {
            throw new CaseFailure("The mod's handbrake works again: check that both peers take the damage (RIMW-158)", Evidence(("driving", driving), ("stopped", stopped)));
        }

        await UseSettingsAsync(client, ModId, [(HandbrakeCheckbox, false)]);
        await SettingAsync(false);
        // See the vehicle-framework suite: a client that leaves with something selected still draws its buttons.
        await client.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray() }, ct);
        await client.EventAsync("disconnect", "disconnected", ct);
        await Until(async () => await SettingAsync(client) == "True", 30, "The client's own handbrake setting (on) did not come back after it left");
        await JoinAgainAsync();
        await SettingAsync(false);
        await UseSettingsAsync(client, ModId, [(HandbrakeCheckbox, true)]);
        await SettingAsync(true);
        return Check(Coordinates(stopped)[0] < Coordinates(start)[0] + 12, "The vehicle did not stop short",
            ("start", start), ("driving", driving), ("stopped", stopped));
    }

    // A client that has left joins from a fresh join point. Shortly after the last one the host makes no other, and the
    // client then replays this case's commands, which can desync (RIMW-291).
    private async Task JoinAgainAsync()
    {
        await Until(async () => ((await host.SnapshotAsync(ct))["players"] as JsonArray)?.Count == 1, 60, "The host still lists the client after it left");
        await host.EventAsync("arm reload", "reload_armed", ct);
        await host.InvokeAsync("save reload", ct);
        await Until(async () => await host.SnapshotAsync(ct) is var v
            && (bool?)v["reload_reconstructed"] == true && (bool?)v["connected"] == true && (bool?)v["accepting"] == true, 90, "The host made no join point");
        await client.RequestAsync("join", "join_requested", new JsonObject(), ct);
        await WaitPair(timeoutSeconds: 180);
    }

    // Waits until the setting has this value in both games: a change made in the window is a command, which lands later.
    private async Task SettingAsync(bool on)
    {
        var values = "";
        try
        {
            await Until(async () =>
            {
                var (onHost, onClient) = (await SettingAsync(host), await SettingAsync(client));
                values = $"host {onHost}, client {onClient}";
                return onHost == on.ToString() && onClient == on.ToString();
            }, 20, "");
        }
        catch (TimeoutException)
        {
            throw new CaseFailure($"The handbrake setting is not {on} in both games: {values}");
        }
    }

    private async Task<string?> SettingAsync(Peer peer) => (string?)(await ReadSetting(peer, ModId, "handbrakeDealsDamage"))["after"];

    private async Task<JsonNode> FlamethrowerAsync()
    {
        await LayOutAsync(new JsonObject
        {
            ["def"] = "VVE_Bunsen", ["fuel"] = 100, ["ammo"] = Fuel,
            ["seated"] = new JsonObject { ["driver"] = "driver", ["gunner"] = "gunner" },
        });
        // Out of the line of fire.
        await BuildAsync(new JsonObject { ["crew_dx"] = 12 });
        var loaded = await PeersAsync(v => Shells(v) == 1);
        var unhurt = await ExtrasAsync();
        await PressAsync("unload turret");
        var unloaded = await PeersAsync(v => Shells(v) == 0);
        await PressAsync("reload turret");
        var reloaded = await PeersAsync(v => Shells(v) == 1);
        await StartEngineAsync();
        // The reloading shows on the turret for a while, and it takes no target until that is over.
        await RunFastAsync("turret ready", 1200);
        await UseAsync("aim");
        await PeersAsync(v => v["turret_target"] is not null);
        // It loads itself again after the shot, from the tank. Where the flames go is up to chance, but alike on both peers.
        await RunFastAsync("vehicle fuel below", 3000, new JsonObject { ["value"] = (int)(Tanked(reloaded) - ShotFuel + 1) });
        await RunFastAsync(300);
        var fired = await PeersAsync();
        var fires = await ExtrasAsync();
        return Check(Same(Tanked(unloaded), Tanked(loaded) + ShotFuel) && Same(Tanked(reloaded), Tanked(loaded)) && Tanked(fired) <= Tanked(reloaded) - ShotFuel + 0.01
                && (int)fires["crew_injuries"]! <= (int)unhurt["crew_injuries"]!,
            "The flamethrower did not take and give back the fuel of a shot, or hurt its own crew",
            ("unhurt", unhurt), ("loaded", loaded), ("unloaded", unloaded), ("reloaded", reloaded), ("fires", fires), ("fired", fired));
    }

    private async Task<JsonNode> PumpAsync()
    {
        var layout = Crewed();
        layout["fuel"] = 20;
        await LayOutAsync(layout);
        await BuildAsync(new JsonObject { ["pump"] = new JsonObject { ["dx"] = 8, ["fuel"] = 40 } });
        var (before, full) = (await PeersAsync(), await GarageAsync());
        await StartEngineAsync();
        await UseAsync("drive", new JsonObject { ["dx"] = 8 });
        await RunFastAsync("vehicle fuel above", 3000, new JsonObject { ["value"] = 40 });
        await RunFastAsync(200);
        var (after, pump) = (await PeersAsync(), await GarageAsync());
        var (given, taken) = (Pumped(full) - Pumped(pump), Tanked(after) - Tanked(before));
        // The drive there takes a little.
        return Check(given > 20 && taken <= given + 0.01 && taken > given - 5, $"The pump gave {given} and the vehicle has {taken} more",
            ("before", before), ("full", full), ("pump", pump), ("after", after));
    }

    private async Task<JsonNode> FridgeAsync()
    {
        await LayOutAsync(new JsonObject
        {
            ["def"] = "VVE_Traveller", ["fuel"] = Tank, ["cargo"] = new JsonObject { ["Meat_Muffalo"] = 20 },
        });
        var before = await ExtrasAsync(e => !(bool)e["fridge_on"]!);
        if ((double)before["temperature"]! <= 1)
        {
            throw new CaseFailure("It is too cold on this map for food to rot, so a fridge would show nothing", before);
        }

        await RunFastAsync(1000);
        var warm = await ExtrasAsync();
        await PressAsync("fridge");
        var on = await ExtrasAsync(e => (bool)e["fridge_on"]!);
        await RunFastAsync(1000);
        var cold = await ExtrasAsync();
        await PressAsync("fridge");
        await ExtrasAsync(e => !(bool)e["fridge_on"]!);
        await RunFastAsync(300);
        var off = await ExtrasAsync();
        return Check(Rot(warm) > Rot(before) && Rot(cold) == Rot(on) && Same((double)warm["fuel"]!, Tank)
                && (double)cold["fuel"]! < (double)on["fuel"]! - 5 && Same((double)off["fuel"]!, (double)cold["fuel"]!),
            "The fridge did not work only while it was on", ("before", before), ("warm", warm), ("on", on), ("cold", cold), ("off", off));
    }

    private async Task<JsonNode> LauncherAsync()
    {
        await LayOutAsync(new JsonObject { ["def"] = "VVE_Traveller", ["fuel"] = Tank });
        var full = await ExtrasAsync(e => (int)e["charges"]! == 2 && (int)e["smoke_cells"]! == 0);
        await PressAsync("smoke");
        await RunFastAsync("smoke charges", 600, new JsonObject { ["count"] = 1 });
        var one = await ExtrasAsync();
        await RunFastAsync(300);
        await PressAsync("smoke");
        await RunFastAsync("smoke charges", 600, new JsonObject { ["count"] = 0 });
        var empty = await ExtrasAsync();
        await PressAsync("reload smoke");
        var after = await ExtrasAsync(e => (int)e["charges"]! == 2);
        return Check((int)one["smoke_cells"]! > 0 && Same((double)after["fuel"]!, (double)empty["fuel"]! - LauncherFuel),
            "The launcher made no smoke, or did not reload from the tank", ("full", full), ("one", one), ("empty", empty), ("after", after));
    }

    private async Task<JsonNode> WreckAsync()
    {
        await LayOutAsync(new JsonObject { ["work"] = "Construction" });
        await BuildAsync(new JsonObject { ["wreck"] = true });
        var before = await WreckStateAsync(w => w["wreck"] is not null && w["frame"] is null);
        await PressAsync("restore");
        await WreckStateAsync(w => Joined(w) == RestoreOrder);
        await RunUntilStoppedAsync("worker job", new JsonObject { ["job"] = RestoreOrder, ["within"] = 2000 });
        await PressAsync("cancel restore");
        await WreckStateAsync(w => Joined(w) == "");
        // Longer than the walk and the 300 ticks of work take.
        await RunFastAsync(900);
        var idle = await WreckStateAsync();
        await PressAsync("restore");
        await RunFastAsync("wreck restored", 3000);
        var frame = await WreckStateAsync();
        await PressAsync("cancel frame");
        var after = await WreckStateAsync(w => w["frame"] is null);
        return Check(idle["wreck"] is not null && idle["frame"] is null && frame["wreck"] is null && frame["materials"]!.AsObject().Count > 0
                && (string?)after["wreck"] == (string?)before["wreck"],
            "The wreck was not restored and brought back as ordered", ("before", before), ("idle", idle), ("frame", frame), ("after", after));

        static string Joined(JsonNode w) => string.Join(' ', w["orders"]!.AsArray().Select(o => (string?)o));
    }

    private static JsonObject Doors(params (string Def, int Dx)[] doors)
    {
        return new JsonObject
        {
            ["doors"] = new JsonArray(doors.Select(d => (JsonNode)new JsonObject { ["def"] = d.Def, ["dx"] = d.Dx }).ToArray()),
        };
    }

    private async Task BuildAsync(JsonObject layout)
    {
        await host.RequestAsync("garage layout", "garage_layout", layout, ct);
        await PeersAsync();
    }

    private async Task PressAsync(string action, int dx = 0)
    {
        await client.RequestAsync("use garage", "garage_used", new JsonObject { ["do"] = action, ["dx"] = dx }, ct);
    }

    // The client gives the colonist the doors as their only work, and lets them go.
    private async Task WorkAsync()
    {
        await client.RequestAsync("work", "work", new JsonObject { ["pawn"] = "worker", ["work"] = new JsonArray(Basic), ["priority"] = 1 }, ct);
        await client.RequestAsync("draft", "draft", new JsonObject { ["pawn"] = "worker", ["drafted"] = false }, ct);
    }

    // At normal speed: the door moves for only two seconds, and the case has to stop within them.
    private Task UntilMovingAsync(int dx) => RunUntilStoppedAsync("garage moving", new JsonObject { ["dx"] = dx, ["within"] = 2000 });

    private Task RunFastAsync(int ticks) => RunFastAsync("ticks", ticks + 60, new JsonObject { ["count"] = ticks });

    private Task RunFastAsync(string until, int within, JsonObject? with = null)
    {
        with ??= [];
        with["within"] = within;
        return RunUntilStoppedAsync(until, with, "Ultrafast", WaitSeconds);
    }

    private async Task<int> WarningsAsync() => (int)(await GroupAsync("handbrake"))["warnings"]!;

    private Task<JsonObject> GarageAsync(Func<JsonObject, bool>? condition = null) => GroupAsync("garage", condition);

    private Task<JsonObject> ExtrasAsync(Func<JsonObject, bool>? condition = null) => GroupAsync("vehicle_extras", condition);

    private Task<JsonObject> WreckStateAsync(Func<JsonObject, bool>? condition = null) => GroupAsync("wreck", condition);

    // A state group of the test mod, once both peers agree on it and the condition holds.
    private async Task<JsonObject> GroupAsync(string group, Func<JsonObject, bool>? condition = null)
    {
        var pair = await WaitPeersAsync(new JsonObject { [group] = true }, [], condition == null ? null : r => condition(Read(r)));
        return Read(pair[0]);

        JsonObject Read(JsonObject report) => report["state"]![group]!.DeepClone().AsObject();
    }

    private static JsonNode Door(JsonNode garage, int dx) => garage["doors"]![dx.ToString()]!;

    private static bool Opened(JsonNode garage, int dx) => (bool)Door(garage, dx)["opened"]!;

    // Closed and staying so.
    private static bool Closed(JsonNode garage, int dx) => !Opened(garage, dx) && Left(garage, dx, "opens_in") == 0;

    private static int Left(JsonNode garage, int dx, string field) => (int)Door(garage, dx)[field]!;

    private static string Orders(JsonNode garage, int dx) => string.Join(' ', Door(garage, dx)["orders"]!.AsArray().Select(o => (string?)o));

    private static double Pumped(JsonNode garage) => (double)garage["pump_fuel"]!;

    private static double Tanked(JsonNode vehicle) => (double)vehicle["fuel"]!;

    private static int Shells(JsonNode vehicle) => (int)vehicle["shells"]!;

    private static double Rot(JsonNode extras) => (double)extras["rot"]![0]!;

    private static bool Same(double one, double other) => Math.Abs(one - other) < 0.01;
}
