using System;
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

// Allow Tool: orders given while a player holds Shift or Ctrl, by a button or by dragging, and the alert about urgent
// hauling without storage.
public static partial class Actions
{
    // The keys this peer's player holds, on top of the real keyboard's.
    private static readonly HashSet<KeyCode> _heldKeys = [];

    private static void RegisterAllowToolOrders()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlacePlants));
        StateGroups["colonist_jobs"] = _ => ColonistJobsState();
        GuiHarmony.Patch(AccessTools.Method(typeof(Input), nameof(Input.GetKey), [typeof(KeyCode)]),
            postfix: new HarmonyMethod(typeof(Actions), nameof(HoldKey)));
    }

    private static void HoldKey(KeyCode __0, ref bool __result)
    {
        __result |= _heldKeys.Contains(__0);
    }

    /// <summary>
    /// Holds the keys "keys" (names of KeyCode, such as LeftShift) for this peer's player until the next call; an empty
    /// list releases them. Reports whether Allow Tool finds Shift and Ctrl held.
    /// </summary>
    [DebugAction(Category, "Live: hold keys", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void HoldKeys()
    {
        RequireInterface("Hold keys from the interface, like a player");
        _heldKeys.Clear();
        _heldKeys.UnionWith(Names(Request().GetProperty("keys")).Select(k => (KeyCode)System.Enum.Parse(typeof(KeyCode), k)));
        var utility = AccessTools.TypeByName("HugsLib.Utils.HugsLibUtility");
        Emit("keys_held", new
        {
            shift = (bool)AccessTools.PropertyGetter(utility, "ShiftIsHeld").Invoke(null, []),
            control = (bool)AccessTools.PropertyGetter(utility, "ControlIsHeld").Invoke(null, []),
        });
    }

    /// <summary>
    /// Makes this peer's "no storage" alert look for things once and reports what it lists. The mod does that from Unity's
    /// FixedUpdate, a few things per call, until all had their turn after 50 calls. RimWorld 1.7 never calls FixedUpdate,
    /// so this stands in for the engine.
    /// </summary>
    [DebugAction(Category, "Live: scan storage alert", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ScanStorageAlert()
    {
        RequireInterface("The alert looks for things from the interface");
        var controller = AccessTools.Property("AllowTool.AllowToolController:Instance").GetValue(null);
        var update = AccessTools.Method(controller.GetType(), "FixedUpdate");
        for (var i = 0; i < 50; i++)
        {
            update.Invoke(controller, []);
        }

        var things = Traverse.Create(controller).Property("HaulUrgentlyCache").Method("GetDesignatedThingsWithoutStorageSpace")
            .GetValue<List<GlobalTargetInfo>>();
        Emit("storage_alert", new { things = things.Select(t => ThingName(t.Thing)).OrderBy(n => n, StringComparer.Ordinal).ToArray() });
    }

    /// <summary>
    /// Drags Allow Tool's "designator" (a full type name) from the architect menu over the named things "things", from
    /// this peer's interface. It sets the tool's area and calls what releasing the mouse button calls, as there is no
    /// mouse to drag.
    /// </summary>
    [DebugAction(Category, "Live: drag order", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DragOrder()
    {
        RequireInterface("Drag from the interface, like a player");
        var request = Request();
        var typeName = Str(request, "designator");
        var tool = DefDatabase<DesignationCategoryDef>.AllDefs.SelectMany(c => c.AllResolvedDesignators)
            .FirstOrDefault(d => d.GetType().FullName == typeName);
        Require(tool != null, $"The architect menu has no {typeName}");
        var cells = Names(request.GetProperty("things")).Select(n => NamedThing(n).Position).ToList();
        var area = CellRect.FromLimits(cells.Min(c => c.x), cells.Min(c => c.z), cells.Max(c => c.x), cells.Max(c => c.z));
        Find.DesignatorManager.Select(tool);
        var selected = Traverse.Create(Traverse.Create(tool).Property("Dragger").GetValue()).Property("SelectedArea");
        try
        {
            selected.SetValue(area);
            // The game passes the cells the tool accepts. These tools accept none, and go by their own area.
            tool.DesignateMultiCell(area.Cells.Where(c => tool.CanDesignateCell(c).Accepted).ToList());
        }
        finally
        {
            selected.SetValue(CellRect.Empty);
            Find.DesignatorManager.Deselect();
        }

        Emit("dragged", new { designator = typeName, area = area.ToString() });
    }

    /// <summary>
    /// Places a fully grown plant of "def" for each of "names" on every peer, two cells apart from west to east, the
    /// first at "dx", "dz" from the home map's centre, on ground cleared for them.
    /// </summary>
    [DebugAction(Category, "Live: place plants", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PlacePlantsRequest()
    {
        var request = Request();
        PlacePlants(Names(request.GetProperty("names")).ToArray(), Str(request, "def"), Int(request, "dx", 0), Int(request, "dz", 0));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlacePlants(string[] names, string def, int dx, int dz)
    {
        RequireSynchronized("Placing plants must be synchronized");
        var map = Find.Maps.First();
        var first = map.Center + new IntVec3(dx, 0, dz);
        var row = new CellRect(first.x, first.z, (2 * names.Length) - 1, 1);
        Require(row.Cells.All(c => c.InBounds(map) && !c.Fogged(map)), $"{row} is not open ground");
        ClearSite(map, row);
        for (var i = 0; i < names.Length; i++)
        {
            var plant = (Plant)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(def));
            plant.Growth = 1f;
            GenSpawn.Spawn(plant, first + new IntVec3(2 * i, 0, 0), map);
            Named.ids[names[i]] = plant.thingIDNumber;
        }

        Emit("plants_placed", new { count = names.Length, first = first.ToString() });
    }

    // What each colonist on a map does right now.
    private static object ColonistJobsState()
    {
        return Find.Maps.SelectMany(m => m.mapPawns.FreeColonistsSpawned).OrderBy(p => p.thingIDNumber)
            .ToDictionary(p => ThingName(p), p => p.CurJob is { } job
                ? new { job = job.def.defName, job.loadID, target = Target(job.targetA), to = Target(job.targetB) }
                : null);
    }
}