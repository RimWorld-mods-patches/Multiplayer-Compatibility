using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Build From Inventory - Continued by MemeGoddess</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3534185281"/>
[MpCompatFor("memegoddess.buildfrominventory")]
internal class BuildFromInventory
{
    private const string UseInventoryType = "Build_From_Inventory.UseInventory";

    private const string CacheType = "Build_From_Inventory.ItemInvAvailabilityMapComp";

    private static MethodInfo _orInInventory;

    // The loader passes the mod's content pack; this patch has no use for it.
    public BuildFromInventory(ModContentPack _)
    {
        // The mod counts inventories where WorkGiver_ConstructDeliverResources.ResourceDeliverJobFor asks whether a
        // material is available. On 1.7 the delivery work givers first ask GenConstruct.CanGetResources_NewTemp, which
        // counts the map's items only, so a material held only in an inventory is never delivered. This asks the mod's
        // own check there too.
        _orInInventory = AccessTools.DeclaredMethod(UseInventoryType + ":OrInInventory");
        // That check reads the mod's map component, which caches each answer until its next tick. A right-click menu
        // asks between ticks, on one peer only, so it would fill that peer's cache for the delivery jobs of the next
        // tick. From the interface the answer is counted without the cache.
        var cached = AccessTools.DeclaredMethod(CacheType + ":ThingsAvailableInventories");
        if (_orInInventory == null || cached == null)
        {
            Log.Error($"Build From Inventory: {UseInventoryType}.OrInInventory or {CacheType}.ThingsAvailableInventories " +
                      "is missing, so compat patches nothing for the mod.");
            return;
        }

        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(GenConstruct), nameof(GenConstruct.CanGetResources_NewTemp)),
            transpiler: new HarmonyMethod(typeof(BuildFromInventory), nameof(CountInventories)));
        MpCompat.harmony.Patch(cached, prefix: new HarmonyMethod(typeof(BuildFromInventory), nameof(UncachedInInterface)));
    }

    private static IEnumerable<CodeInstruction> CountInventories(IEnumerable<CodeInstruction> instr)
    {
        var target = AccessTools.DeclaredMethod(typeof(ItemAvailability), nameof(ItemAvailability.ThingsAvailableAnywhere));
        var patched = false;
        foreach (var ci in instr)
        {
            // An instance call becomes a static one with the instance first, as the mod's own transpiler does.
            if (ci.operand is MethodInfo method && method == target)
            {
                ci.opcode = OpCodes.Call;
                ci.operand = _orInInventory;
                patched = true;
            }

            yield return ci;
        }

        if (!patched)
        {
            throw new Exception("Failed patching Build From Inventory: GenConstruct.CanGetResources_NewTemp");
        }
    }

    // The mod's own count, as ThingsAvailableInventories computes it before caching: any spawned pawn of the faction
    // that holds the def, whatever the amount.
    private static bool UncachedInInterface(MapComponent __instance, ThingDef def, Faction faction, ref bool __result)
    {
        if (!MP.IsInMultiplayer || !MP.InInterface)
        {
            return true;
        }

        __result = __instance.map.mapPawns.SpawnedPawnsInFaction(faction).Any(p => p.inventory.GetDirectlyHeldThings().Contains(def));
        return false;
    }
}
