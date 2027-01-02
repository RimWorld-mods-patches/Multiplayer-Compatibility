using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Compat;

/// <summary>
/// The settings of LWM's Deep Storage that change the game: how long storing takes, who may store, and what the mod
/// writes into defs. The rest is display, or is only read while the program starts.
/// </summary>
internal static class DeepStorageSettings
{
    private const string Namespace = "LWM.DeepStorage.";

    // The place of the units in the settings.
    private const int Units = 6;

    private static SyncedModSettings _synced;
    private static Unit[] _units;

    private static MethodInfo _allUnits, _comp, _updateInt, _updateFloat, _updatePriority;
    private static MethodInfo _getTracked, _addTracked, _removeTracked, _dirtyCells;
    private static object _tracker;
    private static Type _propertiesType, _compType;
    private static AccessTools.FieldRef<object, int> _maxStacks;
    private static AccessTools.FieldRef<object, float> _maxTotalMass, _maxItemMass, _shelfTotalMass, _shelfItemMass;

    private static readonly AccessTools.FieldRef<StorageSettings, StoragePriority> _priority =
        AccessTools.FieldRefAccess<StorageSettings, StoragePriority>("priorityInt");

    private static AccessTools.FieldRef<object, bool> _customFilter;
    private static AccessTools.FieldRef<object, ThingDef> _windowUnit;
    private static AccessTools.FieldRef<object, HashSet<ThingDef>> _toDisable;

