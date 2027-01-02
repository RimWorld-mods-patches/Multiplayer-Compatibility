using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using Multiplayer.API;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Compat;

/// <summary>
/// Map Preview by m00nl1ght. Each player has their own previews, which their game generates on a thread of the mod's with
/// the game's own map generator, so a preview and a real map wait for each other. The seed that a player chooses for a
/// tile belongs to the world, and changes only by a synced command.
/// </summary>
/// <see href="https://github.com/m00nl1ght-dev/MapPreview"/>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2800857642"/>
[MpCompatFor("m00nl1ght.MapPreview")]
internal class MapPreview
{
    // Held while this game generates a map, real or a preview. The mod has a guard of its own, but it misses a preview
    // that is about to begin, or whose thread waits for something at that moment.
    private static readonly object GeneratorLock = new();

    private static FastInvokeHandler _seedsOf;
    private static FastInvokeHandler _commit;
    private static FastInvokeHandler _reset;

    // The preview that the current thread generates, if any.
    private static Func<bool> _isPreviewThread;
    private static Func<object> _currentRequest;
    private static FastInvokeHandler _requestTile;
    private static FastInvokeHandler _requestSeed;

    // The reroll window's seeds, the one that it writes when it closes, and whether the player confirmed that one.
    private static AccessTools.FieldRef<object, object> _windowSeeds;
    private static FieldInfo _windowSeed;
    private static bool _confirmed;

    public MapPreview(ModContentPack mod)
    {
        MP.RegisterSyncMethod(typeof(MapPreview), nameof(SyncedCommit));
        MP.RegisterSyncMethod(typeof(MapPreview), nameof(SyncedReset));
        // The mod's own loader brings in its code, which may be after compat.
        LongEventHandler.ExecuteWhenFinished(LatePatch);
    }

    private static void LatePatch()
    {
        var generator = AccessTools.TypeByName("MapPreview.MapPreviewGenerator");
        var request = AccessTools.TypeByName("MapPreview.MapPreviewRequest");
        _isPreviewThread = AccessTools.MethodDelegate<Func<bool>>(
            AccessTools.DeclaredPropertyGetter(generator, "IsGeneratingOnCurrentThread"));
        _currentRequest = AccessTools.MethodDelegate<Func<object>>(
            AccessTools.DeclaredPropertyGetter(generator, "CurrentRequest"));
        _requestTile = MethodInvoker.GetHandler(AccessTools.DeclaredPropertyGetter(request, "MapTile"));
        _requestSeed = MethodInvoker.GetHandler(AccessTools.DeclaredPropertyGetter(request, "Seed"));

        // Outermost, so that whatever other patches do to the generator's shared data is covered too.
        foreach (var method in new[]
                 {
                     AccessTools.DeclaredMethod(typeof(MapGenerator), nameof(MapGenerator.GenerateMap)),
                     AccessTools.DeclaredMethod(generator, "GeneratePreview"),
                 })
        {
            MpCompat.harmony.Patch(method,
                prefix: new HarmonyMethod(typeof(MapPreview), nameof(PreGenerate)) { priority = Priority.First + 1 },
                finalizer: new HarmonyMethod(typeof(MapPreview), nameof(PostGenerate)) { priority = Priority.Last });
        }

        var seeds = AccessTools.TypeByName("MapPreview.SeedRerollData");
        var commit = AccessTools.DeclaredMethod(seeds, "Commit", [typeof(int), typeof(int), typeof(bool)]);
        var reset = AccessTools.DeclaredMethod(seeds, "Reset", [typeof(int), typeof(bool)]);
        _seedsOf = MethodInvoker.GetHandler(AccessTools.DeclaredMethod(seeds, "GetFor"));
        _commit = MethodInvoker.GetHandler(commit);
        _reset = MethodInvoker.GetHandler(reset);
        // The mod's other overloads call these.
        MpCompat.harmony.Patch(commit, prefix: new HarmonyMethod(typeof(MapPreview), nameof(PreCommit)));
        MpCompat.harmony.Patch(reset, prefix: new HarmonyMethod(typeof(MapPreview), nameof(PreReset)));
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(seeds, "TryGet"),
            prefix: new HarmonyMethod(typeof(MapPreview), nameof(PreTryGet)));

