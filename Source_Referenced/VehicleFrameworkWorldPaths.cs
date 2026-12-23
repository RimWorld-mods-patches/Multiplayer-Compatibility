using System.Threading;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using RimWorld.Planet;
using Vehicles;
using Vehicles.World;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>
    /// What it costs a vehicle to cross each tile of the world. The mod works it out once a day on another thread, from
    /// the hour it gets to it, the winter of the time before, and a setting, so players could get it at different ticks
    /// or with different numbers. In multiplayer it depends on the day and the setting alone, and is there at once.
    /// </summary>
    [MpCompatRequireMod("SmashPhil.VehicleFramework")]
    internal static class VehicleFrameworkWorldPaths
    {
        private static bool builtIgnoringBiomes;

        public static void Patch()
        {
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(WorldVehiclePathGrid), nameof(WorldVehiclePathGrid.RecalculateAllPathCostsAsync)),
                prefix: new HarmonyMethod(typeof(VehicleFrameworkWorldPaths), nameof(PreDailyRebuild)));
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(WorldVehiclePathGrid), nameof(WorldVehiclePathGrid.WorldComponentTick)),
                prefix: new HarmonyMethod(typeof(VehicleFrameworkWorldPaths), nameof(PreWorldTick)));
            // A player who joins a paused game can order a caravan before the first tick.
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(World), nameof(World.FinalizeInit)),
                postfix: new HarmonyMethod(typeof(VehicleFrameworkWorldPaths), nameof(PostLoadWorld)));
        }

        private static bool PreDailyRebuild(WorldVehiclePathGrid __instance)
        {
            if (!MP.IsInMultiplayer)
                return true;

            Rebuild(__instance);
            return false;
        }

        private static void PreWorldTick(WorldVehiclePathGrid __instance)
        {
            if (MP.IsInMultiplayer && builtIgnoringBiomes != VehicleMod.settings.main.ignoreBiomeCostOnRoads)
                Rebuild(__instance);
        }

        private static void PostLoadWorld(World __instance)
        {
            if (MP.IsInMultiplayer && __instance.GetComponent<WorldVehiclePathGrid>() is { } grid)
                Rebuild(grid);
        }

        private static void Rebuild(WorldVehiclePathGrid grid)
        {
            var tiles = Find.WorldGrid.TilesCount;
            var vehicles = DefDatabase<VehicleDef>.AllDefsListForReading;
            var dayStart = GenTicks.TicksAbs - GenTicks.TicksAbs % GenDate.TicksPerDay;

            // The costs use the winter, which the mod only works out after them.
            for (var i = 0; i < tiles; i++)
                grid.RecalculateWinterPercentAt(i, dayStart);

            var changedRegions = new bool[vehicles.Count];
            for (var v = 0; v < vehicles.Count; v++)
            {
                for (var i = 0; i < tiles; i++)
                    changedRegions[v] |= grid.RecalculatePerceivedMovementDifficultyAt(i, vehicles[v]) == WorldVehiclePathGrid.GridState.RegionsDirty;
            }

            // Vehicles can share the regions of one of them, so these wait until all costs are there.
            for (var v = 0; v < vehicles.Count; v++)
            {
                if (changedRegions[v])
                    grid.reachability.RegenerateRegionsFor(vehicles[v], CancellationToken.None);
            }

            grid.allPathCostsRecalculatedDayOfYear = WorldVehiclePathGrid.DayOfYearAt0Long;
            grid.Initialized = true;
            builtIgnoringBiomes = VehicleMod.settings.main.ignoreBiomeCostOnRoads;
        }
    }
}
