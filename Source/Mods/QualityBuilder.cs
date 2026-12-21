using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Quality Builder by Hatti, and pkp24's continuation under the same package ID, which runs on 1.7</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=754637870"/>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3512466087"/>
/// <see href="https://github.com/pkp24/QualityBuilder"/>
[MpCompatFor("hatti.qualitybuilder")]
internal class QualityBuilder
{
    private const string SettingsType = "QualityBuilder.QualityBuilderModSettings";
    private const string MapComponentType = "QualityBuilder.QualityBuilder_MapComponent";

    private static AccessTools.FieldRef<object, List<object>> _menuSelectionField;
    private static FieldInfo _designatorQualityField;
    private static Type _mapComponentType;
    private static Func<object, object> _mapSettings;
    private static readonly Dictionary<MethodBase, MethodInfo> _getters = [];
    private static readonly Dictionary<(object, string), object> _pending = [];

    // The loader passes the mod's content pack; this patch has no use for it.
    public QualityBuilder(ModContentPack _)
    {
        var builderCompType = AccessTools.TypeByName("QualityBuilder.CompQualityBuilder");
        var toggleCommandType = AccessTools.TypeByName("QualityBuilder.CompQualityBuilder+ToggleCommand");
        var designatorType = AccessTools.TypeByName("QualityBuilder._Designator_SkilledBuilder");

        // The gizmo's on/off toggle.
        MP.RegisterSyncMethod(builderCompType, "ToggleSkilled");

        // The quality picked in the gizmo's right-click menu, for every selected building.
        var menuMethod = QualityLambda(toggleCommandType);
        if (AccessTools.Field(menuMethod.DeclaringType, "selected") != null)
        {
            // The continuation captures the selection when the menu opens.
            _menuSelectionField = AccessTools.FieldRefAccess<List<object>>(menuMethod.DeclaringType, "selected");
            MP.RegisterSyncWorker<object>(SyncMenuSelection, menuMethod.DeclaringType, shouldConstruct: true);
            MP.RegisterSyncMethod(menuMethod);
        }
        else
        {
            // The original reads the selection when the option is chosen.
            MP.RegisterSyncWorker<object>(SyncTypes, menuMethod.DeclaringType);
            MP.RegisterSyncMethod(menuMethod).SetContext(SyncContext.MapSelected);
        }

        // The quality picked in the designator's right-click menu.
        _designatorQualityField = AccessTools.Field(designatorType, "curQualityCat");
        if (_designatorQualityField is { IsStatic: false })
        {
            // The continuation keeps it on the designator, and Multiplayer builds a new designator for each synced
            // designation: send it with the designation.
            MP.RegisterSyncWorker<Designator>(SyncSkilledDesignator, designatorType, shouldConstruct: true);
        }
        else
        {
            // The original keeps it in a static field, which every peer sets.
            var designatorMethod = QualityLambda(designatorType);
            MP.RegisterSyncWorker<object>(SyncTypes, designatorMethod.DeclaringType);
            MP.RegisterSyncMethod(designatorMethod);
        }

        // The continuation's settings window edits either the global settings or the current map's, which its map
        // component saves with the game and every blueprint placed on that map reads. The window assigns each value
        // every frame, and its menus assign the minimum quality and the best builder. A change to a map's settings is
        // sent as a synced command; the global settings stay local.
        _mapComponentType = AccessTools.TypeByName(MapComponentType);
        var settingsType = AccessTools.TypeByName(SettingsType);
        if (_mapComponentType == null || settingsType == null)
        {
            // The original has no per-map settings.
            return;
        }

        var getter = AccessTools.PropertyGetter(_mapComponentType, "settings");
        _mapSettings = component => getter.Invoke(component, null);
        PatchSetter(_mapComponentType, "useMapSettings", nameof(PreSetBool));
        foreach (var name in new[] { "defaultUseQualityBuilder", "excludeMechsFromSkilledBuilds", "gizmoOnBlueprintsOnly" })
        {
            PatchSetter(settingsType, name, nameof(PreSetBool));
        }

        foreach (var name in new[] { "skillDifferenceFromBestBuilder", "ignoreQualityBuilderAtSkill", "maxQualityRebuildAttempts" })
        {
            PatchSetter(settingsType, name, nameof(PreSetInt));
        }

        PatchSetter(settingsType, "defaultMinQualitySetting", nameof(PreSetQuality));
        PatchSetter(settingsType, "bestConstructorOverride", nameof(PreSetPawn));
        MP.RegisterSyncMethod(typeof(QualityBuilder), nameof(SetBool));
        MP.RegisterSyncMethod(typeof(QualityBuilder), nameof(SetInt));
        MP.RegisterSyncMethod(typeof(QualityBuilder), nameof(SetQuality));
        MP.RegisterSyncMethod(typeof(QualityBuilder), nameof(SetPawn));
    }

    private static void PatchSetter(Type type, string property, string prefix)
    {
        MpCompat.harmony.Patch(AccessTools.PropertySetter(type, property),
            prefix: new HarmonyMethod(typeof(QualityBuilder), prefix));
    }

