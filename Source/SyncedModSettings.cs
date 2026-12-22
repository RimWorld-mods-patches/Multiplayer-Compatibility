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
/// the colony being simulated. Players get their own values back when they leave.
/// </summary>
internal sealed class SyncedModSettings
{
    private const string SaveNode = "mpCompatModSettings";
    private const int SaveVersion = 1;
    private const string DefaultOwner = "default";
    private const char KeySeparator = '|';

    private static readonly List<SyncedModSettings> Mods = [];

    // Multiplayer's world component whose game the values below belong to; null outside multiplayer. Loading a game,
    // which Multiplayer also does for every joining player, replaces it.
    private static object _worldComp;

    // The saved text of every value, those of mods that are not loaded included.
    private static SortedDictionary<string, string> _saved = new(StringComparer.Ordinal);

    private static AccessTools.FieldRef<object, Faction> _spectatorFaction;
    private static FastInvokeHandler _isReplay;

    private readonly string _modId;
    private readonly Type _modType;
    private readonly Setting[] _settings;
    private readonly Action<Mod> _fieldsChanged;
    private readonly Action _installedChanged;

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

    private SyncedModSettings(string modId, Type modType, Setting[] settings, Action<Mod> fieldsChanged,
        Action installedChanged)
    {
        _modId = modId;
        _modType = modType;
        _settings = settings;
        _fieldsChanged = fieldsChanged;
        _installedChanged = installedChanged;
        _shown = new object[settings.Length];
    }

