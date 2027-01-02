using System;
using System.Collections.Generic;
using HarmonyLib;
using LudeonTK;
using Verse;

namespace LiveTests;

// Vehicle Framework: a vehicle's path is searched on another thread. Here one player's search takes longer.
public static partial class Actions
{
    // The cells the vehicle has entered since the layout or the last "slow vehicle path", with the tick, on this peer.
    private static readonly List<string> vehicleMoves = [];
    private static IntVec3 vehicleSeenAt;

    // How many ticks the vehicle's next search takes on this peer; the search, when it was asked for and is over, and how
    // often it was finished by then and said that it wasn't.
    private static int? slowPathTicks;
    private static object slowPath;
    private static int slowPathAsked, slowPathOver, slowPathHeld;

    private static void RegisterVehiclePaths()
    {
        StateGroups["vehicle_moves"] = _ => vehicleMoves.ToArray();
        StateGroups["vehicle_slow_path"] = _ => slowPath == null ? null : new { asked = slowPathAsked, over = slowPathOver, held = slowPathHeld };
        GuiHarmony.Patch(AccessTools.Method("Vehicles.VehiclePawn:Tick"), postfix: new HarmonyMethod(typeof(Actions), nameof(WatchVehicle)));
        GuiHarmony.Patch(AccessTools.Method("Vehicles.VehiclePathFollower:RequestPath"),
            postfix: new HarmonyMethod(typeof(Actions), nameof(SlowDownPath)));
        GuiHarmony.Patch(AccessTools.PropertyGetter("SmashTools.PathFinder.PathReceipt:IsCompleted"),
            postfix: new HarmonyMethod(typeof(Actions), nameof(StayUnfinished)));
    }

    /// <summary>
    /// The vehicle's next search for a path takes "ticks" game ticks on this peer alone, as on a slower computer: until
    /// then the search says that it isn't finished. Whoever takes the path anyway waits for the search and gets it. Only
    /// that one search is slow, and a layout forgets one that never came. With no "ticks" this peer's search is not slow.
    /// </summary>
    [DebugAction(Category, "Live: slow vehicle path", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SlowVehiclePath()
    {
        slowPath = null;
        slowPathTicks = Int(Request(), "ticks", 0) is > 0 and var ticks ? ticks : null;
        vehicleMoves.Clear();
        Emit("vehicle_path_slowed", new { ticks = slowPathTicks });
    }

    private static void ResetVehiclePaths(Pawn vehicle)
    {
        slowPathTicks = null;
        slowPath = null;
        vehicleMoves.Clear();
        vehicleSeenAt = vehicle.Position;
    }

    private static void SlowDownPath(object __result, object ___vehicle)
    {
        if (slowPathTicks is { } ticks && ___vehicle == NamedThing(Vehicle))
        {
            slowPathTicks = null;
            slowPath = __result;
            slowPathAsked = Find.TickManager.TicksGame;
            slowPathOver = slowPathAsked + ticks;
            slowPathHeld = 0;
        }
    }

    private static void StayUnfinished(object __instance, ref bool __result)
    {
        if (__result && __instance == slowPath && Find.TickManager.TicksGame < slowPathOver)
        {
            slowPathHeld++;
            __result = false;
        }
    }

    private static void WatchVehicle(Pawn __instance)
    {
        if (!Named.ids.TryGetValue(Vehicle, out var id) || __instance.thingIDNumber != id)
        {
            return;
        }

        // Compat may take the path without asking, so this asks too, which counts whether the search was held back.
        if (slowPath != null && Find.TickManager.TicksGame < slowPathOver)
        {
            ReadPath(slowPath, "IsCompleted");
        }

        if (__instance.Position != vehicleSeenAt)
        {
            vehicleSeenAt = __instance.Position;
            vehicleMoves.Add($"tick {Find.TickManager.TicksGame} at {vehicleSeenAt}");
        }
    }
}