    public static void Share(ModContentPack content)
    {
        var settings = AccessTools.TypeByName(Namespace + "Settings");
        var window = AccessTools.TypeByName(Namespace + "Dialog_DS_Settings");
        var unitWindow = AccessTools.Inner(window, "Dialog_DSU_Settings");
        _propertiesType = AccessTools.TypeByName(Namespace + "Properties");
        _compType = AccessTools.TypeByName(Namespace + "CompDeepStorage");
        var trackerType = AccessTools.TypeByName(Namespace + "DefChangeTracker");

        _allUnits = AccessTools.DeclaredPropertyGetter(settings, "AllDeepStorageUnits");
        _tracker = AccessTools.DeclaredField(settings, "defTracker").GetValue(null);
        var update = AccessTools.DeclaredMethod(trackerType, "UpdateToNewValue");
        _updateInt = update.MakeGenericMethod(typeof(int));
        _updateFloat = update.MakeGenericMethod(typeof(float));
        _updatePriority = update.MakeGenericMethod(typeof(StoragePriority));
        _getTracked = AccessTools.GetDeclaredMethods(trackerType)
            .Single(m => m.Name == "GetDefaultValue" && m.GetParameters().Length == 3).MakeGenericMethod(typeof(object));
        _addTracked = AccessTools.DeclaredMethod(trackerType, "AddDefaultValue");
        _dirtyCells = AccessTools.DeclaredMethod(_compType, "DirtyMapCache");
        _removeTracked = AccessTools.DeclaredMethod(trackerType, "Remove");
        _maxStacks = AccessTools.FieldRefAccess<int>(_propertiesType, "maxNumberStacks");
        _maxTotalMass = AccessTools.FieldRefAccess<float>(_propertiesType, "maxTotalMass");
        _maxItemMass = AccessTools.FieldRefAccess<float>(_propertiesType, "maxMassOfStoredItem");
        _shelfTotalMass = AccessTools.FieldRefAccess<float>(_compType, "limitingTotalFactorForCell");
        _shelfItemMass = AccessTools.FieldRefAccess<float>(_compType, "limitingFactorForItem");

        AccessTools.FieldRef<T> Field<T>(string name) => AccessTools.StaticFieldRefAccess<T>(AccessTools.DeclaredField(settings, name));
        _synced = SyncedModSettings.Register(content, AccessTools.TypeByName(Namespace + "DeepStorageMod"),
        [
            new SyncedModSettings.Setting<bool>("storingTakesTime", Field<bool>("storingTakesTime")),
            new SyncedModSettings.Setting<float>("storingGlobalScale", Field<float>("storingGlobalScale"), valid: v => v is >= 0f and <= 2f),
            new SyncedModSettings.Setting<bool>("storingTimeConsidersStackSize", Field<bool>("storingTimeConsidersStackSize")),
            new IntSetting("necessaryIntelligence", typeof(Intelligence), IntelligenceField()),
            new IntSetting("defaultStoragePriority", typeof(StoragePriority), AccessTools.DeclaredField(settings, "defaultStoragePriority")),
            new ShelfCostSetting(),
            new UnitsSetting(),
        ], changed: SettingsChanged);

        // The default priority is chosen in a menu, and the values of each building in two more windows.
        var choosePriority = settings.GetNestedTypes(AccessTools.all).SelectMany(AccessTools.GetDeclaredMethods)
            .Single(m => m.Name.Contains("DoSettingsWindowContents")
                && PatchProcessor.ReadMethodBody(m).Any(i => i.Value is FieldInfo { Name: "defaultStoragePriority" } && i.Key == OpCodes.Stsfld));
        // Multiplayer syncs the setter of a priority, and drops the change of a def's, which belongs to no building.
        foreach (var method in new[]
                 {
                     choosePriority, AccessTools.DeclaredMethod(unitWindow, "DoWindowContents"),
                     AccessTools.GetDeclaredMethods(window).Single(m => m.Name == "ResetDSUToDefaults"),
                 })
        {
            MpCompat.harmony.Patch(method, transpiler: new HarmonyMethod(typeof(DeepStorageSettings), nameof(SetDefPriorities)));
        }

        PatchEdit(choosePriority);
        PatchEdit(AccessTools.DeclaredMethod(window, "DoWindowContents"));
        PatchEdit(AccessTools.DeclaredMethod(unitWindow, "DoWindowContents"));

        // Both change what is in a building's def beyond numbers, or whether the game has the def at all.
        _customFilter = AccessTools.FieldRefAccess<bool>(unitWindow, "useCustomThingFilter");
        _windowUnit = AccessTools.FieldRefAccess<ThingDef>(unitWindow, "def");
        _toDisable = AccessTools.FieldRefAccess<HashSet<ThingDef>>(window, "unitsToBeDisabled");
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(window, "DoWindowContents"),
            prefix: new HarmonyMethod(typeof(Refusals), nameof(Refusals.PreUnitsWindow)),
            finalizer: new HarmonyMethod(typeof(Refusals), nameof(Refusals.PostUnitsWindow)));
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(unitWindow, "DoWindowContents"),
            prefix: new HarmonyMethod(typeof(Refusals), nameof(Refusals.PreUnitsWindow)),
            finalizer: new HarmonyMethod(typeof(Refusals), nameof(Refusals.PostUnitWindow)));
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(window, "ReturnDefToUse"),
            prefix: new HarmonyMethod(typeof(Refusals), nameof(Refusals.PreReturnDefToUse)));

        // A shelf copies the mass limits of its def as it is made, so also as a joining player loads it.
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Building_Storage), nameof(Building_Storage.SpawnSetup)),
            postfix: new HarmonyMethod(typeof(DeepStorageSettings), nameof(PostSpawnSetup)));

        FieldInfo IntelligenceField() =>
            AccessTools.DeclaredField(AccessTools.TypeByName(Namespace + "Patch_IsGoodStoreCell"), "NecessaryIntelligenceToUseDeepStorage");
    }

    #region Changes outside the settings window

    private static IEnumerable<CodeInstruction> SetDefPriorities(IEnumerable<CodeInstruction> instr)
    {
        return instr.MethodReplacer(AccessTools.PropertySetter(typeof(StorageSettings), nameof(StorageSettings.Priority)),
            AccessTools.DeclaredMethod(typeof(DeepStorageSettings), nameof(SetDefPriority)));
    }

    private static void SetDefPriority(StorageSettings settings, StoragePriority priority)
    {
        _priority(settings) = priority;
    }

    private static void PatchEdit(MethodInfo method)
    {
        MpCompat.harmony.Patch(method, prefix: new HarmonyMethod(typeof(DeepStorageSettings), nameof(PreEdit)),
            finalizer: new HarmonyMethod(typeof(DeepStorageSettings), nameof(PostEdit)));
    }

    private static void PreEdit(out bool __state)
    {
        __state = _synced.BeginEdit();
    }

    private static void PostEdit(bool __state, Exception __exception)
    {
        if (__state)
        {
            _synced.EndEdit(__exception == null);
        }
    }

    #endregion

    #region Refused in multiplayer

    // A class of its own, as Harmony keeps one kind of __state for each class.
    private static class Refusals
    {
        // What a kind of building had before the window was drawn: its filter, the mod's note of the original filter if that
        // was changed, and its note of a kind that is switched off.
        public readonly record struct UnitNotes(ThingFilter Filter, object Original, object Off);

        public static void PreUnitsWindow(out UnitNotes[] __state)
        {
            __state = _synced.IsActive
                ? AllUnits().Select(u => new UnitNotes(u.Def.building.fixedStorageSettings?.filter, Tracked(u.Def, "filter"), Tracked(u.Def, "def"))).ToArray()
                : null;
        }

        public static void PostUnitsWindow(object __instance, UnitNotes[] __state)
        {
            if (__state == null)
            {
                return;
            }

            RestoreNotes(__state, out var filter, out var off);
            // Ticked off here, taken out of the game as the window closes.
            if (_toDisable(__instance) is { Count: > 0 } units)
            {
                units.Clear();
                off = true;
            }

            // The reset of everything drops the note of the shelf's cost too, without which the mod neither shows nor saves it.
            if (_getTracked.Invoke(_tracker, ["shelf", "cost", null]) == null)
            {
                _addTracked.Invoke(_tracker, ["shelf", "cost", ThingDefOf.Shelf.costStuffCount]);
            }

            TellRefused(filter, off);
        }

        public static void PostUnitWindow(object __instance, UnitNotes[] __state)
        {
            if (__state == null)
            {
                return;
            }

            RestoreNotes(__state, out var filter, out var off);
            var original = Tracked(_windowUnit(__instance), "filter") != null;
            if (_customFilter(__instance) != original)
            {
                _customFilter(__instance) = original;
                filter = true;
            }

            TellRefused(filter, off);
        }

        // Whether the player tried to change a filter, or to switch a kind off or on.
        private static void RestoreNotes(UnitNotes[] before, out bool filterChanged, out bool switched)
        {
            filterChanged = switched = false;
            var units = AllUnits();
            for (var i = 0; i < units.Length; i++)
            {
                var def = units[i].Def;
                var (filter, original, off) = before[i];
                if (off != null && Tracked(def, "def") == null)
                {
                    _addTracked.Invoke(_tracker, [def.defName, "def", off]);
                    switched = true;
                }

                if (filter == null || ReferenceEquals(def.building.fixedStorageSettings.filter, filter))
                {
                    continue;
                }

                // Accepting other values replaces a changed filter by its copy.
                filterChanged |= !def.building.fixedStorageSettings.filter.AllowedThingDefs.ToHashSet().SetEquals(filter.AllowedThingDefs);
                def.building.fixedStorageSettings.filter = filter;
                if (original == null)
                {
                    _removeTracked.Invoke(_tracker, [def.defName, "filter"]);
                }
                else
                {
                    _addTracked.Invoke(_tracker, [def.defName, "filter", original]);
                }
            }
        }

        // The window's tick and its reset buttons put a building back in the game. RestoreNotes tells the player.
        public static bool PreReturnDefToUse()
        {
            return !_synced.IsActive;
        }

        private static void TellRefused(bool filter, bool switched)
        {
            if (filter)
            {
                Messages.Message("MpCompatDeepStorageFilterRefused".Translate(), MessageTypeDefOf.RejectInput, false);
            }

            if (switched)
            {
                Messages.Message("MpCompatDeepStorageSwitchRefused".Translate(), MessageTypeDefOf.RejectInput, false);
            }
        }
    }

    private static object Tracked(ThingDef def, string setting)
    {
        return _getTracked.Invoke(_tracker, [def.defName, setting, null]);
    }

    #endregion

    #region Shelves

    // In the command, so on every peer in the same tick.
    private static void SettingsChanged(Faction colony)
    {
        foreach (var map in Find.Maps)
        {
            foreach (var shelf in map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial).OfType<Building_Storage>())
            {
                if (OwnerOf(shelf) == colony)
                {
                    TakeLimits(shelf);
                }
            }

            // The free space of each cell, which the mod counted with the old limits.
            foreach (var comp in map.components)
            {
                if (comp.GetType().FullName == Namespace + "MapComponentDS")
                {
                    AccessTools.DeclaredMethod(comp.GetType(), "DirtyEntireCache").Invoke(comp, null);
                }
            }
        }
    }

    private static void PostSpawnSetup(Building_Storage __instance)
    {
        if (_synced.IsActive)
        {
            TakeLimits(__instance);
        }
    }

    // A shelf keeps the limits of its own colony, whichever is active when it is made or loaded.
    private static Faction OwnerOf(Building_Storage shelf)
    {
        return shelf.Faction is { IsPlayer: true } owner ? owner : shelf.Map.ParentFaction;
    }

    private static void TakeLimits(Building_Storage shelf)
    {
        if (shelf.AllComps.FirstOrDefault(c => _compType.IsInstanceOfType(c)) is not { } comp
            || _synced.ValueOf<UnitValues>(OwnerOf(shelf), Units).Of(shelf.def) is not { } values)
        {
            return;
        }

        // As the mod does it.
        _shelfTotalMass(comp) = values.TotalMass > 0f ? values.TotalMass + 0.0001f : 0f;
        _shelfItemMass(comp) = values.ItemMass > 0f ? values.ItemMass + 0.0001f : 0f;
        _dirtyCells.Invoke(comp, null);
    }

    #endregion

    // Every kind of building with the mod's component, those switched off included. The mod only makes them at startup.
    private static Unit[] AllUnits()
    {
        return _units ??= ((IEnumerable)_allUnits.Invoke(null, null)).Cast<ThingDef>()
            .Where(d => d.building?.defaultStorageSettings != null)
            .Select(d => new Unit(d, d.comps.First(c => _propertiesType.IsInstanceOfType(c))))
            .OrderBy(u => u.Def.defName, StringComparer.Ordinal).ToArray();
    }

    private sealed class Unit(ThingDef def, object properties)
    {
        public ThingDef Def { get; } = def;

        public UnitValue Read()
        {
            return new UnitValue(_maxStacks(properties), _maxTotalMass(properties), _maxItemMass(properties),
                Def.building.defaultStorageSettings.Priority);
        }

        // As the mod's window does it: its tracker keeps the original of what was changed, for the reset and for the file.
        public void Write(UnitValue value)
        {
            var old = Read();
            if (old.Stacks != value.Stacks)
            {
                _maxStacks(properties) = Track(_updateInt, "maxNumStacks", old.Stacks, value.Stacks);
                Def.building.maxItemsInCell = value.Stacks;
            }

            if (old.TotalMass != value.TotalMass)
            {
                _maxTotalMass(properties) = Track(_updateFloat, "maxTotalMass", old.TotalMass, value.TotalMass);
            }

            if (old.ItemMass != value.ItemMass)
            {
                _maxItemMass(properties) = Track(_updateFloat, "maxMassStoredItem", old.ItemMass, value.ItemMass);
            }

            if (old.Priority != value.Priority)
            {
                SetDefPriority(Def.building.defaultStorageSettings, Track(_updatePriority, "storagePriority", old.Priority, value.Priority));
            }
        }

        private T Track<T>(MethodInfo update, string setting, T old, T value)
        {
            object[] args = [Def.defName, setting, value, old];
            update.Invoke(_tracker, args);
            return (T)args[3];
        }
    }

    private readonly record struct UnitValue(int Stacks, float TotalMass, float ItemMass, StoragePriority Priority);

    // The values of every kind, in the order of AllUnits.
    private sealed class UnitValues(UnitValue[] values)
    {
        public UnitValue[] Values { get; } = values;

        public UnitValue? Of(ThingDef def)
        {
            var i = Array.FindIndex(AllUnits(), u => u.Def == def);
            return i < 0 ? null : Values[i];
        }
    }

    private sealed class UnitsSetting() : SyncedModSettings.Setting("units")
    {
        public override object Read()
        {
            return new UnitValues(AllUnits().Select(u => u.Read()).ToArray());
        }

        public override void Write(object value)
        {
            var units = AllUnits();
            var values = ((UnitValues)value).Values;
            for (var i = 0; i < units.Length; i++)
            {
                units[i].Write(values[i]);
            }
        }

        public override bool Holds(object value)
        {
            return AllUnits().Select(u => u.Read()).SequenceEqual(((UnitValues)value).Values);
        }

        public override string ToText(object value)
        {
            var values = ((UnitValues)value).Values;
            return string.Join(",", AllUnits().Select((u, i) => string.Format(CultureInfo.InvariantCulture, "{0}={1};{2:R};{3:R};{4}",
                Uri.EscapeDataString(u.Def.defName), values[i].Stacks, values[i].TotalMass, values[i].ItemMass, (int)values[i].Priority)));
        }

        // A save made before a storage mod was added does not know its kinds. The host, who loads it, gives them what that
        // mod did, and everyone else gets the host's values.
        public override bool TryParse(string text, out object value)
        {
            value = null;
            var byName = new Dictionary<string, UnitValue>();
            foreach (var unit in text.Split(','))
            {
                var parts = unit.Split('=', ';');
                if (parts.Length != 5
                    || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var stacks) || stacks < 0
                    || !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var total) || !float.IsFinite(total)
                    || !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var item) || !float.IsFinite(item)
                    || !int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var priority)
                    || !Enum.IsDefined(typeof(StoragePriority), (byte)priority))
                {
                    return false;
                }

                byName[Uri.UnescapeDataString(parts[0])] = new UnitValue(stacks, total, item, (StoragePriority)priority);
            }

            value = new UnitValues(AllUnits().Select(u => byName.TryGetValue(u.Def.defName, out var v) ? v : Original(u)).ToArray());
            return true;
        }

        // What the mod gave this kind, before any player's change to it.
        private static UnitValue Original(Unit unit)
        {
            var now = unit.Read();
            return new UnitValue((int?)Tracked(unit.Def, "maxNumStacks") ?? now.Stacks, (float?)Tracked(unit.Def, "maxTotalMass") ?? now.TotalMass,
                (float?)Tracked(unit.Def, "maxMassStoredItem") ?? now.ItemMass, StoragePriority.Important);
        }
    }

    // What a shelf of the game costs, in stuff. The mod gives the small one half of it.
    private sealed class ShelfCostSetting() : SyncedModSettings.Setting("shelfCost")
    {
        public override object Read()
        {
            return ThingDefOf.Shelf.costStuffCount;
        }

        public override void Write(object value)
        {
            var cost = (int)value;
            if (ThingDefOf.Shelf.costStuffCount == cost)
            {
                return;
            }

            ThingDefOf.Shelf.costStuffCount = cost;
            if (DefDatabase<ThingDef>.GetNamedSilentFail("ShelfSmall") is { } small)
            {
                small.costStuffCount = cost / 2;
            }

            _addTracked.Invoke(_tracker, ["shelf", "cost", cost]);
            // The game keeps the costs it worked out.
            CostListCalculator.Reset();
        }

        public override bool Holds(object value)
        {
            return ThingDefOf.Shelf.costStuffCount == (int)value;
        }

        public override string ToText(object value)
        {
            return ((int)value).ToString(CultureInfo.InvariantCulture);
        }

        public override bool TryParse(string text, out object value)
        {
            var valid = int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cost) && cost >= 0;
            value = valid ? cost : null;
            return valid;
        }
    }

    // A static field of an enum type over a byte.
    private sealed class IntSetting(string name, Type type, FieldInfo field) : SyncedModSettings.Setting(name)
    {
        public override object Read()
        {
            return field.GetValue(null);
        }

        public override void Write(object value)
        {
            field.SetValue(null, value);
        }

        public override bool Holds(object value)
        {
            return field.GetValue(null).Equals(value);
        }

        public override string ToText(object value)
        {
            return Convert.ToInt32(value).ToString(CultureInfo.InvariantCulture);
        }

        public override bool TryParse(string text, out object value)
        {
            value = byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
                && Enum.IsDefined(type, Enum.ToObject(type, number)) ? Enum.ToObject(type, number) : null;
            return value != null;
        }
    }
}
