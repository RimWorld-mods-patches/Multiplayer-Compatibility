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
using Verse;

namespace LiveTests;

// Vanilla Vehicles Expanded: garage doors, the refuelling pump, the handbrake, and three parts the mod has code for but
// no vehicle of its own: a fridge, a reloadable smoke launcher and wrecks to restore. Those get a def to live on when the
// game starts. All of it stands on the ground a vehicle layout cleared, at a distance from its centre.
public static partial class Actions
{
    private const string VveNamespace = "VanillaVehiclesExpanded.";

    // No other suite uses these two defs. The wreck turns into the frame of the vehicle that cases restore.
    private const string FixtureVehicle = "VVE_Traveller";
    private const string FixtureWreck = "AncientRustedTruck";
    private const string RestoredVehicle = "VVE_Traveller";

    private const string Pump = "pump";
    private const string Wreck = "wreck";

    private static void RegisterGarages()
    {
        if (AccessTools.TypeByName(VveNamespace + "GarageDoor") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(GarageLayout));
        StateGroups["garage"] = _ => GarageState();
        StateGroups["handbrake"] = _ => HandbrakeState();
        StateGroups["handbrake_setting"] = _ => (bool)HandbrakeSetting.GetValue(null);
        StateGroups["vehicle_extras"] = _ => VehicleExtrasState();
        StateGroups["wreck"] = _ => WreckState();
        // "dx" is the door's, as in the layout.
        StopConditions["garage moving"] = request =>
        {
            var door = DoorAt(Int(request, "dx", 0));
            return () => TicksLeft(door, "tickOpening") > 0 || TicksLeft(door, "tickClosing") > 0;
        };
        // The door is another thing once it has opened or closed, so it is looked up each time.
        StopConditions["garage door"] = request =>
        {
            var dx = Int(request, "dx", 0);
            var opened = Flag(request, "opened");
            return () => DoorAt(dx) is { } door && (bool)ReadPath(door, "opened") == opened;
        };
        StopConditions["garage powered"] = request =>
        {
            var dx = Int(request, "dx", 0);
            return () => DoorAt(dx).TryGetComp<CompPowerTrader>().PowerOn;
        };
        StopConditions["worker job"] = request =>
        {
            var job = Str(request, "job");
            return () => CrewMember(Worker)?.CurJobDef?.defName == job;
        };
        StopConditions["vehicle fuel below"] = request =>
        {
            var value = Int(request, "value", 0);
            return () => WaitingFor is { } vehicle && (float)ReadPath(vehicle, "CompFueledTravel.Fuel") < value;
        };
        StopConditions["smoke charges"] = request =>
        {
            var count = Int(request, "count", 0);
            return () => WaitingFor is ThingWithComps vehicle && (int)ReadPath(CompOf(vehicle, "CompReloadableWithVerbs"), "RemainingCharges") == count;
        };
        StopConditions["turret ready"] = _ => () => WaitingFor is Pawn vehicle && (int)ReadPath(Turret(vehicle), "ReloadTicks") <= 0;
        StopConditions["wreck restored"] = _ => () => RestoredFrame() != null;
        // The defs are not loaded yet when the mods are made.
        LongEventHandler.ExecuteWhenFinished(AddFixtureComps);
    }

    private static System.Reflection.FieldInfo HandbrakeSetting =>
        AccessTools.Field(VveNamespace + "VanillaVehiclesExpandedSettings:handbrakeDealsDamage");

