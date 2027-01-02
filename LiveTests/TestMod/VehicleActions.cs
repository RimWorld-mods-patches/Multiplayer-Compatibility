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
using Verse.AI;

namespace LiveTests;

// Vehicle Framework: a vehicle with a driver's, a gunner's and a passenger's seat, a fuel tank, a cargo hold and a
// turret. The layout runs as a synchronized command, so both peers start a case alike; what a player does with the
// vehicle runs from one peer's interface, through the mod's own buttons, menus, tab and windows. The test mod is built
// without the mod's assembly, so it reaches the mod by name.
public static partial class Actions
{
    private const string Vehicle = "vehicle";

    private const string TurretTarget = "target";

    // The one who refuels and loads; the others only sit in the vehicle.
    private const string Worker = "worker";

    private static readonly string[] Crew = ["driver", "gunner", "passenger", Worker];

    // What the client's next draw of the load cargo window does: a count to set for a named thing, then its accept button.
    private static (string Thing, int Count)? cargoToAsk;
    private static bool acceptCargo, haltTurret;

    // Where this peer drags the fuel gauge's target on the next draw of the gauge.
    private static float? fuelTargetToDrag;

    // The vehicle of the last layout that this peer has finished.
    private static int? laidOut;

    private static void RegisterVehicles()
    {
        var pawn = AccessTools.TypeByName("Vehicles.VehiclePawn");
        if (pawn == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(VehicleLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(HitVehicle));
        StateGroups["vehicle"] = _ => VehicleState();
        StateGroups["vehicle_laid_out"] = _ => laidOut;
        StateGroups["vehicle_windows"] = _ => VehicleWindowState();
        RegisterVehicleWorld();
        RegisterVehicleWaits();
        RegisterVehicleCosts();
        RegisterVehiclePaths();
        ExactConditions["vehicle at"] = request =>
        {
            var x = Int(request, "x", 0);
            return () => WaitingFor is { } vehicle && vehicle.Position.x >= x;
        };
        // Patched before anything calls them, so that no caller can have them inlined.
        GuiHarmony.Patch(AccessTools.Method("Vehicles.Dialog_LoadCargo:BottomButtons"),
            prefix: new HarmonyMethod(typeof(Actions), nameof(AcceptOnceAsked)));
        GuiHarmony.Patch(AccessTools.Method(typeof(TransferableUIUtility), nameof(TransferableUIUtility.DoCountAdjustInterface)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(AskForCargo)));
        GuiHarmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonText),
            [typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?)]),
            postfix: new HarmonyMethod(typeof(Actions), nameof(AcceptCargo)));
        GuiHarmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.DraggableBar)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(DragFuelTarget)));
        GuiHarmony.Patch(AccessTools.Method("Vehicles.Rendering.Command_CooldownAction:DrawSubIcons"),
            postfix: new HarmonyMethod(typeof(Actions), nameof(ClickHalt)));
    }

    /// <summary>
    /// Lays out a vehicle case on every peer, on open, cleared ground near the first map's centre: a new vehicle named
    /// "vehicle" of the def "def", facing north, with "fuel" in its tank and "cargo" (def to count) in its hold; the four
    /// colonists of the crew, made on the first layout, with "seated" of them in the vehicle (name to seat key) and the
    /// others beside it, drafted; and "items" on the ground, each {"name", "def", "count", "dx", "dz"} from the vehicle.
    /// With "work", a work type, the colonist "worker" is undrafted and does only that: Hauling, which is also how vehicles
    /// are refuelled and loaded, or Construction, which paints them. "asleep" names a colonist put under anesthetic.
    /// With "ammo" the turret is loaded with that def from the cargo, and a steel wall named "target" stands 11 cells
    /// west. "deploy_time" gives the vehicle's turret a deploy button, and the seconds it takes. "flyer" is the def of a second
    /// vehicle, named "flyer", fuelled, with the colonist "pilot" at its controls and "flyer_cargo" in its hold; with
    /// "control_in_flight" it takes orders in the air. "undrafted" names colonists left
    /// undrafted. With "fish", a def, the vehicle is on a pond where a boat catches that. Every other colonist is drafted. Caravans and vehicles an earlier case left in the world are gone.
    /// </summary>
    [DebugAction(Category, "Live: vehicle layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void VehicleLayoutRequest()
    {
        var request = Request();
        VehicleLayout(Str(request, "def"), request.GetRawText());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void VehicleLayout(string defName, string layoutJson)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        using var json = JsonDocument.Parse(layoutJson);
        var layout = json.RootElement;
        var map = Find.Maps.First();

        laidOut = null;
        stopWhen = null;
        worldCostLog = null;
        // An earlier case that failed may have left a window's session behind, or a caravan that is still forming.
        var sessions = map.MpComp().sessionManager;
        foreach (var session in sessions.AllSessions.Where(s => s.GetType().Name is "LoadVehicleCargoSession" or "CaravanFormingSession").ToList())
        {
            sessions.RemoveSession(session);
        }

        foreach (var lord in map.lordManager.lords.Where(l => l.LordJob is LordJob_FormAndSendCaravan).ToList())
        {
            CaravanFormingUtility.StopFormingCaravan(lord);
        }

        if (Named.ids.ContainsKey(Vehicle) && NamedThing(Vehicle) is Pawn { Destroyed: false } old)
        {
            Call(old, "DisembarkAll");
            old.Destroy();
        }

        PlaceFlyer(map, IntVec3.Invalid, null, null);
        ClearVehicleWorld();
        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        LayWater(map, center, Str(layout, "fish"));
        foreach (var cell in SiteAround(center))
        {
            // Vehicles take only things of the home area.
            map.areaManager.Home[cell] = true;
        }

        foreach (var other in map.mapPawns.FreeColonistsSpawned.ToList())
        {
            other.drafter.Drafted = true;
        }

        var vehicleDef = GenDefDatabase.GetDef(AccessTools.TypeByName("Vehicles.VehicleDef"), defName);
        // No vehicle of the mods deploys, so a case gives one the time it takes; the next layout takes it back.
        if (((ThingDef)vehicleDef).comps.FirstOrDefault(c => c.GetType().Name == "CompProperties_VehicleTurrets") is { } turrets)
        {
            AccessTools.Field(turrets.GetType(), "deployTime").SetValue(turrets,
                layout.TryGetProperty("deploy_time", out var deployTime) ? deployTime.GetSingle() : 0f);
        }

        var vehicle = (Pawn)AccessTools.Method("Vehicles.VehicleSpawner:GenerateVehicle", [vehicleDef.GetType(), typeof(Faction)])
            .Invoke(null, [vehicleDef, Faction.OfPlayer]);
        GenSpawn.Spawn(vehicle, center, map, Rot4.North);
        Named.ids[Vehicle] = vehicle.thingIDNumber;
        ResetVehiclePaths(vehicle);

        for (var i = 0; i < Crew.Length; i++)
        {
            PlaceCrew(Crew[i], map, center + new IntVec3(-4, 0, i - 2));
        }

        if (layout.TryGetProperty("fuel", out var fuel) && fuel.GetSingle() > 0)
        {
            AccessTools.Method("Vehicles.CompFueledTravel:Refuel", [typeof(float)])
                .Invoke(ReadPath(vehicle, "CompFueledTravel"), [fuel.GetSingle()]);
        }

        if (layout.TryGetProperty("cargo", out var cargo))
        {
            AddCargo(vehicle, cargo);
        }

        if (layout.TryGetProperty("seated", out var seated))
        {
            foreach (var entry in seated.EnumerateObject())
            {
                var seat = Seat(vehicle, entry.Value.GetString());
                var boarded = AccessTools.Method(vehicle.GetType(), "TryAddPawn", [typeof(Pawn), seat.GetType()])
                    .Invoke(vehicle, [CrewMember(entry.Name), seat]);
                Require((bool)boarded, $"{entry.Name} could not take the seat {entry.Value.GetString()}");
            }
        }

        if (layout.TryGetProperty("items", out var items))
        {
            foreach (var item in items.EnumerateArray())
            {
                var thing = MakeHaulable(item, map, center + new IntVec3(Int(item, "dx", 0), 0, Int(item, "dz", 0)));
                thing.SetForbidden(false, warnOnFail: false);
                Named.ids[Str(item, "name")] = thing.thingIDNumber;
            }
        }

        if (Str(layout, "ammo") is { } ammo)
        {
            var turret = Turret(vehicle);
            AccessTools.Method(turret.GetType(), "Reload", [typeof(ThingDef)]).Invoke(turret, [DefDatabase<ThingDef>.GetNamed(ammo)]);
            var wall = ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel);
            Named.ids[TurretTarget] = GenSpawn.Spawn(wall, center + new IntVec3(-11, 0, 0), map).thingIDNumber;
        }

        if (Str(layout, "flyer") is { } flyer)
        {
            PlaceFlyer(map, center + new IntVec3(8, 0, -3), flyer, Str(layout, "pilot"), Flag(layout, "control_in_flight"),
                layout.TryGetProperty("flyer_cargo", out var flyerCargo) ? flyerCargo : default);
        }

        if (layout.TryGetProperty("undrafted", out var undrafted))
        {
            foreach (var name in undrafted.EnumerateArray())
            {
                CrewMember(name.GetString()).drafter.Drafted = false;
            }
        }

        if (Str(layout, "asleep") is { } asleep)
        {
            CrewMember(asleep).health.AddHediff(HediffDefOf.Anesthetic);
        }

        if (Str(layout, "work") is { } work)
        {
            var worker = CrewMember(Worker);
            worker.workSettings.SetPriority(DefDatabase<WorkTypeDef>.GetNamed(work), 1);
            worker.drafter.Drafted = false;
        }

        laidOut = vehicle.thingIDNumber;
        Emit("vehicle_layout", new { id = vehicle.thingIDNumber, cell = center.ToString() });
    }

    // A colonist of the crew: one from an earlier layout, or a new one who can do what the cases need. Awake, rested, fed
    // and with no work to do.
    private static void PlaceCrew(string name, Map map, IntVec3 cell)
    {
        var pawn = Named.ids.ContainsKey(name) ? CrewMember(name) : null;
        if (pawn is not { Dead: false })
        {
            pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
                canGeneratePawnRelations: false,
                validatorPostGear: p => !p.WorkTagIsDisabled(WorkTags.Violent | WorkTags.Social | WorkTags.Animals)
                    && !p.WorkTypeIsDisabled(WorkTypeDefOf.Hauling)
                    && !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction)
                    // A whole stack in one go, as a case may stop at the first load.
                    && p.GetStatValue(StatDefOf.CarryingCapacity) >= 75f));
            GenSpawn.Spawn(pawn, cell, map);
            Named.ids[name] = pawn.thingIDNumber;
            pawn.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
        }

        foreach (var work in DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(w => !pawn.WorkTypeIsDisabled(w)))
        {
            pawn.workSettings.SetPriority(work, 0);
        }

        for (var hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            pawn.timetable.SetAssignment(hour, TimeAssignmentDefOf.Work);
        }

        while (pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Anesthetic) is { } anesthetic)
        {
            pawn.health.RemoveHediff(anesthetic);
        }

        pawn.jobs.StopAll();
        pawn.carryTracker.DestroyCarriedThing();
        pawn.needs.food.CurLevel = pawn.needs.food.MaxLevel;
        pawn.needs.rest.CurLevel = pawn.needs.rest.MaxLevel;
        pawn.drafter.Drafted = true;
        pawn.Position = cell;
        pawn.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
    }

    /// <summary>
    /// Hits the vehicle with "amount" of bullet damage that no armour stops, on every peer.
    /// </summary>
    [DebugAction(Category, "Live: hit vehicle", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void HitVehicleRequest()
    {
        HitVehicle(Int(Request(), "amount", 10));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void HitVehicle(int amount)
    {
        RequireSynchronized("Damaging the vehicle must be synchronized");
        NamedThing(Vehicle).TakeDamage(new DamageInfo(DamageDefOf.Bullet, amount, armorPenetration: 10f));
        Emit("vehicle_hit", new { amount });
    }

    /// <summary>
    /// Does one thing with the vehicle from this peer's interface, with the mod's own button, menu, tab or window, where it
    /// selects the vehicle first ("vehicle" names another than the one laid out). "do" is: "select" (no more than that), "fuel target" ("value", the share of the tank to
    /// drag the fuel gauge's target to), "auto refuel" (the gauge's button), "refuel from cargo" ("count", as the slider
    /// that the gauge's other button opens hands it over), "engine" (the start, stop and switch-off button), "board" ("pawn", "seat"), "board together"
    /// ("pawns"), "disembark" ("pawn"), "drive" ("dx" and "dz" from where it stands, "facing" such as East, or none to let
    /// it stand as it arrives, "queue" with the queue key held), "load dialog" ("thing", "count": sets the count and
    /// accepts), "load" and "cancel load" ("thing", with the thing's own buttons), "move" ("pawn" to "seat", dragged in the
    /// Passengers tab), "haul" ("pawn", with the button and a click on them), "paint" ("red", "green", "blue", in the
    /// painter), "road" ("type", Prioritize or Avoid from the road tool's menu, or none for the tool that clears, on the
    /// three cells from "dx" and "dz"), "drop" ("def", in the Cargo tab), "deploy" (the button that deploys the turret, or takes it back), "open load dialog" (and leaves it open), "aim" (the turret at the target's cell) and "halt" (the turret), "reset settings" (the reset page option of the mod's settings window, which it opens)
    /// and "close settings".
    /// </summary>
    [DebugAction(Category, "Live: use vehicle", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void UseVehicle()
    {
        RequireInterface("Use the vehicle from the interface, like a player");
        var request = Request();
        var action = Str(request, "do");
        var vehicle = (Pawn)NamedThing(Str(request, "vehicle") ?? Vehicle);
        Require(vehicle is { Spawned: true }, "No vehicle is laid out");
        SelectOnly(vehicle);
        switch (action)
        {
            case "select":
                break;
            case "fuel target":
                VehicleGizmo(vehicle, "Gizmo_RefuelableFuelTravel");
                fuelTargetToDrag = request.GetProperty("value").GetSingle();
                break;
            case "auto refuel":
                Call(VehicleGizmo(vehicle, "Gizmo_RefuelableFuelTravel"), "ToggleSwitch");
                break;
            case "refuel from cargo":
                Call(ReadPath(vehicle, "CompFueledTravel"), "ConsumeFuelFromInventory", Int(request, "count", 1));
                break;
            case "engine":
                Press((Command)((IEnumerable)Call(ReadPath(vehicle, "ignition"), "GetGizmos")).Cast<Gizmo>().First());
                break;
            case "board":
                BoardFromMenu(vehicle, CrewMember(Str(request, "pawn")), Str(request, "seat"));
                break;
            case "board together":
                BoardTogether(vehicle, request.GetProperty("pawns").EnumerateArray().Select(p => CrewMember(p.GetString())).ToList());
                break;
            case "disembark":
                Press((Command)vehicle.GetGizmos().First(g => g.GetType().Name == "Command_ActionPawnDrawer"
                    && ReadPath(g, "pawn") == CrewMember(Str(request, "pawn"))));
                break;
            case "drive":
                Drive(vehicle, vehicle.Position + new IntVec3(Int(request, "dx", 0), 0, Int(request, "dz", 0)),
                    Str(request, "facing"), Flag(request, "queue"));
                break;
            case "load dialog":
                Require(NamedThing(Str(request, "thing")) is { Spawned: true }, $"{Str(request, "thing")} is not spawned");
                cargoToAsk = (Str(request, "thing"), Int(request, "count", 1));
                acceptCargo = false;
                Press((Command)vehicle.GetGizmos().First(g => g is Command c && c.Label == "VF_LoadCargo".Translate()));
                break;
            case "load":
                SelectOnly(NamedThing(Str(request, "thing")));
                ((Command_Target)ThingButton("Command_TransferToVehicle_Order")).action(vehicle);
                break;
            case "cancel load":
                SelectOnly(NamedThing(Str(request, "thing")));
                Press(ThingButton("Command_TransferToVehicle_Cancel"));
                break;
            case "move":
                DragToSeat(CrewMember(Str(request, "pawn")), Seat(vehicle, Str(request, "seat")));
                break;
            case "haul":
                Haul(vehicle, CrewMember(Str(request, "pawn")));
                break;
            case "paint":
                Paint(vehicle, new Color(request.GetProperty("red").GetSingle(), request.GetProperty("green").GetSingle(),
                    request.GetProperty("blue").GetSingle()));
                break;
            case "road":
                var start = vehicle.Position + new IntVec3(Int(request, "dx", 0), 0, Int(request, "dz", 0));
                MarkRoad(Str(request, "type"), [start, start + IntVec3.East, start + (IntVec3.East * 2)]);
                break;
            case "deploy":
                Press((Command)vehicle.GetGizmos().First(g => g is Command c
                    && (c.Label == "VF_Deploy".Translate() || c.Label == "VF_Undeploy".Translate())));
                break;
            case "open load dialog":
                Press((Command)vehicle.GetGizmos().First(g => g is Command c && c.Label == "VF_LoadCargo".Translate()));
                break;
            case "drop":
                var tab = vehicle.GetInspectTabs().First(t => t.GetType().Name == "ITab_Vehicle_Cargo");
                var cargo = vehicle.inventory.innerContainer.FirstOrDefault(t => t.def.defName == Str(request, "def"));
                Require(cargo != null, $"The vehicle carries no {Str(request, "def")}");
                Call(tab, "InterfaceDrop", cargo);
                break;
            case "aim":
                Aim(vehicle, NamedThing(TurretTarget).Position);
                break;
            case "reset settings":
                var mod = LoadedModManager.ModHandles.First(m => m.GetType().FullName == "Vehicles.VehicleMod");
                Find.WindowStack.Add(new Dialog_ModSettings(mod));
                ((IEnumerable<FloatMenuOption>)ReadPath(AccessTools.Field("Vehicles.VehicleMod:settings").GetValue(null), "main.ResetOptions"))
                    .First(o => o.Label == "VF_DevMode_ResetPage".Translate()).action();
                break;
            case "close settings":
                Require(Find.WindowStack.TryRemove(typeof(Dialog_ModSettings)), "The settings window is not open");
                break;
            case "fish":
                Press(vehicle.GetGizmos().OfType<Command_Toggle>().First(c => c.Label == "VF_StartFishing".Translate()));
                break;
            case "fire mode":
                Call(Turret(vehicle), "CycleFireMode");
                break;
            case "halt":
                Require(((LocalTargetInfo)ReadPath(Turret(vehicle), "targetInfo")).IsValid, "The turret has no target to give up");
                haltTurret = true;
                break;
            default:
                throw new InvalidOperationException($"Unknown thing to do with a vehicle: {action}");
        }

        Emit("vehicle_used", new { action });
    }

    private static void SelectOnly(Thing thing)
    {
        Require(thing is { Spawned: true }, "Only a spawned thing can be selected");
        Find.Selector.ClearSelection();
        Find.Selector.Select(thing, playSound: false, forceDesignatorDeselect: false);
    }

    private static void Press(Command command)
    {
        Require(!command.Disabled, $"{command.Label} is disabled: {command.disabledReason}");
        if (command is Command_Toggle toggle)
        {
            toggle.toggleAction();
        }
        else
        {
            ((Command_Action)command).action();
        }
    }

    private static Gizmo VehicleGizmo(Pawn vehicle, string type)
    {
        var gizmo = vehicle.GetGizmos().FirstOrDefault(g => g.GetType().Name == type);
        Require(gizmo != null, $"The vehicle shows no {type}");
        return gizmo;
    }

    // The mod gives every thing that can be hauled the same button objects, once some vehicle can take it.
    private static Command ThingButton(string type)
    {
        var thing = Find.Selector.SelectedObjects.OfType<Thing>().Single();
        var button = thing.GetGizmos().FirstOrDefault(g => g.GetType().Name == type);
        Require(button is Command { Disabled: false }, $"{ThingName(thing)} shows no usable {type}");
        return (Command)button;
    }

    private static void BoardFromMenu(Pawn vehicle, Pawn pawn, string seat)
    {
        var label = (string)ReadPath(Seat(vehicle, seat), "role.label");
        var options = vehicle.GetFloatMenuOptions(pawn).ToList();
        var option = options.FirstOrDefault(o => !o.Disabled && o.Label.IndexOf(label, StringComparison.OrdinalIgnoreCase) >= 0);
        Require(option?.action != null, $"The menu offers no seat {seat}: {string.Join(", ", options.Select(o => o.Label))}");
        option.action();
    }

    private static void BoardTogether(Pawn vehicle, List<Pawn> pawns)
    {
        Call(vehicle, "MultiplePawnFloatMenuOptions", pawns);
        var menu = Find.WindowStack.Windows.OfType<FloatMenu>().Last();
        var option = ((List<FloatMenuOption>)ReadPath(menu, "options")).Single();
        Find.WindowStack.TryRemove(menu, doCloseSound: false);
        Require(option.action != null && !option.Disabled, $"The menu does not let them board: {option.Label}");
        option.action();
    }

    // The menu's "go here", then the mouse button let go: until then the player turns the ghost of the vehicle.
    private static void Drive(Pawn vehicle, IntVec3 cell, string facing, bool queue)
    {
        var controller = AccessTools.TypeByName("Vehicles.VehicleOrientationController");
        var held = Event.current;
        try
        {
            AccessTools.Method(controller, "StartOrienting", [vehicle.GetType(), typeof(IntVec3), typeof(IntVec3)])
                .Invoke(null, [vehicle, cell, cell]);
            var instance = AccessTools.Property(controller, "Instance").GetValue(null);
            var rotation = AccessTools.Property(controller, "Rotation");
            var member = facing ?? "Invalid";
            var value = AccessTools.Property(rotation.PropertyType, member)?.GetValue(null)
                ?? AccessTools.Field(rotation.PropertyType, member)?.GetValue(null);
            Require(value != null, $"No facing {member}");
            rotation.SetValue(instance, value);
            if (queue)
            {
                Event.current = new Event { type = EventType.KeyDown, keyCode = KeyBindingDefOf.QueueOrder.MainKey, shift = true };
                Require(KeyBindingDefOf.QueueOrder.IsDownEvent, "The queue key does not count as held");
            }

            Call(instance, "ConfirmOrientation");
        }
        finally
        {
            Event.current = held;
        }
    }

    // As when the mouse button is let go over the seat's part of the tab.
    private static void DragToSeat(Pawn pawn, object seat)
    {
        var helper = Traverse.Create(AccessTools.TypeByName("Vehicles.VehicleTabHelper_Passenger"));
        var held = Event.current;
        try
        {
            helper.Field("draggedPawn").SetValue(pawn);
            helper.Field("transferToHolder").SetValue(seat);
            helper.Field("hoveringOverPawn").SetValue(null);
            Event.current = new Event { type = EventType.MouseUp, button = 0 };
            AccessTools.Method("Vehicles.VehicleTabHelper_Passenger:HandleDragEvent").Invoke(null, null);
        }
        finally
        {
            Event.current = held;
            helper.Field("draggedPawn").SetValue(null);
            helper.Field("transferToHolder").SetValue(null);
        }
    }

    // The button starts a targeter; a click on a colonist then hands it them.
    private static void Haul(Pawn vehicle, Pawn pawn)
    {
        Press((Command)vehicle.GetGizmos().First(g => g is Command c && c.Label == "VF_HaulPawnToVehicle".Translate(vehicle)));
        var targeter = AccessTools.Property(AccessTools.TypeByName("Vehicles.HaulTargeter"), "Instance").GetValue(null);
        Require((bool)Call(targeter, "TargetMeetsRequirements", new LocalTargetInfo(pawn)), $"{ThingName(pawn)} cannot be picked");
        ((Action<LocalTargetInfo>)ReadPath(targeter, "action"))(pawn);
        Call(targeter, "StopTargeting");
    }

    // A pond for a boat, with "fish" of that def in it: an ordinary item will do. The mod leaves fishing off unless something
    // registers fish, so it is on from then. Without a def, the pond of an earlier case is dry land again.
    private static void LayWater(Map map, IntVec3 center, string fish)
    {
        foreach (var cell in CellRect.CenteredOn(center, 3))
        {
            if (fish != null)
            {
                map.terrainGrid.SetTerrain(cell, TerrainDefOf.WaterShallow);
            }
            else if (cell.GetTerrain(map).IsWater)
            {
                map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
            }
        }

        if (fish != null)
        {
            AccessTools.Method("Vehicles.Compatibility.FishingCompatibility:AddFishDef").Invoke(null,
                [map.Biome, center.GetWaterBodyType(map), DefDatabase<ThingDef>.GetNamed(fish), 1f, 1f]);
        }
    }

    private static void AddCargo(Pawn vehicle, JsonElement cargo)
    {
        foreach (var entry in cargo.EnumerateObject())
        {
            var thing = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(entry.Name));
            thing.stackCount = entry.Value.GetInt32();
            AccessTools.Method(vehicle.GetType(), "AddOrTransfer", [typeof(Thing)]).Invoke(vehicle, [thing]);
        }
    }

    // The painter's apply button, with one colour for all three of the vehicle's.
    private static void Paint(Pawn vehicle, Color color)
    {
        Call(vehicle, "ChangeColor");
        var painter = Find.WindowStack.Windows.First(w => w.GetType().Name == "Dialog_VehiclePainter");
        ((Delegate)ReadPath(painter, "OnSave")).DynamicInvoke(color, color, color, ReadPath(vehicle, "Pattern"), Vector2.zero, 1f);
        painter.Close(doCloseSound: false);
    }

    private static void MarkRoad(string type, List<IntVec3> cells)
    {
        var tool = (Designator)Activator.CreateInstance(
            AccessTools.TypeByName(type == null ? "Vehicles.Designator_AreaRoadClear" : "Vehicles.Designator_AreaRoadExpand"));
        tool.ProcessInput(new Event());
        if (type != null)
        {
            var menu = Find.WindowStack.Windows.OfType<FloatMenu>().Last();
            var option = ((List<FloatMenuOption>)ReadPath(menu, "options")).Single(o => o.Label == $"VF_RoadType_{type}".Translate());
            Find.WindowStack.TryRemove(menu, doCloseSound: false);
            option.action();
        }

        Require(Find.DesignatorManager.SelectedDesignator == tool, "The road tool is not in hand");
        tool.DesignateMultiCell(cells);
        Find.DesignatorManager.Deselect();
    }

    // The turret's button starts the targeter; a click on the map then hands it the cell.
    private static void Aim(Pawn vehicle, IntVec3 cell)
    {
        var button = (Command)VehicleGizmo(vehicle, "Command_TargeterCooldownAction");
        Require(!button.Disabled, $"The turret is disabled: {button.disabledReason}");
        Call(button, "FireTurrets");
        var type = AccessTools.TypeByName("Vehicles.TurretTargeter");
        var targeter = AccessTools.Property(type, "Instance").GetValue(null);
        var action = (Action<LocalTargetInfo>)ReadPath(targeter, "action");
        Require(action != null, "The turret's button did not start its targeter");
        action(cell);
        AccessTools.Method(type, "StopTargeting", [typeof(bool)]).Invoke(targeter, [false]);
    }

    // Accepts once the count came back from the server, in the draw that shows it.
    private static void AcceptOnceAsked(Window __instance)
    {
        if (cargoToAsk is { } ask && AskedRow(ask.Thing, (List<TransferableOneWay>)ReadPath(__instance, "transferables"))
            is { } row && row.CountToTransfer == ask.Count)
        {
            cargoToAsk = null;
            acceptCargo = true;
        }
    }

    // Changes the count right after the window drew the row's own control, which Multiplayer watches, as its text field
    // does. Drawing that control once more here would have Multiplayer watch one count twice.
    private static void AskForCargo(Transferable trad)
    {
        if (cargoToAsk is not { } ask || trad is not TransferableOneWay one || AskedRow(ask.Thing, [one]) == null)
        {
            return;
        }

        if (one.CountToTransfer != ask.Count)
        {
            one.AdjustTo(ask.Count);
        }
        else if (Find.WindowStack.IsOpen<Dialog_FormCaravan>())
        {
            cargoToAsk = null;
        }
    }

    private static TransferableOneWay AskedRow(string thing, List<TransferableOneWay> rows)
    {
        var id = NamedThing(thing)?.thingIDNumber;
        return rows.FirstOrDefault(t => t.things.Any(o => o.thingIDNumber == id));
    }

    private static void AcceptCargo(string label, ref bool __result)
    {
        if (acceptCargo && label == "AcceptButton".Translate())
        {
            acceptCargo = false;
            __result = true;
        }
    }

    // As the bar does while the mouse drags its target.
    private static void DragFuelTarget(ref float __7)
    {
        if (fuelTargetToDrag is { } value)
        {
            fuelTargetToDrag = null;
            __7 = value;
        }
    }

    private static void ClickHalt(ref bool haltTurret)
    {
        if (Actions.haltTurret)
        {
            Actions.haltTurret = false;
            haltTurret = true;
        }
    }

    private static object Call(object owner, string method, params object[] args)
    {
        var found = AccessTools.Method(owner.GetType(), method);
        Require(found != null, $"{owner.GetType().Name} has no method {method}");
        return found.Invoke(owner, args);
    }

    private static object Seat(Pawn vehicle, string key)
    {
        var seat = ((IEnumerable)ReadPath(vehicle, "handlers")).Cast<object>().FirstOrDefault(h => (string)ReadPath(h, "role.key") == key);
        Require(seat != null, $"The vehicle has no seat {key}");
        return seat;
    }

    private static object Turret(Pawn vehicle)
    {
        return ((IEnumerable)ReadPath(vehicle, "CompVehicleTurrets.Turrets")).Cast<object>().First();
    }

    private static IEnumerable<Pawn> SeatedIn(object seat)
    {
        return ((IEnumerable)ReadPath(seat, "thingOwner")).Cast<Pawn>();
    }

    // A colonist of the crew, whether on the map or in the vehicle, where it is not spawned.
    private static Pawn CrewMember(string name)
    {
        Require(name != null && Named.ids.ContainsKey(name), $"No colonist named {name}");
        if (NamedThing(name) is Pawn spawned)
        {
            return spawned;
        }

        var id = Named.ids[name];
        return ((IEnumerable)ReadPath(NamedThing(Vehicle), "handlers")).Cast<object>().SelectMany(SeatedIn)
            .FirstOrDefault(p => p.thingIDNumber == id);
    }

    private static int AreaSize(Map map, string type)
    {
        return map.areaManager.AllAreas.FirstOrDefault(a => a.GetType().Name == type)?.TrueCount ?? 0;
    }

    // Where the vehicle is and what it does, what is in it, and where its crew and the layout's items are.
    private static object VehicleState()
    {
        // A peer that has yet to carry out the first layout reports none. The other peer has one, so the runner asks again.
        if (!Named.ids.ContainsKey(Vehicle))
        {
            return null;
        }

        var vehicle = (Pawn)NamedThing(Vehicle);
        // A boat has none.
        var turret = ReadPath(vehicle, "CompVehicleTurrets") == null ? null : Turret(vehicle);
        var seats = ((IEnumerable)ReadPath(vehicle, "handlers")).Cast<object>().ToList();
        return new
        {
            cell = vehicle.Position.ToString(),
            facing = (int)ReadPath(vehicle, "FullRotation.AsInt"),
            engine_on = vehicle.Drafted,
            moving = (bool)ReadPath(vehicle, "vehiclePather.Moving"),
            queued_moves = ((ICollection)ReadPath(vehicle, "vehiclePather.pathQueue")).Count,
            job = vehicle.CurJobDef?.defName,
            fuel = Math.Round((float)ReadPath(vehicle, "CompFueledTravel.Fuel"), 3),
            fuel_capacity = (float)ReadPath(vehicle, "CompFueledTravel.FuelCapacity"),
            fuel_target = (float)ReadPath(vehicle, "CompFueledTravel.TargetFuelPercent"),
            auto_refuel = (bool)ReadPath(vehicle, "CompFueledTravel.allowAutoRefuel"),
            seats = seats.ToDictionary(s => (string)ReadPath(s, "role.key"), s => SeatedIn(s).Select(ThingName).ToArray()),
            boarding = ((IEnumerable)ReadPath(vehicle, "boardingAssignments")).Cast<object>()
                .Select(a => new { pawn = ThingName((Thing)ReadPath(a, "pawn")), seat = (string)ReadPath(a, "handler.role.key") }).ToArray(),
            cargo = vehicle.inventory.innerContainer.GroupBy(t => t.def.defName).OrderBy(g => g.Key)
                .ToDictionary(g => g.Key, g => g.Sum(t => t.stackCount)),
            to_load = ((IEnumerable)ReadPath(vehicle, "cargoToLoad")).Cast<TransferableOneWay>()
                .Where(t => t.HasAnyThing).Select(t => new { thing = ThingName(t.AnyThing), count = t.CountToTransfer }).ToArray(),
            // The button is disabled while the turret has no gunner. Only read for a turret: making a vehicle's buttons can
            // change it, such as stop its fishing, which a case has to see happen without this report.
            turret_usable = turret != null && vehicle.GetGizmos().OfType<Command>().Any(g => g.GetType().Name == "Command_TargeterCooldownAction" && !g.Disabled),
            shells = turret == null ? 0 : (int)ReadPath(turret, "shellCount"),
            fire_mode = turret == null ? null : (string)ReadPath(turret, "CurrentFireMode.label"),
            turret_target = turret == null ? null : Target((LocalTargetInfo)ReadPath(turret, "targetInfo")),
            deployed = turret != null && (bool)ReadPath(vehicle, "CompVehicleTurrets.Deployed"),
            turret_angle = turret == null ? 0 : Math.Round((float)ReadPath(turret, "TurretRotation"), 2),
            fishing = ReadPath(vehicle, "fishingTracker") is { } fishing && (bool)ReadPath(fishing, "IsFishing"),
            health = Math.Round(((IEnumerable)ReadPath(vehicle, "statHandler.components")).Cast<object>()
                .Sum(c => (float)ReadPath(c, "Health")), 2),
            crew = Crew.Where(Named.ids.ContainsKey).Select(n => (Name: n, Pawn: CrewMember(n))).ToDictionary(p => p.Name, p => p.Pawn is not { Spawned: true }
                ? null
                : new { cell = p.Pawn.Position.ToString(), drafted = p.Pawn.Drafted, job = p.Pawn.CurJobDef?.defName }),
            // A stack that was used up or merged is gone.
            ground = vehicle.Map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
                .Where(t => t.Position.InHorDistOf(SiteCenter(vehicle.Map), 25f)).GroupBy(t => t.def.defName).OrderBy(g => g.Key)
                .ToDictionary(g => g.Key, g => g.Sum(t => t.stackCount)),
            color = vehicle.DrawColor.ToString(),
            color_to_paint = ReadPath(vehicle, "patternToPaint") is { } pattern ? ReadPath(pattern, "color").ToString() : null,
            road = AreaSize(vehicle.Map, "Area_Road"),
            road_avoided = AreaSize(vehicle.Map, "Area_RoadAvoidal"),
            wall = Named.ids.ContainsKey(TurretTarget) ? NamedThing(TurretTarget)?.HitPoints : null,
            ranged_damage_setting = (float)ReadPath(AccessTools.Field("Vehicles.VehicleMod:settings").GetValue(null), "main.rangedDamageMultiplier"),
        };
    }
}
