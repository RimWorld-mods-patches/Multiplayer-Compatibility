using System.Collections;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Compat
{
    /// <summary>Vanilla Traits Expanded by Oskar Potocki, Taranchuk, Chowder</summary>
    /// <see href="https://github.com/Vanilla-Expanded/VanillaTraitsExpanded"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2296404655"/>
    [MpCompatFor("VanillaExpanded.VanillaTraitsExpanded")]
    public class VanillaTraitsExpanded
    {
        private static AccessTools.FieldRef<IDictionary> mapPawnsAnimalListField;

        // TraitsManager.Instance and its forcedJobs: each absent-minded pawn with the job it was last ordered to do
        private static AccessTools.FieldRef<object> traitsManagerField;
        private static AccessTools.FieldRef<object, IDictionary> forcedJobsField;

        // The orders that are being given right now. More than one if an order leads to another before it is done.
        private static readonly List<Order> ordersInProgress = new();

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

            // Forget an order as soon as its job ends. The mod looks whether the pawn's current job is the object it remembered,
            // but the game reuses the objects of ended jobs. A player who has just joined has none in store, so the pawn's
            // next job is soon the same object again. Only that player's game would then roll for an order that has ended.
            {
                var type = AccessTools.TypeByName("VanillaTraitsExpanded.TraitsManager");
                traitsManagerField = AccessTools.StaticFieldRefAccess<object>(AccessTools.DeclaredField(type, "Instance"));
                forcedJobsField = AccessTools.FieldRefAccess<IDictionary>(type, "forcedJobs");

                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(JobMaker), nameof(JobMaker.ReturnToPool)),
                    prefix: new HarmonyMethod(typeof(VanillaTraitsExpanded), nameof(ForgetEndedOrder)));

                // An order can end before the mod remembers it, for example to equip a weapon at the pawn's feet.
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.TryTakeOrderedJob)),
                    prefix: new HarmonyMethod(typeof(VanillaTraitsExpanded), nameof(StartOrder)),
                    postfix: new HarmonyMethod(typeof(VanillaTraitsExpanded), nameof(ForgetOrderEndedAtOnce)) { priority = Priority.Last },
                    finalizer: new HarmonyMethod(typeof(VanillaTraitsExpanded), nameof(FinishOrder)));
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

        private static IDictionary ForcedJobs
            => traitsManagerField() is { } manager ? forcedJobsField(manager) : null;

        private static void ForgetEndedOrder(Job job)
        {
            if (job == null || !MP.IsInMultiplayer || MP.InInterface)
            {
                return;
            }

            foreach (var order in ordersInProgress)
            {
                order.ended |= order.job == job;
            }

            if (ForcedJobs is not { Count: > 0 } forcedJobs)
            {
                return;
            }

            // The mod ends jobs while it goes through this list. Removing from it meanwhile is allowed since .NET Core 3.
            object pawn = null;
            foreach (DictionaryEntry entry in forcedJobs)
            {
                if (entry.Value == job)
                {
                    pawn = entry.Key;
                    break;
                }
            }

            if (pawn != null)
            {
                forcedJobs.Remove(pawn);
            }
        }

        private static void StartOrder(Job job, out Order __state)
        {
            __state = new Order { job = job };
            ordersInProgress.Add(__state);
        }

        private static void ForgetOrderEndedAtOnce(Pawn ___pawn, Order __state)
        {
            if (__state is { ended: true })
            {
                ForcedJobs?.Remove(___pawn);
            }
        }

        // A finalizer, so that an order that throws does not stay in the list
        private static void FinishOrder(Order __state) => ordersInProgress.Remove(__state);

        private class Order
        {
            public Job job;
            public bool ended;
        }

        private static void ClearCache() => mapPawnsAnimalListField().Clear();
    }
}