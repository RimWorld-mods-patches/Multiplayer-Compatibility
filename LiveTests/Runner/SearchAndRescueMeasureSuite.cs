using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// A record of RIMW-139's before/after comparison of Search and Rescue's rebuild timing, kept to repeat it, not a check
/// of compat. Three opt-in suites, listed only when the LIVETESTS_SAR_MEASURE environment variable is 1, so that "all"
/// and the default list leave them out. Each is its own run of the games, to stay under vanilla's log limit (RIMW-145).
/// Each starts with SARbuild, which reads the sha256 of the Search and Rescue dll each peer loaded.
/// <list type="bullet">
/// <item>search-and-rescue-race: the five race cases. The doctor's Doctor and Field Rescue work is turned on after the
/// settle, in the default mode with no mark (SAR01, SAR02), with both patients marked from Orders (SAR01m, SAR02m), and in
/// AllTending (SAR01a); the far patient should come first.</item>
/// <item>search-and-rescue-m1: M1, a busy doctor building a bed when three bleeding patients appear, near, middle and a
/// far one who bleeds out first; at each of the doctor's job changes both peers' mod decisions and the mod's schedule
/// clock are recorded (SARM1a to SARM1c).</item>
/// <item>search-and-rescue-m2: M2, the toggle race at seven settles from 625 to 865 ticks, so the toggle falls at
/// different points of the mod's 120-tick clock (SARM2s625 to SARM2s865).</item>
/// </list>
/// On the unmodified mod (0.1.0-alpha.28, 15cc583) the race cases flip from run to run: the mod takes a newly free idle
/// doctor only at its next periodic rebuild, so the doctor took the near patient first in 4 of 26 idle samples (runs
/// 20261218-120953, -122032, -123450 and -141228), exactly when its wander ended before that rebuild. M1 took the mod's
/// order for 7 of 8 first tends and every later one (20261218-140120, -142339, -152102). On the patched build
/// (RimWorld-mods-patches/SearchAndRescue#1) all 20 samples went the mod's way: the race cases 10 of 10 over two runs
/// (20261218-144409, -151423), M2 7 of 7 (20261218-150052) and M1 3 of 3 (20261218-145334).
/// </summary>
internal sealed partial class SearchAndRescueSuite
{
    /// <summary>The environment variable that lists the measurement suites when it is 1.</summary>
    public const string MeasureOptIn = "LIVETESTS_SAR_MEASURE";

    private const string AllTending = "AllTending";

    private const string Orders = "SearchAndRescue.Designator_SearchAndRescue";

    private const string Race = "race";

    private const string BusyDoctor = "m1";

    private const string ToggleRace = "m2";

    // The measurement set this suite runs, or null for the compat suite.
    private readonly string? _measure;

    private SearchAndRescueSuite(Peer hostPeer, Peer clientPeer, CancellationToken token, string measure)
        : this(hostPeer, clientPeer, token)
    {
        _measure = measure;
    }

    /// <summary>The measurement suites, or none unless <see cref="MeasureOptIn"/> is 1.</summary>
    public static IEnumerable<SuiteDefinition> MeasureDefinitions()
    {
        if (Environment.GetEnvironmentVariable(MeasureOptIn) != "1")
        {
            return [];
        }

        return
        [
            Measure(Race, "the five race cases, a doctor freed by turning its work on"),
            Measure(BusyDoctor, "M1, a busy doctor and three bleeding patients"),
            Measure(ToggleRace, "M2, the toggle race at seven settles"),
        ];
    }

    private static SuiteDefinition Measure(string set, string what)
    {
        return MultiplayerSuite.Define(
            $"search-and-rescue-{set}",
            $"Search and Rescue's rebuild timing, a record of RIMW-139's comparison: {what}",
            [
                new(SearchAndRescue, "Search and Rescue", "https://steamcommunity.com/sharedfiles/filedetails/?id=3796056278"),
                Compat,
            ],
            (h, c, t) => new SearchAndRescueSuite(h, c, t, set));
    }

