using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LiveTests.Runner;

/// <summary>
/// Vanilla Factions Expanded - Settlers: the protection fee and its answers, turning in a wanted criminal, five finger
/// fillet, the mod's settings, and the bounty quest with its hideout. The client gives the answers, presses the buttons and
/// changes the settings. What the storyteller or the game decides by itself is a command of the test.
/// </summary>
internal sealed class VfeSettlersSuite : CompatSuite
{
    private const string ModId = "oskarpotocki.vanillafactionsexpanded.settlersmodule";

    private const string Pay = "ProtectionFeeAgree", Refuse = "ProtectionFeeDisagree", Ok = "OK";

    private const string Caravan = "caravan", Site = "hideout";

    // One stack, which is all the mod takes a fee from when the first stack is smaller than it.
    private const int Silver = 500;

    // The bounty a criminal of a case has. The mod pays ten times that for a corpse, and twice as much again alive.
    private const int Reward = 30;

    private const int DeadPay = Reward * 10, AlivePay = Reward * 20;

    // Raiders who come by drop pod take a moment to land.
    private const int RaidTicks = 5_000;

    // Each of the players is checked for a cut every 1,000 ticks, with a chance of 19%. That makes 60 checks at least, so
    // no cut at all comes once in 300,000 runs.
    private const int Players = 20, PlayTicks = 3_600;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vfe-settlers",
        "Vanilla Factions Expanded - Settlers",
        [
            VanillaExpandedFramework,
            new(ModId, "Vanilla Factions Expanded - Settlers", "https://steamcommunity.com/sharedfiles/filedetails/?id=2052918119"),
            Compat,
        ],
        (h, c, t) => new VfeSettlersSuite(h, c, t));

    public VfeSettlersSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VFESET";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VFESET01", "Client pays the protection fee; both games lose that much silver once, and no raid is planned", PayAsync),
            new("VFESET02", "Client refuses to pay; no silver is taken, and the same raid comes in both games", RefuseAsync),
            new("VFESET03", "The colony has too little silver; nobody can choose to pay, and the client can refuse", TooLittleAsync),
            new("VFESET04", "Both players pay at the same time; the fee is taken once", BothPayAsync),
            new("VFESET05", "Client rejoins while the thugs wait for an answer, then pays; both games lose the fee",
                () => WithOrdinaryPauseAsync(RejoinAndPayAsync)),
            new("VFESET06", "Client rejoins while the thugs wait for an answer, then refuses; the same raid comes in both games",
                () => WithOrdinaryPauseAsync(RejoinAndRefuseAsync)),
            new("VFESET07", "Client closes a letter they were reading when the thugs called; that answers nothing for the colony", LetterAsync),
            new("VFESET08", "Client turns in a living criminal; both games pay the bounty and the criminal is gone", () => TurnInAsync(dead: false)),
            new("VFESET09", "Client turns in a criminal's corpse; both games pay half of that and the corpse is gone", () => TurnInAsync(dead: true)),
            new("VFESET10", "Both players turn the criminal in at the same time; the bounty is paid once", () => AttributedAsync(() => BothTurnInAsync(dead: false))),
            new("VFESET15", "Both players turn the criminal's corpse in at the same time; the bounty is paid once", () => AttributedAsync(() => BothTurnInAsync(dead: true))),
            new("VFESET11", "Colonists play five finger fillet; the same ones cut themselves in both games", FilletAsync),
            new("VFESET12", "Client sends a caravan into a wanted criminal's hideout; both games have the same people there", HideoutAsync),
            new("VFESET13", "Client sets the bounties' range in the mod's settings; the next bounty is within it in both games", RewardSettingAsync) { NeedsWindow = true },
            new("VFESET14", "Client forbids muffalos the chemshine in the mod's settings, then allows it; both games' muffalo obeys", MuffaloSettingAsync) { NeedsWindow = true },
        ];
    }

    private async Task<JsonNode> PayAsync()
    {
        var (fee, asked) = await DemandAsync();
        await PickInDialog(client, Pay);
        return Evidence(("asked", asked), ("paid", await PaidAsync(fee)));
    }

    private async Task<JsonNode> RefuseAsync()
    {
        var (_, asked) = await DemandAsync();
        await PickInDialog(client, Refuse);
        return Evidence(("asked", asked), ("raid", await RaidAsync(asked)));
    }

    private async Task<JsonNode> TooLittleAsync()
    {
        const int little = 10;
        var (_, asked) = await DemandAsync(little);
        foreach (var dialog in new[] { asked["host"]!, asked["client"]! })
        {
            if ((bool?)Option(dialog, Pay)!["disabled"] != true || (bool?)Option(dialog, Refuse)!["disabled"] != false)
            {
                throw new CaseFailure($"With {little} silver a player can choose something else than to refuse", asked);
            }
        }

        await PickInDialog(client, Refuse);
        await CloseAsync();
        var after = await StateAsync("fee", f => (int)f["dialogs"]! == 0 && f["queued"]!.AsArray().Count == 1);
        return Check((int)after["silver"]! == little, "Refusing took silver", ("asked", asked), ("after", after));
    }

    private async Task<JsonNode> BothPayAsync()
    {
        var (fee, asked) = await DemandAsync();
        var waited = await AtOnceAsync(p => PickInDialog(p, Pay));
        return Evidence(("asked", asked), ("waited", waited), ("paid", await PaidAsync(fee)));
    }

    private async Task<JsonNode> RejoinAndPayAsync()
    {
        var (fee, asked) = await DemandAsync();
        var join = await WarmJoinAsync();
        var again = await AskedAgainAsync(asked);
        await PickInDialog(client, Pay);
        return Evidence(("asked", asked), ("join", join), ("again", again), ("paid", await PaidAsync(fee)));
    }

    private async Task<JsonNode> RejoinAndRefuseAsync()
    {
        var (_, asked) = await DemandAsync();
        var join = await WarmJoinAsync();
        var again = await AskedAgainAsync(asked);
        await PickInDialog(client, Refuse);
        return Evidence(("asked", asked), ("join", join), ("again", again), ("raid", await RaidAsync(asked)));
    }

    // The thugs' dialog opens over the letter. What the client does with their letter is theirs alone.
    private async Task<JsonNode> LetterAsync()
    {
        await LayOutFeeAsync(Silver);
        await host.RequestAsync("send letter", "letter_sent", [], ct);
        await WaitPair(p => p.All(s => s["letters"]!.AsArray().Count > 0));
        await client.RequestAsync("open letter", "letter_opened", [], ct);
        await FireAsync();
        var asked = await AskedAsync();
        await client.RequestAsync("close letter", "letter_closed", [], ct);
        await RunAsync(60);
        var closed = await StateAsync("fee");
        if ((int)closed["silver"]! != Silver || (int)closed["dialogs"]! != 1)
        {
            throw new CaseFailure("Closing the letter answered the thugs", Evidence(("asked", asked), ("closed", closed)));
        }

        var open = await OpenDialogs(client);
        if (open.Count != 1)
        {
            throw new CaseFailure("The client's letter did not close: " + open.ToJsonString(), Evidence(("asked", asked), ("closed", closed)));
        }

        var still = await AskedAsync();
        await PickInDialog(client, Pay);
        return Evidence(("asked", asked), ("closed", closed), ("still", still), ("paid", await PaidAsync(Fee(asked))));
    }

    private async Task<JsonNode> TurnInAsync(bool dead)
    {
        var before = await LayOutWantedAsync(new JsonObject { ["reward"] = Reward, ["dead"] = dead }, t => (bool)t["criminal_with_caravan"]!);
        await PressTurnInAsync(client);
        return await TurnedInAsync(before, dead ? DeadPay : AlivePay);
    }

    private async Task<JsonNode> BothTurnInAsync(bool dead)
    {
        var before = await LayOutWantedAsync(new JsonObject { ["reward"] = Reward, ["dead"] = dead }, t => (bool)t["criminal_with_caravan"]!);
        var waited = await AtOnceAsync(PressTurnInAsync);
        return Evidence(("waited", waited), ("turned_in", await TurnedInAsync(before, dead ? DeadPay : AlivePay)));
    }

    // The two games draw other random numbers from Unity, as two computers do; the mod asks Unity for the risk.
    private async Task<JsonNode> FilletAsync()
    {
        await StartAsync();
        await host.RequestAsync("fillet layout", "fillet_layout", new JsonObject { ["players"] = Players }, ct);
        var before = await StateAsync("fillet", f => f.AsObject().Count == Players);
        await host.RequestAsync("seed unity", "unity_seeded", new JsonObject { ["seed"] = 1 }, ct);
        await client.RequestAsync("seed unity", "unity_seeded", new JsonObject { ["seed"] = 2 }, ct);
        await RunAsync(PlayTicks);
        var after = await StateAsync("fillet");
        var played = after.AsObject().Count(p => (double)p.Value!["melee"]! > (double)before[p.Key]!["melee"]!);
        var cut = after.AsObject().Count(p => p.Value!["cuts"]!.AsArray().Count > 0);
        return Check(played == Players && cut > 0, $"{played} of {Players} colonists played, and {cut} cut themselves",
            ("before", before), ("after", after));
    }

    // 20 to 200 without a change, so no other bounty is this small.
    private async Task<JsonNode> RewardSettingAsync()
    {
        const int least = 10;
        await StartAsync();
        await UseSettingsAsync(client, ModId, [("slider 1", least), ("slider 2", least)]);
        await WaitPair();
        await host.RequestAsync("make bounty", "bounty_made", [], ct);
        var bounty = await StateAsync("bounties", b => b["sites"]!.AsArray().Count == 1);
        var reward = (int?)bounty["sites"]![0]!["reward"];
        return Check(reward == 2 * least, $"The bounty is {reward}, not {2 * least}", ("bounty", bounty));
    }

    private async Task<JsonNode> MuffaloSettingAsync()
    {
        const string setting = "Should muffalo go for your chemshine";
        await StartAsync();
        await UseSettingsAsync(client, ModId, [(setting, false)]);
        await host.RequestAsync("muffalo layout", "muffalo_layout", [], ct);
        await BothHaveAsync();
        var before = await StateAsync("muffalo");
        // It looks for chemshine every 250 ticks.
        await RunAsync(1_500);
        var off = await StateAsync("muffalo");
        if ((int)off["chemshine"]! != (int)before["chemshine"]!)
        {
            throw new CaseFailure("The muffalo drank chemshine in both games, which the client had forbidden", Evidence(("before", before), ("off", off)));
        }

        await UseSettingsAsync(client, ModId, [(setting, true)]);
        await WaitPair();
        await RunAndStopAsync("chemshine drunk", new JsonObject { ["within"] = 5_000 });
        var on = await StateAsync("muffalo", m => (int)m["chemshine"]! < (int)before["chemshine"]!);
        return Evidence(("before", before), ("off", off), ("on", on));
    }

    private async Task<JsonNode> HideoutAsync()
    {
        await StartAsync();
        await host.RequestAsync("make bounty", "bounty_made", [], ct);
        var bounty = await StateAsync("bounties", b => b["sites"]!.AsArray().Count == 1);
        await host.RequestAsync("wanted layout", "wanted_layout", new JsonObject { ["at_site"] = true }, ct);
        // The client looks the site up in its own game.
        await BothHaveAsync();
        await client.RequestAsync("name world object", "world_object_named", new JsonObject { ["name"] = Site, ["def"] = "Site" }, ct);
        await WaitPair();
        var sent = await SendCaravan(client, Caravan, Site, "AttackSettlement");
        await WaitCaravanSentAsync(sent);
        await RunUntilArrivedAsync(sent);
        var hideout = await StateAsync("hideout", h => h["wanted"]!.AsArray().Count == 1 && h["people"]!.AsArray().Count > 2);
        if (!(bool)hideout["pointed_out"]!)
        {
            // A bug of the mod, alike in both games and in single player: the criminal is also a free pawn of the world, and
            // now and then the game makes him one of the hideout's guards. The mod's own step then finds nobody to place.
            ExpectError("Error in GenStep.*ArgumentOutOfRange");
        }

        return Evidence(("bounty", bounty), ("hideout", hideout));
    }

    // Paused, with both players at the colony: a caravan's buttons take a player to the world.
    private async Task StartAsync()
    {
        await host.InvokeAsync("pause", ct);
        foreach (var peer in Peers)
        {
            await peer.RequestAsync("view", "view_requested", [], ct);
        }

        await WaitPair(p => p.All(v => (string?)v["view"] == "map"));
    }

    private async Task LayOutFeeAsync(int silver)
    {
        await StartAsync();
        await host.RequestAsync("fee layout", "fee_layout", new JsonObject { ["silver"] = silver }, ct);
        await StateAsync("fee", f => (int)f["silver"]! == silver && (int)f["dialogs"]! == 0);
    }

    private async Task FireAsync()
    {
        var fired = await FireIncident(host, "ProtectionFee");
        if ((bool?)fired["fired"] != true)
        {
            throw new CaseFailure("The thugs did not call: " + fired.ToJsonString());
        }
    }

    // The thugs call, and both players see the same question. The fee is the one they read.
    private async Task<(int Fee, JsonObject Asked)> DemandAsync(int silver = Silver)
    {
        await LayOutFeeAsync(silver);
        await FireAsync();
        var asked = await AskedAsync();
        return (Fee(asked), asked);
    }

    // The thugs' question as each player has it, topmost.
    private async Task<JsonObject> AskedAsync()
    {
        JsonNode? onHost = null, onClient = null;
        await Until(async () =>
        {
            onHost = (await OpenDialogs(host)).FirstOrDefault()?.DeepClone();
            onClient = (await OpenDialogs(client)).FirstOrDefault()?.DeepClone();
            return onHost != null && JsonNode.DeepEquals(onHost, onClient) && Option(onHost, Pay) != null && Option(onHost, Refuse) != null;
        }, 20, "The players do not see the same question from the thugs");
        return new JsonObject { ["host"] = onHost, ["client"] = onClient };
    }

    // The question after a join: the same fee, from the same faction.
    private async Task<JsonObject> AskedAgainAsync(JsonObject before)
    {
        var again = await AskedAsync();
        return JsonNode.DeepEquals(before, again)
            ? again
            : throw new CaseFailure("The thugs ask something else after the join", Evidence(("before", before), ("again", again)));
    }

    // The runner's games are in English. The text also names a faction, so not every number in it is the fee.
    private static int Fee(JsonObject asked)
    {
        var text = (string)asked["client"]!["text"]!;
        return Regex.Match(text, @"fee of (\d+) silver") is { Success: true } fee
            ? int.Parse(fee.Groups[1].Value)
            : throw new CaseFailure("The thugs name no fee: " + text);
    }

    private static JsonNode? Option(JsonNode dialog, string key)
    {
        return dialog["options"]!.AsArray().FirstOrDefault(o => o!["keys"]!.AsArray().Any(k => (string?)k == key));
    }

    // Reads the thugs' answer away, and nothing else waits.
    private async Task CloseAsync()
    {
        await Until(async () => (await OpenDialogs(client)).FirstOrDefault() is { } dialog && Option(dialog, Pay) == null, 20,
            "The client's answer changed nothing in the dialog");
        await PickInDialog(client, Ok);
        await Until(async () => (await OpenDialogs(host)).Count == 0 && (await OpenDialogs(client)).Count == 0, 20,
            "The thugs' dialog did not close for both players");
    }

    private async Task<JsonNode> PaidAsync(int fee)
    {
        await CloseAsync();
        await RunAsync(60);
        var after = await StateAsync("fee");
        return Check((int)after["silver"]! == Silver - fee && (int)after["dialogs"]! == 0 && after["queued"]!.AsArray().Count == 0,
            $"The fee was {fee} of {Silver} silver, once", ("after", after));
    }

    // The mod plans one raid, 5,000 to 30,000 ticks ahead, by the faction that asked. The test only decides when it comes.
    private async Task<JsonNode> RaidAsync(JsonObject asked)
    {
        await CloseAsync();
        var planned = await StateAsync("fee", f => (int)f["dialogs"]! == 0 && f["queued"]!.AsArray().Count == 1);
        var faction = (string?)planned["queued"]![0]!["faction"];
        if ((string?)planned["queued"]![0]!["incident"] != "RaidEnemy" || faction == null || !((string)asked["client"]!["text"]!).Contains(faction))
        {
            throw new CaseFailure("The thugs who asked do not plan a raid", Evidence(("asked", asked), ("planned", planned)));
        }

        // The storyteller of a suite's game stands still, so the test has it fire the planned raid.
        await host.RequestAsync("bring raid", "raid_brought", [], ct);
        await RunAndStopAsync("raid arrived", new JsonObject { ["within"] = RaidTicks }, "Ultrafast");
        var arrived = await StateAsync("fee", f => f["raiders"]!.AsArray().Count > 0 && f["raid_letters"]!.AsArray().Count == 1);
        return Check((int)planned["silver"]! == Silver, "Refusing took silver", ("planned", planned), ("arrived", arrived));
    }

    private async Task<JsonNode> LayOutWantedAsync(JsonObject layout, Func<JsonNode, bool> condition)
    {
        await StartAsync();
        await host.RequestAsync("wanted layout", "wanted_layout", layout, ct);
        await BothHaveAsync();
        return await StateAsync("turn_in", condition);
    }

    private Task PressTurnInAsync(Peer peer)
    {
        return peer.RequestAsync("turn in", "turn_in_pressed", [], ct);
    }

    private async Task<JsonNode> TurnedInAsync(JsonNode before, int pay)
    {
        await RunAsync(60);
        var after = await StateAsync("turn_in");
        return Check((int)after["silver"]! == pay && (bool)after["criminal_gone"]! && !(bool)after["criminal_with_caravan"]!
            && after["letters"]!.AsArray().Count == 1 && (int)after["goodwill"]! == (int)before["goodwill"]!,
            $"The bounty is {pay} silver, once, for the criminal", ("before", before), ("after", after));
    }

    // Both players act before either game has the other's command.
    private async Task<JsonNode> AtOnceAsync(Func<Peer, Task> act)
    {
        await host.EventAsync("hold commands", "commands_held", ct);
        await act(client);
        await act(host);
        JsonNode? waited = null;
        await Until(async () => (waited = (await host.EventAsync("held commands", "held_commands", ct))["waited"]?.DeepClone()) != null, 25,
            "The host's game did not go on");
        // The server decides whose command comes first.
        return waited is JsonArray order && order.Select(w => (string?)w).Order().SequenceEqual(["other", "own"])
            ? waited
            : throw new CaseFailure("The two players did not act at once: " + waited?.ToJsonString());
    }

    private Task RunAsync(int ticks)
    {
        return RunAndStopAsync("ticks", new JsonObject { ["count"] = ticks, ["within"] = ticks + 60 }, "Ultrafast");
    }

    // A state group of the test mod, once both peers agree on it and the condition holds.
    private async Task<JsonNode> StateAsync(string group, Func<JsonNode, bool>? condition = null)
    {
        var pair = await WaitPeersAsync(new JsonObject { [group] = true }, [], r => r["state"]![group] is { } s && (condition == null || condition(s)));
        return pair[0]["state"]![group]!.DeepClone();
    }

    private static JsonObject Evidence(params (string Name, JsonNode Value)[] parts)
    {
        return new JsonObject(parts.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)p.Value.DeepClone())));
    }

    private static JsonNode Check(bool passed, string failure, params (string Name, JsonNode Value)[] parts)
    {
        var evidence = Evidence(parts);
        return passed ? evidence : throw new CaseFailure(failure, evidence);
    }
}
