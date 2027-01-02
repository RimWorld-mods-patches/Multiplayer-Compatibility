using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;
using Verse.AI;

namespace LiveTests;

// What becomes of traded goods and gifts: who hauls them, where they end up, and what the negotiator learns. The harness
// brings the traders and makes the trades.
public static partial class Actions
{
    private const string TradeZoneLabel = "Live trade stockpile";

    // East of the map's centre, where the harness spawns things. Traders and visitors stay within 15 cells of a colonist or a
    // building, wander a little, and drop goods where they stand: any nearer, that can be in the stockpile, with no haul.
    private const int TradeZoneDistance = 45;

    private const int TradeZoneSize = 5;

    // To the west of the centre.
    private const int DropSpotDistance = 20;

    private static void RegisterTradeLayout()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(TradeLayout));
        StateGroups["goods"] = request => GoodsState(GoodsDefs(request));
        StateGroups["social_xp"] = request => Names(request).ToDictionary(n => n, SocialXp);
        // On the ground, as a visitor puts a gift.
        ExactConditions["goods there"] = request =>
        {
            var defs = GoodsDefs(request);
            return () => GoodsOnGround(defs, _ => true);
        };
        ExactConditions["goods landed"] = request =>
        {
            var defs = GoodsDefs(request);
            return () => GoodsOnGround(defs, _ => true) && GoodsOn(MapByName(null), defs).All(t => t.Spawned);
        };
        ExactConditions["goods stored"] = request =>
        {
            var defs = GoodsDefs(request);
            return () => GoodsOnGround(defs, IsInTradeZone) && GoodsOn(MapByName(null), defs).All(IsInTradeZone);
        };
    }

    /// <summary>
    /// Prepares the home map for a trade or a gift, on every peer: every item on it is gone, except what pawns keep on
    /// them, the colonists are drafted, so that none of them hauls, and the only stockpile takes the defs of "store", or everything without it.
    /// With "drop_spot" it also builds a thing of that def, named "drop spot", 20 cells west of the map's centre. A
    /// negotiator is made after it. For example {"store": ["Steel"], "drop_spot": "DropSpotTradeShip"}.
    /// </summary>
    [DebugAction(Category, "Live: trade layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void TradeLayoutRequest()
    {
        var request = Request();
        var store = request.TryGetProperty("store", out var defs) && (defs.ValueKind == JsonValueKind.Array)
            ? Names(defs).ToArray()
            : [];
        var dropSpot = Str(request, "drop_spot");
        foreach (var name in dropSpot == null ? store : [.. store, dropSpot])
        {
            Require(DefDatabase<ThingDef>.GetNamedSilentFail(name) != null, $"Unknown def {name}; is its mod loaded?");
        }

        TradeLayout(store, dropSpot);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void TradeLayout(string[] store, string dropSpot)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = MapByName(null);
        foreach (var colonist in map.mapPawns.FreeColonistsSpawned.ToList())
        {
            colonist.drafter.Drafted = true;
        }

        // Also what is still in someone's hands or a drop pod, after a case that failed before it got there.
        foreach (var item in GoodsOn(map, null))
        {
            item.Destroy();
        }

        foreach (var zone in map.zoneManager.AllZones.OfType<Zone_Stockpile>().ToList())
        {
            zone.Delete();
        }

        var cells = CellRect.CenteredOn(map.Center + new IntVec3(TradeZoneDistance, 0, 0), TradeZoneSize, TradeZoneSize);
        ClearSite(map, cells);
        var stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager) { label = TradeZoneLabel };
        if (store.Length == 0)
        {
            stockpile.settings.filter.SetAllowAll(null);
        }
        else
        {
            stockpile.settings.filter.SetDisallowAll();
            foreach (var name in store)
            {
                stockpile.settings.filter.SetAllow(DefDatabase<ThingDef>.GetNamed(name), true);
            }
        }

        map.zoneManager.RegisterZone(stockpile);
        foreach (var cell in cells)
        {
            stockpile.AddCell(cell);
        }

        if (dropSpot != null)
        {
            var spot = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(dropSpot));
            spot.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(spot, map.Center - new IntVec3(DropSpotDistance, 0, 0), map);
            Named.ids["drop spot"] = spot.thingIDNumber;
        }

        // The game shuffles a zone's cells the first time something asks for them; here both peers do it alike.
        Emit("trade_layout", new { cells = stockpile.Cells.Count, drop_spot = dropSpot });
    }

    // The defs a request is about, null for every item.
    private static HashSet<ThingDef> GoodsDefs(JsonElement request)
    {
        return (request.ValueKind == JsonValueKind.Object) && request.TryGetProperty("defs", out var defs)
            ? Names(defs).Select(n => DefDatabase<ThingDef>.GetNamed(n)).ToHashSet()
            : null;
    }

    // The items on the ground, in the hands of any pawn and in drop pods; not what a pawn, a trader's too, keeps in its
    // inventory, wears or wields.
    private static List<Thing> GoodsOn(Map map, HashSet<ThingDef> defs)
    {
        var things = new List<Thing>();
        ThingOwnerUtility.GetAllThingsRecursively(map, ThingRequest.ForGroup(ThingRequestGroup.HaulableEver), things,
            passCheck: holder => holder is not (PassingShip or Pawn_InventoryTracker or Pawn_ApparelTracker or Pawn_EquipmentTracker));
        return things.Where(t => (defs == null) || defs.Contains(t.def)).OrderBy(t => t.thingIDNumber).ToList();
    }

    // Whether goods lie on the ground, and all that do pass the check. Both games ask this after every tick, so it reads the
    // map's own list. GoodsOn also looks into every pawn and drop pod, and comes only once this holds.
    private static bool GoodsOnGround(HashSet<ThingDef> defs, Predicate<Thing> check)
    {
        var found = false;
        foreach (var thing in MapByName(null).listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver))
        {
            if ((defs != null) && !defs.Contains(thing.def))
            {
                continue;
            }

            if (!check(thing))
            {
                return false;
            }

            found = true;
        }

        return found;
    }

    private static bool IsInTradeZone(Thing thing)
    {
        return thing.Spawned && (thing.Map.zoneManager.ZoneAt(thing.Position)?.label == TradeZoneLabel);
    }

    // Every stack with its place, and every pawn that hauls one or has it queued, with its place and the job's target.
    private static object GoodsState(HashSet<ThingDef> defs)
    {
        var map = MapByName(null);
        var goods = GoodsOn(map, defs);
        return new
        {
            stacks = goods.ToDictionary(ThingName, t => new
            {
                def = t.def.defName,
                count = t.stackCount,
                t.PositionHeld.x,
                t.PositionHeld.z,
                stored = IsInTradeZone(t),
                held_by = t.Spawned || (t.SpawnedParentOrMe == null) ? null : ThingName(t.SpawnedParentOrMe),
            }),
            haulers = map.mapPawns.AllPawnsSpawned.OrderBy(p => p.thingIDNumber)
                .Select(p => (Pawn: p, Jobs: HaulsOf(p, goods)))
                .Where(h => h.Jobs.Length > 0)
                .ToDictionary(h => ThingName(h.Pawn), h => new { cell = h.Pawn.Position.ToString(), jobs = h.Jobs }),
        };
    }

    private static object[] HaulsOf(Pawn pawn, List<Thing> goods)
    {
        if (pawn.jobs == null)
        {
            return [];
        }

        return pawn.jobs.jobQueue.Select(q => q.job).Prepend(pawn.CurJob)
            .Where(j => (j != null) && ((j.def == JobDefOf.HaulToCell) || (j.def == JobDefOf.HaulToContainer)) && goods.Contains(j.targetA.Thing))
            .Select(j => (object)new
            {
                def = j.def.defName,
                load_id = j.loadID,
                thing = Target(j.targetA),
                to = Target(j.targetB),
                queued = j != pawn.CurJob,
            })
            .ToArray();
    }

    private static object SocialXp(string name)
    {
        var social = NamedPawn(name).skills.GetSkill(SkillDefOf.Social);
        return new { level = social.levelInt, total = social.XpTotalEarned + social.xpSinceLastLevel, today = social.xpSinceMidnight };
    }
}
