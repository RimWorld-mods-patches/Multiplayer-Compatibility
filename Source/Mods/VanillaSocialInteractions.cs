using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Vanilla Social Interactions Expanded by Oskar Potocki, Taranchuk</summary>
    /// <see href="https://github.com/Vanilla-Expanded/VanillaSocialInteractionsExpanded"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2439736083"/>
    [MpCompatFor("VanillaExpanded.VanillaSocialInteractionsExpanded")]
    public class VanillaSocialInteractions
    {
        private static AccessTools.FieldRef<IDictionary> averageOpinionCacheField;
        private static AccessTools.FieldRef<object> socialInteractionsManagerField;
        private static AccessTools.FieldRef<IDictionary> checkedPawnsField;

        // VSIE_Utils
        private static Func<Pawn, float> averageOpinionOf;
        // FloatValueCache
        private static AccessTools.FieldRef<object, float> cachedValueField;
        // VanillaSocialInteractionsExpandedSettings
        private static AccessTools.FieldRef<bool> enableInspirationsField;

        public VanillaSocialInteractions(ModContentPack mod)
        {
            // Clear static caches between games
            // VSIE_Utils.averageOpinionOfCache - cached opinion values per pawn
            var field = AccessTools.DeclaredField("VanillaSocialInteractionsExpanded.VSIE_Utils:averageOpinionOfCache");
            averageOpinionCacheField = AccessTools.StaticFieldRefAccess<IDictionary>(field);

            // VSIE_Utils.sManager - cached GameComponent reference, stale between games
            var sManagerField = AccessTools.DeclaredField("VanillaSocialInteractionsExpanded.VSIE_Utils:sManager");
            socialInteractionsManagerField = AccessTools.StaticFieldRefAccess<object>(sManagerField);

            // ImmunityRecord_ImmunityTickInterval_Patch.checkedPawns - tracks pawns checked for trait development
            var checkedField = AccessTools.DeclaredField("VanillaSocialInteractionsExpanded.ImmunityRecord_ImmunityTickInterval_Patch:checkedPawns");
            checkedPawnsField = AccessTools.StaticFieldRefAccess<IDictionary>(checkedField);

            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(GameComponentUtility), nameof(GameComponentUtility.FinalizeInit)),
                postfix: new HarmonyMethod(typeof(VanillaSocialInteractions), nameof(ClearCache)));

            // The jobs in a save keep the manager they find when they are loaded, which is before the caches are cleared.
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Game), nameof(Game.LoadGame)),
                prefix: new HarmonyMethod(typeof(VanillaSocialInteractions), nameof(ForgetManager)));

            // Takes every trait that does not fit the pawn off the game's own list, until RimWorld is restarted. Players
            // who started at different times then draw new traits, and those of new pawns, from different lists.
            MpCompat.harmony.Patch(
                AccessTools.DeclaredMethod("VanillaSocialInteractionsExpanded.SocialInteractionsManager:TryDevelopNewTrait"),
                prefix: new HarmonyMethod(typeof(VanillaSocialInteractions), nameof(PreTryDevelopNewTrait)),
                finalizer: new HarmonyMethod(typeof(VanillaSocialInteractions), nameof(RestoreTraits)));

            LongEventHandler.ExecuteWhenFinished(LatePatch);

            // Read in the tick, from each player's own settings.
            var modType = AccessTools.TypeByName("VanillaSocialInteractionsExpanded.VanillaSocialInteractionsExpandedMod");
            var settings = AccessTools.TypeByName("VanillaSocialInteractionsExpanded.VanillaSocialInteractionsExpandedSettings");
            enableInspirationsField = Field("EnableInspirations");
            // Without inspirations, takes the mod's own off the game's list at startup, and for the player who closes the
            // settings window. Here the list stays whole, and they cannot occur while the setting is off.
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(modType, "ApplySettings"),
                prefix: new HarmonyMethod(typeof(VanillaSocialInteractions), nameof(Skip)));
            MpCompat.harmony.Patch(
                AccessTools.DeclaredMethod(typeof(InspirationWorker), nameof(InspirationWorker.InspirationCanOccur)),
                postfix: new HarmonyMethod(typeof(VanillaSocialInteractions), nameof(PostInspirationCanOccur)));
            string[] names =
            [
                "EnableMemories", "EnableInspirations", "EnableAspirations", "EnableObtainingNewTraits", "EnableVenting",
                "EnableBestFriend", "EnableTeaching", "EnableManyHandsMakeLightWork", "EnableDiscord", "EnableGroupActivities",
                "EnableDating", "EnableUnitedWeStand", "EnableSocialEnvironmentThoughts", "EnableOneNightStand",
            ];
            SyncedModSettings.Register(mod, modType,
                names.Select(name => (SyncedModSettings.Setting)new SyncedModSettings.Setting<bool>(name, Field(name))).ToArray());

            AccessTools.FieldRef<bool> Field(string name) =>
                AccessTools.StaticFieldRefAccess<bool>(AccessTools.DeclaredField(settings, name));
        }

        // The static constructor of VSIE_Utils needs the defs.
        private static void LatePatch()
        {
            averageOpinionOf = AccessTools.MethodDelegate<Func<Pawn, float>>(
                AccessTools.DeclaredMethod("VanillaSocialInteractionsExpanded.VSIE_Utils:AverageOpinionOf"));
            cachedValueField = AccessTools.FieldRefAccess<float>("VanillaSocialInteractionsExpanded.FloatValueCache:value");
            MpCompat.harmony.Patch(
                AccessTools.DeclaredMethod("VanillaSocialInteractionsExpanded.VSIE_Utils:GetAverageOpinionOf"),
                prefix: new HarmonyMethod(typeof(VanillaSocialInteractions), nameof(PreGetAverageOpinionOf)));
        }

        private static void ClearCache()
        {
            averageOpinionCacheField().Clear();
            socialInteractionsManagerField() = null;
            checkedPawnsField().Clear();
        }

        private static void ForgetManager() => socialInteractionsManagerField() = null;

        private static void PreTryDevelopNewTrait(out List<TraitDef> __state)
        {
            __state = DefDatabase<TraitDef>.AllDefsListForReading.ToList();
        }

        private static void RestoreTraits(List<TraitDef> __state)
        {
            var traits = DefDatabase<TraitDef>.AllDefsListForReading;
            if (__state != null && traits.Count != __state.Count)
            {
                traits.Clear();
                traits.AddRange(__state);
            }
        }

        // The mod keeps a pawn's reputation for an hour from when something asks for it, and a prisoner's needs tab asks
        // too. The interface gets the one that is kept, however old, and keeps none of its own.
        private static bool PreGetAverageOpinionOf(Pawn pawn, ref float __result)
        {
            if (!MP.InInterface)
            {
                return true;
            }

            __result = averageOpinionCacheField()[pawn] is { } cached ? cachedValueField(cached) : averageOpinionOf(pawn);
            return false;
        }

        private static bool Skip() => false;

        private static void PostInspirationCanOccur(InspirationWorker __instance, ref bool __result)
        {
            if (__result && !enableInspirationsField() && __instance.def.defName.StartsWith("VSIE_"))
            {
                __result = false;
            }
        }
    }
}