    // In every game process, so a player who joins again has them too.
    private static void AddFixtureComps()
    {
        var vehicle = (ThingDef)GenDefDatabase.GetDef(AccessTools.TypeByName("Vehicles.VehicleDef"), FixtureVehicle);
        var fridge = MakeProps("CompProperties_Refrigerator");
        fridge.Field("label").SetValue("Fridge");
        fridge.Field("description").SetValue("Keeps the cargo from rotting.");
        fridge.Field("iconPath").SetValue("UI/Designators/Cancel");
        fridge.Field("fuelConsumptionPerDay").SetValue(600f);
        vehicle.comps.Add(fridge.GetValue<CompProperties>());

        var smoke = MakeProps("CompProperties_ReloadableWithVerbs");
        smoke.Field("maxCharges").SetValue(2);
        smoke.Field("ammoDef").SetValue(ThingDefOf.Chemfuel);
        smoke.Field("ammoCountToRefill").SetValue(10);
        smoke.Field("verbs").SetValue(new List<VerbProperties>
        {
            new()
            {
                verbClass = AccessTools.TypeByName(VveNamespace + "Verb_SmokePop"), label = "smoke", hasStandardCommand = true,
                targetable = false, violent = false, nonInterruptingSelfCast = true, range = 3f,
            },
        });
        vehicle.comps.Add(smoke.GetValue<CompProperties>());
        vehicle.SetStatBaseValue(StatDefOf.PackRadius, 3f);

        var wreck = MakeProps("CompProperties_VehicleWreck");
        wreck.Field("vehicleDef").SetValue(GenDefDatabase.GetDef(AccessTools.TypeByName("Vehicles.VehicleDef"), RestoredVehicle));
        DefDatabase<ThingDef>.GetNamed(FixtureWreck).comps.Add(wreck.GetValue<CompProperties>());
    }

    private static Traverse MakeProps(string type)
    {
        return Traverse.Create(Activator.CreateInstance(AccessTools.TypeByName(VveNamespace + type)));
    }

