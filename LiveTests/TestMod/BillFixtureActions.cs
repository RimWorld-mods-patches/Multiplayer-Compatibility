using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;

namespace LiveTests;

// Fixtures for cases about which ingredients a bill's worker picks: a colonist who does one kind of work, food and
// corpses that rot at chosen times at chosen distances from a workbench, a bill only that colonist does, and the
// removal of a thing. They run as synchronized commands, so both peers start a case from the same state.
public static partial class Actions
{
    private static void RegisterBillFixtures()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SpawnWorker));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SpawnRotting));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(AddBill));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(DestroyNamed));
    }

    /// <summary>
    /// Spawns "name", a new player colonist able to do "work" (a work type, such as Cooking) and doing nothing else,
    /// rested and fed, on a free cell near the named thing "near".
    /// </summary>
    [DebugAction(Category, "Live: spawn worker", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SpawnWorkerRequest()
    {
        var request = Request();
        var work = DefDatabase<WorkTypeDef>.GetNamedSilentFail(Str(request, "work") ?? "");
        Require(work != null, $"Unknown work type {Str(request, "work")}");
        SpawnWorker(Str(request, "name"), Str(request, "near"), work.defName);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SpawnWorker(string name, string near, string workName)
    {
        RequireSynchronized("Spawning must be synchronized");
        Require((name != null) && !Named.ids.ContainsKey(name), $"{name} already exists");
        var center = NamedThing(near);
        Require(center is { Spawned: true }, $"{near} is not spawned");
        var work = DefDatabase<WorkTypeDef>.GetNamed(workName);
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            canGeneratePawnRelations: false, validatorPostGear: p => !p.WorkTypeIsDisabled(work)));
        pawn.workSettings.EnableAndInitialize();
        foreach (var type in DefDatabase<WorkTypeDef>.AllDefs)
        {
            pawn.workSettings.SetPriority(type, 0);
        }

        pawn.workSettings.SetPriority(work, 1);
        pawn.needs.rest.CurLevel = 1f;
        pawn.needs.food.CurLevel = 1f;
        if (pawn.needs.joy != null)
        {
            pawn.needs.joy.CurLevel = 1f;
        }

        var cell = FreeCellAt(center, 1, 6);
        GenSpawn.Spawn(pawn, cell, center.Map);
        Named.ids[name] = pawn.thingIDNumber;
        Emit("spawned", new { name, id = pawn.thingIDNumber, def = pawn.def.defName, downed = pawn.Downed });
    }

    /// <summary>
    /// Spawns "name", unforbidden, on a free cell "distance" cells or a little more from the named thing "near": a stack
    /// of "count" of the item "def", or with "kind" (a pawn kind, such as Hare) the corpse of a newly killed one. "rot"
    /// is the share of its time to rot that has already passed, from 0 (fresh) to below 1, so of two such things the
    /// one with the higher share rots first. Its cell joins the home area, where a colony keeps its food: Cook Spoiling
    /// First looks only there by default.
    /// </summary>
    [DebugAction(Category, "Live: spawn rotting", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SpawnRottingRequest()
    {
        var request = Request();
        var kind = Str(request, "kind");
        var def = Str(request, "def");
        Require((kind == null) != (def == null), "Give either an item \"def\" or a pawn \"kind\" for a corpse");
        Require((kind == null) || (DefDatabase<PawnKindDef>.GetNamedSilentFail(kind) != null), $"Unknown pawn kind {kind}");
        Require((def == null) || (DefDatabase<ThingDef>.GetNamedSilentFail(def)?.category == ThingCategory.Item), $"{def} is not an item");
        var rot = request.GetProperty("rot").GetSingle();
        Require(rot is >= 0f and < 1f, $"rot is a share from 0 to below 1, not {rot}");
        var count = request.TryGetProperty("count", out var c) ? c.GetInt32() : 1;
        SpawnRotting(Str(request, "name"), def, kind, count, Str(request, "near"), request.GetProperty("distance").GetInt32(), rot);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SpawnRotting(string name, string defName, string kindName, int count, string near, int distance, float rot)
    {
        RequireSynchronized("Spawning must be synchronized");
        Require((name != null) && !Named.ids.ContainsKey(name), $"{name} already exists");
        var center = NamedThing(near);
        Require(center is { Spawned: true }, $"{near} is not spawned");
        var map = center.Map;
        var cell = FreeCellAt(center, distance, distance + 6);
        Thing thing;
        if (kindName != null)
        {
            var pawn = PawnGenerator.GeneratePawn(DefDatabase<PawnKindDef>.GetNamed(kindName));
            GenSpawn.Spawn(pawn, cell, map);
            pawn.Kill(null);
            thing = pawn.Corpse;
            Require(thing is { Spawned: true }, $"{kindName} left no corpse");
        }
        else
        {
            var def = DefDatabase<ThingDef>.GetNamed(defName);
            thing = ThingMaker.MakeThing(def);
            thing.stackCount = Math.Min(count, def.stackLimit);
            GenSpawn.Spawn(thing, cell, map);
        }

        var rottable = thing.TryGetComp<CompRottable>();
        Require(rottable != null, $"{thing.def.defName} does not rot");
        rottable.RotProgress = rot * rottable.PropsRot.TicksToRotStart;
        thing.SetForbidden(false, false);
        map.areaManager.Home[cell] = true;
        Named.ids[name] = thing.thingIDNumber;
        Emit("spawned", new { name, id = thing.thingIDNumber, def = thing.def.defName, cell = cell.ToString(), ticks_to_rot = rottable.TicksUntilRotAtCurrentTemp });
    }

    /// <summary>
    /// Adds a bill of "recipe" to the named workbench "on", repeated forever and done only by the named colonist "pawn".
    /// With "only", a thing def such as RawPotatoes, the bill takes no other ingredient, so food or corpses an earlier
    /// case left on the map are not picked.
    /// </summary>
    [DebugAction(Category, "Live: add bill", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void AddBillRequest()
    {
        var request = Request();
        var recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(Str(request, "recipe") ?? "");
        Require(recipe != null, $"Unknown recipe {Str(request, "recipe")}");
        var only = Str(request, "only");
        Require((only == null) || (DefDatabase<ThingDef>.GetNamedSilentFail(only) != null), $"Unknown thing def {only}");
        AddBill(Str(request, "on"), recipe.defName, Str(request, "pawn"), only);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void AddBill(string on, string recipeName, string pawnName, string onlyName)
    {
        RequireSynchronized("Bills set up a fixture, so they must be synchronized");
        var giver = NamedThing(on) as IBillGiver;
        Require(giver != null, $"{on} takes no bills");
        var recipe = DefDatabase<RecipeDef>.GetNamed(recipeName);
        Require(recipe.AllRecipeUsers.Contains(((Thing)giver).def), $"{on} has no recipe {recipeName}");
        var bill = (Bill_Production)recipe.MakeNewBill();
        bill.repeatMode = BillRepeatModeDefOf.Forever;
        bill.SetPawnRestriction(NamedPawn(pawnName));
        if (onlyName != null)
        {
            var only = DefDatabase<ThingDef>.GetNamed(onlyName);
            Require(recipe.fixedIngredientFilter.Allows(only), $"{recipeName} never takes {onlyName}");
            bill.ingredientFilter.SetDisallowAll();
            bill.ingredientFilter.SetAllow(only, true);
        }

        giver.BillStack.AddBill(bill);
        Emit("bill_added", new { on, recipe = recipeName, pawn = pawnName, only = onlyName, load_id = bill.GetUniqueLoadID() });
    }

    /// <summary>
    /// Destroys the named things "names" on every peer. With "if_present" a name already destroyed, or used up, is
    /// skipped, for a case that removes what is left of its fixtures. "defs" also destroys every item of those defs lying
    /// on the map, named or not, such as the part of a stack a worker split off and left behind. "carried_by" also
    /// destroys what each of those named pawns carries in its hands, such as the part of a stack it split off and picked
    /// up, which ends the job it was carrying it for.
    /// </summary>
    [DebugAction(Category, "Live: destroy", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DestroyRequest()
    {
        var request = Request();
        var names = request.GetProperty("names").EnumerateArray().Select(n => n.GetString()).ToArray();
        var defs = request.TryGetProperty("defs", out var list)
            ? list.EnumerateArray().Select(d => d.GetString()).ToArray()
            : new string[0];
        var carriers = request.TryGetProperty("carried_by", out var pawns)
            ? pawns.EnumerateArray().Select(n => n.GetString()).ToArray()
            : new string[0];
        foreach (var def in defs)
        {
            Require(DefDatabase<ThingDef>.GetNamedSilentFail(def ?? "") != null, $"Unknown def {def}; is its mod loaded?");
        }

        DestroyNamed(names, Flag(request, "if_present"), defs, carriers);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void DestroyNamed(string[] names, bool ifPresent, string[] defs, string[] carriers)
    {
        RequireSynchronized("Destroying must be synchronized");
        var destroyed = new List<string>();
        foreach (var name in names)
        {
            var thing = Named.ids.TryGetValue(name, out var id) ? ById(id) : null;
            Require(ifPresent || (thing != null), $"{name} is not on any map");
            if (thing is { Destroyed: false })
            {
                thing.Destroy();
                destroyed.Add(name);
            }
        }

        var items = Find.Maps.SelectMany(m => m.listerThings.AllThings)
            .Where(t => t.Spawned && defs.Contains(t.def.defName))
            .ToList();
        foreach (var item in items)
        {
            item.Destroy();
        }

        var carried = new Dictionary<string, string>();
        foreach (var name in carriers)
        {
            var pawn = NamedThing(name) as Pawn;
            Require(pawn?.carryTracker != null, $"{name} is not a pawn that carries things");
            var thing = pawn.carryTracker.CarriedThing;
            carried[name] = thing == null ? null : $"{thing.ThingID} x{thing.stackCount}";
            thing?.Destroy();
        }

        Emit("destroyed", new { names, destroyed, defs, items = items.Select(t => t.ThingID).ToArray(), carried });
    }

    // The first standable, unfogged, reachable cell without an item, building or pawn whose distance from the thing is
    // within the bounds, in GenRadial's fixed order, so every peer picks the same.
    private static IntVec3 FreeCellAt(Thing center, int min, int max)
    {
        var map = center.Map;
        var cell = GenRadial.RadialCellsAround(center.Position, max, true)
            .Where(c => c.DistanceTo(center.Position) >= min)
            .Where(c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && (c.GetFirstItem(map) == null)
                && (c.GetEdifice(map) == null) && (c.GetFirstPawn(map) == null) && map.reachability.CanReachColony(c))
            .DefaultIfEmpty(IntVec3.Invalid)
            .First();
        Require(cell.IsValid, $"No free cell {min} to {max} cells from {center.LabelShort}");
        return cell;
    }
}
