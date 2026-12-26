using System;
using System.Collections.Generic;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Verse;

namespace LiveTests;

// Stops the game while something is still going on. The runner's own pause comes a request after the one that saw the
// condition, and on a slow connection a drive or a flight is over by then.
public static partial class Actions
{
    /// <summary>
    /// What "run until" can wait for, by name: each takes the request and returns the condition. They are asked every frame,
    /// so they only read plain fields: making a thing's buttons, for example, can change it.
    /// </summary>
    private static readonly Dictionary<string, Func<JsonElement, Func<bool>>> StopConditions = new();

    // What the running game waits for before it pauses, on the peer that was asked.
    private static Func<bool> stopWhen;
    private static string stopReason;
    private static int stopLimit;

    private static void RegisterRunUntil()
    {
        GuiHarmony.Patch(AccessTools.Method(typeof(Root_Play), nameof(Root_Play.Update)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(StopOnceReached)));
        StopConditions["ticks"] = request =>
        {
            var end = Find.TickManager.TicksGame + Int(request, "count", 0);
            return () => Find.TickManager.TicksGame >= end;
        };
        StopConditions["gone"] = request =>
        {
            var name = Str(request, "thing");
            return () => NamedThing(name) is not { Spawned: true };
        };
    }

    /// <summary>
    /// Runs the game at "speed" (Normal without one), pauses it as soon as "until" holds, one of
    /// <see cref="StopConditions"/> with its own arguments, and then reports "run_stopped". With "within" it also pauses
    /// after that many ticks, and reports "late". "nothing" pauses at once and forgets what an earlier request waited for.
    /// </summary>
    [DebugAction(Category, "Live: run until", allowedGameStates = AllowedGameStates.Playing)]
    public static void RunUntil()
    {
        var request = Request();
        stopWhen = null;
        stopReason = Str(request, "until");
        if (stopReason == "nothing")
        {
            StopNow();
            return;
        }

        Require(stopReason != null && StopConditions.ContainsKey(stopReason), $"Unknown thing to wait for: {stopReason}");
        Require(System.Enum.TryParse(Str(request, "speed") ?? nameof(TimeSpeed.Normal), out TimeSpeed speed) && speed != TimeSpeed.Paused,
            "\"speed\" is Normal, Fast, Superfast or Ultrafast");
        stopWhen = StopConditions[stopReason](request.Clone());
        stopLimit = Int(request, "within", 0) is > 0 and var within ? Find.TickManager.TicksGame + within : int.MaxValue;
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
        if (condition())
        {
            StopNow();
        }
        else if (Find.TickManager.TicksGame >= stopLimit)
        {
            StopNow(late: true);
        }
        else
        {
            stopWhen = condition;
        }
    }

    // The ordinary pause, a command that both peers run at the same tick.
    private static void StopNow(bool late = false)
    {
        SetSpeed(TimeSpeed.Paused);
        Emit("run_stopped", new { until = stopReason, tick = Find.TickManager.TicksGame, late });
    }
}
