using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Compat;

/// <summary>
/// Makes some of a mod's settings part of a multiplayer game rather than of each player's settings file. The values are
/// saved with the game, each colony has its own, and a change in the mod's settings window is a synced command. The mod's
/// own code is left alone: its settings fields follow Multiplayer's faction switches, so they always hold the values of
/// the colony being simulated. Players get their own values back when they leave. Settings of the world rather than of
/// a colony are shared: the game has one set of values, which only the host changes.
/// </summary>
internal sealed class SyncedModSettings
{
    private const string SaveNode = "mpCompatModSettings";
    private const int SaveVersion = 1;
    private const string DefaultOwner = "default";
    private const char KeySeparator = '|';

    // The key of the changes to shared settings, which follow no colony.
    private const int SharedEdits = -1;

    private static readonly List<SyncedModSettings> Mods = [];

    // The saved text of every value, those of mods that are not loaded included.
    private static readonly SortedDictionary<string, string> _saved = new(StringComparer.Ordinal);

    private static AccessTools.FieldRef<object, Faction> _spectatorFaction;
    private static FastInvokeHandler _isReplay;

    private readonly string _modId;
    private readonly Type _modType;
    private readonly Setting[] _settings;

    // What the settings window reads and writes: the same settings, or those of a copy made for the window.
    private readonly Setting[] _windowSettings;
    private readonly bool _shared;
    private readonly Func<bool> _savesOther;
    private readonly Action<Mod> _fieldsChanged;
    private readonly Action _installedChanged;
    private readonly Action _sharedChanged;
    private readonly Action<Faction> _changed;

    // What the fields held before the game's values replaced them: this player's own settings.
    private object[] _personal;

    // The host's settings when the game was first hosted, for every colony that has changed none; null while the game
    // has no values for this mod. A record is never modified, only replaced.
    private object[] _default;
    private readonly Dictionary<int, object[]> _colonies = [];

    // The record the fields hold.
    private object[] _installed;

    // This player's changes that have not taken effect yet, by colony, one for each setting.
    private readonly Dictionary<int, Edit[]> _edits = [];
    private readonly object[] _shown;

    // Whether this player changed shared settings without being allowed to, and was not told yet.
    private bool _refused;

    private SyncedModSettings(string modId, Type modType, Setting[] settings, Setting[] windowSettings, bool shared,
        Func<bool> savesOther, Action<Mod> fieldsChanged, Action installedChanged, Action sharedChanged,
        Action<Faction> changed)
    {
        _modId = modId;
        _modType = modType;
        _settings = settings;
        _windowSettings = windowSettings ?? settings;
        _shared = shared;
        _savesOther = savesOther;
        _fieldsChanged = fieldsChanged;
        _installedChanged = installedChanged;
        _sharedChanged = sharedChanged;
        _changed = changed;
        _shown = new object[settings.Length];
    }

    /// <summary>
    /// Takes over the given settings of a mod, which must be all it saves: its settings file is not written during a
    /// multiplayer game, except for <paramref name="savesOther"/>.
    /// </summary>
    /// <param name="content">The mod.</param>
    /// <param name="modType">Its Mod class, whose settings window changes the settings.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="fieldsChanged">
    /// Brings what the Mod class derives from the fields for its window up to date, after the fields changed around a
    /// draw of the window or on leaving the game.
    /// </param>
    /// <param name="installedChanged">
    /// Brings what the game derives from the fields, such as a def's value, up to date, after the active colony's values
    /// replaced others or on leaving the game. It does not run around a draw of the window, whose fields may hold a
    /// change that is not made yet. It runs on colony switches, inside the tick, so it must be cheap.
    /// </param>
    /// <param name="savesOther">
    /// Whether the mod is writing its file for something else it keeps there, which stays each player's own. The file is
    /// then written, with the player's own values of the given settings. Only for what a player would miss: a file that
    /// differs from the host's makes Multiplayer stop the player's next join to ask about it.
    /// </param>
    /// <param name="changed">
    /// Runs once when a colony's change takes effect, in its command, so on every peer in the same tick, with the
    /// colony. For what the game made from the old values, such as a building that copied one.
    /// </param>
    /// <returns>The mod's settings, to read a colony's values from.</returns>
    public static SyncedModSettings Register(ModContentPack content, Type modType, Setting[] settings,
        Action<Mod> fieldsChanged = null, Action installedChanged = null, Func<bool> savesOther = null,
        Action<Faction> changed = null)
    {
        return Register(content, modType, settings, null, false, savesOther, fieldsChanged, installedChanged, null,
            changed);
    }

