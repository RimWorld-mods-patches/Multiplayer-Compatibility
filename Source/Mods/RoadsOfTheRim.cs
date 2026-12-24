using System;
using System.Reflection;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Compat;

/// <summary>
/// Compatibility for Roads of the Rim (Continued) by Loconeko / Mlie.
/// </summary>
/// <remarks>
/// https://github.com/emipa606/RoadsOfTheRim<br/>
/// https://steamcommunity.com/sharedfiles/filedetails/?id=2280318231
/// </remarks>
[MpCompatFor("Mlie.RoadsOfTheRim")]
internal class RoadsOfTheRim
{
    private static readonly HarmonyMethod _targetPrefix = new(typeof(RoadsOfTheRim), nameof(InterceptRoadTarget));
    private static readonly HarmonyMethod _addSitePrefix = new(typeof(RoadsOfTheRim), nameof(InterceptAddConstructionSite));

    private static FastInvokeHandler _syncStartRoadPlanning;
    private static FastInvokeHandler _syncAddConstructionSite;
    private static FastInvokeHandler _factionsHelpFinished;
    private static PropertyInfo _currentlyTargetingProperty;
    private static PropertyInfo _roadBuildingCaravanProperty;
    private static FieldInfo _roadDefField;
    private static MethodInfo _roadConstructionLegTarget;
    private static MethodInfo _getRoadBuildingStateGetter;
    private static MethodInfo _countBuildableRoadsMethod;
    private static Type _constructionMenuType;
    private static MethodInfo _addConstructionSiteLambda;

    public RoadsOfTheRim(ModContentPack mod)
    {
        var modType = AccessTools.TypeByName("RoadsOfTheRim.RoadsOfTheRim");
        var caravanCompType = AccessTools.TypeByName("RoadsOfTheRim.WorldObjectComp_Caravan");
        var siteType = AccessTools.TypeByName("RoadsOfTheRim.RoadConstructionSite");
        var legType = AccessTools.TypeByName("RoadsOfTheRim.RoadConstructionLeg");
        var constructionSiteCompType = AccessTools.TypeByName("RoadsOfTheRim.WorldObjectComp_ConstructionSite");
        var roadBuildingStateType = AccessTools.TypeByName("RoadsOfTheRim.WorldComponent_RoadBuildingState");
        var factionHelpType = AccessTools.TypeByName("RoadsOfTheRim.WorldComponent_FactionRoadConstructionHelp");

        if (modType == null || caravanCompType == null || siteType == null || legType == null
            || constructionSiteCompType == null || roadBuildingStateType == null)
        {
            Log.Error("MPCompat :: Roads of the Rim compatibility failed: required types not found.");
            return;
        }

        _roadDefField = AccessTools.Field(siteType, "roadDef");
        _roadConstructionLegTarget = AccessTools.Method(legType, "Target", [siteType]);
        _constructionMenuType = AccessTools.TypeByName("RoadsOfTheRim.ConstructionMenu");
        _countBuildableRoadsMethod = _constructionMenuType != null
            ? AccessTools.Method(_constructionMenuType, "CountBuildableRoads")
            : null;
        _addConstructionSiteLambda = MpMethodUtil.GetLambda(modType, "AddConstructionSite", lambdaOrdinal: 0);

        _getRoadBuildingStateGetter = AccessTools.PropertyGetter(modType, "RoadBuildingState");
        if (_getRoadBuildingStateGetter != null)
        {
            _currentlyTargetingProperty = AccessTools.Property(roadBuildingStateType, "CurrentlyTargeting");
            _roadBuildingCaravanProperty = AccessTools.Property(roadBuildingStateType, "Caravan");
        }

        if (factionHelpType != null)
        {
            _factionsHelpFinished = MethodInvoker.GetHandler(AccessTools.Method(factionHelpType, "HelpFinished"));
        }

        // Caravan work toggles
        MP.RegisterSyncMethod(caravanCompType, "StartWorking").SetContext(SyncContext.WorldSelected);
        MP.RegisterSyncMethod(caravanCompType, "StopWorking").SetContext(SyncContext.WorldSelected);

        // Road planning and site lifecycle
        MP.RegisterSyncMethod(modType, "FinaliseConstructionSite").SetContext(SyncContext.WorldSelected);
        MP.RegisterSyncMethod(AccessTools.Method(siteType, "DeleteSite", [siteType]))
            .SetContext(SyncContext.WorldSelected);
        MP.RegisterSyncMethod(AccessTools.Method(modType, "DeleteConstructionSite", [typeof(int)]))
            .SetContext(SyncContext.WorldSelected);
        MP.RegisterSyncMethod(AccessTools.Method(modType, "DeleteConstructionSiteConfirmed", [siteType]))
            .SetContext(SyncContext.WorldSelected);

        if (factionHelpType != null)
        {
            MP.RegisterSyncMethod(AccessTools.Method(factionHelpType, "StartHelping"))
                .SetContext(SyncContext.WorldSelected);
        }

        // Live state replicated across clients (planning UI state is initiator-only; see SyncStartRoadPlanning)
        MP.RegisterSyncField(caravanCompType, "currentlyWorkingOnSite");
        MP.RegisterSyncField(caravanCompType, "workOnWakeUp");
        MP.RegisterSyncField(caravanCompType, "site");
        MP.RegisterSyncField(siteType, "roadDef");

        MpCompatPatchLoader.LoadPatch(this);

        // Patching RoadConstructionLeg during mod init JITs RotR_StaticConstructorOnStartup on a
        // loader thread; ContentFinder requires the main thread.
        LongEventHandler.ExecuteWhenFinished(LatePatch);
    }

