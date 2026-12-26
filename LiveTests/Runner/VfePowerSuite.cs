using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-321: nice to have with the next update of this suite: wait and pause in one request
// (RunUntilStoppedAsync). Don't run the suite only for this.
/// <summary>
/// Vanilla Furniture Expanded - Power. Its violence generator takes fuel from fresh human corpses nearby and has an
/// on/off button, which compat syncs. The mod's settings, which each player has their own of, decide in the tick how
/// much fuel a corpse gives and how much power its generators make; compat makes them part of the game. The client alone acts in every case, and the host only lays it out.
/// </summary>
internal sealed class VfePowerSuite : CompatSuite
{
    private const string ModId = "vanillaexpanded.vfepower";

    private const string Violence = "VPE_ArchotechViolenceGenerator";

    private const double ViolenceOutput = 5000;

    // The generator looks for a corpse this often while it is on.
    private const int Search = 300;

    // The mod's settings window has only unlabelled sliders, in this order.
    private const string SolarSlider = "slider 3";

    private const string FuelSlider = "slider 4";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vfe-power",
        "Vanilla Furniture Expanded - Power's violence generator and settings",
        [
            VanillaExpandedFramework,
            new(ModId, "Vanilla Furniture Expanded - Power", "https://steamcommunity.com/sharedfiles/filedetails/?id=2062943477"),
            Compat,
        ],
        (h, c, t) => new VfePowerSuite(h, c, t));

    public VfePowerSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VFEPOW";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VFEPOW01", "A violence generator takes a fresh corpse and makes power, alike on both peers",
                async () => await ChargeAsync(fuel: 4)),
            new("VFEPOW02", "Client switches the generator off; it makes no power and takes no corpse on both peers", SwitchOffAsync),
            new("VFEPOW03", "Client switches it on again; it makes power and takes the next corpse on both peers", SwitchOnAsync),
            new("VFEPOW04", "Client rejoins with the generator off; it stays off with its fuel, and the client can switch it on",
                RejoinAsync),
            new("VFEPOW05", "Client changes in the mod's settings how much fuel a corpse gives; both peers' generators get that",
                FuelSettingAsync) { NeedsWindow = true },
            new("VFEPOW06", "Client changes the solar output in the mod's settings; both peers' generators make that much",
                SolarSettingAsync) { NeedsWindow = true },
        ];
    }

    // A new generator without fuel and one corpse, run until it takes the corpse.
    private async Task<JsonObject> ChargeAsync(double fuel)
    {
        await LayOutAsync(Violence);
        // Like any power plant, a new one shows its full output until its first tick.
        await RunForAsync((await WaitPeersAsync(GeneratorRequest(), []))[0], 30);
        await CorpseAsync("first corpse", 0);
        var before = await WaitPeersAsync(GeneratorRequest(), [],
            r => Output(r) == 0 && Fuel(r) == 0 && !Off(r) && Rot(r, "first corpse") == "Fresh");
        var start = Tick(before[0]);
        await RunAsync(s => (double)s["generator"]!["fuel"]! > 0 || (int)s["tick"]! > start + (3 * Search));
        var after = await WaitPeersAsync(GeneratorRequest(), []);
        var evidence = new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
        // It burns 24 in a day from the moment it has any.
        return Fuel(after[0]) <= fuel && Fuel(after[0]) > fuel - 0.3 && Output(after[0]) == ViolenceOutput && Rot(after[0], "first corpse") != "Fresh"
            ? evidence
            : throw new CaseFailure($"With a corpse worth {fuel}, both generators have {Fuel(after[0])} fuel and make "
                + $"{Output(after[0])} W, and the corpse is {Rot(after[0], "first corpse")}", evidence);
    }

    private async Task<JsonNode> SwitchOffAsync()
    {
        var charged = await ChargeAsync(fuel: 4);
        await PressAsync(off: true);
        await CorpseAsync("second corpse", 2);
        var pressed = await WaitPeersAsync(GeneratorRequest(), []);
        await RunForAsync(pressed[0], 2 * Search);
        var after = await WaitPeersAsync(GeneratorRequest(), []);
        var evidence = new JsonObject { ["charged"] = charged, ["pressed"] = Arr(pressed), ["after"] = Arr(after) };
        return Off(after[0]) && Output(after[0]) == 0 && Fuel(after[0]) == Fuel(pressed[0]) && Rot(after[0], "second corpse") == "Fresh"
            ? evidence
            : throw new CaseFailure("The generator that is off still runs on both peers: " + State(after[0]).ToJsonString(), evidence);
    }

    private async Task<JsonNode> SwitchOnAsync()
    {
        var charged = await ChargeAsync(fuel: 4);
        await PressAsync(off: true);
        await CorpseAsync("second corpse", 2);
        await RunForAsync((await WaitPeersAsync(GeneratorRequest(), []))[0], Search / 5);
        var off = await WaitPeersAsync(GeneratorRequest(), [], r => Output(r) == 0 && Rot(r, "second corpse") == "Fresh");
        await PressAsync(off: false);
        await RunForAsync(off[0], (2 * Search) + (Search / 5));
        var after = await WaitPeersAsync(GeneratorRequest(), []);
        var evidence = new JsonObject { ["charged"] = charged, ["off"] = Arr(off), ["after"] = Arr(after) };
        return !Off(after[0]) && Output(after[0]) == ViolenceOutput && Fuel(after[0]) > Fuel(off[0]) + 3 && Rot(after[0], "second corpse") != "Fresh"
            ? evidence
            : throw new CaseFailure("The generator that is on again does not run on both peers: " + State(after[0]).ToJsonString(), evidence);
    }

    private async Task<JsonNode> RejoinAsync()
    {
        var charged = await ChargeAsync(fuel: 4);
        await PressAsync(off: true);
        await RunForAsync((await WaitPeersAsync(GeneratorRequest(), []))[0], Search / 5);
        var off = await WaitPeersAsync(GeneratorRequest(), [], r => Output(r) == 0);
        var join = await WarmJoinAsync();
        var joined = await WaitPeersAsync(GeneratorRequest(), []);
        var evidence = new JsonObject { ["charged"] = charged, ["off"] = Arr(off), ["join"] = join, ["joined"] = Arr(joined) };
        if (!Off(joined[0]) || Fuel(joined[0]) != Fuel(off[0]))
        {
            throw new CaseFailure("The rejoin changed the generator: " + State(joined[0]).ToJsonString(), evidence);
        }

        await PressAsync(off: false);
        await RunForAsync(joined[0], Search / 5);
        evidence["after"] = Arr(await WaitPeersAsync(GeneratorRequest(), [], r => Output(r) == ViolenceOutput && Fuel(r) < Fuel(off[0])));
        return evidence;
    }

    private async Task<JsonNode> FuelSettingAsync()
    {
        var used = await UseSettingsAsync(client, ModId, [(FuelSlider, 10)]);
        // The generator gets twice the setting.
        return new JsonObject { ["settings"] = used, ["charged"] = await ChargeAsync(fuel: 20) };
    }

    private async Task<JsonNode> SolarSettingAsync()
    {
        await LayOutAsync("VFE_AdvancedSolarGenerator", hour: 12);
        await RunForAsync((await WaitPeersAsync(GeneratorRequest(), []))[0], 60);
        var before = await WaitPeersAsync(GeneratorRequest(), [], r => Output(r) > 0);
        var used = await UseSettingsAsync(client, ModId, [(SolarSlider, 3)]);
        await RunForAsync(before[0], 120);
        var after = await WaitPeersAsync(GeneratorRequest(), []);
        var evidence = new JsonObject { ["before"] = Arr(before), ["settings"] = used, ["after"] = Arr(after) };
        // The sun moves a little in the meantime.
        var times = Output(after[0]) / Output(before[0]);
        return times is > 2.8 and < 3.2
            ? evidence
            : throw new CaseFailure($"The client asked for three times the solar output, and both peers make {times:0.00} times as much", evidence);
    }

    private async Task LayOutAsync(string def, int hour = -1)
    {
        await host.InvokeAsync("pause", ct);
        var request = new JsonObject { ["def"] = def, ["hour"] = hour };
        await host.RequestAsync("generator layout", "generator_layout", request, ct);
        await WaitInspect(i => Spawned(i, "generator"));
    }

    private async Task CorpseAsync(string name, int dz)
    {
        await host.RequestAsync("place corpse", "corpse_placed", new JsonObject { ["name"] = name, ["dz"] = dz }, ct);
        await WaitPeersAsync(GeneratorRequest(), [], r => Rot(r, name) == "Fresh");
    }

    // The button is lit while the generator is off.
    private async Task PressAsync(bool off)
    {
        await PressLabel(client, "generator", "VPE_ToggleViolenceGenerator");
        await WaitPeersAsync(GeneratorRequest(), [], r => Off(r) == off);
    }

    private Task RunForAsync(JsonObject since, int ticks)
    {
        var start = Tick(since);
        return RunAsync(s => (int)s["tick"]! >= start + ticks);
    }

    // Multiplayer stops a desynced game, so the wait then ends by its timeout; the failure names the desync instead.
    private async Task RunAsync(Func<JsonObject, bool> condition)
    {
        try
        {
            await RunUntilStateAsync(GeneratorRequest(), condition, timeoutSeconds: 60);
        }
        catch (CaseFailure)
        {
            await WaitPair();
            throw;
        }
    }

    private static JsonObject GeneratorRequest() => new() { ["generator"] = true };

    private static JsonNode State(JsonObject report) => report["state"]!["generator"]!;

    private static int Tick(JsonObject report) => (int)report["state"]!["tick"]!;

    private static bool Off(JsonObject report) => (bool)State(report)["off"]!;

    private static double Fuel(JsonObject report) => (double)State(report)["fuel"]!;

    private static double Output(JsonObject report) => (double)State(report)["output"]!;

    private static string? Rot(JsonObject report, string corpse) => (string?)State(report)["corpses"]?[corpse];
}
