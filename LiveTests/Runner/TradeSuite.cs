using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// The mods that change what happens after a trade: Just Put It Over There, whose traders and visitors carry goods and
/// gifts to a storage; Social Experience from Trade, which teaches the negotiator; Better Traders, which changes what
/// traders bring; and Trade Ships Drop Spot, where a ship's goods land. The client trades, and both games must end up with
/// the same carriers, cells, experience and silver.
/// </summary>
internal sealed class TradeSuite : CompatSuite
{
    private const string BetterTraders = "jm.bettertraders";

    private const string DropSpotMod = "smashphil.dropspot";

    private const string DropSpot = "drop spot";

    private const string Beacon = "beacon";

    private const string CommsConsole = "console";

    // Two kinds, so that a trade has two stacks to carry or drop.
    private static readonly (string Def, int Count)[] Bought = [("Steel", 50), ("Cloth", 30)];

    private const int Silver = 500;

    // Time for a caravan's guard or a visitor to carry something across the map.
    private const int CarryTicks = 5000;

    private const int LandTicks = 2500;

    // Time for visitors to walk in to the colony.
    private const int VisitTicks = 15000;

    // Each wait takes a few seconds; a game whose time stands still should not take minutes to fail.
    private const int WaitSeconds = 90;

    // The visitors' walk is the exception: a slow computer needs more than those seconds for its ticks.
    private const int VisitSeconds = 600;

