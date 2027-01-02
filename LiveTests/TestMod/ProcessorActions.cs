using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;

namespace LiveTests;

// The Vanilla Expanded Framework's item processors (PipeSystem), for every mod with such buildings, and Vanilla Furniture
// Expanded - Factory's smelter, the one that can be overclocked.
public static partial class Actions
{
    private const string Factory = "factory";

    // The map's tick at which the factory finished a process on this peer.
    private static readonly List<int> FactoryFinished = [];

    private static void RegisterProcessors()
    {
        if (AccessTools.TypeByName(ProcessorComp) == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(FillProcessor));
        ExactConditions["after rare tick"] = request =>
        {
            // A building ticks rarely when the game's tick and its ID leave the same remainder.
            var (id, offset) = (NamedThing(Str(request, "thing")).thingIDNumber, Int(request, "ticks", 0));
            return () => GenMath.PositiveMod(Find.TickManager.TicksGame - id, GenTicks.TickRareInterval) is var since
                && since >= offset && since < offset + 25;
        };
        // The defs are not loaded yet.
        if (AccessTools.TypeByName("VanillaFurnitureExpandedFactory.Building_FactoryHopper") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(FactoryLayout));
        StateGroups[Factory] = _ => FactoryState();
        ExactConditions["factory finished"] = _ => () => FactoryFinished.Count > 0;
        GuiHarmony.Patch(AccessTools.Method("PipeSystem.Process:ResetProcess"),
            postfix: new HarmonyMethod(typeof(Actions), nameof(NoteFinished)));
    }

    /// <summary>
    /// Builds an automated smelter named "factory" on every peer, on factory floor near the first map's centre, with a
    /// charged battery and an output hopper that takes steel. An older one is removed, and the weather is clear, since rain
    /// can short-circuit the smelter.
    /// </summary>
    [DebugAction(Category, "Live: factory layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void FactoryLayoutRequest()
    {
        FactoryLayout();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void FactoryLayout()
    {
        RequireSynchronized("Laying out a case must be synchronized");
        // Left open by a case that failed.
        foreach (var window in Find.WindowStack.Windows.Where(w => w.GetType().FullName == "PipeSystem.Window_Overclock").ToList())
        {
            Find.WindowStack.TryRemove(window);
        }

        var map = Find.Maps.First();
        foreach (var old in map.listerThings.AllThings.Where(IsProcessor).ToList())
        {
            foreach (var name in Named.ids.Where(n => n.Value == old.thingIDNumber).Select(n => n.Key).ToList())
            {
                Named.ids.Remove(name);
            }

            // One that is removed with ingredients in it puts them on the map it has just left, which is an error of the mod.
            foreach (var process in ProcessesOf(old).Cast<object>().ToList())
            {
                AccessTools.Method(process.GetType(), "ResetProcess").Invoke(process, [false]);
            }

            old.Destroy();
        }

        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        foreach (var cell in CellRect.CenteredOn(center, 7, 7))
        {
            map.terrainGrid.SetTerrain(cell, DefDatabase<TerrainDef>.GetNamed("VFEF_FactoryFloor"));
        }

        map.weatherManager.lastWeather = map.weatherManager.curWeather = WeatherDefOf.Clear;
        map.weatherDecider.DisableRainFor(GenDate.TicksPerDay);
        var smelter = SpawnOwned("VFEFactory_AutomatedSmelter", center, map);
        var hopper = (Building_Storage)SpawnOwned("VFEFactory_FactoryHopper", smelter.InteractionCell, map);
        hopper.settings.filter.SetAllow(ThingDefOf.Steel, true);
        PowerFromBattery(smelter, map);
        Named.ids[Factory] = smelter.thingIDNumber;
        FactoryFinished.Clear();
        Emit("factory_layout", new { id = smelter.thingIDNumber });
    }

    private static void NoteFinished(bool finished, ThingWithComps ___parent)
    {
        if (finished && Named.ids.TryGetValue(Factory, out var id) && ___parent.thingIDNumber == id)
        {
            FactoryFinished.Add(Find.TickManager.TicksGame);
        }
    }

    // Reads fields only, as ProcessorsState does.
    private static object FactoryState()
    {
        if (!Named.ids.ContainsKey(Factory))
        {
            return null;
        }

        var factory = NamedThing(Factory);
        var process = ProcessesOf(factory).Cast<object>().FirstOrDefault();
        var age = Find.TickManager.TicksGame - factory.thingIDNumber;
        return new
        {
            id = factory.thingIDNumber,
            // Goes up by one each time it works. Rounded down, also when its ID is higher than the tick.
            rare_ticks = (age - GenMath.PositiveMod(age, GenTicks.TickRareInterval)) / GenTicks.TickRareInterval,
            overclock = (float)ReadPath(ProcessorOf(factory), "overclockMultiplier"),
            process = process == null ? null : ((Def)ReadPath(process, "def")).defName,
            ticks = process == null ? 0 : (int)ReadPath(process, "ticksOrQualityTicks"),
            ticks_left = process == null ? 0 : (int)ReadPath(process, "tickLeft"),
            finished = FactoryFinished.ToArray(),
            steel = factory.InteractionCell.GetThingList(factory.Map).Where(t => t.def == ThingDefOf.Steel).Sum(t => t.stackCount),
        };
    }
}
