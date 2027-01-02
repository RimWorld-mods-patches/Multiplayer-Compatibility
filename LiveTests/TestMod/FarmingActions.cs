using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LiveTests;

// Vanilla Furniture Expanded - Farming: a scarecrow that frightens animals, a sprinkler that waters plants once a day,
// and a planter box. The layouts run as synchronized commands, so both peers start a case from the same state.
public static partial class Actions
{
    private const string Scarecrow = "scarecrow";

    private const string TameHare = "tame hare";

    private const string WildHare = "wild hare";

    // The hour of the day the sprinkler runs in.
    private const int SprinklerHour = 7;

    // Plants of the sprinkler's layout, from the sprinkler. It reaches 5.8 cells and does not help trees.
    private static readonly (string Name, string Def, int Dx, int Dz)[] SprinklerPlants =
    [
        ("near plant", "Plant_Potato", 3, 2), ("edge plant", "Plant_Potato", -5, 1), ("tree", "Plant_TreeOak", 3, -3),
        ("far plant", "Plant_Potato", 9, 0),
    ];

    private static readonly AccessTools.FieldRef<AsyncTimeComp, int> MapStartAbsTick =
        AccessTools.FieldRefAccess<AsyncTimeComp, int>("gameStartAbsTickMap");

    // Animals the scarecrow sent fleeing on this peer since the hares were last placed.
    private static readonly List<object> ScareLog = [];

    // Drops of water this peer's game threw since the sprinkler was last laid out. Only a peer that views the map has any.
    private static int waterDrops;

