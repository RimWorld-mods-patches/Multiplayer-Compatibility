using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using HarmonyLib;
using LudeonTK;
using Verse;

namespace LiveTests;

// Search and Rescue's own view of the patients: its scheduler's diagnostic dump, read on one peer.
public static partial class Actions
{
    private const string SearchAndRescueCoordinator = "SearchAndRescue.SearchAndRescueCoordinator";

    /// <summary>
    /// Search and Rescue's scheduler on this peer, as its "Dump scheduler state" debug action logs it, for the map of the
    /// named pawn "doctor": the whole dump, and for each named patient in "names" the mod's urgency for it, its lines,
    /// the care origin and readiness the mod gives it, and the best weight among its treatment options for the mod's
    /// diagnostic doctor. The dump rebuilds the mod's admission cache, so a case reads it last, on both peers at one
    /// paused tick. For example {"names": ["near", "far"], "doctor": "doctor"}.
    /// </summary>
    [DebugAction(Category, "Live: sar scheduler", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SarSchedulerRequest()
    {
        var request = Request();
        var doctor = NamedThing(Str(request, "doctor"));
        var type = GenTypes.GetTypeInAnyAssembly(SearchAndRescueCoordinator);
        Require(type != null, "Search and Rescue is not loaded");
        var coordinator = doctor.Map.components.FirstOrDefault(c => type.IsInstanceOfType(c));
        Require(coordinator != null, $"The map has no {type.Name}");
        var dump = (string)AccessTools.Method(type, "DebugDescribeScheduler").Invoke(coordinator, []);
        var lines = dump.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        // Static and without side effects: 0.15, plus health loss, bleeding and the blood-loss deadline, more when downed
        // and out of a safe bed.
        var urgency = AccessTools.Method(type, "PatientUrgency");
        Require(urgency != null, $"{type.Name} has no PatientUrgency");
        var patients = request.GetProperty("names").EnumerateArray()
            .Select(n => n.GetString())
            .ToDictionary(n => n, n => SchedulerPatient(lines, PatientNamed(n), urgency));
        // The doctor's line: its job, readiness, pending assignment and the scheduler's last decision for it.
        var worker = lines.FirstOrDefault(l => l.StartsWith(" worker=") && l.Contains("/" + doctor.ThingID + " "));
        var decision = worker == null ? null : Regex.Match(worker, @"\bdecision=(.*)$").Groups[1].Value;
        Emit("sar_scheduler", new { tick = Find.TickManager.TicksGame, doctor = new { line = worker, decision }, patients, dump });
    }

    /// <summary>
    /// Search and Rescue's schedule clock on this peer's current map, read without side effects, for evidence only: the
    /// tick it last rebuilt its schedule, whether a rebuild is requested and the tick it may run from. The mod saves none
    /// of these; a loaded game starts with no rebuild yet. For example {}.
    /// </summary>
    [DebugAction(Category, "Live: sar clock", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SarClockRequest()
    {
        var type = GenTypes.GetTypeInAnyAssembly(SearchAndRescueCoordinator);
        Require(type != null, "Search and Rescue is not loaded");
        var coordinator = Find.CurrentMap.components.FirstOrDefault(c => type.IsInstanceOfType(c));
        Require(coordinator != null, $"The map has no {type.Name}");
        Emit("sar_clock", new
        {
            tick = Find.TickManager.TicksGame,
            last_schedule_tick = (int)AccessTools.Field(type, "lastScheduleTick").GetValue(coordinator),
            schedule_dirty = (bool)AccessTools.Field(type, "scheduleDirty").GetValue(coordinator),
            schedule_not_before_tick = (int)AccessTools.Field(type, "scheduleNotBeforeTick").GetValue(coordinator),
        });
    }

    /// <summary>
    /// The Search and Rescue dll this peer loaded: the mod's root folder, the dll's path and its sha256, so a
    /// measurement names its build. For example {}.
    /// </summary>
    [DebugAction(Category, "Live: sar build", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SarBuildRequest()
    {
        var mod = LoadedModManager.RunningMods.FirstOrDefault(m => string.Equals(m.PackageId, "ch4acko3.searchandrescue",
            StringComparison.OrdinalIgnoreCase));
        Require(mod != null, "Search and Rescue is not loaded");
        var dll = Directory.GetFiles(mod.RootDir, "SearchAndRescue.dll", SearchOption.AllDirectories).FirstOrDefault();
        Require(dll != null, $"No SearchAndRescue.dll under {mod.RootDir}");
        string sha;
        using (var stream = File.OpenRead(dll))
        {
            sha = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        Emit("sar_build", new { root = mod.RootDir, dll, sha256 = sha });
    }

    // A patient's block in the dump: its "target=" line and the indented lines under it, up to the next target.
    private static object SchedulerPatient(List<string> lines, Pawn pawn, MethodInfo urgency)
    {
        var value = pawn.Dead ? (double?)null : (double)urgency.Invoke(null, [pawn, null]);
        var start = lines.FindIndex(l => l.StartsWith(" target=") && l.Contains("/" + pawn.ThingID + " "));
        if (start < 0)
        {
            return new { listed = false, urgency = value };
        }

        var block = lines.Skip(start).TakeWhile((l, i) => i == 0 || l.StartsWith("  ")).ToArray();
        var target = block[0];
        var weights = block.Where(l => l.StartsWith("  options="))
            .SelectMany(l => Regex.Matches(l, @"/weight=(-?\d+)").Cast<Match>())
            .Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
            .ToList();
        return new
        {
            listed = true,
            urgency = value,
            // A flags enum: "ManualTreatment, AutomaticEmergency".
            origin = Regex.Match(target, @"\borigin=(.*?) spawned=").Groups[1].Value,
            treat_ready = SchedulerField(target, "treatReady"),
            followup_ready = SchedulerField(target, "followupReady"),
            death_ticks = SchedulerField(target, "deathTicks"),
            best_option_weight = weights.Count == 0 ? (double?)null : weights.Max(),
            lines = block,
        };
    }

    private static string SchedulerField(string line, string name)
    {
        var match = Regex.Match(line, $@"\b{name}=(\S+)");
        return match.Success ? match.Groups[1].Value : null;
    }
}
