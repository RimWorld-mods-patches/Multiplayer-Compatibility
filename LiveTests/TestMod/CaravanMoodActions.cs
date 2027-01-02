using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LiveTests;

// What a trip in a caravan and a trade do to a pawn, for the mod-settings cases of Caravan Mood Buff and Social Experience
// from Trade. The harness forms the caravan and makes the trade.
public static partial class Actions
{
    private static void RegisterCaravanMood()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(DisbandCaravans));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(GiveMemory));
        StateGroups["def_values"] = names => Names(names).ToDictionary(n => n, ReadDefField);
        StateGroups["caravan_moods"] = CaravanMoodsState;
        StateGroups["memories"] = names => Names(names).ToDictionary(n => n, n => NamedPawn(n).needs.mood.thoughts.memories
            .Memories.Select(m => m.def.defName).OrderBy(d => d, StringComparer.Ordinal).ToArray());
        StateGroups["learn_rates"] = LearnRatesState;
        StateGroups["market_values"] = names => Names(names)
            .ToDictionary(n => n, n => DefDatabase<ThingDef>.GetNamed(n).BaseMarketValue);
    }

    /// <summary>
    /// Removes every caravan of the player's colony with its pawns, on every peer, so that nobody of an earlier case goes
    /// on travelling without food.
    /// </summary>
    [DebugAction(Category, "Live: disband caravans", allowedGameStates = AllowedGameStates.Playing)]
    public static void DisbandCaravansRequest()
    {
        DisbandCaravans();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void DisbandCaravans()
    {
        RequireSynchronized("Removing caravans must be synchronized");
        var caravans = Find.WorldObjects.Caravans.Where(c => c.Faction == Faction.OfPlayer).OrderBy(c => c.ID).ToList();
        foreach (var caravan in caravans)
        {
            var pawns = caravan.PawnsListForReading.ToList();
            caravan.RemoveAllPawns();
            caravan.Destroy();
            foreach (var pawn in pawns.Where(Find.WorldPawns.Contains))
            {
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
            }
        }

        Emit("caravans_disbanded", new { count = caravans.Count });
    }

    /// <summary>
    /// Has the named "pawn" remember "thought", a ThoughtDef without another pawn in it, on every peer, the way mods do:
    /// the game refuses a def that it does not take for a memory's.
    /// </summary>
    [DebugAction(Category, "Live: give memory", allowedGameStates = AllowedGameStates.Playing)]
    public static void GiveMemoryRequest()
    {
        var request = Request();
        GiveMemory(request.GetProperty("pawn").GetString(), request.GetProperty("thought").GetString());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void GiveMemory(string pawn, string thought)
    {
        RequireSynchronized("Giving a memory must be synchronized");
        NamedPawn(pawn).needs.mood.thoughts.memories.TryGainMemory(DefDatabase<ThoughtDef>.GetNamed(thought));
        Emit("memory_given", new { pawn, thought });
    }

    /// <summary>
    /// Has this game decide again whether "thought", a ThoughtDef, is a memory when it next asks. Dev mode, which the live
    /// tests' games start in, asks at startup; a player's game asks when the first pawn gets the thought.
    /// </summary>
    [DebugAction(Category, "Live: undecide memory", allowedGameStates = AllowedGameStates.Playing)]
    public static void UndecideMemory()
    {
        var thought = Request().GetProperty("thought").GetString();
        AccessTools.DeclaredField(typeof(ThoughtDef), "isMemoryCached")
            .SetValue(DefDatabase<ThoughtDef>.GetNamed(thought), BoolUnknown.Unknown);
        Emit("memory_undecided", new { thought });
    }

    // Each named pawn's mood, which follows its thoughts slowly, and what the thought "traveling in a caravan" adds to it,
    // null without the thought. The game looks for new thoughts as it runs, so a paused one may not have it yet.
    private static object CaravanMoodsState(JsonElement names)
    {
        return Names(names).ToDictionary(n => n, n =>
        {
            var pawn = NamedPawn(n);
            var thoughts = new List<Thought>();
            pawn.needs.mood.thoughts.GetAllMoodThoughts(thoughts);
            return (object)new Dictionary<string, object>
            {
                ["travels"] = pawn.GetCaravan() != null,
                ["traveling"] = thoughts.FirstOrDefault(t => t.def.defName == "CaravanTraveling")?.MoodOffset(),
                ["mood"] = pawn.needs.mood.CurLevel.ToString("R", CultureInfo.InvariantCulture),
            };
        });
    }

    // How much of the Social experience given to each named pawn it keeps, by its passion and its other stats.
    private static object LearnRatesState(JsonElement names)
    {
        return Names(names).ToDictionary(n => n, n => NamedPawn(n).skills.GetSkill(SkillDefOf.Social).LearnRateFactor());
    }
}
