using System.Collections;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Vanilla Traits Expanded by Oskar Potocki, Taranchuk, Chowder</summary>
    /// <see href="https://github.com/Vanilla-Expanded/VanillaTraitsExpanded"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2296404655"/>
    [MpCompatFor("VanillaExpanded.VanillaTraitsExpanded")]
    public class VanillaTraitsExpanded
    {
        private static AccessTools.FieldRef<IDictionary> mapPawnsAnimalListField;
        
        public VanillaTraitsExpanded(ModContentPack mod)
        {
            LongEventHandler.ExecuteWhenFinished(LatePatch);

            // Clear cache
            {
                // List of animals on current map for menagerist trait
                var field = AccessTools.DeclaredField("VanillaTraitsExpanded.ThoughtWorker_AnimalsInColony:mapPawns");
                mapPawnsAnimalListField = AccessTools.StaticFieldRefAccess<IDictionary>(field);

                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(GameComponentUtility), nameof(GameComponentUtility.FinalizeInit)),
                    postfix: new HarmonyMethod(typeof(VanillaTraitsExpanded), nameof(ClearCache)));
            }
        }

        private static void LatePatch()
        {
            // Remember an absent-minded pawn's order, which the pawn may forget later, only in synced context
            {
                // A sync method catches the order itself, but the prefixes and postfixes still run for the player giving it.
                // That player's game would then have an order in its list that the others don't have yet.
                PatchingUtilities.PatchCancelInInterface(AccessTools.DeclaredMethod("VanillaTraitsExpanded.TryTakeOrderedJob_Patch:Postfix"));
            }

            // Closing the mod's settings removes the unticked traits from this player's running game. New pawns would then
            // get other traits than for the other players. In multiplayer the change counts from the next start of the game.
            PatchingUtilities.PatchCancelInInterface("VanillaTraitsExpanded.DefsRemover:DoDefsRemoval");

            // The mod checks its cowards in a game component's tick. In a game with several factions no player's faction is
            // active there, so a player's coward would be taken for a visitor and leave the map instead of fleeing.
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod("VanillaTraitsExpanded.TraitsManager:TryForceFleeCowards"),
                transpiler: new HarmonyMethod(typeof(VanillaTraitsExpanded), nameof(CowardFactionTranspiler)));
        }

        // The first comparison with the player's faction is "pawn.Faction == Faction.OfPlayer". The later ones pick a message.
        private static IEnumerable<CodeInstruction> CowardFactionTranspiler(IEnumerable<CodeInstruction> insts)
        {
            var ofPlayer = AccessTools.DeclaredPropertyGetter(typeof(Faction), nameof(Faction.OfPlayer));
            var replaced = false;

            foreach (var ci in insts)
            {
                if (!replaced && ci.Calls(ofPlayer))
                {
                    // The pawn's faction is on the stack
                    yield return new CodeInstruction(OpCodes.Dup).MoveLabelsFrom(ci);
                    yield return new CodeInstruction(OpCodes.Call,
                        AccessTools.DeclaredMethod(typeof(VanillaTraitsExpanded), nameof(PlayerFactionFor)));
                    replaced = true;
                }
                else
                {
                    yield return ci;
                }
            }

            if (!replaced)
            {
                Log.Error("Vanilla Traits Expanded: cowards could not be patched for games with several factions");
            }
        }

        private static Faction PlayerFactionFor(Faction pawnFaction)
            => MP.IsInMultiplayer && pawnFaction is { IsPlayer: true } ? pawnFaction : Faction.OfPlayer;

        private static void ClearCache() => mapPawnsAnimalListField().Clear();
    }
}