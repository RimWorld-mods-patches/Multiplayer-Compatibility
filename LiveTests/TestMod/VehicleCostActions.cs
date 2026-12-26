using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;

namespace LiveTests;

// Vehicle Framework: watches what it costs a vehicle to cross each tile of the world.
public static partial class Actions
{
    // The world's costs for vehicles as this peer had them, with the tick they changed at, while a case watches.
    private static List<string> worldCostLog;
    private static int worldCostSeen;

    private static void RegisterVehicleCosts()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(ApproachMidnight));
        StateGroups["vehicle_world_costs"] = _ => worldCostLog?.ToArray();
        StateGroups["vehicle_world_ready"] = _ => WorldCostsReady();
        GuiHarmony.Patch(AccessTools.Method("Vehicles.World.WorldVehiclePathGrid:WorldComponentTick"),
            postfix: new HarmonyMethod(typeof(Actions), nameof(LogWorldCosts)));
    }

    /// <summary>
    /// Puts the world's clock forward to shortly before the day changes, on every peer, and logs from then on when what
    /// each tile costs the Highwayman changes. Only the world's: each map keeps a clock of its own.
    /// </summary>
    [DebugAction(Category, "Live: approach midnight", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ApproachMidnightRequest()
    {
        ApproachMidnight();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ApproachMidnight()
    {
        RequireSynchronized("Changing the world's clock must be synchronized");
        const int left = 120;
        var ticks = GenTicks.TicksAbs % GenDate.TicksPerDay;
        Find.TickManager.gameStartAbsTick += GenMath.PositiveMod(GenDate.TicksPerDay - left - ticks, GenDate.TicksPerDay);
        worldCostLog = [];
        worldCostSeen = WorldCosts();
        Emit("approached_midnight", new { left });
    }

    private static void LogWorldCosts()
    {
        if (worldCostLog != null && WorldCosts() is var costs && costs != worldCostSeen)
        {
            worldCostSeen = costs;
            worldCostLog.Add($"{Find.TickManager.TicksGame}: {costs}");
        }
    }

    // Whether the mod has worked out the costs once, and is not at it now. It keeps the task only while it runs.
    private static bool WorldCostsReady()
    {
        var grid = AccessTools.Property("Vehicles.World.WorldVehiclePathGrid:Instance").GetValue(null);
        return (int)ReadPath(grid, "allPathCostsRecalculatedDayOfYear") != -1 && ReadPath(grid, "curTask") == null;
    }

    // All tiles in one number, for the vehicle of the cases.
    private static int WorldCosts()
    {
        var grid = AccessTools.Property("Vehicles.World.WorldVehiclePathGrid:Instance").GetValue(null);
        var def = GenDefDatabase.GetDef(AccessTools.TypeByName("Vehicles.VehicleDef"), "VVE_Highwayman");
        var own = ((Array)ReadPath(grid, "pathGrids")).Cast<object>().Single(g => g != null && ReadPath(g, "owner") == def);
        var hash = 17;
        foreach (var cost in (float[])ReadPath(own, "costs"))
        {
            hash = unchecked((hash * 31) + BitConverter.SingleToInt32Bits(cost));
        }

        return hash;
    }
}
