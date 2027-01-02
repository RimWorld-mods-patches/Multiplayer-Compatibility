using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LiveTests;

// Geological Landforms: maps made during the game on tiles with one of the mod's landforms, and all that is on them.
public static partial class Actions
{
    private static void RegisterLandforms()
    {
        if (!ModsConfig.IsActive("m00nl1ght.geologicallandforms"))
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(MakeLandformMap));
        StateGroups["map_contents"] = request => MapContents(MapByName(Str(request, "map")));
        StateGroups["map_things"] = request => MapThings(MapByName(Str(request, "map")), Str(request, "def"));
    }

    /// <summary>
    /// Generates "name", a new player map of the home map's size, on every peer: on the free tile nearest to the colony that
    /// has "landform", one of the mod's tile mutators. The harness's new map takes a tile next to the colony, whatever its
    /// landform. For example {"name": "cliff", "landform": "GL_Cliff"}.
    /// </summary>
    [DebugAction(Category, "Live: landform map", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void LandformMapRequest()
    {
        RequireInterface("Make the map from the interface; the command it sends runs on every peer");
        var request = Request();
        var name = Str(request, "name");
        var landform = Str(request, "landform");
        Require((name != null) && !Named.maps.ContainsKey(name), $"{name ?? "A map without a name"} already exists");
        // Refused here, where the runner sees the failure, rather than inside the command.
        NearestTileWith(landform);
        MakeLandformMap(name, landform);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MakeLandformMap(string name, string landform)
    {
        RequireSynchronized("Making a map must be synchronized");
        var settlement = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
        settlement.Tile = NearestTileWith(landform);
        settlement.SetFaction(Faction.OfPlayer);
        // A fixed name: the generated one would draw from Rand.
        settlement.Name = "Live map " + name;
        Find.WorldObjects.Add(settlement);
        var size = Find.Maps.First().Size;
        // As the harness's new map does it.
        var map = StartingGameSetup.GenerateNewMap(() =>
            MapGenerator.GenerateMap(size, settlement, MapGeneratorDefOf.Base_Player));
        StartingGameSetup.ClearThreatsOnNewMap(map);
        Named.maps[name] = map.uniqueID;
        Emit("landform_map_made", new { name, id = map.uniqueID, tile = map.Tile.tileId, landforms = LandformsOf(map.Tile) });
    }

    // Ring by ring around the colony, and by ID within a ring, so that every peer finds the same one.
    private static PlanetTile NearestTileWith(string landform)
    {
        var home = Find.Maps.First().Tile;
        var seen = new HashSet<PlanetTile> { home };
        var ring = new List<PlanetTile> { home };
        while (ring.Count > 0)
        {
            ring = ring.SelectMany(NeighboursOf).Where(seen.Add).OrderBy(t => t.tileId).ToList();
            var found = ring.Where(t => (NotFree(t) == null) && LandformsOf(t).Contains(landform)).ToList();
            if (found.Count > 0)
            {
                return found[0];
            }
        }

        var known = seen.SelectMany(LandformsOf).Distinct().OrderBy(l => l, StringComparer.Ordinal);
        throw new InvalidOperationException($"No free tile has {landform}; the world's landforms are: {string.Join(", ", known)}");
    }

    private static string[] LandformsOf(PlanetTile tile)
    {
        return Find.WorldGrid[tile].Mutators.Where(m => m.Worker?.GetType().Name == "TileMutatorWorker_Landform")
            .Select(m => m.defName).ToArray();
    }

    // The things of a def are hashed, as a map has thousands: "map_things" then tells which one differs.
    private static object MapContents(Map map)
    {
        return new
        {
            id = map.uniqueID,
            tile = map.Tile.tileId,
            size = map.Size.ToString(),
            landforms = LandformsOf(map.Tile),
            terrain_hash = StartingGameSetup.TerrainHash(map),
            roof_hash = map.AllCells.Aggregate(0, (hash, c) =>
                Gen.HashCombineInt(hash, GenText.StableStringHash(map.roofGrid.RoofAt(c)?.defName ?? ""))),
            // Before the things, as a failure names only the first differences.
            pawns = map.mapPawns.AllPawnsSpawned.OrderBy(p => p.thingIDNumber)
                .ToDictionary(ThingName, p => $"{p.kindDef.defName} of {p.Faction?.GetUniqueLoadID() ?? "no faction"} at {p.Position}"),
            things = LastingThings(map).GroupBy(t => t.def.defName).OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (object)new
                {
                    count = g.Count(),
                    hash = g.OrderBy(t => t.thingIDNumber).Aggregate(0, (hash, t) =>
                        Gen.HashCombineInt(hash, GenText.StableStringHash(t.thingIDNumber + DescribeThing(t)))),
                }),
        };
    }

    private static object MapThings(Map map, string def)
    {
        return LastingThings(map).Where(t => t.def.defName == def).OrderBy(t => t.thingIDNumber)
            .ToDictionary(ThingName, DescribeThing);
    }

    // Motes are each player's own.
    private static IEnumerable<Thing> LastingThings(Map map)
    {
        return map.listerThings.AllThings.Where(t => t.def.category != ThingCategory.Mote);
    }

    private static string DescribeThing(Thing thing)
    {
        return $"{thing.stackCount} at {thing.Position} facing {thing.Rotation.AsInt}, {thing.HitPoints} hit points, "
            + $"of {thing.Stuff?.defName ?? "no stuff"}";
    }
}