    /// <summary>
    /// Takes over the given settings of a mod, which must be all it saves: its settings file is not written during a
    /// multiplayer game.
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
    /// <returns>The mod's settings, to read a colony's values from.</returns>
    public static SyncedModSettings Register(ModContentPack content, Type modType, Setting[] settings,
        Action<Mod> fieldsChanged = null, Action installedChanged = null)
    {
        if (Mods.Count == 0)
        {
            PatchMultiplayer();
        }

        var id = content.ModMetaData.PackageIdNonUnique.ToLowerInvariant();
        var mod = new SyncedModSettings(id, modType, settings, fieldsChanged, installedChanged);
        Mods.Add(mod);
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(modType, nameof(Mod.DoSettingsWindowContents)),
            prefix: new HarmonyMethod(typeof(SyncedModSettings), nameof(PreDraw)),
            finalizer: new HarmonyMethod(typeof(SyncedModSettings), nameof(PostDraw)));
        return mod;
    }

    /// <summary>Whether a multiplayer game with values for the mod is running, so that its fields hold a colony's.</summary>
    public bool IsActive => _default != null;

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
            prefix: new HarmonyMethod(typeof(SyncedModSettings), nameof(PreWriteModSettings)));

        MP.RegisterSyncMethod(typeof(SyncedModSettings), nameof(ChangeSettings));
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
        if (ReferenceEquals(__instance, _worldComp))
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
        if (_worldComp == null || faction == null)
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
                mod.WriteFields(record);
                mod._installedChanged?.Invoke();
            }
        }
    }

    // A colony with no record of its own, such as one created later, has the default.
    private object[] RecordOf(int colony)
    {
        return _colonies.TryGetValue(colony, out var record) ? record : _default;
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
        if (!ReferenceEquals(worldComp, _worldComp))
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
            if (ReferenceEquals(__instance, _worldComp))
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
        _worldComp = worldComp;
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
            if (!(bool)_isReplay(null))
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
        if (_default == null)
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
        _worldComp = null;
        _saved.Clear();
        foreach (var mod in Mods)
        {
            var personal = mod._personal;
            mod._personal = null;
            mod._default = null;
            mod._colonies.Clear();
            mod._installed = null;
            mod._edits.Clear();
            if (personal != null)
            {
                mod.RestorePersonal(personal);
            }
        }
    }

    private void RestorePersonal(object[] personal)
    {
        WriteFields(personal);
        _fieldsChanged?.Invoke(LoadedModManager.GetMod(_modType));
        _installedChanged?.Invoke();
    }

    // The settings window writes the settings as it closes. During the game the fields hold a colony's values, which
    // must not reach the player's own file.
    private static bool PreWriteModSettings(ModSettings settings)
    {
        var mod = ModOf(settings?.Mod);
        if (mod?._default == null)
        {
            return true;
        }

        mod.SendEdits(Find.FactionManager.OfPlayer);
        return false;
    }

    private static SyncedModSettings ModOf(Mod mod)
    {
        return mod == null ? null : Mods.FirstOrDefault(m => m._modType == mod.GetType());
    }

    #endregion

    #region Settings window

    // The window shows, and changes, this player's colony's values with the changes they made that have not taken
    // effect yet.
    private static void PreDraw(Mod __instance, out SyncedModSettings __state)
    {
        var mod = ModOf(__instance);
        __state = mod?._default == null || mod._installed == null ? null : mod;
        if (__state == null)
        {
            return;
        }

        var colony = Find.FactionManager.OfPlayer.loadID;
        var record = mod.RecordOf(colony);
        mod._edits.TryGetValue(colony, out var edits);
        for (var i = 0; i < mod._settings.Length; i++)
        {
            mod._shown[i] = edits == null ? record[i] : edits[i].Shown(record[i]);
        }

        mod.WriteFields(mod._shown);
        mod._fieldsChanged?.Invoke(__instance);
    }

    // A finalizer, so the colony's values come back even if the window throws; its changes are then dropped, and the
    // exception goes on.
    private static void PostDraw(Mod __instance, SyncedModSettings __state, Exception __exception)
    {
        if (__state == null)
        {
            return;
        }

        var faction = Find.FactionManager.OfPlayer;
        try
        {
            if (__exception == null)
            {
                __state.ReadEdits(faction);
            }
        }
        finally
        {
            // Always, as the window wrote the fields without Install knowing.
            __state.WriteFields(__state._installed);
            __state._fieldsChanged?.Invoke(__instance);
        }

        // A slider's drag is one change, sent when it ends.
        if (__exception == null && !IsMouseHeld())
        {
            __state.SendEdits(faction);
        }
    }

    private static bool IsMouseHeld()
    {
        return Input.GetMouseButton(0);
    }

    private void ReadEdits(Faction faction)
    {
        // A spectator has no colony whose settings to change.
        if (faction == _spectatorFaction(_worldComp))
        {
            return;
        }

        var record = RecordOf(faction.loadID);
        for (var i = 0; i < _settings.Length; i++)
        {
            var setting = _settings[i];
            if (setting.Holds(_shown[i]))
            {
                continue;
            }

            if (!_edits.TryGetValue(faction.loadID, out var edits))
            {
                edits = _settings.Select(_ => new Edit()).ToArray();
                _edits[faction.loadID] = edits;
            }

            // Back at what the game has, or will have once the last change sent lands: nothing is left to send.
            var edit = edits[i];
            edit.HasDraft = !setting.Holds(edit.Waiting ? edit.Sent : record[i]);
            edit.Draft = edit.HasDraft ? setting.Read() : null;
        }
    }

    private void SendEdits(Faction faction)
    {
        if (!MP.InInterface || !_edits.TryGetValue(faction.loadID, out var edits) || !edits.Any(e => e.HasDraft))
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

        ChangeSettings(_modId, names.ToArray(), values.ToArray(), token);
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

        if (mod._edits.TryGetValue(faction.loadID, out var edits))
        {
            foreach (var edit in edits)
            {
                edit.Landed(token);
            }
        }

        if (faction == _spectatorFaction(_worldComp) || !mod.TryChange(mod.RecordOf(faction.loadID), names, values,
                out var record))
        {
            Log.Warning($"MPCompat :: Refused a change to the settings of {modId}");
            return;
        }

        mod._colonies[faction.loadID] = record;
        // The active colony is not always switched for the command, so nothing else may put the new values in place.
        Install(faction);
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
}
