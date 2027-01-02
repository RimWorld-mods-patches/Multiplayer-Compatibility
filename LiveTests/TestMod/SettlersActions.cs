using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using Verse;
using Verse.AI;

namespace LiveTests;

// Vanilla Factions Expanded - Settlers: a colony with silver for the protection fee, a caravan with a wanted criminal at a
// settlement, players at five finger fillet tables, a muffalo next to chemshine, and a bounty with its hideout. The layouts
// and what the game decides by itself run as synchronized commands, so both peers start from the same state.
public static partial class Actions
{
    private const string WantedHediff = "Wanted";

    private const string WantedQuest = "VFES_Wanted";

    // The names of the caravan of a case, of the colonist in it, and of the wanted pawn.
    private const string WantedCaravan = "caravan", WantedEscort = "escort", WantedCriminal = "criminal";

    private const string ChemshineDrinker = "muffalo";

    private static void RegisterSettlers()
    {
        if (AccessTools.TypeByName("VFE_Settlers.Utilities.UtilityEvent") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(FeeLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(BringRaid));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SendTestLetter));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(WantedLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(FilletLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(MuffaloLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(MakeBounty));
        StateGroups["fee"] = _ => FeeState();
        StateGroups["turn_in"] = _ => TurnInState();
        StateGroups["fillet"] = _ => FilletState();
        StateGroups["muffalo"] = _ => MuffaloState();
        StateGroups["bounties"] = _ => BountiesState();
        StateGroups["hideout"] = _ => HideoutState();
        ExactConditions["raid arrived"] = _ =>
        {
            var map = Find.Maps.First();
            return () => map.mapPawns.AllPawnsSpawned.Any(IsRaider);
        };
        ExactConditions["chemshine drunk"] = _ =>
        {
            var before = ChemshineLeft();
            return () => ChemshineLeft() < before;
        };
    }

    private static bool IsRaider(Pawn pawn) => pawn.RaceProps.Humanlike && !pawn.IsPrisoner && pawn.HostileTo(Faction.OfPlayer);

    // What earlier cases left: raiders, queued raids, dialogs, letters and the pawns they made.
    private static void ClearSettlers(Map map)
    {
        Find.Storyteller.incidentQueue.Clear();
        map.MpComp().mapDialogs.Clear();
        foreach (var dialog in Find.WindowStack.Windows.OfType<Dialog_NodeTree>().ToList())
        {
            Find.WindowStack.TryRemove(dialog, doCloseSound: false);
        }

        foreach (var letter in Find.LetterStack.LettersListForReading.ToList())
        {
            Find.LetterStack.RemoveLetter(letter);
        }

        foreach (var raider in map.mapPawns.AllPawnsSpawned.Where(IsRaider).ToList())
        {
            raider.Destroy();
        }

        foreach (var left in Find.WorldObjects.Caravans.Where(c => c.IsPlayerControlled).ToList())
        {
            left.Destroy();
        }

        foreach (var name in Named.ids.Keys.Where(n => n is WantedEscort or WantedCriminal or ChemshineDrinker || n.StartsWith("player ")).ToList())
        {
            if (ById(Named.ids[name]) is { Destroyed: false } old)
            {
                old.Destroy();
            }

            Named.ids.Remove(name);
        }
    }

    /// <summary>
    /// Lays out the protection fee on every peer: the home map's silver is one stack of "silver", in the home area. Gold
    /// makes the colony rich enough for a fee above the mod's least, and for a raid of more than the least points, for which
    /// the game finds no strategy. What earlier cases left is removed. For example {"silver": 500}.
    /// </summary>
    [DebugAction(Category, "Live: fee layout", allowedGameStates = AllowedGameStates.Playing)]
    public static void FeeLayoutRequest() => FeeLayout(Int(Request(), "silver", 500));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void FeeLayout(int silver)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        Require(silver >= 1 && silver <= ThingDefOf.Silver.stackLimit, $"One stack holds 1 to {ThingDefOf.Silver.stackLimit} silver");
        var map = Find.Maps.First();
        ClearSettlers(map);
        foreach (var old in map.listerThings.ThingsOfDef(ThingDefOf.Silver).ToList())
        {
            old.Destroy();
        }

        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        var stack = ThingMaker.MakeThing(ThingDefOf.Silver);
        stack.stackCount = silver;
        GenSpawn.Spawn(stack, center, map);
        map.areaManager.Home[center] = true;
        for (var i = 1; i <= 6; i++)
        {
            var gold = ThingMaker.MakeThing(ThingDefOf.Gold);
            gold.stackCount = gold.def.stackLimit;
            GenSpawn.Spawn(gold, center + new IntVec3(i, 0, 0), map);
        }

        map.wealthWatcher.ForceRecount();
        Emit("fee_layout", new { cell = center.ToString(), silver });
    }