        var window = AccessTools.TypeByName("MapPreview.MapSeedRerollWindow");
        _windowSeeds = AccessTools.FieldRefAccess<object, object>(AccessTools.DeclaredField(window, "_data"));
        _windowSeed = AccessTools.DeclaredField(window, "_actSeed");
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(window, nameof(Window.PreOpen)),
            postfix: new HarmonyMethod(typeof(MapPreview), nameof(PostOpenWindow)));
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(window, nameof(Window.DoWindowContents)),
            transpiler: new HarmonyMethod(typeof(MapPreview), nameof(NoteConfirmation)));
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(window, nameof(Window.PreClose)),
            prefix: new HarmonyMethod(typeof(MapPreview), nameof(PreCloseWindow)));
    }

    #region Generator

    // Also outside multiplayer: a preview may still be under way when a game is hosted. A real map may generate another
    // one, such as a pocket map, on the same thread, which already has the lock.
    private static void PreGenerate(ref bool __state)
    {
        Monitor.Enter(GeneratorLock, ref __state);
    }

    private static void PostGenerate(bool __state)
    {
        if (__state)
        {
            Monitor.Exit(GeneratorLock);
        }
    }

    #endregion

    #region Seeds

    private static bool PreCommit(int tileId, int seed, bool notifyWorldChanged)
    {
        if (!MP.IsInMultiplayer || MP.IsExecutingSyncCommand)
        {
            return true;
        }

        // Without a notification it is only a seed that the reroll window is about to preview, see PreTryGet.
        if (notifyWorldChanged && MP.InInterface)
        {
            SyncedCommit(tileId, seed);
        }

        return false;
    }

    private static bool PreReset(int tileId, bool notifyWorldChanged)
    {
        if (!MP.IsInMultiplayer || MP.IsExecutingSyncCommand)
        {
            return true;
        }

        if (notifyWorldChanged && MP.InInterface)
        {
            SyncedReset(tileId);
        }

        return false;
    }

    private static void SyncedCommit(int tileId, int seed)
    {
        _commit(_seedsOf(null, Find.World), tileId, seed, true);
    }

    private static void SyncedReset(int tileId)
    {
        _reset(_seedsOf(null, Find.World), tileId, true);
    }

    // Parts of the map generation ask for the tile's seed again. The reroll window writes each seed that it previews to
    // the world for that; here the preview's own request has it.
    private static bool PreTryGet(int tileId, ref int seed, ref bool __result)
    {
        if (!MP.IsInMultiplayer || !_isPreviewThread())
        {
            return true;
        }

        var request = _currentRequest();
        if (((PlanetTile)_requestTile(request)).tileId != tileId)
        {
            return true;
        }

        seed = (int)_requestSeed(request);
        __result = true;
        return false;
    }

    private static void PostOpenWindow()
    {
        _confirmed = false;
    }

    // While it draws, the window sets its seed only for a click on a preview's confirm button, and then closes. The seed
    // alone does not tell: the first preview has the one that the tile had when the window opened.
    private static IEnumerable<CodeInstruction> NoteConfirmation(IEnumerable<CodeInstruction> instr)
    {
        var patched = false;
        foreach (var ci in instr)
        {
            yield return ci;
            if (ci.StoresField(_windowSeed))
            {
                yield return new CodeInstruction(OpCodes.Call, AccessTools.DeclaredMethod(typeof(MapPreview), nameof(Confirm)));
                patched = true;
            }
        }

        if (!patched)
        {
            throw new Exception("Failed patching Map Preview: MapSeedRerollWindow.DoWindowContents");
        }
    }

    private static void Confirm()
    {
        _confirmed = true;
    }

    // The window writes its seed when it closes, also when the player chose none. Another player may have changed the
    // tile's seed meanwhile.
    private static void PreCloseWindow(object __instance)
    {
        if (MP.IsInMultiplayer && !_confirmed)
        {
            _windowSeeds(__instance) = null;
        }
    }

    #endregion
}
