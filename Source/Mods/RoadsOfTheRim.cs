using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Compat;

/// <summary>
/// Roads of the Rim (Continued) by Loconeko, continued by Mlie. The construction menu and the choice of tiles stay with
/// the player who plans a road; the site, its road, each leg and the end of the planning are synced commands. A command
/// never starts or stops a player's targeting, so several players can plan at once.
/// </summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2280318231"/>
/// <see href="https://github.com/emipa606/RoadsOfTheRim"/>
[MpCompatFor("Mlie.RoadsOfTheRim")]
internal class RoadsOfTheRim
{
    private const string Namespace = "RoadsOfTheRim.";

    private const string ModType = Namespace + "RoadsOfTheRim";

    private const string SiteType = Namespace + "RoadConstructionSite";

    private const string LegType = Namespace + "RoadConstructionLeg";

    private const string CaravanCompType = Namespace + "WorldObjectComp_Caravan";

    private const string StateType = Namespace + "WorldComponent_RoadBuildingState";

    private static Type _siteCompType;

    // The mod's settings, which its Mod class makes in its constructor.
    private static AccessTools.FieldRef<object> _settings;
    private static AccessTools.FieldRef<object, int> _baseEffort;
    private static AccessTools.FieldRef<object, int> _costUpgradeRebate;
    private static AccessTools.FieldRef<object, float> _costIncreaseElevationThreshold;
    private static AccessTools.FieldRef<object, bool> _useIsr2G;
    private static AccessTools.FieldRef<object, bool> _overrideCosts;

    // What this player plans: the site, and the caravan that builds it.
    private static FastInvokeHandler _planningState;
    private static FastInvokeHandler _plannedSite;
    private static FastInvokeHandler _setPlannedSite;
    private static FastInvokeHandler _planningCaravan;
    private static FastInvokeHandler _setPlanningCaravan;

    private static AccessTools.FieldRef<object, RoadDef> _roadDef;
    private static FastInvokeHandler _nextLeg;
    private static FastInvokeHandler _getCost;
    private static FastInvokeHandler _setCosts;
    private static FastInvokeHandler _finaliseSite;
    private static FastInvokeHandler _actionOnTile;

    // A faction's help with a site.
    private static FastInvokeHandler _factionsHelp;
    private static FastInvokeHandler _startHelping;
    private static FastInvokeHandler _isHelping;
    private static AccessTools.FieldRef<object, Faction> _helpFromFaction;

    public RoadsOfTheRim(ModContentPack mod)
    {
        var modType = AccessTools.TypeByName(ModType);
        var siteType = AccessTools.TypeByName(SiteType);
        var caravanCompType = AccessTools.TypeByName(CaravanCompType);
        var stateType = AccessTools.TypeByName(StateType);
        _siteCompType = AccessTools.TypeByName(Namespace + "WorldObjectComp_ConstructionSite");

        _planningState = Handler(AccessTools.PropertyGetter(modType, "RoadBuildingState"));
        _plannedSite = Handler(AccessTools.PropertyGetter(stateType, "CurrentlyTargeting"));
        _setPlannedSite = Handler(AccessTools.PropertySetter(stateType, "CurrentlyTargeting"));
        _planningCaravan = Handler(AccessTools.PropertyGetter(stateType, "Caravan"));
        _setPlanningCaravan = Handler(AccessTools.PropertySetter(stateType, "Caravan"));
        _roadDef = AccessTools.FieldRefAccess<RoadDef>(siteType, "roadDef");
        _nextLeg = Handler(AccessTools.DeclaredMethod(siteType, "GetNextLeg"));
        _getCost = Handler(AccessTools.DeclaredMethod(_siteCompType, "GetCost"));
        _setCosts = Handler(AccessTools.DeclaredMethod(_siteCompType, "SetCosts"));
        _finaliseSite = Handler(AccessTools.DeclaredMethod(modType, "FinaliseConstructionSite"));
        var helpType = AccessTools.TypeByName(Namespace + "WorldComponent_FactionRoadConstructionHelp");
        _factionsHelp = Handler(AccessTools.PropertyGetter(modType, "FactionsHelp"));
        _startHelping = Handler(AccessTools.DeclaredMethod(helpType, "StartHelping"));
        _isHelping = Handler(AccessTools.DeclaredMethod(helpType, "GetCurrentlyHelping"));
        _helpFromFaction = AccessTools.FieldRefAccess<Faction>(siteType, "helpFromFaction");

        MP.RegisterSyncMethod(caravanCompType, "StartWorking");
        MP.RegisterSyncMethod(caravanCompType, "StopWorking");
        // What the confirmation runs. Syncing the button's DeleteConstructionSite would ask every player.
        MP.RegisterSyncMethod(AccessTools.DeclaredMethod(modType, "DeleteConstructionSiteConfirmed")).CancelIfAnyArgNull();

        RegisterSettings(mod, modType);
        MpCompatPatchLoader.LoadPatch(this);
        // Patching these compiles code that loads the mod's textures, which only the main thread may do.
        LongEventHandler.ExecuteWhenFinished(LatePatch);
    }