    // The queue can only be gone through with foreach.
    private static List<QueuedIncident> QueuedIncidents()
    {
        var queued = new List<QueuedIncident>();
        foreach (QueuedIncident incident in Find.Storyteller.incidentQueue)
        {
            queued.Add(incident);
        }

        return queued;
    }

    // The silver a fee can take, what waits for an answer, and what an answer brought.
    private static object FeeState()
    {
        var map = Find.Maps.First();
        return new
        {
            silver = map.listerThings.ThingsOfDef(ThingDefOf.Silver).Where(t => map.areaManager.Home[t.Position]).Sum(t => t.stackCount),
            dialogs = map.MpComp().mapDialogs.Count,
            queued = QueuedIncidents().Select(q => new
            {
                incident = q.FiringIncident.def.defName, at = q.FireTick, points = q.FiringIncident.parms.points,
                faction = q.FiringIncident.parms.faction?.Name,
            }).ToArray(),
            raid_letters = Find.LetterStack.LettersListForReading.Where(l => l.def == LetterDefOf.ThreatBig).Select(l => l.Label.ToString()).ToArray(),
            raiders = map.mapPawns.AllPawnsSpawned.Where(IsRaider).OrderBy(p => p.thingIDNumber)
                .Select(p => $"{p.kindDef.defName}#{p.thingIDNumber} of {p.Faction.GetUniqueLoadID()} at {p.Position}, "
                    + $"{p.equipment?.Primary?.def.defName ?? "unarmed"}").ToArray(),
        };
    }

    /// <summary>
    /// Has the storyteller fire the one planned incident now, in every game, as it does when its time comes. A game without
    /// threats, such as a suite's, never gets there: its storyteller stands still.
    /// </summary>
    [DebugAction(Category, "Live: bring raid", allowedGameStates = AllowedGameStates.Playing)]
    public static void BringRaidRequest() => BringRaid();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void BringRaid()
    {
        RequireSynchronized("Bringing a raid forward must be synchronized");
        var planned = QueuedIncidents();
        Require(planned.Count == 1, $"{planned.Count} incidents are planned, not one");
        Find.Storyteller.incidentQueue.Clear();
        var incident = planned[0].FiringIncident;
        Require(Find.Storyteller.TryFire(incident, queued: true), $"The planned {incident.def.defName} could not happen");
        Emit("raid_brought", new { incident = incident.def.defName });
    }

    /// <summary>Sends every player an ordinary letter, which stays until they close it.</summary>
    [DebugAction(Category, "Live: send letter", allowedGameStates = AllowedGameStates.Playing)]
    public static void SendLetterRequest() => SendTestLetter();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SendTestLetter()
    {
        RequireSynchronized("Sending a letter must be synchronized");
        Find.LetterStack.ReceiveLetter("Test letter", "A letter a player reads while something else happens.", LetterDefOf.NeutralEvent);
        Emit("letter_sent", new { letters = Find.LetterStack.LettersListForReading.Count });
    }

    /// <summary>Opens the newest letter on this peer, as a click on it does.</summary>
    [DebugAction(Category, "Live: open letter", allowedGameStates = AllowedGameStates.Playing)]
    public static void OpenNewestLetter()
    {
        RequireInterface("Open a letter from the interface, like a player");
        var letter = Find.LetterStack.LettersListForReading.LastOrDefault();
        Require(letter != null, "There is no letter");
        letter.OpenLetter();
        Emit("letter_opened", new { label = letter.Label.ToString() });
    }

    /// <summary>Closes this peer's open letter with its first option, "Close", as a click on it does.</summary>
    [DebugAction(Category, "Live: close letter", allowedGameStates = AllowedGameStates.Playing)]
    public static void CloseOpenLetter()
    {
        RequireInterface("Close a letter from the interface, like a player");
        var letter = Find.WindowStack.WindowOfType<Dialog_NodeTreeWithFactionInfo>();
        Require(letter != null, "This player has no letter open");
        var option = CurrentNode(letter).options[0];
        AccessTools.Method(typeof(DiaOption), "Activate").Invoke(option, null);
        Emit("letter_closed", new { option = DialogText(option) });
    }

