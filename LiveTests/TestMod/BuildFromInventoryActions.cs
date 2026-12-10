using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Verse;
using Verse.AI;

namespace LiveTests;

// Build From Inventory: construction that takes its materials from colonists' inventories. Each action here runs as a
// synchronized command, so it changes every peer alike.
public static partial class Actions
{
    // Vanilla's per-tick caches of where resources are, keyed by the tick they were filled in. A new tick clears them.
    private static readonly AccessTools.FieldRef<int> CanGetResourcesCacheTick =
        AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(GenConstruct), "canGetResourcesCacheTick"));

    private static readonly AccessTools.FieldRef<int> NoReachableResourceCacheTick =
        AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(WorkGiver_ConstructDeliverResources), "noReachableResourceCacheTick"));

    /// <summary>
    /// Names a colonist who can construct on every peer: the "index"th of them, in order of thing ID, so several
    /// cases can name different ones. For example {"name": "builder", "index": 1}.
    /// </summary>
    [DebugAction(Category, "Live: name builder", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void NameBuilderRequest()
    {
        var request = Request();
        NameBuilder(Str(request, "name"), Int(request, "index", 0));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void NameBuilder(string name, int index)
    {
        RequireSynchronized("Naming must be synchronized");
        Require(!Named.ids.ContainsKey(name), $"{name} already exists");
        var builders = Find.Maps.First().mapPawns.FreeColonistsSpawned
            .Where(p => !p.Downed && !p.WorkTypeIsDisabled(WorkTypeDefOf.Construction))
            .OrderBy(p => p.thingIDNumber)
            .ToList();
        Require(index < builders.Count, $"Only {builders.Count} colonists can construct; found none to name {name}");
        Named.ids[name] = builders[index].thingIDNumber;
        Emit("named", new { name, id = builders[index].thingIDNumber, def = builders[index].def.defName });
    }

    /// <summary>
    /// Removes every thing of item "def" from the first map on every peer: those on the ground and those in its pawns'
    /// inventories and hands, so a case knows where the only ones are. For example {"def": "Steel"}.
    /// </summary>
    [DebugAction(Category, "Live: remove all", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void RemoveAllRequest()
    {
        var request = Request();
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def is { category: ThingCategory.Item }, $"{Str(request, "def")} is no item");
        RemoveAll(def.defName);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RemoveAll(string defName)
    {
        RequireSynchronized("Removing must be synchronized");
        var def = DefDatabase<ThingDef>.GetNamed(defName);
        var map = Find.Maps.First();
        var removed = 0;
        foreach (var thing in map.listerThings.ThingsOfDef(def).ToList())
        {
            removed += thing.stackCount;
            thing.Destroy();
        }

        foreach (var pawn in map.mapPawns.AllPawnsSpawned.OrderBy(p => p.thingIDNumber).ToList())
        {
            var held = (pawn.inventory?.innerContainer.Where(t => t.def == def) ?? Enumerable.Empty<Thing>())
                .Concat(pawn.carryTracker?.innerContainer.Where(t => t.def == def) ?? Enumerable.Empty<Thing>())
                .ToList();
            foreach (var thing in held)
            {
                removed += thing.stackCount;
                thing.Destroy();
            }
        }

        Emit("removed", new { def = defName, removed });
    }

    /// <summary>
    /// Places a player's blueprint for building "def" made of "stuff" on every peer, as the architect menu does, on a
    /// free cell colonists can reach near the map's centre. For example {"name": "wall", "def": "Wall", "stuff": "Steel"}.
    /// </summary>
    [DebugAction(Category, "Live: blueprint", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void BlueprintRequest()
    {
        var request = Request();
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def is { BuildableByPlayer: true }, $"{Str(request, "def")} is not a building a player can place");
        var stuff = Str(request, "stuff");
        Require(stuff == null || DefDatabase<ThingDef>.GetNamedSilentFail(stuff) is { IsStuff: true }, $"{stuff} is no stuff");
        PlaceBlueprintNamed(Str(request, "name"), def.defName, stuff);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlaceBlueprintNamed(string name, string defName, string stuffName)
    {
        RequireSynchronized("Placing must be synchronized");
        Require(!Named.ids.ContainsKey(name), $"{name} already exists");
        var def = DefDatabase<ThingDef>.GetNamed(defName);
        var stuff = stuffName == null ? GenStuff.DefaultStuffFor(def) : DefDatabase<ThingDef>.GetNamed(stuffName);
        var map = Find.Maps.First();
        // Deterministic search from the centre, with free ground around the blueprint to walk on.
        var cell = GenRadial.RadialCellsAround(map.Center, 40, true)
            .First(c => GenConstruct.CanPlaceBlueprintAt(def, c, Rot4.North, map).Accepted
                && GenAdj.OccupiedRect(c, Rot4.North, def.Size).ExpandedBy(1)
                    .All(o => o.InBounds(map) && o.Standable(map) && !o.Fogged(map) && (o.GetFirstItem(map) == null))
                && map.reachability.CanReachColony(c));
        var blueprint = GenConstruct.PlaceBlueprintForBuild(def, cell, map, Rot4.North, Faction.OfPlayer, stuff);
        Named.ids[name] = blueprint.thingIDNumber;
        Emit("placed", new { name, id = blueprint.thingIDNumber, def = blueprint.def.defName, cell = cell.ToString() });
    }

    /// <summary>
    /// On every peer, in one command: pawn "carrier" picks the named item "item" up into its inventory, then pawn
    /// "builder" looks for a job delivering resources to the named blueprint "to", as a colonist looking for
    /// construction work does, and starts the job it finds. Vanilla's per-tick resource caches are cleared first, as
    /// the next tick would clear them; caches a mod keeps are left as they are, as they would be in that tick.
    /// For example {"carrier": "carrier", "item": "steel", "builder": "builder", "to": "wall"}.
    /// </summary>
    [DebugAction(Category, "Live: pick up and deliver", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PickUpAndDeliverRequest()
    {
        var request = Request();
        PickUpAndDeliver(Str(request, "carrier"), Str(request, "item"), Str(request, "builder"), Str(request, "to"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PickUpAndDeliver(string carrierName, string itemName, string builderName, string blueprintName)
    {
        RequireSynchronized("Picking up must be synchronized");
        var carrier = NamedThing(carrierName) as Pawn;
        Require(carrier?.inventory != null, $"{carrierName} is not a pawn with an inventory");
        var item = NamedThing(itemName);
        Require(item is { Spawned: true }, $"{itemName} is not on the ground");
        var builder = NamedThing(builderName) as Pawn;
        Require(builder is { Spawned: true }, $"{builderName} is not a spawned pawn");
        var blueprint = NamedThing(blueprintName) as Blueprint;
        Require(blueprint is { Spawned: true }, $"{blueprintName} is not a spawned blueprint");

        item.DeSpawn();
        Require(carrier.inventory.innerContainer.TryAdd(item), $"{carrierName} could not take {itemName}");

        blueprint.Map.itemAvailability.Tick();
        CanGetResourcesCacheTick() = -1;
        NoReachableResourceCacheTick() = -1;

        var giver = (WorkGiver_ConstructDeliverResourcesToBlueprints)DefDatabase<WorkGiverDef>.AllDefsListForReading
            .First(d => (d.giverClass == typeof(WorkGiver_ConstructDeliverResourcesToBlueprints)) && (d.workType == WorkTypeDefOf.Construction))
            .Worker;
        var job = giver.HasJobOnThing(builder, blueprint) ? giver.JobOnThing(builder, blueprint) : null;
        if (job != null)
        {
            builder.jobs.StartJob(job, JobCondition.InterruptForced);
        }

        Emit("delivering", new { builder = builderName, job = job?.def.defName });
    }
}
