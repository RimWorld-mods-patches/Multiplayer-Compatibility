using System;
using System.Collections;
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
using Verse.AI;

namespace LiveTests;

// Allow Tool: the right-click menus of its order buttons, the button it adds to a selected thing, and its strip mine
// tool with the window that sets the spacing. The layouts run as synchronized commands. The rest runs from one peer's
// interface, through the mod's own menus and windows.
public static partial class Actions
{
    private const string RockCorner = "rock corner";

    // Jobs that named pawns started on this peer, in order.
    private static readonly List<(int Tick, int Pawn, object Entry)> _jobLog = [];

    private static void RegisterAllowTool()
    {
        if (AccessTools.TypeByName("AllowTool.AllowToolController") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlaceItems));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(RockLayout));
        StateGroups["marks"] = MarksState;
        StateGroups["job_log"] = JobLogState;
        StateGroups["party_hunt"] = _ => PartyHuntState();
        StateGroups["mine_orders"] = _ => MineOrdersState();
        StateGroups["strip_mine_settings"] = _ => StripMineSettingsState();
        GuiHarmony.Patch(AccessTools.Method(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob)),
            prefix: new HarmonyMethod(typeof(Actions), nameof(NoteJob)));
        RegisterAllowToolOrders();
    }

    private static void NoteJob(Pawn ___pawn, Job newJob)
    {
        if ((newJob == null) || (Current.Game == null) || !Named.ids.ContainsValue(___pawn.thingIDNumber))
        {
            return;
        }

        var tick = Find.TickManager.TicksGame;
        _jobLog.Add((tick, ___pawn.thingIDNumber, new
        {
            tick,
            job = newJob.def.defName,
            giver = newJob.workGiverDef?.defName,
            target = Target(newJob.targetA),
            to = Target(newJob.targetB),
        }));
    }

    /// <summary>
    /// Places "items" on every peer, each {"name", "def", "count", "dx", "dz", "forbidden"} at that offset from the home
    /// map's centre, in place of the item an earlier call gave the name.
    /// </summary>
    [DebugAction(Category, "Live: place items", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PlaceItemsRequest()
    {
        PlaceItems(Request().GetProperty("items").GetRawText());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlaceItems(string itemsJson)
    {
        RequireSynchronized("Placing items must be synchronized");
        var map = Find.Maps.First();
        using var items = JsonDocument.Parse(itemsJson);
        foreach (var item in items.RootElement.EnumerateArray())
        {
            var name = Str(item, "name");
            if (Named.ids.TryGetValue(name, out var id) && (ById(id) is { Destroyed: false } earlier))
            {
                earlier.Destroy();
            }

            var cell = map.Center + new IntVec3(Int(item, "dx", 0), 0, Int(item, "dz", 0));
            Require(cell.InBounds(map) && cell.Standable(map) && (cell.GetFirstItem(map) == null), $"{cell} is not free for {name}");
            var thing = MakeHaulable(item, map, cell);
            thing.SetForbidden(Flag(item, "forbidden"), warnOnFail: false);
            Named.ids[name] = thing.thingIDNumber;
        }

        Emit("items_placed", new { count = items.RootElement.GetArrayLength() });
    }

    /// <summary>
    /// Puts a block of granite, "width" by "height" cells, on every peer, with its south-west corner at "dx", "dz" from
    /// the home map's centre. The rock in that corner is named "rock corner".
    /// </summary>
    [DebugAction(Category, "Live: rock layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void RockLayoutRequest()
    {
        var request = Request();
        RockLayout(Int(request, "dx", 0), Int(request, "dz", 0), Int(request, "width", 1), Int(request, "height", 1));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RockLayout(int dx, int dz, int width, int height)
    {
        RequireSynchronized("Placing rock must be synchronized");
        var map = Find.Maps.First();
        var corner = map.Center + new IntVec3(dx, 0, dz);
        var area = new CellRect(corner.x, corner.z, width, height);
        Require(area.Cells.All(c => c.InBounds(map)), $"{area} is not on the map");
        ClearSite(map, area);
        foreach (var cell in area.Cells)
        {
            GenSpawn.Spawn(ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Granite")), cell, map);
        }

        Named.ids[RockCorner] = corner.GetEdifice(map).thingIDNumber;
        Emit("rock_layout", new { corner = corner.ToString(), rocks = area.Area });
    }

    /// <summary>
    /// Moves this peer's camera to the cell at "dx", "dz" from the viewed map's centre, zoomed in as far as a player can.
    /// </summary>
    [DebugAction(Category, "Live: look at", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void LookAt()
    {
        RequireInterface("Move the camera from the interface, like a player");
        var request = Request();
        var cell = Find.CurrentMap.Center + new IntVec3(Int(request, "dx", 0), 0, Int(request, "dz", 0));
        Require(cell.InBounds(Find.CurrentMap), $"{cell} is not on the map");
        var camera = Find.CameraDriver;
        camera.SetRootPosAndSize(cell.ToVector3Shifted(), camera.config.sizeRange.min);
        Emit("looked_at", new { cell = cell.ToString() });
    }

    /// <summary>
    /// Opens the right-click menu Allow Tool gives the button of "designator" (a full type name) in the architect menu,
    /// and chooses the option whose label is the translation of "option_key", from this peer's interface. Reports the
    /// cells this peer sees.
    /// </summary>
    [DebugAction(Category, "Live: designator menu", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DesignatorMenu()
    {
        RequireInterface("Choose from the interface, like a player");
        var request = Request();
        var typeName = Str(request, "designator");
        var key = Str(request, "option_key");
        var providers = (IDictionary)AccessTools.Field("AllowTool.Context.DesignatorContextMenuController:designatorMenuProviders")
            .GetValue(null);
        var designator = providers.Keys.OfType<Designator>().FirstOrDefault(d => d.GetType().FullName == typeName);
        Require(designator != null, $"Allow Tool gives no menu to {typeName}; it gives one to: "
            + string.Join(", ", providers.Keys.Cast<object>().Select(d => d.GetType().FullName).Distinct()));
        var provider = providers[designator];
        AccessTools.Method(provider.GetType(), "OpenContextMenu").Invoke(provider, [designator]);
        var menu = Find.WindowStack.WindowOfType<FloatMenu>();
        Require(menu != null, $"{typeName} opened no menu");
        try
        {
            var options = Traverse.Create(menu).Field("options").GetValue<List<FloatMenuOption>>();
            // Allow Tool indents the labels of its options, to make room for its icon.
            var option = options.FirstOrDefault(o => o.Label.Trim() == key.Translate().ToString().Trim());
            Require((option?.action != null) && !option.Disabled, $"{typeName} offers no option with key {key}; it offers: "
                + string.Join(", ", options.Select(o => $"\"{o.Label.Trim()}\"")));
            option.Chosen(colonistOrdering: false, menu);
            Emit("designator_menu", new
            {
                designator = typeName,
                option = option.Label.Trim(),
                sees = Find.CameraDriver.CurrentViewRect.ToString(),
            });
        }
        finally
        {
            Find.WindowStack.TryRemove(menu, doCloseSound: false);
        }
    }

    /// <summary>
    /// Presses the button that "designator" (a full type name) adds to the named thing "thing" when it is selected, from
    /// this peer's interface.
    /// </summary>
    [DebugAction(Category, "Live: thing order", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ThingOrder()
    {
        RequireInterface("Press from the interface, like a player");
        var request = Request();
        var typeName = Str(request, "designator");
        var thing = NamedThing(Str(request, "thing"));
        Require(thing is { Spawned: true }, $"{Str(request, "thing")} is not spawned");
        var designator = Find.ReverseDesignatorDatabase.AllDesignators.FirstOrDefault(d => d.GetType().FullName == typeName);
        Require(designator != null, $"{typeName} adds no button to things");
        Find.Selector.ClearSelection();
        Find.Selector.Select(thing, playSound: false, forceDesignatorDeselect: false);
        var button = designator.CreateReverseDesignationGizmo(thing);
        Require(button is { Disabled: false }, $"{typeName} offers no button for {Str(request, "thing")}");
        button.action();
        Emit("thing_order", new { thing = Str(request, "thing"), button = button.Label });
    }

    /// <summary>
    /// Strip mines the granite of the rock layout, "width" by "height" cells from its corner, from this peer's
    /// interface: selects the tool, drags over the rock, sets "horizontal" and "vertical" spacing in the window that
    /// opens, accepts it and puts the tool away. The drag calls the tool's own handlers, as there is no mouse to drag.
    /// </summary>
    [DebugAction(Category, "Live: strip mine", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void StripMine()
    {
        RequireInterface("Strip mine from the interface, like a player");
        var request = Request();
        var type = AccessTools.TypeByName("AllowTool.Designator_StripMine");
        var tool = DefDatabase<DesignationCategoryDef>.AllDefs.SelectMany(c => c.AllResolvedDesignators)
            .FirstOrDefault(type.IsInstanceOfType);
        Require(tool != null, "The architect menu has no strip mine tool");
        Find.DesignatorManager.Select(tool);
        var corner = NamedThing(RockCorner).Position;
        var area = new CellRect(corner.x, corner.z, Int(request, "width", 1), Int(request, "height", 1));
        var dragger = Traverse.Create(tool).Property("Dragger").GetValue();
        Traverse.Create(dragger).Property("SelectionStartCell").SetValue(corner);
        AccessTools.Method(type, "DraggerOnSelectionStart").Invoke(tool, [CellRect.SingleCell(corner)]);
        AccessTools.Method(type, "DraggerOnSelectionChanged").Invoke(tool, [area]);
        AccessTools.Method(type, "DraggerOnSelectionComplete").Invoke(tool, [area]);
        var window = Find.WindowStack.Windows.FirstOrDefault(w => w.GetType().FullName == "AllowTool.Dialog_StripMineConfiguration");
        Require(window != null, "The strip mine tool opened no window");
        var settings = Traverse.Create(Traverse.Create(window).Field("settings").GetValue());
        settings.Property("HorizontalSpacing").SetValue(Int(request, "horizontal", 0));
        settings.Property("VerticalSpacing").SetValue(Int(request, "vertical", 0));
        AccessTools.Method(window.GetType(), "AcceptAndClose").Invoke(window, []);
        // The tool saves its settings in this game on the next frame, when it finds itself deselected.
        Find.DesignatorManager.Deselect();
        Emit("strip_mined", new { corner = corner.ToString() });
    }

    // For each named thing: whether it is forbidden, its designations and its cell. Null once it is gone.
    private static object MarksState(JsonElement names)
    {
        return Names(names).ToDictionary(n => n, n => NamedThing(n) is { Spawned: true } thing
            ? new { forbidden = thing.IsForbidden(Faction.OfPlayer), designations = DesignationsOf(n), cell = thing.Position.ToString() }
            : null);
    }

    // The jobs the named pawn "pawn" started on this peer after the tick "since".
    private static object JobLogState(JsonElement request)
    {
        var pawn = NamedPawn(Str(request, "pawn")).thingIDNumber;
        var since = Int(request, "since", 0);
        return _jobLog.Where(e => (e.Pawn == pawn) && (e.Tick > since)).Select(e => e.Entry).ToArray();
    }

    private static Traverse AllowToolWorldSettings()
    {
        return Traverse.Create(AccessTools.Property("AllowTool.AllowToolController:Instance").GetValue(null)).Property("WorldSettings");
    }

    private static object PartyHuntState()
    {
        var settings = AllowToolWorldSettings().Property("PartyHunt");
        return new
        {
            pawns = settings.Field("partyHuntingPawns").GetValue<HashSet<int>>()
                .Select(id => ById(id) is { } pawn ? ThingName(pawn) : id.ToString()).OrderBy(n => n, StringComparer.Ordinal).ToArray(),
            auto_finish_off = settings.Property("AutoFinishOff").GetValue<bool>(),
            designated_only = settings.Property("HuntDesignatedOnly").GetValue<bool>(),
            unforbid_drops = settings.Property("UnforbidDrops").GetValue<bool>(),
        };
    }

    // The cells with a mining order, by their offset from the rock layout's corner.
    private static object MineOrdersState()
    {
        var corner = NamedThing(RockCorner);
        return corner.Map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Mine)
            .Select(d => d.target.Cell - corner.Position).OrderBy(c => c.z).ThenBy(c => c.x)
            .ToDictionary(c => $"{c.x},{c.z}", _ => true);
    }

    private static object StripMineSettingsState()
    {
        var settings = AllowToolWorldSettings().Property("StripMine");
        return new
        {
            horizontal = settings.Property("HorizontalSpacing").GetValue<int>(),
            vertical = settings.Property("VerticalSpacing").GetValue<int>(),
            last_offset = settings.Property("LastGridOffset").GetValue().ToString(),
        };
    }
}