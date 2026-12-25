using HarmonyLib;
using Multiplayer.API;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Vanilla Vehicles Expanded by Oskar Potocki, xrushha, Smash Phil, Taranchuk, Reann Shepard</summary>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3014906877"/>
    [MpCompatFor("OskarPotocki.VanillaVehiclesExpanded")]
    public class VanillaVehiclesExpanded
    {
        public VanillaVehiclesExpanded(ModContentPack mod)
        {
            var type = AccessTools.TypeByName("VanillaVehiclesExpanded.GarageDoor");

            // The manual door and the wrecks give designations, which Multiplayer syncs itself.

            // Open/close gizmo from GarageAutoDoor
            MP.RegisterSyncMethod(type, "StartOpening");
            MP.RegisterSyncMethod(type, "StartClosing");

            // Toggle fridge on/off
            type = AccessTools.TypeByName("VanillaVehiclesExpanded.CompRefrigerator");
            MpCompat.RegisterLambdaMethod(type, nameof(ThingComp.CompGetGizmosExtra), 1);

            // Reloadable verb
            type = AccessTools.TypeByName("VanillaVehiclesExpanded.CompReloadableWithVerbs");
            MP.RegisterSyncMethod(type, "TryReload");
            // (Dev) reload to full
            MpCompat.RegisterLambdaMethod(type, nameof(ThingComp.CompGetGizmosExtra), 0).SetDebugOnly();

            // Last, and without an exception when it is gone, so that the patches above are applied anyway.
            ShareHandbrakeSetting(mod);
        }

        // Whether a hard brake damages the vehicle. On 1.7 Vehicle Framework takes the mod's handbrake away from every
        // vehicle, so nothing reads this for now.
        private static void ShareHandbrakeSetting(ModContentPack mod)
        {
            const string name = "handbrakeDealsDamage";
            var modType = AccessTools.TypeByName("VanillaVehiclesExpanded.VanillaVehiclesExpandedMod");
            var settings = AccessTools.TypeByName("VanillaVehiclesExpanded.VanillaVehiclesExpandedSettings");
            var field = settings == null ? null : AccessTools.DeclaredField(settings, name);
            if (modType == null || field is not { IsStatic: true } || field.FieldType != typeof(bool))
            {
                Log.Error($"MPCompat :: Vanilla Vehicles Expanded has no setting {name} any more, so it is not shared in multiplayer");
                return;
            }

            SyncedModSettings.Register(mod, modType,
                [new SyncedModSettings.Setting<bool>(name, AccessTools.StaticFieldRefAccess<bool>(field))]);
        }
    }
}
