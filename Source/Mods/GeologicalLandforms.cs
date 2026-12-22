using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Geological Landforms by m00nl1ght</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2773943594"/>
[MpCompatFor("m00nl1ght.GeologicalLandforms")]
internal class GeologicalLandforms
{
    // The settings that shape the world and its maps, each twice where the mod keeps one set with Odyssey and one
    // without. They belong to the world, so the game has one set of values.
    private static readonly string[] Lists =
    [
        "DisabledLandforms", "DisabledTileMutators", "DisabledBiomeVariants", "Odyssey_DisabledLandforms",
        "Odyssey_DisabledTileMutators", "Odyssey_DisabledBiomeVariants", ExcludedFromLandforms, ExcludedFromTransitions,
    ];

    private static readonly string[] Flags =
    [
        "EnableExperimentalLandforms", "EnableLandformScaling", "EnableCellFinderOptimization",
        "UnidirectionalBiomeTransitions", "DisableBiomeTransitionPostProcessing",
    ];

    // The others change only what a player sees, or a developer's quick test, and stay each player's own.
    private static readonly string[] PersonalFlags =
    [
        "EnableGodMode", "IgnoreWorldTileReqInGodMode", "ShowWorldTileDebugInfo", "ShowTileMutatorContentSourceLabel",
        "DevQuickTestOverrideEnabled",
    ];

    private static readonly string[] PersonalNumbers = ["MaxLandformSearchRadius", "DevQuickTestOverrideMapSize"];

    private static readonly string[] PersonalTexts = ["DevQuickTestOverrideBiome", "DevQuickTestOverrideLandform"];

    private const string ExcludedFromLandforms = "BiomesExcludedFromLandforms";
    private const string ExcludedFromTransitions = "BiomesExcludedFromTransitions";
    private const string AnimalDensity = "AnimalDensityFactorForSecludedAreas";

    private static SyncedModSettings _synced;
    private static Type _settingsType;
    private static AccessTools.FieldRef<object> _liveSettings;
    private static FastInvokeHandler _drawSettings;
    private static FastInvokeHandler _applyExclusions;

    // The settings the window draws in a multiplayer game, so that nothing else ever reads a change that is not made,
    // or a list while the window changes it: Map Preview computes tiles on threads of its own.
    private static object _draft;
    private static object _draftSession;
    private static Action<object, object>[] _copyPersonal;

    [ThreadStatic]
    private static bool _drawing;

    private static Func<BiomeDef, object> _biomeProperties;
    private static AccessTools.FieldRef<object, bool> _allowLandforms;
    private static AccessTools.FieldRef<object, bool> _allowTransitions;
    private static AccessTools.FieldRef<object, List<string>> _excludedFromLandforms;
    private static AccessTools.FieldRef<object, List<string>> _excludedFromTransitions;

    private static Action _refreshCustomization;
    private static Action _notifyWorldChanged;
    private static bool _refreshPending;
    private static AccessTools.FieldRef<Tile> _rockCacheTile;

    public GeologicalLandforms(ModContentPack mod)
    {
        // The mod's own loader brings in its code, which may be after compat.
        LongEventHandler.ExecuteWhenFinished(() => LatePatch(mod));
    }

