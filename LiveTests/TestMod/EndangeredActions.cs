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

// Vanilla Animals Expanded - Endangered: a tame animal of the colony to release, or a hungry one that feeds itself. The
// layouts run as synchronized commands, so both peers start a case from the same state.
public static partial class Actions
{
    private const string TestAnimal = "animal";

    private const string RawFish = "AEXP_RawFish";

    // The framework's behaviours with a button that stops them: the training that shows it, the field it changes, and how a
    // test animal has the behaviour. The penguin digs when hungry by itself. The framework makes "gas" of any thing it is
    // told, and none of the suite's mods has a gas, so slime stands in for it.
    private static readonly Dictionary<string, (string Training, string Switch, Dictionary<string, object> Props)> Behaviours = new()
    {
        ["DigWhenHungry"] = ("VEF_DiggingDiscipline", "diggingOn", null),
        ["DigPeriodically"] = ("VEF_DiggingDiscipline", "diggingOn", new()
        {
            ["customThingToDig"] = new List<string> { RawFish }, ["customAmountToDig"] = new List<int> { 1 }, ["ticksToDig"] = 120,
        }),
        ["GasProducer"] = ("VEF_FumeRegulation", "productionOn", new() { ["gasType"] = Slime, ["rate"] = 1f }),
        ["CorpseDecayer"] = ("VEF_ControlledCorpseDecay", "decayingOn", new() { ["radius"] = 20, ["tickInterval"] = 120, ["nutritionGained"] = 0f }),
    };

    private const string Slime = "Filth_Slime";

    // What the framework takes off a corpse at each turn.
    private const int CorpseDamage = 5;

    // The test animal's behaviour, by its name above.
    private static string testBehaviour;

