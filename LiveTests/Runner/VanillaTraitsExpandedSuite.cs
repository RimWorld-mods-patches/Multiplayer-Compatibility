using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Vanilla Traits Expanded: traits that react to a player's orders, to enemies and to the colony's animals. The orders are
/// given with the game's own right-click menu. Mining rock that never breaks stands for work that lasts.
/// </summary>
internal class VanillaTraitsExpandedSuite : CompatSuite
{
    private const string ModId = "vanillaexpanded.vanillatraitsexpanded";

    private const string AbsentMinded = "VTE_AbsentMinded";

    // An hour, for which an order still counts for a rebel or a submissive colonist after it ended.
    private const int Hour = 2500;

    protected static readonly ModRequirement[] Mods =
    [
        VanillaExpandedFramework,
        new(ModId, "Vanilla Traits Expanded", "https://steamcommunity.com/sharedfiles/filedetails/?id=2296404655"),
        Compat,
    ];

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vanilla-traits-expanded",
        "Vanilla Traits Expanded's traits that react to orders, and its settings",
        Mods,
        (h, c, t) => new VanillaTraitsExpandedSuite(h, c, t));

    public VanillaTraitsExpandedSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VTE";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VTE01", "Client opens the menu of orders for a rebel and closes it; the colonist is unchanged on both peers", PreviewAsync),
            new("VTE02", "Client orders a rebel and a submissive colonist to work; the rebel gets slower and the other faster on both peers",
                OrderAsync),
            new("VTE03", "Client rejoins after such orders; an hour after they ended, both colonists work as before on both peers",
                () => WithOrdinaryPauseAsync(WearsOffAsync)),
            new("VTE04", "Both players order an absent-minded colonist each to man a mortar; the same one forgets it on both peers",
                ForgetsAsync),
            new("VTE05", "Client keeps moving absent-minded colonists from one mortar to another while the game runs; both peers stay alike",
                ReordersAsync),
            new("VTE06", "Client rejoins while absent-minded colonists follow orders; the same one forgets the order on both peers",
                () => WithOrdinaryPauseAsync(ForgetsAfterRejoinAsync)),
            new("VTE07", "Client drafts and orders a sleeping heavy sleeper, who sleeps on; another sleeper obeys, alike on both peers",
                SleeperAsync),
            new("VTE08", "Client drafts cowards beside an enemy; one flees, alike on both peers", CowardAsync),
            new("VTE09", "Client banishes an animal, before and after a rejoin; a menagerist's mood follows on both peers", AnimalsAsync),
            new("VTE10", "Client unticks traits in the mod's settings during the game; new colonists get the same traits on both peers",
                SettingsAsync) { NeedsWindow = true },
            new("VTE11", "Client rejoins while absent-minded colonists follow orders, and drafts them; both peers stay alike",
                () => WithOrdinaryPauseAsync(DraftAfterRejoinAsync)),
            new("VTE12", "Client rejoins and orders absent-minded colonists to equip weapons at their feet, as with Royalty and Biotech; both peers stay alike",
                () => WithOrdinaryPauseAsync(EquipAfterRejoinAsync)),
        ];
    }

    private async Task<JsonNode> PreviewAsync()
    {
        await LayOutAsync([Colonist("rebel", "VTE_Rebel", 0)], rocks: 1);
        await RunForAsync(60);
        var before = await PeersAsync();
        var menu = await MenuAsync(client, "rebel", "rock 1", choose: false);
        // At normal speed: at Ultrafast the game draws the menu only a few times in these ticks.
        await RunForAsync(180, "Normal");
        var open = await PeersAsync();
        var closed = await client.RequestAsync("close order menu", "order_menu_closed", [], ct);
        await RunForAsync(180);
        var after = await PeersAsync();
        return Check((bool)closed["was_open"]! && menu["options"]!.AsArray().Any(o => ((string)o!).StartsWith("Prioritize"))
                && JsonNode.DeepEquals(before, open) && JsonNode.DeepEquals(before, after) && Speed(after, "rebel") > 0,
            "The menu had no order or was gone, or the colonist changed", ("before", before), ("menu", menu), ("open", open), ("after", after));
    }

    private async Task<JsonNode> OrderAsync()
    {
        var before = await OrderBothAsync();
        var after = await PeersAsync();
        return Check(Obeys(after, "rebel", "rock 1") && Obeys(after, "submissive", "rock 2")
                && Slower(before, after, "rebel") && Slower(after, before, "submissive"),
            "The orders were not followed, or the work speeds are wrong", ("before", before), ("after", after));
    }

    private async Task<JsonNode> WearsOffAsync()
    {
        var before = await OrderBothAsync();
        foreach (var name in new[] { "rebel", "submissive" })
        {
            await DraftAsync(name);
        }

        await RunForAsync(60);
        var drafted = await PeersAsync();
        await WarmJoinAsync();
        var joined = await PeersAsync();
        await RunForAsync(Hour + 100, "Superfast");
        var after = await PeersAsync();
        return Check(Slower(before, drafted, "rebel") && Slower(drafted, before, "submissive") && JsonNode.DeepEquals(drafted, joined)
                && Slower(after, drafted, "rebel") && Slower(drafted, after, "submissive"),
            "The effect of the orders did not last through the rejoin, or did not wear off",
            ("before", before), ("drafted", drafted), ("joined", joined), ("after", after));
    }

    private async Task<JsonObject> OrderBothAsync()
    {
        await LayOutAsync([Colonist("rebel", "VTE_Rebel", -2), Colonist("submissive", "VTE_Submissive", 2)], rocks: 2);
        await RunForAsync(60);
        var before = await PeersAsync();
        await MenuAsync(client, "rebel", "rock 1", choose: true);
        await MenuAsync(client, "submissive", "rock 2", choose: true);
        await RunForAsync(60);
        return before;
    }

    // Each player's game would list the own order first, and the mod rolls for the colonists in the order of its list. That
    // takes an order like manning a mortar: one to do work is synchronized before the mod sees it in the player's game.
    private async Task<JsonNode> ForgetsAsync()
    {
        await LayOutAsync([Colonist("one", AbsentMinded, -2), Colonist("two", AbsentMinded, 2)], mortars: 4);
        await RunForAsync(60);
        await PeersAsync();
        await Task.WhenAll(MenuAsync(host, "one", "mortar 1", choose: true), MenuAsync(client, "two", "mortar 3", choose: true));
        await RunForAsync(30);
        return await ForgetAsync(await PeersAsync(), new() { ["one"] = "mortar 1", ["two"] = "mortar 3" });
    }

    private async Task<JsonNode> ForgetsAfterRejoinAsync()
    {
        var names = FourNames;
        await OrderToMineAsync();
        var before = await PeersAsync();
        await WarmJoinAsync();
        var joined = await PeersAsync();
        return JsonNode.DeepEquals(before, joined)
            ? await ForgetAsync(joined, names.Select((n, i) => (n, i)).ToDictionary(p => p.n, p => $"rock {p.i + 1}"))
            : Check(false, "The rejoin changed the colonists", ("before", before), ("joined", joined));
    }

    private static string[] FourNames => ["one", "two", "three", "four"];

    private async Task OrderToMineAsync()
    {
        var names = FourNames;
        await LayOutAsync(names.Select((n, i) => Colonist(n, AbsentMinded, (2 * i) - 3)).ToArray(), rocks: 4);
        for (var i = 0; i < names.Length; i++)
        {
            await MenuAsync(client, names[i], $"rock {i + 1}", choose: true);
        }

        await RunForAsync(30);
    }

    // The game reuses the objects of ended jobs. A client that has just joined has none in store, so its colonist's next job
    // is soon the very object the mod remembers as the order, and only that client then rolls for an order that ended.
    private async Task<JsonNode> DraftAfterRejoinAsync()
    {
        await OrderToMineAsync();
        await WarmJoinAsync();
        var joined = await PeersAsync();
        // One of them may have forgotten the order already.
        if (!FourNames.Any(n => (bool)Pawn(joined, n)["remembers_order"]!))
        {
            throw new CaseFailure("setup: the mod remembers none of the orders", joined);
        }

        foreach (var name in FourNames)
        {
            await DraftAsync(name);
        }

        return await OrdersEndAsync(p => (bool)p["drafted"]!);
    }

    // Such an order ends at once, before the mod remembers it. Without Royalty and Biotech the mod skips it by luck, so the
    // case stands in for a game with them.
    private async Task<JsonNode> EquipAfterRejoinAsync()
    {
        var names = FourNames;
        await LayOutAsync(names.Select((n, i) => Colonist(n, AbsentMinded, (2 * i) - 3)).ToArray(), weapons: 4);
        await RunForAsync(30);
        await WarmJoinAsync();
        await OrdersAsWithDlcAsync(true);
        JsonNode evidence;
        try
        {
            for (var i = 0; i < names.Length; i++)
            {
                await MenuAsync(client, names[i], $"weapon {i + 1}", choose: true);
            }

            evidence = await OrdersEndAsync(p => p["weapon"] is not null && (string?)p["job"] != "Equip");
        }
        catch (CaseFailure)
        {
            try
            {
                await OrdersAsWithDlcAsync(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // The game may be gone; the case's own failure is the one to report.
            }

            throw;
        }

        await OrdersAsWithDlcAsync(false);
        return evidence;
    }

    private async Task OrdersAsWithDlcAsync(bool on)
    {
        foreach (var peer in new[] { host, client })
        {
            await peer.RequestAsync("orders as with dlc", "orders_as_with_dlc", new JsonObject { ["on"] = on }, ct);
        }
    }

    // The orders of the four end while the game is paused. Then it runs past the mod's next rolls, once a second. The mod drops
    // an ended order at such a roll, unless the colonist's job is the same object by then. So what it remembered while paused
    // counts too, but after the run: a desync is the clearer failure.
    private async Task<JsonNode> OrdersEndAsync(Func<JsonNode, bool> ended)
    {
        // Each peer's own report: a difference between them shows why the game desyncs, but the desync is what counts.
        var reports = new JsonObject();
        foreach (var peer in new[] { host, client })
        {
            await Until(async () =>
            {
                var traits = (await peer.RequestAsync("state", "state", TraitsRequest(), ct))["traits"]!.DeepClone().AsObject();
                reports[peer.Role] = traits;
                return FourNames.All(n => ended(Pawn(traits, n)));
            }, 20, $"The orders did not end for the {peer.Role}");
        }

        try
        {
            await RunAndStopAsync("ticks", new JsonObject { ["count"] = 180 }, timeoutSeconds: 60);
            var after = await PeersAsync();
            return Check(FourNames.All(n => ended(Pawn(after, n)) && !(bool)Pawn(after, n)["remembers_order"]!
                    && reports.All(r => !(bool)Pawn(r.Value!.AsObject(), n)["remembers_order"]!)),
                "The mod still remembers an order that ended", ("ended", reports), ("after", after));
        }
        catch (CaseFailure e)
        {
            throw new CaseFailure(e.Message, new JsonObject { ["ended"] = reports.DeepClone(), ["failure"] = e.Evidence?.DeepClone() });
        }
    }

    // Runs until one of the colonists has forgotten the order. The mod rolls once a second for each, but not
    // in the two hours after a colonist forgot one, which may have been an earlier order.
    private async Task<JsonNode> ForgetAsync(JsonObject ordered, Dictionary<string, string> orders)
    {
        await RunAndStopAsync("order forgotten", PawnsRequest(orders.Keys, within: 60000), "Ultrafast", timeoutSeconds: 600);
        await RunForAsync(120);
        var after = await PeersAsync();
        return Check(orders.All(o => Obeys(ordered, o.Key, o.Value) || Dropped(ordered, o.Key) > 0)
                && orders.Keys.Any(n => Dropped(after, n) > 0 && !Forced(after, n)),
            "The orders were not followed, or none was forgotten", ("ordered", ordered), ("after", after));
    }

    // The mod rolls once a second for the orders in its list. A roll between the click and the order's arrival must find the
    // same list in both games. So the orders come while the game runs, and the pause after them waits for nothing.
    private async Task<JsonNode> ReordersAsync()
    {
        string[] names = ["one", "two"];
        await LayOutAsync([Colonist("one", AbsentMinded, -2), Colonist("two", AbsentMinded, 2)], mortars: 4);
        var orders = 0;
        var last = new Dictionary<string, string>();
        await host.InvokeAsync("resume", ct);
        try
        {
            for (var i = 0; i < 40; i++)
            {
                var pawn = i % 2;
                var mortar = $"mortar {(2 * pawn) + (i / 2 % 2) + 1}";
                if ((bool)(await MenuAsync(client, names[pawn], mortar, choose: true, optional: true))["chosen"]!)
                {
                    orders++;
                    last[names[pawn]] = mortar;
                }

                await Task.Delay(200, ct);
            }
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }

        if (orders < 20)
        {
            throw new CaseFailure($"setup: only {orders} orders could be given");
        }

        await RunForAsync(30);
        return await ForgetAsync(await PeersAsync(), last);
    }

    private async Task<JsonNode> SleeperAsync()
    {
        var pawns = new[] { Colonist("heavy", "VTE_HeavySleeper", -2), Colonist("light", "VTE_Brave", 2) };
        foreach (var pawn in pawns)
        {
            pawn["asleep"] = true;
        }

        await LayOutAsync(pawns, rocks: 2);
        await RunAndStopAsync("asleep", PawnsRequest(["heavy", "light"]));
        var asleep = await PeersAsync();
        await MenuAsync(client, "heavy", "rock 1", choose: true);
        await MenuAsync(client, "light", "rock 2", choose: true);
        await RunForAsync(60);
        var ordered = await PeersAsync();
        await DraftAsync("heavy");
        await DraftAsync("light");
        await RunForAsync(60);
        var drafted = await PeersAsync();
        return Check(Asleep(ordered, "heavy") && Obeys(ordered, "light", "rock 2") && Asleep(drafted, "heavy")
                && !(bool)Pawn(drafted, "heavy")["drafted"]! && (bool)Pawn(drafted, "light")["drafted"]!,
            "The heavy sleeper woke up, or the other one did not obey", ("asleep", asleep), ("ordered", ordered), ("drafted", drafted));
    }

    protected async Task<JsonNode> CowardAsync()
    {
        string[] names = ["one", "two", "three", "four"];
        await LayOutAsync(names.Select((n, i) => Colonist(n, "VTE_Coward", (2 * i) - 3)).ToArray(), enemy: true);
        // Read before the game runs: a coward may flee at any time after that.
        var before = await PeersAsync();
        foreach (var name in names)
        {
            await DraftAsync(name);
        }

        // At Superfast: a coward that stands still again can flee a second time soon.
        // A drafted coward stands still, runs away and stands still again, about 17 cells away on open ground; 35 is the limit.
        // One that leaves the map instead gives up after 1000 ticks, much further away, or is gone.
        await RunAndStopAsync("drafted pawn elsewhere", PawnsRequest(names, within: 40000), "Superfast", timeoutSeconds: 600);
        var after = await PeersAsync();
        return Check(names.All(n => Present(after, n) && (bool)Pawn(after, n)["drafted"]! && Moved(before, after, n) <= 35)
                && names.Any(n => Moved(before, after, n) > 0),
            "No coward fled, or one went further than a flight", ("before", before), ("after", after));
    }

    private async Task<JsonNode> AnimalsAsync()
    {
        // The colony may have pets of its own, which count too.
        await LayOutAsync([Colonist("menagerist", "VTE_Menagerist", 0)], animals: 4);
        await RunForAsync(400);
        var four = await PeersAsync();
        await BanishAsync("hare 1");
        await RunForAsync(400);
        var three = await PeersAsync();
        await WarmJoinAsync();
        await BanishAsync("hare 2");
        await RunForAsync(400);
        var two = await PeersAsync();
        return Check(AnimalsMood(four) >= 4 && AnimalsMood(three) == AnimalsMood(four) - 1 && AnimalsMood(two) == AnimalsMood(four) - 2, "The mood does not follow the animals",
            ("four", four), ("three", three), ("two", two));
    }

    private async Task<JsonNode> SettingsAsync()
    {
        string[] traits = ["VTE_Eccentric", "VTE_Clumsy", "VTE_Neat", "VTE_Coward"];
        await LayOutAsync([Colonist("rebel", "VTE_Rebel", 0)]);
        var before = await PeersAsync();
        // Without the cleanup, the client's next start would leave the traits out.
        return await WithCleanup(async () =>
        {
            await UseSettingsAsync(client, ModId, Ticks(traits, false));
            await host.RequestAsync("newcomers", "newcomers", new JsonObject { ["count"] = 12 }, ct);
            await RunForAsync(60);
            var after = await PeersAsync();
            return Check((int)after["trait_defs"]! == (int)before["trait_defs"]! && after["pawns"]!.AsObject().Count == 13,
                "The settings changed the traits of the running game", ("before", before), ("after", after));
        }, () => UseSettingsAsync(client, ModId, Ticks(traits, true)));
    }

    private static (string, JsonNode)[] Ticks(string[] traits, bool on)
    {
        return traits.Select(t => (t, (JsonNode)on)).ToArray();
    }

    private async Task LayOutAsync(JsonObject[] pawns, int rocks = 0, int mortars = 0, int weapons = 0, int animals = 0, bool enemy = false)
    {
        // The game stops logging after 10000 messages, and with it the events the cases read.
        foreach (var peer in new[] { host, client })
        {
            await peer.RequestAsync("renew log", "log_renewed", new JsonObject(), ct);
        }

        await host.InvokeAsync("pause", ct);
        var layout = new JsonObject
        {
            ["pawns"] = new JsonArray(pawns),
            ["rocks"] = new JsonArray(Enumerable.Range(1, rocks).Select(i => (JsonNode)new JsonObject
            {
                ["name"] = $"rock {i}", ["dx"] = 4, ["dz"] = (2 * i) - 5,
            }).ToArray()),
            ["mortars"] = new JsonArray(Enumerable.Range(0, mortars).Select(i => (JsonNode)new JsonObject
            {
                ["name"] = $"mortar {i + 1}", ["dx"] = 2 + (3 * (i % 2)), ["dz"] = (5 * (i / 2)) - 3,
            }).ToArray()),
            // At the feet of four colonists.
            ["weapons"] = new JsonArray(Enumerable.Range(0, weapons).Select(i => (JsonNode)new JsonObject
            {
                ["name"] = $"weapon {i + 1}", ["dx"] = -1, ["dz"] = (2 * i) - 3,
            }).ToArray()),
            ["animals"] = animals,
            ["enemy"] = enemy,
        };
        await host.RequestAsync("trait layout", "trait_layout", layout, ct);
        await PeersAsync();
    }

    private static JsonObject Colonist(string name, string trait, int dz)
    {
        return new JsonObject { ["name"] = name, ["trait"] = trait, ["dx"] = -1, ["dz"] = dz };
    }

    private async Task<JsonNode> MenuAsync(Peer peer, string pawn, string on, bool choose, bool optional = false)
    {
        var request = new JsonObject { ["pawn"] = pawn, ["on"] = on, ["choose"] = choose, ["optional"] = optional };
        return (await peer.RequestAsync("order menu", "order_menu", request, ct)).DeepClone();
    }

    private Task DraftAsync(string pawn)
    {
        return client.RequestAsync("draft", "draft", new JsonObject { ["pawn"] = pawn, ["drafted"] = true }, ct);
    }

    private Task BanishAsync(string animal)
    {
        return client.RequestAsync("banish", "banish", new JsonObject { ["pawn"] = animal }, ct);
    }

    private async Task<JsonObject> PeersAsync(Func<JsonObject, bool>? condition = null)
    {
        var pair = await WaitPeersAsync(TraitsRequest(), [], condition == null ? null : r => condition(Traits(r)));
        return Traits(pair[0]);
    }

    private Task RunForAsync(int ticks, string? speed = null)
    {
        return RunAndStopAsync("ticks", new JsonObject { ["count"] = ticks }, speed);
    }

    private static JsonObject PawnsRequest(IEnumerable<string> names, int within = 10000)
    {
        return new JsonObject { ["pawns"] = new JsonArray(names.Select(n => (JsonNode)n).ToArray()), ["within"] = within };
    }

    private static JsonObject TraitsRequest() => new() { ["traits"] = true };

    private static JsonObject Traits(JsonObject report) => report["state"]!["traits"]!.DeepClone().AsObject();

    // Whether the pawn is on a map.
    private static bool Present(JsonObject traits, string name) => traits["pawns"]![name] is not null;

    private static JsonNode Pawn(JsonObject traits, string name) => traits["pawns"]![name]!;

    private static double Speed(JsonObject traits, string name) => (double)Pawn(traits, name)["work_speed"]!;

    // The mod's slow work is 60% of the normal speed.
    private static bool Slower(JsonObject normal, JsonObject slow, string name) =>
        Speed(slow, name) > 0 && Math.Abs((Speed(slow, name) / Speed(normal, name)) - 0.6) < 0.01;

    private static bool Forced(JsonObject traits, string name) => (bool)Pawn(traits, name)["forced"]!;

    private static bool Obeys(JsonObject traits, string name, string target) =>
        Forced(traits, name) && (string?)Pawn(traits, name)["job"] is "Mine" or "ManTurret" && (string?)Pawn(traits, name)["target"] == target;

    private static int Dropped(JsonObject traits, string name) => (int)Pawn(traits, name)["dropped_order_at"]!;

    private static bool Asleep(JsonObject traits, string name) => (bool)Pawn(traits, name)["asleep"]!;

    private static string Cell(JsonObject traits, string name) => (string)Pawn(traits, name)["cell"]!;

    // How many cells the pawn is away from where it was, along the longer axis.
    private static int Moved(JsonObject before, JsonObject after, string name) =>
        Coordinates(before, name).Zip(Coordinates(after, name), (a, b) => Math.Abs(a - b)).Max();

    private static int[] Coordinates(JsonObject traits, string name) =>
        Cell(traits, name).Trim('(', ')').Split(',').Select(int.Parse).ToArray();

    private static double AnimalsMood(JsonObject traits) => (double)Pawn(traits, "menagerist")["animals_mood"]!;

    private static JsonNode Check(bool passed, string failure, params (string Name, JsonNode Value)[] evidence)
    {
        var details = new JsonObject();
        foreach (var (name, value) in evidence)
        {
            details[name] = value.DeepClone();
        }

        return passed ? details : throw new CaseFailure(failure, details);
    }
}