    private static void LatePatch()
    {
        if (_addConstructionSiteLambda != null)
        {
            MpCompat.harmony.Patch(_addConstructionSiteLambda, prefix: _addSitePrefix);
        }

        if (_roadConstructionLegTarget == null)
        {
            return;
        }

        var siteType = _roadConstructionLegTarget.GetParameters()[0].ParameterType;
        var legType = _roadConstructionLegTarget.DeclaringType;

        MP.RegisterSyncMethod(AccessTools.Method(legType, "ActionOnTile", [siteType, typeof(int)]))
            .SetContext(SyncContext.WorldSelected);

        MpCompat.harmony.Patch(_roadConstructionLegTarget, prefix: _targetPrefix);
    }

    // Creates the world object on every client; road-type UI and targeting stay on the initiator only.
    [MpCompatSyncMethod(SyncContext.WorldSelected, cancelIfAnyArgNull = true)]
    private static void SyncAddConstructionSite(Caravan caravan)
    {
        if (caravan == null)
        {
            return;
        }

        var siteDef = DefDatabase<WorldObjectDef>.GetNamed("RoadConstructionSite");
        var constructionSite = (WorldObject)WorldObjectMaker.MakeWorldObject(siteDef);
        constructionSite.Tile = caravan.Tile;
        Find.WorldObjects.Add(constructionSite);

        if (IsLocalPlanningPlayer())
        {
            TryOpenConstructionMenu(constructionSite, caravan);
        }
    }

    [MpCompatSyncMethod(SyncContext.WorldSelected, cancelIfAnyArgNull = true)]
    private static void SyncStartRoadPlanning(Caravan caravan, WorldObject site, RoadDef roadDef)
    {
        if (site == null || roadDef == null)
        {
            return;
        }

        _roadDefField.SetValue(site, roadDef);

        if (_getRoadBuildingStateGetter?.Invoke(null, null) is { } state)
        {
            // Caravan is needed when FinaliseConstructionSite runs on every client.
            _roadBuildingCaravanProperty?.SetValue(state, caravan);

            if (IsLocalPlanningPlayer())
            {
                _currentlyTargetingProperty?.SetValue(state, site);
                _roadConstructionLegTarget.Invoke(null, [site]);
            }
        }
        else if (IsLocalPlanningPlayer())
        {
            _roadConstructionLegTarget.Invoke(null, [site]);
        }
    }

    private static bool InterceptAddConstructionSite(object __instance)
    {
        if (!MP.IsInMultiplayer || MP.IsExecutingSyncCommand)
        {
            return true;
        }

        var caravan = AccessTools.Field(__instance.GetType(), "caravan")?.GetValue(__instance) as Caravan;
        if (caravan == null)
        {
            return true;
        }

        _syncAddConstructionSite ??= MethodInvoker.GetHandler(
            AccessTools.Method(typeof(RoadsOfTheRim), nameof(SyncAddConstructionSite)));
        _syncAddConstructionSite(null, caravan);
        return false;
    }