    private IEnumerable<ModCase> MeasureCases(string set)
    {
        return new[] { new ModCase("SARbuild", "Which Search and Rescue build each peer loaded", BuildAsync) }
            .Concat(Set(set));
    }

    private IEnumerable<ModCase> Set(string set)
    {
        if (set == Race)
        {
            return
            [
                new("SAR01", "Race: default mode, no mark, flu layout, far first",
                    () => FirstPatientAsync("sar01", Triage, EmergencyAuto)),
                new("SAR02", "Race: default mode, no mark, bleeding layout, far first",
                    () => FirstPatientAsync("sar02", Bleeding, EmergencyAuto)),
                new("SAR01m", "Race: default mode, both marked, flu layout, far first",
                    () => FirstPatientAsync("sar01m", Triage, EmergencyAuto, marked: true)),
                new("SAR02m", "Race: default mode, both marked, bleeding layout, far first",
                    () => FirstPatientAsync("sar02m", Bleeding, EmergencyAuto, marked: true)),
                new("SAR01a", "Race: AllTending, no mark, flu layout, far first",
                    () => FirstPatientAsync("sar01a", Triage, AllTending)),
            ];
        }

        if (set == BusyDoctor)
        {
            return
            [
                new("SARM1a", "Measurement: a busy doctor finishing a construction job, three bleeding patients",
                    () => BusyDoctorAsync("m1a")),
                new("SARM1b", "Measurement: the same again", () => BusyDoctorAsync("m1b")),
                new("SARM1c", "Measurement: the same again", () => BusyDoctorAsync("m1c")),
            ];
        }

        return Enumerable.Range(0, 7).Select(i =>
        {
            var settle = 625 + (i * 40);
            var layout = (i % 2) == 0 ? Triage : Bleeding;
            return new ModCase($"SARM2s{settle}", $"Measurement: the toggle race, {layout.Name} layout, settle {settle}",
                () => FirstPatientAsync($"m2s{settle}", layout, EmergencyAuto, settleTicks: settle));
        }).ToList();
    }

    // The sha256 of the Search and Rescue dll each peer loaded, so a result names its build.
    private async Task<JsonNode> BuildAsync()
    {
        var builds = new JsonObject();
        foreach (var peer in Peers)
        {
            builds[peer.Role] = (await peer.RequestAsync("sar build", "sar_build", new JsonObject(), ct)).DeepClone();
        }

        return builds;
    }

    // Both patients marked from the client's Orders, Search and rescue designator, as a player marks them.
    private async Task<JsonNode> MarkAsync(Picked names)
    {
        await Designate(client, Orders, at: names.Near);
        await Designate(client, Orders, at: names.Far);
        var state = new JsonObject { ["designations"] = new JsonArray(names.Near, names.Far) };
        var pair = await WaitPeersAsync(state, [], s => Marked(s, names.Near) && Marked(s, names.Far));
        return pair[0]["state"]!["designations"]!.DeepClone();
    }

    private static bool Marked(JsonObject pair, string name)
    {
        return pair["state"]?["designations"]?[name]?.ToJsonString().Contains("SAR_", StringComparison.Ordinal) == true;
    }