    private static void RegisterFarming()
    {
        if (AccessTools.TypeByName("VFEF.Building_Scarecrow") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(ScarecrowLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlaceHares));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SprinklerLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlanterLayout));
        StateGroups["scarecrow"] = _ => ScarecrowState();
        StateGroups["sprinkler"] = _ => SprinklerState();
        StateGroups["water_drops"] = _ => waterDrops;
        StateGroups["planter"] = _ => PlanterState();
        GuiHarmony.Patch(AccessTools.Method(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob)),
            prefix: new HarmonyMethod(typeof(Actions), nameof(NoteScared)));
        GuiHarmony.Patch(AccessTools.Method("VFEF.MoteSprinkler:NewMote"),
            postfix: new HarmonyMethod(typeof(Actions), nameof(NoteWaterDrop)));
    }

    // The scarecrow gives an animal a flee job whose second target is its own cell.
    private static void NoteScared(Pawn ___pawn, Job newJob)
    {
        if (newJob?.def == JobDefOf.Flee && Named.ids.ContainsKey(Scarecrow)
            && NamedThing(Scarecrow) is { Spawned: true } scarecrow && newJob.targetB.Cell == scarecrow.Position)
        {
            ScareLog.Add(new { tick = Find.TickManager.TicksGame, animal = ThingName(___pawn), to = newJob.targetA.Cell.ToString() });
        }
    }

    private static void NoteWaterDrop()
    {
        waterDrops++;
    }

    /// <summary>Builds a new scarecrow named "scarecrow" on open, cleared ground near the first map's centre, on every peer.</summary>
    [DebugAction(Category, "Live: scarecrow layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ScarecrowLayoutRequest()
    {
        ScarecrowLayout();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ScarecrowLayout()
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        var scarecrow = SpawnOwned("VFE_Scarecrow", center, map);
        Named.ids[Scarecrow] = scarecrow.thingIDNumber;
        Emit("scarecrow_layout", new { cell = center.ToString(), id = scarecrow.thingIDNumber });
    }

    /// <summary>
    /// Puts a new tame hare and a new wild hare three cells from the scarecrow on every peer, in place of earlier ones,
    /// and empties the log of scared animals. Both are told to wait, so only a fright moves them.
    /// </summary>
    [DebugAction(Category, "Live: place hares", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PlaceHaresRequest()
    {
        Require(NamedThing(Scarecrow) is { Spawned: true }, "No scarecrow is laid out");
        PlaceHares();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlaceHares()
    {
        RequireSynchronized("Placing animals must be synchronized");
        var scarecrow = NamedThing(Scarecrow);
        var placed = new List<object>();
        foreach (var (name, faction, dx) in new[] { (TameHare, Faction.OfPlayer, -3), (WildHare, (Faction)null, 3) })
        {
            if (Named.ids.ContainsKey(name) && NamedThing(name) is { Destroyed: false } old)
            {
                old.Destroy();
            }

            var hare = PawnGenerator.GeneratePawn(DefDatabase<PawnKindDef>.GetNamed("Hare"), faction);
            var cell = scarecrow.Position + new IntVec3(dx, 0, 0);
            GenSpawn.Spawn(hare, cell, scarecrow.Map);
            hare.needs.food.CurLevel = hare.needs.food.MaxLevel;
            hare.needs.rest.CurLevel = hare.needs.rest.MaxLevel;
            hare.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Wait, 10000), JobCondition.InterruptForced);
            Named.ids[name] = hare.thingIDNumber;
            placed.Add(new { name, id = hare.thingIDNumber, cell = cell.ToString() });
        }

        ScareLog.Clear();
        Emit("hares_placed", new { hares = placed });
    }

    /// <summary>
    /// Builds a new sprinkler named "sprinkler" with a charged battery on open, cleared ground near the first map's
    /// centre on every peer, among plants at 30% growth: two crops and a tree in its reach, and a crop out of it. The
    /// sprinkler runs once a day, in the hour after 7, so that map's clock is put forward to 7 first.
    /// </summary>
    [DebugAction(Category, "Live: sprinkler layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SprinklerLayoutRequest()
    {
        SprinklerLayout();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SprinklerLayout()
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        var forward = ForwardClock(map, SprinklerHour);
        var sprinkler = SpawnOwned("VFE_Sprinkler", center, map);
        PowerFromBattery(sprinkler, map);
        Named.ids["sprinkler"] = sprinkler.thingIDNumber;
        foreach (var (name, def, dx, dz) in SprinklerPlants)
        {
            var plant = (Plant)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(def));
            plant.Growth = 0.3f;
            GenSpawn.Spawn(plant, center + new IntVec3(dx, 0, dz), map);
            Named.ids[name] = plant.thingIDNumber;
        }

        waterDrops = 0;
        Emit("sprinkler_layout", new { cell = center.ToString(), id = sprinkler.thingIDNumber, clock_forward = forward });
    }

    /// <summary>
    /// Builds a new planter box named "planter" on open, cleared ground near the first map's centre on every peer, with
    /// the named colonist "grower" next to it, whose first work is growing. The other colonists are drafted.
    /// </summary>
    [DebugAction(Category, "Live: planter layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PlanterLayoutRequest()
    {
        PlanterLayout();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlanterLayout()
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        var growing = DefDatabase<WorkTypeDef>.GetNamed("Growing");
        var grower = map.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber)
            .FirstOrDefault(p => !p.Downed && !p.WorkTypeIsDisabled(growing));
        Require(grower != null, "No colonist can grow plants");
        foreach (var colonist in map.mapPawns.FreeColonistsSpawned.ToList())
        {
            colonist.drafter.Drafted = colonist != grower;
        }

        foreach (var type in DefDatabase<WorkTypeDef>.AllDefs.Where(t => !grower.WorkTypeIsDisabled(t)))
        {
            grower.workSettings.SetPriority(type, type == growing ? 1 : 0);
        }

        for (var hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            grower.timetable.SetAssignment(hour, TimeAssignmentDefOf.Work);
        }

        var planter = SpawnOwned("VFE_PlanterBox", center, map);
        grower.Position = center + new IntVec3(0, 0, -3);
        grower.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
        Named.ids["planter"] = planter.thingIDNumber;
        Named.ids["grower"] = grower.thingIDNumber;
        Emit("planter_layout", new { cell = center.ToString(), id = planter.thingIDNumber, grower = grower.thingIDNumber });
    }

    /// <summary>
    /// Selects the named planter "thing", presses its crop button and chooses the plant def "plant" from the menu, from
    /// this peer's interface as a player does. The menu's other plants are reported.
    /// </summary>
    [DebugAction(Category, "Live: choose crop", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ChooseCrop()
    {
        RequireInterface("Choose a crop from the interface, like a player");
        var request = Request();
        var planter = NamedThing(Str(request, "thing"));
        var plant = DefDatabase<ThingDef>.GetNamed(Str(request, "plant"));
        Find.Selector.ClearSelection();
        Find.Selector.Select(planter, playSound: false);
        var button = planter.GetGizmos().OfType<Command_SetPlantToGrow>().FirstOrDefault();
        Require(button != null, $"{planter.def.defName} has no crop button");
        button.ProcessInput(new Event());
        var menu = Find.WindowStack.Windows.OfType<FloatMenu>().LastOrDefault();
        Require(menu != null, "The crop button opened no menu");
        var options = (List<FloatMenuOption>)AccessTools.Field(typeof(FloatMenu), "options").GetValue(menu);
        var labels = options.Select(o => o.Label).ToArray();
        // The label may go on with the skill the plant needs.
        var option = options.FirstOrDefault(o => o.Label == plant.LabelCap || o.Label.StartsWith(plant.LabelCap + " ("));
        menu.Close(doCloseSound: false);
        Require(option != null, $"The menu has no {plant.label}: {string.Join(", ", labels)}");
        option.action();
        Emit("crop_chosen", new { plant = plant.defName, options = labels });
    }

    /// <summary>
    /// Moves this peer's camera on the map it views to the named thing "at", or with "corner" true to the map's corner.
    /// Each player has a camera of their own.
    /// </summary>
    [DebugAction(Category, "Live: camera", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void MoveCamera()
    {
        RequireInterface("Move the camera from the interface, like a player");
        var request = Request();
        var cell = Flag(request, "corner") ? new IntVec3(5, 0, 5) : NamedThing(Str(request, "at")).Position;
        Find.CameraDriver.JumpToCurrentMapLoc(cell);
        Emit("camera_moved", new { cell = cell.ToString(), map = Find.CurrentMap.uniqueID });
    }

    // Puts a map's clock forward to the start of an hour of its day. Returns by how many ticks.
    private static int ForwardClock(Map map, int hour)
    {
        RequireSynchronized("Changing a map's clock must be synchronized");
        var clock = map.AsyncTime();
        var longitude = Find.WorldGrid.LongLatOf(map.Tile).x;
        var dayTick = GenDate.DayTick(clock.mapTicks + clock.GameStartAbsTick, longitude);
        var forward = GenMath.PositiveMod((hour * GenDate.TicksPerHour) - dayTick, GenDate.TicksPerDay);
        MapStartAbsTick(clock) = clock.GameStartAbsTick + forward;
        return forward;
    }

    private static Thing SpawnOwned(string defName, IntVec3 cell, Map map)
    {
        var def = DefDatabase<ThingDef>.GetNamed(defName);
        var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
        thing.SetFaction(Faction.OfPlayer);
        return GenSpawn.Spawn(thing, cell, map, Rot4.North);
    }

    // What the button shows, what the scarecrow goes by, where the hares are, and which of them it frightened.
    private static object ScarecrowState()
    {
        var scarecrow = (ThingWithComps)NamedThing(Scarecrow);
        var comp = scarecrow.AllComps.First(c => c.GetType().FullName == "VFEF.CompScaresAnimals");
        return new
        {
            button_on = (bool)AccessTools.Field(scarecrow.GetType(), "shouldScare").GetValue(scarecrow),
            scares_tame = (bool)AccessTools.Field(comp.GetType(), "affectCA").GetValue(comp),
            hares = new[] { TameHare, WildHare }.Where(Named.ids.ContainsKey)
                .ToDictionary(n => n, n => NamedThing(n) is { Spawned: true } hare ? hare.Position.ToString() : null),
            scared = ScareLog.ToArray(),
        };
    }

    private static object SprinklerState()
    {
        var sprinkler = (ThingWithComps)NamedThing("sprinkler");
        var comp = sprinkler.AllComps.First(c => c.GetType().FullName == "VFEF.CompSprinkler");
        return new
        {
            hour = GenLocalDate.HourOfDay(sprinkler.Map),
            powered = sprinkler.GetComp<CompPowerTrader>().PowerOn,
            spraying = (bool)AccessTools.Field(comp.GetType(), "CurrentlySprinklingMotes").GetValue(comp),
            growth = SprinklerPlants.ToDictionary(p => p.Name, p => (NamedThing(p.Name) as Plant)?.Growth),
        };
    }

    private static object PlanterState()
    {
        var planter = (Building_PlantGrower)NamedThing("planter");
        return new
        {
            crop = planter.GetPlantDefToGrow().defName,
            plants = planter.PlantsOnMe.OrderBy(p => p.thingIDNumber)
                .Select(p => new { id = p.thingIDNumber, def = p.def.defName, cell = p.Position.ToString() }).ToArray(),
        };
    }
}
