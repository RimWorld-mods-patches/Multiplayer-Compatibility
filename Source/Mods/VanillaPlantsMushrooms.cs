using HarmonyLib;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Vanilla Plants Expanded - Mushrooms by Taranchuk, Sarg Bjornson, Oskar Potocki</summary>
    /// <see href="https://github.com/Vanilla-Expanded/VanillaPlantsExpanded-Mushrooms"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3006389281"/>
    [MpCompatFor("VanillaExpanded.VPlantsEMushrooms")]
    public class VanillaPlantsMushrooms
    {
        private static AccessTools.FieldRef<int> nextColorField;

        public VanillaPlantsMushrooms(ModContentPack mod)
        {
            // Toggle allow cut (1), allow sow (3)
            MpCompat.RegisterLambdaMethod("VanillaPlantsExpandedMushrooms.Zone_GrowingMushroom", "GetGizmos", 1, 3);

            // The mod counts zone colors since RimWorld started, so a player who joins would get other colors than the host.
            // Multiplayer resets the game's own counters on every load, but doesn't know about this one.
            nextColorField = AccessTools.StaticFieldRefAccess<int>(
                AccessTools.DeclaredField("VanillaPlantsExpandedMushrooms.Zone_GrowingMushroom:nextMushroomZoneColorIndex"));
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(GameComponentUtility), nameof(GameComponentUtility.FinalizeInit)),
                postfix: new HarmonyMethod(typeof(VanillaPlantsMushrooms), nameof(ResetZoneColor)));
        }

        private static void ResetZoneColor()
        {
            nextColorField() = 0;
        }
    }
}