    // M1: the doctor (Construction, Doctor and Field Rescue) is building a bed when three bleeding patients appear: near,
    // middle, and far, who bleeds out first. At each of the doctor's job changes the game pauses and both peers' mod
    // decisions and the host's schedule clock are read, until three tend jobs have started or 6,000 ticks have passed.
    private async Task<JsonNode> BusyDoctorAsync(string part)
    {
        var doctor = $"{part} doctor";
        var near = $"{part} near";
        var middle = $"{part} middle";
        var far = $"{part} far";
        var frame = $"{part} frame";
        await host.InvokeAsync("pause", ct);
        var before = new Dictionary<Peer, string?>();
        try
        {
            await SetOnBothAsync(SearchAndRescue, "Search and Rescue", Mode, EmergencyAuto, before);
            await host.RequestAsync("work off", "work_off", new JsonObject { ["work"] = "Doctor" }, ct);
            await host.RequestAsync("colonist", "spawned", new JsonObject
            {
                ["name"] = doctor, ["work"] = new JsonArray("Construction", "Doctor", FieldRescue), ["only"] = true, ["joy"] = 1,
            }, ct);
            await WaitInspect(i => Spawned(i, doctor));
            // A bed an earlier sample built would stand where this frame goes, and block it.
            await host.RequestAsync("remove buildings", "buildings_removed", new JsonObject { ["def"] = "Bed" }, ct);
            await SpawnFrames(3, (frame, "Bed"));
            var state = new JsonObject { ["jobs"] = new JsonArray(doctor) };
            var building = await RunUntilStateAsync(state, r => (string?)r["jobs"]?[doctor]?["def"] == "FinishFrame", 60);
            foreach (var (name, distance, hediffs) in new[]
                     {
                         (near, 3, "Cut=17,BloodLoss=0.5"), (middle, 8, "Cut=17,BloodLoss=0.5"), (far, 15, "Cut=20,BloodLoss=0.91"),
                     })
            {
                await host.RequestAsync("patient in bed", "patient", new JsonObject
                {
                    ["name"] = name, ["near"] = doctor, ["distance"] = distance, ["hediffs"] = hediffs,
                }, ct);
            }

            await WaitInspect(i => Spawned(i, near) && Spawned(i, middle) && Spawned(i, far));
            var start = (int)building["tick"]!;
            var steps = new JsonArray();
            var tends = 0;
            var last = building["jobs"]?[doctor]?["load_id"]?.ToJsonString();
            var picked = new Picked(part);
            while (tends < 3)
            {
                var step = await RunUntilStateAsync(state, r => (r["jobs"]?[doctor]?["load_id"]?.ToJsonString() != last)
                    || ((int)r["tick"]! >= (start + 6000)), 240);
                var job = step["jobs"]?[doctor];
                if ((int)step["tick"]! >= (start + 6000))
                {
                    break;
                }

                last = job?["load_id"]?.ToJsonString();
                if ((string?)job?["def"] == "TendPatient")
                {
                    tends++;
                }

                var decisions = new JsonObject();
                foreach (var peer in Peers)
                {
                    decisions[peer.Role] = (await SchedulerAsync(peer, picked))["doctor"]?["decision"]?.DeepClone();
                }

                steps.Add((JsonNode)new JsonObject
                {
                    ["tick"] = (int)step["tick"]!, ["def"] = (string?)job?["def"], ["target"] = job?["targets"]?[0]?.DeepClone(),
                    ["decision"] = decisions, ["clock"] = (await ClockAsync())[host.Role]!.DeepClone(),
                });
            }

            var report = await host.RequestAsync("patients", "patients",
                new JsonObject { ["names"] = new JsonArray(near, middle, far), ["doctor"] = doctor }, ct);
            var evidence = new JsonObject
            {
                ["patients_at"] = start, ["steps"] = steps, ["patients_end"] = report["patients"]!.DeepClone(),
                ["tend_order"] = new JsonArray(steps.Where(s => (string?)s!["def"] == "TendPatient")
                    .Select(s => s!["target"]!.DeepClone()).ToArray()),
            };
            await WaitPeersAsync(state, []);
            return evidence;
        }
        finally
        {
            await host.RequestAsync("remove patients", "patients_removed",
                new JsonObject { ["names"] = new JsonArray(near, middle, far) }, ct);
            await host.RequestAsync("destroy", "destroyed",
                new JsonObject { ["names"] = new JsonArray(doctor, frame), ["if_present"] = true }, ct);
            await host.RequestAsync("remove buildings", "buildings_removed", new JsonObject { ["def"] = "Bed" }, ct);
            await RestoreOnBothAsync(SearchAndRescue, Mode, before);
        }
    }
}
