using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Realistic Rooms Rewritten by Lucifer</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2558042766"/>
[MpCompatFor("lucifer.realisticrooms")]
internal class RealisticRooms
{
    // The beauty the mod gives dirt and sand, with its filth tweak and without.
    private const float TweakedFilthBeauty = -4f;
    private const float FilthBeauty = -12f;

    // The label of each stage of the Space stat the mod sets, and the setting with its least space.
    private static readonly (string Label, string Setting)[] SpaceSettings =
    [
        ("rather tight", "minSpaceRatherTight"),
        ("average-sized", "minSpaceAverageSized"),
        ("somewhat spacious", "minSpaceSomewhatSpacious"),
        ("quite spacious", "minSpaceQuiteSpacious"),
        ("very spacious", "minSpaceVerySpacious"),
        ("extremely spacious", "minSpaceExtremelySpacious"),
    ];

    private static SyncedModSettings _synced;
    private static Type _modType;
    private static AccessTools.FieldRef<object, object> _modSettings;
    private static object _settings;
    private static AccessTools.FieldRef<object, float>[] _minSpace;
    private static AccessTools.FieldRef<object, bool> _filthTweak;
    private static int _filthSetting;

    // What the mod's ApplySettings writes, found once: it looks its defs up each time, too slow for a colony switch.
    private static RoomStatScoreStage[] _spaceStages;
    private static StatModifier _dirtBeauty;
    private static StatModifier _sandBeauty;

    // Whether each map's rooms were last computed with the filth tweak. A map not in it has rooms computed with values
    // that are not known, such as before the game was hosted.
    private static ConditionalWeakTable<Map, StrongBox<bool>> _roomFilth = new();

    // The same for what each pawn sees.
    private static ConditionalWeakTable<Need_Beauty, StrongBox<bool>> _pawnFilth = new();

    public RealisticRooms(ModContentPack mod)
    {
        // The mod writes its settings, each player's own, into the defs of the Space stat and of two filths.
        _modType = AccessTools.TypeByName("RealisticRoomsRewritten.RealisticRoomsMod");
        var settings = AccessTools.TypeByName("RealisticRoomsRewritten.RealisticRoomsSettings");
        _modSettings = AccessTools.FieldRefAccess<object>(_modType, "settings");
        _minSpace = SpaceSettings.Select(s => AccessTools.FieldRefAccess<float>(settings, s.Setting)).ToArray();
        _filthTweak = AccessTools.FieldRefAccess<bool>(settings, "filthTweakEnabled");
        _filthSetting = SpaceSettings.Length;
        _synced = SyncedModSettings.Register(mod, _modType,
        [
            .. SpaceSettings.Select((s, i) => (SyncedModSettings.Setting)new SyncedModSettings.Setting<float>(s.Setting,
                () => ref _minSpace[i](ModSettings()))),
            new SyncedModSettings.Setting<bool>("filthTweakEnabled", () => ref _filthTweak(ModSettings())),
        ], installedChanged: UpdateDefs);

        LongEventHandler.ExecuteWhenFinished(LatePatch);

        // A room keeps its beauty and what follows from it until something in it changes, and the interface may be the
        // first to ask, on one peer only. So it is computed with the values of the map's colony, whoever asks, and
        // computed again once those are others.
        Patch(typeof(RoomStatWorker_Beauty), nameof(RoomStatWorker_Beauty.GetScore), nameof(PreRoomBeauty),
            nameof(RestoreFilthBeauty));
        Patch(typeof(Room), nameof(Room.GetStat), nameof(PreReadRoom));
        Patch(typeof(Room), nameof(Room.GetRoomRoleIfBuildingPlaced), nameof(PreReadRoom));
        MpCompat.harmony.Patch(AccessTools.DeclaredPropertyGetter(typeof(Room), nameof(Room.Role)),
            prefix: new HarmonyMethod(typeof(RealisticRooms), nameof(PreReadRoom)));

        // A pawn sees filth as their own colony does. The game keeps what a pawn sees for the rest of the tick; it is
        // dropped only if the colony has another value for filth by then, such as after a change made while paused.
        Patch(typeof(Need_Beauty), nameof(Need_Beauty.CurrentInstantBeauty), nameof(PrePawnBeauty),
            nameof(RestoreFilthBeauty));
        MpCompat.harmony.Patch(
            AccessTools.DeclaredPropertyGetter(typeof(Need_Beauty), nameof(Need_Beauty.CurInstantLevel)),
            prefix: new HarmonyMethod(typeof(RealisticRooms), nameof(PrePawnBeautyLevel)));
    }

    // Once the defs are loaded: the class looks them up as soon as it is touched.
    private static void LatePatch()
    {
        // The settings window applies what it shows on every draw, which here may be a change not made yet.
        MpCompat.harmony.Patch(
            AccessTools.DeclaredMethod("RealisticRoomsRewritten.RealisticRoomsModOnStartup:ApplySettings"),
            prefix: new HarmonyMethod(typeof(RealisticRooms), nameof(PreApplySettings)));
    }

