using System.Linq;
using HarmonyLib;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Vanilla Plants Expanded - More Plants by Sarg Bjornson, Oskar Potocki</summary>
    /// <see href="https://github.com/Vanilla-Expanded/VanillaPlantsExpanded-MorePlants"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2748889667"/>
    [MpCompatFor("VanillaExpanded.VPlantsEMore")]
    internal class VanillaPlantsMorePlants
    {
        private static AccessTools.FieldRef<int>[] _nextColorFields;

        public VanillaPlantsMorePlants(ModContentPack mod)
        {
            PatchingUtilities.PatchSystemRand("VanillaPlantsExpandedMorePlants.Plant_SowsAdjacent:SpawnSetup", false);
            PatchingUtilities.PatchSystemRand("VanillaPlantsExpandedMorePlants.Plant_TransformOnMaturity:TickLong", false);

            // Toggle allow cut (1), allow sow (3)
            MpCompat.RegisterLambdaMethod("VanillaPlantsExpandedMorePlants.Zone_GrowingAquatic", "GetGizmos", 1, 3);
            MpCompat.RegisterLambdaMethod("VanillaPlantsExpandedMorePlants.Zone_GrowingSandy", "GetGizmos", 1, 3);
            MpCompat.RegisterLambdaMethod("VanillaPlantsExpandedMorePlants.Zone_GrowingFlowerGarden", "GetGizmos", 1, 3);

            // The mod counts each kind's zone colors since RimWorld started, so a player who joins would get other colors than
            // the host. Multiplayer resets the game's own counters on every load, but doesn't know about these.
            _nextColorFields = new[] { "Aquatic", "Sandy", "FlowerGarden" }
                .Select(kind => AccessTools.StaticFieldRefAccess<int>(AccessTools.DeclaredField(
                    $"VanillaPlantsExpandedMorePlants.Zone_Growing{kind}:next{kind}ZoneColorIndex")))
                .ToArray();
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(GameComponentUtility), nameof(GameComponentUtility.FinalizeInit)),
                postfix: new HarmonyMethod(typeof(VanillaPlantsMorePlants), nameof(ResetZoneColors)));
        }

        private static void ResetZoneColors()
        {
            foreach (var nextColor in _nextColorFields)
            {
                nextColor() = 0;
            }
        }
    }
}
