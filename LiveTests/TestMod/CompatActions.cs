using System;
using System.Linq;
using System.Runtime.CompilerServices;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;

namespace LiveTests;

// Multiplayer Compatibility's own test mod actions.
public static partial class Actions
{
    static partial void RegisterCasePack()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(GiveNamed));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(ClearAround));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(NameBuilder));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(RemoveAll));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlaceBlueprintNamed));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PickUpAndDeliver));
        RegisterFixtures();
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SpawnShooter));
    }

    /// <summary>
    /// Spawns "name", a new player colonist who can do violence and holds a revolver, on a free cell near the named
    /// thing "near", rested, fed and wanting recreation. For a case that needs a shooter whatever colonists the game
    /// generated: a quicktest colony may have none who can do violence.
    /// </summary>
    [DebugAction(Category, "Live: spawn shooter", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SpawnShooterRequest()
    {
        var request = Request();
        SpawnShooter(Str(request, "name"), Str(request, "near"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SpawnShooter(string name, string near)
    {
        RequireSynchronized("Spawning must be synchronized");
        Require((name != null) && !Named.ids.ContainsKey(name), $"{name} already exists");
        var center = NamedThing(near);
        Require(center is { Spawned: true }, $"{near} is not spawned");
        var map = center.Map;
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            canGeneratePawnRelations: false, mustBeCapableOfViolence: true,
            validatorPostGear: p => !p.skills.GetSkill(SkillDefOf.Shooting).TotallyDisabled));
        pawn.equipment.DestroyAllEquipment();
        pawn.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Gun_Revolver")));
        // Training refuses a tired or hungry pawn, and recreation ends a practice job once recreation is full.
        pawn.needs.rest.CurLevel = 1f;
        pawn.needs.food.CurLevel = 1f;
        pawn.needs.joy.CurLevel = 0.3f;
        var cell = GenRadial.RadialCellsAround(center.Position, 10, false)
            .Where(c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && (c.GetFirstPawn(map) == null))
            .DefaultIfEmpty(IntVec3.Invalid)
            .First();
        Require(cell.IsValid, $"No free cell near {near} for {name}");
        GenSpawn.Spawn(pawn, cell, map);
        Named.ids[name] = pawn.thingIDNumber;
        Emit("spawned", new { name, id = pawn.thingIDNumber, def = pawn.def.defName, downed = pawn.Downed });
    }

    static partial void RegisterFixtures();

    /// <summary>
    /// Clears the square of "radius" cells around the named thing "around" on every peer: rock, plants and other
    /// buildings are removed, impassable ground becomes soil. For a fixture that needs open ground around it whatever
    /// map the game generated, such as a shooting range's stand cells.
    /// </summary>
    [DebugAction(Category, "Live: clear", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ClearRequest()
    {
        var request = Request();
        ClearAround(Str(request, "around"), request.GetProperty("radius").GetInt32());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ClearAround(string around, int radius)
    {
        RequireSynchronized("Clearing must be synchronized");
        var center = NamedThing(around);
        Require(center is { Spawned: true }, $"{around} is not spawned");
        var map = center.Map;
        var keep = Named.ids.Values.ToHashSet();
        var cleared = 0;
        foreach (var cell in CellRect.CenteredOn(center.Position, radius).ClipInsideMap(map))
        {
            foreach (var thing in cell.GetThingList(map).ToList())
            {
                if (thing is Pawn || !thing.def.destroyable || keep.Contains(thing.thingIDNumber) || !(thing is Building || thing is Plant))
                {
                    continue;
                }

                thing.Destroy();
                cleared++;
            }

            if (cell.GetTerrain(map).passability != Traversability.Standable)
            {
                map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
            }
        }

        Emit("cleared", new { around, radius, cleared });
    }

    /// <summary>
    /// Puts "count" of item "def" into the inventory of the named pawn "to", on every peer; with "name", names the
    /// inventory's stack of that def.
    /// </summary>
    [DebugAction(Category, "Live: give", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void GiveRequest()
    {
        var request = Request();
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def != null, $"Unknown def {Str(request, "def")}");
        GiveNamed(Str(request, "to"), def.defName, request.GetProperty("count").GetInt32(), Str(request, "name"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void GiveNamed(string to, string defName, int count, string name)
    {
        RequireSynchronized("Giving must be synchronized");
        var pawn = NamedThing(to) as Pawn;
        Require(pawn?.inventory != null, $"{to} is not a pawn with an inventory");
        var def = DefDatabase<ThingDef>.GetNamed(defName);
        var left = count;
        while (left > 0)
        {
            var stack = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
            stack.stackCount = Math.Min(left, def.stackLimit);
            left -= stack.stackCount;
            Require(pawn.inventory.innerContainer.TryAdd(stack), $"{to} could not take {defName}");
        }

        // A stack added to one already held merges into it, so the name goes to the stack the inventory keeps.
        if (name != null)
        {
            Require(!Named.ids.ContainsKey(name), $"{name} already exists");
            Named.ids[name] = pawn.inventory.innerContainer.First(t => t.def == def).thingIDNumber;
        }

        Emit("given", new { to, def = defName, count, name, mass = MassUtility.GearAndInventoryMass(pawn), capacity = MassUtility.Capacity(pawn) });
    }
}
