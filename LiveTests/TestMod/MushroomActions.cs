using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using UnityEngine;
using Verse;

namespace LiveTests;

public static partial class Actions
{
    private const string MushroomNamespace = "VanillaPlantsExpandedMushrooms.";

    private static IntVec3 MushroomCell(JsonElement site) =>
        new(site.GetProperty("x").GetInt32(), 0, site.GetProperty("z").GetInt32());

    [DebugAction(Category, "Live: mushroom zone", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void MushroomZone()
    {
        RequireInterface("Draw mushroom zones from the player's interface");
        Find.Selector.ClearSelection();
        var designator = (Designator)Activator.CreateInstance(
            AccessTools.TypeByName(MushroomNamespace + "Designator_MushroomGrowingZone"));
        var request = Request();
        bool Free(IntVec3 c) => Find.CurrentMap.zoneManager.ZoneAt(c) == null && designator.CanDesignateCell(c).Accepted;
        var cell = request.TryGetProperty("x", out _)
            ? MushroomCell(request) + IntVec3.East
            : GenRadial.RadialCellsAround(Find.CurrentMap.Center, 40, true)
                .FirstOrDefault(c => Free(c) && Free(c + IntVec3.East));
        Require(cell != default && Free(cell), "No free adjacent mushroom growing cells near map centre");
        designator.DesignateMultiCell(new[] { cell });
        Emit("mushroom_drawn", new { cell.x, cell.z });
    }

    private static object MushroomZones(JsonElement site)
    {
        object At(IntVec3 cell)
        {
            var zone = Find.CurrentMap.zoneManager.ZoneAt(cell);
            if (zone == null)
            {
                return null;
            }

            Require(zone.GetType().FullName == MushroomNamespace + "Zone_GrowingMushroom", $"Wrong zone at {cell}");
            return new
            {
                id = zone.ID, cells = zone.Cells.Count,
                cut = (bool)ReadPath(zone, "allowCut"), sow = (bool)ReadPath(zone, "allowSow"),
                crop = ((IPlantToGrowSettable)zone).GetPlantDefToGrow().defName, color = zone.color.ToString(),
            };
        }

        var target = MushroomCell(site);
        return new { target = At(target), neighbor = At(target + IntVec3.East) };
    }

    [DebugAction(Category, "Live: mushroom command", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void MushroomCommand()
    {
        RequireInterface("Use the mushroom zone's buttons from the player's interface");
        var request = Request();
        var zone = Find.CurrentMap.zoneManager.ZoneAt(MushroomCell(request));
        Find.Selector.ClearSelection();
        Find.Selector.Select(zone, playSound: false);
        var command = Str(request, "command");
        if (command == "crop")
        {
            zone.GetGizmos().OfType<Command_SetPlantToGrow>().Single().ProcessInput(new Event());
            var menu = Find.WindowStack.Windows.OfType<FloatMenu>().Last();
            var options = (List<FloatMenuOption>)AccessTools.Field(typeof(FloatMenu), "options").GetValue(menu);
            var plant = DefDatabase<ThingDef>.GetNamed(Str(request, "plant"));
            var option = options.SingleOrDefault(o => o.Label == plant.LabelCap || o.Label.StartsWith(plant.LabelCap + " ("));
            menu.Close(doCloseSound: false);
            Require(option != null && !option.Disabled, $"Cannot select {plant.label}: {string.Join(", ", options.Select(o => o.Label))}");
            option.action();
        }
        else
        {
            var button = zone.GetGizmos().OfType<Command_Toggle>().Single(g => g.defaultLabel == command.Translate());
            Require(!button.Disabled, $"{command} is disabled");
            button.ProcessInput(new Event());
        }

        Emit("mushroom_command", new { command });
    }
}
