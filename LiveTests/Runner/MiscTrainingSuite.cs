using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Misc. Training: the shooting range's repair and auto-rearm buttons, and practice shooting ordered from the
/// right-click menu. Compat only seeds the archery target's random arrows; the buttons are not synced, so pressing one
/// on the client changes only the client's game.
/// </summary>
internal sealed class MiscTrainingSuite : CompatSuite
{
    // In-game ticks of practice before the shooter's Shooting skill is compared.
    private const int PracticeTicks = 500;

    private const string Range = "range";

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
            new("Client toggles the shooting range's repairing; the field and its home-area cell agree", ToggleRepairingAsync),
            new("Client turns off the shooting range's auto-rearm", ToggleAutoRearmAsync),
            new("Client orders a drafted colonist to practice shooting from the right-click menu", PracticeShootingAsync),
        ];
    }

    // The button sets an unsaved field and the home-area cell under the range.
    private async Task<JsonNode> ToggleRepairingAsync()
    {
        await Spawn((Range, "ShootingRangeTarget"));
        // Practice needs a free stand cell 6 or more cells in front of the range, in its line of sight.
        await ClearAroundAsync(Range, 12);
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
        await PressLabel(client, Range, "CommandAutoRearm");
        return Arr(await WaitThings(t => Value(t[Range], "autoRearm") == "False"));
    }

    // The option undrafts the pawn and gives it the practice job; Multiplayer syncs the ordered job.
    private async Task<JsonNode> PracticeShootingAsync()
    {
        await Name(Shooter, "armed");
        await PressLabel(client, Shooter, "CommandDraftLabel");
        await WaitPeersAsync(null, [(Shooter, Drafted)], r => ReadValue(r, Shooter, Drafted) == "True");
        await Select(client, Shooter);
        await RightClick(client, Range, "TrainingFacility_PracticeShooting");
        var job = new JsonObject { ["jobs"] = new JsonArray(Shooter) };
        var ordered = await WaitPeersAsync(job, [(Shooter, Drafted)],
            r => (string?)r["state"]?["jobs"]?[Shooter]?["def"] == "UseShootingRange_NonJoy" && ReadValue(r, Shooter, Drafted) == "False");
        var start = (int)ordered[0]["state"]!["tick"]!;
        var running = await RunUntil(i => (int)i["tick"]! >= (start + PracticeTicks));
        var skill = await WaitPeersAsync(null, [(Shooter, "skill:Shooting.levelInt"), (Shooter, "skill:Shooting.xpSinceLastLevel")]);
        return new JsonObject { ["ordered"] = Arr(ordered), ["running"] = Arr(running), ["skill"] = Arr(skill) };
    }
}
