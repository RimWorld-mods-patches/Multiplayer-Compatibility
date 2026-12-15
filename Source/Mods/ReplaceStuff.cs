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

/// <summary>Replace Stuff - Continued by Memegoddess, a continuation of Uuugggg's Replace Stuff</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3526354009"/>
[MpCompatFor("Memegoddess.ReplaceStuff")]
internal class ReplaceStuff
{
    private static AccessTools.FieldRef<Designator, ThingDef> _replaceStuffDefField;
    private static MethodInfo _isUnderFogMethod;
    private static Func<Thing, bool> _isUnderFog;
    private static AccessTools.FieldRef<bool> _blueprintOverRockField;

    // Set while a frame completes in multiplayer, with the storage settings copies to make again after vanilla's own.
    private static bool _completingFrame;
    private static readonly List<(Building_Storage newStore, StorageSettings oldSettings)> _frameStorageCopies = [];

    // The loader passes the mod's content pack; this patch has no use for it.
    public ReplaceStuff(ModContentPack _)
    {
        // The stuff picked in the replace designator's menu. Multiplayer builds a new designator for each synced
        // designation, whose constructor resets the stuff to wood: send it with the designation.
        var type = AccessTools.TypeByName("Replace_Stuff.Designator_ReplaceStuff");
        _replaceStuffDefField = AccessTools.FieldRefAccess<ThingDef>(type, "stuffDef");
        MP.RegisterSyncWorker<Designator>(SyncReplaceStuffDesignator, type, shouldConstruct: true);

        // When a cell is unfogged, the mod re-checks a blueprint on it unless the blueprint is still under fog. That
        // fog check reads Find.CurrentMap, the map the local player views, inside the tick: in multiplayer, check the
        // blueprint's own map instead. The call is replaced in the postfix, its only caller, as the one-line check
        // could be inlined.
        _isUnderFogMethod = AccessTools.DeclaredMethod(
            "Replace_Stuff.OverMineable.FogUtil:IsUnderFog", [typeof(Thing)]);
        _isUnderFog = AccessTools.MethodDelegate<Func<Thing, bool>>(_isUnderFogMethod);

        // The same re-check reads the blueprint-over-rock toggle, each player's own play setting. In multiplayer it
        // runs with the mod's default, on, so every peer keeps or destroys the blueprint alike; the toggle still
        // applies to the player's own placing.
        _blueprintOverRockField = AccessTools.StaticFieldRefAccess<bool>(AccessTools.DeclaredField(
            "Replace_Stuff.OverMineable.PlaySettings_BlueprintOverRockToggle:blueprintOverRock"));
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod("Replace_Stuff.OverMineable.UnFogFix:Postfix"),
            prefix: new HarmonyMethod(typeof(ReplaceStuff), nameof(PreUnfogRecheck)),
            finalizer: new HarmonyMethod(typeof(ReplaceStuff), nameof(PostUnfogRecheck)),
            transpiler: new HarmonyMethod(typeof(ReplaceStuff), nameof(CheckFogOnThingMap)));

        // When a bridge blueprint or frame is cancelled, the mod cancels what was planned above it, unless the local
        // player has it selected, which it reads inside the tick. In multiplayer nothing counts as selected: a thing
        // cancelled in the same order is already gone when its own synced cancel arrives, and that is skipped.
        var cancelAboveType = AccessTools.TypeByName("Replace_Stuff.PlaceBridges.CancelAboveBridges");
        MpCompat.harmony.Patch(MpMethodUtil.GetLambda(cancelAboveType, "CancelAbove", lambdaOrdinal: 0),
            transpiler: new HarmonyMethod(typeof(ReplaceStuff), nameof(IgnoreSelectionWhenCancelling)));

