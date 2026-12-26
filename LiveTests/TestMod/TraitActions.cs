using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;
using Verse.AI;

namespace LiveTests;

// Vanilla Traits Expanded: colonists with one trait of the mod each, ordered through the menu a right click opens. The
// layouts run as synchronized commands, so both peers start a case alike.
public static partial class Actions
{
    private const string Enemy = "enemy";

    // Rock that no colonist mines through during a case.
    private const int RockHitPoints = 10000000;

    // The pawns of the current case. The names are saved with the game, so a client that joined later has them too.
    private static string[] TraitPawns =>
        Named.ids.Keys.Where(n => ById(Named.ids[n]) is Pawn).OrderBy(n => n, System.StringComparer.Ordinal).ToArray();

    private static void RegisterTraits()
    {
        if (AccessTools.TypeByName("VanillaTraitsExpanded.TraitsManager") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(TraitLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(Newcomers));
        StateGroups["traits"] = _ => TraitState();
        StopConditions["drafted pawn elsewhere"] = request =>
        {
            var from = request.GetProperty("pawns").EnumerateArray().Select(n => n.GetString()).ToDictionary(n => n, n => NamedThing(n).Position);
            return () => from.Any(p => NamedThing(p.Key) is not Pawn { Spawned: true } pawn
                || (pawn.CurJobDef == JobDefOf.Wait_Combat && pawn.Position != p.Value));
        };
        StopConditions["order forgotten"] = request =>
        {
            var pawns = PawnsOf(request);
            var dropped = (IDictionary)ReadPath(TraitsManager, "absentMindedWithLastDiscardedTick");
            return () => pawns.Any(p => dropped.Contains(p) && (int)dropped[p] > 0 && p.CurJob is not { playerForced: true });
        };
        StopConditions["asleep"] = request =>
        {
            var pawns = PawnsOf(request);
            return () => pawns.All(p => p.jobs.curDriver?.asleep ?? false);
        };
    }

    private static object TraitsManager => AccessTools.Field("VanillaTraitsExpanded.TraitsManager:Instance").GetValue(null);

    private static Pawn[] PawnsOf(System.Text.Json.JsonElement request)
    {
        return request.GetProperty("pawns").EnumerateArray().Select(n => (Pawn)NamedThing(n.GetString())).ToArray();
    }

    /// <summary>
    /// Lays out a case on open, cleared ground near the first map's centre on every peer, in place of the earlier one.
    /// "pawns" lists new colonists: "name", "trait" (their only trait), "dx", "dz" and "asleep". The others wait until they
    /// get an order. "rocks" lists rock to mine, designated already: "name", "dx", "dz". "mortars" lists loaded mortars in
    /// the same way, and "weapons" revolvers. "animals" is how many tame hares there are, and with "enemy" a stunned enemy
    /// stands on the site. For example {"pawns": [{"name": "rebel", "trait": "VTE_Rebel", "dx": 0, "dz": 0}], "rocks":
    /// [{"name": "rock", "dx": 5, "dz": 0}]}.
    /// </summary>
    [DebugAction(Category, "Live: trait layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void TraitLayoutRequest()
    {
        TraitLayout(Request().GetRawText());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void TraitLayout(string json)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var layout = System.Text.Json.JsonDocument.Parse(json).RootElement;
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        foreach (var name in TraitPawns)
        {
            NamedThing(name).Destroy();
            Named.ids.Remove(name);
        }

        ClearSite(map, SiteAround(center));
        // The colony's own colonists would mine the rocks too.
        WorkOff(WorkTypeDefOf.Mining.defName);
        if (layout.TryGetProperty("rocks", out var rocks))
        {
            foreach (var entry in rocks.EnumerateArray())
            {
                var rock = GenSpawn.Spawn(ThingDefOf.Granite, center + Offset(entry), map);
                rock.HitPoints = RockHitPoints;
                map.designationManager.AddDesignation(new Designation(rock, DesignationDefOf.Mine));
                Named.ids[Str(entry, "name")] = rock.thingIDNumber;
            }
        }

        if (layout.TryGetProperty("mortars", out var mortars))
        {
            foreach (var entry in mortars.EnumerateArray())
            {
                var def = DefDatabase<ThingDef>.GetNamed("Turret_Mortar");
                var mortar = (Building_TurretGun)ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
                mortar.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(mortar, center + Offset(entry), map);
                mortar.gun.TryGetComp<CompChangeableProjectile>().LoadShell(DefDatabase<ThingDef>.GetNamed("Shell_HighExplosive"), 1);
                mortar.TryGetComp<CompRefuelable>()?.Refuel(1);
                Named.ids[Str(entry, "name")] = mortar.thingIDNumber;
            }
        }

        if (layout.TryGetProperty("weapons", out var weapons))
        {
            foreach (var entry in weapons.EnumerateArray())
            {
                var weapon = GenSpawn.Spawn(DefDatabase<ThingDef>.GetNamed("Gun_Revolver"), center + Offset(entry), map);
                Named.ids[Str(entry, "name")] = weapon.thingIDNumber;
            }
        }

        foreach (var entry in layout.GetProperty("pawns").EnumerateArray())
        {
            var pawn = TraitPawn(DefDatabase<TraitDef>.GetNamed(Str(entry, "trait")));
            GenSpawn.Spawn(pawn, center + Offset(entry), map);
            NameTraitPawn(Str(entry, "name"), pawn);
            pawn.workSettings.EnableAndInitializeIfNotAlreadyInitialized();
            foreach (var work in DefDatabase<WorkTypeDef>.AllDefsListForReading.Where(w => !pawn.WorkTypeIsDisabled(w)))
            {
                pawn.workSettings.SetPriority(work, work == WorkTypeDefOf.Mining ? 1 : 0);
            }

            var sleeps = Flag(entry, "asleep");
            for (var hour = 0; hour < GenDate.HoursPerDay; hour++)
            {
                pawn.timetable.SetAssignment(hour, sleeps ? TimeAssignmentDefOf.Sleep : TimeAssignmentDefOf.Work);
            }

            pawn.needs.food.CurLevel = pawn.needs.food.MaxLevel;
            pawn.needs.rest.CurLevel = sleeps ? 0.1f : pawn.needs.rest.MaxLevel;
            pawn.jobs.StartJob(sleeps ? JobMaker.MakeJob(JobDefOf.LayDown, pawn.Position) : LongWait(), JobCondition.InterruptForced);
        }

        for (var i = 0; i < Int(layout, "animals", 0); i++)
        {
            var hare = PawnGenerator.GeneratePawn(DefDatabase<PawnKindDef>.GetNamed("Hare"), Faction.OfPlayer);
            GenSpawn.Spawn(hare, center + new IntVec3(i, 0, -4), map);
            NameTraitPawn($"hare {i + 1}", hare);
            hare.jobs.StartJob(LongWait(), JobCondition.InterruptForced);
        }

        if (Flag(layout, Enemy))
        {
            var enemy = PawnGenerator.GeneratePawn(PawnKindDefOf.Pirate, Find.FactionManager.FirstFactionOfDef(FactionDefOf.Pirate));
            enemy.equipment.DestroyAllEquipment();
            GenSpawn.Spawn(enemy, center + new IntVec3(5, 0, 0), map);
            NameTraitPawn(Enemy, enemy);
            enemy.stances.stunner.StunFor(GenDate.TicksPerDay, null, addBattleLog: false, showMote: false);
        }

        Emit("trait_layout", new { cell = center.ToString(), pawns = TraitPawns });
    }

    private static IntVec3 Offset(System.Text.Json.JsonElement entry)
    {
        return new IntVec3(Int(entry, "dx", 0), 0, Int(entry, "dz", 0));
    }

    private static void NameTraitPawn(string name, Pawn pawn)
    {
        Named.ids[name] = pawn.thingIDNumber;
    }

    private static Job LongWait()
    {
        var job = JobMaker.MakeJob(JobDefOf.Wait);
        job.expiryInterval = GenDate.TicksPerDay;
        return job;
    }

    // An adult colonist who can fight and mine, with this trait and no other.
    private static Pawn TraitPawn(TraitDef trait)
    {
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            canGeneratePawnRelations: false,
            validatorPostGear: p => !p.WorkTagIsDisabled(WorkTags.Violent) && !p.WorkTypeIsDisabled(WorkTypeDefOf.Mining)));
        foreach (var other in pawn.story.traits.allTraits.ToList())
        {
            pawn.story.traits.RemoveTrait(other);
        }

        // Old injuries and addictions change the work speed, and some traits leave an effect behind.
        foreach (var hediff in pawn.health.hediffSet.hediffs.ToList())
        {
            pawn.health.RemoveHediff(hediff);
        }

        pawn.story.traits.GainTrait(new Trait(trait, trait.degreeDatas[0].degree, forced: true));
        pawn.equipment.DestroyAllEquipment();
        return pawn;
    }

    /// <summary>
    /// Generates "count" new colonists on every peer, as the game does for a joining pawn, and names them "newcomer 1" and
    /// so on. The state report "traits" has the traits each got.
    /// </summary>
    [DebugAction(Category, "Live: newcomers", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void NewcomersRequest()
    {
        Newcomers(Int(Request(), "count", 1));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Newcomers(int count)
    {
        RequireSynchronized("Generating pawns must be synchronized");
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        for (var i = 0; i < count; i++)
        {
            var pawn = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            GenSpawn.Spawn(pawn, center + new IntVec3(i - (count / 2), 0, 4), map);
            NameTraitPawn($"newcomer {i + 1}", pawn);
        }

        Emit("newcomers", new { count });
    }

    /// <summary>
    /// With "on", gives the mod's list of jobs that it never remembers as an order the content it has with Royalty and
    /// Biotech, on this peer. Without them some of these jobs are missing and leave an empty entry, and by luck that one also
    /// stops the mod from remembering an order that ended at once. With "on" false the empty entry is back.
    /// </summary>
    [DebugAction(Category, "Live: orders as with dlc", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void OrdersAsWithDlc()
    {
        var excluded = (HashSet<JobDef>)AccessTools.Field("VanillaTraitsExpanded.TryTakeOrderedJob_Patch:jobsToExclude").GetValue(null);
        var on = Flag(Request(), "on");
        // With the DLCs there is no empty entry to take out or put back.
        if (on)
        {
            excluded.Remove(null);
        }
        else if (JobDefOf.BestowingCeremony == null || JobDefOf.Deathrest == null)
        {
            excluded.Add(null);
        }

        Emit("orders_as_with_dlc", new { on, jobs = excluded.Count });
    }

    /// <summary>
    /// Selects the colonist "pawn" on this peer and right-clicks the thing "on", which opens the game's own menu of orders.
    /// Answers with its options. With "choose" it picks the order to do the work there, to man it or to equip it; otherwise the
    /// menu stays open.
    /// "chosen" says whether there was one: with "optional" there may be none, as for work the colonist does already.
    /// The menu asks for its options again and again while it is open.
    /// </summary>
    [DebugAction(Category, "Live: order menu", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void OrderMenu()
    {
        RequireInterface("Order from the interface, like a player");
        var request = Request();
        var pawn = (Pawn)NamedThing(Str(request, "pawn"));
        var on = NamedThing(Str(request, "on"));
        Find.Selector.ClearSelection();
        Find.Selector.Select(pawn, playSound: false, forceDesignatorDeselect: false);
        var options = FloatMenuMakerMap.GetOptions([pawn], on.DrawPos, out _);
        var menu = new FloatMenuMap(options, pawn.LabelCap, on.DrawPos) { vanishIfMouseDistant = false };
        Find.WindowStack.Add(menu);
        var labels = options.Select(o => o.Disabled ? $"({o.Label})" : o.Label).ToArray();
        var chosen = false;
        if (Flag(request, "choose"))
        {
            var order = options.SingleOrDefault(o => !o.Disabled && (o.Label.StartsWith("Prioritize") || o.Label.StartsWith("Man ")
                || o.Label.StartsWith("Equip ")));
            Require(order != null || Flag(request, "optional"), $"No order to work there: {string.Join(", ", labels)}");
            order?.Chosen(colonistOrdering: true, menu);
            chosen = order != null;
            Find.WindowStack.TryRemove(menu, doCloseSound: false);
        }

        Emit("order_menu", new { options = labels, chosen });
    }

    /// <summary>Closes the menu of orders on this peer, as Escape does. Answers whether it was still open.</summary>
    [DebugAction(Category, "Live: close order menu", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void CloseOrderMenu()
    {
        var menu = Find.WindowStack.WindowOfType<FloatMenuMap>();
        menu?.Close(doCloseSound: false);
        Emit("order_menu_closed", new { was_open = menu != null });
    }

    /// <summary>Banishes the tame animal or colonist "pawn" from this peer's interface, as the button does once confirmed.</summary>
    [DebugAction(Category, "Live: banish", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void BanishRequest()
    {
        RequireInterface("Banish from the interface, like a player");
        var name = Str(Request(), "pawn");
        PawnBanishUtility.Banish((Pawn)NamedThing(name));
        Emit("banish", new { pawn = name });
    }

    private static object TraitState()
    {
        var manager = TraitsManager;
        var forced = (IDictionary)ReadPath(manager, "forcedJobs");
        var dropped = (IDictionary)ReadPath(manager, "absentMindedWithLastDiscardedTick");
        return new
        {
            pawns = TraitPawns.Where(n => NamedThing(n) is Pawn { Spawned: true }).ToDictionary(n => n, n =>
            {
                var pawn = (Pawn)NamedThing(n);
                var thoughts = new List<Thought>();
                pawn.needs.mood?.thoughts.situational.AppendMoodThoughts(thoughts);
                return new
                {
                    traits = pawn.story?.traits.allTraits.Select(t => $"{t.def.defName} {t.Degree}").ToArray() ?? [],
                    cell = pawn.Position.ToString(),
                    job = pawn.CurJobDef?.defName,
                    target = pawn.CurJob?.targetA.Thing is { } target ? ThingName(target) : null,
                    forced = pawn.CurJob?.playerForced ?? false,
                    drafted = pawn.Drafted,
                    weapon = pawn.equipment?.Primary?.def.defName,
                    asleep = pawn.jobs.curDriver?.asleep ?? false,
                    work_speed = pawn.RaceProps.Humanlike ? pawn.GetStatValue(StatDefOf.WorkSpeedGlobal) : 0f,
                    // Below this the dark slows work.
                    dark = pawn.Map.glowGrid.GroundGlowAt(pawn.Position) < 0.5f,
                    remembers_order = forced.Contains(pawn),
                    // The game reuses the objects of ended jobs, so an order that ended can turn up as the current job.
                    remembers_current_job = forced.Contains(pawn) && forced[pawn] == (object)pawn.CurJob,
                    dropped_order_at = dropped.Contains(pawn) ? (int)dropped[pawn] : 0,
                    animals_mood = thoughts.Where(t => t.def.defName == "VTE_AnimalsInColony").Sum(t => t.MoodOffset()),
                };
            }),
            trait_defs = DefDatabase<TraitDef>.DefCount,
        };
    }
}