    private static FastInvokeHandler Handler(MethodInfo method)
    {
        return MethodInvoker.GetHandler(method);
    }

    private static void LatePatch()
    {
        var modType = AccessTools.TypeByName(ModType);
        var legType = AccessTools.TypeByName(LegType);

        // The button that adds a site: every peer makes the site, and the player who clicked gets the menu.
        MpCompat.RegisterLambdaDelegate(modType, "AddConstructionSite", 0);
        MpCompat.harmony.Patch(MpMethodUtil.GetLambda(modType, "AddConstructionSite"),
            prefix: new HarmonyMethod(typeof(RoadsOfTheRim), nameof(PreAddSite)),
            transpiler: new HarmonyMethod(typeof(RoadsOfTheRim), nameof(OpenMenuForIssuer)));

        // The filter of the sites that the comms dialog lists.
        MpCompat.harmony.Patch(MpMethodUtil.GetLambda(modType, "HelpRoadConstruction"),
            postfix: new HarmonyMethod(typeof(RoadsOfTheRim), nameof(PostIsSiteToHelp)));

        var actionOnTile = AccessTools.DeclaredMethod(legType, "ActionOnTile");
        _actionOnTile = Handler(actionOnTile);
        MpCompat.harmony.Patch(actionOnTile, prefix: new HarmonyMethod(typeof(RoadsOfTheRim), nameof(PreActionOnTile)));
        MpCompat.harmony.Patch(AccessTools.DeclaredMethod(legType, "Target"),
            prefix: new HarmonyMethod(typeof(RoadsOfTheRim), nameof(PreTarget)));

        AllowSavedChoices();
    }

    #region Settings

    // The first four decide what a road costs and how fast it is built. Nothing reads OverrideCosts any more, but the
    // values must be all that the mod saves.
    private static void RegisterSettings(ModContentPack mod, Type modType)
    {
        var settings = AccessTools.TypeByName(Namespace + "RoadsOfTheRimSettings");
        var instance = AccessTools.DeclaredField(modType, "settings");
        _settings = AccessTools.StaticFieldRefAccess<object>(instance);
        _baseEffort = AccessTools.FieldRefAccess<int>(settings, "BaseEffort");
        _costUpgradeRebate = AccessTools.FieldRefAccess<int>(settings, "CostUpgradeRebate");
        _costIncreaseElevationThreshold = AccessTools.FieldRefAccess<float>(settings, "CostIncreaseElevationThreshold");
        _useIsr2G = AccessTools.FieldRefAccess<bool>(settings, "useISR2G");
        _overrideCosts = AccessTools.FieldRefAccess<bool>(settings, "OverrideCosts");
        SyncedModSettings.Register(mod, modType,
        [
            new SyncedModSettings.Setting<int>("BaseEffort", () => ref _baseEffort(_settings())),
            new SyncedModSettings.Setting<int>("CostUpgradeRebate", () => ref _costUpgradeRebate(_settings())),
            new SyncedModSettings.Setting<float>("CostIncreaseElevationThreshold",
                () => ref _costIncreaseElevationThreshold(_settings())),
            new SyncedModSettings.Setting<bool>("useISR2G", () => ref _useIsr2G(_settings())),
            new SyncedModSettings.Setting<bool>("OverrideCosts", () => ref _overrideCosts(_settings())),
        ]);
    }

    // The window saves the settings each time it draws, which would send a slider's every step as a command; they are
    // sent when the drag ends and when the window closes. A click on OverrideCosts recalculates the world's path costs,
    // for this player only.
    [MpCompatTranspiler(ModType, nameof(Mod.DoSettingsWindowContents))]
    private static IEnumerable<CodeInstruction> KeepWindowLocal(IEnumerable<CodeInstruction> instr)
    {
        return instr
            .MethodReplacer(AccessTools.DeclaredMethod(typeof(ModSettings), nameof(ModSettings.Write)),
                AccessTools.DeclaredMethod(typeof(RoadsOfTheRim), nameof(WriteOutsideMultiplayer)))
            .MethodReplacer(
                AccessTools.DeclaredMethod(typeof(WorldPathGrid), nameof(WorldPathGrid.RecalculateLayerPerceivedPathCosts),
                    [typeof(PlanetLayer)]),
                AccessTools.DeclaredMethod(typeof(RoadsOfTheRim), nameof(RecalculateOutsideMultiplayer)));
    }

