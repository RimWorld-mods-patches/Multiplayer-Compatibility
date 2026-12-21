using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Nice Health Tab by Andromeda</summary>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3328729902"/>
    [MpCompatFor("Andromeda.NiceHealthTab")]
    public class NiceHealthTab
    {
        private static ISyncField syncMedCare;
        private static AccessTools.FieldRef<object, Pawn> widgetPawnField;

        public NiceHealthTab(ModContentPack mod)
        {
            // The mod's own buttons: self-tend, a surgery's pause, the surgery order and auto-extract genes.
            // Its 1.6 build registered these itself; the 1.7 build ships no Multiplayer API.
            var type = AccessTools.TypeByName("NiceHealthTab.NHTSync");
            MP.RegisterSyncMethod(type, "SetSelfTend");
            MP.RegisterSyncMethod(type, "SetBillSuspended");
            MP.RegisterSyncMethod(type, "ReorderMedicalBills");
            MP.RegisterSyncMethod(type, "SetAutoExtract");

            // The mod draws its own health tab and skips HealthCardUtility.DrawOverviewTab, where Multiplayer watches
            // the medical care. Its medicine row calls the same MedicalCareUtility.MedicalCareSetter, so watch there.
            type = AccessTools.TypeByName("NiceHealthTab.OverviewTabWidget");
            widgetPawnField = AccessTools.FieldRefAccess<Pawn>(type, "Pawn");
            // The API takes only a direct member; Multiplayer syncs a Pawn_PlayerSettings through its pawn.
            syncMedCare = MP.RegisterSyncField(typeof(Pawn_PlayerSettings), nameof(Pawn_PlayerSettings.medCare));
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(type, "DrawMedicineRow"),
                prefix: new HarmonyMethod(typeof(NiceHealthTab), nameof(PreDrawMedicineRow)),
                finalizer: new HarmonyMethod(typeof(NiceHealthTab), nameof(PostDrawMedicineRow)));
        }

        private static void PreDrawMedicineRow(object __instance)
        {
            if (!MP.IsInMultiplayer)
            {
                return;
            }
            MP.WatchBegin();
            var pawn = widgetPawnField(__instance);
            if (pawn?.playerSettings != null)
            {
                syncMedCare.Watch(pawn.playerSettings);
            }
        }

        private static void PostDrawMedicineRow()
        {
            if (!MP.IsInMultiplayer)
            {
                return;
            }
            MP.WatchEnd();
        }
    }
}