    /// <summary>
    /// Builds on the ground of the vehicle layout, on every peer: "doors", each {"def", "dx"}, closed garage doors "dx"
    /// cells east of the centre, for vehicles that drive east, the powered ones with a charged battery; with "room" true
    /// walls that leave the first door as the only way out; "pump", {"dx", "fuel"}, a refuelling pump that serves the
    /// cell "dx" east of the centre; with "wreck" true a wreck to restore, west of the centre;
    /// and with "crew_dx" the colonists who are not in the vehicle stand that far east of the centre.
    /// </summary>
    [DebugAction(Category, "Live: garage layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void GarageLayoutRequest()
    {
        GarageLayout(Request().GetRawText());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void GarageLayout(string layoutJson)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        using var json = JsonDocument.Parse(layoutJson);
        var layout = json.RootElement;
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        var doors = new List<Thing>();
        if (layout.TryGetProperty("doors", out var wanted))
        {
            foreach (var entry in wanted.EnumerateArray())
            {
                var def = DefDatabase<ThingDef>.GetNamed(Str(entry, "def"));
                var door = ThingMaker.MakeThing(def, ThingDefOf.Steel);
                door.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(door, center + new IntVec3(Int(entry, "dx", 0), 0, 0), map, Rot4.East);
                doors.Add(door);
                if (door.TryGetComp<CompPowerTrader>() != null)
                {
                    PowerFromBattery(door, map);
                }
            }
        }

        if (Flag(layout, "room"))
        {
            var gap = doors[0].OccupiedRect();
            var dx = doors[0].Position.x - center.x;
            foreach (var cell in CellRect.CenteredOn(center, (2 * dx) + 1, (2 * SiteHalfHeight) + 1).EdgeCells.Where(c => !gap.Contains(c)))
            {
                var wall = ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel);
                wall.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(wall, cell, map);
            }
        }

        if (layout.TryGetProperty("pump", out var pump))
        {
            var def = DefDatabase<ThingDef>.GetNamed("VVE_RefuelingPump");
            var thing = SpawnOwned(def.defName, center + new IntVec3(Int(pump, "dx", 0), 0, 0) - def.interactionCellOffset, map);
            thing.TryGetComp<CompRefuelable>().Refuel(Int(pump, "fuel", 0));
            Named.ids[Pump] = thing.thingIDNumber;
        }

        if (Flag(layout, "wreck"))
        {
            Named.ids[Wreck] = SpawnOwned(FixtureWreck, center + new IntVec3(-10, 0, 0), map).thingIDNumber;
        }

        if (Int(layout, "crew_dx", 0) is not 0 and var crewDx)
        {
            var row = -2;
            foreach (var pawn in Crew.Select(CrewMember).Where(p => p.Spawned))
            {
                pawn.Position = center + new IntVec3(crewDx, 0, row++);
                pawn.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
            }
        }

        Emit("garage_layout", new { cell = center.ToString(), doors = doors.Count });
    }

    /// <summary>
    /// Presses one of the mod's buttons from this peer's interface, after selecting what it belongs to. "do" is "open",
    /// "close" or "cancel" (the garage door "dx" cells east of the centre), "unload turret" or "reload turret" (the small
    /// buttons on the button of a turret that fires fuel), "fridge", "smoke" (the launcher's button) and "reload smoke"
    /// (that button's right-click menu), "restore" or "cancel restore" (the wreck) and "cancel frame" (the cancel tool on
    /// the frame the wreck became).
    /// </summary>
    [DebugAction(Category, "Live: use garage", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void UseGarage()
    {
        RequireInterface("Press the mod's buttons from the interface, like a player");
        var request = Request();
        var action = Str(request, "do");
        switch (action)
        {
            case "open":
                PressKey(DoorAt(Int(request, "dx", 0)), "VVE_Open");
                break;
            case "close":
                PressKey(DoorAt(Int(request, "dx", 0)), "VVE_Close");
                break;
            case "cancel":
                PressKey(DoorAt(Int(request, "dx", 0)), "Cancel");
                break;
            case "unload turret":
                PressTurretPart(0);
                break;
            case "reload turret":
                PressTurretPart(1);
                break;
            case "fridge":
                PressText(NamedThing(Vehicle), "Fridge");
                break;
            case "smoke":
                SmokeButton().ProcessInput(new UnityEngine.Event());
                break;
            case "reload smoke":
                SmokeButton().RightClickFloatMenuOptions.Single().action();
                break;
            case "restore":
                PressKey(NamedThing(Wreck), "VVE_RestoreWreck");
                break;
            case "cancel restore":
                PressKey(NamedThing(Wreck), "Cancel");
                break;
            case "cancel frame":
                new Designator_Cancel().DesignateThing(RestoredFrame());
                break;
            default:
                throw new InvalidOperationException($"Unknown thing to do with a garage: {action}");
        }

        Emit("garage_used", new { action });
    }

    private static void PressKey(Thing thing, string key) => PressText(thing, key.Translate());

    private static void PressText(Thing thing, string label)
    {
        SelectOnly(thing);
        var buttons = thing.GetGizmos().OfType<Command>().Where(c => c is Command_Action or Command_Toggle).ToList();
        var button = buttons.FirstOrDefault(c => c.defaultLabel == label);
        Require(button != null, $"{thing.def.defName} shows no button {label}: {string.Join(", ", buttons.Select(b => b.defaultLabel))}");
        Press(button);
    }

    private static void PressTurretPart(int index)
    {
        SelectOnly(NamedThing(Vehicle));
        var part = ((IEnumerable)ReadPath(Turret((Pawn)NamedThing(Vehicle)), "SubGizmos")).Cast<object>().ElementAt(index);
        Require(((Func<bool>)ReadPath(part, "canClick"))(), $"The turret's button {index} cannot be clicked");
        ((Action)ReadPath(part, "onClick"))();
    }

    private static Command SmokeButton()
    {
        SelectOnly(NamedThing(Vehicle));
        return (Command)VehicleGizmo((Pawn)NamedThing(Vehicle), "Command_ReloadableWithVerbs");
    }

    private static Building DoorAt(int dx)
    {
        var map = Find.Maps.First();
        var type = AccessTools.TypeByName(VveNamespace + "GarageDoor");
        return (SiteCenter(map) + new IntVec3(dx, 0, 0)).GetThingList(map).OfType<Building>().FirstOrDefault(type.IsInstanceOfType);
    }

    // How long a door still moves, or 0 for one that does not.
    private static int TicksLeft(Thing door, string field)
    {
        return door is not { Spawned: true } ? 0 : Math.Max(0, (int)ReadPath(door, field) - Find.TickManager.TicksGame);
    }

    private static ThingComp CompOf(ThingWithComps thing, string type)
    {
        return thing.AllComps.FirstOrDefault(c => c.GetType().Name == type);
    }

    private static Frame RestoredFrame()
    {
        var map = Find.Maps.First();
        return map.listerThings.AllThings.OfType<Frame>().FirstOrDefault(f => SiteAround(SiteCenter(map)).Contains(f.Position));
    }

    // Every garage door by its distance from the centre, and what the worker does.
    private static object GarageState()
    {
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        var type = AccessTools.TypeByName(VveNamespace + "GarageDoor");
        var worker = CrewMember(Worker);
        return new
        {
            tick = Find.TickManager.TicksGame,
            doors = map.listerThings.AllThings.Where(type.IsInstanceOfType).OrderBy(d => d.Position.x).ToDictionary(
                d => (d.Position.x - center.x).ToString(),
                d => new
                {
                    def = d.def.defName,
                    opened = (bool)ReadPath(d, "opened"),
                    opens_in = TicksLeft(d, "tickOpening"),
                    closes_in = TicksLeft(d, "tickClosing"),
                    orders = map.designationManager.AllDesignationsOn(d).Select(o => o.def.defName).ToArray(),
                    powered = d.TryGetComp<CompPowerTrader>()?.PowerOn,
                    hit_points = d.HitPoints,
                }),
            worker = new { cell = worker.Position.ToString(), job = worker.CurJobDef?.defName },
            pump_fuel = Named.ids.ContainsKey(Pump) ? NamedThing(Pump)?.TryGetComp<CompRefuelable>().Fuel : null,
        };
    }

    // The warnings a player saw about this vehicle's handbrake, which the message history keeps.
    private static object HandbrakeState()
    {
        var vehicle = NamedThing(Vehicle);
        // A message starts with a capital, whatever the vehicle's name does.
        var text = "VVE_HandbrakeWarning".Translate(vehicle.Named("VEHICLE")).ToString().CapitalizeFirst();
        return new { warnings = Find.Archive.ArchivablesListForReading.OfType<Message>().Count(m => m.text == text) };
    }

    private static object VehicleExtrasState()
    {
        var vehicle = (Pawn)NamedThing(Vehicle);
        var map = vehicle.Map;
        return new
        {
            tick = Find.TickManager.TicksGame,
            fuel = (float)ReadPath(vehicle, "CompFueledTravel.Fuel"),
            fridge_on = CompOf(vehicle, "CompRefrigerator") is { } fridge ? (bool)ReadPath(fridge, "enabled") : (bool?)null,
            charges = CompOf(vehicle, "CompReloadableWithVerbs") is { } smoke ? (int)ReadPath(smoke, "RemainingCharges") : (int?)null,
            rot = vehicle.inventory.innerContainer.Select(t => t.TryGetComp<CompRottable>()).Where(c => c != null).Select(c => c.RotProgress).ToArray(),
            temperature = vehicle.Position.GetTemperature(map),
            smoke_cells = SiteAround(SiteCenter(map)).Cells.Count(c => c.AnyGas(map, GasType.BlindSmoke)),
            crew_injuries = Crew.Select(CrewMember).Sum(p => p.health.hediffSet.hediffs.Count(h => h is Hediff_Injury && !h.IsPermanent())),
            fires = map.listerThings.ThingsOfDef(ThingDefOf.Fire).Count,
        };
    }

    private static object WreckState()
    {
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        // The one laid out, or the one that came back when its frame was cancelled.
        var wreck = map.listerThings.ThingsOfDef(DefDatabase<ThingDef>.GetNamed(FixtureWreck)).FirstOrDefault(t => SiteAround(center).Contains(t.Position));
        var frame = RestoredFrame();
        return new
        {
            wreck = wreck?.Position.ToString(),
            orders = wreck == null ? [] : map.designationManager.AllDesignationsOn(wreck).Select(o => o.def.defName).ToArray(),
            frame = frame?.def.defName,
            frame_cell = frame?.Position.ToString(),
            materials = frame?.resourceContainer.OrderBy(t => t.def.defName).ToDictionary(t => t.def.defName, t => t.stackCount),
            worker_job = CrewMember(Worker).CurJobDef?.defName,
        };
    }
}
