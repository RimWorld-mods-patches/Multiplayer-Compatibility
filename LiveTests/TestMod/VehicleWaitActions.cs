using System;
using System.Collections;
using System.Linq;
using Multiplayer.Client;
using RimWorld;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// What the vehicle cases wait for. Both games ask these after every tick, so they read only what they need.
public static partial class Actions
{
    private static void RegisterVehicleWaits()
    {
        ExactConditions["vehicle fuel above"] = request =>
        {
            var value = Int(request, "value", 0);
            return () => WaitingFor is { } vehicle && (float)ReadPath(vehicle, "CompFueledTravel.Fuel") > value;
        };
        // On the cell "x", "z" if the request has one.
        ExactConditions["vehicle stopped"] = request =>
        {
            var x = Int(request, "x", -1);
            var z = Int(request, "z", -1);
            return () => WaitingFor is { } vehicle && !(bool)ReadPath(vehicle, "vehiclePather.Moving")
                && (x < 0 || (vehicle.Position.x == x && vehicle.Position.z == z));
        };
        // "count" pawns aboard, and "pawn" among them in "seat" if the request has these.
        ExactConditions["vehicle aboard"] = request =>
        {
            var count = Int(request, "count", 1);
            var seat = Str(request, "seat");
            var pawn = Str(request, "pawn");
            var loadingComplete = Flag(request, "loading_complete");
            return () =>
            {
                if (WaitingFor is not { } vehicle)
                {
                    return false;
                }

                var seats = ((IEnumerable)ReadPath(vehicle, "handlers")).Cast<object>().ToList();
                return seats.Sum(s => SeatedIn(s).Count()) == count
                    && (!loadingComplete || ((ICollection)ReadPath(vehicle, "cargoToLoad")).Count == 0)
                    && (seat == null || seats.Any(s => (string)ReadPath(s, "role.key") == seat && SeatedIn(s).Any(p => ThingName(p) == pawn)));
            };
        };
        ExactConditions["vehicle cargo"] = request =>
        {
            var def = DefDatabase<ThingDef>.GetNamed(Str(request, "def"));
            var count = Int(request, "count", 0);
            return () => WaitingFor is { } vehicle && Carried(vehicle, def) == count;
        };
        // The catch lands in the hold, or around the boat.
        ExactConditions["vehicle catch"] = request =>
        {
            var def = DefDatabase<ThingDef>.GetNamed(Str(request, "def"));
            return () => WaitingFor is { } vehicle && (Carried(vehicle, def) > 0
                || vehicle.Map.listerThings.ThingsOfDef(def).Any(t => t.Position.InHorDistOf(vehicle.Position, 10f)));
        };
        // Fewer shells than "shells", and with "burst_over" no target any more.
        ExactConditions["vehicle fired"] = request =>
        {
            var shells = Int(request, "shells", 0);
            var burstOver = Flag(request, "burst_over");
            return () => WaitingFor is { } vehicle && Turret(vehicle) is { } turret && (int)ReadPath(turret, "shellCount") < shells
                && (!burstOver || !((LocalTargetInfo)ReadPath(turret, "targetInfo")).IsValid);
        };
        ExactConditions["vehicle deployed"] = request =>
        {
            var deployed = Flag(request, "deployed");
            return () => WaitingFor is { } vehicle && (bool)ReadPath(vehicle, "CompVehicleTurrets.Deployed") == deployed;
        };
        ExactConditions["vehicle painted"] = _ => () => WaitingFor is { } vehicle && ReadPath(vehicle, "patternToPaint") == null;
        // On the tile "tile" if the request has one.
        ExactConditions["vehicle caravan stopped"] = request =>
        {
            var tile = Int(request, "tile", -1);
            return () => VehicleCaravans.Any(c => !(bool)ReadPath(c, "vehiclePather.Moving") && (tile < 0 || c.Tile.tileId == tile));
        };
        ExactConditions["vehicle caravan repaired"] = _ =>
        {
            var before = CaravanHealth();
            return () => CaravanHealth() > before;
        };
        // The player's own caravans, so only for a game with one colony.
        ExactConditions["caravans"] = request =>
        {
            var count = Int(request, "count", 1);
            return () => Find.WorldObjects.Caravans.Count(c => c.IsPlayerControlled) == count;
        };
        ExactConditions["flyer on a map"] = _ => () => SpawnedPawn(Flyer) != null;
        ExactConditions["flight over"] = _ => () => Find.WorldObjects.AllWorldObjects.All(o => o.GetType().Name != "AerialVehicleInFlight");
        ExactConditions["waiting to land"] = _ => () =>
            Find.Maps.Any(m => m.MpComp().sessionManager.AllSessions.Any(s => s.GetType().Name == "FlyingVehicleTargetedLandingSession"));
        ExactConditions["trade open"] = _ => () => MP.WorldComp.trading.Count > 0;
    }

    private static Pawn WaitingFor => SpawnedPawn(Vehicle);

    // Only among the pawns: a look through every thing on the maps after each tick would take longer than the tick.
    private static Pawn SpawnedPawn(string name)
    {
        var id = Named.ids[name];
        return Find.Maps.SelectMany(m => m.mapPawns.AllPawnsSpawned).FirstOrDefault(p => p.thingIDNumber == id);
    }

    private static int Carried(Pawn vehicle, ThingDef def)
    {
        return vehicle.inventory.innerContainer.Where(t => t.def == def).Sum(t => t.stackCount);
    }

    private static float CaravanHealth()
    {
        return VehicleCaravans.SelectMany(c => c.pawns.InnerListForReading).Where(p => p.def.GetType().Name == "VehicleDef")
            .Sum(v => ((IEnumerable)ReadPath(v, "statHandler.components")).Cast<object>().Sum(c => (float)ReadPath(c, "Health")));
    }
}
