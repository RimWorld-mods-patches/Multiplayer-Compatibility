using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Vanilla Animals Expanded - Endangered by Oskar Potocki, Sarg Bjornson, Erin, Taranchuk</summary>
    /// <see href="https://github.com/Vanilla-Expanded/VanillaAnimalsExpanded-Endangered"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2366589898"/>
    [MpCompatFor("VanillaExpanded.VAEEndAndExt")]
    class VanillaAnimalsEndangered
    {
        private static AccessTools.FieldRef<object, Pawn> animalField;

        public VanillaAnimalsEndangered(ModContentPack mod)
        {
            var type = AccessTools.TypeByName("VanillaAnimalsExpandedEndangered.Pawn_GetGizmos_Patch");

            // Confirm that the animal is released to the wild (1)
            MP.RegisterSyncDelegateLambda(type, "Postfix", 1);

            // The confirmation doesn't stop the game in multiplayer. By the answer the animal may have left the map or died, and
            // the mod's method would throw, or the colony has sold or released it, and it would be sent off once more, also
            // from its new owner. The check comes before Multiplayer's prefix, which could not send an animal that is gone.
            var confirm = MpMethodUtil.GetLambda(type, "Postfix", lambdaOrdinal: 1);
            animalField = AccessTools.FieldRefAccess<Pawn>(confirm.DeclaringType, "__instance");
            MpCompat.harmony.Patch(confirm,
                prefix: new HarmonyMethod(typeof(VanillaAnimalsEndangered), nameof(IsStillOurs)) { priority = Priority.First + 2 });
        }

        // As the button itself asks before it shows
        private static bool IsStillOurs(object __instance)
            => animalField(__instance) is { Spawned: true } animal && animal.Faction == Faction.OfPlayer;
    }
}