    private static bool PreSetBool(object __instance, bool value, MethodBase __originalMethod)
    {
        return !Intercept(__instance, value, __originalMethod, (map, target, property) => SetBool(map, target, property, value));
    }

    private static bool PreSetInt(object __instance, int value, MethodBase __originalMethod)
    {
        return !Intercept(__instance, value, __originalMethod, (map, target, property) => SetInt(map, target, property, value));
    }

    private static bool PreSetQuality(object __instance, QualityCategory value, MethodBase __originalMethod)
    {
        return !Intercept(__instance, value, __originalMethod, (map, target, property) => SetQuality(map, target, property, value));
    }

    private static bool PreSetPawn(object __instance, Pawn value, MethodBase __originalMethod)
    {
        return !Intercept(__instance, value, __originalMethod, (map, target, property) => SetPawn(map, target, property, value));
    }

    // A change made from the interface to a map's settings, or to its map component's switch, becomes a synced command
    // on every peer, and an assignment that changes nothing does nothing: true when the setter must not run. Anything
    // else runs as the mod wrote it. The window assigns every value every frame, so a value is sent once and not again
    // until a command for that property lands; a slider dragged across several values still sends one for each.
    private static bool Intercept<T>(object instance, T value, MethodBase setter, Action<Map, string, string> send)
    {
        if (!MP.IsInMultiplayer || !MP.InInterface)
        {
            return false;
        }

        var map = OwnerMap(instance);
        if (map == null)
        {
            return false;
        }

        var property = setter.Name.Substring("set_".Length);
        if (!_getters.TryGetValue(setter, out var getter))
        {
            getter = AccessTools.PropertyGetter(instance.GetType(), property);
            _getters[setter] = getter;
        }

        var current = (T)getter.Invoke(instance, null);
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return true;
        }

        var key = (instance, property);
        if (!_pending.TryGetValue(key, out var pending) || !Equals(pending, value))
        {
            _pending[key] = value;
            send(map, instance.GetType() == _mapComponentType ? "component" : "settings", property);
        }

        return true;
    }

    // The map whose component, or whose component's settings, this is; null for the global settings.
    private static Map OwnerMap(object instance)
    {
        if (instance is MapComponent component)
        {
            return component.map;
        }

        return Find.Maps.FirstOrDefault(m => m.GetComponent(_mapComponentType) is { } c && _mapSettings(c) == instance);
    }

    // The synced commands: one for each type of value.
    private static void SetBool(Map map, string target, string property, bool value)
    {
        Set(map, target, property, value);
    }

    private static void SetInt(Map map, string target, string property, int value)
    {
        Set(map, target, property, value);
    }

    private static void SetQuality(Map map, string target, string property, QualityCategory value)
    {
        Set(map, target, property, value);
    }

    private static void SetPawn(Map map, string target, string property, Pawn value)
    {
        Set(map, target, property, value);
    }

    private static void Set(Map map, string target, string property, object value)
    {
        var component = map.GetComponent(_mapComponentType);
        if (component == null)
        {
            return;
        }

        var instance = target == "component" ? component : _mapSettings(component);
        // Whoever sent it, the property's value is now settled: this peer's window may send it again.
        _pending.Remove((instance, property));
        AccessTools.PropertySetter(instance.GetType(), property).Invoke(instance, [value]);
    }

    /// <summary>The lambda of a RightClickFloatMenuOptions getter that sets the picked quality.</summary>
    private static MethodInfo QualityLambda(Type type)
    {
        var argTypes = new[] { typeof(QualityCategory) };
        var method = type.GetNestedTypes(AccessTools.all).Prepend(type)
            .Select(t => MpMethodUtil.GetFirstMethodBySignature(t, argTypes))
            .FirstOrDefault(m => m != null && m.Name.Contains("RightClickFloatMenuOptions"));
        return method ?? throw new MissingMethodException($"No quality option lambda in {type.FullName}");
    }

    private static void SyncTypes(SyncWorker sync, ref object c)
    {
        if (sync.isWriting)
        {
            sync.Write(c.GetType());
        }
        else
        {
            c = Activator.CreateInstance(sync.Read<Type>());
        }
    }

    private static void SyncMenuSelection(SyncWorker sync, ref object closure)
    {
        if (sync.isWriting)
        {
            sync.Write(_menuSelectionField(closure).OfType<Thing>().ToList());
        }
        else
        {
            _menuSelectionField(closure) = [.. sync.Read<List<Thing>>()];
        }
    }

    private static void SyncSkilledDesignator(SyncWorker sync, ref Designator designator)
    {
        if (sync.isWriting)
        {
            var quality = (QualityCategory?)_designatorQualityField.GetValue(designator);
            sync.Write(quality.HasValue);
            if (quality.HasValue)
            {
                sync.Write(quality.Value);
            }
        }
        else if (sync.Read<bool>())
        {
            _designatorQualityField.SetValue(designator, (QualityCategory?)sync.Read<QualityCategory>());
        }
    }
}