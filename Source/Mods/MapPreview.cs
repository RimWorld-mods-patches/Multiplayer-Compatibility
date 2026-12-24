using System;
using System.Reflection;
using HarmonyLib;
using Multiplayer.API;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Map Preview by m00nl1ght</summary>
/// <see href="https://github.com/m00nl1ght-dev/MapPreview"/>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2800857642"/>
[MpCompatFor("m00nl1ght.MapPreview")]
internal class MapPreview
{
    private static MethodInfo _clearQueueMethod;
    private static MethodInfo _subscribeGenPatchesMethod;
    private static MethodInfo _unsubscribeGenPatchesMethod;
    private static MethodInfo _onWorldTileSelectedMethod;
    private static MethodInfo _updateWhileWorldShownMethod;
    private static MethodInfo _mapAsyncTimeMethod;
    private static PropertyInfo _asyncTimePausedProperty;
    private static PropertyInfo _mapPreviewWindowInstanceProperty;
    private static MethodInfo _seedRerollGetForMethod;

    /// <summary>
    /// Whether this client currently has Map Preview's generation patches attached, or null before the
    /// first evaluation. Compared against replicated state every update so the answer is level-triggered:
    /// a client that joined mid-session, or that missed a transition, converges on the next tick instead
    /// of staying out of step until the next change.
    /// </summary>
    private static bool? _genPatchesSubscribed;

    public MapPreview(ModContentPack mod)
    {
        var generatorType = AccessTools.TypeByName("MapPreview.MapPreviewGenerator");
        if (generatorType == null)
        {
            Log.Error("MPCompat :: Map Preview compatibility failed: MapPreviewGenerator type not found.");
            return;
        }

        var allowPrefix = new HarmonyMethod(typeof(MapPreview), nameof(AllowPreviewGeneration));
        Patch("QueuePreviewRequest", AccessTools.Method(generatorType, "QueuePreviewRequest"), allowPrefix);
        Patch("GeneratePreview", AccessTools.Method(generatorType, "GeneratePreview"), allowPrefix);
        Patch("GenerateContentsIntoPreview", AccessTools.Method(generatorType, "GenerateContentsIntoPreview"), allowPrefix);

        _clearQueueMethod = AccessTools.Method(generatorType, "ClearQueue");

        var apiType = AccessTools.TypeByName("MapPreview.MapPreviewAPI");
        if (apiType == null)
        {
            Log.Error("MPCompat :: Map Preview compatibility failed: MapPreviewAPI type not found.");
            return;
        }

        Patch("SubscribeGenPatches", AccessTools.Method(apiType, "SubscribeGenPatches"), allowPrefix);
        _subscribeGenPatchesMethod = AccessTools.Method(apiType, "SubscribeGenPatches");

        _unsubscribeGenPatchesMethod = AccessTools.Method(apiType, "UnsubscribeGenPatchesFast")
            ?? AccessTools.Method(apiType, "UnsubscribeGenPatches");

        var windowType = AccessTools.TypeByName("MapPreview.MapPreviewWindow");
        _onWorldTileSelectedMethod = windowType != null ? AccessTools.Method(windowType, "OnWorldTileSelected") : null;
        _mapPreviewWindowInstanceProperty = windowType != null ? AccessTools.Property(windowType, "Instance") : null;

        var worldInterfaceType = AccessTools.TypeByName("MapPreview.WorldInterfaceManager");
        if (worldInterfaceType == null)
        {
            Log.Error("MPCompat :: Map Preview compatibility failed: WorldInterfaceManager type not found.");
            return;
        }

        _updateWhileWorldShownMethod = AccessTools.Method(worldInterfaceType, "UpdateWhileWorldShown");

        MpCompat.harmony.Patch(
            AccessTools.Method(worldInterfaceType, "ShouldPreviewForTile"),
            prefix: new HarmonyMethod(typeof(MapPreview), nameof(ShouldPreviewForTile)));

        MpCompat.harmony.Patch(
            AccessTools.Method(typeof(TickManager), nameof(TickManager.TickManagerUpdate)),
            prefix: new HarmonyMethod(typeof(MapPreview), nameof(TrackColonyTimeTransition)));

        _mapAsyncTimeMethod = AccessTools.Method(AccessTools.TypeByName("Multiplayer.Client.Extensions"), "AsyncTime");
        _asyncTimePausedProperty = AccessTools.Property(
            AccessTools.TypeByName("Multiplayer.Client.AsyncTimeComp"),
            "Paused");

        RegisterSeedRerollSync();
    }