    private static void WriteOutsideMultiplayer(ModSettings settings)
    {
        if (!MP.IsInMultiplayer)
        {
            settings.Write();
        }
    }

    private static void RecalculateOutsideMultiplayer(WorldPathGrid grid, PlanetLayer layer)
    {
        if (!MP.IsInMultiplayer)
        {
            grid.RecalculateLayerPerceivedPathCosts(layer);
        }
    }

    #endregion

    #region Planning

    // Two players can click before either command has run.
    private static bool PreAddSite(Caravan ___caravan)
    {
        return !MP.IsInMultiplayer || (SiteAt(___caravan.Tile) == null);
    }

    private static IEnumerable<CodeInstruction> OpenMenuForIssuer(IEnumerable<CodeInstruction> instr)
    {
        return instr.MethodReplacer(AccessTools.DeclaredMethod(typeof(WindowStack), nameof(WindowStack.Add)),
            AccessTools.DeclaredMethod(typeof(RoadsOfTheRim), nameof(AddForIssuer)));
    }

    private static void AddForIssuer(WindowStack windows, Window menu)
    {
        if (!MP.IsInMultiplayer || MP.IsExecutingSyncCommandIssuedBySelf)
        {
            windows.Add(menu);
        }
    }

    // The menu calls this once a road is picked, and the mod again after each tile. The targeter of the player who plans
    // stays open in between, so only the menu's call may start it: a leg's command can land after the planning ended.
    private static bool PreTarget(WorldObject site)
    {
        if (!MP.IsInMultiplayer)
        {
            return true;
        }

        if (!MP.InInterface)
        {
            return false;
        }

        // Another player removed the site while the menu was open.
        if (!site.Spawned)
        {
            StopPlanning();
            return false;
        }

        PickRoad(site, _roadDef(site));
        return true;
    }

    [MpCompatSyncMethod(cancelIfAnyArgNull = true)]
    private static void PickRoad(WorldObject site, RoadDef road)
    {
        _roadDef(site) = road;
    }

    // The result is whether the planning ends.
    private static bool PreActionOnTile(WorldObject site, int tile, ref bool __result)
    {
        if (!MP.IsInMultiplayer || !MP.InInterface)
        {
            return true;
        }

        __result = !site.Spawned || (site.Tile.tileId == tile);
        if (!__result)
        {
            PickTile(site, tile);
        }

        return false;
    }

    [MpCompatSyncMethod(cancelIfAnyArgNull = true)]
    private static void PickTile(WorldObject site, int tile)
    {
        _actionOnTile(null, site, tile);
    }

    // Runs for whatever stops this player's targeting: a click on the site, a right click, Esc or leaving the world.
    [MpCompatPrefix(Namespace + "HarmonyPatches.WorldTargeter_StopTargeting", "Prefix")]
    private static bool PreEndPlanning()
    {
        if (!MP.IsInMultiplayer)
        {
            return true;
        }

        // A command that stops targeting, such as a shuttle's launch, is not the end of this player's plan.
        if (MP.InInterface && StopPlanning() is var (site, caravan) && site.Spawned)
        {
            EndPlanning(site, caravan);
        }

        return false;
    }

    private static (WorldObject Site, Caravan Caravan)? StopPlanning()
    {
        var state = _planningState(null);
        if (_plannedSite(state) is not WorldObject site)
        {
            return null;
        }

        var caravan = (Caravan)_planningCaravan(state);
        _setPlannedSite(state, [null]);
        _setPlanningCaravan(state, [null]);
        return (site, caravan);
    }

    // The mod takes the caravan from the state of the player who plans, so it stands there only for the call.
    [MpCompatSyncMethod]
    private static void EndPlanning(WorldObject site, Caravan caravan)
    {
        if (site == null)
        {
            return;
        }

        // The caravan is gone, but the road can still be built by another.
        if (caravan == null && _nextLeg(site) != null)
        {
            _setCosts(site.GetComponent(_siteCompType));
            return;
        }

        var state = _planningState(null);
        var own = _planningCaravan(state);
        _setPlanningCaravan(state, caravan);
        try
        {
            _finaliseSite(null, site);
        }
        finally
        {
            _setPlanningCaravan(state, own);
        }
    }

