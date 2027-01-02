using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using HarmonyLib;
using Verse;

namespace Multiplayer.Compat;

/// <summary>
/// <see cref="SyncedModSettings"/> for a mod that keeps its settings in HugsLib's setting handles. HugsLib draws one
/// window for all its mods and writes them all to one file, without the game's Mod class.
/// </summary>
internal static class SyncedHugsLibSettings
{
    private const string Settings = "HugsLib.Settings.";

    private static readonly Dictionary<string, SyncedModSettings> _packs = [];

    // What the file has for a mod whose window was used in a multiplayer game, from before that.
    private static readonly Dictionary<SyncedModSettings, XElement> _files = [];

    private static AccessTools.FieldRef<object, object> _windowPack;
    private static Func<object, string> _packId;
    private static Func<object, object> _handlePack;
    private static FastInvokeHandler _handles, _setUnsaved, _writeXml;

    // The window's boxes, which keep a text of their own for each handle.
    private static AccessTools.FieldRef<object, IDictionary> _windowBoxes;
    private static AccessTools.FieldRef<object, string> _boxText;
    private static AccessTools.FieldRef<object, bool> _boxInUse, _boxInvalid;
    private static FastInvokeHandler _valueType, _valueText;

    /// <summary>
    /// Takes over the given settings of a mod. The others stay each player's own, but a change to them is not written
    /// during a multiplayer game either: a file that differs from the host's stops the player's next join.
    /// </summary>
    /// <param name="content">The mod.</param>
    /// <param name="packId">Its ModIdentifier for HugsLib.</param>
    /// <param name="settings">The settings, see <see cref="ValueOf{T}"/>.</param>
    /// <param name="windowSettings">As in <see cref="SyncedModSettings.RegisterWithoutMod"/>.</param>
    public static void Register(ModContentPack content, string packId, SyncedModSettings.Setting[] settings,
        SyncedModSettings.Setting[] windowSettings = null)
    {
        if (_packs.Count == 0)
        {
            PatchHugsLib();
        }

        _packs[packId] = SyncedModSettings.RegisterWithoutMod(content, settings, windowSettings);
    }

    /// <summary>
    /// The value of the handle in a static field. The mod may make the handle later, when the defs are loaded. Writing
    /// the value tells no one, so a colony switch marks nothing as changed by the player.
    /// </summary>
    /// <param name="handle">The static field that holds the handle.</param>
    /// <typeparam name="T">The value's type, or object.</typeparam>
    public static AccessTools.FieldRef<T> ValueOf<T>(FieldInfo handle)
    {
        var value = AccessTools.FieldRefAccess<T>(handle.FieldType, "_value");
        object instance = null;
        return () => ref value(instance ??= handle.GetValue(null));
    }

    private static void PatchHugsLib()
    {
        var window = AccessTools.TypeByName(Settings + "Dialog_ModSettings");
        var pack = AccessTools.TypeByName(Settings + "ModSettingsPack");
        var handle = AccessTools.TypeByName(Settings + "SettingHandle");
        _windowPack = AccessTools.FieldRefAccess<object>(window, "currentPack");
        var packId = MethodInvoker.GetHandler(AccessTools.DeclaredPropertyGetter(pack, "ModId"));
        _packId = p => (string)packId(p);
        var handlePack = MethodInvoker.GetHandler(AccessTools.DeclaredPropertyGetter(handle, "ParentPack"));
        _handlePack = h => handlePack(h);
        _handles = MethodInvoker.GetHandler(AccessTools.DeclaredPropertyGetter(pack, "Handles"));
        _setUnsaved = MethodInvoker.GetHandler(AccessTools.DeclaredPropertySetter(handle, "HasUnsavedChanges"));
        _writeXml = MethodInvoker.GetHandler(AccessTools.DeclaredMethod(pack, "WriteXml"));
        var box = AccessTools.Inner(window, "HandleControlInfo");
        _windowBoxes = AccessTools.FieldRefAccess<IDictionary>(window, "handleControlInfo");
        _boxText = AccessTools.FieldRefAccess<string>(box, "InputValue");
        _boxInUse = AccessTools.FieldRefAccess<bool>(box, "ValidationScheduled");
        _boxInvalid = AccessTools.FieldRefAccess<bool>(box, "BadInput");
        _valueType = MethodInvoker.GetHandler(AccessTools.DeclaredPropertyGetter(handle, "ValueType"));
        _valueText = MethodInvoker.GetHandler(AccessTools.DeclaredPropertyGetter(handle, "StringValue"));

        Patch(window, "DoWindowContents", nameof(PreDraw), nameof(PostEdit));
        // The reset buttons act from a menu and from a message box, after the window was drawn.
        Patch(window, "ResetSettingHandles", nameof(PreReset), nameof(PostEdit));
        Patch(window, "PostClose", nameof(PreClose), null);
        Patch(pack, "WriteXml", nameof(PreWrite), nameof(PostWrite));
    }