    // ActionOnTile ends with Target(site) after every leg; block the targeter outside the initiator.
    private static bool InterceptRoadTarget(object site)
    {
        if (!MP.IsInMultiplayer)
        {
            return true;
        }

        if (MP.IsExecutingSyncCommand && !MP.IsExecutingSyncCommandIssuedBySelf)
        {
            return false;
        }

        if (MP.IsExecutingSyncCommand || site == null)
        {
            return true;
        }

        var roadDef = _roadDefField?.GetValue(site) as RoadDef;
        if (roadDef == null)
        {
            return true;
        }

        Caravan caravan = null;
        if (_getRoadBuildingStateGetter?.Invoke(null, null) is { } state)
        {
            caravan = _roadBuildingCaravanProperty?.GetValue(state) as Caravan;
        }

        caravan ??= Find.WorldObjects.PlayerControlledCaravanAt(((WorldObject)site).Tile);

        _syncStartRoadPlanning ??= MethodInvoker.GetHandler(
            AccessTools.Method(typeof(RoadsOfTheRim), nameof(SyncStartRoadPlanning)));
        _syncStartRoadPlanning(null, caravan, site, roadDef);
        return false;
    }

    private static bool IsLocalPlanningPlayer() =>
        !MP.IsInMultiplayer || MP.IsExecutingSyncCommandIssuedBySelf;

    private static void TryOpenConstructionMenu(WorldObject constructionSite, Caravan caravan)
    {
        if (_constructionMenuType == null || _countBuildableRoadsMethod == null)
        {
            return;
        }

        var menu = (Window)Activator.CreateInstance(_constructionMenuType, constructionSite, caravan);

        if ((int)_countBuildableRoadsMethod.Invoke(menu, null) == 0)
        {
            Find.WorldObjects.Remove(constructionSite);
            Messages.Message(
                "RoadsOfTheRim_NoBetterRoadCouldBeBuilt".Translate(),
                MessageTypeDefOf.RejectInput);
            return;
        }

        menu.closeOnClickedOutside = true;
        menu.forcePause = true;
        Find.WindowStack.Add(menu);
    }

    // Only the planner has CurrentlyTargeting set; ignore StopTargeting finalisation elsewhere.
    [MpCompatPrefix("RoadsOfTheRim.HarmonyPatches.WorldTargeter_StopTargeting", "Prefix")]
    private static bool OnlyPlannerFinalisesOnStopTargeting()
    {
        if (!MP.IsInMultiplayer)
        {
            return true;
        }

        if (_getRoadBuildingStateGetter?.Invoke(null, null) is not { } state)
        {
            return true;
        }

        return _currentlyTargetingProperty?.GetValue(state) != null;
    }

    // ActionOnTile used to restart the targeter on non-planners; dismiss any leftover cursor after finalise.
    [MpCompatPostfix("RoadsOfTheRim.RoadsOfTheRim", "FinaliseConstructionSite")]
    private static void StopStrayTargeterAfterFinalise()
    {
        if (!MP.IsInMultiplayer || MP.IsExecutingSyncCommandIssuedBySelf)
        {
            return;
        }

        if (Find.WorldTargeter.IsTargeting)
        {
            Find.WorldTargeter.StopTargeting();
        }

        if (_getRoadBuildingStateGetter?.Invoke(null, null) is { } state)
        {
            _roadBuildingCaravanProperty?.SetValue(state, null);
        }
    }

    // Letters allocate unique IDs and desync when road completion timing diverges; use a message instead.
    [MpCompatPrefix("RoadsOfTheRim.WorldObjectComp_ConstructionSite", "EndConstruction")]
    private static bool SkipRoadBuiltLetter(object __instance, Caravan caravan)
    {
        if (!MP.IsInMultiplayer)
        {
            return true;
        }

        var parent = AccessTools.Property(__instance.GetType(), "parent")?.GetValue(__instance) as WorldObject;
        if (parent == null)
        {
            return true;
        }

        var roadDef = _roadDefField?.GetValue(parent) as RoadDef;
        var label = roadDef?.label ?? "road";

        Find.WorldObjects.Remove(parent);

        var helpFaction = AccessTools.Field(parent.GetType(), "helpFromFaction")?.GetValue(parent) as Faction;
        if (helpFaction != null && _factionsHelpFinished != null)
        {
            _factionsHelpFinished(null, helpFaction);
        }

        TaggedString builder = caravan != null
            ? caravan.LabelCap
            : "RoadsOfTheRim_RoadBuiltByAlly".Translate();

        Messages.Message(
            "RoadsOfTheRim_RoadBuiltLetterText".Translate(label, builder),
            MessageTypeDefOf.PositiveEvent);

        return false;
    }
}