    #endregion

    #region Sites that are still planned

    // In singleplayer the menu pauses the game. Here the other players go on and can use a site that has no road, legs
    // or costs yet, which the mod's code does not expect.

    private static WorldObject SiteAt(PlanetTile tile)
    {
        return Find.WorldObjects.WorldObjectOfDefAt(DefDatabase<WorldObjectDef>.GetNamed("RoadConstructionSite"), tile);
    }

    // The end of the planning sets the costs, and every road costs work.
    private static bool IsPlanned(WorldObject site)
    {
        return (int)_getCost(site.GetComponent(_siteCompType), "Work") > 0;
    }

    private static bool IsUnplannedSiteAt(PlanetTile tile)
    {
        return MP.IsInMultiplayer && SiteAt(tile) is { } site && !IsPlanned(site);
    }

    [MpCompatPostfix(ModType, "WorkOnSite")]
    private static void PostWorkOnSite(Caravan caravan, Command __result)
    {
        if (IsUnplannedSiteAt(caravan.Tile))
        {
            __result.Disable("MpCompatRoadNotPlanned".Translate());
        }
    }

    [MpCompatPrefix(CaravanCompType, "StartWorking")]
    private static bool PreStartWorking(WorldObjectComp __instance)
    {
        return !IsUnplannedSiteAt(__instance.parent.Tile);
    }

    [MpCompatPrefix(SiteType, nameof(WorldObject.GetInspectString))]
    private static bool PreGetInspectString(WorldObject __instance, ref string __result)
    {
        if (!MP.IsInMultiplayer || IsPlanned(__instance))
        {
            return true;
        }

        __result = "MpCompatRoadNotPlanned".Translate();
        return false;
    }

    private static void PostIsSiteToHelp(WorldObject __0, ref bool __result)
    {
        __result = __result && (!MP.IsInMultiplayer || IsPlanned(__0));
    }

    #endregion

    #region Faction help

    // Multiplayer saves an open comms dialog for a player who joins, and then only takes choices from the types it lists.
    private static void AllowSavedChoices()
    {
        var allowed = AccessTools.StaticFieldRefAccess<Type[]>(
            AccessTools.DeclaredField("Multiplayer.Client.DelegateSerialization:allowedDeclaringTypes"));
        allowed() = [.. allowed(), typeof(RoadsOfTheRim)];
    }

    // The mod's choice of a site keeps the faction and the negotiator in a second object, which Multiplayer does not save.
    [MpCompatPostfix(ModType, "HelpRoadConstruction")]
    private static void PostHelpRoadConstruction(Faction faction, Pawn negotiator, DiaOption __result)
    {
        if (!MP.IsInMultiplayer || __result.link == null)
        {
            return;
        }

        foreach (var option in __result.link.options)
        {
            if (option.action?.Target is { } choice
                && AccessTools.DeclaredField(choice.GetType(), "site")?.GetValue(choice) is WorldObject site)
            {
                option.action = AskForHelp(faction, site, negotiator);
            }
        }
    }

    // All that the choice needs is in one object. The game goes on during a call, so the site can be gone by now (null,
    // if a player joined since), or either side of the help taken. The mod would then mark the faction as helping for good.
    private static Action AskForHelp(Faction faction, WorldObject site, Pawn negotiator)
    {
        return () =>
        {
            var help = _factionsHelp(null);
            if (site is { Spawned: true } && _helpFromFaction(site) == null && !(bool)_isHelping(help, faction))
            {
                _startHelping(help, faction, site, negotiator);
            }
        };
    }

    // The mod looks for the settlements around a site once and does not save them. A player whose game was loaded since
    // then would get another travel time for a faction's help, so each question in the simulation looks again.
    [MpCompatPrefix(SiteType, "ClosestSettlementOfFaction")]
    private static void PreClosestSettlement(ref object ___listOfSettlements)
    {
        if (MP.IsInMultiplayer && !MP.InInterface)
        {
            ___listOfSettlements = null;
        }
    }

    // The mod writes the text about those settlements only when it has not looked for them yet. A player who joined while
    // a call to a faction was open has them without the text, and the mod fails when that call asks for help.
    [MpCompatPrefix(SiteType, "FullName")]
    private static void PreFullName(ref object ___listOfSettlements, string ___NeighbouringSettlementsDescription)
    {
        if (MP.IsInMultiplayer && ___NeighbouringSettlementsDescription == null)
        {
            ___listOfSettlements = null;
        }
    }

    #endregion
}