    private static void RegisterSeedRerollSync()
    {
        var seedRerollType = AccessTools.TypeByName("MapPreview.SeedRerollData");
        if (seedRerollType == null)
        {
            Log.Error("MPCompat :: Map Preview compatibility failed: SeedRerollData type not found.");
            return;
        }

        _seedRerollGetForMethod = AccessTools.Method(seedRerollType, "GetFor", [typeof(World)]);

        var commitMethod = AccessTools.Method(seedRerollType, "Commit", [typeof(int), typeof(int)]);
        var resetMethod = AccessTools.Method(seedRerollType, "Reset", [typeof(int)]);

        if (commitMethod == null || resetMethod == null)
        {
            Log.Error("MPCompat :: Map Preview compatibility failed: SeedRerollData Commit/Reset not found.");
            return;
        }

        MP.RegisterSyncMethod(commitMethod).SetContext(SyncContext.WorldSelected);
        MP.RegisterSyncMethod(resetMethod).SetContext(SyncContext.WorldSelected);

        var blockDuringColonyTime = new HarmonyMethod(typeof(MapPreview), nameof(AllowSeedRerollMutation));
        MpCompat.harmony.Patch(commitMethod, prefix: blockDuringColonyTime);
        MpCompat.harmony.Patch(resetMethod, prefix: blockDuringColonyTime);

        MpCompat.harmony.Patch(
            AccessTools.Method(typeof(WorldComponentUtility), nameof(WorldComponentUtility.FinalizeInit)),
            postfix: new HarmonyMethod(typeof(MapPreview), nameof(EnsureSeedRerollData)));
    }

    private static void Patch(string methodName, MethodBase method, HarmonyMethod prefix)
    {
        if (method == null)
        {
            Log.Error($"MPCompat :: Map Preview compatibility failed: {methodName} not found.");
            return;
        }

        MpCompat.harmony.Patch(method, prefix: prefix);
    }

    private static void EnsureSeedRerollData()
    {
        if (Find.World == null || _seedRerollGetForMethod == null)
        {
            return;
        }

        _seedRerollGetForMethod.Invoke(null, [Find.World]);
    }

    // User-facing Commit/Reset notify the world and must not run while colony async time is active.
    private static bool AllowSeedRerollMutation()
    {
        if (!MP.IsInMultiplayer || MP.IsExecutingSyncCommand || !IsColonyTimeRunning())
        {
            return true;
        }

        return false;
    }

    // tickingMap is only set for the duration of a single map tick, so background preview
    // generation would slip through that check while colony async time is still running.
    private static bool AllowPreviewGeneration() => !MP.IsInMultiplayer || !IsColonyTimeRunning();

    private static bool ShouldPreviewForTile(ref bool __result)
    {
        if (!MP.IsInMultiplayer || !IsColonyTimeRunning())
        {
            return true;
        }

        __result = false;
        return false;
    }

    private static void TrackColonyTimeTransition()
    {
        if (!MP.IsInMultiplayer)
        {
            _genPatchesSubscribed = null;
            return;
        }

        // Derived only from colony time, which every client agrees on. It must never depend on anything
        // client-local: Map Preview's generation patches intercept Region.get_Map and District.get_Map,
        // which sit under reachability and therefore under job selection, so a client that has them
        // attached while another does not can reach a different decision for the same pawn on the same
        // tick. That is a desync, and it was reachable simply by two players looking at different screens.
        var shouldSubscribe = !IsColonyTimeRunning();
        if (_genPatchesSubscribed == shouldSubscribe)
        {
            return;
        }

        _genPatchesSubscribed = shouldSubscribe;

        if (shouldSubscribe)
        {
            LongEventHandler.ExecuteWhenFinished(TryRefreshMapPreview);
        }
        else
        {
            StopPreviewWork();
        }
    }

