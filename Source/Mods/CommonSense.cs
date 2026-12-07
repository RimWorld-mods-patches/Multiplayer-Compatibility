using System;
using System.Linq;
using HarmonyLib;
using Multiplayer.API;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Common Sense by avil</summary>
    /// <see href="https://github.com/catgirlfighter/RimWorld_CommonSense"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=1561769193"/>
    [MpCompatFor("avilmask.CommonSense")]
    internal class CommonSense
    {
        private delegate ThingComp GetChecker(Thing thing, bool initShouldUnload, bool initWasInInventory);

        private static ISyncField shouldUnloadSyncField;
        private static GetChecker getCompUnlockerCheckerMethod;
        private static Type rpgStyleInventoryTabType;
        private static AccessTools.FieldRef<ThingComp, bool> _wasInInventoryField;
        private static AccessTools.FieldRef<ThingComp, bool> _shouldUnloadField;
        private static Type _checkerType;

        public CommonSense(ModContentPack mod)
        {
            var type = AccessTools.TypeByName("CommonSense.CompUnloadChecker");
            // We need to make a sync worker for this Comp, as it is initialized dynamically and might not exists at the time
            MP.RegisterSyncWorker<ThingComp>(SyncComp, type);
            shouldUnloadSyncField = MP.RegisterSyncField(AccessTools.Field(type, "ShouldUnload"));
            // The GetChecker method either gets an existing, or creates a new comp
            getCompUnlockerCheckerMethod = AccessTools.MethodDelegate<GetChecker>(AccessTools.Method(type, "GetChecker"));
            _wasInInventoryField = AccessTools.FieldRefAccess<ThingComp, bool>(AccessTools.Field(type, "WasInInventory"));
            _shouldUnloadField = AccessTools.FieldRefAccess<ThingComp, bool>(AccessTools.Field(type, "ShouldUnload"));
            _checkerType = type;
            // Common Sense creates the comp and marks it while the gear tab draws, which would change only the game of
            // the player looking at it. In the interface it now gets a detached comp instead; a synced change resolves
            // it to the real one on every peer through SyncComp.
            MpCompat.harmony.Patch(AccessTools.Method(type, "GetChecker"),
                prefix: new HarmonyMethod(typeof(CommonSense), nameof(GetCheckerInInterfacePrefix)));

            // RNG Patch. The 1.7 build moved its patches to CommonSense.Patches, and its wander postfix no longer uses
            // Unity's random number generator.
            if (AccessTools.TypeByName("CommonSense.JobGiver_Wander_TryGiveJob_CommonSensePatch") != null)
            {
                PatchingUtilities.PatchUnityRand("CommonSense.JobGiver_Wander_TryGiveJob_CommonSensePatch:Postfix", false);
            }

            // Gizmo patch
            MpCompat.RegisterLambdaMethod("CommonSense.DoCleanComp", "CompGetGizmosExtra", 1);

            // RPG Style Inventory patch sync (popup menu)
            rpgStyleInventoryTabType = AccessTools.TypeByName("Sandy_Detailed_RPG_Inventory.Sandy_Detailed_RPG_GearTab");
            // If the type doesn't exist (no RPG style inventory active), skip syncing and patching the relevant parts
            if (rpgStyleInventoryTabType != null)
            {
                type = AccessTools.TypeByName("CommonSense.Patches.RPGStyleInventory_PopupMenu_CommonSensePatch")
                    ?? AccessTools.TypeByName("CommonSense.RPGStyleInventory_PopupMenu_CommonSensePatch");
                var method = MpMethodUtil.GetLambda(type, "Postfix");
                // Cancel unload, which may drop the thing through the tab - skip the `object __instance` field, as we can't exactly sync it (without sync transformers, which aren't in API yet)
                MP.RegisterSyncDelegate(type, method.DeclaringType!.Name, method.Name, new[] { "pawn", "thing", "c" })
                    .SetContext(SyncContext.MapSelected);
                // Can't really sync fields of type `object`, so init it before we run the method
                MpCompat.harmony.Patch(method, prefix: new HarmonyMethod(typeof(CommonSense), nameof(RpgStyleCompatPrefix)));
                // Unload - only sync the CompUnloadCheker field, this method doesn't use anything else
                MpCompat.RegisterLambdaDelegate(type, "Postfix", new[] { "c" }, 1);
            }

            LongEventHandler.ExecuteWhenFinished(LatePatch);
        }

        private static void LatePatch()
        {
            // Watch unload bool changes
            MpCompat.harmony.Patch(AccessTools.Method("CommonSense.Utility:DrawThingRow"),
                prefix: new HarmonyMethod(typeof(CommonSense), nameof(CommonSensePatchPrefix)),
                postfix: new HarmonyMethod(typeof(CommonSense), nameof(CommonSensePatchPostfix)));
        }

        private static void CommonSensePatchPrefix(Thing thing, ref bool __state)
        {
            if (!MP.IsInMultiplayer)
                return;

            var comp = getCompUnlockerCheckerMethod(thing, false, false);
            if (comp == null)
                return;

            __state = true;
            MP.WatchBegin();
            shouldUnloadSyncField.Watch(comp);
        }

        private static void CommonSensePatchPostfix(bool __state)
        {
            if (__state)
                MP.WatchEnd();
        }

        private static void RpgStyleCompatPrefix(ref object _____instance)
        {
            // Yes, it should have 5 `_` symbols. The field has 2 in name, and we need to add 3 to access it through harmony argument
            // The __instance field used by the mod 
            if (MP.IsInMultiplayer)
                _____instance ??= Activator.CreateInstance(rpgStyleInventoryTabType);
        }

        private static bool GetCheckerInInterfacePrefix(Thing thing, bool InitShouldUnload, bool InitWasInInventory, ref object __result)
        {
            // Only while a player looks at the game: loading a save also calls it, and must create the real comp.
            if (!MP.IsInMultiplayer || !MP.InInterface || Scribe.mode != LoadSaveMode.Inactive
                || Current.ProgramState != ProgramState.Playing || thing is not ThingWithComps { AllComps: not null } withComps)
            {
                return true;
            }

            var existing = withComps.AllComps.FirstOrDefault(c => c.GetType() == _checkerType);
            if (existing == null)
            {
                existing = (ThingComp)Activator.CreateInstance(_checkerType);
                existing.parent = withComps;
                _shouldUnloadField(existing) = InitShouldUnload;
                _wasInInventoryField(existing) = InitWasInInventory;
            }

            __result = existing;
            return false;
        }

        private static void SyncComp(SyncWorker sync, ref ThingComp thing)
        {
            // The comp may be created only on the peer that opened a menu, which marks it as having been in the
            // inventory; the other peers create it with the same mark.
            if (sync.isWriting)
            {
                sync.Write<Thing>(thing.parent);
                sync.Write(_wasInInventoryField(thing));
            }
            else
            {
                // Get existing or create a new comp
                var parent = sync.Read<Thing>();
                thing = getCompUnlockerCheckerMethod(parent, false, sync.Read<bool>());
            }
        }
    }
}