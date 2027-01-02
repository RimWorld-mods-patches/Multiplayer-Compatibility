using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// Vehicle Framework on the world map: vehicle caravans, formed on the map or already on their way, and vehicles that fly.
// What a player does runs from one peer's interface, through the windows, buttons and orders the player has.
public static partial class Actions
{
    private const string Flyer = "flyer";

    // Every change of where the caravans and flying vehicles are, with its tick, in the order this peer saw them.
    private static readonly List<string> worldLog = [];

    private static readonly Dictionary<int, string> worldSeen = [];

    private static void RegisterVehicleWorld()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(VehicleToWorld));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(VehicleCamp));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(BlockCampEdge));
        RegisterVehicleFlight();
        ExactConditions["vehicle caravan"] = _ => () => VehicleCaravans.Any();
        ExactConditions["vehicle caravan left"] = request =>
        {
            var tile = Int(request, "tile", -1);
            var orStopped = Flag(request, "or_stopped");
            return () => VehicleCaravans.Any(c => c.Tile.tileId != tile || (orStopped && !(bool)ReadPath(c, "vehiclePather.Moving")));
        };
        ExactConditions["flying"] = _ => () => Find.WorldObjects.AllWorldObjects.Any(o => o.GetType().Name == "AerialVehicleInFlight");
        ExactConditions["new map"] = _ =>
        {
            var maps = Find.Maps.Count;
            return () => Find.Maps.Count > maps;
        };
        ExactConditions["flyer on another map"] = _ => () =>
            SpawnedPawn(Flyer) is { } flyer && flyer.Map != Find.Maps.First();
        StateGroups["vehicle_world"] = _ => VehicleWorldState();
        StateGroups["form_window"] = _ => FormWindowState();
        StateGroups["viewed_map"] = _ => Find.CurrentMap?.Tile.tileId;
        StateGroups["vehicle_settings_file"] = _ => VehicleSettingsFile();
        GuiHarmony.Patch(AccessTools.Method("Vehicles.World.TransferableVehicleWidget:DrawCard"),
            prefix: new HarmonyMethod(typeof(Actions), nameof(ClickVehicleRow)) { priority = Priority.First },
            finalizer: new HarmonyMethod(typeof(Actions), nameof(AfterVehicleRow)) { priority = Priority.Last });
        GuiHarmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.Checkbox),
            [typeof(Vector2), typeof(bool).MakeByRefType(), typeof(float), typeof(bool), typeof(bool), typeof(Texture2D), typeof(Texture2D)]),
            postfix: new HarmonyMethod(typeof(Actions), nameof(ClickVehicleCheckbox)));
        GuiHarmony.Patch(AccessTools.Method("Vehicles.World.VehicleCaravan:Tick"),
            postfix: new HarmonyMethod(typeof(Actions), nameof(LogWorldObject)));
        GuiHarmony.Patch(AccessTools.Method("Vehicles.World.AerialVehicleInFlight:Tick"),
            postfix: new HarmonyMethod(typeof(Actions), nameof(LogWorldObject)));
    }

    private static void LogWorldObject(WorldObject __instance)
    {
        var moving = __instance is Caravan ? $" moving {ReadPath(__instance, "vehiclePather.Moving")}" : "";
        var now = $"{__instance.def.defName} tile {__instance.Tile.tileId}{moving}";
        if (!worldSeen.TryGetValue(__instance.ID, out var seen) || seen != now)
        {
            worldSeen[__instance.ID] = now;
            worldLog.Add($"{Find.TickManager.TicksGame}: {now}");
        }
    }

    // What an earlier case left in the world, with everyone in it, and names of colonists who are no longer on the map.
    private static void ClearVehicleWorld()
    {
        foreach (var left in Find.WorldObjects.AllWorldObjects.Where(o => o is Caravan { IsPlayerControlled: true }
            || o.def == WorldObjectDefOf.Camp || o.GetType().Name is "StashedVehicle" or "AerialVehicleInFlight").ToList())
        {
            left.Destroy();
        }

        foreach (var name in Crew.Concat([Flyer]).Where(n => Named.ids.ContainsKey(n) && NamedThing(n) is not { Spawned: true }).ToList())
        {
            Named.ids.Remove(name);
        }

        ClearSettlement();
        vehicleToClick = null;
        worldLog.Clear();
        worldSeen.Clear();
    }

    // A second vehicle, one that flies: fuelled, with one of the crew as its operator.
    private static void PlaceFlyer(Map map, IntVec3 cell, string defName, string pilot, bool controlInFlight = false, JsonElement cargo = default)
    {
        if (Named.ids.ContainsKey(Flyer) && NamedThing(Flyer) is Pawn { Destroyed: false } old)
        {
            Call(old, "DisembarkAll");
            old.Destroy();
        }

        Named.ids.Remove(Flyer);
        if (defName == null)
        {
            return;
        }

        var def = GenDefDatabase.GetDef(AccessTools.TypeByName("Vehicles.VehicleDef"), defName);
        // Both flying vehicles of the mods say no here, against the framework's default. The next layout sets it again.
        var launcher = ((ThingDef)def).comps.First(c => c.GetType().Name == "CompProperties_VehicleLauncher");
        AccessTools.Field(launcher.GetType(), "controlInFlight").SetValue(launcher, controlInFlight);
        var flyer = (Pawn)AccessTools.Method("Vehicles.VehicleSpawner:GenerateVehicle", [def.GetType(), typeof(Faction)])
            .Invoke(null, [def, Faction.OfPlayer]);
        GenSpawn.Spawn(flyer, cell, map, Rot4.North);
        Named.ids[Flyer] = flyer.thingIDNumber;
        AccessTools.Method("Vehicles.CompFueledTravel:Refuel", [typeof(float)])
            .Invoke(ReadPath(flyer, "CompFueledTravel"), [ReadPath(flyer, "CompFueledTravel.FuelCapacity")]);
        var seat = Seat(flyer, "Operator");
        Require((bool)AccessTools.Method(flyer.GetType(), "TryAddPawn", [typeof(Pawn), seat.GetType()])
            .Invoke(flyer, [CrewMember(pilot), seat]), $"{pilot} could not take the operator's seat");
        if (cargo.ValueKind == JsonValueKind.Object)
        {
            AddCargo(flyer, cargo);
        }
    }

    /// <summary>
    /// Takes the laid out vehicle, with those in it, off the map on every peer: a caravan that stands on the colony's tile.
    /// </summary>
    [DebugAction(Category, "Live: vehicle to world", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void VehicleToWorldRequest()
    {
        VehicleToWorld();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void VehicleToWorld()
    {
        RequireSynchronized("Taking a vehicle to the world must be synchronized");
        var vehicle = (Pawn)NamedThing(Vehicle);
        var tile = vehicle.Map.Tile;
        var caravan = (Caravan)AccessTools.Method("Vehicles.CaravanHelper:ExitMapAndCreateVehicleCaravan")
            .Invoke(null, [new List<Pawn> { vehicle }, Faction.OfPlayer, tile, tile, PlanetTile.Invalid, false]);
        Require(caravan is { Spawned: true }, "No caravan was made");
        Emit("vehicle_to_world", new { tile = caravan.Tile.tileId });
    }

    /// <summary>
    /// Puts the vehicle caravan on the next tile and has it camp there on every peer: a second map, with the vehicle on it
    /// and its crew still aboard. "second" is the def of another vehicle that stands there, empty, named "spare".
    /// </summary>
    [DebugAction(Category, "Live: vehicle camp", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void VehicleCampRequest()
    {
        VehicleCamp(Str(Request(), "second"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void VehicleCamp(string second)
    {
        RequireSynchronized("Camping must be synchronized");
        var caravan = VehicleCaravanInWorld();
        caravan.Tile = ReachableTile(caravan.Tile, VehicleDefs(caravan), 1);
        // As the caravan's camp button does.
        var map = GetOrGenerateMapUtility.GetOrGenerateMap(caravan.Tile, WorldObjectDefOf.Camp.overrideMapSize ?? Find.World.info.initialMapSize,
            WorldObjectDefOf.Camp);
        map.Parent.SetFaction(Faction.OfPlayer);
        CaravanEnterMapUtility.Enter(caravan, map, CaravanEnterMode.Center, CaravanDropInventoryMode.DoNotDrop);
        Require(NamedThing(Vehicle) is { Spawned: true } vehicle && vehicle.Map == map, "The vehicle is not at the camp");
        if (second != null)
        {
            var def = GenDefDatabase.GetDef(AccessTools.TypeByName("Vehicles.VehicleDef"), second);
            var spare = (Pawn)AccessTools.Method("Vehicles.VehicleSpawner:GenerateVehicle", [def.GetType(), typeof(Faction)])
                .Invoke(null, [def, Faction.OfPlayer]);
            var free = CellRect.WholeMap(map).ContractedBy(10).Cells.First(c => GenAdj.OccupiedRect(c, Rot4.North, ((ThingDef)def).size)
                .ExpandedBy(1).Cells.All(n => n.Standable(map) && n.GetFirstThing<Pawn>(map) == null));
            GenSpawn.Spawn(spare, free, map, Rot4.North);
            Named.ids[SpareVehicle] = spare.thingIDNumber;
        }

        Emit("vehicle_camped", new { tile = map.Tile.tileId });
    }

    /// <summary>
    /// Puts rock on every cell of the camp where the flying vehicle could land at the map's edge, on every peer. A search for
    /// such a cell then goes differently here than on any other map.
    /// </summary>
    [DebugAction(Category, "Live: block camp edge", allowedGameStates = AllowedGameStates.Playing)]
    public static void BlockCampEdgeRequest()
    {
        BlockCampEdge();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void BlockCampEdge()
    {
        RequireSynchronized("Placing rock must be synchronized");
        var map = CampMap;
        var size = NamedThing(Flyer).def.size;
        foreach (var cell in CellRect.WholeMap(map).ContractedBy(System.Math.Max(size.x, size.z)).EdgeCells.Where(c => !c.Impassable(map)).ToList())
        {
            GenSpawn.Spawn(ThingDefOf.Granite, cell, map);
        }

        Emit("camp_edge_blocked", new { tile = map.Tile.tileId });
    }

    private static Map CampMap => Find.Maps.Single(m => m.Parent.def == WorldObjectDefOf.Camp);

    /// <summary>This player looks at the camp.</summary>
    [DebugAction(Category, "Live: look at camp", allowedGameStates = AllowedGameStates.Playing)]
    public static void LookAtCamp()
    {
        Current.Game.CurrentMap = CampMap;
        CameraJumper.TryHideWorld();
        Emit("looking_at_camp", new { tile = CampMap.Tile.tileId });
    }

    /// <summary>This player looks at the colony again: a map that closes leaves them with the world, where a case can't go on.</summary>
    [DebugAction(Category, "Live: look at colony", allowedGameStates = AllowedGameStates.Playing)]
    public static void LookAtColony()
    {
        Current.Game.CurrentMap = Find.Maps.First();
        CameraJumper.TryHideWorld();
        Emit("looking_at_colony", new { maps = Find.Maps.Count });
    }

    /// <summary>
    /// Does one thing with vehicles and the world from this peer's interface. "do" is: "go" (a right click on a tile "steps"
    /// tiles away that the caravan can reach), "pause" (the caravan's button, which also lets it go on), "repair" (its button),
    /// "leave vehicle" (its button, then the window's accept with all cargo left in it), "recover vehicle" (the order on the
    /// vehicles left at the caravan's tile), "form" (opens the form caravan window), "reform" (the same at the camp, for
    /// everyone there), "seats" ("seats", name to seat key: the vehicle's checkbox in the window's Vehicles tab, then the seat
    /// window's confirm), "pawns" (names, chosen in the window without a vehicle), "close window" (that window, without
    /// cancelling), "vehicle row" (a click on the checkbox of "vehicle" in the window), "route" (the change route button, a
    /// tile "steps" away, the choose button), "send" (the window's button, and yes to its warnings), "leave now" and "cancel
    /// forming" (the vehicle's buttons while its caravan gathers), "launch" (the flying vehicle's button, also in the air: "to"
    /// a tile "steps" away, the "camp", the "settlement" or the "site", with "option" the key of what to do there or the first it can),
    /// "land" (chooses the vehicle that waits over a map), "landing place" (the click on the map that follows it, or a landing
    /// on an open map), "drop in flight" ("count" of "def" from its items tab, or all), "buy" (one of the cheapest thing in the
    /// open trade), "trade" (the caravan's button at a settlement), "gift mode" (the trade window's button), "give" (all of "def"
    /// that the caravan carries), "accept trade" and "save colour" (into the painter's palette).
    /// </summary>
    [DebugAction(Category, "Live: use vehicle world", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void UseVehicleWorld()
    {
        RequireInterface("Use the vehicles from the interface, like a player");
        var request = Request();
        var action = Str(request, "do");
        object done = null;
        switch (action)
        {
            case "go":
                var going = VehicleCaravanInWorld();
                var goal = ReachableTile(going.Tile, VehicleDefs(going), Int(request, "steps", 2));
                AccessTools.Method(typeof(WorldSelector), "AutoOrderToTile").Invoke(Find.WorldSelector, [going, goal]);
                done = goal.tileId;
                break;
            case "pause":
                PressCaravan("CommandPauseCaravan");
                break;
            case "repair":
                PressCaravan("VF_ToggleRepairVehicle");
                break;
            case "leave vehicle":
                PressCaravan("VF_CommandDisembark");
                var stash = WindowNamed("Dialog_StashVehicle");
                if ((bool)Call(stash, "TransferPawns"))
                {
                    stash.Close(doCloseSound: false);
                }

                break;
            case "recover vehicle":
                var left = Find.WorldObjects.AllWorldObjects.Single(o => o.GetType().Name == "StashedVehicle");
                var walkers = Find.WorldObjects.Caravans.Single(c => c.IsPlayerControlled && c.Tile == left.Tile);
                var recover = left.GetFloatMenuOptions(walkers).First(o => o.Label == "VF_RecoverVehicles".Translate());
                Require(!recover.Disabled && recover.action != null, $"The order is disabled: {recover.Label}");
                recover.action();
                break;
            case "form":
                // What each of the buttons that form a caravan does.
                Find.WindowStack.Add(new Dialog_FormCaravan(Find.Maps.First()));
                break;
            case "reform":
                Find.WindowStack.Add(new Dialog_FormCaravan(NamedThing(Vehicle).Map, reform: true));
                break;
            case "seats":
                TakeSeats(FormWindow(), request.GetProperty("seats").EnumerateObject().ToDictionary(s => s.Name, s => s.Value.GetString()));
                break;
            case "pawns":
                Require(cargoToAsk == null, "Another count is still being set");
                FormTab("PawnsTab");
                cargoToAsk = (Str(request, "pawn"), 1);
                break;
            case "route":
                done = ChooseRoute(FormWindow(), Int(request, "steps", 2));
                break;
            case "send":
                Call(FormWindow(), "TrySend");
                if (Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault() is { } warning)
                {
                    done = warning.text.ToString();
                    Find.WindowStack.TryRemove(warning, doCloseSound: false);
                    warning.buttonAAction();
                }

                break;
            case "close window":
                FormWindow().Close(doCloseSound: false);
                break;
            case "vehicle row":
                FormTab("VF_Vehicles");
                vehicleToClick = NamedThing(Str(request, "vehicle") ?? Vehicle);
                break;
            case "leave now":
                PressVehicle("VF_ForceLeaveCaravan");
                break;
            case "cancel forming":
                PressVehicle("CommandCancelFormingCaravan");
                break;
            case "launch":
                done = Fly(Int(request, "steps", 3), Str(request, "to"), Str(request, "option"));
                break;
            case "land":
                ChooseToLand();
                break;
            case "landing place":
                done = ClickLanding();
                break;
            case "buy":
                done = BuyOne();
                break;
            case "trade":
                PressCaravan("CommandTrade");
                break;
            case "gift mode":
                MP.WorldComp.trading.Single().ToggleGiftMode();
                break;
            case "give":
                GiveAll(Str(request, "def"));
                break;
            case "accept trade":
                MP.WorldComp.trading.Single().TryExecute();
                break;
            case "drop in flight":
                DropInFlight(Str(request, "def"), Int(request, "count", 0));
                break;
            case "save colour":
                SavePaletteColour(new Color(0.125f, 0.25f, 0.5f));
                break;
            default:
                throw new InvalidOperationException($"Unknown thing to do with vehicles in the world: {action}");
        }

        Emit("vehicle_world_used", new { action, done });
    }

    private static IEnumerable<Caravan> VehicleCaravans => Find.WorldObjects.Caravans.Where(c => c.GetType().Name == "VehicleCaravan");

    private static Caravan VehicleCaravanInWorld()
    {
        var caravan = VehicleCaravans.FirstOrDefault();
        Require(caravan != null, "No vehicle caravan is in the world");
        return caravan;
    }

    private const string SpareVehicle = "spare";

    // The vehicle whose row in the form caravan window gets a click on its next draw, and the row's draw it happens in.
    private static Thing vehicleToClick;
    private static bool clickingRow;
    private static EventType heldEvent;

    private static void PressVehicle(string labelKey)
    {
        var vehicle = (Pawn)NamedThing(Vehicle);
        SelectOnly(vehicle);
        var button = vehicle.GetGizmos().OfType<Command>().FirstOrDefault(c => c.Label == labelKey.Translate());
        Require(button != null, $"The vehicle has no button {labelKey}");
        Press(button);
    }

    // The window draws the row for a click as it does for a repaint, only without painting.
    private static void ClickVehicleRow(TransferableOneWay transferable)
    {
        if (vehicleToClick != null && transferable.AnyThing == vehicleToClick && Event.current.type == EventType.Repaint)
        {
            clickingRow = true;
            heldEvent = Event.current.type;
            Event.current.type = EventType.MouseUp;
        }
    }

    private static void ClickVehicleCheckbox(ref bool checkOn)
    {
        if (clickingRow && vehicleToClick != null)
        {
            checkOn = !checkOn;
            vehicleToClick = null;
        }
    }

    private static void AfterVehicleRow()
    {
        if (clickingRow)
        {
            clickingRow = false;
            Event.current.type = heldEvent;
        }
    }

    // As the painter does with the colours it shows, for a slot of its palette.
    private static void SavePaletteColour(Color colour)
    {
        var storage = ReadPath(AccessTools.Field("Vehicles.VehicleMod:settings").GetValue(null), "colorStorage");
        Call(storage, "AddPalette", colour, colour, colour, 0);
    }

    // This player's own settings file, as the game would read it at its next start.
    private static object VehicleSettingsFile()
    {
        var mod = LoadedModManager.ModHandles.First(m => m.GetType().FullName == "Vehicles.VehicleMod");
        var path = (string)AccessTools.Method(typeof(LoadedModManager), "GetSettingsFilename").Invoke(null, [mod.Content.FolderName, mod.GetType().Name]);
        var text = System.IO.File.Exists(path) ? System.IO.File.ReadAllText(path) : "";
        return new { has_colour = text.Contains("0.125, 0.250, 0.500"), has_double_damage = text.Contains("<rangedDamageMultiplier>2<") };
    }

    // The form caravan window as this player sees it.
    private static object FormWindowState()
    {
        var window = Find.WindowStack.Windows.OfType<Dialog_FormCaravan>().LastOrDefault();
        return window == null ? null : new
        {
            chosen = window.transferables.Where(t => t.CountToTransfer > 0 && t.AnyThing is Pawn).Select(t => ThingName(t.AnyThing)).OrderBy(n => n).ToArray(),
            seats = ((IEnumerable)ReadPath(AccessTools.Field("Vehicles.CaravanHelper:assignedSeats").GetValue(null), "AllAssignments.Values")).Cast<object>()
                .Select(s => $"{ThingName((Thing)ReadPath(s, "pawn"))} {ReadPath(s, "handler.role.key")}").OrderBy(n => n).ToArray(),
        };
    }

    private static List<Def> VehicleDefs(Caravan caravan)
    {
        return ((IEnumerable)ReadPath(caravan, "VehiclesListForReading")).Cast<Pawn>().Select(v => (Def)v.def).Distinct().ToList();
    }

    private static void PressCaravan(string labelKey)
    {
        var caravan = VehicleCaravanInWorld();
        // The game's own pause button is there as well, before the mod's, and does nothing for vehicles.
        var button = caravan.GetGizmos().OfType<Command>().LastOrDefault(c => c.Label == labelKey.Translate());
        Require(button != null, $"The caravan has no button {labelKey}");
        Press(button);
    }

    // The first empty tile that many steps away which all the vehicles can drive to.
    private static PlanetTile ReachableTile(PlanetTile from, List<Def> vehicles, int steps)
    {
        return ReachableTiles(from, vehicles, steps)[0];
    }

    private static List<PlanetTile> ReachableTiles(PlanetTile from, List<Def> vehicles, int steps)
    {
        var grid = AccessTools.Property("Vehicles.World.WorldVehiclePathGrid:Instance").GetValue(null);
        var reachability = AccessTools.Field(grid.GetType(), "reachability").GetValue(grid);
        var passable = AccessTools.Method(grid.GetType(), "Passable");
        var canReach = vehicles.Count == 0 ? null
            : AccessTools.Method(reachability.GetType(), "CanReach", [vehicles[0].GetType(), typeof(PlanetTile), typeof(PlanetTile)]);
        var seen = new HashSet<PlanetTile> { from };
        var edge = new List<PlanetTile> { from };
        for (var step = 0; step < steps; step++)
        {
            var next = new List<PlanetTile>();
            foreach (var tile in edge)
            {
                var around = new List<PlanetTile>();
                Find.WorldGrid.GetTileNeighbors(tile, around);
                next.AddRange(around.Where(n => !Find.World.Impassable(n) && seen.Add(n) && vehicles.All(v => (bool)passable.Invoke(grid, [n, v]))));
            }

            edge = next;
        }

        var found = edge.Where(t => !Find.WorldObjects.AnyWorldObjectAt(t)
            && vehicles.All(v => (bool)canReach.Invoke(reachability, [v, from, t]))).ToList();
        Require(found.Count > 0, $"No tile {steps} steps from {from} can be reached");
        return found;
    }

    private static Window WindowNamed(string type)
    {
        var window = Find.WindowStack.Windows.LastOrDefault(w => w.GetType().Name == type);
        Require(window != null, $"No window {type} is open: {string.Join(", ", Find.WindowStack.Windows.Select(w => w.GetType().Name))}");
        return window;
    }

    private static Dialog_FormCaravan FormWindow()
    {
        var window = Find.WindowStack.Windows.OfType<Dialog_FormCaravan>().LastOrDefault();
        Require(window != null, "The form caravan window is not open");
        return window;
    }

    private static void FormTab(string labelKey)
    {
        FormWindow();
        var tabs = (List<TabRecord>)AccessTools.Field(typeof(Dialog_FormCaravan), "tabsList").GetValue(null);
        var tab = tabs.FirstOrDefault(t => t.label == labelKey.Translate());
        Require(tab != null, $"The form caravan window has no tab {labelKey}, only: {string.Join(", ", tabs.Select(t => t.label))}");
        tab.clickedAction();
    }

    // The vehicle's checkbox opens the seat window, where the player adds colonists to seats and confirms.
    private static void TakeSeats(Dialog_FormCaravan window, Dictionary<string, string> seats)
    {
        FormTab("VF_Vehicles");
        var vehicle = (Pawn)NamedThing(Vehicle);
        var pawns = window.transferables.Where(t => t.AnyThing is Pawn && !t.AnyThing.def.GetType().Name.Equals("VehicleDef")).ToList();
        var row = window.transferables.Single(t => t.AnyThing == vehicle);
        var info = AccessTools.Property("Vehicles.World.CaravanFormation:Current").GetValue(null);
        Require(info != null, "The mod does not know of the open window");
        var dialog = (Window)Activator.CreateInstance(AccessTools.TypeByName("Vehicles.World.Dialog_AssignSeats"), info, pawns, row);
        Find.WindowStack.Add(dialog);
        var assigner = ReadPath(dialog, "assigner");
        foreach (var seat in seats)
        {
            Call(assigner, "SetAssignment", Activator.CreateInstance(AccessTools.TypeByName("Vehicles.AssignedSeat"),
                CrewMember(seat.Key), Seat(vehicle, seat.Value)));
        }

        object[] reason = [null];
        var confirmed = (bool)AccessTools.Method(dialog.GetType(), "FinalizeSeats").Invoke(dialog, reason);
        dialog.Close(doCloseSound: false);
        Require(confirmed, $"The seats were not taken: {reason[0]}");
    }

    private static int ChooseRoute(Dialog_FormCaravan window, int steps)
    {
        var map = Find.Maps.First();
        var vehicles = window.transferables.Where(t => t.CountToTransfer > 0 && t.AnyThing.def.GetType().Name == "VehicleDef")
            .Select(t => (Def)t.AnyThing.def).Distinct().ToList();
        var goal = ReachableTile(map.Tile, vehicles, steps);
        if (vehicles.Count == 0)
        {
            window.Notify_ChoseRoute(goal);
            return goal.tileId;
        }

        AccessTools.Method("Vehicles.Patch_FormCaravanDialog:WorldRoutePannerReroute")
            .Invoke(null, [Find.WorldRoutePlanner, window, map, ReadPath(window, "autoSelectTravelSupplies")]);
        var planner = Find.World.components.Single(c => c.GetType().Name == "VehicleRoutePlanner");
        AccessTools.Method(planner.GetType(), "TryAddWaypoint").Invoke(planner, [goal, false]);
        Require(((ICollection)ReadPath(planner, "waypoints")).Count == 2, "The planner did not take the tile");
        ((Action<PlanetTile>)ReadPath(planner, "onChooseRouteCallback"))(goal);
        Call(planner, "Stop");
        CameraJumper.TryHideWorld();
        return goal.tileId;
    }

    private static object WorldVehicle(Pawn vehicle)
    {
        return new
        {
            def = vehicle.def.defName,
            fuel = Math.Round((float)ReadPath(vehicle, "CompFueledTravel.Fuel"), 3),
            health = Math.Round(((IEnumerable)ReadPath(vehicle, "statHandler.components")).Cast<object>()
                .Sum(c => (float)ReadPath(c, "Health")), 2),
            seats = ((IEnumerable)ReadPath(vehicle, "handlers")).Cast<object>()
                .ToDictionary(s => (string)ReadPath(s, "role.key"), s => SeatedIn(s).Select(ThingName).ToArray()),
            cargo = vehicle.inventory.innerContainer.GroupBy(t => t.def.defName).OrderBy(g => g.Key)
                .ToDictionary(g => g.Key, g => g.Sum(t => t.stackCount)),
        };
    }

    private static object VehicleWorldState()
    {
        var session = Find.Maps.SelectMany(m => m.MpComp().sessionManager.AllSessions).ToList();
        var flyer = Named.ids.ContainsKey(Flyer) ? NamedThing(Flyer) as Pawn : null;
        return new
        {
            caravans = Find.WorldObjects.Caravans.Where(c => c.IsPlayerControlled).OrderBy(c => c.ID).Select(c =>
            {
                var vehicles = c.GetType().Name == "VehicleCaravan";
                var pather = vehicles ? ReadPath(c, "vehiclePather") : c.pather;
                return new
                {
                    vehicle_caravan = vehicles,
                    tile = c.Tile.tileId,
                    moving = (bool)ReadPath(pather, "Moving"),
                    paused = (bool)ReadPath(pather, "Paused"),
                    destination = ((PlanetTile)ReadPath(pather, "Destination")).tileId,
                    cost_left = Math.Round((float)ReadPath(pather, "nextTileCostLeft"), 2),
                    repairing = vehicles && (bool)ReadPath(c, "Repairing"),
                    on_foot = c.pawns.InnerListForReading.Where(p => p.def.GetType().Name != "VehicleDef").Select(ThingName).ToArray(),
                    vehicles = c.pawns.InnerListForReading.Where(p => p.def.GetType().Name == "VehicleDef").Select(WorldVehicle).ToArray(),
                };
            }).ToArray(),
            left_vehicles = Find.WorldObjects.AllWorldObjects.Where(o => o.GetType().Name == "StashedVehicle").Select(o => new
            {
                tile = o.Tile.tileId,
                vehicles = ((IEnumerable)ReadPath(o, "stash")).OfType<Pawn>().Select(WorldVehicle).ToArray(),
            }).ToArray(),
            flying = Find.WorldObjects.AllWorldObjects.Where(o => o.GetType().Name == "AerialVehicleInFlight").Select(o => new
            {
                vehicle = WorldVehicle((Pawn)ReadPath(o, "vehicle")),
                to = ((IEnumerable)ReadPath(o, "flightPath.Path")).Cast<object>().Select(n => ((PlanetTile)ReadPath(n, "Tile")).tileId).ToArray(),
            }).ToArray(),
            maps = Find.Maps.Count,
            flyer_on_map = flyer is { Spawned: true },
            flyer_at = flyer is { Spawned: true } ? $"{flyer.Map.Tile.tileId} {flyer.Position}" : null,
            waiting_to_land = session.Count(s => s.GetType().Name == "FlyingVehicleTargetedLandingSession"),
            gathering = Find.Maps.First().lordManager.lords.Where(l => l.LordJob is LordJob_FormAndSendCaravan
                || l.LordJob.GetType().Name == "LordJob_FormAndSendVehicles").Select(l => l.CurLordToil.GetType().Name).ToArray(),
            road_cost = RoadCost(),
            roads_ignore_biomes = (bool)ReadPath(AccessTools.Field("Vehicles.VehicleMod:settings").GetValue(null), "main.ignoreBiomeCostOnRoads"),
            trades = TradeStates(),
            settlement_stock = SettlementStock(),
            settlement_tile = SettlementOfCase?.Tile.tileId,
            site_tile = SiteOfCase?.Tile.tileId,
            goodwill = SettlementOfCase?.Faction.PlayerGoodwill,
            forming = session.Where(s => s.GetType().Name == "CaravanFormingSession").Select(s => new
            {
                destination = ((PlanetTile)ReadPath(s, "destinationTile")).tileId,
                chosen = ((List<TransferableOneWay>)ReadPath(s, "transferables")).Where(t => t.CountToTransfer > 0 && t.AnyThing is Pawn)
                    .Select(t => ThingName(t.AnyThing)).OrderBy(n => n).ToArray(),
            }).ToArray(),
            loading = session.Count(s => s.GetType().Name == "LoadVehicleCargoSession"),
            log = worldLog.ToArray(),
        };
    }

    // What the route planner shows for the first tile with a road that is not easy country.
    private static double? RoadCost()
    {
        var grid = AccessTools.Property("Vehicles.World.WorldVehiclePathGrid:Instance").GetValue(null);
        var def = GenDefDatabase.GetDef(AccessTools.TypeByName("Vehicles.VehicleDef"), "VVE_Highwayman");
        var passable = AccessTools.Method(grid.GetType(), "Passable");
        roadTile ??= Enumerable.Range(0, Find.WorldGrid.TilesCount).Select(i => new PlanetTile(i)).FirstOrDefault(t =>
            Find.WorldGrid[t] is SurfaceTile { Roads.Count: > 0 } tile && tile.PrimaryBiome.movementDifficulty > 1f
            && (bool)passable.Invoke(grid, [t, def]));
        return Math.Round((float)AccessTools.Method(grid.GetType(), "PerceivedMovementDifficultyAt").Invoke(grid, [roadTile.Value, def]), 3);
    }

    private static PlanetTile? roadTile;

    // Which of the windows of a case are open on this peer: each player's own.
    private static object VehicleWindowState()
    {
        return Find.WindowStack.Windows.Select(w => w.GetType().Name)
            .Where(n => n is "Dialog_LoadCargo" or "CaravanFormingProxy" or "Dialog_StashVehicle").ToArray();
    }
}