    private static void TryRefreshMapPreview()
    {
        if (!MP.IsInMultiplayer || IsColonyTimeRunning())
        {
            return;
        }

        // Attached on every client, whether or not this one is looking at the planet. Keeping the patch
        // set identical everywhere is the point; gating this on WorldSelected is what let two clients
        // simulate through different intercepts.
        Invoke(_subscribeGenPatchesMethod, null);

        // Refreshing the window, by contrast, is pure presentation and stays local -- there is nothing to
        // redraw for a player who is not looking at the planet.
        if (!WorldRendererUtility.WorldSelected)
        {
            return;
        }

        if (_updateWhileWorldShownMethod != null)
        {
            if (_updateWhileWorldShownMethod.IsStatic)
            {
                Invoke(_updateWhileWorldShownMethod, null, Find.WorldSelector);
            }
            else if (GetWorldInterfaceManager() is { } manager)
            {
                Invoke(_updateWhileWorldShownMethod, manager, Find.WorldSelector);
            }
        }
        else if (_mapPreviewWindowInstanceProperty?.GetValue(null) is { } window)
        {
            Invoke(_onWorldTileSelectedMethod, window);
        }
    }

    private static void StopPreviewWork()
    {
        Invoke(_clearQueueMethod, GetGeneratorInstance());
        Invoke(_unsubscribeGenPatchesMethod, null);
    }

    private static bool IsColonyTimeRunning()
    {
        if (!MP.IsInMultiplayer)
        {
            return false;
        }

        // Fail closed: if async-time introspection is unavailable, keep previews disabled.
        if (_mapAsyncTimeMethod == null || _asyncTimePausedProperty == null)
        {
            return true;
        }

        foreach (var map in Find.Maps)
        {
            if (_mapAsyncTimeMethod.Invoke(null, [map]) is not { } asyncTime)
            {
                continue;
            }

            if (_asyncTimePausedProperty.GetValue(asyncTime) is bool paused && !paused)
            {
                return true;
            }
        }

        return false;
    }

    private static object GetWorldInterfaceManager()
    {
        var modType = AccessTools.TypeByName("MapPreview.MapPreviewMod");
        if (modType == null)
        {
            return null;
        }

        var active = AccessTools.Property(modType, "Active")?.GetValue(null)
            ?? AccessTools.Field(modType, "active")?.GetValue(null);
        if (active == null)
        {
            return null;
        }

        foreach (var name in new[] { "WorldInterface", "worldInterface", "WorldInterfaceManager" })
        {
            var prop = AccessTools.Property(active.GetType(), name);
            if (prop != null)
            {
                return prop.GetValue(active);
            }

            var field = AccessTools.Field(active.GetType(), name);
            if (field != null)
            {
                return field.GetValue(active);
            }
        }

        return active;
    }

    private static void Invoke(MethodInfo method, object instance, params object[] args)
    {
        if (method == null)
        {
            return;
        }

        var target = method.IsStatic ? null : instance;
        if (!method.IsStatic && target == null)
        {
            return;
        }

        if (args == null || args.Length == 0)
        {
            args = method.GetParameters().Length == 0 ? null : GetDefaultArgs(method);
        }

        method.Invoke(target, args);
    }

    private static object[] GetDefaultArgs(MethodInfo method)
    {
        var parameters = method.GetParameters();
        var args = new object[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            args[i] = parameters[i].ParameterType.IsValueType ? Activator.CreateInstance(parameters[i].ParameterType) : null;
        }

        return args;
    }

    private static object GetGeneratorInstance()
    {
        var type = AccessTools.TypeByName("MapPreview.MapPreviewGenerator");
        if (type == null)
        {
            return null;
        }

        foreach (var name in new[] { "Instance", "instance", "_instance" })
        {
            var prop = AccessTools.Property(type, name);
            if (prop != null)
            {
                return prop.GetValue(null);
            }

            var field = AccessTools.Field(type, name);
            if (field != null)
            {
                return field.GetValue(null);
            }
        }

        return null;
    }
}