    // The game is paused when it is compared, so a difference stays.
    private const int CompareSeconds = 20;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "trade",
        "Trades with a caravan and a ship, and a visitor's gift, with the mods that change what follows them",
        [
            new(BetterTraders, "Better Traders", "https://steamcommunity.com/sharedfiles/filedetails/?id=2012774042", AnyGameVersion: true),
            new("mlie.justputitoverthere", "Just Put It Over There", "https://steamcommunity.com/sharedfiles/filedetails/?id=2856471776"),
            new("krelinos.socialexpfromtrade", "Social Experience from Trade", "https://steamcommunity.com/sharedfiles/filedetails/?id=3400608063"),
            new(DropSpotMod, "Trade Ships Drop Spot", "https://steamcommunity.com/sharedfiles/filedetails/?id=1969732297"),
            Compat,
        ],
        (h, c, t) => new TradeSuite(h, c, t));

    public TradeSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "TR";

    // The other three have no compat patch.
    protected override string[] CompatFor => [DropSpotMod];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("TR01", "Client buys from a trader caravan; carriers, haul jobs, final cells, Social XP and the trader's silver are equal",
                BuyFromCaravanAsync),
            new("TR02", "Client buys from an orbital trader; the goods land at the drop spot, on the same cells", BuyFromShipAsync),
            new("TR03", "Visitors give a gift; the same visitor hauls it to the same storage cell", ReceiveGiftAsync),
        ];
    }

    private async Task<JsonNode> BuyFromCaravanAsync()
    {
        const string trader = "caravan trader";
        const string negotiator = "caravan negotiator";
        await LayOutAsync(new JsonObject { ["store"] = BoughtDefs() });
        await Spawn(("table", "Table1x2c"));
        await PrepareTradeAsync(negotiator, "table");
        await BringTrader(client, trader, "Caravan_Outlander_BulkGoods", stock: Bought);
        await OpenTradeAsync(client, negotiator, trader);

        var state = TradeState(trader, negotiator, "Caravan_Outlander_BulkGoods");
        return await NamingDifferencesAsync(state, async () =>
        {
            var evidence = await BuyAsync(trader, negotiator, state);
            // The mod orders the haul within the deal, so it is there before the game goes on.
            RequireHaul(evidence["accepted"]![0]!, evidence);

            await RunUntilGoodsAsync("goods stored", BoughtDefs(), CarryTicks);
            evidence["stored"] = Arr(await WaitState(state, timeoutSeconds: CompareSeconds));
            RequireBought(evidence["stored"]![0]!, evidence);
            return evidence;
        });
    }

    private async Task<JsonNode> BuyFromShipAsync()
    {
        const string trader = "ship";
        const string negotiator = "ship negotiator";
        await LayOutAsync(new JsonObject { ["store"] = BoughtDefs(), ["drop_spot"] = "DropSpotTradeShip" });
        await SpawnPowered((CommsConsole, "CommsConsole"), (Beacon, "OrbitalTradeBeacon"));
        await PrepareTradeAsync(negotiator, Beacon);
        await RunAndStopAsync("powered", new JsonObject { ["thing"] = CommsConsole }, timeoutSeconds: WaitSeconds);
        await RunAndStopAsync("powered", new JsonObject { ["thing"] = Beacon }, timeoutSeconds: WaitSeconds);
        await BringTrader(client, trader, "Orbital_BulkGoods", stock: Bought);
        await OpenTradeAsync(client, negotiator, trader, CommsConsole);

        var state = TradeState(trader, negotiator, "Orbital_BulkGoods");
        return await NamingDifferencesAsync(state, async () =>
        {
            var evidence = await BuyAsync(trader, negotiator, state);
            await RunUntilGoodsAsync("goods landed", BoughtDefs(), LandTicks);
            var landed = await WaitState(state, timeoutSeconds: CompareSeconds);
            evidence["landed"] = Arr(landed);
            RequireBought(landed[0], evidence);
            await RequireAtDropSpotAsync(landed[0], evidence);
            return evidence;
        });
    }

    // Without the mod the goods land next to the beacon.
    private async Task RequireAtDropSpotAsync(JsonNode landed, JsonObject evidence)
    {
        var places = await WaitInspect(i => Spawned(i, DropSpot) && Spawned(i, Beacon));
        var (spot, beacon) = (PlaceOf(places[0], DropSpot), PlaceOf(places[0], Beacon));
        evidence["drop_spot"] = spot.ToString();
        evidence["beacon"] = beacon.ToString();
        foreach (var (name, stack) in Stacks(landed))
        {
            var place = ((int)stack["x"]!, (int)stack["z"]!);
            if (Distance(place, spot) >= Distance(place, beacon))
            {
                throw new CaseFailure($"{name} landed on {place} in both games, nearer to the beacon at {beacon} than to the drop spot at {spot}", evidence);
            }
        }
    }

    private async Task<JsonNode> ReceiveGiftAsync()
    {
        // Everything the colony had is gone, so whatever lies on the map after this is the gift.
        await LayOutAsync([]);
        // The game's own debug setting: visitors give a gift for certain, and leave as soon as they have arrived. This is
        // the last case, so a failure that leaves it on changes no other.
        await SetStaticAsync("Verse.DebugSettings", "instantVisitorsGift", "true");
        var visit = await FireIncident(client, "VisitorGroup");
        if ((bool?)visit["fired"] != true)
        {
            throw new CaseFailure("The game brought no visitors", visit.DeepClone());
        }

        var state = new JsonObject { ["goods"] = true };
        return await NamingDifferencesAsync(state, async () =>
        {
            await RunUntilGoodsAsync("goods there", null, VisitTicks, VisitSeconds);
            var given = await WaitState(state, timeoutSeconds: CompareSeconds);
            var evidence = new JsonObject { ["given"] = Arr(given) };
            RequireHaul(given[0], evidence);

            await RunUntilGoodsAsync("goods stored", null, CarryTicks);
            evidence["stored"] = Arr(await WaitState(state, timeoutSeconds: CompareSeconds));
            await SetStaticAsync("Verse.DebugSettings", "instantVisitorsGift", "false");
            return evidence;
        });
    }

    private async Task LayOutAsync(JsonObject layout)
    {
        await host.InvokeAsync("pause", ct);
        await CloseTradesAsync();
        await host.RequestAsync("trade layout", "trade_layout", layout, ct);
        await WaitState(new JsonObject { ["goods"] = true }, s => Stacks(s).Count == 0, CompareSeconds);
    }

    // A trade that a failed case left open would hold the map's time. A deal without counts closes it and moves nothing.
    private async Task CloseTradesAsync()
    {
        foreach (var trade in (await host.SnapshotAsync(ct))["trades"]!.AsArray())
        {
            var trader = (string)trade!["trader"]!;
            await SetTradeCountsAsync(host, trader, Bought.Select(b => (b.Def, 0)).ToArray());
            await AcceptTradeAsync(host, trader);
        }
    }

    // The colonist only does a warden's work, so it hauls nothing, and the silver lies where the colony can pay with it.
    private async Task PrepareTradeAsync(string negotiator, string near)
    {
        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = negotiator,
            ["work"] = new JsonArray("Warden"),
            ["only"] = true,
            ["near"] = near,
        }, ct);
        var silver = negotiator + "'s silver";
        await host.RequestAsync("spawn", "spawned", new JsonObject
        {
            ["name"] = silver,
            ["def"] = "Silver",
            ["count"] = Silver,
            ["near"] = near,
        }, ct);
        await WaitInspect(i => Spawned(i, negotiator) && Spawned(i, silver));
    }

    /// <summary>
    /// The client buys the goods in the open trade. Compares both games before and after the deal, and checks that the
    /// negotiator learned from it and that the trader was paid.
    /// </summary>
    private async Task<JsonObject> BuyAsync(string trader, string negotiator, JsonObject state)
    {
        await SetTradeCountsAsync(client, trader, Bought);
        var before = await WaitState(state, timeoutSeconds: CompareSeconds);
        var evidence = new JsonObject { ["before"] = Arr(before) };
        var source = before[0]["defs"]!.AsObject().Single().Value!.AsObject().Single().Value;
        if (!string.Equals((string?)source, BetterTraders, StringComparison.OrdinalIgnoreCase))
        {
            throw new CaseFailure($"The trader's goods come from {source}, not from Better Traders", evidence);
        }

        var deal = await AcceptTradeAsync(client, trader);
        evidence["deal"] = deal.DeepClone();
        var after = await WaitState(state, timeoutSeconds: CompareSeconds);
        evidence["accepted"] = Arr(after);

        var (hadXp, hasXp) = (Xp(before[0], negotiator), Xp(after[0], negotiator));
        if (hasXp <= hadXp)
        {
            throw new CaseFailure($"The negotiator learned nothing from the deal in both games: {hadXp} Social XP before, {hasXp} after", evidence);
        }

        var (had, has, paid) = (SilverOf(before[0], trader), SilverOf(after[0], trader), (int)deal["paid"]!);
        if ((paid <= 0) || (has != (had + paid)))
        {
            throw new CaseFailure($"The trader had {had} silver and was paid {paid}, but has {has} in both games", evidence);
        }

        return evidence;
    }

    // At Ultrafast: goods that landed or are stored stay there, as nobody else hauls. A gift's haul is ordered with the gift,
    // and the way to the stockpile takes far longer than the 14 ticks that the games can stop late.
    private async Task RunUntilGoodsAsync(string until, JsonArray? defs, int ticks, int timeoutSeconds = WaitSeconds)
    {
        var with = new JsonObject { ["within"] = ticks };
        if (defs != null)
        {
            with["defs"] = defs;
        }

        await RunAndStopAsync(until, with, timeoutSeconds: timeoutSeconds);
    }

    /// <summary>
    /// Runs a case's work. When it fails, for example as a desync, which names nothing, or because goods did not get there
    /// in time, the failure starts with the entries of the state that differ between the games.
    /// </summary>
    private async Task<JsonNode> NamingDifferencesAsync(JsonObject state, Func<Task<JsonNode>> work)
    {
        try
        {
            return await work();
        }
        catch (Exception e) when (e is CaseFailure or TimeoutException)
        {
            // Each game is read on its own, as a desynced pair passes no comparison.
            var pair = new List<JsonObject>();
            var differences = new List<string>();
            try
            {
                foreach (var peer in Peers)
                {
                    pair.Add(await peer.RequestAsync("state", "state", (JsonObject)state.DeepClone(), ct));
                }

                differences.AddRange(Acceptance.Differences(pair[0], pair[1], host.Role, client.Role));
            }
            catch (Exception unread) when (unread is not OperationCanceledException)
            {
                // A game that is gone, for example, can't be read. The case's own failure below says more than this one.
            }

            // A comparison that failed names them already.
            if ((differences.Count == 0) || e.Message.Contains("peers differ", StringComparison.Ordinal))
            {
                throw;
            }

            throw new CaseFailure($"The games differ: {string.Join("; ", differences.Take(10))}. Found by: {e.Message}",
                new JsonObject { ["state"] = Arr(pair), ["found_by"] = (e as CaseFailure)?.Evidence?.DeepClone() });
        }
    }

    private static JsonArray BoughtDefs()
    {
        return new JsonArray(Bought.Select(b => (JsonNode)b.Def).ToArray());
    }

    private static JsonObject TradeState(string trader, string negotiator, string kind)
    {
        return new JsonObject
        {
            ["goods"] = new JsonObject { ["defs"] = BoughtDefs() },
            ["social_xp"] = new JsonArray(negotiator),
            ["traders"] = new JsonArray(trader),
            // The mod whose def the trader is.
            ["defs"] = new JsonArray(new JsonObject
            {
                ["def"] = "TraderKindDef",
                ["name"] = kind,
                ["fields"] = new JsonArray("modContentPack.packageIdPlayerFacingInt"),
            }),
        };
    }

    private static void RequireHaul(JsonNode state, JsonObject evidence)
    {
        if (state["goods"]!["haulers"]!.AsObject().Count == 0)
        {
            throw new CaseFailure("Nobody hauls the goods in either game: " + state["goods"]!.ToJsonString(), evidence);
        }
    }

    private static void RequireBought(JsonNode state, JsonObject evidence)
    {
        foreach (var (def, count) in Bought)
        {
            var found = Stacks(state).Where(s => (string?)s.Stack["def"] == def).Sum(s => (int)s.Stack["count"]!);
            if (found != count)
            {
                throw new CaseFailure($"The client bought {count} {def}, but both games have {found}", evidence);
            }
        }
    }

    private static List<(string Name, JsonNode Stack)> Stacks(JsonNode state)
    {
        return state["goods"]!["stacks"]!.AsObject().Select(s => (s.Key, s.Value!)).ToList();
    }

    private static double Xp(JsonNode state, string negotiator)
    {
        return (double)state["social_xp"]![negotiator]!["total"]!;
    }

    private static int SilverOf(JsonNode state, string trader)
    {
        return (int?)state["traders"]![trader]!["goods"]!["Silver"] ?? 0;
    }

    private static (int X, int Z) PlaceOf(JsonObject inspected, string name)
    {
        return Pos(inspected, name) ?? throw new CaseFailure($"{name} has no place on the map", inspected.DeepClone());
    }

    private static int Distance((int X, int Z) a, (int X, int Z) b)
    {
        return ((a.X - b.X) * (a.X - b.X)) + ((a.Z - b.Z) * (a.Z - b.Z));
    }
}
