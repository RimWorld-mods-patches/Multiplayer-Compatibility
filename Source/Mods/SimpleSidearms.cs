using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using JetBrains.Annotations;
using Multiplayer.API;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Simple Sidearms by PeteTimesSix</summary>
    /// <see href="https://github.com/PeteTimesSix/SimpleSidearms"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=927155256"/>
    /// <remarks>This would be so simple as a PR for SimpleSidearms</remarks>
    [MpCompatFor("PeteTimesSix.SimpleSidearms")]
    public class SimpleSidearmsCompat
    {
        // TODO: Suggest the author to encapsulate this, would simplify things so much
        [MpCompatSyncField("SimpleSidearms.rimworld.CompSidearmMemory", "primaryWeaponMode")]
        protected static ISyncField primaryWeaponModeSyncField;

        // What each player sees and hears, and what the window keeps for itself. The game goes by all other settings.
        private static readonly HashSet<string> _personalSettings =
        [
            "NeedsResaving", "ActiveTab", "SettingsEverOpened", "ShowAlertsMissingSidearm", "PlaySounds", "ShowBrainscope",
        ];

        private static SyncedModSettings _syncedSettings;

        // The curve that the settings window shows in a multiplayer game, and its points when it last did.
        private static readonly SimpleCurve _windowCurve = [];
        private static CurvePoint[] _windowCurveShown = [];

        public SimpleSidearmsCompat(ModContentPack mod)
        {
            MpCompatPatchLoader.LoadPatch(this);

            Type type;

            // Gizmo interactions
            {
                type = AccessTools.TypeByName("PeteTimesSix.SimpleSidearms.Utilities.WeaponAssingment");

                var methods = new[] {
                    "equipSpecificWeapon", // Called by equipSpecificWeaponFromInventory and equipSpecificWeaponTypeFromInventory
                    "DropSidearm",
                    // Tacticowl dual-wield support
                    "EquipSpecificWeaponFromInventoryAsOffhand",
                    "UnequipOffhand",
                };
                foreach (string method in methods) {
                    MP.RegisterSyncMethod(AccessTools.Method(type, method));
                }
            }

            {
                type = AccessTools.TypeByName("SimpleSidearms.rimworld.CompSidearmMemory");

                var methods = new[] {
                    "SetWeaponAsForced",
                    "SetRangedWeaponTypeAsDefault",
                    "SetMeleeWeaponTypeAsPreferred",
                    "SetUnarmedAsForced",
                    "SetUnarmedAsPreferredMelee",
                    "UnsetForcedWeapon",
                    "UnsetRangedWeaponDefault",
                    "UnsetMeleeWeaponPreference",
                    "UnsetUnarmedAsForced",
                    "ForgetSidearmMemory",
                    // Tacticowl dual wield support
                    "InformOfAddedSidearm", // As opposed to InformOfAddedPrimary, this one can be called from a place we need to sync
                };
                foreach (string method in methods) {
                    MP.RegisterSyncMethod(AccessTools.Method(type, method));
                }
            }

            // Patched sync methods
            {
                // When undrafted, the pawns will remove their temporary forced weapon.
                // Could cause issues when drafting pawns, as they'll be considered undrafted when the postfix runs.
                PatchingUtilities.PatchCancelInInterface("PeteTimesSix.SimpleSidearms.Intercepts.Pawn_DraftController_Drafted_Setter_Postfix:DraftedSetter");
                // When dropping a weapon, it'll cause the pawn to about preferences towards them.
                PatchingUtilities.PatchCancelInInterface("PeteTimesSix.SimpleSidearms.Intercepts.ITab_Pawn_Gear_InterfaceDrop_Prefix:InterfaceDrop");
            }

            RegisterSettings(mod);
        }

        #region Settings

        // Fights, weapon choices, pickups and new pawns' sidearms all follow the settings, in the tick.
        private static void RegisterSettings(ModContentPack mod)
        {
            var modType = AccessTools.TypeByName("PeteTimesSix.SimpleSidearms.SimpleSidearms");
            var settingsType = AccessTools.TypeByName("PeteTimesSix.SimpleSidearms.SimpleSidearms_Settings");
            var instance = AccessTools.StaticFieldRefAccess<object>(AccessTools.DeclaredField(modType, "<Settings>k__BackingField"));
            var settings = AccessTools.GetDeclaredFields(settingsType)
                .Where(f => f.IsPublic && !f.IsStatic && !_personalSettings.Contains(f.Name))
                .Select(f => MakeSetting(settingsType, f.Name, f.FieldType, instance))
                .ToArray();

            // Lists of the weapons that the limits allow, which only the window shows. It makes them again when they are null.
            var weaponLists = new[] { "LimitModeSingle_Match_Cache", "LimitModeSingleMelee_Match_Cache", "LimitModeSingleRanged_Match_Cache" }
                .Select(n => AccessTools.FieldRefAccess<HashSet<ThingDef>>(settingsType, n))
                .ToArray();
            _syncedSettings = SyncedModSettings.Register(mod, modType, settings, installedChanged: () =>
            {
                foreach (var list in weaponLists)
                {
                    list(instance()) = null;
                }

                // Runs on leaving the game too: a change left in the window's curve must not reach the next game.
                if (!_syncedSettings.IsActive)
                {
                    _windowCurve.SetPoints([]);
                    _windowCurveShown = [];
                }
            });
        }

        private static SyncedModSettings.Setting MakeSetting(Type settingsType, string name, Type type,
            AccessTools.FieldRef<object> instance)
        {
            if (type == typeof(bool))
            {
                var field = AccessTools.FieldRefAccess<bool>(settingsType, name);
                return new SyncedModSettings.Setting<bool>(name, () => ref field(instance()));
            }

            if (type == typeof(float))
            {
                var field = AccessTools.FieldRefAccess<float>(settingsType, name);
                return new SyncedModSettings.Setting<float>(name, () => ref field(instance()));
            }

            if (type == typeof(int) || type.IsEnum)
            {
                var field = AccessTools.FieldRefAccess<int>(settingsType, name);
                return new SyncedModSettings.Setting<int>(name, () => ref field(instance()));
            }

            if (type == typeof(HashSet<ThingDef>))
            {
                var field = AccessTools.FieldRefAccess<HashSet<ThingDef>>(settingsType, name);
                return new SyncedModSettings.DefSetSetting<ThingDef>(name, () => ref field(instance()));
            }

            if (type == typeof(SimpleCurve))
            {
                var field = AccessTools.FieldRefAccess<SimpleCurve>(settingsType, name);
                return new SyncedModSettings.CurveSetting(name, () => ref field(instance()));
            }

            throw new NotSupportedException($"Simple Sidearms has a setting of a new kind, {name}: {type}");
        }

        // A click on the curve opens a menu, which changes the curve it was opened for after the window was drawn. The
        // window's own curve outlasts the draw, so its change is found in the next one, as if it was made there.
        [MpCompatPrefix("PeteTimesSix.SimpleSidearms.UI.Verse.CurveEditorPublic", "DoCurveEditor")]
        private static void ShowWindowCurve(ref SimpleCurve curve)
        {
            if (!_syncedSettings.IsActive)
            {
                return;
            }

            if (SyncedModSettings.CurveSetting.SamePoints(_windowCurve.Points, _windowCurveShown))
            {
                _windowCurve.SetPoints(curve.Points);
            }
            else
            {
                curve.SetPoints(_windowCurve.Points);
            }

            _windowCurveShown = _windowCurve.Points.ToArray();
            curve = _windowCurve;
        }

        #endregion

        #region ThingDefStuffDefPair

        // Used often in the Set* methods for CompSidearmMemory
        [MpCompatSyncWorker("SimpleSidearms.rimworld.ThingDefStuffDefPair")]
        private static void SyncWorkerForThingDefStuffDefPair(SyncWorker sync, ref object obj)
        {
            var traverse = Traverse.Create(obj);

            var thingField = traverse.Field("thing");
            var stuffField = traverse.Field("stuff");

            if (sync.isWriting) {
                sync.Write(thingField.GetValue<ThingDef>());
                sync.Write(stuffField.GetValue<ThingDef>());
            } else {
                thingField.SetValue(sync.Read<ThingDef>());
                stuffField.SetValue(sync.Read<ThingDef>());
            }
        }

        #endregion

        #region primaryWeaponMode field watch

        // Required for primaryWeaponMode
        [MpCompatPrefix("SimpleSidearms.rimworld.Gizmo_SidearmsList", "handleInteraction")]
        private static void HandleInteractionPrefix(ThingComp ___pawnMemory)
        {
            if (MP.IsInMultiplayer) {
                MP.WatchBegin();
                primaryWeaponModeSyncField.Watch(___pawnMemory);
            }
        }

        [MpCompatPostfix("SimpleSidearms.rimworld.Gizmo_SidearmsList", "handleInteraction")]
        private static void HandleInteractionPostfix()
        {
            if (MP.IsInMultiplayer)
                MP.WatchEnd();
        }

        #endregion

        #region Stop verb init in interface

        [MpCompatPrefix("PeteTimesSix.SimpleSidearms.Utilities.GettersFilters", "isManualUse")]
        [MpCompatPrefix("PeteTimesSix.SimpleSidearms.Utilities.GettersFilters", "isDangerousWeapon")]
        [MpCompatPrefix("PeteTimesSix.SimpleSidearms.Utilities.GettersFilters", "isEMPWeapon")]
        [MpCompatPrefix("PeteTimesSix.SimpleSidearms.Utilities.GettersFilters", "findBestRangedWeapon", 8)]
        private static bool PrePrimaryVerbMethodCall(ThingWithComps __0, ref bool __result)
        {
            if (!MP.InInterface)
                return true;

            var comp = __0.GetComp<CompEquippable>();
            // Let the mod handle non-existent CompEquippable
            if (comp == null)
                return true;

            // If verbs are initialized, let the mod handle it as it wants
            if (comp.verbTracker.verbs != null)
                return true;

            // If verbs are null, assume false (is EMP, is dangerous, etc.)
            __result = false;
            // Initialize the verb
            SyncInitVerbsForComp(comp);
            // Prevent the method from running
            return false;
        }

        [MpCompatSyncMethod]
        private static void SyncInitVerbsForComp(CompEquippable comp)
        {
            // Null if the weapon was dropped, or otherwise left the pawn, after the interface sent this.
            if (comp != null && comp.verbTracker.verbs == null)
            {
                comp.verbTracker.InitVerbsFromZero();
            }
        }

        #endregion
    }
}