    /// <summary>
    /// Makes "caravan" on every peer: "escort", a colonist, and "criminal", a prisoner whom the faction of a settlement
    /// wants, for a bounty of "reward". The caravan stands at that settlement. With "dead" the escort carries the criminal's
    /// corpse. With "at_site" there is no criminal, and the caravan stands next to the hideout of the newest bounty. For
    /// example {"reward": 30, "dead": true}.
    /// </summary>
    [DebugAction(Category, "Live: wanted layout", allowedGameStates = AllowedGameStates.Playing)]
    public static void WantedLayoutRequest()
    {
        var request = Request();
        WantedLayout(Int(request, "reward", 30), Flag(request, "dead"), Flag(request, "at_site"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void WantedLayout(int reward, bool dead, bool atSite)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        ClearSettlers(map);
        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        var escort = SpawnSocial(WantedEscort, Faction.OfPlayer, 8, center, map);
        escort.inventory.DestroyAll();
        escort.DeSpawn();
        var members = new List<Pawn> { escort };
        PlanetTile tile;
        if (atSite)
        {
            tile = RoadNeighbour(NewestHideout().Tile);
        }
        else
        {
            var settlement = Find.WorldObjects.SettlementBases.Where(s => !s.Faction.IsPlayer && !s.Faction.HostileTo(Faction.OfPlayer)
                && s.Visitable).OrderBy(s => s.ID).FirstOrDefault();
            Require(settlement != null, "No settlement would let a caravan in");
            tile = settlement.Tile;
            var criminal = MakeCriminal(settlement.Faction, reward, center + new IntVec3(2, 0, 0), map);
            if (dead)
            {
                criminal.Kill(null);
                var corpse = criminal.Corpse;
                Require(corpse is { Spawned: true }, "The criminal left no corpse");
                corpse.DeSpawn();
                Require(escort.inventory.innerContainer.TryAdd(corpse), "The escort could not take the corpse");
            }
            else
            {
                criminal.DeSpawn();
                members.Add(criminal);
            }
        }

        var caravan = CaravanMaker.MakeCaravan(members, Faction.OfPlayer, tile, addToWorldPawnsIfNotAlready: true);
        Named.worldObjects[WantedCaravan] = caravan.ID;
        Emit("wanted_layout", new { caravan = caravan.ID, tile = tile.tileId, dead });
    }

    /// <summary>
    /// Presses the caravan's button that turns the criminal in, on this peer, as a click does. The press action finds no
    /// button that has a pawn's name in its label.
    /// </summary>
    [DebugAction(Category, "Live: turn in", allowedGameStates = AllowedGameStates.Playing)]
    public static void PressTurnIn()
    {
        RequireInterface("Press a button from the interface, like a player");
        var caravan = NamedWorldObject(WantedCaravan) as Caravan;
        Require(caravan != null, "The caravan is gone");
        SelectAlone(caravan);
        var buttons = caravan.GetGizmos().OfType<Command_Action>().Where(c => LabelMatches("WantedTurnIn", c.Label)).ToList();
        Require(buttons.Count == 1, $"The caravan has {buttons.Count} buttons to turn a criminal in, not one");
        buttons[0].action();
        Emit("turn_in_pressed", new { label = buttons[0].Label });
    }

    private static Pawn MakeCriminal(Faction wantedBy, int reward, IntVec3 cell, Map map)
    {
        var enemy = Find.FactionManager.AllFactionsVisibleInViewOrder.Where(f => !f.IsPlayer && f.def.humanlikeFaction
            && f.HostileTo(Faction.OfPlayer)).OrderBy(f => f.loadID).First();
        var criminal = SpawnSocial(WantedCriminal, enemy, 4, cell, map);
        criminal.inventory.DestroyAll();
        criminal.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
        var hediff = (HediffWithComps)criminal.health.AddHediff(DefDatabase<HediffDef>.GetNamed(WantedHediff));
        var comp = WantedComp(hediff);
        Traverse.Create(comp).Field("WantedBy").SetValue(wantedBy);
        Traverse.Create(comp).Field("Reward").SetValue(reward);
        return criminal;
    }

    private static HediffComp WantedComp(Hediff hediff) =>
        (hediff as HediffWithComps)?.comps.FirstOrDefault(c => c.GetType().Name == "HediffComp_Wanted");

    // What the caravan has, where the criminal is, and what the settlement thinks of the colony.
    private static object TurnInState()
    {
        // The layout may not have reached this peer yet.
        if (!Named.ids.ContainsKey(WantedCriminal) || NamedWorldObject(WantedCaravan) is not Caravan caravan)
        {
            return null;
        }

        var criminal = ById(Named.ids[WantedCriminal]) as Pawn;
        var items = CaravanInventoryUtility.AllInventoryItems(caravan);
        return new
        {
            silver = items.Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount),
            others = items.Where(t => t.def != ThingDefOf.Silver).Select(t => $"{t.def.defName}#{t.thingIDNumber}").OrderBy(t => t).ToArray(),
            pawns = caravan.PawnsListForReading.Select(ThingName).ToArray(),
            criminal_with_caravan = caravan.PawnsListForReading.Contains(criminal)
                || items.OfType<Corpse>().Any(c => c.InnerPawn.thingIDNumber == Named.ids[WantedCriminal]),
            criminal_gone = criminal == null || criminal.Destroyed,
            goodwill = Find.WorldObjects.SettlementBases.First(s => s.Tile == caravan.Tile).Faction.PlayerGoodwill,
            letters = Find.LetterStack.LettersListForReading.Select(l => l.Label.ToString()).ToArray(),
        };
    }

    /// <summary>
    /// Puts "players" new colonists at five finger fillet tables of their own on every peer, "player 1" and on, each with no
    /// recreation, and has them play. A player's risk of a cut is checked once in 1,000 ticks.
    /// </summary>
    [DebugAction(Category, "Live: fillet layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void FilletLayoutRequest() => FilletLayout(Int(Request(), "players", 20));

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void FilletLayout(int players)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        ClearSettlers(map);
        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        var tables = (from z in new[] { -4, -1, 2 } from x in Enumerable.Range(-4, 9) select center + new IntVec3(3 * x, 0, z)).ToList();
        Require(players >= 1 && players <= tables.Count, $"There is room for 1 to {tables.Count} players");
        var tableDef = DefDatabase<ThingDef>.GetNamed("TableFiveFingerFilet");
        var play = DefDatabase<JobDef>.GetNamed("Play_FiveFingerFillet");
        for (var i = 0; i < players; i++)
        {
            var table = ThingMaker.MakeThing(tableDef, GenStuff.DefaultStuffFor(tableDef));
            table.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(table, tables[i], map);
            var seat = tables[i] + IntVec3.East;
            var player = SpawnSocial($"player {i + 1}", Faction.OfPlayer, 4, seat, map);
            player.needs.joy.CurLevel = 0f;
            player.jobs.StartJob(JobMaker.MakeJob(play, table, seat), JobCondition.InterruptForced);
        }

        Emit("fillet_layout", new { players });
    }

    // Each player's cuts and how much melee they have learned, which goes with every check.
    private static Dictionary<string, object> FilletState()
    {
        return Named.ids.Keys.Where(n => n.StartsWith("player ")).ToDictionary(n => n, n =>
        {
            var player = NamedPawn(n);
            return (object)new
            {
                cuts = player.health.hediffSet.hediffs.OfType<Hediff_Injury>().Select(h => $"{h.def.defName} {h.Severity} on {h.Part.Label}").ToArray(),
                melee = TotalExperience(player.skills.GetSkill(SkillDefOf.Melee)),
            };
        });
    }

    /// <summary>
    /// Seeds Unity's random numbers of this peer alone, so that the two games draw other ones, as two computers do. The
    /// game's own are left alone.
    /// </summary>
    [DebugAction(Category, "Live: seed unity", allowedGameStates = AllowedGameStates.Playing)]
    public static void SeedUnity()
    {
        var seed = Int(Request(), "seed", 1);
        UnityEngine.Random.InitState(seed);
        Emit("unity_seeded", new { seed });
    }

    /// <summary>Puts "muffalo", a wild and well-fed one, on every peer a few cells from a stack of chemshine.</summary>
    [DebugAction(Category, "Live: muffalo layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void MuffaloLayoutRequest() => MuffaloLayout();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MuffaloLayout()
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        ClearSettlers(map);
        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        foreach (var old in map.listerThings.ThingsOfDef(Chemshine).ToList())
        {
            old.Destroy();
        }

        var stack = ThingMaker.MakeThing(Chemshine);
        stack.stackCount = Chemshine.stackLimit;
        GenSpawn.Spawn(stack, center, map);
        var muffalo = PawnGenerator.GeneratePawn(PawnKindDef.Named("Muffalo"));
        muffalo.needs.food.CurLevel = muffalo.needs.food.MaxLevel;
        muffalo.needs.rest.CurLevel = muffalo.needs.rest.MaxLevel;
        GenSpawn.Spawn(muffalo, center + new IntVec3(4, 0, 0), map);
        Named.ids[ChemshineDrinker] = muffalo.thingIDNumber;
        Emit("muffalo_layout", new { chemshine = stack.stackCount });
    }

    private static ThingDef Chemshine => DefDatabase<ThingDef>.GetNamed("Chemshine");

    private static int ChemshineLeft() => Find.Maps.First().listerThings.ThingsOfDef(Chemshine).Sum(t => t.stackCount);

    private static object MuffaloState()
    {
        // The layout may not have reached this peer yet.
        if (!Named.ids.ContainsKey(ChemshineDrinker))
        {
            return null;
        }

        var muffalo = NamedPawn(ChemshineDrinker);
        return new
        {
            chemshine = ChemshineLeft(), job = muffalo.CurJobDef?.defName, position = muffalo.Position.ToString(),
            hediffs = muffalo.health.hediffSet.hediffs.Select(h => $"{h.def.defName} {h.Severity}").ToArray(),
        };
    }

    /// <summary>
    /// Ends the bounties of earlier cases, then has a faction ask every player for a wanted criminal, as the storyteller
    /// does with the mod's quest.
    /// </summary>
    [DebugAction(Category, "Live: make bounty", allowedGameStates = AllowedGameStates.Playing)]
    public static void MakeBountyRequest() => MakeBounty();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MakeBounty()
    {
        RequireSynchronized("Making a quest must be synchronized");
        foreach (var old in WantedQuests().Where(q => q.State == QuestState.Ongoing).ToList())
        {
            old.End(QuestEndOutcome.Unknown, sendLetter: false);
        }

        foreach (var site in Hideouts().Where(s => !s.HasMap).ToList())
        {
            site.Destroy();
        }

        var slate = new Slate();
        slate.Set("points", 1000f);
        var quest = QuestUtility.GenerateQuestAndMakeAvailable(DefDatabase<QuestScriptDef>.GetNamed(WantedQuest), slate);
        Emit("bounty_made", new { quest = quest.id });
    }

    private static IEnumerable<Quest> WantedQuests() => Find.QuestManager.QuestsListForReading.Where(q => q.root?.defName == WantedQuest);

    private static IEnumerable<Site> Hideouts() => Find.WorldObjects.Sites.Where(s => s.parts.Any(p => p.def.defName == "WantedHideout"));

    private static Site NewestHideout()
    {
        var site = Hideouts().OrderBy(s => s.ID).LastOrDefault();
        Require(site != null, "There is no hideout");
        return site;
    }

    // Each open bounty, and each hideout whose criminal still waits in it, until its map is made.
    private static object BountiesState()
    {
        var hideouts =
            from site in Hideouts()
            let criminal = site.parts.SelectMany(p => p.things ?? Enumerable.Empty<Thing>()).OfType<Pawn>().FirstOrDefault()
            where criminal != null
            select new
            {
                id = site.ID, tile = site.Tile.tileId, faction = site.Faction?.GetUniqueLoadID(), criminal = criminal.Name.ToStringFull,
                criminal_id = criminal.thingIDNumber, reward = RewardFor(criminal),
            };
        return new
        {
            quests = WantedQuests().Where(q => q.State == QuestState.Ongoing).Select(q => $"{q.id}: {q.name}").ToArray(),
            sites = hideouts.ToArray(),
        };
    }

    private static int? RewardFor(Pawn criminal) =>
        criminal.health.hediffSet.hediffs.Select(WantedComp).Where(c => c != null).Select(c => (int?)ReadPath(c, "Reward")).FirstOrDefault();

    // The people on the hideout's map, the criminal among them, and whether the mod's letter points him out.
    private static object HideoutState()
    {
        var map = NewestHideout().Map;
        return map == null ? null : new
        {
            wanted = map.mapPawns.AllPawnsSpawned.Where(p => RewardFor(p) != null).Select(p => $"{p.Name.ToStringFull}, {RewardFor(p)}").ToArray(),
            people = map.mapPawns.AllPawnsSpawned.OrderBy(p => p.thingIDNumber).Select(p => $"{p.kindDef.defName}#{p.thingIDNumber} at {p.Position}").ToArray(),
            pointed_out = Find.LetterStack.LettersListForReading.Any(l => l.Label.ToString() == "VFES_Target".Translate()),
            buildings = map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingArtificial).Count,
        };
    }
}
