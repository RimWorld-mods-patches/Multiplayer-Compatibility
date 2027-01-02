using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Verse;
using HarmonyLib;
using Multiplayer.API;

namespace Multiplayer.Compat
{
    /// <summary>RunAndGun by roolo</summary>
    /// <see href="https://github.com/rheirman/RunAndGun"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=1204108550"/>
    [MpCompatFor("roolo.RunAndGun")]
    class RunandGun
    {
        public RunandGun(ModContentPack mod)
        {
            // Workshop 1204108550 (1.5) has isActive at 0 and toggleAction at 1.
            MpCompat.RegisterLambdaDelegate("RunAndGun.Harmony.Pawn_DraftController_GetGizmos_Patch", "Postfix", 1);
            // The panic roll seeds System.Random from the current millisecond.
            PatchingUtilities.PatchSystemRand("RunAndGun.Harmony.MentalStateHandler_TryStartMentalState:shouldRunAndGun", false);
            ShareSettings(mod);
        }

        // Every setting but the open tab of the window and the hint about Combat Extended, which only the player sees.
        private static void ShareSettings(ModContentPack mod)
        {
            var settings = AccessTools.TypeByName("RunAndGun.Base");
            FieldInfo Handle(string name) => AccessTools.DeclaredField(settings, name);
            SyncedModSettings.Setting Percent(string name) => new SyncedModSettings.Setting<int>(name,
                SyncedHugsLibSettings.ValueOf<int>(Handle(name)), valid: v => v is >= 0 and <= 100);
            // The heavy weapons follow from the weight limit, so it comes before them.
            SyncedModSettings.Setting[] All(bool forWindow) =>
            [
                new SyncedModSettings.Setting<bool>("enableForAI", SyncedHugsLibSettings.ValueOf<bool>(Handle("enableForAI"))),
                Percent("enableForFleeChance"),
                Percent("accuracyPenalty"),
                Percent("movementPenaltyHeavy"),
                Percent("movementPenaltyLight"),
                new SyncedModSettings.Setting<float>("weightLimitFilter", SyncedHugsLibSettings.ValueOf<float>(Handle("weightLimitFilter"))),
                new WeaponsSetting("weaponSelecter", settings, "weightLimitFilter", forWindow),
                new WeaponsSetting("weaponForbidder", settings, null, forWindow),
            ];
            SyncedHugsLibSettings.Register(mod, "RunAndGun", All(false), All(true));
        }

        /// <summary>
        /// A list of the mod that says for each weapon whether it is selected: heavy, or forbidden. The setting is only
        /// what the player chose against the mod's rule. The mod drops the rest and makes it again by that rule, from
        /// the defs and the weight limit, each time it draws the list.
        /// </summary>
        private sealed class WeaponsSetting : SyncedModSettings.Setting
        {
            private readonly AccessTools.FieldRef<object> _list;
            private readonly FieldInfo _handle;
            private readonly FieldInfo _limitHandle;
            private readonly AccessTools.FieldRef<float> _limit;
            private readonly bool _forWindow;

            private readonly Type _listType = AccessTools.TypeByName("RunAndGun.DictWeaponRecordHandler");
            private readonly FieldInfo _records;
            private readonly Type _recordType = AccessTools.TypeByName("RunAndGun.WeaponRecord");
            private readonly AccessTools.FieldRef<object, bool> _isSelected;
            private readonly AccessTools.FieldRef<object, bool> _isException;
            private readonly MethodInfo _fill = AccessTools.DeclaredMethod("RunAndGun.Utilities.DrawUtility:filterWeapons");
            private readonly MethodInfo _mod;
            private readonly FieldInfo _allWeapons;

