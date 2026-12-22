using System;
using System.Collections.Generic;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;
using Verse.AI;

namespace Multiplayer.Compat;

/// <summary>Cook Spoiling First by Dogard</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3613496333"/>
[MpCompatFor("dogard.cookspoilingfirst")]
internal class CookSpoilingFirst
{
    private const string PatchType = "CookSpoilingFirst.WorkGiver_DoBill_TryFindBestBillIngredients_Patch";

    private static AccessTools.FieldRef<Dictionary<(Pawn, Bill), (List<ThingCount>, int)>> _ingredientCache;

    private static Func<object> _modSettings;
    private static AccessTools.FieldRef<object, bool> _restrictToHomeZone;
    private static object _settings;

    public CookSpoilingFirst(ModContentPack mod)
    {
        // The search reads the home-zone limit from each player's own settings. A cook who has a pick in the cache
        // below keeps it after a change, as in single player.
        var modType = AccessTools.TypeByName("CookSpoilingFirst.CookSpoilingFirstMod");
        _modSettings = AccessTools.MethodDelegate<Func<object>>(AccessTools.DeclaredPropertyGetter(modType, "Settings"));
        _restrictToHomeZone = AccessTools.FieldRefAccess<bool>(
            AccessTools.TypeByName("CookSpoilingFirst.CookSpoilingFirstSettings"), "restrictToHomeZone");
        SyncedModSettings.Register(mod, modType,
        [
            // The settings object is looked up on first use: the mod may load after compat.
            new SyncedModSettings.Setting<bool>("restrictToHomeZone",
                () => ref _restrictToHomeZone(_settings ??= _modSettings())),
        ]);

        // The mod's postfix on WorkGiver_DoBill.TryFindBestBillIngredients keeps each cook's pick for a bill for 600
        // ticks, in a static cache the game does not save.
        _ingredientCache = AccessTools.StaticFieldRefAccess<Dictionary<(Pawn, Bill), (List<ThingCount>, int)>>(
            AccessTools.DeclaredField(PatchType + ":ingredientCache"));
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(PatchType + ":Postfix"),
            prefix: new HarmonyMethod(typeof(CookSpoilingFirst), nameof(PreSearch)),
            finalizer: new HarmonyMethod(typeof(CookSpoilingFirst), nameof(PostSearch)));
    }

    private static void PreSearch(Bill bill, Pawn pawn, Thing billGiver,
        out Dictionary<(Pawn, Bill), (List<ThingCount>, int)> __state)
    {
        __state = null;
        if (!MP.IsInMultiplayer)
        {
            return;
        }

        // A search from the interface, such as the bill giver's right-click menu, runs on one peer only: it still
        // gets the mod's pick, but from an empty cache of its own, so the peers' caches stay alike. Its pick may then
        // differ from the one the cook takes from the cache in the tick; that only shows in the menu, as an order
        // from it carries its own synced job. It returns before the check below, which changes the real cache.
        if (MP.InInterface)
        {
            __state = _ingredientCache();
            _ingredientCache() = [];
            return;
        }

        // The mod replays a cached pick without checking it, so a cook whose food was destroyed or taken keeps starting
        // a job that fails at once. A pick that fails the checks Butcher Spoiling First, by the same author, makes on
        // its own is dropped, and the mod searches afresh. Single player has the same bug, but compat's scope is
        // multiplayer and the mod's single player behaviour is the mod's to fix (reported upstream): this runs in
        // multiplayer only.
        var cache = _ingredientCache();
        if (cache.TryGetValue((pawn, bill), out var cached) && !IsCachedPickValid(cached.Item1, pawn, bill, billGiver))
        {
            cache.Remove((pawn, bill));
        }
    }

    // A finalizer, so the real cache comes back even if the mod's postfix throws.
    private static void PostSearch(Dictionary<(Pawn, Bill), (List<ThingCount>, int)> __state)
    {
        if (__state != null)
        {
            _ingredientCache() = __state;
        }
    }

    private static bool IsCachedPickValid(List<ThingCount> pick, Pawn pawn, Bill bill, Thing billGiver)
    {
        foreach (var thingCount in pick)
        {
            var thing = thingCount.Thing;
            if (thing == null || thing.Destroyed || !thing.Spawned || thing.stackCount < thingCount.Count)
            {
                return false;
            }

            if (thing.IsForbidden(pawn) || !bill.ingredientFilter.Allows(thing))
            {
                return false;
            }

            if (bill.ingredientSearchRadius < 999f
                && (thing.Position - billGiver.Position).LengthHorizontalSquared
                > bill.ingredientSearchRadius * bill.ingredientSearchRadius)
            {
                return false;
            }

            if (!pawn.CanReserveAndReach(thing, PathEndMode.ClosestTouch, pawn.NormalMaxDanger()))
            {
                return false;
            }
        }

        return true;
    }
}