    /// <summary>
    /// Takes over the given settings of a mod for the whole game: it has one set of values, which only the host
    /// changes. Anyone else who tries is told so, and sees the game's values again. The other settings the mod saves
    /// stay each player's own, but a change to them is not written during a multiplayer game either.
    /// </summary>
    /// <param name="content">The mod.</param>
    /// <param name="modType">Its Mod class, whose settings window changes the settings.</param>
    /// <param name="settings">The settings, as the game reads them. The window must not write these.</param>
    /// <param name="windowSettings">
    /// The same settings in the same order, in a copy that the window draws while <see cref="OwnsWindow"/>.
    /// </param>
    /// <param name="installedChanged">
    /// Brings what the game derives from the settings up to date, after the game's values replaced others or on leaving
    /// the game. It must not change anything that depends on when it runs, as it does not run on every peer at once.
    /// </param>
    /// <param name="changed">
    /// Runs after that when the host's change takes effect, in its command, so on every peer in the same tick.
    /// </param>
    /// <returns>The mod's settings.</returns>
    public static SyncedModSettings RegisterShared(ModContentPack content, Type modType, Setting[] settings,
        Setting[] windowSettings, Action installedChanged, Action changed)
    {
        return Register(content, modType, settings, windowSettings, true, null, null, installedChanged, changed);
    }

    /// <summary>
    /// Takes over settings that have no Mod class, with a window and a file of their own. The caller wraps whatever
    /// changes them in <see cref="BeginEdit"/> and <see cref="EndEdit"/>, and whatever writes the file in
    /// <see cref="BeginWrite"/> and <see cref="EndWrite"/>.
    /// </summary>
    /// <param name="content">The mod.</param>
    /// <param name="settings">The settings, as the game reads them.</param>
    /// <param name="windowSettings">
    /// The same settings in the same order, for those whose value the window changes in place; it then needs a copy.
    /// </param>
    /// <returns>The mod's settings.</returns>
    public static SyncedModSettings RegisterWithoutMod(ModContentPack content, Setting[] settings,
        Setting[] windowSettings = null)
    {
        return Register(content, null, settings, windowSettings, false, null, null, null, null);
    }

