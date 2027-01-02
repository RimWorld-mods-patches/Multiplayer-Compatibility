using HarmonyLib;
using Multiplayer.API;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Deep Storage by LWM</summary>
    /// <see href="https://github.com/lilwhitemouse/RimWorld-LWM.DeepStorage"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=1617282896"/>
    [MpCompatFor("LWM.DeepStorage")]
    class DeepStorage
    {
        public DeepStorage(ModContentPack mod)
        {
            MP.RegisterSyncMethod(AccessTools.TypeByName("LWM.DeepStorage.ITab_DeepStorage_Inventory"), "EjectTarget").CancelIfAnyArgNull();
            DeepStorageSettings.Share(mod);

            // The 1.7 continuation stores blueprint comps on the map, outside the parent's AllComps.
            // Resolve them through the same lookup as the settings dialog on each peer.
            var type = AccessTools.TypeByName("LWM.DeepStorage.CompDeepStorage");
            var utility = AccessTools.TypeByName("LWM.DeepStorage.DSStorageGroupUtility");
            if (utility == null) return;
            var lookup = AccessTools.Method(utility, "GetOrTryMakeCompFrom");
            var target = Serializer.New((ThingComp comp) => comp.parent,
                parent => parent == null ? null : (ThingComp)lookup.Invoke(null, new object[] { parent }));
            MP.RegisterSyncMethod(AccessTools.PropertySetter(type, "MaxNumberStacks")).TransformTarget(target, true);
            MP.RegisterSyncMethod(type, "ResetSettings").TransformTarget(target, true);

            // Multiplayer handles naming. Clearing a single shelf's name unlinks it directly in this dialog.
            var dialog = AccessTools.TypeByName("LWM.DeepStorage.Dialog_CompSettings");
            var parentField = AccessTools.Field(dialog, "parent");
            MP.RegisterSyncMethod(dialog, "RemoveName").TransformTarget(Serializer.New(
                (Window window) => (ThingWithComps)parentField.GetValue(window),
                parent => parent == null ? null : (Window)System.Activator.CreateInstance(dialog, parent)), true);
        }
    }
}
