using System;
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

// Vanilla Social Interactions Expanded: colonists who teach, vent and work together, a prisoner's reputation, and the
// traits and inspirations the mod gives. The layouts and what the game decides by itself run as synchronized commands,
// so both peers start from the same state; what a player does is done from one player's interface.
public static partial class Actions
{
    private const string VsieNamespace = "VanillaSocialInteractionsExpanded.";

    private const string Teacher = "teacher", Pupil = "pupil", Prisoner = "prisoner", Inmate = "inmate";

    // How many colonists a series makes, each under a seed of its own.
    private const int SocialSeeds = 40;

    // The last series of each kind on this peer: a line for each seed.
    private static string[] traitsDeveloped, newcomers;

    // How many traits the mod drew for a colonist, those it rejected included.
    private static int traitsDrawn;

    // How often this player's interface asked for a mood that depends on a reputation.
    private static int reputationAsked;

    private static void RegisterSocial()
    {
        if (AccessTools.TypeByName(VsieNamespace + "VSIE_Utils") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(SocialLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SetReputation));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(ExpireReputation));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(Teach));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(BreakDown));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(DevelopTraits));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(MakeNewcomers));
        StateGroups["reputation"] = _ => ReputationState();
        StateGroups["reputation_asked"] = _ => reputationAsked;
        StateGroups["colonists"] = _ => SocialColonistsState();
        // Null until something asks the mod for it.
        StateGroups["manager_current"] = _ => ReferenceEquals(SocialManager,
            AccessTools.Field(VsieNamespace + "VSIE_Utils:sManager").GetValue(null) ?? SocialManager);
        StateGroups["worked_together"] = _ => WorkedTogetherState();
        StateGroups["learning"] = _ => new[] { Teacher, Pupil }.ToDictionary(n => n, n => NamedThing(n).GetStatValue(StatDefOf.GlobalLearningFactor));
        StateGroups["inspirations"] = _ => InspirationsState();
        StateGroups["traits_developed"] = _ => traitsDeveloped;
        StateGroups["newcomers"] = _ => newcomers;
        ExactConditions["both build"] = _ =>
        {
            var builders = new[] { (Pawn)NamedThing(Teacher), (Pawn)NamedThing(Pupil) };
            return () => builders.All(b => b.CurJobDef == JobDefOf.FinishFrame && !b.pather.Moving);
        };
        ExactConditions["vented"] = _ =>
        {
            var (venter, friend) = ((Pawn)NamedThing(Teacher), (Pawn)NamedThing(Pupil));
            return () => HasMemory(friend, "VSIE_VentedOnMe") && venter.CurJobDef?.defName != "VSIE_VentToFriend";
        };
        GuiHarmony.Patch(AccessTools.Method(VsieNamespace + "Thought_SocialEnvironment:MoodOffset"),
            prefix: new HarmonyMethod(typeof(Actions), nameof(CountReputationAsked)));
        GuiHarmony.Patch(AccessTools.Method(VsieNamespace + "SocialInteractionsManager:RandomTraitDegree"),
            prefix: new HarmonyMethod(typeof(Actions), nameof(CountTraitDrawn)));
    }

    private static void CountReputationAsked()
    {
        if (Multiplayer.Client.Multiplayer.InInterface)
        {
            reputationAsked++;
        }
    }

    private static void CountTraitDrawn() => traitsDrawn++;

    /// <summary>
    /// Lays out a social case on every peer, on open, cleared ground near the first map's centre. Two new colonists stand
    /// there drafted, as all colonists are: "teacher", good at everything, and "pupil", who is good at building only. With
    /// "frames" there are two big frames with their materials, and with "prisoners" two prisoners of one faction,
    /// "prisoner" and "inmate", who stay where they are.
    /// </summary>
    [DebugAction(Category, "Live: social layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SocialLayoutRequest()
    {
        var request = Request();
        SocialLayout(Flag(request, "frames"), Flag(request, "prisoners"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SocialLayout(bool frames, bool prisoners)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        foreach (var name in new[] { Teacher, Pupil, Prisoner, Inmate }.Where(Named.ids.ContainsKey))
        {
            if (NamedThing(name) is { Destroyed: false } old)
            {
                old.Destroy();
            }

            Named.ids.Remove(name);
        }

        ClearSite(map, SiteAround(center));
        SpawnSocial(Teacher, Faction.OfPlayer, 14, center + new IntVec3(-1, 0, 0), map);
        SpawnSocial(Pupil, Faction.OfPlayer, 4, center + new IntVec3(1, 0, 0), map);
        foreach (var colonist in map.mapPawns.FreeColonistsSpawned.ToList())
        {
            colonist.drafter.Drafted = true;
        }

        if (frames)
        {
            SpawnSocialFrame(center + new IntVec3(-3, 0, 2), map);
            SpawnSocialFrame(center + new IntVec3(2, 0, 2), map);
        }

        if (prisoners)
        {
            var faction = Find.FactionManager.AllFactionsVisibleInViewOrder.Where(f => !f.IsPlayer && f.def.humanlikeFaction && !f.HostileTo(Faction.OfPlayer))
                .OrderBy(f => f.loadID).First();
            foreach (var (name, dx) in new[] { (Prisoner, -2), (Inmate, 2) })
            {
                var pawn = SpawnSocial(name, faction, 4, center + new IntVec3(dx, 0, -3), map);
                pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                // Without a prison they would walk away.
                pawn.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Wait, GenDate.TicksPerDay), JobCondition.InterruptForced);
            }
        }

        Emit("social_layout", new { center = center.ToString() });
    }

    private static Pawn SpawnSocial(string name, Faction faction, int skill, IntVec3 cell, Map map)
    {
        var pawn = MakeSocialPawn(faction);
        foreach (var trait in pawn.story.traits.allTraits.ToList())
        {
            pawn.story.traits.RemoveTrait(trait);
        }

        foreach (var record in pawn.skills.skills)
        {
            record.Level = record.def == SkillDefOf.Construction ? 8 : skill;
            record.passion = Passion.None;
            record.xpSinceLastLevel = 0;
        }

        foreach (var need in new Need[] { pawn.needs.food, pawn.needs.rest, pawn.needs.joy }.Where(n => n != null))
        {
            need.CurLevel = need.MaxLevel;
        }

        GenSpawn.Spawn(pawn, cell, map);
        Named.ids[name] = pawn.thingIDNumber;
        return pawn;
    }

    // A healthy adult who can do any work, so that nothing in a case depends on who comes up.
    private static Pawn MakeSocialPawn(Faction faction)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, faction,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false, mustBeCapableOfViolence: true, fixedBiologicalAge: 30,
                fixedChronologicalAge: 30));
            if (pawn.CombinedDisabledWorkTags == WorkTags.None)
            {
                pawn.health.RemoveAllHediffs();
                return pawn;
            }

            pawn.Discard();
        }

        throw new InvalidOperationException("No pawn who can do any work came up");
    }

    // Takes one builder most of an hour.
    private static void SpawnSocialFrame(IntVec3 cell, Map map)
    {
        var def = DefDatabase<ThingDef>.GetNamed("MultiAnalyzer");
        var frame = (Frame)ThingMaker.MakeThing(def.frameDef);
        frame.SetFaction(Faction.OfPlayer);
        GenSpawn.Spawn(frame, cell, map, Rot4.North);
        foreach (var cost in def.CostList)
        {
            var material = ThingMaker.MakeThing(cost.thingDef);
            material.stackCount = cost.count;
            Require(frame.resourceContainer.TryAdd(material), $"The frame refused {cost.count} {cost.thingDef.defName}");
        }
    }

    /// <summary>Has the inmate think "opinion" of the prisoner on every peer, in place of what they thought before.</summary>
    [DebugAction(Category, "Live: set reputation", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SetReputationRequest()
    {
        SetReputation(Int(Request(), "opinion", 0));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SetReputation(int opinion)
    {
        RequireSynchronized("Changing an opinion must be synchronized");
        Think((Pawn)NamedThing(Inmate), (Pawn)NamedThing(Prisoner), opinion);
        Emit("reputation_set", new { opinion });
    }

    private static void Think(Pawn pawn, Pawn of, int opinion)
    {
        var memories = pawn.needs.mood.thoughts.memories;
        var def = DefDatabase<ThoughtDef>.GetNamed("DeepTalk");
        memories.RemoveMemoriesOfDefWhereOtherPawnIs(def, of);
        var memory = (Thought_MemorySocial)ThoughtMaker.MakeThought(def);
        memories.TryGainMemory(memory, of);
        memory.opinionOffset = opinion;
    }

    /// <summary>
    /// Lets the mod's hour with the prisoner's reputation be over on every peer, so that the next one who asks for it has it
    /// worked out anew.
    /// </summary>
    [DebugAction(Category, "Live: expire reputation", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ExpireReputationRequest()
    {
        ExpireReputation(SpawnedSocial(Prisoner));
    }

    // With the pawn this is a command of the pawn's map, as in EndJob: the mod compares the tick with the map's clock.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ExpireReputation(Pawn prisoner)
    {
        RequireSynchronized("Changing the mod's cache must be synchronized");
        var cached = CachedReputation(prisoner);
        Require(cached != null, "The mod has no reputation of the prisoner yet");
        AccessTools.Field(cached.GetType(), "updateTick").SetValue(cached, Find.TickManager.TicksGame - GenDate.TicksPerHour * 2);
        reputationAsked = 0;
        Emit("reputation_expired", new { });
    }

    /// <summary>Selects the prisoner on this peer and opens their needs, which then stay open.</summary>
    [DebugAction(Category, "Live: watch prisoner", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void WatchPrisoner()
    {
        RequireInterface("Open a tab from the interface, like a player");
        Find.Selector.ClearSelection();
        Find.Selector.Select(NamedThing(Prisoner), playSound: false, forceDesignatorDeselect: false);
        Require(InspectPaneUtility.OpenTab(typeof(ITab_Pawn_Needs)) != null, "The prisoner has no needs tab");
        Emit("prisoner_watched", new { });
    }

    private static Pawn SpawnedSocial(string name)
    {
        var pawn = NamedThing(name) as Pawn;
        Require(pawn is { Spawned: true }, $"{name} is not a spawned pawn");
        return pawn;
    }

    private static object CachedReputation(Pawn prisoner)
    {
        var cache = (IDictionary)AccessTools.Field(VsieNamespace + "VSIE_Utils:averageOpinionOfCache").GetValue(null);
        return cache[prisoner];
    }

    // What the mod last worked out, and the mood that comes of it. Reads fields only: asking the mod can change it.
    private static object ReputationState()
    {
        if (!Named.ids.ContainsKey(Prisoner) || NamedThing(Prisoner) is not Pawn pawn)
        {
            return null;
        }

        return new
        {
            tick = Find.TickManager.TicksGame,
            average = CachedReputation(pawn) is { } cached ? (float)ReadPath(cached, "value") : (float?)null,
            mood = pawn.needs.mood.CurLevel,
        };
    }

    /// <summary>
    /// Has the teacher teach the pupil on every peer, as when the game chooses that interaction by itself: the mod decides
    /// on a skill when it is asked how likely the interaction is.
    /// </summary>
    [DebugAction(Category, "Live: teach", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void TeachRequest()
    {
        Teach(SpawnedSocial(Teacher));
    }

    // A command of the teacher's map, so that the interaction has the time of its clock.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Teach(Pawn teacher)
    {
        RequireSynchronized("An interaction must be synchronized");
        var pupil = (Pawn)NamedThing(Pupil);
        var def = DefDatabase<InteractionDef>.GetNamed("VSIE_Teaching");
        // They may have just had a chat.
        AccessTools.Field(typeof(Pawn_InteractionsTracker), "lastInteractionTime").SetValue(teacher.interactions, -9999);
        Require(def.Worker.RandomSelectionWeight(teacher, pupil) > 0, "The teacher has nothing to teach");
        Require(teacher.interactions.TryInteractWith(pupil, def), "The teacher cannot talk to the pupil");
        Emit("taught", new { });
    }

    /// <summary>
    /// Makes the teacher and the pupil best friends on every peer and lets the teacher's mood break, for which the mod has them
    /// vent to a friend nearby instead.
    /// </summary>
    [DebugAction(Category, "Live: break down", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void BreakDownRequest()
    {
        BreakDown(SpawnedSocial(Teacher));
    }

    // A command of the teacher's map, so that the job which starts in it has the time of its clock.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void BreakDown(Pawn teacher)
    {
        RequireSynchronized("A mental break must be synchronized");
        var pupil = (Pawn)NamedThing(Pupil);
        // The mod asks only pawns with a relation.
        teacher.relations.AddDirectRelation(DefDatabase<PawnRelationDef>.GetNamed("VSIE_BestFriend"), pupil);
        Think(teacher, pupil, 60);
        Think(pupil, teacher, 60);
        teacher.drafter.Drafted = false;
        teacher.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.Wander_Sad, causedByMood: true);
        Emit("broken_down", new { state = teacher.MentalStateDef?.defName, job = teacher.CurJobDef?.defName });
    }

    private static bool HasMemory(Pawn pawn, string def) => pawn.needs.mood.thoughts.memories.Memories.Any(m => m.def.defName == def);

    private static object SocialColonistsState()
    {
        return new[] { Teacher, Pupil }.Where(Named.ids.ContainsKey).Select(n => (Name: n, Pawn: (Pawn)NamedThing(n))).ToDictionary(p => p.Name, p => new
        {
            job = p.Pawn.CurJobDef?.defName,
            mental_state = p.Pawn.MentalStateDef?.defName,
            skills = p.Pawn.skills.skills.ToDictionary(s => s.def.defName, s => s.levelInt),
            // The game's total leaves out what counts towards the next level.
            xp = p.Pawn.skills.skills.Sum(s => s.XpTotalEarned + s.xpSinceLastLevel),
            memories = p.Pawn.needs.mood.thoughts.memories.Memories.Select(m => m.def.defName).OrderBy(d => d, StringComparer.Ordinal).ToArray(),
        });
    }

    private static GameComponent SocialManager =>
        Current.Game.components.First(c => c.GetType().FullName == VsieNamespace + "SocialInteractionsManager");

    // For how many ticks the two builders have worked near each other, as the game that is played has it. The mod may have
    // kept another game's.
    private static object WorkedTogetherState()
    {
        var workers = (IDictionary)ReadPath(SocialManager, "pawnsWithWorkers");
        return new[] { (Of: Teacher, With: Pupil), (Of: Pupil, With: Teacher) }.ToDictionary(p => p.Of, p =>
            workers[NamedThing(p.Of)] is { } own && ((IDictionary)ReadPath(own, "workersWithWorkingTicks"))[NamedThing(p.With)] is { } time
                ? (int)ReadPath(time, "workTick") : (int?)null);
    }

    // The inspiration the teacher would get under each seed.
    private static object InspirationsState()
    {
        var handler = ((Pawn)NamedThing(Teacher)).mindState.inspirationHandler;
        return Enumerable.Range(0, 100).Select(seed =>
        {
            Rand.PushState(seed);
            try
            {
                return handler.GetRandomAvailableInspirationDef()?.defName;
            }
            finally
            {
                Rand.PopState();
            }
        }).ToArray();
    }

    /// <summary>
    /// Has the mod give each of a series of colonists a new trait on every peer, each under a seed of its own, as it does on
    /// some birthdays, and removes them again. Reports how many traits it drew for them.
    /// </summary>
    [DebugAction(Category, "Live: develop traits", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DevelopTraitsRequest()
    {
        DevelopTraits();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void DevelopTraits()
    {
        RequireSynchronized("Developing traits must be synchronized");
        var manager = SocialManager;
        var letters = Find.LetterStack.LettersListForReading.ToList();
        traitsDrawn = 0;
        traitsDeveloped = SocialSeries(pawn =>
        {
            var before = pawn.story.traits.allTraits.ToList();
            AccessTools.Method(manager.GetType(), "TryDevelopNewTrait").Invoke(manager, [pawn, "VSIE.BirthdayEvent"]);
            AccessTools.Method(manager.GetType(), "RemoveDestroyedPawn").Invoke(manager, [pawn]);
            return Traits(pawn.story.traits.allTraits.Except(before));
        });
        foreach (var letter in Find.LetterStack.LettersListForReading.Except(letters).ToList())
        {
            Find.LetterStack.RemoveLetter(letter);
        }

        Emit("traits_developed", new { drawn = traitsDrawn, gained = traitsDeveloped.Count(t => t != "") });
    }

    /// <summary>Makes a series of colonists on every peer, each under a seed of its own, notes their traits and removes them again.</summary>
    [DebugAction(Category, "Live: make newcomers", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void MakeNewcomersRequest()
    {
        MakeNewcomers();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MakeNewcomers()
    {
        RequireSynchronized("Making colonists must be synchronized");
        newcomers = SocialSeries(pawn => Traits(pawn.story.traits.allTraits));
        Emit("newcomers_made", new { });
    }

    private static string[] SocialSeries(Func<Pawn, string> note)
    {
        return Enumerable.Range(0, SocialSeeds).Select(seed =>
        {
            Rand.PushState(seed);
            try
            {
                var pawn = MakeSocialPawn(Faction.OfPlayer);
                var line = note(pawn);
                pawn.Discard();
                return line;
            }
            finally
            {
                Rand.PopState();
            }
        }).ToArray();
    }

    private static string Traits(IEnumerable<Trait> traits) => string.Join(", ", traits.Select(t => $"{t.def.defName} {t.Degree}"));
}
