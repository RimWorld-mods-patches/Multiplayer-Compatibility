using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;
using Verse.AI;

namespace LiveTests;

// Patients for the triage cases: colonists lying in their own sleeping spot at a distance from a doctor, with the
// hediffs a case gives them, and what vanilla makes of each one when the doctor picks.
public static partial class Actions
{
    private static void RegisterPatients()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PatientInBed));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(RemovePatients));
    }

    /// <summary>
    /// Spawns "name", a new player colonist with no work, in a sleeping spot named "name bed" about "distance" cells
    /// from the named pawn "near", on every peer. The colonist is under anesthetic, so stays in bed where a doctor
    /// tends it, and has only the hediffs "hediffs", "def=severity" pairs separated by commas: an injury on the torso,
    /// any other hediff on the whole body. For example {"name": "near", "near": "doctor", "distance": 3, "hediffs":
    /// "Cut=17,BloodLoss=0.5"}.
    /// </summary>
    [DebugAction(Category, "Live: patient in bed", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PatientInBedRequest()
    {
        var request = Request();
        var hediffs = Str(request, "hediffs") ?? "";
        foreach (var (def, _) in ParseHediffs(hediffs))
        {
            Require(DefDatabase<HediffDef>.GetNamedSilentFail(def) != null, $"Unknown hediff {def}");
        }

        PatientInBed(Str(request, "name"), Str(request, "near"), Int(request, "distance", 5), hediffs);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PatientInBed(string name, string near, int distance, string hediffs)
    {
        RequireSynchronized("Spawning must be synchronized");
        var bedName = name + " bed";
        Require((name != null) && !Named.ids.ContainsKey(name) && !Named.ids.ContainsKey(bedName), $"{name} already exists");
        var center = NamedThing(near);
        Require(center is { Spawned: true }, $"{near} is not spawned");
        var map = center.Map;
        // The free cell closest to the distance asked for, which the pawn there can reach.
        var cell = GenRadial.RadialCellsAround(center.Position, distance + 6, false)
            .Where(c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map) && (c.GetFirstBuilding(map) == null)
                && (c.GetFirstItem(map) == null) && (c.GetFirstPawn(map) == null)
                && (center.Position.DistanceTo(c) >= distance)
                && map.reachability.CanReach(center.Position, c, PathEndMode.OnCell, TraverseParms.For(TraverseMode.PassDoors)))
            .DefaultIfEmpty(IntVec3.Invalid)
            .First();
        Require(cell.IsValid, $"No free cell {distance} cells from {near} for {name}");
        var bed = (Building_Bed)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("SleepingSpot"));
        bed.SetFaction(Faction.OfPlayer);
        GenSpawn.Spawn(bed, cell, map);
        Named.ids[bedName] = bed.thingIDNumber;
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer,
            canGeneratePawnRelations: false));
        pawn.needs.rest.CurLevel = 1f;
        pawn.needs.food.CurLevel = 1f;
        GenSpawn.Spawn(pawn, cell, map);
        Named.ids[name] = pawn.thingIDNumber;
        if (pawn.workSettings?.EverWork ?? false)
        {
            foreach (var work in DefDatabase<WorkTypeDef>.AllDefs.Where(w => !pawn.WorkTypeIsDisabled(w)))
            {
                pawn.workSettings.SetPriority(work, 0);
            }
        }

        // Without what the generator gave it, such as a scratch, an old scar or an addiction, so a case judges its own
        // hediffs alone, run after run.
        pawn.health.RemoveAllHediffs();
        var torso = pawn.health.hediffSet.GetNotMissingParts().FirstOrDefault(p => p.def == BodyPartDefOf.Torso);
        foreach (var (defName, severity) in ParseHediffs(hediffs))
        {
            var def = DefDatabase<HediffDef>.GetNamed(defName);
            var part = typeof(Hediff_Injury).IsAssignableFrom(def.hediffClass) ? torso : null;
            var hediff = HediffMaker.MakeHediff(def, pawn, part);
            hediff.Severity = severity;
            pawn.health.AddHediff(hediff, part);
        }

        pawn.health.AddHediff(HediffDefOf.Anesthetic);
        // As a rescuer's TakeToBed job ends: the downed pawn is laid in the bed with a LayDown job.
        pawn.jobs.Notify_TuckedIntoBed(bed);
        Emit("patient", new { name, id = pawn.thingIDNumber, in_bed = pawn.InBed(), patient = Patient(pawn, center) });
    }

    /// <summary>
    /// What this peer makes of the named patients "names" as the named pawn "doctor" sees them: the distance from the
    /// doctor, vanilla's ticks until death by blood loss or disease, and its urgent and needs-tending checks. For example
    /// {"names": ["near", "far"], "doctor": "doctor"}.
    /// </summary>
    [DebugAction(Category, "Live: patients", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PatientsRequest()
    {
        var request = Request();
        var doctor = NamedThing(Str(request, "doctor"));
        var patients = request.GetProperty("names").EnumerateArray()
            .Select(n => n.GetString())
            .ToDictionary(n => n, n => Patient(PatientNamed(n), doctor));
        Emit("patients", new { tick = Find.TickManager.TicksGame, patients });
    }

    /// <summary>
    /// Removes the named patients "names" on every peer, with their corpses if they died, and their beds. A name
    /// already gone is skipped. For example {"names": ["near", "far"]}.
    /// </summary>
    [DebugAction(Category, "Live: remove patients", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void RemovePatientsRequest()
    {
        RemovePatients(Request().GetProperty("names").EnumerateArray().Select(n => n.GetString()).ToArray());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void RemovePatients(string[] names)
    {
        RequireSynchronized("Removing must be synchronized");
        var removed = 0;
        foreach (var name in names.Concat(names.Select(n => n + " bed")))
        {
            if (!Named.ids.TryGetValue(name, out var id))
            {
                continue;
            }

            Named.ids.Remove(name);
            // A patient who died is no longer on the map, but in a corpse that is.
            var thing = ById(id) ?? Find.Maps.SelectMany(m => m.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
                .OfType<Corpse>()
                .FirstOrDefault(c => c.InnerPawn?.thingIDNumber == id);
            if (thing is { Destroyed: false })
            {
                thing.Destroy();
                removed++;
            }
        }

        Emit("patients_removed", new { names, removed });
    }

    // A dead patient is found through its corpse.
    private static Pawn PatientNamed(string name)
    {
        Require(Named.ids.TryGetValue(name, out var id), $"No thing named {name}");
        var pawn = ById(id) as Pawn ?? Find.Maps.SelectMany(m => m.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
            .OfType<Corpse>()
            .Select(c => c.InnerPawn)
            .FirstOrDefault(p => p?.thingIDNumber == id);
        Require(pawn != null, $"{name} is not a pawn on any map");
        return pawn;
    }

    private static object Patient(Pawn pawn, Thing doctor)
    {
        var position = pawn.Dead ? pawn.Corpse?.Position ?? IntVec3.Invalid : pawn.Position;
        var ticks = pawn.Dead ? 0 : HealthUtility.TicksUntilDeathDueToBloodLoss(pawn);
        return new
        {
            dead = pawn.Dead,
            cell = position.ToString(),
            distance = position.IsValid ? (float)System.Math.Round(doctor.Position.DistanceTo(position), 1) : -1f,
            in_bed = !pawn.Dead && pawn.InBed(),
            bleed_rate = pawn.Dead ? 0f : pawn.health.hediffSet.BleedRateTotal,
            ticks_to_death_by_blood_loss = ticks == int.MaxValue ? (int?)null : ticks,
            ticks_to_death_by_disease = pawn.Dead ? null : TicksUntilDeathByDisease(pawn),
            urgent = !pawn.Dead && HealthAIUtility.ShouldBeTendedNowByPlayerUrgent(pawn),
            needs_tend = !pawn.Dead && HealthAIUtility.ShouldBeTendedNowByPlayer(pawn),
            hediffs = pawn.health.hediffSet.hediffs.Select(h => $"{h.def.defName} {h.Severity.ToString("0.###", CultureInfo.InvariantCulture)}").ToArray(),
        };
    }

    // Ticks until the first worsening disease, such as flu not yet immune, reaches its lethal severity untended, or
    // null without one.
    private static int? TicksUntilDeathByDisease(Pawn pawn)
    {
        var ticks = pawn.health.hediffSet.hediffs
            .Where(h => h.def.lethalSeverity > 0f)
            .Select(h => (Hediff: h, PerDay: h.TryGetComp<HediffComp_Immunizable>()?.SeverityChangePerDay() ?? 0f))
            .Where(d => d.PerDay > 0f)
            .Select(d => (int)((d.Hediff.def.lethalSeverity - d.Hediff.Severity) / d.PerDay * GenDate.TicksPerDay))
            .ToList();
        return ticks.Count == 0 ? null : ticks.Min();
    }

    private static (string Def, float Severity)[] ParseHediffs(string hediffs)
    {
        return hediffs.Split(new[] { ',' }, System.StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('='))
            .Select(pair =>
            {
                Require((pair.Length == 2) && float.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out _),
                    $"{string.Join("=", pair)} is not def=severity");
                return (pair[0].Trim(), float.Parse(pair[1], CultureInfo.InvariantCulture));
            })
            .ToArray();
    }
}
