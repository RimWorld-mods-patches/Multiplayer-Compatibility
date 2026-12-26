using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Multiplayer.Compat
{
    /// <summary>Allow Tool by UnlimitedHugs</summary>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=761421485"/>
    /// <see href="https://github.com/UnlimitedHugs/RimworldAllowTool"/>
    [MpCompatFor("UnlimitedHugs.AllowTool")]
    public class AllowTool
    {
        #region Fields

        // Drafted hunt
        private static FastInvokeHandler partyHuntWorldSettingsGetter;

        // Right-click designator options
        private static FastInvokeHandler activationResultMessageGetter;
        private static FastInvokeHandler activationResultMessageTypeGetter;

        // WorkGiver_FinishOff
        private static FastInvokeHandler createWorkGiverInstance;
        private static AccessTools.FieldRef<object, Job> innerClassJobField;
        private static AccessTools.FieldRef<object, WorkGiver_Scanner> innerClassWorkGiverField;
        private static AccessTools.FieldRef<object, object> innerClassParentField;
        private static Type innerParentType;
        private static AccessTools.FieldRef<object, Pawn> parentInnerClassPawnField;
        private static AccessTools.FieldRef<object, Thing> parentInnerClassTargetField;

        // Designator_SelectSimilar
        private static Type selectSimilarType;

        // Designator_HaulUrgently
        private static Type _haulUrgentlyType;

        // HaulUrgentlyCacheHandler
        private static object _interfaceUrgentCache;
        private static FastInvokeHandler _urgentHaulablesGetter;
        private static FastInvokeHandler _clearUrgentCacheForMap;
        private static FastInvokeHandler _clearUrgentCacheForAllMaps;
        private static bool _urgentCacheUsesTicks;

        // Override for shift/control key press and visible map rect
        private static bool? shiftHeldState = null;
        private static bool? controlHeldState = null;
        private static CellRect? visibleMapRectState = null;

        #endregion

        #region Main patch

        public AllowTool(ModContentPack mod)
        {
            #region Gizmos

            {
                // Drafted hunt
                var getter = AccessTools.PropertyGetter("AllowTool.Command_PartyHunt:WorldSettings");
                partyHuntWorldSettingsGetter = MethodInvoker.GetHandler(getter);

                var type = AccessTools.TypeByName("AllowTool.Settings.PartyHuntSettings");
                MP.RegisterSyncMethod(type, "AutoFinishOff");
                MP.RegisterSyncMethod(type, "HuntDesignatedOnly");
                MP.RegisterSyncMethod(type, "UnforbidDrops");
                MP.RegisterSyncMethod(type, "TogglePawnPartyHunting");
                MP.RegisterSyncWorker<object>(SyncDraftedHuntSettings, type);
            }

            #endregion

            #region Right-click designator options

            {
                var type = AccessTools.TypeByName("AllowTool.Context.BaseContextMenuEntry");
                // All of them either handle client-only interactions, or use camera position (which would break) but are synced indirectly through CompForbiddable.
                var excludedTypes = new[]
                {
                    AccessTools.TypeByName("AllowTool.Context.MenuEntry_SelectSimilarAll"),
                    AccessTools.TypeByName("AllowTool.Context.MenuEntry_SelectSimilarHome"),
                    AccessTools.TypeByName("AllowTool.Context.MenuEntry_SelectSimilarVisible"),
                };

                foreach (var subtype in type.AllSubclasses().Concat(type).Except(excludedTypes))
                {
                    // Alternatively we could sync ActivateAndHandleResult in the parent type.
                    // This would require us using `dontSync` field in MP, which I'm trying to
                    // avoid wherever possible.
                    var method = AccessTools.DeclaredMethod(subtype, "Activate");
                    if (method != null)
                    {
                        MP.RegisterSyncMethod(method)
                            .SetContext(SyncContext.MapSelected) // Some of the types will require selected thing on map
                            .SetPostInvoke(ClearTemporaryState);
                        MpCompat.harmony.Patch(method, postfix: new HarmonyMethod(typeof(AllowTool), nameof(ShowActivationResultSelf)));
                    }
                }

                // None of them have any constructor arguments, and none of them story any relevant code - we only care for the code they call.
                // We also sync the state of shift/control keys held at the time of syncing, as those are used by some of those methods.
                MP.RegisterSyncWorker<object>(ShiftControlStateOnlySyncWorker, type, true, true);

                // Special cases - require the current visible camera position to work properly
                var usesCameraTypes = new[]
                {
                    AccessTools.TypeByName("AllowTool.Context.MenuEntry_AllowVisible"),
                    AccessTools.TypeByName("AllowTool.Context.MenuEntry_ForbidVisible"),
                    AccessTools.TypeByName("AllowTool.Context.MenuEntry_HaulUrgentVisible"),
                };
                foreach (var usesCameraType in usesCameraTypes)
                    MP.RegisterSyncWorker<object>(ShiftControlCameraStateOnlySyncWorker, usesCameraType, shouldConstruct: true);

                // Since we're syncing Activate instead of ActivateAndHandleResult, we need to manually display success/failure message
                type = AccessTools.TypeByName("AllowTool.Context.ActivationResult");
                activationResultMessageGetter = MethodInvoker.GetHandler(AccessTools.DeclaredPropertyGetter(type, "Message"));
                activationResultMessageTypeGetter = MethodInvoker.GetHandler(AccessTools.DeclaredPropertyGetter(type, "MessageType"));
            }

            #endregion

            #region Designators

            {
                // AllowAll doesn't use the normal designator methods, sync the method directly.
                // Not necessary, but we're syncing the AllowAllTheThings as otherwise we'll end up with a spam of synced commands for CompForbiddable
                var type = AccessTools.TypeByName("AllowTool.Designator_AllowAll");
                MP.RegisterSyncMethod(AccessTools.Method(type, "AllowAllTheThings")).SetPostInvoke(ClearTemporaryState);
                MP.RegisterSyncWorker<object>(ShiftControlStateOnlySyncWorker, type, shouldConstruct: true);

                // Remove syncing from select similar designator (breaks the designator otherwise)
                selectSimilarType = AccessTools.TypeByName("AllowTool.Designator_SelectSimilar");

                // Patch MP to not sync select similar designator
                type = AccessTools.TypeByName("Multiplayer.Client.DesignatorPatches");
                var methods = new[] { "DesignateSingleCell", "DesignateMultiCell", "DesignateThing" };

                foreach (var method in methods)
                    MpCompat.harmony.Patch(AccessTools.DeclaredMethod(type, method),
                        prefix: new HarmonyMethod(typeof(AllowTool), nameof(StopDesignatorSyncing)));

                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Designator), nameof(Designator.Finalize)),
                    prefix: new HarmonyMethod(typeof(AllowTool), nameof(PostDesignatorFinalize)));

                // These two check shift/control again when the order runs, so the order has to carry the state of the keys.
                foreach (var name in new[] { "AllowTool.Designator_FinishOff", "AllowTool.Designator_HarvestFullyGrown" })
                {
                    MP.RegisterSyncWorker<object>(ShiftControlStateOnlySyncWorker, AccessTools.TypeByName(name), shouldConstruct: true);
                }

                // MP has no post-invoke for designators.
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod("Multiplayer.Client.AsyncTimeComp:HandleDesignator"),
                    finalizer: new HarmonyMethod(typeof(AllowTool), nameof(ResetTemporaryState)));

                // With shift held, hauling urgently makes the colonists look for a new job. MP sends an order for each thing in
                // the dragged area, so the job check is a command of its own, sent once after them.
                _haulUrgentlyType = AccessTools.TypeByName("AllowTool.Designator_HaulUrgently");
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod(_haulUrgentlyType, "FinalizeDesignationSucceeded"),
                    prefix: new HarmonyMethod(typeof(AllowTool), nameof(PreHaulUrgentlySucceeded)),
                    finalizer: new HarmonyMethod(typeof(AllowTool), nameof(PostHaulUrgentlySucceeded)));
                MP.RegisterSyncMethod(typeof(AllowTool), nameof(CheckForJobOverrides));
            }

            #endregion

            #region Cache

            // Recache haul urgently deterministically (currently uses Time.unscaledTime)
            {
                var type = AccessTools.TypeByName("AllowTool.HaulUrgentlyCacheHandler");
                MpCompat.harmony.Patch(AccessTools.Method(type, "RecacheIfNeeded"),
                    prefix: new HarmonyMethod(typeof(AllowTool), nameof(DeterministicallyHandleReCaching)));

                // Colonists choose jobs from the lists of the mod's own handler, so the interface gets a second handler.
                _interfaceUrgentCache = Activator.CreateInstance(type);
                var haulablesGetter = AccessTools.DeclaredMethod(type, "GetDesignatedAndHaulableThingsForMap");
                _urgentHaulablesGetter = MethodInvoker.GetHandler(haulablesGetter);
                MpCompat.harmony.Patch(haulablesGetter,
                    prefix: new HarmonyMethod(typeof(AllowTool), nameof(UseInterfaceUrgentCache)));
                var clearForMap = AccessTools.DeclaredMethod(type, "ClearCacheForMap");
                _clearUrgentCacheForMap = MethodInvoker.GetHandler(clearForMap);
                MpCompat.harmony.Patch(clearForMap,
                    postfix: new HarmonyMethod(typeof(AllowTool), nameof(PostClearUrgentCacheForMap)));
                var clearForAllMaps = AccessTools.DeclaredMethod(type, "ClearCacheForAllMaps");
                _clearUrgentCacheForAllMaps = MethodInvoker.GetHandler(clearForAllMaps);
                MpCompat.harmony.Patch(clearForAllMaps,
                    postfix: new HarmonyMethod(typeof(AllowTool), nameof(PostClearUrgentCacheForAllMaps)));

                type = AccessTools.Inner(type, "ThingsCacheEntry");
                MpCompat.harmony.Patch(AccessTools.Method(type, "IsValid"),
                    prefix: new HarmonyMethod(typeof(AllowTool), nameof(ScaleReCachingTimerToTickSpeed)));
            }

            #endregion

            #region Float menu option

            // Finish off from right-click.
            // Right now, syncing fails as syncing the job as IExposable fails to sync the verb to use.
            // I tried a couple of approaches  (like replicating their code here), and ended up just syncing the inner classes.
            {
                var type = AccessTools.TypeByName("AllowTool.WorkGiver_FinishOff");
                createWorkGiverInstance = MethodInvoker.GetHandler(AccessTools.Method(type, "CreateInstance"));

                var method = MpMethodUtil.GetLambda(type, "InjectThingFloatOptionIfNeeded", lambdaOrdinal: 0);
                type = method.DeclaringType;
                innerClassJobField = AccessTools.FieldRefAccess<Job>(type, "job");
                innerClassWorkGiverField = AccessTools.FieldRefAccess<WorkGiver_Scanner>(type, "giver");
                // Older compilers capture the pawn and target in a parent closure; newer ones (the 1.7 builds) put
                // every captured variable in the lambda's own closure.
                var parentField = AccessTools.GetDeclaredFields(type).FirstOrDefault(t => t.FieldType.Name.StartsWith("<>c__DisplayClass"));
                if (parentField != null)
                    innerClassParentField = AccessTools.FieldRefAccess<object, object>(parentField);

                MP.RegisterSyncMethod(method).SetContext(SyncContext.QueueOrder_Down);
                MP.RegisterSyncWorker<object>(SyncFinishOffInnerClass, type, shouldConstruct: true);

                innerParentType = parentField?.FieldType ?? type;
                parentInnerClassPawnField = AccessTools.FieldRefAccess<Pawn>(innerParentType, "selPawn");
                parentInnerClassTargetField = AccessTools.FieldRefAccess<Thing>(innerParentType, "target");
            }

            #endregion

            #region Temporary state overrides

            // Override current state returned from HugsLib and AllowTool methods
            {
                var type = AccessTools.TypeByName("HugsLib.Utils.HugsLibUtility");
                MpCompat.harmony.Patch(AccessTools.PropertyGetter(type, "ShiftIsHeld"),
                    prefix: new HarmonyMethod(typeof(AllowTool), nameof(ReplaceShiftHeld)));
                MpCompat.harmony.Patch(AccessTools.PropertyGetter(type, "ControlIsHeld"),
                    prefix: new HarmonyMethod(typeof(AllowTool), nameof(ReplaceControlHeld)));

                MpCompat.harmony.Patch(AccessTools.Method("AllowTool.AllowToolUtility:GetVisibleMapRect"),
                    prefix: new HarmonyMethod(typeof(AllowTool), nameof(ReplaceCurrentMapRect)));
            }

            #endregion

            #region Fogged error fix

            {
                MpCompat.harmony.Patch(AccessTools.DeclaredMethod("AllowTool.Designator_HaulUrgently:ThingIsRelevant"),
                    prefix: new HarmonyMethod(typeof(AllowTool), nameof(PreThingIsRelevant)));
            }

            #endregion

            LongEventHandler.ExecuteWhenFinished(LatePatch);
        }

        private static void LatePatch()
        {
            // Strip mine
            MP.RegisterSyncMethod(AccessTools.Method("AllowTool.Designator_StripMine:DesignateCells"));

            // The "no storage" alert looks for things from FixedUpdate, which can also run while MP is not in the interface,
            // such as during a long event. So its tracker always reads the interface's handler, whoever calls it.
            var controller = AccessTools.PropertyGetter("AllowTool.AllowToolController:Instance").Invoke(null, []);
            var handler = AccessTools.PropertyGetter(controller.GetType(), "HaulUrgentlyCache").Invoke(controller, []);
            var tracker = AccessTools.DeclaredField(handler.GetType(), "noStorageTracker").GetValue(handler);
            AccessTools.DeclaredField(tracker.GetType(), "cacheHandler").SetValue(tracker, _interfaceUrgentCache);
        }

        #endregion

        #region Designator

        // By syncing the Activate method, we'll be returning the default (null) value. The base method will be
        // unable to show success/failure message because of that. We're displaying it for the person who used it.
        private static void ShowActivationResultSelf(object __result)
        {
            // It could be one big if statement, but I feel it's more readable this way.
            if (!MP.IsInMultiplayer || !MP.IsExecutingSyncCommandIssuedBySelf || __result == null)
                return;
            if (activationResultMessageGetter(__result) is not string message)
                return;
            if (activationResultMessageTypeGetter(__result) is not MessageTypeDef messageType)
                return;

            // We can't call ActivationResult.ShowMessage(), as it has historical: true
            // which causes issues due to the message getting a global ID (and we're calling it locally).
            Messages.Message(message, messageType, false);
        }

        private static bool StopDesignatorSyncing([HarmonyArgument("__instance")] Designator instance, ref bool __result)
        {
            if (MP.IsInMultiplayer && !selectSimilarType.IsInstanceOfType(instance))
                return true;

            __result = true;
            return false;
        }

        private static void PostDesignatorFinalize(Designator __instance, bool somethingSucceeded)
        {
            // Only continue our method if the original was cancelled by MP.
            if (!MP.IsInMultiplayer || MP.IsExecutingSyncCommand || !somethingSucceeded)
                return;

            // In MP outside of synced commands we cancel the `Finalize` call, which means we also cancel `FinalizeDesignationSucceeded`.
            // This means that selecting the "select similar" designator fails, as it's selected from its reverse designator.
            if (selectSimilarType.IsInstanceOfType(__instance))
            {
                __instance.FinalizeDesignationSucceeded();
            }
            else if (_haulUrgentlyType.IsInstanceOfType(__instance))
            {
                SendJobOverridesIfShiftHeld();
            }
        }

        // Runs with shift reported as released, so the mod only plays its sound. A drag calls this from the interface, and
        // each order calls it as a command.
        private static void PreHaulUrgentlySucceeded(out bool? __state)
        {
            __state = shiftHeldState;
            if (!MP.IsInMultiplayer)
            {
                return;
            }

            if (MP.InInterface)
            {
                SendJobOverridesIfShiftHeld();
            }

            shiftHeldState = false;
        }

        private static void PostHaulUrgentlySucceeded(bool? __state)
        {
            shiftHeldState = __state;
        }

        private static void SendJobOverridesIfShiftHeld()
        {
            if (IsShiftHeld())
            {
                CheckForJobOverrides(Find.CurrentMap);
            }
        }

        private static void CheckForJobOverrides(Map map)
        {
            // A copy, as looking for a job can refill the list.
            foreach (var pawn in map.mapPawns.FreeColonistsSpawned.ToList())
            {
                pawn.jobs.CheckForJobOverride();
            }
        }

        #endregion

        #region Temporary state overrides

        private static void ClearTemporaryState(object instance, object[] args)
        {
            ResetTemporaryState();
        }

        private static void ResetTemporaryState()
        {
            shiftHeldState = null;
            controlHeldState = null;
            visibleMapRectState = null;
        }

        // Some designators use the current state of shift/control key, so we need to sync those as well
        private static bool ReplaceShiftHeld(ref bool __result)
        {
            if (shiftHeldState == null)
                return true;

            __result = shiftHeldState.Value;
            return false;
        }

        private static bool ReplaceControlHeld(ref bool __result)
        {
            if (controlHeldState == null)
                return true;

            __result = controlHeldState.Value;
            return false;
        }

        private static bool ReplaceCurrentMapRect(ref CellRect __result)
        {
            if (visibleMapRectState == null)
                return true;

            __result = visibleMapRectState.Value;
            return false;
        }

        #endregion

        #region Cache

        private static void DeterministicallyHandleReCaching(object __instance, ref float currentTime)
        {
            // The interface's handler keeps the mod's own real time.
            _urgentCacheUsesTicks = MP.IsInMultiplayer && (__instance != _interfaceUrgentCache);
            if (_urgentCacheUsesTicks)
            {
                currentTime = Find.TickManager.TicksGame;
            }
        }

        // Nothing in the mod asks for this list from the interface, but another mod can.
        private static bool UseInterfaceUrgentCache(object __instance, Map map, float currentTime, ref IReadOnlyList<Thing> __result)
        {
            if (!MP.IsInMultiplayer || !MP.InInterface || (__instance == _interfaceUrgentCache))
            {
                return true;
            }

            __result = (IReadOnlyList<Thing>)_urgentHaulablesGetter(_interfaceUrgentCache, map, currentTime);
            return false;
        }

        private static void PostClearUrgentCacheForMap(object __instance, Map map)
        {
            if (__instance != _interfaceUrgentCache)
            {
                _clearUrgentCacheForMap(_interfaceUrgentCache, map);
            }
        }

        private static void PostClearUrgentCacheForAllMaps(object __instance)
        {
            if (__instance != _interfaceUrgentCache)
            {
                _clearUrgentCacheForAllMaps(_interfaceUrgentCache);
            }
        }

        // Called from RecacheIfNeeded only, after DeterministicallyHandleReCaching.
        private static bool ScaleReCachingTimerToTickSpeed(float currentTime, float ___createdTime, ref bool __result)
        {
            if (!_urgentCacheUsesTicks)
            {
                return true;
            }

            var mult = Find.TickManager.TickRateMultiplier;
            if (mult <= 0.15f)
                mult = 0.15f;
            // The original method re-caches once a second. We check every 60 ticks multiplied by tick rate multiplier, so it will end up roughly every second no matter the game speed.
            // Also handle the situation of the game being paused by assuming the multiplier is 0.15 (small value to potentially force re-cache)
            __result = ___createdTime > 0 && currentTime < ___createdTime + (60 * mult);
            return false;
        }

        #endregion

        #region Sync Workers

        private static void SyncDraftedHuntSettings(SyncWorker sync, ref object settings)
        {
            if (!sync.isWriting)
                settings = partyHuntWorldSettingsGetter(null);
        }

        private static void ShiftControlStateOnlySyncWorker(SyncWorker sync, ref object _)
            => SyncShiftControlState(sync);

        private static void ShiftControlCameraStateOnlySyncWorker(SyncWorker sync, ref object _)
        {
            SyncShiftControlState(sync);
            SyncCameraState(sync);
        }

        private static void SyncShiftControlState(SyncWorker sync)
        {
            if (sync.isWriting)
            {
                sync.Write(IsShiftHeld());
                sync.Write(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) || Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand));
            }
            else
            {
                shiftHeldState = sync.Read<bool>();
                controlHeldState = sync.Read<bool>();
            }
        }

        private static bool IsShiftHeld()
        {
            return Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        }

        private static void SyncCameraState(SyncWorker sync)
        {
            // We should probably add a CellRect sync worker to MP.
            // The mod is using its own method for getting visible map rect instead of CameraDriver.CurrentViewRect, which is a bit pointless.
            if (sync.isWriting)
            {
                var rect = Find.CameraDriver.CurrentViewRect;

                sync.Write(rect.minX);
                sync.Write(rect.maxX);
                sync.Write(rect.minZ);
                sync.Write(rect.maxZ);
            }
            else
            {
                visibleMapRectState = new CellRect
                {
                    minX = sync.Read<int>(),
                    maxX = sync.Read<int>(),
                    minZ = sync.Read<int>(),
                    maxZ = sync.Read<int>(),
                };
            }
        }

        private static void SyncFinishOffInnerClass(SyncWorker sync, ref object obj)
        {
            if (sync.isWriting)
            {
                var parent = innerClassParentField == null ? obj : innerClassParentField(obj);
                sync.Write(parentInnerClassPawnField(parent));
                sync.Write(parentInnerClassTargetField(parent));
            }
            else
            {
                try
                {
                    // Required to allow finishing off friendly pawns.
                    // In most cases will be meaningless and only used when someone actually holds shift to designate friendly.
                    // We just assume it's always held, as otherwise the method wouldn't get synced in the first place for friendlies anyway.
                    shiftHeldState = true;

                    var parent = innerClassParentField == null ? obj : Activator.CreateInstance(innerParentType);

                    var pawn = sync.Read<Pawn>();
                    var target = sync.Read<Thing>();
                    parentInnerClassPawnField(parent) = pawn;
                    parentInnerClassTargetField(parent) = target;

                    if (innerClassParentField != null)
                        innerClassParentField(obj) = parent;

                    var workGiver = (WorkGiver_Scanner)createWorkGiverInstance(null);
                    innerClassWorkGiverField(obj) = workGiver;
                    innerClassJobField(obj) = workGiver.JobOnThing(pawn, target, true);
                }
                finally
                {
                    shiftHeldState = null;
                }
            }
        }

        #endregion

        #region Fogged error fix

        private static bool PreThingIsRelevant(Thing thing, ref bool __result)
        {
            // Do it even if not in MP, as the issue affect SP as well
            if (thing.Map != null)
                return true;

            __result = false;
            return false;
        }

        #endregion
    }
}