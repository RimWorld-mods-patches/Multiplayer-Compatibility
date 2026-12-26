using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using UnityEngine;
using Verse;

namespace LiveTests;

// Vanilla Brewing Expanded: its drinks and what they do to a colonist, and its stills and casks, which are item
// processors of the Vanilla Expanded Framework (PipeSystem). The layouts run as synchronized commands, so both peers
// start a case from the same state; everything else is done from one player's interface.
public static partial class Actions
{
    private const string Drinker = "drinker";

    private const string ProcessorComp = "PipeSystem.CompAdvancedResourceProcessor";

    private const string ProcessorTab = "PipeSystem.ITab_Processor";

    // How many seeds a series of cocktails goes through. One cocktail in twenty inspires.
    private const int CocktailSeeds = 200;

    // For each series on this peer, the seeds whose cocktail inspired, with the inspiration.
    private static readonly List<string[]> CocktailLog = [];

    // The small button this peer presses the next time the processor's tab draws it, how many with the same picture come
    // before it, how many of those this drawing still has to skip, and what the tab did so far.
    private static Texture2D iconToPress;
    private static int iconIndex;
    private static int iconsBefore;
    private static bool drawingProcessorTab;
    private static bool iconPressed;

    private static void RegisterBrewing()
    {
        // Other suites load the framework too; these actions are for this mod's buildings.
        if (AccessTools.TypeByName("VanillaBrewingExpanded.Hediff_ConsumedCocktail") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(BrewingLayout));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(CocktailSeries));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(FillProcessor));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(AgeProcess));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlaceForBrewing));
        StateGroups["drinker"] = _ => DrinkerState();
        StateGroups["cocktails"] = _ => CocktailLog.ToArray();
        StateGroups["processors"] = _ => ProcessorsState();
        StateGroups["current_process"] = _ => CurrentProcesses();
        StateGroups["bottles"] = _ => BottlesState();
        StateGroups["open_tab"] = _ => ((MainTabWindow_Inspect)MainButtonDefOf.Inspect.TabWindow).OpenTabType?.Name;
        StopConditions["drunk"] = request =>
        {
            // The colonist carries it before drinking it, so it is looked up only once.
            var drink = NamedThing(Str(request, "drink"));
            return () => drink.Destroyed;
        };
        StopConditions["bottled"] = request =>
        {
            var def = DefDatabase<ThingDef>.GetNamed(Str(request, "def"));
            var map = Find.Maps.First();
            return () => map.listerThings.ThingsOfDef(def).Count > 0;
        };
        StopConditions["after rare tick"] = request =>
        {
            // A building ticks rarely when the game's tick and its ID leave the same remainder.
            var (id, offset) = (NamedThing(Str(request, "thing")).thingIDNumber, Int(request, "ticks", 0));
            return () => GenMath.PositiveMod(Find.TickManager.TicksGame - id, GenTicks.TickRareInterval) is var since
                && since >= offset && since < offset + 25;
        };
        GuiHarmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonImage),
                [typeof(Rect), typeof(Texture2D), typeof(Color), typeof(Color), typeof(bool), typeof(string)]),
            postfix: new HarmonyMethod(typeof(Actions), nameof(PressArmedIcon)));
        GuiHarmony.Patch(AccessTools.Method(ProcessorTab + ":FillTab"),
            prefix: new HarmonyMethod(typeof(Actions), nameof(ProcessorTabStarts)),
            finalizer: new HarmonyMethod(typeof(Actions), nameof(ProcessorTabEnds)));
    }

    /// <summary>
    /// Lays out a brewing case on every peer, on open, cleared ground near the first map's centre. A new colonist named
    /// "drinker", who can do any work and drinks anything, stands there drafted, as all colonists are. "things" are placed
    /// around: each {"name", "def", "dx", "dz", "quality"}, a building of the colony or an item. Other bottles are removed.
    /// </summary>
    [DebugAction(Category, "Live: brewing layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void BrewingLayoutRequest()
    {
        BrewingLayout(Request().GetProperty("things").GetRawText());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void BrewingLayout(string thingsJson)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        if (Named.ids.ContainsKey(Drinker) && NamedThing(Drinker) is { Destroyed: false } old)
        {
            old.Destroy();
        }

        // A processor that is removed with ingredients in it puts them on the map it has just left, which is an error of the mod.
        foreach (var process in map.listerThings.AllThings.Where(IsProcessor).SelectMany(t => ProcessesOf(t).Cast<object>()).ToList())
        {
            AccessTools.Method(process.GetType(), "ResetProcess").Invoke(process, [false]);
        }

        ClearSite(map, SiteAround(center));
        foreach (var bottle in map.listerThings.AllThings.Where(IsBrewed).ToList())
        {
            bottle.Destroy();
        }

        var drinker = NewDrinker();
        // Room for the joy of a drink.
        drinker.needs.joy.CurLevel = 0.5f;
        GenSpawn.Spawn(drinker, center, map);
        Named.ids[Drinker] = drinker.thingIDNumber;
        foreach (var colonist in map.mapPawns.FreeColonistsSpawned.ToList())
        {
            colonist.drafter.Drafted = true;
        }

        using var things = System.Text.Json.JsonDocument.Parse(thingsJson);
        foreach (var thing in things.RootElement.EnumerateArray())
        {
            Place(Str(thing, "name"), Str(thing, "def"), center + new IntVec3(Int(thing, "dx", 0), 0, Int(thing, "dz", 0)), map,
                Str(thing, "quality"), Int(thing, "count", 1));
        }

        CocktailLog.Clear();
        // A tab that was not drawn in an earlier case must not press its button in this one.
        iconToPress = null;
        Emit("brewing_layout", new { center = center.ToString(), drinker = drinker.thingIDNumber });
    }

    // Inspirations ask for work a colonist can do, and some traits refuse drinks, so neither is left to chance.
    private static Pawn NewDrinker()
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false, mustBeCapableOfViolence: true, fixedBiologicalAge: 30,
                fixedChronologicalAge: 30));
            if (pawn.CombinedDisabledWorkTags == WorkTags.None && !pawn.story.traits.HasTrait(TraitDefOf.DrugDesire))
            {
                foreach (var skill in pawn.skills.skills)
                {
                    skill.Level = 10;
                }

                pawn.health.RemoveAllHediffs();
                return pawn;
            }

            pawn.Discard();
        }

        throw new InvalidOperationException("No colonist who can do any work came up");
    }

    private static bool IsBrewed(Thing thing) => thing.def.category == ThingCategory.Item && thing.def.defName.StartsWith("VBE_");

    /// <summary>Puts "count" of item "def" on every peer "dx" and "dz" cells from the drinker's place in the layout, as "name".</summary>
    [DebugAction(Category, "Live: place for brewing", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PlaceForBrewingRequest()
    {
        var request = Request();
        PlaceForBrewing(Str(request, "name"), Str(request, "def"), Int(request, "count", 1), Int(request, "dx", 0), Int(request, "dz", 0));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlaceForBrewing(string name, string def, int count, int dx, int dz)
    {
        RequireSynchronized("Placing things must be synchronized");
        var map = Find.Maps.First();
        Place(name, def, SiteCenter(map) + new IntVec3(dx, 0, dz), map, null, count);
        Emit("placed_for_brewing", new { name });
    }

    private static void Place(string name, string defName, IntVec3 cell, Map map, string quality, int count)
    {
        var def = DefDatabase<ThingDef>.GetNamed(defName);
        Thing thing;
        if (def.category == ThingCategory.Building)
        {
            thing = SpawnOwned(defName, cell, map);
        }
        else
        {
            thing = ThingMaker.MakeThing(def);
            thing.stackCount = count;
            if (quality != null)
            {
                thing.TryGetComp<CompQuality>().SetQuality((QualityCategory)Enum.Parse(typeof(QualityCategory), quality), null);
            }

            GenSpawn.Spawn(thing, cell, map);
        }

        Named.ids[name] = thing.thingIDNumber;
    }

    /// <summary>
    /// Selects the drinker and orders them to drink the named thing "drink", from this peer's interface, with the option
    /// a right click on it has for that.
    /// </summary>
    [DebugAction(Category, "Live: order drink", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void OrderDrink()
    {
        RequireInterface("Order a drink from the interface, like a player");
        var drink = NamedThing(Str(Request(), "drink"));
        SelectOnly(NamedThing(Drinker));
        var options = FloatMenuMakerMap.GetOptions(Find.Selector.SelectedPawns, drink.TrueCenter(), out _);
        var own = drink.def.ingestible.ingestCommandString;
        var command = (own.NullOrEmpty() ? "ConsumeThing".Translate(drink.LabelShort, drink) : own.Formatted(drink.LabelShort)).ToString();
        ChooseOption(options, o => o.Label.StartsWith(command), command);
        Emit("drink_ordered", new { command });
    }

    /// <summary>Selects the named "thing" on this peer and opens its inspect tab of type "tab", which then stays open.</summary>
    [DebugAction(Category, "Live: watch tab", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void WatchTab()
    {
        RequireInterface("Open a tab from the interface, like a player");
        var request = Request();
        SelectOnly(NamedThing(Str(request, "thing")));
        var tab = InspectPaneUtility.OpenTab(AccessTools.TypeByName(Str(request, "tab")));
        Require(tab != null, $"{Str(request, "thing")} has no tab {Str(request, "tab")}");
        Emit("tab_watched", new { tab = tab.GetType().Name });
    }

    /// <summary>
    /// Gives the drinker the hediff of a cocktail on every peer once under each seed from 0 to 199, taking it and any
    /// inspiration away in between, and notes which seeds inspired and how. For what one cocktail in twenty does.
    /// </summary>
    [DebugAction(Category, "Live: cocktail series", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void CocktailSeriesRequest()
    {
        CocktailSeries();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void CocktailSeries()
    {
        RequireSynchronized("Giving hediffs must be synchronized");
        var pawn = (Pawn)NamedThing(Drinker);
        var cocktail = DefDatabase<HediffDef>.GetNamed("VBE_ConsumedCocktail");
        var inspired = new List<string>();
        var letters = Find.LetterStack.LettersListForReading.ToList();
        for (var seed = 0; seed < CocktailSeeds; seed++)
        {
            Rand.PushState(seed);
            try
            {
                var hediff = pawn.health.AddHediff(cocktail);
                var handler = pawn.mindState.inspirationHandler;
                if (handler.Inspired)
                {
                    inspired.Add($"{seed} {handler.CurStateDef.defName}");
                    handler.EndInspiration(handler.CurState);
                }

                pawn.health.RemoveHediff(hediff);
            }
            finally
            {
                Rand.PopState();
            }
        }

        foreach (var letter in Find.LetterStack.LettersListForReading.Except(letters).ToList())
        {
            Find.LetterStack.RemoveLetter(letter);
        }

        CocktailLog.Add(inspired.ToArray());
        Emit("cocktail_series", new { inspired = inspired.Count });
    }

    /// <summary>
    /// Uses a menu of the named processor "thing" from this peer's interface. "menu" is "add" (the processes it can be
    /// given; the one at "index", from 0), and for its first process "repeat" (a bill repeat mode def)
    /// or "quality" (the quality to stop at).
    /// </summary>
    [DebugAction(Category, "Live: processor menu", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ProcessorMenu()
    {
        RequireInterface("Choose from a menu in the interface, like a player");
        var request = Request();
        var thing = NamedThing(Str(request, "thing"));
        SelectOnly(thing);
        var comp = ProcessorOf(thing);
        var (menu, option) = (Str(request, "menu"), Str(request, "option"));
        var (owner, property, label) = menu switch
        {
            "add" => (comp, "ProcessesOptions", null),
            "repeat" => (ProcessesOf(thing)[0], "Options", DefDatabase<BillRepeatModeDef>.GetNamed(option).LabelCap.ToString()),
            "quality" => (ProcessesOf(thing)[0], "QualitySelections",
                ((QualityCategory)Enum.Parse(typeof(QualityCategory), option)).GetLabel().CapitalizeFirst()),
            _ => throw new InvalidOperationException($"A processor has no menu {menu}"),
        };
        var options = (List<FloatMenuOption>)ReadPath(owner, property);
        var index = Int(request, "index", 0);
        ChooseOption(options, o => label == null ? options.IndexOf(o) == index : o.Label == label, label ?? $"option {index}");
        Emit("processor_menu", new { menu, options = options.Select(o => o.Label).ToArray() });
    }

    private static void ChooseOption(List<FloatMenuOption> options, Predicate<FloatMenuOption> wanted, string label)
    {
        var option = options.Find(wanted);
        Require(option != null, $"The menu has no {label}: {string.Join(", ", options.Select(o => o.Label))}");
        Require(!option.Disabled, $"{option.Label} cannot be chosen");
        option.action();
    }

    /// <summary>
    /// Opens the tab of the named processor "thing" on this peer and presses the small button with the picture "icon" (a
    /// field of TexButton, such as Copy, Paste, Plus or Minus) while the tab draws. "nth", from 0, tells apart buttons with
    /// the same picture: the first process has the first Plus, and the progress bar above the list has the first Delete.
    /// </summary>
    [DebugAction(Category, "Live: processor icon", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void ProcessorIcon()
    {
        RequireInterface("Press a button from the interface, like a player");
        var request = Request();
        var icon = AccessTools.Field(typeof(TexButton), Str(request, "icon"))?.GetValue(null) as Texture2D;
        Require(icon != null, $"No picture {Str(request, "icon")}");
        SelectOnly(NamedThing(Str(request, "thing")));
        Require(InspectPaneUtility.OpenTab(AccessTools.TypeByName(ProcessorTab)) != null, "The thing has no processor tab");
        HookGui();
        guiEvents = 0;
        iconPressed = false;
        iconToPress = icon;
        iconIndex = Int(request, "nth", 0);
    }

    private static void ProcessorTabStarts()
    {
        drawingProcessorTab = true;
        iconsBefore = iconIndex;
    }

    private static void PressArmedIcon(Texture2D tex, ref bool __result)
    {
        if (drawingProcessorTab && iconToPress != null && tex == iconToPress && iconsBefore-- == 0)
        {
            iconToPress = null;
            iconPressed = true;
            __result = true;
        }
    }

    private static void ProcessorTabEnds()
    {
        drawingProcessorTab = false;
        if (iconPressed)
        {
            iconPressed = false;
            Emit("processor_icon", new { pressed = true });
        }
        else if (iconToPress != null)
        {
            iconToPress = null;
            Emit("processor_icon", new { pressed = false });
        }
    }

    /// <summary>Puts what the current process of the named processor "thing" needs into it on every peer, as a colonist's delivery does.</summary>
    [DebugAction(Category, "Live: fill processor", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void FillProcessorRequest()
    {
        FillProcessor(Str(Request(), "thing"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void FillProcessor(string name)
    {
        RequireSynchronized("Filling a processor must be synchronized");
        var thing = NamedThing(name);
        var comp = ProcessorOf(thing);
        var manager = thing.Map.components.First(c => c.GetType().FullName == "PipeSystem.AdvancedProcessorsManager");
        foreach (var owner in ((IEnumerable)ReadPath(comp, "Process.IngredientsOwners")).Cast<object>().ToList())
        {
            var ingredient = ThingMaker.MakeThing((ThingDef)ReadPath(owner, "ThingDef"));
            ingredient.stackCount = (int)ReadPath(owner, "Required");
            GenSpawn.Spawn(ingredient, thing.InteractionCell, thing.Map);
            AccessTools.Method(manager.GetType(), "AddIngredient").Invoke(manager, [comp, ingredient]);
        }

        Emit("processor_filled", new { thing = name });
    }

    /// <summary>
    /// Lets "ticks" pass at once for the current process of the named processor "thing" on every peer, as the mod's own
    /// developer button does. Ambrandy takes 15 to 120 days.
    /// </summary>
    [DebugAction(Category, "Live: age process", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void AgeProcessRequest()
    {
        var request = Request();
        AgeProcess(Str(request, "thing"), Int(request, "ticks", 0));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void AgeProcess(string name, int ticks)
    {
        RequireSynchronized("Aging a process must be synchronized");
        var process = ReadPath(ProcessorOf(NamedThing(name)), "Process");
        AccessTools.Method(process.GetType(), "Tick").Invoke(process, [ticks]);
        Emit("process_aged", new { thing = name, ticks });
    }

    private static object ProcessorOf(Thing thing)
    {
        var comp = (thing as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType().FullName == ProcessorComp);
        Require(comp != null, $"{thing?.def.defName} is not a processor");
        return comp;
    }

    private static bool IsProcessor(Thing thing) =>
        thing is ThingWithComps { Spawned: true } owner && owner.AllComps.Any(c => c.GetType().FullName == ProcessorComp);

    private static IList ProcessesOf(Thing thing) => (IList)ReadPath(ProcessorOf(thing), "processStack.processes");

    private static object DrinkerState()
    {
        if (!Named.ids.ContainsKey(Drinker) || NamedThing(Drinker) is not Pawn pawn)
        {
            return null;
        }

        return new
        {
            job = pawn.CurJobDef?.defName,
            joy = pawn.needs.joy.CurLevel,
            inspiration = pawn.InspirationDef?.defName,
            thoughts = pawn.needs.mood.thoughts.memories.Memories.Select(m => m.def.defName).ToArray(),
            hediffs = pawn.health.hediffSet.hediffs.Select(h => new
            {
                def = h.def.defName, id = h.loadID, severity = h.Severity,
                ticks_left = h.TryGetComp<HediffComp_Disappears>()?.ticksToDisappear,
            }).ToArray(),
        };
    }

    // Reads fields only: the mod's own properties choose the current process when they are asked for it.
    private static object ProcessorsState()
    {
        return Named.ids.Keys.OrderBy(n => n, StringComparer.Ordinal).Select(n => (Name: n, Thing: NamedThing(n)))
            .Where(p => IsProcessor(p.Thing))
            .ToDictionary(p => p.Name, p => new
            {
                current = RunningProcess(p.Thing),
                processes = ProcessesOf(p.Thing).Cast<object>().Select(process => new
                {
                    id = (string)ReadPath(process, "id"),
                    def = ((Def)ReadPath(process, "def")).defName,
                    mode = ((Def)ReadPath(process, "repeatMode"))?.defName,
                    target = (int)ReadPath(process, "targetCount"),
                    done = (int)ReadPath(process, "processCount"),
                    quality = ReadPath(process, "qualityToOutput").ToString(),
                    suspended = (bool)ReadPath(process, "suspended"),
                    ticks = (int)ReadPath(process, "ticksOrQualityTicks"),
                    ticks_shown = (int)ReadPath(process, "cachedInitialTicks"),
                    ticks_left = (int)ReadPath(process, "tickLeft"),
                    ready = (bool)ReadPath(process, "pickUpReady"),
                    filled = ((IEnumerable)ReadPath(process, "ingredientsOwners")).Cast<object>().Select(o => (int)ReadPath(o, "count")).ToArray(),
                }).ToArray(),
            });
    }

    // The process a processor works on, or would. After a paste it need not be one of its list.
    private static object RunningProcess(Thing thing)
    {
        return ReadPath(ProcessorOf(thing), "processStack.currentProcess") is { } process
            ? new { id = (string)ReadPath(process, "id"), ticks_left = (int)ReadPath(process, "tickLeft") }
            : null;
    }

    // Which process each processor works on, or would.
    private static object CurrentProcesses()
    {
        return Named.ids.Keys.OrderBy(n => n, StringComparer.Ordinal).Where(n => IsProcessor(NamedThing(n))).ToDictionary(n => n, n => CurrentProcess(NamedThing(n)));
    }

    private static string CurrentProcess(Thing thing)
    {
        return ReadPath(ProcessorOf(thing), "processStack.currentProcess") is { } process ? ((Def)ReadPath(process, "def")).defName : null;
    }

    private static object BottlesState()
    {
        return Find.Maps.First().listerThings.AllThings.Where(IsBrewed).OrderBy(t => t.thingIDNumber).Select(t => new
        {
            id = t.thingIDNumber, def = t.def.defName, count = t.stackCount, quality = t.TryGetComp<CompQuality>()?.Quality.ToString(),
            cell = t.Position.ToString(),
        }).ToArray();
    }
}