    private static void RegisterEndangered()
    {
        if (AccessTools.TypeByName("VanillaAnimalsExpandedEndangered.Pawn_GetGizmos_Patch") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(AnimalLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(KillTestAnimal));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SellTestAnimal));
        StateGroups["release"] = _ => ReleaseState();
        StateGroups["animals"] = _ => AnimalsState();
        StateGroups["behaviour"] = _ => BehaviourState();
        ExactConditions["animal acted"] = _ => () => Acted(Find.Maps.First());
        ExactConditions["fish dug"] = _ =>
        {
            var map = Find.Maps.First();
            return () => map.listerThings.ThingsOfDef(ThingDef.Named(RawFish)).Any();
        };
    }

    /// <summary>
    /// Puts "animal", a new tame and rested one of the pawn kind "kind", on bare ground near the first map's centre on every
    /// peer, restricted to the home area and with "food" percent of its food. All other animals, visitors and raw fish are removed.
    /// Without a kind it only removes them. With a "behaviour" of <see cref="Behaviours"/> it has that and the training to
    /// stop it, which needs Odyssey, and a corpse lies nearby if it is about corpses.
    /// </summary>
    [DebugAction(Category, "Live: animal layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void AnimalLayoutRequest()
    {
        var request = Request();
        var kind = Str(request, "kind");
        Require(kind == null || DefDatabase<PawnKindDef>.GetNamedSilentFail(kind) != null, $"Unknown pawn kind {kind}");
        var behaviour = Str(request, "behaviour");
        Require(behaviour == null || (kind != null && Behaviours.ContainsKey(behaviour)), $"No animal, or unknown behaviour {behaviour}");
        AnimalLayout(kind, Int(request, "food", 100), behaviour);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void AnimalLayout(string kind, int food, string behaviour)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        foreach (var old in map.mapPawns.AllPawnsSpawned.Where(p => p.IsAnimal || p.Faction != Faction.OfPlayer).ToList())
        {
            old.Destroy();
        }

        foreach (var fish in map.listerThings.ThingsOfDef(ThingDef.Named(RawFish)).ToList())
        {
            fish.Destroy();
        }

        foreach (var letter in Find.LetterStack.LettersListForReading.ToList())
        {
            Find.LetterStack.RemoveLetter(letter);
        }

        Named.ids.Remove(TestAnimal);
        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        if (kind != null)
        {
            var animal = PawnGenerator.GeneratePawn(new PawnGenerationRequest(DefDatabase<PawnKindDef>.GetNamed(kind), Faction.OfPlayer,
                canGeneratePawnRelations: false));
            GenSpawn.Spawn(animal, center, map);
            animal.needs.food.CurLevelPercentage = food / 100f;
            animal.needs.rest.CurLevel = animal.needs.rest.MaxLevel;
            animal.playerSettings.AreaRestrictionInPawnCurrentMap = map.areaManager.Home;
            Named.ids[TestAnimal] = animal.thingIDNumber;
            if (behaviour != null)
            {
                Train(animal, behaviour);
            }
        }

        testBehaviour = behaviour;
        Emit("animal_layout", new { kind });
    }

    private static void Train(Pawn animal, string behaviour)
    {
        var (training, _, values) = Behaviours[behaviour];
        if (values != null)
        {
            var props = (CompProperties)Activator.CreateInstance(AccessTools.TypeByName("VEF.AnimalBehaviours.CompProperties_" + behaviour));
            foreach (var (name, value) in values)
            {
                AccessTools.Field(props.GetType(), name).SetValue(props, value);
            }

            // Only this animal gets it, so the animals of the other cases stay the mods' own.
            var comp = (ThingComp)Activator.CreateInstance(props.compClass);
            comp.parent = animal;
            animal.AllComps.Add(comp);
            comp.Initialize(props);
        }

        if (behaviour == "CorpseDecayer")
        {
            var dead = PawnGenerator.GeneratePawn(new PawnGenerationRequest(animal.kindDef, canGeneratePawnRelations: false));
            GenSpawn.Spawn(dead, animal.Position + IntVec3.North, animal.Map);
            dead.Kill(null);
            dead.Corpse.SetForbidden(true);
        }

        animal.training.Train(DefDatabase<TrainableDef>.GetNamed(training), null, complete: true);
    }

    /// <summary>Kills "animal" on every peer.</summary>
    [DebugAction(Category, "Live: kill animal", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void KillTestAnimalRequest() => KillTestAnimal();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void KillTestAnimal()
    {
        RequireSynchronized("Killing must be synchronized");
        ((Pawn)NamedThing(TestAnimal)).Kill(null);
        Emit("animal_killed", new { });
    }

    /// <summary>Sells "animal" to the trader on the first map, on every peer, as a trade does. The animal then follows the caravan.</summary>
    [DebugAction(Category, "Live: sell animal", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SellTestAnimalRequest() => SellTestAnimal();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SellTestAnimal()
    {
        RequireSynchronized("Selling must be synchronized");
        var map = Find.Maps.First();
        var trader = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.TraderKind != null && p.Faction != Faction.OfPlayer);
        Require(trader != null, "There is no trader on the map");
        trader.trader.GiveSoldThingToTrader(NamedThing(TestAnimal), 1, map.mapPawns.FreeColonistsSpawned.First());
        Emit("animal_sold", new { to = trader.Faction.Name });
    }

    /// <summary>Vanilla Expanded Framework's options for animal behaviours, as this peer's game has them now.</summary>
    [DebugAction(Category, "Live: animal options", allowedGameStates = AllowedGameStates.Playing)]
    public static void AnimalOptions()
    {
        Emit("animal_options", new
        {
            options = AccessTools.GetDeclaredFields(AccessTools.TypeByName("VEF.AnimalBehaviours.AnimalBehaviours_Settings"))
                .Where(f => f.IsStatic && f.FieldType == typeof(bool)).ToDictionary(f => f.Name, f => (bool)f.GetValue(null)),
        });
    }

    // The animal as a player finds it on the map, and what every faction thinks of the colony.
    private static object ReleaseState()
    {
        var map = Find.Maps.First();
        var animal = Named.ids.TryGetValue(TestAnimal, out var id) ? map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id) : null;
        return new
        {
            animal = animal == null ? null : new
            {
                kind = animal.kindDef.defName, tame = animal.Faction == Faction.OfPlayer, cell = animal.Position.ToString(),
                trader = animal.Faction is { IsPlayer: false } other ? other.Name : null,
                area = animal.playerSettings?.AreaRestrictionInPawnCurrentMap?.Label,
                job = animal.CurJobDef?.defName, to = animal.CurJob?.targetA.Cell.ToString(),
            },
            corpse = map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>().Where(c => c.InnerPawn.thingIDNumber == id)
                .Select(c => new { tame = c.InnerPawn.Faction == Faction.OfPlayer, cell = c.Position.ToString() }).FirstOrDefault(),
            goodwill = Find.FactionManager.AllFactionsVisible.Where(f => !f.IsPlayer).OrderBy(f => f.loadID)
                .Select(f => new { id = f.loadID, def = f.def.defName, value = f.PlayerGoodwill }).ToArray(),
        };
    }

    // Whether the animal's behaviour is on, and what came of it so far.
    private static object BehaviourState()
    {
        var map = Find.Maps.First();
        if (testBehaviour == null || !Named.ids.TryGetValue(TestAnimal, out var id)
            || map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == id) is not { } animal)
        {
            return null;
        }

        var comp = animal.AllComps.First(c => c.GetType().Name == "Comp" + testBehaviour);
        return new
        {
            on = (bool)AccessTools.Field(comp.GetType(), Behaviours[testBehaviour].Switch).GetValue(comp),
            acted = Acted(map), cell = animal.Position.ToString(),
            made = Made(map).OrderBy(t => t.thingIDNumber).Select(t => new { id = t.thingIDNumber, def = t.def.defName, cell = t.Position.ToString() }).ToArray(),
            corpses = Corpses(map).Select(c => new { id = c.thingIDNumber, health = c.HitPoints }).ToArray(),
        };
    }

    private static bool Acted(Map map)
    {
        return testBehaviour == "CorpseDecayer" ? Corpses(map).Any(c => c.MaxHitPoints - c.HitPoints >= CorpseDamage) : Made(map).Any();
    }

    private static IEnumerable<Thing> Made(Map map)
    {
        return map.listerThings.ThingsOfDef(ThingDef.Named(testBehaviour == "GasProducer" ? Slime : RawFish));
    }

    private static IEnumerable<Corpse> Corpses(Map map)
    {
        return map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>().OrderBy(c => c.thingIDNumber);
    }

    private static object AnimalsState()
    {
        var map = Find.Maps.First();
        return new
        {
            animals = map.mapPawns.AllPawnsSpawned.Where(p => p.IsAnimal).OrderBy(p => p.thingIDNumber).Select(p => new
            {
                id = p.thingIDNumber, kind = p.kindDef.defName, gender = p.gender.ToString(), age = p.ageTracker.AgeBiologicalTicks,
                cell = p.Position.ToString(), wild = p.Faction == null, food = p.needs.food.CurLevelPercentage, job = p.CurJobDef?.defName,
            }).ToArray(),
            fish = map.listerThings.ThingsOfDef(ThingDef.Named(RawFish)).OrderBy(t => t.thingIDNumber)
                .Select(t => new { id = t.thingIDNumber, count = t.stackCount, cell = t.Position.ToString() }).ToArray(),
            letters = Find.LetterStack.LettersListForReading.Select(l => l.Label.ToString()).ToArray(),
        };
    }
}
