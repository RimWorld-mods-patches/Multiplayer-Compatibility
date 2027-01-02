using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;

namespace LiveTests;

// Stops the game while something is still going on. The runner's own pause comes a request after the one that saw the
// condition, and on a slow connection a drive or a flight is over by then.
public static partial class Actions
{
    // What the running game waits for before it pauses, on the peer that was asked.
    private static Func<bool> stopWhen;
    private static string stopReason;
    private static string stopRequestId;
    private static int stopLimit;

    // The first map's clock, by which the exact pause counts too. The game's own runs ahead of it while the game holds the
    // map at normal speed, as it does in a fight.
    private static int MapTicks => Find.Maps[0].AsyncTime().mapTicks;

    private static void RegisterRunUntil()
    {
        GuiHarmony.Patch(AccessTools.Method(typeof(Root_Play), nameof(Root_Play.Update)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(StopOnceReached)));
        ExactConditions["gone"] = request =>
        {
            var thing = NamedThing(Str(request, "thing"));
            return () => thing is not { Spawned: true };
        };
        ExactConditions["walls built"] = request =>
        {
            var count = Int(request, "count", 0);
            return () => Find.Maps[0].listerThings.ThingsOfDef(ThingDefOf.Wall).Count >= count;
        };
        // Hair and Pirates open the same dialog on both peers as part of the pawn's job.
        ExactConditions["dialog opened"] = request =>
        {
            var dialog = Str(request, "dialog");
            return () => Find.WindowStack.Windows.Any(w => w.GetType().FullName == dialog);
        };
        ExactConditions["restyled"] = request =>
        {
            var pawn = (Pawn)NamedThing("colonist");
            var hair = Str(request, "hair");
            return () => pawn.story.hairDef.defName == hair;
        };
        ExactConditions["powered"] = request =>
        {
            var power = NamedThing(Str(request, "thing")).TryGetComp<CompPowerTrader>();
            Require(power != null, "The thing uses no power");
            return () => power.PowerOn;
        };
    }

    /// <summary>
    /// Runs the game at "speed" (Normal without one), pauses it as soon as "until" holds, one of
    /// <see cref="ExactConditions"/> with its own arguments, and then reports "run_stopped". Those are the conditions of
    /// the harness's exact pause too, which asks them after every tick, in both games: they only read, and only what is the
    /// same for every player. With "within" it also pauses after that many ticks of the first map, and reports "late".
    /// "nothing" pauses at once and forgets what an earlier request waited for.
    /// </summary>
    [DebugAction(Category, "Live: run until", allowedGameStates = AllowedGameStates.Playing)]
    public static void RunUntil()
    {
        var request = Request();
        stopWhen = null;
        stopReason = Str(request, "until");
        stopRequestId = RequestId;
        if (stopReason == "nothing")
        {
            StopNow();
            return;
        }

        Require(stopReason != null && ExactConditions.ContainsKey(stopReason), $"Unknown thing to wait for: {stopReason}");
        Require(System.Enum.TryParse(Str(request, "speed") ?? nameof(TimeSpeed.Normal), out TimeSpeed speed) && speed != TimeSpeed.Paused,
            "\"speed\" is Normal, Fast, Superfast or Ultrafast");
        stopWhen = OnMapClock(() => ExactConditions[stopReason](request.Clone()));
        stopLimit = Int(request, "within", 0) is > 0 and var within ? MapTicks + within : int.MaxValue;
        SetSpeed(speed);
    }

    private static void StopOnceReached()
    {
        if (stopWhen is not { } condition || Current.ProgramState != ProgramState.Playing)
        {
            return;
        }

        // Forgotten first, so that a condition that throws does so once.
        stopWhen = null;
        if (OnMapClock(condition))
        {
            StopNow();
        }
        else if (MapTicks >= stopLimit)
        {
            StopNow(late: true);
        }
        else
        {
            stopWhen = condition;
        }
    }

    // Asks with the game's clock set to the first map's, as the exact pause does. Between ticks it is the world's, and with
    // async time that runs on at full speed while a fight holds the map at Normal: "ticks" would be over too early.
    private static T OnMapClock<T>(Func<T> ask)
    {
        var before = TimeSnapshot.GetAndSetFromMap(Find.Maps[0]);
        try
        {
            return ask();
        }
        finally
        {
            before?.Set();
        }
    }

    // The ordinary pause, a command that both peers run at the same tick.
    private static void StopNow(bool late = false)
    {
        SetSpeed(TimeSpeed.Paused);
        Emit("run_stopped", new { until = stopReason, tick = Find.TickManager.TicksGame, late }, stopRequestId);
    }
}
