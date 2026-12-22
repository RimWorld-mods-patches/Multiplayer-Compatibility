using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat;

/// <summary>[PL] Trading Spot by ProgrammerLily, a continuation of Kiame Vivacity's Trading Spot</summary>
/// <see href="https://github.com/sam2332/rimworld-tradingspot"/>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3507108484"/>
[MpCompatFor("tradingpost.programmerlily.com")]
public class TradingSpot
{
    private const string SpotDefName = "TradingSpot";

    private static Type _spotType;

    private static Type _modType;
    private static AccessTools.FieldRef<object, object> _modSettings;
    private static AccessTools.FieldRef<object, bool> _visitorsGoToTradeSpot;
    private static AccessTools.FieldRef<object, bool> _requiresWorkToPlace;
    private static object _settings;
    private static Action _applyWorkSetting;
    private static ThingDef _spotDef;
    private static StatModifier _workToBuild;

    public TradingSpot(ModContentPack mod)
    {
        // The mod keeps one spot per map: a new spot's constructor destroys the old one on Find.CurrentMap, the map
        // the local player views, not the one the spot is built on. In multiplayer the constructor looks at no map,
        // and once the new spot spawns, the old one on its own map is destroyed.
        _spotType = AccessTools.TypeByName("TradingSpot.TradingSpot");
        MpCompat.harmony.Patch(AccessTools.DeclaredConstructor(_spotType, []),
            transpiler: new HarmonyMethod(typeof(TradingSpot), nameof(NoViewedMapInMultiplayer)));

        // The spot does not override SpawnSetup, so this patches Building's, for every building; the postfix
        // returns at once for any other.
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Building), nameof(Building.SpawnSetup)),
            postfix: new HarmonyMethod(typeof(TradingSpot), nameof(ReplaceSpotOnOwnMap)));

        // Both settings are read from each player's own file: one in the spot's tick, the other through the work to
        // build in the spot's def.
        _modType = AccessTools.TypeByName("TradingSpot.SettingsController");
        var settings = AccessTools.TypeByName("TradingSpot.Settings");
        _modSettings = AccessTools.FieldRefAccess<object>(_modType, "settings");
        _visitorsGoToTradeSpot = AccessTools.FieldRefAccess<bool>(settings, "VisitorsGoToTradeSpot");
        _requiresWorkToPlace = AccessTools.FieldRefAccess<bool>(settings, "RequiresWorkToPlace");
        SyncedModSettings.Register(mod, _modType,
        [
            new SyncedModSettings.Setting<bool>("VisitorsGoToTradeSpot",
                () => ref _visitorsGoToTradeSpot(ModSettings())),
            new SyncedModSettings.Setting<bool>("RequiresWorkToPlace", () => ref _requiresWorkToPlace(ModSettings())),
        ], installedChanged: ApplyWorkSetting);
    }

    // Looked up on first use: the mod may load after compat.
    private static object ModSettings()
    {
        return _settings ??= _modSettings(LoadedModManager.GetMod(_modType));
    }

    // The mod writes the setting into the spot's def itself, but only at startup, on load and as its settings window
    // closes.
    private static void ApplyWorkSetting()
    {
        if (_applyWorkSetting == null)
        {
            _applyWorkSetting = AccessTools.MethodDelegate<Action>(
                AccessTools.DeclaredMethod(ModSettings().GetType(), "ApplyWorkSetting"), ModSettings());
            _spotDef = DefDatabase<ThingDef>.GetNamed(SpotDefName);
            _workToBuild = _spotDef.statBases.First(s => s.stat == StatDefOf.WorkToBuild);
        }

        var before = _workToBuild.value;
        _applyWorkSetting();
        // Null while a game loads.
        var maps = Current.Game?.Maps;
        if (_workToBuild.value == before || maps == null)
        {
            return;
        }

        // The game takes this stat for one that never changes and keeps the first number it gets for each building for
        // good: a spot that stands already would keep its old work after a change, or another colony's.
        for (var i = 0; i < maps.Count; i++)
        {
            var spots = maps[i].listerThings.ThingsOfDef(_spotDef);
            for (var j = 0; j < spots.Count; j++)
            {
                StatDefOf.WorkToBuild.Worker.ClearCacheForThing(spots[j]);
            }
        }
    }

    // A constructor runs inside the tick or a command, where each player views their own map, and when a game
    // loads: in multiplayer it gets no map, so it destroys nothing.
    private static Map CurrentMapOutsideMultiplayer(Game game)
    {
        return MP.IsInMultiplayer ? null : game.CurrentMap;
    }

    private static IEnumerable<CodeInstruction> NoViewedMapInMultiplayer(IEnumerable<CodeInstruction> instr,
        MethodBase baseMethod)
    {
        var target = AccessTools.DeclaredPropertyGetter(typeof(Game), nameof(Game.CurrentMap));
        var replacement = MpMethodUtil.MethodOf(CurrentMapOutsideMultiplayer);
        var replacedCount = 0;

        foreach (var ci in instr)
        {
            if (ci.Calls(target))
            {
                ci.opcode = OpCodes.Call;
                ci.operand = replacement;
                replacedCount++;
            }

            yield return ci;
        }

        // Once for the null check and once for the map's buildings.
        const int expected = 2;
        if (replacedCount != expected)
        {
            Log.Warning("Patched incorrect number of Game.CurrentMap calls "
                + $"(patched {replacedCount}, expected {expected}) "
                + $"for method {baseMethod.DeclaringType?.Name}:{baseMethod.Name}");
        }
    }

    private static void ReplaceSpotOnOwnMap(Building __instance, Map map, bool respawningAfterLoad)
    {
        if (!MP.IsInMultiplayer || respawningAfterLoad || __instance.GetType() != _spotType)
        {
            return;
        }

        // The new spot is already listed among the map's buildings.
        var old = map.listerBuildings.allBuildingsColonist
            .FirstOrDefault(b => b != __instance && b.def.defName == SpotDefName);
        if (old == null)
        {
            return;
        }

        old.Destroy();
        Messages.Message("TradingSpot.AlreadyOnMap".Translate(), MessageTypeDefOf.NegativeEvent);
    }
}
