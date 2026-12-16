using System.Collections.Generic;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Butcher Spoiling First by Dogard</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3603496749"/>
[MpCompatFor("dogard.butcherspoilingfirst")]
internal class ButcherSpoilingFirst
{
    private const string PatchType = "ButcherSpoilingFirst.WorkGiver_DoBill_TryFindBestBillIngredients_Patch";

    private static AccessTools.FieldRef<Dictionary<(Pawn, Bill), (Thing, int)>> _corpseCache;

    // The loader passes the mod's content pack; this patch has no use for it.
    public ButcherSpoilingFirst(ModContentPack _)
    {
        // The mod's postfix on WorkGiver_DoBill.TryFindBestBillIngredients keeps each butcher's pick for a bill for
        // 600 ticks, in a static cache the game does not save. It checks a cached pick before replaying it.
        _corpseCache = AccessTools.StaticFieldRefAccess<Dictionary<(Pawn, Bill), (Thing, int)>>(
            AccessTools.DeclaredField(PatchType + ":corpseCache"));
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(PatchType + ":Postfix"),
            prefix: new HarmonyMethod(typeof(ButcherSpoilingFirst), nameof(PreSearch)),
            finalizer: new HarmonyMethod(typeof(ButcherSpoilingFirst), nameof(PostSearch)));
    }

    // A search from the interface, such as the bill giver's right-click menu, runs on one peer only: it still gets the
    // mod's pick, but from an empty cache of its own, so the peers' caches stay alike. Its pick may then differ from
    // the one the butcher takes from the cache in the tick; that only shows in the menu, as an order from it carries
    // its own synced job.
    private static void PreSearch(out Dictionary<(Pawn, Bill), (Thing, int)> __state)
    {
        __state = null;
        if (MP.IsInMultiplayer && MP.InInterface)
        {
            __state = _corpseCache();
            _corpseCache() = [];
        }
    }

    // A finalizer, so the real cache comes back even if the mod's postfix throws.
    private static void PostSearch(Dictionary<(Pawn, Bill), (Thing, int)> __state)
    {
        if (__state != null)
        {
            _corpseCache() = __state;
        }
    }
}