        // A storage building that replaces another gets the old one's storage settings through the mod's TickScheduler,
        // on the tick after it spawns, as a frame completing copies its own settings over the new building right after
        // spawning it. The scheduler is not saved, so a join point made before that tick loses the copy on every peer.
        // In multiplayer, copy at once, and once more after a completing frame's own copy; the mod's queued copy then
        // repeats the same.
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(
                "Replace_Stuff.NewThing.NewThingReplacement:TransferStorageSettings"),
            postfix: new HarmonyMethod(typeof(ReplaceStuff), nameof(CopyStorageSettingsNow)));
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Frame), nameof(Frame.CompleteConstruction)),
            prefix: new HarmonyMethod(typeof(ReplaceStuff), nameof(PreCompleteConstruction)),
            postfix: new HarmonyMethod(typeof(ReplaceStuff), nameof(PostCompleteConstruction)),
            finalizer: new HarmonyMethod(typeof(ReplaceStuff), nameof(FinalizeCompleteConstruction)));
    }

    private static void SyncReplaceStuffDesignator(SyncWorker sync, ref Designator designator)
    {
        if (sync.isWriting)
        {
            sync.Write(_replaceStuffDefField(designator));
        }
        else
        {
            _replaceStuffDefField(designator) = sync.Read<ThingDef>();
        }
    }

    private static IEnumerable<CodeInstruction> CheckFogOnThingMap(IEnumerable<CodeInstruction> instr,
        MethodBase baseMethod)
    {
        var replacement = MpMethodUtil.MethodOf(IsUnderFogOnThingMap);
        var replacedCount = 0;

        foreach (var ci in instr)
        {
            if (ci.Calls(_isUnderFogMethod))
            {
                ci.operand = replacement;
                replacedCount++;
            }

            yield return ci;
        }

        const int expected = 1;
        if (replacedCount != expected)
        {
            Log.Warning("Patched incorrect number of FogUtil.IsUnderFog calls "
                + $"(patched {replacedCount}, expected {expected}) "
                + $"for method {baseMethod.DeclaringType?.Name}:{baseMethod.Name}");
        }
    }

    private static void PreUnfogRecheck(out bool? __state)
    {
        __state = null;
        if (MP.IsInMultiplayer)
        {
            __state = _blueprintOverRockField();
            _blueprintOverRockField() = true;
        }
    }

    private static void PostUnfogRecheck(bool? __state)
    {
        if (__state.HasValue)
        {
            _blueprintOverRockField() = __state.Value;
        }
    }

    private static IEnumerable<CodeInstruction> IgnoreSelectionWhenCancelling(IEnumerable<CodeInstruction> instr,
        MethodBase baseMethod)
    {
        var target = AccessTools.DeclaredMethod(typeof(Selector), nameof(Selector.IsSelected));
        var replacement = MpMethodUtil.MethodOf(IsSelectedOutsideMultiplayer);
        var replacedCount = 0;

        foreach (var ci in instr)
        {
            if (ci.Calls(target))
            {
                ci.opcode = OpCodes.Call;
                ci.operand = replacement;
                replacedCount++;
            }

            yield return ci;
        }

        const int expected = 1;
        if (replacedCount != expected)
        {
            Log.Warning("Patched incorrect number of Selector.IsSelected calls "
                + $"(patched {replacedCount}, expected {expected}) "
                + $"for method {baseMethod.DeclaringType?.Name}:{baseMethod.Name}");
        }
    }

    private static bool IsSelectedOutsideMultiplayer(Selector selector, object obj)
        => !MP.IsInMultiplayer && selector.IsSelected(obj);

    private static void CopyStorageSettingsNow(Thing n, Thing o)
    {
        if (!MP.IsInMultiplayer || n is not Building_Storage newStore || o is not Building_Storage oldStore)
        {
            return;
        }

        newStore.settings.CopyFrom(oldStore.settings);
        if (_completingFrame)
        {
            _frameStorageCopies.Add((newStore, oldStore.settings));
        }
    }

    private static void PreCompleteConstruction() => _completingFrame = MP.IsInMultiplayer;

    private static void PostCompleteConstruction()
    {
        foreach (var (newStore, oldSettings) in _frameStorageCopies)
        {
            newStore.settings.CopyFrom(oldSettings);
        }
    }

    private static void FinalizeCompleteConstruction()
    {
        _completingFrame = false;
        _frameStorageCopies.Clear();
    }

    private static bool IsUnderFogOnThingMap(Thing thing)
    {
        if (!MP.IsInMultiplayer)
        {
            return _isUnderFog(thing);
        }

        var fogGrid = thing.Map.fogGrid;
        return GenAdj.OccupiedRect(thing.Position, thing.Rotation, thing.def.Size).Any(fogGrid.IsFogged);
    }
}