    private static void Patch(Type type, string method, string prefix, string finalizer = null)
    {
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(type, method),
            prefix: new HarmonyMethod(typeof(RealisticRooms), prefix),
            finalizer: finalizer == null ? null : new HarmonyMethod(typeof(RealisticRooms), finalizer));
    }

    // Looked up on first use: the mod may load after compat.
    private static object ModSettings()
    {
        return _settings ??= _modSettings(LoadedModManager.GetMod(_modType));
    }

    #region Defs

    private static bool PreApplySettings()
    {
        return !_synced.IsActive;
    }

    private static void UpdateDefs()
    {
        if (_spaceStages == null)
        {
            _dirtBeauty = BeautyOf("Filth_Dirt");
            _sandBeauty = BeautyOf("Filth_Sand");
            var stages = RoomStatDefOf.Space.scoreStages;
            _spaceStages = SpaceSettings
                .Select(s => stages.FirstOrDefault(stage => stage.untranslatedLabel == s.Label)).ToArray();
        }

        var settings = ModSettings();
        for (var i = 0; i < _spaceStages.Length; i++)
        {
            if (_spaceStages[i] != null)
            {
                _spaceStages[i].minScore = _minSpace[i](settings);
            }
        }

        SetFilthBeauty(_filthTweak(settings));
        if (!_synced.IsActive)
        {
            // The game is over, and its rooms with it.
            _roomFilth = new ConditionalWeakTable<Map, StrongBox<bool>>();
            _pawnFilth = new ConditionalWeakTable<Need_Beauty, StrongBox<bool>>();
        }
    }

    // The mod has added it at startup to a filth that had none.
    private static StatModifier BeautyOf(string filth)
    {
        return DefDatabase<ThingDef>.GetNamed(filth).statBases.First(s => s.stat == StatDefOf.Beauty);
    }

    private static void SetFilthBeauty(bool tweaked)
    {
        var beauty = tweaked ? TweakedFilthBeauty : FilthBeauty;
        _dirtBeauty.value = beauty;
        _sandBeauty.value = beauty;
    }

    #endregion

    #region Rooms and pawns

    // The colony a map belongs to; null, which has the host's settings, for a map of no colony's.
    private static Faction ColonyOf(Map map)
    {
        return map?.ParentFaction is { IsPlayer: true } faction ? faction : null;
    }

    // The colony whose values a pawn sees by: their own, or that of the map they are on.
    private static Faction ColonyOf(Pawn pawn)
    {
        return pawn.Faction is { IsPlayer: true } faction ? faction : ColonyOf(pawn.MapHeld);
    }

    private static bool FilthTweakOf(Faction colony)
    {
        return _synced.ValueOf<bool>(colony, _filthSetting);
    }

    private static void PreReadRoom(Room __instance)
    {
        // A room taken off its map has none.
        if (!_synced.IsActive || __instance.Map is not { } map)
        {
            return;
        }

        var tweaked = FilthTweakOf(ColonyOf(map));
        if (_roomFilth.TryGetValue(map, out var computed))
        {
            if (computed.Value == tweaked)
            {
                return;
            }

            computed.Value = tweaked;
        }
        else
        {
            _roomFilth.Add(map, new StrongBox<bool>(tweaked));
        }

        // Noted first: computing a room asks for its stats again, which must not start over.
        var rooms = map.regionGrid.AllRooms;
        for (var i = 0; i < rooms.Count; i++)
        {
            // This does nothing but have the room computed again when it is next asked.
            rooms[i].Notify_BedTypeChanged();
        }
    }

    private static void PreRoomBeauty(Room room, out (float Dirt, float Sand)? __state)
    {
        __state = null;
        if (_synced.IsActive)
        {
            __state = UseFilthBeautyOf(ColonyOf(room.Map));
        }
    }

    private static void PrePawnBeauty(Pawn ___pawn, out (float Dirt, float Sand)? __state)
    {
        __state = null;
        if (_synced.IsActive)
        {
            __state = UseFilthBeautyOf(ColonyOf(___pawn));
        }
    }

    // Returns what to put back.
    private static (float Dirt, float Sand) UseFilthBeautyOf(Faction colony)
    {
        var before = (_dirtBeauty.value, _sandBeauty.value);
        SetFilthBeauty(FilthTweakOf(colony));
        return before;
    }

    // A finalizer, so the active colony's values come back even if the game's method throws.
    private static void RestoreFilthBeauty((float Dirt, float Sand)? __state)
    {
        if (__state is { } before)
        {
            _dirtBeauty.value = before.Dirt;
            _sandBeauty.value = before.Sand;
        }
    }

    private static void PrePawnBeautyLevel(Need_Beauty __instance, Pawn ___pawn, ref int ___lastInstantBeautyCheckTick)
    {
        if (!_synced.IsActive)
        {
            return;
        }

        var tweaked = FilthTweakOf(ColonyOf(___pawn));
        if (_pawnFilth.TryGetValue(__instance, out var computed))
        {
            if (computed.Value == tweaked)
            {
                return;
            }

            computed.Value = tweaked;
        }
        else
        {
            _pawnFilth.Add(__instance, new StrongBox<bool>(tweaked));
        }

        ___lastInstantBeautyCheckTick = -1;
    }

    #endregion
}
