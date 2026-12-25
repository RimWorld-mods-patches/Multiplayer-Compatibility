using System.Globalization;
using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-309: nice to have with the next update of this suite: wait and pause in one request
// (RunUntilStoppedAsync). Don't run the suite only for this.
/// <summary>
/// Search and Rescue says its responders rank patients "by injury, distance, skill, and work priorities", under its own
/// Field Rescue work type. A map component scores every responder and patient pair and matches them: an urgency that
/// grows as the blood-loss deadline nears, against the route. Its work givers hand the doctor a vanilla TendPatient
/// job. Its README says it takes only patients marked with Orders, Search and rescue. That holds only in its MarkedOnly
/// mode: in EmergencyAuto, the default, it admits unmarked colonists who need stabilizing. The cases lay out a near
/// patient who is less urgent and a far one who dies sooner, both in bed, and a doctor with Doctor and Field Rescue
/// work. Each case starts by a player's means alone: a fresh layout while paused, the doctor made not free from the
/// client, a settle of a quarter in-game hour with the patients lying untended, then the doctor freed from the client.
/// In the control, SAR00, the mod is in MarkedOnly with no mark, so it stays out: the doctor's Doctor and Field Rescue
/// work is turned off for the settle and kept to a small allowed area by the near patient, then the area is lifted and
/// the work turned on, and the near patient must come first. In SAR03 and SAR04, in the default mode with no mark, the
/// doctor is drafted for the settle and then undrafted, as after a fight, and the far patient must come first. Cases
/// where a doctor is freed by turning its work on in the default mode are left out: the mod takes such a doctor into
/// its schedule only at its next periodic rebuild, while the doctor looks for work when its idle wander ends, so their
/// pick is a race against the mod's clock that changed from run to run (RIMW-139, the rebuild-interval report). SAR05
/// joins the client mid-game, before the mod has seen new patients and while the doctor is on the mod's tend job, as
/// the mod saves neither its clock nor its assignments, and both peers must give the doctor the same jobs after. Each
/// case sets the mode identically on both peers, as it is each player's own setting, records the mod's schedule clock
/// when the doctor is freed, and, for evidence only, runs on until the doctor's first tend job ends.
/// </summary>
internal sealed class SearchAndRescueSuite : CompatSuite
{
    private const string SearchAndRescue = "CH4AcKO3.SearchAndRescue";

    private const string Mode = "MedicalCoordinationMode";

    private const string MarkedOnly = "MarkedOnly";

    private const string EmergencyAuto = "EmergencyAuto";

    private const string FieldRescue = "SAR_FieldRescue";

    private const string Coordinator = "SearchAndRescue.SearchAndRescueCoordinator";

    // The ticks the patients lie untended before the doctor is free, a quarter of an in-game hour of 2,500 ticks: a span
    // from play, not from the mod's schedule. The far bleeder lives about 4,500 ticks.
    private const int SettleTicks = 625;

    // How far from the doctor's spot the control keeps it through the settle, in cells: the near patient lies 3 away,
    // the far one 15.
    private const int AreaRadius = 2;

    // Game ticks the first tend job has to end, and the wall-clock seconds to wait.
    private const int TendEndTicks = 2500;

    private const int TendEndSeconds = 180;

    // Wall-clock seconds a change made from the client has to show on both peers, while paused.
    private const int OnBothSeconds = 20;

    // Wall-clock seconds the check that both games still play together has, before a difference is reported.
    private const int PairSeconds = 10;

    // Game ticks the doctor has to start its first tend job once the game runs, and the wall-clock seconds to wait.
    private const int PickTicks = 1000;

    private const int PickSeconds = 120;

    private const int NearDistance = 3;

    private const int FarDistance = 15;

    // Neither patient is urgent for vanilla, so DoctorTendToHumanlikes takes them: a bruise near, and far a flu within
    // 0.05 of lethal, about 9,600 ticks from death and with no blood loss.
    private static readonly Layout Triage = new("triage", "Bruise=2", "Flu=0.96", Urgent: false);

    // Both bleed out within 45,000 ticks, so both are urgent for vanilla and DoctorTendEmergency takes them. The near
    // one dies in about 29,400 ticks, the far one in about 4,500.
    private static readonly Layout Bleeding = new("bleeding", "Cut=17,BloodLoss=0.5", "Cut=20,BloodLoss=0.91", Urgent: true);

