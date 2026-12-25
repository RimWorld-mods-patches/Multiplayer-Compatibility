using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-302: nice to have with the next update of this suite: wait and pause in one request
// (RunUntilStoppedAsync). Don't run the suite only for this.
/// <summary>
/// Misc. Training: the shooting range's repair and auto-rearm buttons, and practice shooting ordered from the
/// right-click menu. Compat syncs both buttons; without that, pressing one on the client changes only the client's game.
/// </summary>
internal sealed class MiscTrainingSuite : CompatSuite
{
    // In-game ticks of practice before the shooter's Shooting skill is compared.
    private const int PracticeTicks = 500;

    // Ticks of archery after the order: the walk to the stand cell, then an arrow every 350 ticks.
    private const int ArcheryTicks = 1500;

    private const string Range = "range";

    private const string Archery = "archery";

    private const string Shooter = "shooter";

    private const string RepairingDisabled = "repairingDisabled";

    private const string Drafted = "drafter.Drafted";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "misc-training",
        "Misc. Training repair and auto-rearm buttons, and practice shooting",
        [
            new("haplo.miscellaneous.training", "Misc. Training", "https://steamcommunity.com/sharedfiles/filedetails/?id=717575199"),
            Compat,
        ],
        (h, c, t) => new MiscTrainingSuite(h, c, t));

    public MiscTrainingSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "MT";

    protected override string[] CompatFor => ["haplo.miscellaneous.training"];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("MT01", "Client toggles the shooting range's repairing; the field and its home-area cell agree", ToggleRepairingAsync),
            new("MT02", "Client turns off the shooting range's auto-rearm", ToggleAutoRearmAsync),
            // The ticket's MT03 covers practice shooting and the archery random patch; they are two cases here.
            new("MT03a", "Client orders a drafted colonist to practice shooting from the right-click menu", PracticeShootingAsync),
            new("MT03b", "Client orders a drafted colonist to practice archery, which shoots arrows through compat's seeded random", PracticeArcheryAsync),
        ];
    }

    private readonly HashSet<string> _fixtures = [];

    // Each case sets up what it needs, so a case that fails does not take the next ones with it. A fixture counts as
    // set up once its last step succeeded; a half-made one is not retried, and the cases needing it fail on it.
    private async Task FixtureAsync(string name, Func<Task> setUp)
    {
        if (!_fixtures.Add(name))
        {
            return;
        }

        await setUp();
    }

    // A target needs a free stand cell 6 or more cells in front of it, in its line of sight, whatever the map.
    private Task TargetAsync(string name, string def)
    {
        return FixtureAsync(name, async () =>
        {
            await Spawn((name, def));
            await ClearAroundAsync(name, 12);
        });
    }

    // A new colonist, so the case does not depend on the generated colony having one who can do violence. Training
    // refuses a tired or hungry pawn, and recreation ends a practice job once recreation is full.
    private Task ShooterAsync()
    {
        return FixtureAsync(Shooter, async () =>
        {
            await TargetAsync(Range, "ShootingRangeTarget");
            await host.RequestAsync("colonist", "spawned", new JsonObject
            {
                ["name"] = Shooter, ["near"] = Range, ["violent"] = true, ["weapon"] = "Gun_Revolver", ["joy"] = 0.3,
            }, ct);
            await WaitInspect(i => Spawned(i, Shooter));
        });
    }

    // The button sets an unsaved field and the home-area cell under the range.
    private async Task<JsonNode> ToggleRepairingAsync()
    {
        await TargetAsync(Range, "ShootingRangeTarget");
        var cell = new JsonObject { ["areas"] = new JsonArray(new JsonObject { ["around"] = Range, ["radius"] = 0 }) };
        var before = await WaitPeersAsync(cell, [(Range, RepairingDisabled)]);
        var disabled = ReadValue(before[0], Range, RepairingDisabled) == "True";
        await PressLabel(client, Range, disabled ? "Text_Building_Repairing_disabled" : "Text_Building_Repairing_enabled");
        var after = await WaitPeersAsync(cell, [(Range, RepairingDisabled)],
            r => ReadValue(r, Range, RepairingDisabled) == (!disabled).ToString());
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    // Saved only when off: the default is on. The 1.7 build's archery target saves autoRearm too, but offers no button.
    private async Task<JsonNode> ToggleAutoRearmAsync()
    {
        await TargetAsync(Range, "ShootingRangeTarget");
        await PressLabel(client, Range, "CommandAutoRearm");
        return Arr(await WaitThings(t => Value(t[Range], "autoRearm") == "False"));
    }

    // The option undrafts the pawn and gives it the practice job; Multiplayer syncs the ordered job.
    private async Task<JsonNode> PracticeShootingAsync()
    {
        await ShooterAsync();
        var ordered = await OrderPracticeAsync(Range, "TrainingFacility_PracticeShooting", "UseShootingRange_NonJoy");
        var start = (int)ordered[0]["state"]!["tick"]!;
        var running = await RunUntil(i => (int)i["tick"]! >= (start + PracticeTicks));
        var skill = await WaitPeersAsync(null, [(Shooter, "skill:Shooting.levelInt"), (Shooter, "skill:Shooting.xpSinceLastLevel")]);
        return new JsonObject { ["ordered"] = Arr(ordered), ["running"] = Arr(running), ["skill"] = Arr(skill) };
    }

    // Compat's only Misc. Training patch seeds JobDriver_Archery.ShootArrow's random calls, made every 350 ticks while the
    // shooter stands at the target. They run only on a peer whose current map is the target's, so here, with one map,
    // both peers make them, and the case shows the patched method runs in step on both. A peer looking at another
    // map makes none, which needs a second map to test.
    private async Task<JsonNode> PracticeArcheryAsync()
    {
        await ShooterAsync();
        await TargetAsync(Archery, "ArcheryTarget");
        var ordered = await OrderPracticeAsync(Archery, "TrainingFacility_PracticeArchery", "ArcheryShootArrows");
        var start = (int)ordered[0]["state"]!["tick"]!;
        var running = await RunUntil(i => (int)i["tick"]! >= (start + ArcheryTicks));
        // Still practising, at the stand cell the job chose: arrows were shot, not only walked towards.
        var job = new JsonObject { ["jobs"] = new JsonArray(Shooter) };
        var shooting = await WaitPeersAsync(job,
            [(Shooter, "Position"), (Shooter, "skill:Shooting.levelInt"), (Shooter, "skill:Shooting.xpSinceLastLevel")]);
        var current = shooting[0]["state"]?["jobs"]?[Shooter];
        if (((string?)current?["def"] != "ArcheryShootArrows") || ((string?)current["targets"]?[1] != ReadValue(shooting[0], Shooter, "Position")))
        {
            throw new CaseFailure($"The shooter is not practising archery at its stand cell after {ArcheryTicks} ticks: {shooting[0].ToJsonString()}");
        }

        return new JsonObject { ["ordered"] = Arr(ordered), ["running"] = Arr(running), ["shooting"] = Arr(shooting) };
    }

    // Drafts the shooter from the client, then orders the practice from the right-click menu at the target. The option
    // undrafts the pawn and gives it the job; Multiplayer syncs the ordered job.
    private async Task<JsonObject[]> OrderPracticeAsync(string target, string optionKey, string jobDef)
    {
        await PressLabel(client, Shooter, "CommandDraftLabel");
        await WaitPeersAsync(null, [(Shooter, Drafted)], r => ReadValue(r, Shooter, Drafted) == "True");
        await Select(client, Shooter);
        await RightClick(client, target, optionKey);
        var job = new JsonObject { ["jobs"] = new JsonArray(Shooter) };
        return await WaitPeersAsync(job, [(Shooter, Drafted)],
            r => ((string?)r["state"]?["jobs"]?[Shooter]?["def"] == jobDef) && (ReadValue(r, Shooter, Drafted) == "False"));
    }
}
