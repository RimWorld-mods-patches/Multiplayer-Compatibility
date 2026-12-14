using System.Linq;
using System.Runtime.CompilerServices;
using LudeonTK;
using Multiplayer.Client;
using Verse;

namespace LiveTests;

// Fixtures for the one-spot-per-map cases: clearing every building of a def from every map, so a case starts from
// the spots it spawns itself.
public static partial class Actions
{
    private static void RegisterOneSpot()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(RemoveBuildings));
    }

    /// <summary>
    /// Removes every building of "def", and its frames and blueprints, from every map on every peer. For example
    /// {"def": "TradingSpot"}.
    /// </summary>
    [DebugAction(Category, "Live: remove buildings", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void RemoveBuildingsRequest()
    {
        var request = Request();
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def is { category: ThingCategory.Building }, $"{Str(request, "def")} is no building");
        RemoveBuildings(def.defName);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RemoveBuildings(string defName)
    {
        RequireSynchronized("Removing must be synchronized");
        var removed = 0;
        foreach (var map in Find.Maps)
        {
            // Its frames and blueprints too: a frame left by an earlier case would be finished later and replace a spot.
            var defs = new[] { defName, "Frame_" + defName, "Blueprint_" + defName };
            foreach (var thing in map.listerThings.AllThings.Where(t => defs.Contains(t.def.defName)).ToList())
            {
                thing.Destroy(DestroyMode.Vanish);
                removed++;
            }
        }

        Emit("buildings_removed", new { def = defName, removed });
    }
}
