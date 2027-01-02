using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using UnityEngine;
using Verse;

namespace LiveTests;

// Vanilla Plants Expanded - More Plants: ground for its three kinds of growing zone, the zones' buttons, a grower for a
// flower garden, and its two plants with a random outcome. The layouts run as synchronized commands, so both peers start a
// case from the same state. The zones are drawn and their buttons pressed from one player's interface.
public static partial class Actions
{
    private const string MorePlantsNamespace = "VanillaPlantsExpandedMorePlants.";

    private const string Peanut = "VCE_Peanut", BellPepper = "VCE_BellPepper";

    // The kinds of zone as the mod names them, the row of the site each is drawn in, and the ground it needs.
    private static readonly (string Kind, int Row, string Terrain)[] MoreZones =
        [("Aquatic", 3, "WaterShallow"), ("Sandy", 0, "Sand"), ("FlowerGarden", -3, "Soil")];

    private static void RegisterMorePlants()
    {
        if (AccessTools.TypeByName(MorePlantsNamespace + "Zone_GrowingAquatic") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(ZoneGround));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(GardenLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlacePeanuts));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlacePeppers));
        StateGroups["zones"] = _ => MoreZonesState();
        StateGroups["site_plants"] = _ => SitePlantsState();
        ExactConditions["sown"] = request =>
        {
            var def = Str(request, "def");
            var count = Int(request, "count", 1);
            return () => SitePlants().Count(p => p.def.defName == def) >= count;
        };
    }

    // The cell of a kind's row at this column, 0 to 29.
    private static IntVec3 ZoneCell(Map map, string kind, int column)
    {
        var row = MoreZones.First(z => z.Kind == kind).Row;
        return SiteCenter(map) + new IntVec3(column - SiteHalfWidth, 0, row);
    }

    private static List<Plant> SitePlants()
    {
        var map = Find.Maps.First();
        return SiteAround(SiteCenter(map)).Cells.Select(c => c.GetPlant(map)).Where(p => p != null).ToList();
    }

    /// <summary>
    /// Makes the site near the first map's centre bare soil without zones, with a strip of shallow water and one of sand, on
    /// every peer.
    /// </summary>
    [DebugAction(Category, "Live: zone ground", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ZoneGroundRequest() => ZoneGround();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ZoneGround()
    {
        RequireSynchronized("Laying out a case must be synchronized");
        ClearZoneGround(Find.Maps.First());
        Emit("zone_ground", new { zones = MoreZones.Select(z => z.Kind).ToArray() });
    }

    private static void ClearZoneGround(Map map)
    {
        var site = SiteAround(SiteCenter(map));
        foreach (var cell in site)
        {
            map.zoneManager.ZoneAt(cell)?.Delete();
        }

        ClearSite(map, site);
        foreach (var cell in site)
        {
            var terrain = MoreZones.FirstOrDefault(z => cell.z == site.CenterCell.z + z.Row).Terrain ?? "Soil";
            map.terrainGrid.SetTerrain(cell, DefDatabase<TerrainDef>.GetNamed(terrain));
        }
    }

    /// <summary>
    /// Draws a zone of one cell with the mod's tool, from this peer's interface: "kind" is Aquatic, Sandy or FlowerGarden and
    /// "column" the cell of its row. With "from" the zone at that column is selected and its own expand tool used instead.
    /// </summary>
    [DebugAction(Category, "Live: draw zone", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DrawMoreZone()
    {
        RequireInterface("Draw zones from the player's interface");
        var request = Request();
        var kind = Str(request, "kind");
        var cell = ZoneCell(Find.CurrentMap, kind, Int(request, "column", 0));
        Find.Selector.ClearSelection();
        Designator designator;
        if (request.TryGetProperty("from", out _))
        {
            var zone = SelectMoreZone(kind, Int(request, "from", 0));
            designator = zone.GetZoneAddGizmos().OfType<Designator>().Single();
        }
        else
        {
            designator = (Designator)Activator.CreateInstance(AccessTools.TypeByName($"{MorePlantsNamespace}Designator_{kind}GrowingZone"));
        }

        Require(designator.CanDesignateCell(cell).Accepted, $"No {kind} zone can be drawn at {cell}");
        designator.DesignateMultiCell([cell]);
        Find.Selector.ClearSelection();
        Emit("zone_drawn", new { kind, cell = cell.ToString() });
    }

    private static Zone SelectMoreZone(string kind, int column)
    {
        var zone = Find.CurrentMap.zoneManager.ZoneAt(ZoneCell(Find.CurrentMap, kind, column));
        Require(zone?.GetType().FullName == $"{MorePlantsNamespace}Zone_Growing{kind}", $"No {kind} zone at column {column}");
        Find.Selector.ClearSelection();
        Find.Selector.Select(zone, playSound: false);
        return zone;
    }

    /// <summary>
    /// Presses a button of the zone of "kind" at "column", from this peer's interface: "command" is the label key of a
    /// switch, or "crop" to choose the plant def "plant" from the crop menu.
    /// </summary>
    [DebugAction(Category, "Live: zone button", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PressMoreZoneButton()
    {
        RequireInterface("Use a zone's buttons from the player's interface");
        var request = Request();
        var zone = SelectMoreZone(Str(request, "kind"), Int(request, "column", 0));
        var command = Str(request, "command");
        if (command == "crop")
        {
            zone.GetGizmos().OfType<Command_SetPlantToGrow>().Single().ProcessInput(new Event());
            var menu = Find.WindowStack.Windows.OfType<FloatMenu>().Last();
            var options = (List<FloatMenuOption>)AccessTools.Field(typeof(FloatMenu), "options").GetValue(menu);
            var plant = DefDatabase<ThingDef>.GetNamed(Str(request, "plant"));
            // The label may go on with the skill the plant needs.
            var option = options.SingleOrDefault(o => o.Label == plant.LabelCap || o.Label.StartsWith(plant.LabelCap + " ("));
            menu.Close(doCloseSound: false);
            Require(option is { Disabled: false }, $"Cannot choose {plant.label}: {string.Join(", ", options.Select(o => o.Label))}");
            option.action();
        }
        else
        {
            var button = zone.GetGizmos().OfType<Command_Toggle>().Single(g => g.defaultLabel == command.Translate());
            Require(!button.Disabled, $"{command} is disabled");
            button.ProcessInput(new Event());
        }

        Find.Selector.ClearSelection();
        Emit("zone_button", new { command });
    }

    /// <summary>
    /// Puts the named colonist "gardener" next to the flower garden's row on every peer, with growing as the only work, and
    /// a grown potato plant on the row's column "weed". The other colonists are drafted.
    /// </summary>
    [DebugAction(Category, "Live: garden layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void GardenLayoutRequest() => GardenLayout(Int(Request(), "weed", 0));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void GardenLayout(int weed)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        var growing = DefDatabase<WorkTypeDef>.GetNamed("Growing");
        var gardener = map.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber)
            .FirstOrDefault(p => !p.Downed && !p.WorkTypeIsDisabled(growing));
        Require(gardener != null, "No colonist can grow plants");
        foreach (var colonist in map.mapPawns.FreeColonistsSpawned.ToList())
        {
            colonist.drafter.Drafted = colonist != gardener;
        }

        foreach (var type in DefDatabase<WorkTypeDef>.AllDefs.Where(t => !gardener.WorkTypeIsDisabled(t)))
        {
            gardener.workSettings.SetPriority(type, type == growing ? 1 : 0);
        }

        for (var hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            gardener.timetable.SetAssignment(hour, TimeAssignmentDefOf.Work);
        }

        gardener.needs.food.CurLevel = gardener.needs.food.MaxLevel;
        gardener.needs.rest.CurLevel = gardener.needs.rest.MaxLevel;
        gardener.Position = ZoneCell(map, "FlowerGarden", 0) + new IntVec3(0, 0, -1);
        gardener.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
        SpawnPlant("Plant_Potato", ZoneCell(map, "FlowerGarden", weed), map, 0.5f);
        Emit("garden_layout", new { gardener = gardener.thingIDNumber });
    }

    private static void SpawnPlant(string defName, IntVec3 cell, Map map, float growth)
    {
        var plant = (Plant)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(defName));
        plant.Growth = growth;
        GenSpawn.Spawn(plant, cell, map);
    }

    /// <summary>
    /// Makes the whole site one of the game's own growing zones and puts new peanut plants on it, three cells apart, on
    /// every peer. Each may seed the eight cells around it as it appears, as when a colonist sows it.
    /// </summary>
    [DebugAction(Category, "Live: place peanuts", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PlacePeanutsRequest() => PlacePeanuts();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlacePeanuts()
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        var site = SiteAround(SiteCenter(map));
        BareSoil(map, site);
        var zone = new Zone_Growing(map.zoneManager);
        map.zoneManager.RegisterZone(zone);
        foreach (var cell in site)
        {
            zone.AddCell(cell);
        }

        var peanuts = site.Cells.Where(c => (c.x - site.minX) % 3 == 1 && (c.z - site.minZ) % 3 == 1 && c.x < site.maxX && c.z < site.maxZ).ToList();
        foreach (var cell in peanuts)
        {
            SpawnPlant(Peanut, cell, map, 0.05f);
        }

        Emit("peanuts_placed", new { peanuts = peanuts.Count });
    }

    /// <summary>Puts "count" ripe bell peppers on the bare site on every peer. Each may turn yellow once, at its next long tick.</summary>
    [DebugAction(Category, "Live: place peppers", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PlacePeppersRequest() => PlacePeppers(Int(Request(), "count", 40));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlacePeppers(int count)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        var site = SiteAround(SiteCenter(map));
        BareSoil(map, site);
        foreach (var cell in site.Cells.Take(count).ToList())
        {
            SpawnPlant(BellPepper, cell, map, 1f);
        }

        Emit("peppers_placed", new { count });
    }

    private static void BareSoil(Map map, CellRect site)
    {
        ClearZoneGround(map);
        foreach (var cell in site)
        {
            map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
        }
    }

    // Each kind's zones by the first column they cover, with what their buttons show, and the color a player sees.
    private static object MoreZonesState()
    {
        var map = Find.Maps.First();
        return MoreZones.ToDictionary(k => k.Kind, k => map.zoneManager.AllZones
            .Where(z => z.GetType().FullName == $"{MorePlantsNamespace}Zone_Growing{k.Kind}")
            .Select(z => new
            {
                id = z.ID, column = z.Cells.Min(c => c.x) - ZoneCell(map, k.Kind, 0).x, cells = z.Cells.Count,
                sow = (bool)ReadPath(z, "allowSow"), cut = (bool)ReadPath(z, "allowCut"),
                crop = ((IPlantToGrowSettable)z).GetPlantDefToGrow().defName, color = z.color.ToString(),
            }).OrderBy(z => z.column).ToArray());
    }

    private static object SitePlantsState()
    {
        return SitePlants().OrderBy(p => p.thingIDNumber)
            .Select(p => new { id = p.thingIDNumber, def = p.def.defName, cell = p.Position.ToString() }).ToArray();
    }

    /// <summary>
    /// Reports the number of the color each kind's next zone gets in this peer's game. The mod counts them itself. Only to
    /// tell whether a case can show a difference.
    /// </summary>
    [DebugAction(Category, "Live: next zone colors", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void NextZoneColors()
    {
        Emit("next_zone_colors", MoreZones.ToDictionary(z => z.Kind, z => (int)AccessTools
            .Field(AccessTools.TypeByName($"{MorePlantsNamespace}Zone_Growing{z.Kind}"), $"next{z.Kind}ZoneColorIndex").GetValue(null)));
    }
}