    private static SyncedModSettings Register(ModContentPack content, Type modType, Setting[] settings,
        Setting[] windowSettings, bool shared, Func<bool> savesOther, Action<Mod> fieldsChanged,
        Action installedChanged, Action sharedChanged, Action<Faction> changed = null)
    {
        if (Mods.Count == 0)
        {
            PatchMultiplayer();
        }

        var id = content.ModMetaData.PackageIdNonUnique.ToLowerInvariant();
        var mod = new SyncedModSettings(id, modType, settings, windowSettings, shared, savesOther, fieldsChanged,
            installedChanged, sharedChanged, changed);
        Mods.Add(mod);
        if (modType == null)
        {
            return mod;
        }

        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(modType, nameof(Mod.DoSettingsWindowContents)),
            prefix: new HarmonyMethod(typeof(SyncedModSettings), nameof(PreDraw)),
            finalizer: new HarmonyMethod(typeof(SyncedModSettings), nameof(PostDraw)));
        return mod;
    }

    /// <summary>Whether a multiplayer game with values for the mod is running, so that its fields hold a colony's.</summary>
    public bool IsActive => _default != null;

    /// <summary>
    /// The multiplayer game being played, for telling it from another one: Multiplayer's world component, whose game the
    /// values belong to. Null outside multiplayer. Loading a game, which Multiplayer also does for every joining player,
    /// replaces it.
    /// </summary>
    public static object Session { get; private set; }

    /// <summary>
    /// Whether the settings window must draw its copy of shared settings: in every multiplayer game, one without values
    /// included, where nobody may change them.
    /// </summary>
    public bool OwnsWindow => _shared && Session != null;

    /// <summary>Whether this player may change the shared settings.</summary>
    public bool CanChangeShared => _default != null && MP.IsHosting;

    /// <summary>
    /// A colony's value for the setting at the index it was registered at, whichever colony is active; the host's
    /// settings' when the colony is null. Only while <see cref="IsActive"/>.
    /// </summary>
    public T ValueOf<T>(Faction colony, int setting)
    {
        return (T)(colony == null ? _default : RecordOf(colony.loadID))[setting];
    }

    private static void PatchMultiplayer()
    {
        const string client = "Multiplayer.Client.";
        var worldComp = AccessTools.TypeByName(client + "MultiplayerWorldComp");
        _spectatorFaction = AccessTools.FieldRefAccess<Faction>(worldComp, "spectatorFaction");
        _isReplay = MethodInvoker.GetHandler(
            AccessTools.PropertyGetter(AccessTools.TypeByName(client + "Multiplayer"), "IsReplay"));

        // Every way Multiplayer changes the active colony. Push and Pop alone do so while a new colony is created.
        Patch(worldComp, "SetFaction", nameof(PostSetFaction));
        Patch(client + "FactionContext", "Push", nameof(PostFactionContextChanged));
        Patch(client + "FactionContext", "Pop", nameof(PostFactionContextChanged));

        Patch(worldComp, "ExposeData", nameof(PostExposeData));
        // Hosting calls this before it makes the snapshot that everyone loads.
        Patch(client + "HostUtil", "SetGameState", nameof(PostStartHosting));
        Patch(client + "Multiplayer", "StopMultiplayer", nameof(PostStopMultiplayer));
        MpCompat.harmony.Patch(
            AccessTools.DeclaredMethod(typeof(LoadedModManager), nameof(LoadedModManager.WriteModSettings)),
            prefix: new HarmonyMethod(typeof(SyncedModSettings), nameof(PreWriteModSettings)),
            finalizer: new HarmonyMethod(typeof(SyncedModSettings), nameof(PostWriteModSettings)));

        MP.RegisterSyncMethod(typeof(SyncedModSettings), nameof(ChangeSettings));
        MP.RegisterSyncMethod(typeof(SyncedModSettings), nameof(ChangeSharedSettings)).SetHostOnly();
    }

    private static void Patch(string type, string method, string postfix)
    {
        Patch(AccessTools.TypeByName(type), method, postfix);
    }

    private static void Patch(Type type, string method, string postfix)
    {
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(type, method),
            postfix: new HarmonyMethod(typeof(SyncedModSettings), postfix));
    }

    #region Active colony

    private static void PostSetFaction(object __instance, Faction faction)
    {
        if (ReferenceEquals(__instance, Session))
        {
            Install(faction);
        }
    }

    // Null when the active colony did not change.
    private static void PostFactionContextChanged(Faction __result)
    {
        Install(__result);
    }

    // Runs several times for each pawn's tick, so it must stay cheap: it returns once the record is the one in place.
    private static void Install(Faction faction)
    {
        if (Session == null || faction == null)
        {
            return;
        }

        for (var i = 0; i < Mods.Count; i++)
        {
            var mod = Mods[i];
            if (mod._default == null)
            {
                continue;
            }

            var record = mod.RecordOf(faction.loadID);
            if (!ReferenceEquals(record, mod._installed))
            {
                mod._installed = record;
                mod.InstallFields(record);
                mod._installedChanged?.Invoke();
            }
        }
    }

    // A colony with no record of its own, such as one created later, has the default. So has every one for shared
    // settings, which keep no colony's record.
    private object[] RecordOf(int colony)
    {
        return _colonies.TryGetValue(colony, out var record) ? record : _default;
    }

    // For the game, which only reads the fields. Everything else gets a copy, so that a change cannot reach a record.
    private void InstallFields(object[] record)
    {
        for (var i = 0; i < _settings.Length; i++)
        {
            _settings[i].Install(record[i]);
        }
    }

    private void WriteFields(object[] values)
    {
        for (var i = 0; i < _settings.Length; i++)
        {
            _settings[i].Write(values[i]);
        }
    }

    #endregion

    #region Game start, save and end

    private static void PostStartHosting()
    {
        var multiplayer = AccessTools.TypeByName("Multiplayer.Client.Multiplayer");
        var game = AccessTools.DeclaredField(multiplayer, "game").GetValue(null);
        var worldComp = AccessTools.Field(game.GetType(), "worldComp").GetValue(game);
        // A save hosted again was loaded as a replay, with the values saved in it.
        if (!ReferenceEquals(worldComp, Session))
        {
            Begin(worldComp);
        }

        foreach (var mod in Mods)
        {
            // Saved values win over the host's own; the host's fill in what the save does not have.
            if (mod._default == null)
            {
                mod.ReadSaved(mod._personal);
            }
        }

        Install(Find.FactionManager.OfPlayer);
    }

    private static void PostExposeData(object __instance)
    {
        if (Scribe.mode == LoadSaveMode.Saving)
        {
            if (ReferenceEquals(__instance, Session))
            {
                Save();
            }
        }
        else if (Scribe.mode == LoadSaveMode.LoadingVars)
        {
            Begin(__instance);
            Load();
            // The faction manager is loaded already, and the maps load next.
            Install(Find.FactionManager.OfPlayer);
        }
    }

    private static void Begin(object worldComp)
    {
        Session = worldComp;
        _saved.Clear();
        foreach (var mod in Mods)
        {
            // Only once: when Multiplayer reloads its game, the fields hold a colony's values.
            mod._personal ??= mod._settings.Select(s => s.Read()).ToArray();
            mod._default = null;
            mod._colonies.Clear();
            mod._installed = null;
        }
    }

    // Plain keys and values, so that a game without this mod ignores them.
    private static void Save()
    {
        foreach (var mod in Mods)
        {
            mod.WriteSaved();
        }

        var version = SaveVersion;
        var keys = _saved.Keys.ToList();
        var values = _saved.Values.ToList();
        ExposeNode(ref version, ref keys, ref values);
    }

    private static void Load()
    {
        var version = 0;
        List<string> keys = null, values = null;
        ExposeNode(ref version, ref keys, ref values);
        if (version > SaveVersion)
        {
            Log.Error($"MPCompat :: The game's mod settings were saved by a newer version ({version}); they are ignored");
        }
        else if (keys != null && values != null && keys.Count == values.Count)
        {
            for (var i = 0; i < keys.Count; i++)
            {
                _saved[keys[i]] = values[i];
            }
        }

        foreach (var mod in Mods)
        {
            mod.ReadSaved(null);
            if (mod._default != null)
            {
                continue;
            }

            // The fields may still hold values of the game loaded before this one.
            mod.RestorePersonal(mod._personal);
            // A replay gets the missing values if it is hosted. A player who joins cannot: their own settings may
            // differ from the other players'.
            if ((bool)_isReplay(null))
            {
                continue;
            }

            if (mod._shared)
            {
                Log.Error($"MPCompat :: The game has no settings for {mod._modId}, and no host to give it theirs: "
                    + "every player keeps their own, which nobody can change here, and different ones desync");
            }
            else
            {
                Log.Warning($"MPCompat :: The game has no settings for {mod._modId}: every player uses their own, "
                    + "and different ones desync");
            }
        }
    }

    private static void ExposeNode(ref int version, ref List<string> keys, ref List<string> values)
    {
        if (!Scribe.EnterNode(SaveNode))
        {
            return;
        }

        try
        {
            Scribe_Values.Look(ref version, "version");
            Scribe_Collections.Look(ref keys, "keys", LookMode.Value);
            Scribe_Collections.Look(ref values, "values", LookMode.Value);
        }
        finally
        {
            Scribe.ExitNode();
        }
    }

    private void WriteSaved()
    {
        if (_default == null)
        {
            return;
        }

        var prefix = _modId + KeySeparator;
        foreach (var key in _saved.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _saved.Remove(key);
        }

        WriteRecord(DefaultOwner, _default);
        foreach (var (colony, record) in _colonies)
        {
            WriteRecord(colony.ToString(CultureInfo.InvariantCulture), record);
        }
    }

    private void WriteRecord(string owner, object[] record)
    {
        for (var i = 0; i < _settings.Length; i++)
        {
            _saved[SaveKey(owner, _settings[i])] = _settings[i].ToText(record[i]);
        }
    }

    // Leaves the mod without values when the save has no complete default and nothing fills it in.
    private void ReadSaved(object[] fallback)
    {
        _default = ReadRecord(DefaultOwner, fallback);
        if (_default == null || _shared)
        {
            return;
        }

        foreach (var key in _saved.Keys)
        {
            var parts = key.Split(KeySeparator);
            if (parts.Length == 3 && parts[0] == _modId
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var colony)
                && !_colonies.ContainsKey(colony))
            {
                _colonies[colony] = ReadRecord(parts[1], _default);
            }
        }
    }

    private object[] ReadRecord(string owner, object[] fallback)
    {
        var record = new object[_settings.Length];
        for (var i = 0; i < _settings.Length; i++)
        {
            if (_saved.TryGetValue(SaveKey(owner, _settings[i]), out var text)
                && _settings[i].TryParse(text, out var value))
            {
                record[i] = value;
            }
            else if (fallback != null)
            {
                record[i] = fallback[i];
            }
            else
            {
                return null;
            }
        }

        return record;
    }

    private string SaveKey(string owner, Setting setting)
    {
        return _modId + KeySeparator + owner + KeySeparator + setting.Name;
    }

    // Multiplayer has no game any more here, so this uses nothing of it.
    private static void PostStopMultiplayer()
    {
        Session = null;
        _saved.Clear();
        foreach (var mod in Mods)
        {
            var personal = mod._personal;
            mod._personal = null;
            mod._default = null;
            mod._colonies.Clear();
            mod._installed = null;
            mod._edits.Clear();
            mod._refused = false;
            if (personal != null)
            {
                mod.RestorePersonal(personal);
            }
        }
    }

    private void RestorePersonal(object[] personal)
    {
        WriteFields(personal);
        FieldsChanged();
        _installedChanged?.Invoke();
    }

    // The settings window writes the settings as it closes, and a mod may do so at any time. During the game the fields
    // hold a colony's values, which must not reach the player's own file. It is written only for what else a mod keeps
    // there, and then with the player's values.
    private static bool PreWriteModSettings(ModSettings settings, out (SyncedModSettings Mod, object[] Fields)? __state)
    {
        __state = null;
        var mod = ModOf(settings?.Mod);
        if (mod?._default == null)
        {
            return mod?.OwnsWindow != true;
        }

        mod.SendEdits();
        if (mod._savesOther?.Invoke() != true)
        {
            return false;
        }

        __state = (mod, mod.BeginWrite());
        return true;
    }

    // A finalizer, so the fields get their values back even if the file can't be written.
    private static void PostWriteModSettings((SyncedModSettings Mod, object[] Fields)? __state)
    {
        if (__state is var (mod, fields))
        {
            mod.EndWrite(fields);
        }
    }

    /// <summary>
    /// Puts the player's own values in place while their settings file is written. Always followed by
    /// <see cref="EndWrite"/>.
    /// </summary>
    /// <returns>What the fields held; null outside a game with values for the mod, which needs nothing done.</returns>
    public object[] BeginWrite()
    {
        if (_default == null)
        {
            return null;
        }

        // Not simply the colony's values: a window that is drawing may hold a change that was not read yet.
        var fields = _settings.Select(s => s.Read()).ToArray();
        WriteFields(_personal);
        return fields;
    }

    /// <summary>Puts back what the fields held before <see cref="BeginWrite"/>.</summary>
    /// <param name="fields">What that returned.</param>
    public void EndWrite(object[] fields)
    {
        if (fields != null)
        {
            WriteFields(fields);
        }
    }

    private static SyncedModSettings ModOf(Mod mod)
    {
        return mod == null ? null : Mods.FirstOrDefault(m => m._modType == mod.GetType());
    }

    #endregion

    #region Settings window

    // The window shows, and changes, this player's colony's values, or the game's shared ones, with the changes they
    // made that have not taken effect yet. Shared settings the game has no values for are shown as they are.
    private static void PreDraw(Mod __instance, out SyncedModSettings __state)
    {
        var mod = ModOf(__instance);
        __state = mod?.BeginEdit() == true ? mod : null;
    }

    // A finalizer, so the colony's values come back even if the window throws; its changes are then dropped, and the
    // exception goes on.
    private static void PostDraw(SyncedModSettings __state, Exception __exception)
    {
        __state?.EndEdit(__exception == null);
    }

    /// <summary>
    /// Puts the values this player sees in place, for something of the interface that may change them. Always followed
    /// by <see cref="EndEdit"/> if it returns true.
    /// </summary>
    /// <returns>Whether it did; false outside a game with values for the mod, where the fields are the player's.</returns>
    public bool BeginEdit()
    {
        if (_installed == null && !OwnsWindow)
        {
            return false;
        }

        var faction = Find.FactionManager.OfPlayer;
        var record = _default == null ? null : RecordOf(faction.loadID);
        _edits.TryGetValue(EditsKey(faction), out var edits);
        for (var i = 0; i < _settings.Length; i++)
        {
            var current = record == null ? _settings[i].Read() : record[i];
            _shown[i] = edits == null ? current : edits[i].Shown(current);
            _windowSettings[i].Write(_shown[i]);
        }

        FieldsChanged();
        return true;
    }

    /// <summary>Takes this player's changes since <see cref="BeginEdit"/>, and puts the colony's values back.</summary>
    /// <param name="keep">Whether to keep the changes; not after an exception.</param>
    public void EndEdit(bool keep)
    {
        try
        {
            if (keep)
            {
                ReadEdits(Find.FactionManager.OfPlayer);
            }
        }
        finally
        {
            // Always, as the window wrote the fields without Install knowing. Nothing else reads a window's own copy.
            if (!_shared)
            {
                InstallFields(_installed);
                FieldsChanged();
            }
        }

        // A slider's drag is one change, sent when it ends.
        if (keep && !IsMouseHeld())
        {
            SendEdits();
            TellRefused();
        }
    }

    private void FieldsChanged()
    {
        _fieldsChanged?.Invoke(LoadedModManager.GetMod(_modType));
    }

    private int EditsKey(Faction faction)
    {
        return _shared ? SharedEdits : faction.loadID;
    }

    private void TellRefused()
    {
        if (_refused)
        {
            _refused = false;
            Messages.Message(RefusalText(), MessageTypeDefOf.RejectInput, false);
        }
    }

    /// <summary>Why this player cannot change the shared settings.</summary>
    public string RefusalText()
    {
        return (_default == null ? "MpCompatSharedSettingsMissing" : "MpCompatSharedSettingsHostOnly")
            .Translate(LoadedModManager.GetMod(_modType).SettingsCategory());
    }

    /// <summary>
    /// The host's change of every shared setting at once, sent now. It replaces the changes that have not been sent,
    /// and comes after those that have.
    /// </summary>
    /// <param name="values">The new values, in the order the settings were registered in.</param>
    public void ReplaceShared(object[] values)
    {
        if (!_shared || !CanChangeShared)
        {
            return;
        }

        var edits = EditsOf(SharedEdits);
        for (var i = 0; i < edits.Length; i++)
        {
            edits[i].Draft = values[i];
            edits[i].HasDraft = true;
        }

        SendEdits();
    }

    private Edit[] EditsOf(int key)
    {
        if (!_edits.TryGetValue(key, out var edits))
        {
            edits = _settings.Select(_ => new Edit()).ToArray();
            _edits[key] = edits;
        }

        return edits;
    }

    private static bool IsMouseHeld()
    {
        return Input.GetMouseButton(0);
    }

    private void ReadEdits(Faction faction)
    {
        if (_shared && !CanChangeShared)
        {
            _refused |= Enumerable.Range(0, _settings.Length).Any(i => !_windowSettings[i].Holds(_shown[i]));
            return;
        }

        // A spectator has no colony whose settings to change.
        if (!_shared && faction == _spectatorFaction(Session))
        {
            return;
        }

        var record = RecordOf(faction.loadID);
        for (var i = 0; i < _settings.Length; i++)
        {
            var setting = _windowSettings[i];
            if (setting.Holds(_shown[i]))
            {
                continue;
            }

            var edits = EditsOf(EditsKey(faction));

            // Back at what the game has, or will have once the last change sent lands: nothing is left to send.
            var edit = edits[i];
            edit.HasDraft = !setting.Holds(edit.Waiting ? edit.Sent : record[i]);
            edit.Draft = edit.HasDraft ? setting.Read() : null;
        }
    }

    /// <summary>Sends this player's changes that were not sent yet, if there are any.</summary>
    public void SendEdits()
    {
        if (!MP.InInterface || _default == null
            || !_edits.TryGetValue(EditsKey(Find.FactionManager.OfPlayer), out var edits) || !edits.Any(e => e.HasDraft))
        {
            return;
        }

        // Only this player knows it, so the command clears no one else's edits. Asking Multiplayer who sent the command
        // would not do: while a client catches up, it does not say.
        var token = Guid.NewGuid().ToString("N");
        var names = new List<string>();
        var values = new List<string>();
        for (var i = 0; i < edits.Length; i++)
        {
            var edit = edits[i];
            if (edit.HasDraft)
            {
                names.Add(_settings[i].Name);
                values.Add(_settings[i].ToText(edit.Draft));
                edit.Send(token);
            }
        }

        if (_shared)
        {
            ChangeSharedSettings(_modId, names.ToArray(), values.ToArray(), token);
        }
        else
        {
            ChangeSettings(_modId, names.ToArray(), values.ToArray(), token);
        }
    }

    // The synced command. It changes the settings of the colony whose player sent it, which Multiplayer makes the
    // active one while it runs.
    private static void ChangeSettings(string modId, string[] names, string[] values, string token)
    {
        var faction = Find.FactionManager.OfPlayer;
        var mod = Mods.FirstOrDefault(m => m._modId == modId);
        if (mod?._default == null)
        {
            return;
        }

        mod.EditsLanded(mod.EditsKey(faction), token);
        if (mod._shared || faction == _spectatorFaction(Session)
            || !mod.TryChange(mod.RecordOf(faction.loadID), names, values, out var record))
        {
            Log.Warning($"MPCompat :: Refused a change to the settings of {modId}");
            return;
        }

        mod._colonies[faction.loadID] = record;
        // The active colony is not always switched for the command, so nothing else may put the new values in place.
        Install(faction);
        mod._changed?.Invoke(faction);
    }

    // The synced command for shared settings, which the server takes from the host only.
    private static void ChangeSharedSettings(string modId, string[] names, string[] values, string token)
    {
        var mod = Mods.FirstOrDefault(m => m._modId == modId);
        if (mod?._default == null)
        {
            return;
        }

        mod.EditsLanded(SharedEdits, token);
        if (!mod._shared || !mod.TryChange(mod._default, names, values, out var record))
        {
            Log.Warning($"MPCompat :: Refused a change to the shared settings of {modId}");
            return;
        }

        mod._default = record;
        Install(Find.FactionManager.OfPlayer);
        mod._sharedChanged?.Invoke();
    }

    private void EditsLanded(int key, string token)
    {
        if (_edits.TryGetValue(key, out var edits))
        {
            foreach (var edit in edits)
            {
                edit.Landed(token);
            }
        }
    }

    // A changed copy of the record; false, changing nothing, if any part of the change is not valid.
    private bool TryChange(object[] current, string[] names, string[] values, out object[] record)
    {
        record = (object[])current.Clone();
        if (names == null || values == null || names.Length != values.Length)
        {
            return false;
        }

        for (var i = 0; i < names.Length; i++)
        {
            var index = Array.FindIndex(_settings, s => s.Name == names[i]);
            if (index < 0 || !_settings[index].TryParse(values[i], out var value))
            {
                return false;
            }

            record[index] = value;
        }

        return true;
    }

    // A player's change to one setting: a draft until it is sent, then waiting until its command has run.
    private sealed class Edit
    {
        private string _token;

        public bool HasDraft { get; set; }

        public object Draft { get; set; }

        public bool Waiting { get; private set; }

        public object Sent { get; private set; }

        public object Shown(object current)
        {
            return HasDraft ? Draft : Waiting ? Sent : current;
        }

        public void Send(string token)
        {
            Sent = Draft;
            Waiting = true;
            _token = token;
            Draft = null;
            HasDraft = false;
        }

        // A change sent since then still waits for its own command.
        public void Landed(string token)
        {
            if (Waiting && _token == token)
            {
                Waiting = false;
                Sent = null;
            }
        }
    }

    #endregion

    /// <summary>One setting: a field of the mod's settings.</summary>
    internal abstract class Setting(string name)
    {
        /// <summary>Its name in saves and commands.</summary>
        public string Name { get; } = name;

        public abstract object Read();

        public abstract void Write(object value);

        /// <summary>
        /// Writes a colony's value for the game, which only reads it, so the field may share it with the record. It runs
        /// on colony switches, inside the tick, so it must be cheap.
        /// </summary>
        public virtual void Install(object value)
        {
            Write(value);
        }

        /// <summary>Whether the field holds this value, or one the player cannot tell from it.</summary>
        public abstract bool Holds(object value);

        public abstract string ToText(object value);

        public abstract bool TryParse(string text, out object value);
    }

    /// <summary>A setting of type bool, int or float, or of an enum type over int, read as an int.</summary>
    /// <param name="name">Its name in saves and commands.</param>
    /// <param name="field">The field.</param>
    /// <param name="same">
    /// Whether two values are the same to the settings window, if that is not when they are equal: a window that rounds
    /// a value each time it draws has not changed it.
    /// </param>
    /// <param name="valid">Whether the mod takes a value from a save or a command, if it does not take them all.</param>
    internal sealed class Setting<T>(string name, AccessTools.FieldRef<T> field, Func<T, T, bool> same = null,
        Func<T, bool> valid = null)
        : Setting(name) where T : struct, IConvertible
    {
        private readonly Func<T, T, bool> _same = same ?? EqualityComparer<T>.Default.Equals;

        public override object Read()
        {
            return field();
        }

        public override void Write(object value)
        {
            field() = (T)value;
        }

        public override bool Holds(object value)
        {
            return _same(field(), (T)value);
        }

        // The invariant text of a float is the shortest that reads back as the same number.
        public override string ToText(object value)
        {
            return ((T)value).ToString(CultureInfo.InvariantCulture);
        }

        public override bool TryParse(string text, out object value)
        {
            value = null;
            if (typeof(T) == typeof(bool) && bool.TryParse(text, out var flag))
            {
                value = flag;
            }
            else if (typeof(T) == typeof(int)
                && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
            {
                value = number;
            }
            else if (typeof(T) == typeof(float)
                && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real)
                && float.IsFinite(real))
            {
                value = real;
            }

            if (value != null && valid != null && !valid((T)value))
            {
                value = null;
            }

            return value != null;
        }
    }

    /// <summary>A setting that is a list of names whose order does not matter, read as a list of its own.</summary>
    /// <param name="name">Its name in saves and commands.</param>
    /// <param name="field">The field. It gets a new list each time, as others may be reading the one it has.</param>
    internal sealed class ListSetting(string name, AccessTools.FieldRef<List<string>> field) : Setting(name)
    {
        public override object Read()
        {
            return new List<string>(field());
        }

        public override void Write(object value)
        {
            field() = new List<string>((List<string>)value);
        }

        public override bool Holds(object value)
        {
            return new HashSet<string>(field()).SetEquals((List<string>)value);
        }

        public override string ToText(object value)
        {
            return NamesToText((List<string>)value);
        }

        public override bool TryParse(string text, out object value)
        {
            var parsed = TryParseNames(text, out var names);
            value = names;
            return parsed;
        }

        // The number of names comes first, so that no list is an empty text, which a save may read back as none.
        internal static string NamesToText(IEnumerable<string> value)
        {
            var names = value.Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
            return names.Count.ToString(CultureInfo.InvariantCulture) + ":"
                + string.Join(",", names.Select(Uri.EscapeDataString));
        }

        internal static bool TryParseNames(string text, out List<string> value)
        {
            value = null;
            var start = text?.IndexOf(':') ?? -1;
            if (start < 0 || !int.TryParse(text.Substring(0, start), NumberStyles.None, CultureInfo.InvariantCulture,
                    out var count))
            {
                return false;
            }

            var names = count == 0 && start == text.Length - 1
                ? []
                : text.Substring(start + 1).Split(',').Select(Uri.UnescapeDataString).ToList();
            if (names.Count != count)
            {
                return false;
            }

            value = names;
            return true;
        }
    }

    /// <summary>A setting that is a set of defs.</summary>
    /// <param name="name">Its name in saves and commands.</param>
    /// <param name="field">The field. The window gets a new set each time, as it changes the one it has.</param>
    internal sealed class DefSetSetting<T>(string name, AccessTools.FieldRef<HashSet<T>> field) : Setting(name)
        where T : Def, new()
    {
        public override object Read()
        {
            return new HashSet<T>(field());
        }

        public override void Write(object value)
        {
            field() = new HashSet<T>((HashSet<T>)value);
        }

        public override void Install(object value)
        {
            field() = (HashSet<T>)value;
        }

        public override bool Holds(object value)
        {
            return field().SetEquals((HashSet<T>)value);
        }

        public override string ToText(object value)
        {
            return ListSetting.NamesToText(((HashSet<T>)value).Where(d => d != null).Select(d => d.defName));
        }

        // A def that is gone, with the mod it came from, is left out.
        public override bool TryParse(string text, out object value)
        {
            var parsed = ListSetting.TryParseNames(text, out var names);
            value = parsed
                ? names.Select(DefDatabase<T>.GetNamedSilentFail).Where(d => d != null).ToHashSet()
                : null;
            return parsed;
        }
    }

    /// <summary>A setting that is a curve.</summary>
    /// <param name="name">Its name in saves and commands.</param>
    /// <param name="field">The field. The window gets a new curve each time, as it changes the one it has.</param>
    internal sealed class CurveSetting(string name, AccessTools.FieldRef<SimpleCurve> field) : Setting(name)
    {
        public override object Read()
        {
            return new SimpleCurve(field().Points);
        }

        public override void Write(object value)
        {
            field() = new SimpleCurve(((SimpleCurve)value).Points);
        }

        public override void Install(object value)
        {
            field() = (SimpleCurve)value;
        }

        public override bool Holds(object value)
        {
            return SamePoints(field().Points, ((SimpleCurve)value).Points);
        }

        public override string ToText(object value)
        {
            return string.Join(";", ((SimpleCurve)value).Points.Select(p =>
                p.x.ToString(CultureInfo.InvariantCulture) + "," + p.y.ToString(CultureInfo.InvariantCulture)));
        }

        // A curve needs a point to have a value anywhere.
        public override bool TryParse(string text, out object value)
        {
            value = null;
            var points = new List<CurvePoint>();
            foreach (var point in (text ?? "").Split(';'))
            {
                var parts = point.Split(',');
                if (parts.Length != 2 || !TryParseFinite(parts[0], out var x) || !TryParseFinite(parts[1], out var y))
                {
                    return false;
                }

                points.Add(new CurvePoint(x, y));
            }

            value = new SimpleCurve(points);
            return true;
        }

        internal static bool SamePoints(IEnumerable<CurvePoint> one, IEnumerable<CurvePoint> other)
        {
            return one.Select(p => p.Loc).SequenceEqual(other.Select(p => p.Loc));
        }

        private static bool TryParseFinite(string text, out float value)
        {
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
        }
    }
}