    private static void LatePatch(ModContentPack mod)
    {
        var modType = AccessTools.TypeByName("GeologicalLandforms.GeologicalLandformsMod");
        _settingsType = AccessTools.TypeByName("GeologicalLandforms.GeologicalLandformsSettings");
        _liveSettings = AccessTools.StaticFieldRefAccess<object>(AccessTools.DeclaredField(modType, "Settings"));
        _drawSettings = MethodInvoker.GetHandler(
            AccessTools.Method(_settingsType, nameof(Mod.DoSettingsWindowContents)));
        _applyExclusions = MethodInvoker.GetHandler(AccessTools.DeclaredMethod(_settingsType, "ApplyExclusions"));
        _copyPersonal =
        [
            .. PersonalFlags.Select(CopyValue<bool>), .. PersonalNumbers.Select(CopyValue<int>),
            .. PersonalTexts.Select(CopyValue<string>),
        ];

        _biomeProperties = AccessTools.MethodDelegate<Func<BiomeDef, object>>(
            AccessTools.DeclaredMethod("GeologicalLandforms.ExtensionUtils:Properties", [typeof(BiomeDef)]));
        var biomeProperties = AccessTools.TypeByName("GeologicalLandforms.BiomeProperties");
        _allowLandforms = AccessTools.FieldRefAccess<bool>(biomeProperties, "allowLandformsByUser");
        _allowTransitions = AccessTools.FieldRefAccess<bool>(biomeProperties, "allowBiomeTransitionsByUser");
        _excludedFromLandforms = EntryValue<List<string>>(ExcludedFromLandforms);
        _excludedFromTransitions = EntryValue<List<string>>(ExcludedFromTransitions);

        var refreshCustomization =
            AccessTools.DeclaredMethod("GeologicalLandforms.TileMutatorsCustomization:RefreshCustomization");
        var notifyWorldChanged = AccessTools.DeclaredMethod("MapPreview.MapPreviewAPI:NotifyWorldChanged");
        _refreshCustomization = AccessTools.MethodDelegate<Action>(refreshCustomization);
        _notifyWorldChanged = AccessTools.MethodDelegate<Action>(notifyWorldChanged);
        _rockCacheTile = AccessTools.StaticFieldRefAccess<Tile>(
            AccessTools.DeclaredField("GeologicalLandforms.Patches.Patch_RimWorld_World:_rockCacheTile"));

        _synced = SyncedModSettings.RegisterShared(mod, modType, SharedSettings(() => _liveSettings()),
            SharedSettings(Draft), SettingsInstalled, RecalculatePathCosts);

        // After the helper's prefix on the same method, which puts the values to show in the draft.
        Patch(AccessTools.DeclaredMethod(modType, nameof(Mod.DoSettingsWindowContents)), nameof(PreDrawWindow));
        Patch(refreshCustomization, nameof(NotDrawing));
        Patch(notifyWorldChanged, nameof(NotDrawing));
        Patch(AccessTools.DeclaredMethod(typeof(Dialog_MessageBox), nameof(Dialog_MessageBox.CreateConfirmation),
            [typeof(TaggedString), typeof(Action), typeof(bool), typeof(string), typeof(WindowLayer)]),
            nameof(PreConfirmReset));

        MpCompat.harmony.Patch(
            AccessTools.DeclaredMethod(typeof(Dialog_ModSettings), nameof(Dialog_ModSettings.PreClose)),
            postfix: new HarmonyMethod(typeof(GeologicalLandforms), nameof(PostCloseWindow)));

        // After the mod's own prefix, which starts its cache of the world's tiles, and before the game computes the
        // path costs, which depend on their landforms.
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(World), nameof(World.FinalizeInit)),
            prefix: new HarmonyMethod(typeof(GeologicalLandforms), nameof(PreWorldFinalizeInit))
            {
                priority = Priority.Low,
            });
    }

    private static void Patch(MethodInfo method, string prefix)
    {
        MpCompat.harmony.Patch(method, prefix: new HarmonyMethod(typeof(GeologicalLandforms), prefix));
    }

    #region Settings

    private static SyncedModSettings.Setting[] SharedSettings(Func<object> settings)
    {
        var animalDensity = EntryValue<float>(AnimalDensity);
        return
        [
            .. Lists.Select(name =>
            {
                var value = EntryValue<List<string>>(name);
                return new SyncedModSettings.ListSetting(name, () => ref value(settings()));
            }),
            .. Flags.Select(name =>
            {
                var value = EntryValue<bool>(name);
                return new SyncedModSettings.Setting<bool>(name, () => ref value(settings()));
            }),
            // The window's slider keeps it within these limits each time it draws.
            new SyncedModSettings.Setting<float>(AnimalDensity, () => ref animalDensity(settings()),
                (a, b) => Mathf.Clamp(a, 0.25f, 0.75f) == Mathf.Clamp(b, 0.25f, 0.75f)),
        ];
    }

    // The value of an entry of the mod's settings, in the settings object it is given.
    private static AccessTools.FieldRef<object, T> EntryValue<T>(string name)
    {
        var field = AccessTools.DeclaredField(_settingsType, name);
        var entry = AccessTools.FieldRefAccess<object, object>(field);
        var value = AccessTools.FieldRefAccess<object, T>(AccessTools.Field(field.FieldType, "Value"));
        return settings => ref value(entry(settings));
    }

    private static Action<object, object> CopyValue<T>(string name)
    {
        var value = EntryValue<T>(name);
        return (from, to) => value(to) = value(from);
    }

    private static void CopyPersonal(object from, object to)
    {
        foreach (var copy in _copyPersonal)
        {
            copy(from, to);
        }
    }

    // One for each game, with this player's own options: a new one has the mod's defaults.
    private static object Draft()
    {
        if (_draft == null || !ReferenceEquals(_draftSession, SyncedModSettings.Session))
        {
            _draft = Activator.CreateInstance(_settingsType);
            _draftSession = SyncedModSettings.Session;
            CopyPersonal(_liveSettings(), _draft);
        }

        return _draft;
    }

    #endregion

    #region Effects

    // Not the path costs: they also depend on the season, so every peer must compute them in the same tick.
    private static void SettingsInstalled()
    {
        ApplyBiomeFlags();
        // The mod keeps the rock types of the last tile asked about, which depend on its biome variants, separately for
        // each thread. The main thread's are enough: another one that generates a map, as for the labyrinth of an
        // abductor obelisk, is new each time and starts without any.
        _rockCacheTile() = null;
        if (Find.World != null && Find.World.grid?.Surface == null)
        {
            _refreshPending = true;
            return;
        }

        RefreshTiles();
    }

    private static void RefreshTiles()
    {
        _refreshPending = false;
        _refreshCustomization();
        _notifyWorldChanged();
    }

    private static void PreWorldFinalizeInit()
    {
        if (_refreshPending)
        {
            RefreshTiles();
        }
    }

    // A landform makes an impassable tile passable. This also makes the game forget which tiles can be reached.
    private static void RecalculatePathCosts()
    {
        Find.World.pathGrid.RecalculateLayerPerceivedPathCosts(Find.WorldGrid.Surface);
    }

    // Whether any flag was not what the settings say.
    private static bool ApplyBiomeFlags()
    {
        var settings = _liveSettings();
        var noLandforms = _excludedFromLandforms(settings);
        var noTransitions = _excludedFromTransitions(settings);
        var changed = false;
        foreach (var biome in DefDatabase<BiomeDef>.AllDefsListForReading)
        {
            var properties = _biomeProperties(biome);
            var landforms = !noLandforms.Contains(biome.defName);
            var transitions = !noTransitions.Contains(biome.defName);
            changed |= _allowLandforms(properties) != landforms || _allowTransitions(properties) != transitions;
            _allowLandforms(properties) = landforms;
            _allowTransitions(properties) = transitions;
        }

        return changed;
    }

    #endregion

    #region Window

    private static bool PreDrawWindow(Rect inRect)
    {
        if (!_synced.OwnsWindow)
        {
            return true;
        }

        var draft = Draft();
        // Its menus change it between two draws.
        CopyPersonal(draft, _liveSettings());
        _drawing = true;
        try
        {
            _drawSettings(draft, inRect);
        }
        finally
        {
            // The biome tab writes the biomes' flags itself. A preview may have been computed with them.
            var changed = ApplyBiomeFlags();
            _drawing = false;
            if (changed)
            {
                _notifyWorldChanged();
            }
        }

        CopyPersonal(draft, _liveSettings());
        return false;
    }

    // The window's menus may have changed it after the last draw.
    private static void PostCloseWindow()
    {
        if (_draft != null && ReferenceEquals(_draftSession, SyncedModSettings.Session))
        {
            CopyPersonal(_draft, _liveSettings());
        }
    }

    // The window applies its changes at once. Here they are not made yet.
    private static bool NotDrawing()
    {
        return !_drawing;
    }

    // "Reset all" also resets the custom landforms, which are files of each player's own.
    private static bool PreConfirmReset(ref TaggedString text, ref Action confirmedAct, ref Dialog_MessageBox __result)
    {
        if (!_drawing || confirmedAct == null || !ReferenceEquals(confirmedAct.Target, _draft)
            || confirmedAct.Method.Name != "ResetAll")
        {
            return true;
        }

        if (!_synced.CanChangeShared)
        {
            __result = new Dialog_MessageBox(_synced.RefusalText());
            return false;
        }

        var session = SyncedModSettings.Session;
        text = "MpCompatGeologicalLandformsReset".Translate();
        confirmedAct = () => ResetShared(session);
        return true;
    }

    private static void ResetShared(object session)
    {
        // Another game may have been loaded while the dialog was open.
        if (session == null || !ReferenceEquals(session, SyncedModSettings.Session))
        {
            return;
        }

        var defaults = Activator.CreateInstance(_settingsType);
        _applyExclusions(defaults, false, true);
        _synced.ReplaceShared(SharedSettings(() => defaults).Select(s => s.Read()).ToArray());
    }

    #endregion
}
