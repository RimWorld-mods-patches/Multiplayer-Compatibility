using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;

namespace LiveTests;

// Vanilla Furniture Expanded - Power: a generator that runs on fresh human corpses, and generators whose output
// follows the mod's settings. The layouts run as synchronized commands, so both peers start a case alike.
public static partial class Actions
{
    private const string Generator = "generator";

    private static void RegisterPower()
    {
        if (AccessTools.TypeByName("VanillaPowerExpanded.CompSoulsPowerPlant") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(GeneratorLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlaceCorpse));
        StateGroups["generator"] = _ => GeneratorState();
    }

    /// <summary>
    /// Builds a new generator named "generator", of the def "def", on open, cleared ground near the first map's centre on
    /// every peer. With "hour" that map's clock is put forward to that hour first, for a generator that needs the sun.
    /// </summary>
    [DebugAction(Category, "Live: generator layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void GeneratorLayoutRequest()
    {
        var request = Request();
        var def = Str(request, "def");
        Require(DefDatabase<ThingDef>.GetNamedSilentFail(def ?? "") != null, $"No ThingDef {def}; is its mod loaded?");
        GeneratorLayout(def, Int(request, "hour", -1));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void GeneratorLayout(string def, int hour)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        var forward = hour < 0 ? 0 : ForwardClock(map, hour);

        var generator = SpawnOwned(def, center, map);
        Named.ids[Generator] = generator.thingIDNumber;
        Emit("generator_layout", new { cell = center.ToString(), id = generator.thingIDNumber, clock_forward = forward });
    }

    /// <summary>
    /// Puts the fresh corpse of a new, factionless human named "name" 9 cells from the generator on every peer, "dz"
    /// cells to the north. It is forbidden, so nobody buries it.
    /// </summary>
    [DebugAction(Category, "Live: place corpse", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PlaceCorpseRequest()
    {
        var request = Request();
        Require(Str(request, "name") != null, "The corpse needs a name");
        PlaceCorpse(Str(request, "name"), Int(request, "dz", 0));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlaceCorpse(string name, int dz)
    {
        RequireSynchronized("Placing a corpse must be synchronized");
        var generator = NamedThing(Generator);
        var pawn = PawnGenerator.GeneratePawn(PawnKindDefOf.Villager);
        GenSpawn.Spawn(pawn, generator.Position + new IntVec3(9, 0, dz), generator.Map);
        pawn.Kill(null);
        Require(pawn.Corpse is { Spawned: true }, "The human left no corpse");
        pawn.Corpse.SetForbidden(true, warnOnFail: false);
        Named.ids[name] = pawn.Corpse.thingIDNumber;
        Emit("corpse_placed", new { name, id = pawn.Corpse.thingIDNumber, cell = pawn.Corpse.Position.ToString() });
    }

    // The violence generator saves whether it is switched off, not on.
    private static object GeneratorState()
    {
        var generator = (ThingWithComps)NamedThing(Generator);
        var plant = generator.GetComp<CompPowerPlant>();
        var souls = plant.GetType().FullName == "VanillaPowerExpanded.CompSoulsPowerPlant";
        return new
        {
            output = plant.PowerOutput,
            off = souls ? (bool)AccessTools.Field(plant.GetType(), "SwitchIsOn").GetValue(plant) : (bool?)null,
            fuel = souls ? (float)AccessTools.Field(plant.GetType(), "fuel").GetValue(plant) : (float?)null,
            corpses = generator.Map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>()
                .Where(c => Named.ids.ContainsValue(c.thingIDNumber)).OrderBy(c => c.thingIDNumber)
                .ToDictionary(ThingName, c => c.GetRotStage().ToString()),
        };
    }
}