    private static void Patch(Type type, string method, string prefix, string finalizer)
    {
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(type, method),
            prefix: new HarmonyMethod(typeof(SyncedHugsLibSettings), prefix),
            finalizer: finalizer == null ? null : new HarmonyMethod(typeof(SyncedHugsLibSettings), finalizer));
    }

    private static SyncedModSettings ModOf(object pack)
    {
        return pack != null && _packs.TryGetValue(_packId(pack), out var mod) ? mod : null;
    }

    private static void PreDraw(object __instance, out SyncedModSettings __state)
    {
        var pack = _windowPack(__instance);
        var mod = ModOf(pack);
        KeepFile(mod, pack);
        __state = mod?.BeginEdit() == true ? mod : null;
        if (__state != null)
        {
            RefreshBoxes(__instance);
        }
    }

    // Another player's change does not reach the boxes. One with the old number would send it back once this player
    // clicks into it and leaves, even without typing.
    private static void RefreshBoxes(object window)
    {
        foreach (DictionaryEntry entry in _windowBoxes(window))
        {
            if (((Type)_valueType(entry.Key)).IsPrimitive && !_boxInUse(entry.Value) && !_boxInvalid(entry.Value))
            {
                _boxText(entry.Value) = (string)_valueText(entry.Key);
            }
        }
    }

    // All handles of one reset belong to the window's mod.
    private static void PreReset(object[] resetHandles, out SyncedModSettings __state)
    {
        var handle = resetHandles.FirstOrDefault(h => h != null);
        var mod = handle == null ? null : ModOf(_handlePack(handle));
        __state = mod?.BeginEdit() == true ? mod : null;
    }

    // A finalizer, so the colony's values come back even if HugsLib throws.
    private static void PostEdit(SyncedModSettings __state, Exception __exception)
    {
        __state?.EndEdit(__exception == null);
    }

    private static void PreClose(object __instance)
    {
        ModOf(_windowPack(__instance))?.SendEdits();
    }

    // Before the window can change anything.
    private static void KeepFile(SyncedModSettings mod, object pack)
    {
        if (mod?.IsActive == true && !_files.ContainsKey(mod))
        {
            var file = new XElement("settings");
            _writeXml(pack, file);
            _files[mod] = file;
        }
        else if (mod?.IsActive == false)
        {
            _files.Remove(mod);
        }
    }

    // HugsLib writes the settings of all its mods whenever one of them changed.
    private static bool PreWrite(object __instance, XElement xml, out (SyncedModSettings Mod, object[] Fields) __state)
    {
        var mod = ModOf(__instance);
        __state = (mod, null);
        if (mod?.IsActive == true && _files.TryGetValue(mod, out var file))
        {
            xml.Add(file.Elements());
            foreach (var handle in (IEnumerable)_handles(__instance))
            {
                _setUnsaved(handle, false);
            }

            return false;
        }

        __state = (mod, mod?.BeginWrite());
        return true;
    }

    private static void PostWrite((SyncedModSettings Mod, object[] Fields) __state)
    {
        __state.Mod?.EndWrite(__state.Fields);
    }
}
