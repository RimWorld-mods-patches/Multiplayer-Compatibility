using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;
using Verse.AI;

namespace LiveTests;

// Pick Up And Haul: a colonist who takes several stacks into its inventory and unloads them at a stockpile. The layout
// runs as a synchronized command, so both peers start a case from the same state. What the colonist does with the
// stacks is noted as it happens, since a pause a moment later would miss it.
public static partial class Actions
{
    private const int SiteHalfWidth = 15;

    private const int SiteHalfHeight = 5;

    private const string HaulZoneLabel = "Live haul stockpile";

    // What happened to hauled stacks on this peer since the last layout, in order.
    private static readonly List<object> HaulLog = [];

    private static void RegisterHauling()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(HaulLayout));
        StateGroups["hauling"] = HaulingState;
        StateGroups["haulables"] = HaulablesState;
        StateGroups["haul_log"] = _ => HaulLog.ToArray();
        // Patched before anything calls them, so that no caller can have them inlined.
        GuiHarmony.Patch(AccessTools.Method(typeof(Zone_Stockpile), nameof(Zone_Stockpile.Notify_ReceivedThing)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(NoteStored)));
        var comp = AccessTools.TypeByName("PickUpAndHaul.CompHauledToInventory");
        if (comp != null)
        {
            GuiHarmony.Patch(AccessTools.Method(comp, "RegisterHauledItem"),
                postfix: new HarmonyMethod(typeof(Actions), nameof(NotePickedUp)));
        }
    }

    // The mod registers every stack a pawn takes into its inventory to haul it. "held" is how many stacks the inventory
    // then holds. A stack that merged into one already held is gone, so its count is 0.
    private static void NotePickedUp(ThingComp __instance, Thing __0)
    {
        HaulLog.Add(new
        {
            what = "picked up", tick = Find.TickManager.TicksGame, id = __0.thingIDNumber, def = __0.def.defName,
            count = __0.stackCount, held = ((Pawn)__instance.parent).inventory.innerContainer.Count,
        });
    }

    // Called for a stack that lands on a cell of its own, not for one that merges into a stack stored there.
    private static void NoteStored(Zone_Stockpile __instance, Thing newItem)
    {
        if (__instance.label == HaulZoneLabel)
        {
            HaulLog.Add(new
            {
                what = "stored", tick = Find.TickManager.TicksGame, id = newItem.thingIDNumber, def = newItem.def.defName,
                count = newItem.stackCount, cell = newItem.Position.ToString(),
            });
        }
    }

    /// <summary>
    /// Lays out a hauling case on every peer, on open ground near the first map's centre: the named colonist "hauler" in
    /// the middle, with empty hands and inventory, on work time; a stockpile of high priority that takes only the things
    /// of "items" 10 cells east of it, three columns wide; and "items", forbidden, each {"name", "def", "count", "dx",
    /// "dz"} at that offset from the hauler, or with "kind" (a pawn kind, such as Hare) the corpse of one. Every other
    /// item on the map is forbidden, other stockpiles are gone, and the other colonists are drafted, so nothing else is
    /// hauled and nobody else hauls. A name an earlier layout used is given to the new item.
    /// </summary>
    [DebugAction(Category, "Live: haul layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void HaulLayoutRequest()
    {
        var request = Request();
        var hauler = NamedThing(Str(request, "hauler")) as Pawn;
        Require(hauler is { Spawned: true }, $"{Str(request, "hauler")} is not a spawned pawn");
        HaulLayout(hauler, request.GetProperty("items").GetRawText());
    }

    // With the hauler rather than its name this is a command of the map: a job that starts in it has the map's tick.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void HaulLayout(Pawn hauler, string itemsJson)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = hauler.Map;
        using var items = JsonDocument.Parse(itemsJson);

        hauler.drafter.Drafted = false;
        hauler.jobs.StopAll();
        hauler.carryTracker.DestroyCarriedThing();
        hauler.inventory.DestroyAll();
        for (var hour = 0; hour < GenDate.HoursPerDay; hour++)
        {
            hauler.timetable.SetAssignment(hour, TimeAssignmentDefOf.Work);
        }

        foreach (var other in map.mapPawns.FreeColonistsSpawned.Where(p => p != hauler).ToList())
        {
            other.drafter.Drafted = true;
        }

        foreach (var zone in map.zoneManager.AllZones.OfType<Zone_Stockpile>().ToList())
        {
            zone.Delete();
        }

        var center = SiteCenter(map);
        var site = SiteAround(center);
        ClearSite(map, site);
        foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver).OrderBy(t => t.thingIDNumber).ToList())
        {
            thing.SetForbidden(true, warnOnFail: false);
        }

        hauler.Position = center;
        hauler.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);

        var placed = new List<object>();
        var accepted = new HashSet<ThingDef>();
        foreach (var item in items.RootElement.EnumerateArray())
        {
            var cell = center + new IntVec3(Int(item, "dx", 0), 0, Int(item, "dz", 0));
            Require(site.Contains(cell), $"{cell} is outside the site");
            var thing = MakeHaulable(item, map, cell);
            accepted.Add(thing.def);
            Named.ids[Str(item, "name")] = thing.thingIDNumber;
            placed.Add(new { name = Str(item, "name"), id = thing.thingIDNumber, def = thing.def.defName, cell = cell.ToString() });
        }

        var stockpile = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager) { label = HaulZoneLabel };
        stockpile.settings.filter.SetDisallowAll();
        foreach (var filter in DefDatabase<SpecialThingFilterDef>.AllDefs)
        {
            stockpile.settings.filter.SetAllow(filter, true);
        }

        foreach (var def in accepted.OrderBy(d => d.defName))
        {
            stockpile.settings.filter.SetAllow(def, true);
        }

        stockpile.settings.Priority = StoragePriority.Critical;
        map.zoneManager.RegisterZone(stockpile);
        foreach (var cell in new CellRect(center.x + 10, center.z - 2, 3, 5))
        {
            stockpile.AddCell(cell);
        }

        // The game shuffles a zone's cells the first time something asks for them; here both peers do it alike.
        var cells = stockpile.Cells.Count;
        HaulLog.Clear();
        Emit("haul_layout", new { center = center.ToString(), cells, items = placed });
    }

    // The nearest cell to the map's centre with a site around it that has no fogged cell, in GenRadial's fixed order.
    private static IntVec3 SiteCenter(Map map)
    {
        var cell = GenRadial.RadialCellsAround(map.Center, 50, true)
            .Where(c => SiteAround(c).Cells.All(o => o.InBounds(map) && !o.Fogged(map)))
            .Where(c => c.Standable(map) && map.reachability.CanReachColony(c))
            .DefaultIfEmpty(IntVec3.Invalid).First();
        Require(cell.IsValid, "No open ground for a hauling case near the map's centre");
        return cell;
    }

    private static CellRect SiteAround(IntVec3 center)
    {
        return CellRect.CenteredOn(center, (2 * SiteHalfWidth) + 1, (2 * SiteHalfHeight) + 1);
    }

    private static void ClearSite(Map map, CellRect site)
    {
        foreach (var cell in site)
        {
            foreach (var thing in cell.GetThingList(map).Where(t => t is not Pawn && t.def.destroyable).ToList())
            {
                if (!thing.Destroyed)
                {
                    thing.Destroy();
                }
            }

            if (cell.GetTerrain(map).passability != Traversability.Standable)
            {
                map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
            }
        }
    }

    // Forbidden before it is spawned, so the item is on no list of things to haul until a player allows it.
    private static Thing MakeHaulable(JsonElement item, Map map, IntVec3 cell)
    {
        if (Str(item, "kind") is { } kind)
        {
            var pawn = PawnGenerator.GeneratePawn(DefDatabase<PawnKindDef>.GetNamed(kind));
            GenSpawn.Spawn(pawn, cell, map);
            pawn.Kill(null);
            Require(pawn.Corpse is { Spawned: true }, $"{kind} left no corpse");
            pawn.Corpse.SetForbidden(true, warnOnFail: false);
            return pawn.Corpse;
        }

        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(item, "def") ?? "");
        Require(def is { category: ThingCategory.Item }, $"{Str(item, "def")} is no item");
        var thing = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
        thing.stackCount = Int(item, "count", 1);
        Require(thing.stackCount <= def.stackLimit, $"A stack of {def.defName} holds at most {def.stackLimit}");
        thing.SetForbidden(true, warnOnFail: false);
        return GenSpawn.Spawn(thing, cell, map);
    }

    // What the named pawn "pawn" holds, and every stack the layout's stockpile takes: those in it by cell, and those
    // lying elsewhere.
    private static object HaulingState(JsonElement request)
    {
        var pawn = NamedPawn(Str(request, "pawn"));
        var map = pawn.Map;
        var stockpile = map.zoneManager.AllZones.OfType<Zone_Stockpile>().FirstOrDefault(z => z.label == HaulZoneLabel);
        Require(stockpile != null, "No hauling case is laid out");
        var stacks = map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
            .Where(t => stockpile.settings.filter.Allows(t.def))
            .OrderBy(t => t.thingIDNumber).ToList();
        return new
        {
            pawn.Drafted,
            carried = pawn.carryTracker.CarriedThing is { } carried ? Stack(carried) : null,
            inventory = pawn.inventory.innerContainer.OrderBy(t => t.thingIDNumber).Select(Stack).ToArray(),
            stored = stacks.Where(t => map.zoneManager.ZoneAt(t.Position) == stockpile).Select(Stack).ToArray(),
            // Items the colony started with are forbidden, and may be of the same def.
            loose = stacks.Where(t => map.zoneManager.ZoneAt(t.Position) != stockpile && !t.IsForbidden(Faction.OfPlayer))
                .Select(Stack).ToArray(),
        };
    }

    private static object Stack(Thing thing)
    {
        return new
        {
            id = thing.thingIDNumber, def = thing.def.defName, count = thing.stackCount,
            cell = thing.Spawned ? thing.Position.ToString() : null,
        };
    }

    // The map's shared list of things to haul, in the order the game walks it, which decides between equally near ones.
    // "distance" is the squared distance to the named pawn "pawn", which Pick Up And Haul sorts by.
    private static object HaulablesState(JsonElement request)
    {
        var pawn = NamedPawn(Str(request, "pawn"));
        return pawn.Map.listerHaulables.ThingsPotentiallyNeedingHauling()
            .Select(t => new { thing = ThingName(t), distance = (t.Position - pawn.Position).LengthHorizontalSquared })
            .ToArray();
    }
}
