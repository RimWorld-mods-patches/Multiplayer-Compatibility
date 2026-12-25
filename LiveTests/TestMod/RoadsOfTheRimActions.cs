using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LiveTests;

// Roads of the Rim: a caravan and its construction site, laid out on every peer, what each peer has of them, and a
// player's clicks in the construction menu, on the world map and in the comms dialog.
public static partial class Actions
{
    private const string RoadSiteDef = "RoadConstructionSite";

    private const string RoadLegDef = "RoadConstructionLeg";

    // The name a laid out site goes by.
    private const string RoadSiteName = "site";

    private const string RoadCaravanComp = "RoadsOfTheRim.WorldObjectComp_Caravan";

    private const string RoadSiteComp = "RoadsOfTheRim.WorldObjectComp_ConstructionSite";

    private const string RoadHelpComponent = "RoadsOfTheRim.WorldComponent_FactionRoadConstructionHelp";

    // The road whose button in the construction menu gets a click the next time the menu draws it.
    private static string _roadToPick;

    private static void RegisterRoads()
    {
        if (AccessTools.TypeByName(RoadCaravanComp) == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(RoadLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(RoadAlly));
        StateGroups["roads"] = _ => RoadsState();
        StateGroups["road_player"] = _ => RoadPlayerState();
        StopConditions["comms dialog"] = _ => () => Find.Maps.Any(m => m.MpComp().mapDialogs.Any());
        StopConditions["site progress"] = _ => () => (float)Call(CompOf(NamedWorldObject(RoadSiteName), RoadSiteComp), "PercentageDone") > 0f;
        StopConditions["site gone"] = _ =>
        {
            var site = NamedWorldObject(RoadSiteName).ID;
            return () => WorldObjectById(site) == null;
        };
        GuiHarmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonImage),
            [typeof(Rect), typeof(Texture2D), typeof(bool), typeof(string)]),
            postfix: new HarmonyMethod(typeof(Actions), nameof(ClickRoadButton)));
    }

    /// <summary>
    /// Clears the caravans, construction sites and built roads of earlier cases, then forms "caravan" on every peer: one
    /// colonist with construction skill 10, food and "wood" logs. With "road", a RoadDef, a site named "site" stands on
    /// the caravan's tile with a leg to the neighbouring tile, and with "work" the caravan works on it. For example
    /// {"caravan": "crew", "road": "DirtRoadBuilt", "wood": 60, "work": true}.
    /// </summary>
    [DebugAction(Category, "Live: road layout", allowedGameStates = AllowedGameStates.Playing)]
    public static void RoadLayoutRequest()
    {
        var request = Request();
        var road = Str(request, "road");
        Require((road == null) || (DefDatabase<RoadDef>.GetNamedSilentFail(road) != null), $"Unknown road {road}");
        RoadLayout(Str(request, "caravan"), road, Int(request, "wood", 0), Flag(request, "work"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RoadLayout(string caravanName, string road, int wood, bool work)
    {
        RequireSynchronized("Laying out a caravan and a site must be synchronized");
        ClearRoads();
        var builder = caravanName + " builder";
        MakeColonist(builder, null, false, ["Construction"], false, null, -1f, null);
        NamedPawn(builder).skills.GetSkill(SkillDefOf.Construction).Level = 10;
        GiveNamed(builder, "MealSurvivalPack", 5, null);
        if (wood > 0)
        {
            GiveNamed(builder, "WoodLog", wood, null);
        }

        MakeCaravan(caravanName, [builder]);
        var caravan = (Caravan)NamedWorldObject(caravanName);
        if (road != null)
        {
            MakeRoadSite(caravan.Tile, DefDatabase<RoadDef>.GetNamed(road));
        }

        if (work)
        {
            Call(CompOf(caravan, RoadCaravanComp), "StartWorking");
        }

        Emit("road_layout", new { caravan = caravan.ID, tile = caravan.Tile.tileId, neighbour = RoadNeighbour(caravan.Tile).tileId });
    }

    // What the construction menu, a click on the neighbouring tile and the end of planning leave behind.
    private static void MakeRoadSite(PlanetTile tile, RoadDef road)
    {
        var site = WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed(RoadSiteDef));
        site.Tile = tile;
        AccessTools.Field(site.GetType(), "roadDef").SetValue(site, road);
        Find.WorldObjects.Add(site);
        var leg = WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed(RoadLegDef));
        leg.Tile = RoadNeighbour(tile);
        AccessTools.Field(leg.GetType(), "site").SetValue(leg, site);
        Find.WorldObjects.Add(leg);
        AccessTools.Field(site.GetType(), "LastLeg").SetValue(site, leg);
        Call(CompOf(site, RoadSiteComp), "SetCosts");
        Named.worldObjects[RoadSiteName] = site.ID;
    }

    private static void ClearRoads()
    {
        foreach (var left in Find.WorldObjects.AllWorldObjects.Where(o => o is Caravan { IsPlayerControlled: true }
            || o.def.defName is RoadSiteDef or RoadLegDef).ToList())
        {
            left.Destroy();
        }

        foreach (var name in Named.worldObjects.Where(p => WorldObjectById(p.Value) == null).Select(p => p.Key).ToList())
        {
            Named.worldObjects.Remove(name);
        }

        foreach (var tile in RoadTiles())
        {
            RoadLinks(tile)?.RemoveAll(l => IsBuiltRoad(l.road));
        }
    }

    // The mod marks the roads a player builds in an extension of their def.
    private static bool IsBuiltRoad(RoadDef road)
    {
        return road.modExtensions?.Any(e => e.GetType().Name == "DefModExtension_RotR_RoadDef" && (bool)ReadPath(e, "built")) == true;
    }

    private static List<SurfaceTile.RoadLink> RoadLinks(PlanetTile tile)
    {
        return ((SurfaceTile)Find.WorldGrid[tile]).potentialRoads;
    }

    // The colony's tile and those around it.
    private static List<PlanetTile> RoadTiles()
    {
        var home = Find.Maps.First().Tile;
        return [home, .. NeighboursOf(home)];
    }

    private static List<PlanetTile> NeighboursOf(PlanetTile tile)
    {
        var around = new List<PlanetTile>();
        Find.WorldGrid.GetTileNeighbors(tile, around);
        return around;
    }

    // The first tile next to this one that a road can lead to.
    private static PlanetTile RoadNeighbour(PlanetTile tile)
    {
        var found = NeighboursOf(tile).Where(IsOpenTile).ToList();
        Require(found.Count > 0, $"No road can leave tile {tile}");
        return found[0];
    }

    private static bool IsOpenTile(PlanetTile tile)
    {
        return !Find.World.Impassable(tile) && Find.WorldGrid[tile].PrimaryBiome.allowRoads
            && !Find.WorldObjects.ObjectsAt(tile).Any(o => o.def.defName != RoadLegDef);
    }

    /// <summary>
    /// Founds a faction of outlanders on every peer, allied to the player, with a settlement two tiles from the colony.
    /// </summary>
    [DebugAction(Category, "Live: road ally", allowedGameStates = AllowedGameStates.Playing)]
    public static void RoadAllyRequest()
    {
        RoadAlly();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RoadAlly()
    {
        RequireSynchronized("Founding a faction must be synchronized");
        var home = Find.Maps.First().Tile;
        var near = NeighboursOf(home);
        var tile = NeighboursOf(RoadNeighbour(home)).Where(t => t != home && !near.Contains(t) && IsOpenTile(t))
            .DefaultIfEmpty(PlanetTile.Invalid).First();
        Require(tile.Valid, "No tile near the colony is free for a settlement");
        var faction = FactionGenerator.NewGeneratedFaction(new FactionGeneratorParms(FactionDefOf.OutlanderCivil));
        Find.FactionManager.Add(faction);
        Find.WorldObjects.Settlements.Single(s => s.Faction == faction).Tile = tile;
        faction.TryAffectGoodwillWith(Faction.OfPlayer, 200, canSendMessage: false, canSendHostilityLetter: false);
        Require(faction.PlayerRelationKind == FactionRelationKind.Ally, $"{faction.Name} did not become an ally");
        Emit("road_ally", new { faction = faction.GetUniqueLoadID(), tile = tile.tileId, goodwill = faction.PlayerGoodwill });
    }

    private static Faction AllyOfCase()
    {
        var ally = Find.FactionManager.AllFactionsListForReading.LastOrDefault(f => !f.IsPlayer && f.PlayerRelationKind == FactionRelationKind.Ally);
        Require(ally != null, "The player has no ally");
        return ally;
    }

    // Each entry goes by its ID, so an object that one peer lacks, or has under another ID, is named.
    private static object RoadsState()
    {
        var objects = Find.WorldObjects.AllWorldObjects;
        var home = Find.Maps.First().Tile;
        return new
        {
            sites = objects.Where(o => o.def.defName == RoadSiteDef).ToDictionary(o => $"site {o.ID}", RoadSiteState),
            legs = objects.Where(o => o.def.defName == RoadLegDef).ToDictionary(o => $"leg {o.ID}", o => (object)new
            {
                tile = o.Tile.tileId,
                site = WorldObjectIdAt(o, "site"),
                previous = WorldObjectIdAt(o, "previous"),
                next = WorldObjectIdAt(o, "next"),
            }),
            caravans = Find.WorldObjects.Caravans.Where(c => c.IsPlayerControlled).ToDictionary(c => $"caravan {c.ID}", RoadCaravanState),
            built = RoadTiles().SelectMany(t => (RoadLinks(t) ?? []).Where(l => IsBuiltRoad(l.road))
                .Select(l => $"{t.tileId} to {l.neighbor.tileId}: {l.road.defName}")).OrderBy(r => r).ToArray(),
            help = RoadHelpState(),
        };
    }

    private static int? WorldObjectIdAt(object owner, string path)
    {
        return (ReadPath(owner, path) as WorldObject)?.ID;
    }

    private static object RoadSiteState(WorldObject site)
    {
        var comp = CompOf(site, RoadSiteComp);
        return new
        {
            tile = site.Tile.tileId,
            road = (ReadPath(site, "roadDef") as Def)?.defName,
            last_leg = WorldObjectIdAt(site, "LastLeg"),
            costs = ReadPath(comp, "costs"),
            left = ReadPath(comp, "left"),
            help_from = (ReadPath(site, "helpFromFaction") as Faction)?.GetUniqueLoadID(),
            help_from_tick = ReadPath(site, "helpFromTick"),
            help_amount = ReadPath(site, "helpAmount"),
            help_per_tick = ReadPath(site, "helpWorkPerTick"),
        };
    }

    private static object RoadCaravanState(Caravan caravan)
    {
        var comp = CompOf(caravan, RoadCaravanComp);
        return new
        {
            tile = caravan.Tile.tileId,
            working = ReadPath(comp, "currentlyWorkingOnSite"),
            work_on_wake_up = ReadPath(comp, "workOnWakeUp"),
            site = WorldObjectIdAt(comp, "site"),
            wood = CaravanInventoryUtility.AllInventoryItems(caravan).Where(t => t.def == ThingDefOf.WoodLog).Sum(t => t.stackCount),
        };
    }

    // By faction: whether it helps, when it can help again, and its goodwill.
    private static Dictionary<string, object> RoadHelpState()
    {
        var component = Find.World.components.Single(c => c.GetType().FullName == RoadHelpComponent);
        var helping = (IDictionary)ReadPath(component, "currentlyHelping");
        var again = (IDictionary)ReadPath(component, "canHelpAgainAtTick");
        return Find.FactionManager.AllFactionsListForReading.Where(f => helping.Contains(f) || again.Contains(f))
            .ToDictionary(f => f.GetUniqueLoadID(), f => (object)new
            {
                helping = helping.Contains(f) && (bool)helping[f],
                again_at = again.Contains(f) ? (int?)again[f] : null,
                goodwill = f.PlayerGoodwill,
            });
    }

    // What only this player sees, so the peers need not agree on it.
    private static object RoadPlayerState()
    {
        return new
        {
            menu = Find.WindowStack.Windows.Any(w => w.GetType().Name == "ConstructionMenu"),
            targeting = Find.WorldTargeter.IsTargeting,
            confirm = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault()?.text.ToString(),
            comms = Find.WindowStack.WindowOfType<Dialog_Negotiation>() is { } dialog ? DialogOptions(dialog).Select(DialogText).ToArray() : null,
        };
    }

    /// <summary>
    /// Clicks the button of "road", a RoadDef, in this peer's open construction menu, while the menu draws. For example
    /// {"road": "DirtPathBuilt"}.
    /// </summary>
    [DebugAction(Category, "Live: pick road", allowedGameStates = AllowedGameStates.Playing)]
    public static void PickRoad()
    {
        RequireInterface("Pick a road from the interface, like a player");
        var road = Str(Request(), "road");
        Require(DefDatabase<RoadDef>.GetNamedSilentFail(road ?? "") != null, $"Unknown road {road}");
        WindowNamed("ConstructionMenu");
        // So that "gui status" tells whether the game draws at all.
        HookGui();
        guiEvents = 0;
        _roadToPick = road;
    }

    private static void ClickRoadButton(Texture2D tex, ref bool __result)
    {
        if (_roadToPick == null || tex == null || tex != ContentFinder<Texture2D>.Get("UI/Commands/Build_" + _roadToPick, false))
        {
            return;
        }

        __result = true;
        Emit("road_picked", new { road = _roadToPick });
        _roadToPick = null;
    }

    /// <summary>Closes this peer's construction menu without a road, as a click outside of it does.</summary>
    [DebugAction(Category, "Live: close road menu", allowedGameStates = AllowedGameStates.Playing)]
    public static void CloseRoadMenu()
    {
        RequireInterface("Close the menu from the interface, like a player");
        WindowNamed("ConstructionMenu").Close();
        Emit("road_menu_closed", new { });
    }

    /// <summary>
    /// While this peer plans a road, clicks the tile next to the colony that a road can lead to, or with "done" ends the
    /// planning, as a right click does.
    /// </summary>
    [DebugAction(Category, "Live: plan road", allowedGameStates = AllowedGameStates.Playing)]
    public static void PlanRoad()
    {
        RequireInterface("Plan from the interface, like a player");
        var targeter = Find.WorldTargeter;
        Require(targeter.IsTargeting, "This player does not plan a road");
        var done = Flag(Request(), "done");
        var tile = RoadNeighbour(Find.Maps.First().Tile);
        // As the targeter does with a click: the action says whether it was the last one.
        if (done || ((Func<GlobalTargetInfo, bool>)ReadPath(targeter, "action"))(new GlobalTargetInfo(tile)))
        {
            targeter.StopTargeting();
        }

        Emit("road_planned", new { done, tile = done ? -1 : tile.tileId });
    }

    /// <summary>Clicks the first button of this peer's message box, such as "Confirm".</summary>
    [DebugAction(Category, "Live: confirm box", allowedGameStates = AllowedGameStates.Playing)]
    public static void ConfirmBox()
    {
        RequireInterface("Confirm from the interface, like a player");
        var box = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault();
        Require(box != null, "No message box is open");
        box.buttonAAction?.Invoke();
        box.Close();
        Emit("box_confirmed", new { text = box.text.ToString() });
    }

    /// <summary>
    /// Sends the named pawn "pawn" to the named comms console "console" to call the player's ally, as the option in the
    /// console's right-click menu does.
    /// </summary>
    [DebugAction(Category, "Live: call ally", allowedGameStates = AllowedGameStates.Playing)]
    public static void CallAlly()
    {
        RequireInterface("Call from the interface, like a player");
        var request = Request();
        var console = NamedThing(Str(request, "console")) as Building_CommsConsole;
        Require(console is { CanUseCommsNow: true }, "The comms console cannot be used");
        var ally = AllyOfCase();
        console.GiveUseCommsJob(NamedPawn(Str(request, "pawn")), ally);
        Emit("ally_called", new { faction = ally.GetUniqueLoadID() });
    }

    /// <summary>
    /// Clicks an option of this peer's comms dialog: the one with the translation of "option_key", or with "site" true the
    /// laid out construction site.
    /// </summary>
    [DebugAction(Category, "Live: comms option", allowedGameStates = AllowedGameStates.Playing)]
    public static void CommsOption()
    {
        RequireInterface("Choose from the interface, like a player");
        var request = Request();
        var dialog = Find.WindowStack.WindowOfType<Dialog_Negotiation>();
        Require(dialog != null, "No comms dialog is open");
        var text = Flag(request, "site")
            ? (string)Call(NamedWorldObject(RoadSiteName), "FullName")
            : Str(request, "option_key").Translate().ToString();
        var options = DialogOptions(dialog);
        var option = options.FirstOrDefault(o => DialogText(o) == text);
        var others = string.Join("; ", options.Select(o => $"{DialogText(o)} {o.disabledReason}"));
        Require(option != null, $"The dialog has no option \"{text}\", only: {others}");
        Require(!option.disabled, $"The option \"{text}\" is disabled: {option.disabledReason}");
        AccessTools.Method(typeof(DiaOption), "Activate").Invoke(option, null);
        Emit("comms_option", new { option = text });
    }

    private static List<DiaOption> DialogOptions(Dialog_NodeTree dialog)
    {
        return ((DiaNode)ReadPath(dialog, "curNode")).options;
    }

    private static string DialogText(DiaOption option)
    {
        return (string)ReadPath(option, "text");
    }
}