            /// <param name="name">Its name in saves and commands, and the field of its handle.</param>
            /// <param name="settings">The type that holds the handles.</param>
            /// <param name="limit">The field of the weight limit's handle, if the list depends on it.</param>
            /// <param name="forWindow">
            /// Whether it is the window that gets the list: a click changes the list it has, so it needs one of its own.
            /// </param>
            public WeaponsSetting(string name, Type settings, string limit, bool forWindow) : base(name)
            {
                _handle = AccessTools.DeclaredField(settings, name);
                _list = SyncedHugsLibSettings.ValueOf<object>(_handle);
                if (limit != null)
                {
                    _limitHandle = AccessTools.DeclaredField(settings, limit);
                    _limit = SyncedHugsLibSettings.ValueOf<float>(_limitHandle);
                }

                _forWindow = forWindow;
                _records = AccessTools.DeclaredField(_listType, "inner");
                _isSelected = AccessTools.FieldRefAccess<bool>(_recordType, "isSelected");
                _isException = AccessTools.FieldRefAccess<bool>(_recordType, "isException");
                _mod = AccessTools.DeclaredPropertyGetter(settings, "Instance");
                _allWeapons = AccessTools.DeclaredField(settings, "allWeapons");
            }

            // A reset leaves no list at all, which is one without choices.
            public override object Read()
            {
                var choices = new SortedDictionary<string, bool>(StringComparer.Ordinal);
                if (_list() is { } list)
                {
                    foreach (DictionaryEntry entry in (IDictionary)_records.GetValue(list))
                    {
                        if (_isException(entry.Value))
                        {
                            choices[(string)entry.Key] = _isSelected(entry.Value);
                        }
                    }
                }

                return new Choices(choices);
            }

            // Runs on colony switches, so the simulation gets the list made before for the same choices.
            public override void Write(object value)
            {
                var choices = (Choices)value;
                var limit = _limit?.Invoke() ?? 0f;
                if (!_forWindow && choices.Lists.TryGetValue(limit, out var list))
                {
                    _list() = list;
                    return;
                }

                list = Activator.CreateInstance(_listType);
                var records = (IDictionary)_records.GetValue(list);
                foreach (var (weapon, selected) in choices.ByWeapon)
                {
                    records[weapon] = Activator.CreateInstance(_recordType, selected, true,
                        DefDatabase<ThingDef>.GetNamedSilentFail(weapon)?.label ?? "");
                }

                _list() = list;
                _fill.Invoke(null, [_handle.GetValue(null), _allWeapons.GetValue(_mod.Invoke(null, null)), _limitHandle?.GetValue(null)]);
                if (!_forWindow)
                {
                    choices.Lists[limit] = list;
                }
            }

            public override bool Holds(object value)
            {
                return ((Choices)Read()).ByWeapon.SequenceEqual(((Choices)value).ByWeapon);
            }

            // The number of weapons comes first, so that no choices are no empty text, which a save may read back as none.
            public override string ToText(object value)
            {
                var choices = ((Choices)value).ByWeapon;
                return choices.Count + ":" + string.Join(",", choices.Select(c => Uri.EscapeDataString(c.Key) + "=" + (c.Value ? 1 : 0)));
            }

            public override bool TryParse(string text, out object value)
            {
                value = null;
                var parts = text?.Split(':');
                if (parts?.Length != 2 || !int.TryParse(parts[0], out var count))
                {
                    return false;
                }

                var choices = new SortedDictionary<string, bool>(StringComparer.Ordinal);
                foreach (var choice in parts[1].Split(',').Where(c => c.Length > 0))
                {
                    var pair = choice.Split('=');
                    if (pair.Length != 2 || pair[1] is not ("0" or "1"))
                    {
                        return false;
                    }

                    choices[Uri.UnescapeDataString(pair[0])] = pair[1] == "1";
                }

                if (choices.Count != count)
                {
                    return false;
                }

                // Weapons of a mod the save was made with. The mod drops them when it draws, which is no change.
                foreach (var weapon in choices.Keys.Where(w => DefDatabase<ThingDef>.GetNamedSilentFail(w) == null).ToList())
                {
                    choices.Remove(weapon);
                }

                value = new Choices(choices);
                return true;
            }

            private sealed class Choices(SortedDictionary<string, bool> byWeapon)
            {
                public SortedDictionary<string, bool> ByWeapon { get; } = byWeapon;

                /// <summary>
                /// The mod's list made from them, by the weight limit: colonies that differ in the limit alone share them.
                /// </summary>
                public Dictionary<float, object> Lists { get; } = [];
            }
        }
    }
}