    // The doctor's Doctor and Field Rescue priority as the layout gave it, read when the case turns that work off.
    private int? _layoutPriority;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "search-and-rescue",
        "Search and Rescue: the doctor's first patient, the same on both peers",
        [
            new(SearchAndRescue, "Search and Rescue", "https://steamcommunity.com/sharedfiles/filedetails/?id=3796056278"),
            Compat,
        ],
        (h, c, t) => new SearchAndRescueSuite(h, c, t));

    public SearchAndRescueSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "SAR";

    // Compat has no patch for the mod.
    protected override string[] CompatFor => [];

    // Each case runs whatever the one before did, so one failing case does not stop the rest.
    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("SAR00", "Control: admitting only marked patients and with none marked, the doctor tends the near patient "
                + "first, in both layouts", ControlAsync),
            new("SAR03", "In the default mode, with no mark, the doctor drafted through the settle and then undrafted tends "
                + "the far patient dying of flu first",
                () => FirstPatientAsync("sar03", Triage, EmergencyAuto, draftedFirst: true)),
            new("SAR04", "In the default mode, with no mark, the doctor drafted through the settle and then undrafted tends "
                + "the far patient who bleeds out sooner first",
                () => FirstPatientAsync("sar04", Bleeding, EmergencyAuto, draftedFirst: true)),
            new("SAR05", "After a mid-game join, before the mod has seen the patients and while it runs an assignment, "
                + "both peers give the doctor the same jobs", JoinAsync),
        ];
    }

    // Both layouts with the mod out of play: the near patient must come first, or the layout does not test what SAR03 and
    // SAR04 say it does.
    private async Task<JsonNode> ControlAsync()
    {
        return new JsonObject
        {
            // For evidence only, the first case after the join: the mod saves no schedule clock, so the client that has
            // just loaded the host's game may stand at another point of it than the host.
            ["clock_after_join"] = await ClockAsync(),
            [Triage.Name] = await FirstPatientAsync("sar00a", Triage, MarkedOnly),
            [Bleeding.Name] = await FirstPatientAsync("sar00b", Bleeding, MarkedOnly),
        };
    }

    // SAR05. The mod saves neither its schedule clock nor its assignments, and Multiplayer's join point saves the game and
    // loads it again on every peer, so each peer's coordinator starts over at a join. The case joins the client twice: once
    // with new patients laid out that the mod has not seen, once while the doctor is on the mod's tend job, and both
    // peers must give the doctor the same jobs afterwards.
    private async Task<JsonNode> JoinAsync()
    {
        return new JsonObject
        {
            ["before_seen"] = await JoinedAsync("sar05a", whileTending: false),
            ["while_tending"] = await JoinedAsync("sar05b", whileTending: true),
        };
    }

    private async Task<JsonObject> JoinedAsync(string part, bool whileTending)
    {
        var names = new Picked(part);
        await host.InvokeAsync("pause", ct);
        var before = new Dictionary<Peer, string?>();
        try
        {
            await SetOnBothAsync(SearchAndRescue, "Search and Rescue", Mode, EmergencyAuto, before);
            var evidence = new JsonObject { ["laid_out"] = (await LayOutAsync(names, Bleeding, "Doctor", FieldRescue)).DeepClone() };
            Pick? tending = null;
            if (whileTending)
            {
                // The mod's own tend job, as in SAR04: drafted through the settle, then undrafted.
                await DraftAsync(names.Doctor, true);
                evidence["settle"] = await SettleAsync(names, Bleeding);
                evidence["freed"] = await FreeDoctorAsync(names, draftedFirst: true);
                tending = await RunToPickAsync(names);
                var decisions = await DecisionsAsync(names);
                evidence["before_join"] = new JsonObject
                {
                    ["jobs"] = tending.Jobs.DeepClone(), ["state"] = Arr(tending.Pair), ["decision"] = decisions,
                };
                TendTarget(tending, names, evidence);
                if ((string?)decisions[host.Role] is not { } issued || !issued.StartsWith("issued TendPatient", StringComparison.Ordinal))
                {
                    throw new CaseFailure($"Layout: the doctor's tend before the join is not the mod's: {decisions.ToJsonString()}",
                        evidence);
                }
            }

            evidence["clock_before_join"] = await ClockAsync();
            evidence["warm_join"] = await WarmJoinAsync();
            await NoDesyncAsync("at the join", evidence);
            evidence["clock_after_join"] = await ClockAsync();
            var differences = new List<string>();
            evidence["job_after_join"] = await JobProgressAsync(names, differences);
            Pick pick;
            try
            {
                pick = tending ?? await RunToPickAsync(names);
            }
            catch (CaseFailure e)
            {
                throw new CaseFailure($"After a mid-game join {Joined(whileTending)}: {e.Message}", evidence);
            }

            if (!whileTending)
            {
                evidence["jobs"] = pick.Jobs;
                evidence["state"] = Arr(pick.Pair);
                evidence["job_progress"] = await JobProgressAsync(names, differences);
            }

            evidence["decision_after_join"] = await DecisionsAsync(names);
            evidence["saved"] = await SavedAsync(names, differences);
            evidence["first_tend_end"] = await FirstTendEndAsync(names, pick, differences);
            await NoDesyncAsync("after the join", evidence);
            if (differences.Count > 0)
            {
                throw new CaseFailure($"After a mid-game join {Joined(whileTending)} the peers diverge: "
                    + string.Join("; ", differences), evidence);
            }

            TendTarget(pick, names, evidence);
            return evidence;
        }
        finally
        {
            await RemoveLayoutAsync(names);
            await RestoreOnBothAsync(SearchAndRescue, Mode, before);
        }
    }

    private static string Joined(bool whileTending) =>
        whileTending ? "while the doctor is on the mod's tend job" : "before the mod has seen the patients";

    // A desync Multiplayer has found fails the case as one, with where the games parted.
    private async Task NoDesyncAsync(string when, JsonObject evidence)
    {
        try
        {
            await WaitPair();
        }
        catch (CaseFailure e)
        {
            evidence["desync"] = e.Evidence?.DeepClone();
            throw new CaseFailure($"A mid-game join, {when}: {e.Message}", evidence);
        }
    }

    // The mod's last decision for the doctor on both peers, as its scheduler dump gives it.
    private async Task<JsonObject> DecisionsAsync(Picked names)
    {
        var decisions = new JsonObject();
        foreach (var peer in Peers)
        {
            decisions[peer.Role] = (await SchedulerAsync(peer, names))["doctor"]?["decision"]?.DeepClone();
        }

        return decisions;
    }

    // The game runs until the doctor starts its first tend job; both peers must report the same one, at the same tick,
    // with the same saved Search and Rescue state.
    private async Task<JsonNode> FirstPatientAsync(string part, Layout layout, string mode, bool draftedFirst = false)
    {
        var names = new Picked(part);
        var control = mode == MarkedOnly;
        await host.InvokeAsync("pause", ct);
        var before = new Dictionary<Peer, string?>();
        var area = $"{names.Doctor} area";
        var areaMade = false;
        try
        {
            await SetOnBothAsync(SearchAndRescue, "Search and Rescue", Mode, mode, before);
            var laid = await LayOutAsync(names, layout, "Doctor", FieldRescue);
            // The doctor is not free for the settle: drafted as in a fight, or off medical work and kept by the near
            // patient, whom an idle doctor might otherwise wander away from.
            if (draftedFirst)
            {
                await DraftAsync(names.Doctor, true);
            }
            else
            {
                await WorkAsync(names.Doctor, false);
                areaMade = true;
                await host.RequestAsync("allowed area", "allowed_area",
                    new JsonObject { ["name"] = area, ["around"] = names.Doctor, ["radius"] = AreaRadius }, ct);
                await AreaOnBothAsync(area, true);
                await RestrictAsync(names.Doctor, area);
            }

            var settle = await SettleAsync(names, layout);
            var freed = await FreeDoctorAsync(names, draftedFirst);
            var pick = await RunToPickAsync(names);
            var evidence = new JsonObject
            {
                ["mode"] = mode, ["mode_before"] = Modes(before), ["laid_out"] = laid.DeepClone(), ["settle"] = settle,
                ["freed"] = freed,
                // When the doctor looked for work after it was free: its first job since that is not idling, with the
                // tick it was first seen and its target.
                ["first_work_job_after_freed"] = pick.Jobs.FirstOrDefault(j => !Idle((string?)j!["def"]))?.DeepClone(),
                ["jobs"] = pick.Jobs, ["at_pick"] = pick.AtPick, ["state"] = Arr(pick.Pair),
            };
            // Everything is read before any check, so each failure carries it all; the checks then go from a difference
            // between the peers to the layout to the order.
            var differences = new List<string>();
            evidence["job_progress"] = await JobProgressAsync(names, differences);
            evidence["saved"] = await SavedAsync(names, differences);
            // At the pick, on both peers: reading the scheduler rebuilds its admission cache, which the mod also clears
            // and rebuilds at every schedule, so the run that follows goes on from one state on both.
            var scheduler = new JsonObject
            {
                [host.Role] = await SchedulerAsync(host, names),
                [client.Role] = await SchedulerAsync(client, names),
            };
            evidence["scheduler"] = scheduler;
            var scores = scheduler[host.Role]!["patients"]!;
            var decision = $"the mod's last decision for the doctor: {(string?)scheduler[host.Role]!["doctor"]?["decision"] ?? "none"}";
            evidence["first_tend_end"] = await FirstTendEndAsync(names, pick, differences);
            if (differences.Count > 0)
            {
                throw new CaseFailure($"The peers differ at the pick: {string.Join("; ", differences)}. "
                    + $"{Shown(names.Near, null, scores)}; {Shown(names.Far, null, scores)}", evidence);
            }

            string target;
            try
            {
                target = TendTarget(pick, names, evidence);
            }
            catch (CaseFailure e)
            {
                // Search and Rescue may offer no treatment without medicine on the map: its options say so.
                throw new CaseFailure($"{e.Message}. {Shown(names.Near, null, scores)}; {Shown(names.Far, null, scores)}",
                    e.Evidence);
            }

            var patients = pick.AtPick[host.Role]!;
            var nearNow = patients[names.Near]!;
            var farNow = patients[names.Far]!;
            if (control && (target != names.Near))
            {
                throw new CaseFailure($"The layout does not test the mod: admitting only marked patients and with none "
                    + $"marked, the doctor tended {names.Far} first, not the near {names.Near}: "
                    + $"{Shown(names.Near, nearNow, scores)}; {Shown(names.Far, farNow, scores)}", evidence);
            }

            if (!control && (target != names.Far))
            {
                throw new CaseFailure($"In {mode}, with no mark, the doctor tended "
                    + $"{names.Near} first, not the far {names.Far} who dies sooner: {Shown(names.Near, nearNow, scores)}; "
                    + $"{Shown(names.Far, farNow, scores)}; {decision}", evidence);
            }

            return evidence;
        }
        finally
        {
            await RemoveLayoutAsync(names);
            if (areaMade)
            {
                await host.RequestAsync("allowed area", "allowed_area", new JsonObject { ["name"] = area, ["remove"] = true }, ct);
            }

            await RestoreOnBothAsync(SearchAndRescue, Mode, before);
        }
    }

    // The settle: the game runs a fixed span while the doctor is not free. No one may tend either patient meanwhile, not
    // the doctor and not a patient itself, and the layout must still hold at its end, the doctor nearer the near patient.
    private async Task<JsonObject> SettleAsync(Picked names, Layout layout)
    {
        var state = new JsonObject { ["jobs"] = new JsonArray(names.Doctor, names.Near, names.Far) };
        var start = (int)(await host.RequestAsync("state", "state", (JsonObject)state.DeepClone(), ct))["tick"]!;
        var tends = new JsonArray();
        var settled = await RunUntilStateAsync(state, r =>
        {
            foreach (var name in new[] { names.Doctor, names.Near, names.Far })
            {
                if ((string?)r["jobs"]?[name]?["def"] == "TendPatient")
                {
                    tends.Add((JsonNode)new JsonObject { ["tick"] = (int)r["tick"]!, ["pawn"] = name, ["job"] = r["jobs"]![name]!.DeepClone() });
                }
            }

            return (int)r["tick"]! >= (start + SettleTicks);
        }, PickSeconds);
        var patients = await PatientsAsync(host, names);
        var settle = new JsonObject
        {
            ["ticks"] = SettleTicks, ["from"] = start, ["to"] = (int)settled["tick"]!, ["tends"] = tends,
            ["doctor_job"] = settled["jobs"]?[names.Doctor]?.DeepClone(), ["patients"] = patients.DeepClone(),
        };
        if (tends.Count > 0)
        {
            throw new CaseFailure($"Layout: a patient was tended during the settle: {tends.ToJsonString()}", settle);
        }

        try
        {
            CheckLaidOut(patients, layout, names.Near, names.Far);
        }
        catch (CaseFailure e)
        {
            throw new CaseFailure($"{e.Message}, after the settle", settle);
        }

        var near = (double)patients[names.Near]!["distance"]!;
        var far = (double)patients[names.Far]!["distance"]!;
        if (far <= near)
        {
            throw new CaseFailure($"Layout: after the settle the doctor stands {Number(patients[names.Far]!["distance"])} cells "
                + $"from the far patient and {Number(patients[names.Near]!["distance"])} from the near one, so vanilla's closest-first pick no longer tells the mod's order apart",
                settle);
        }

        return settle;
    }

    // The player frees the doctor from the client: Doctor and Field Rescue work on again, or undrafted in SAR03 and
    // SAR04. For evidence, the tick and, on both peers, the mod's schedule clock then.
    private async Task<JsonObject> FreeDoctorAsync(Picked names, bool draftedFirst)
    {
        if (draftedFirst)
        {
            await DraftAsync(names.Doctor, false);
        }
        else
        {
            // Vanilla tends no patient outside the doctor's area, so the area goes before the work comes back.
            await RestrictAsync(names.Doctor, null);
            await WorkAsync(names.Doctor, true);
        }

        var clock = await ClockAsync();
        return new JsonObject
        {
            ["by"] = draftedFirst ? "undrafted" : "Doctor and Field Rescue work on", ["tick"] = clock[host.Role]!["tick"]!.DeepClone(),
            ["clock"] = clock,
        };
    }

    // Turns the doctor's Doctor and Field Rescue work off or on again from the client's work tab, while paused, and waits
    // until both peers have it so. On again is the priority the layout gave, which the game stores as 3 when manual
    // priorities are off.
    private async Task WorkAsync(string doctor, bool on)
    {
        JsonNode Work() => new JsonArray("Doctor", FieldRescue);
        var priority = 0;
        if (on)
        {
            priority = _layoutPriority ?? throw new InvalidOperationException("The doctor's work was not turned off first");
        }
        else
        {
            var laid = await host.RequestAsync("work", "work", new JsonObject { ["pawn"] = doctor, ["work"] = Work() }, ct);
            _layoutPriority = laid["priorities"]!.AsObject().Select(w => (int)w.Value!).Max();
        }

        await client.RequestAsync("work", "work", new JsonObject { ["pawn"] = doctor, ["work"] = Work(), ["priority"] = priority }, ct);
        await OnBothAsync(
            async peer =>
            {
                var read = await peer.RequestAsync("work", "work", new JsonObject { ["pawn"] = doctor, ["work"] = Work() }, ct);
                return read["priorities"]!.DeepClone();
            },
            priorities => priorities!.AsObject().All(w => (int)w.Value! == priority),
            seen => $"The doctor's work: the peers do not both have priority {priority}: {seen.ToJsonString()}");
    }

    // Waits until both peers have the allowed area, or have none of that label.
    private async Task AreaOnBothAsync(string area, bool exists)
    {
        await OnBothAsync(
            async peer =>
            {
                var read = await peer.RequestAsync("allowed area", "allowed_area", new JsonObject { ["name"] = area, ["read"] = true }, ct);
                return read.DeepClone();
            },
            read => (bool?)read!["exists"] == exists,
            seen => $"The allowed area {area}: the peers do not both {(exists ? "have" : "lack")} it: {seen.ToJsonString()}");
    }

    // Restricts the doctor to the allowed area, or with null lets it go anywhere, from the client's assign tab, while
    // paused, and waits until both peers have it so.
    private async Task RestrictAsync(string doctor, string? area)
    {
        await client.RequestAsync("area restriction", "area_restriction",
            new JsonObject { ["pawn"] = doctor, ["area"] = area, ["set"] = true }, ct);
        await OnBothAsync(
            async peer =>
            {
                var read = await peer.RequestAsync("area restriction", "area_restriction", new JsonObject { ["pawn"] = doctor }, ct);
                return read["area"]?.DeepClone();
            },
            read => (string?)read == area,
            seen => $"The doctor's area: the peers do not both have {area ?? "no area"}: {seen.ToJsonString()}");
    }

    /// <summary>
    /// Reads a value on both peers until both have the one wanted, for <see cref="OnBothSeconds"/> of wall-clock time.
    /// Before it reports a difference, it checks that both games still play together, caught up: a client that
    /// Multiplayer dropped, or a desync, fails with that cause instead.
    /// </summary>
    private async Task OnBothAsync(Func<Peer, Task<JsonNode?>> read, Func<JsonNode?, bool> wanted, Func<JsonObject, string> difference)
    {
        var deadline = DateTime.UtcNow.AddSeconds(OnBothSeconds);
        var seen = new JsonObject();
        while (true)
        {
            foreach (var peer in Peers)
            {
                seen[peer.Role] = await read(peer);
            }

            if (Peers.All(p => wanted(seen[p.Role])))
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                break;
            }

            await Task.Delay(100, ct);
        }

        await WaitPair(timeoutSeconds: PairSeconds);
        throw new CaseFailure(difference(seen), seen);
    }

    // Search and Rescue's schedule clock on both peers, at one paused tick.
    private async Task<JsonObject> ClockAsync()
    {
        var clock = new JsonObject();
        foreach (var peer in Peers)
        {
            clock[peer.Role] = (await peer.RequestAsync("sar clock", "sar_clock", new JsonObject(), ct)).DeepClone();
        }

        return clock;
    }

    // Drafts or undrafts the doctor from the client's interface and waits until both peers have it so.
    private async Task DraftAsync(string doctor, bool drafted)
    {
        await client.RequestAsync("draft", "draft", new JsonObject { ["pawn"] = doctor, ["drafted"] = drafted }, ct);
        try
        {
            await WaitPeersAsync(null, [(doctor, "drafter.Drafted")],
                s => string.Equals((string?)s["reads"]?[doctor + ":drafter.Drafted"], drafted.ToString(),
                    StringComparison.OrdinalIgnoreCase));
        }
        catch (CaseFailure e)
        {
            throw new CaseFailure($"The doctor {(drafted ? "drafted" : "undrafted")}: {e.Message}", e.Evidence);
        }
    }

    // For evidence only: the game runs on until the doctor's first tend job ends, or for TendEndTicks. It says whether
    // the doctor finished tending that patient or was taken off it while it still needed tending, which
    // PreemptRoutineWorkForEmergencies may do, and what the doctor did next. Null when the doctor started no tend job.
    private async Task<JsonObject?> FirstTendEndAsync(Picked names, Pick pick, List<string> differences)
    {
        var first = pick.Picked["jobs"]?[names.Doctor];
        if ((string?)first?["def"] != "TendPatient")
        {
            return null;
        }

        var loadId = first["load_id"]?.ToJsonString();
        var target = (string?)first["targets"]?[0];
        var state = new JsonObject { ["jobs"] = new JsonArray(names.Doctor) };
        var start = (int)pick.Picked["tick"]!;
        var after = await RunUntilStateAsync(state, r => (r["jobs"]?[names.Doctor]?["load_id"]?.ToJsonString() != loadId)
            || ((int)r["tick"]! >= (start + TendEndTicks)), TendEndSeconds);
        var ended = after["jobs"]?[names.Doctor]?["load_id"]?.ToJsonString() != loadId;
        try
        {
            await WaitPeersAsync(state, []);
        }
        catch (CaseFailure e)
        {
            differences.Add($"after the first tend job: {e.Message}");
        }

        var patients = await PatientsAsync(host, names);
        var stillNeeds = target == null ? null : (bool?)patients[target]?["needs_tend"];
        return new JsonObject
        {
            ["ended"] = ended, ["tick"] = (int)after["tick"]!, ["first_target"] = target,
            ["first_target_still_needs_tend"] = stillNeeds, ["preempted"] = ended && (stillNeeds == true),
            // The doctor's own job: the settle saw no one else tend, and the doctor is the only colonist with Doctor work.
            ["first_completed_tend"] = ended && (stillNeeds == false)
                ? new JsonObject { ["tender"] = names.Doctor, ["patient"] = target }
                : null,
            ["next_job"] = after["jobs"]?[names.Doctor]?.DeepClone(), ["patients"] = patients,
        };
    }

    // An idle pawn's jobs: wandering about and the waits between.
    private static bool Idle(string? def)
    {
        return (def == null) || (def == "GotoWander") || def.StartsWith("Wait", StringComparison.Ordinal);
    }

    private static JsonObject Modes(Dictionary<Peer, string?> before)
    {
        var modes = new JsonObject();
        foreach (var (peer, value) in before)
        {
            modes[peer.Role] = value;
        }

        return modes;
    }

    // How far each peer's doctor is into its job, paused at one tick: the job's load ID, its toil and the ticks spent in
    // that toil. The game has no job start tick; a job started on another tick on the client shows as other ticks spent,
    // which is a finding even when the target is the same.
    private async Task<JsonObject> JobProgressAsync(Picked names, List<string> differences)
    {
        string[] paths = ["jobs.curJob.loadID", "jobs.curDriver.curToilIndex", "jobs.curDriver.debugTicksSpentThisToil"];
        var started = new JsonObject();
        foreach (var peer in Peers)
        {
            var report = await ReadAsync(peer, paths.Select(p => (names.Doctor, p)).ToArray());
            var values = new JsonObject();
            foreach (var path in paths)
            {
                values[path] = report[names.Doctor + ":" + path]?.DeepClone();
            }

            started[peer.Role] = values;
        }

        if (!JsonNode.DeepEquals(started[host.Role], started[client.Role]))
        {
            differences.Add($"the doctors are at different points of their job: {started.ToJsonString()}");
        }

        return started;
    }

    // What Search and Rescue saves on the map, and the designations on the patients, are the same on both peers.
    private async Task<JsonNode?> SavedAsync(Picked names, List<string> differences)
    {
        var state = new JsonObject
        {
            ["components"] = new JsonArray(Coordinator), ["designations"] = new JsonArray(names.Near, names.Far),
        };
        try
        {
            var pair = await WaitPeersAsync(state, []);
            return pair[0]["state"]!.DeepClone();
        }
        catch (CaseFailure e)
        {
            differences.Add($"Search and Rescue's saved state or the designations: {e.Message}");
            return null;
        }
    }

    private async Task<JsonNode> SchedulerAsync(Peer peer, Picked names)
    {
        var report = await peer.RequestAsync("sar scheduler", "sar_scheduler",
            new JsonObject { ["names"] = new JsonArray(names.Near, names.Far), ["doctor"] = names.Doctor }, ct);
        return report.DeepClone();
    }

    // A patient as vanilla sees it, when given, then as the mod does: its urgency, care origin, whether it is ready for
    // the emergency and the follow-up treatment lane, and its best treatment weight.
    private static string Shown(string name, JsonNode? patient, JsonNode scores)
    {
        var score = scores[name];
        var urgency = $"urgency {Number(score?["urgency"])}";
        var mod = (bool?)score?["listed"] == true
            ? $"Search and Rescue: {urgency}, origin {(string?)score!["origin"]}, treat ready {(string?)score["treat_ready"]}, "
                + $"follow-up ready {(string?)score["followup_ready"]}, best treatment weight "
                + $"{Number(score["best_option_weight"])}"
            : $"Search and Rescue: {urgency}, not among its patients";
        return patient == null ? $"{name}: {mod}" : $"{Show(name, patient)}; {mod}";
    }

    /// <summary>
    /// With the game paused, makes the doctor, a colonist whose only work is "work", then the near and the far
    /// patient, and checks they lie in bed needing tending. Returns what the host makes of both.
    /// </summary>
    private async Task<JsonObject> LayOutAsync(Picked names, Layout layout, params string[] work)
    {
        await host.RequestAsync("work off", "work_off", new JsonObject { ["work"] = "Doctor" }, ct);
        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = names.Doctor, ["work"] = new JsonArray(work.Select(w => (JsonNode)w).ToArray()), ["only"] = true,
            ["joy"] = 1,
        }, ct);
        await WaitInspect(i => Spawned(i, names.Doctor));
        await PatientAsync(names.Near, names.Doctor, NearDistance, layout.Near);
        await PatientAsync(names.Far, names.Doctor, FarDistance, layout.Far);
        await WaitInspect(i => Spawned(i, names.Near) && Spawned(i, names.Far));
        var laid = await PatientsAsync(host, names);
        CheckLaidOut(laid, layout, names.Near, names.Far);
        return laid;
    }

    /// <summary>
    /// Runs the game until the doctor starts its first tend job, or for <see cref="PickTicks"/>, and waits for both peers
    /// to agree on its job. Returns the host's state at the pick, both peers' states, what each makes of the patients
    /// then, and the doctor's jobs the host saw on the way, each with its first target and the tick it was first seen.
    /// </summary>
    private async Task<Pick> RunToPickAsync(Picked names)
    {
        var state = new JsonObject { ["jobs"] = new JsonArray(names.Doctor) };
        var start = (int)(await host.RequestAsync("state", "state", (JsonObject)state.DeepClone(), ct))["tick"]!;
        var jobs = new JsonArray();
        string? last = null;
        var picked = await RunUntilStateAsync(state, r =>
        {
            var job = Job(r, names.Doctor);
            if (job != last)
            {
                jobs.Add((JsonNode)new JsonObject
                {
                    ["tick"] = (int)r["tick"]!, ["def"] = job, ["target"] = r["jobs"]?[names.Doctor]?["targets"]?[0]?.DeepClone(),
                });
                last = job;
            }

            return (job == "TendPatient") || ((int)r["tick"]! >= (start + PickTicks));
        }, PickSeconds);
        var pair = await NamingPicksAsync(state, () => WaitPeersAsync(state, []));
        var atPick = new JsonObject
        {
            [host.Role] = await PatientsAsync(host, names),
            [client.Role] = await PatientsAsync(client, names),
        };
        return new Pick(picked, pair, atPick, jobs);
    }

    /// <summary>
    /// The patient the doctor's first tend job targets, or a layout failure when it started none or tended someone
    /// else.
    /// </summary>
    private static string TendTarget(Pick pick, Picked names, JsonObject evidence)
    {
        if (Job(pick.Picked, names.Doctor) != "TendPatient")
        {
            throw new CaseFailure($"Layout: the doctor started no tend job within {PickTicks} ticks; its job is "
                + $"{Job(pick.Picked, names.Doctor) ?? "none"}", evidence);
        }

        var target = (string?)pick.Picked["jobs"]?[names.Doctor]?["targets"]?[0];
        if ((target != names.Near) && (target != names.Far))
        {
            throw new CaseFailure($"Layout: the doctor's first tend job targets {target}, neither {names.Near} nor "
                + $"{names.Far}", evidence);
        }

        return target;
    }

    private async Task RemoveLayoutAsync(Picked names)
    {
        await host.RequestAsync("remove patients", "patients_removed",
            new JsonObject { ["names"] = new JsonArray(names.Near, names.Far) }, ct);
        await host.RequestAsync("destroy", "destroyed",
            new JsonObject { ["names"] = new JsonArray(names.Doctor), ["if_present"] = true }, ct);
    }

    private Task PatientAsync(string name, string doctor, int distance, string hediffs)
    {
        return host.RequestAsync("patient in bed", "patient", new JsonObject
        {
            ["name"] = name, ["near"] = doctor, ["distance"] = distance, ["hediffs"] = hediffs,
        }, ct);
    }

    private async Task<JsonObject> PatientsAsync(Peer peer, Picked names)
    {
        var report = await peer.RequestAsync("patients", "patients",
            new JsonObject { ["names"] = new JsonArray(names.Near, names.Far), ["doctor"] = names.Doctor }, ct);
        return report["patients"]!.DeepClone().AsObject();
    }

    // Both patients lie in their beds needing tending, as urgent for vanilla as the layout means them to be.
    private static void CheckLaidOut(JsonObject laid, Layout layout, params string[] names)
    {
        foreach (var name in names)
        {
            var patient = laid[name]!;
            if (((bool?)patient["in_bed"] != true) || ((bool?)patient["needs_tend"] != true)
                || ((bool?)patient["urgent"] != layout.Urgent))
            {
                throw new CaseFailure($"Layout: {name} should lie in bed needing tending, "
                    + $"{(layout.Urgent ? "urgent" : "not urgent")} for vanilla: {patient.ToJsonString()}", laid.DeepClone());
            }
        }
    }

    private static string Show(string name, JsonNode patient)
    {
        return $"{name} {Show(patient, (bool?)patient["urgent"] == true)}";
    }

    private static string Show(JsonNode patient, bool urgent)
    {
        var parts = new List<string> { $"distance {Number(patient["distance"])}" };
        parts.Add(urgent ? "urgent for vanilla" : "not urgent for vanilla");
        if (patient["ticks_to_death_by_blood_loss"] is { } bleeding)
        {
            parts.Add($"bleeds out in about {Number(bleeding)} ticks");
        }

        if (patient["ticks_to_death_by_disease"] is { } disease)
        {
            parts.Add($"dies of disease in about {Number(disease)} ticks");
        }

        parts.Add(string.Join(", ", patient["hediffs"]!.AsArray().Select(h => (string?)h)));
        return string.Join(", ", parts);
    }

    private static string Number(JsonNode? value)
    {
        return value == null ? "none" : ((double)value).ToString("#,0.#", CultureInfo.InvariantCulture);
    }

    private static string? Job(JsonObject state, string pawn)
    {
        return (string?)state["jobs"]?[pawn]?["def"];
    }

    // A difference between the peers' picks fails the case with each peer's own report.
    private async Task<T> NamingPicksAsync<T>(JsonObject state, Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (CaseFailure e)
        {
            var seen = new List<string>();
            foreach (var peer in Peers)
            {
                var own = await peer.RequestAsync("state", "state", (JsonObject)state.DeepClone(), ct);
                seen.Add($"{peer.Role}: {own["jobs"]?.ToJsonString()}");
            }

            throw new CaseFailure($"The peers' doctors picked differently: {e.Message}; {string.Join("; ", seen)}", e.Evidence);
        }
    }

    /// <summary>
    /// Sets a mod's setting on both peers, as each player sets their own, and checks they agree. Records what each had
    /// in "before" as it goes, so a set that fails on the client still restores the host.
    /// </summary>
    private async Task SetOnBothAsync(string mod, string name, string field, JsonNode value, Dictionary<Peer, string?> before)
    {
        foreach (var peer in Peers)
        {
            var set = await SetSetting(peer, mod, field, value.DeepClone());
            before[peer] = (string?)set["before"];
            if (!string.Equals((string?)set["after"], value.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                throw new CaseFailure($"{name}'s {field} on {peer.Role} is {(string?)set["after"]}, not {value}",
                    set.DeepClone());
            }
        }
    }

    // A bool setting is restored as a bool, anything else, such as an enum member, by its name.
    private async Task RestoreOnBothAsync(string mod, string field, Dictionary<Peer, string?> before)
    {
        foreach (var (peer, value) in before)
        {
            if (value is { } had)
            {
                await SetSetting(peer, mod, field, bool.TryParse(had, out var flag) ? flag : had);
            }
        }
    }

    /// <summary>The names of a case part's doctor and patients, such as "sar00a doctor".</summary>
    private sealed record Picked(string Part)
    {
        public string Doctor => $"{Part} doctor";

        public string Near => $"{Part} near";

        public string Far => $"{Part} far";
    }

    /// <summary>
    /// The host's state at the pick, both peers' states once they agree, each one's patients then, and the doctor's jobs
    /// on the way.
    /// </summary>
    private sealed record Pick(JsonObject Picked, JsonObject[] Pair, JsonObject AtPick, JsonArray Jobs);

    /// <summary>A case's patients: the near and the far one's hediffs, and whether vanilla counts both as urgent.</summary>
    private sealed record Layout(string Name, string Near, string Far, bool Urgent);
}
