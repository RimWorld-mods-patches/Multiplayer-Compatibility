using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// SET01 and SET06 (RIMW-110), the cases that need a caravan and a trade.
internal sealed partial class ModSettingsSuite
{
    private const string CaravanMood = "syrus.caravanmoodbuff";
    private const string TradeExperience = "krelinos.socialexpfromtrade";

    // SET01: Caravan Mood Buff keeps its settings in its thoughts' defs. The traveling one is 10 for the host; with the
    // client's -60 the mood of a colonist on the road goes to nothing.
    private const string TravelingEffect = "ThoughtDef/CaravanTraveling.stages.0.baseMoodEffect";
    private const string BattleWon = "CaravanBattleWon";
    private const string BattleWonDays = "ThoughtDef/" + BattleWon + ".durationDays";
    private const int CheerfulTrip = 10;
    private const int GloomyTrip = -60;

    // The labels, quotes included, of the window's fields.
    private const string TravelingField = "field \"Traveling\" effect";
    private const string BattleWonDaysField = "field \"Battle won\" duration";

    // Where the traveller's mood starts: their thoughts take it above this with the host's effect, and far below with the
    // client's.
    private const string StartMood = "0.5";

    // The mood moves every 150 ticks.
    private const int MoodTicks = 600;

    private async Task<JsonNode> TripAtStartAsync()
    {
        return await TripAsync("a", CheerfulTrip);
    }

    private async Task<JsonNode> TripMidGameAsync()
    {
        await SetTravelingEffectAsync(CheerfulTrip);
        var used = await UseSettingsAsync(client, CaravanMood, [(TravelingField, GloomyTrip)]);
        return new JsonObject { ["set"] = used, ["trip"] = await TripAsync("b", GloomyTrip) };
    }

    // SET01c: the change is in the game the client loads as it joins again.
    private async Task<JsonNode> TripAfterRejoinAsync()
    {
        await SetTravelingEffectAsync(CheerfulTrip);
        var used = await UseSettingsAsync(client, CaravanMood, [(TravelingField, GloomyTrip)]);
        await WaitDefValuesAsync((TravelingEffect, GloomyTrip));
        MatchClientConfigsToHost();
        var join = await WarmJoinAsync();
        return new JsonObject { ["set"] = used, ["join"] = join, ["trip"] = await TripAsync("c", GloomyTrip) };
    }

    // SET01d. The window draws a reset button next to each value that is not the mod's own; the traveling effect's comes
    // first.
    private async Task<JsonNode> TripAfterResetAsync()
    {
        await SetTravelingEffectAsync(GloomyTrip);
        var used = await UseSettingsAsync(client, CaravanMood, [(BattleWonDaysField, 3), ("button Reset", true)]);
        await WaitDefValuesAsync((TravelingEffect, CheerfulTrip), (BattleWonDays, 3));
        return new JsonObject { ["set"] = used, ["trip"] = await TripAsync("d", CheerfulTrip) };
    }

    // SET01e.
    private async Task<JsonNode> TripColoniesAsync()
    {
        await host.InvokeAsync("pause", ct);
        await SetColonySettingsAsync(MoodSettings("1", "2", "3", "4", "5.5", "6", "7"), CaravanMood);
        await WaitDefValuesAsync((TravelingEffect, 2), (BattleWonDays, 7));
        var switched = (JsonObject)(await host.RequestAsync("settings colonies", "settings_colonies", new JsonObject
        {
            ["mod"] = CaravanMood,
            ["defs"] = new JsonArray(_moodDefs.Select(d => (JsonNode?)("ThoughtDef/" + d)).ToArray()),
            ["values"] = MoodSettings("-1", "-2", "-3", "-4", "0.5", "-6", "0"),
        }, ct)).DeepClone();
        return await SettingsColoniesAsync(switched,
            own: MoodReads("1", "2", "3", "4", "5.5", "6", "7"),
            initial: MoodReads("25", "10", "10", "10", "5", "10", "2"),
            other: MoodReads("-1", "-2", "-3", "-4", "0.5", "-6", "0"));
    }

    // SET01f. The game decides once whether a thought is a memory, by whether it lasts any time just then, and gives nobody
    // one that is not. The host decides while a won battle is remembered for 2 days, and the client, which joins again,
    // while it is for none.
    private async Task<JsonNode> MemoryOfNoDaysAsync()
    {
        // A colonist remembers one battle at most, so each award goes to another.
        const string Veteran = "set01f veteran";
        const string Recruit = "set01f recruit";
        const string Rookie = "set01f rookie";
        await host.InvokeAsync("pause", ct);
        await SetColonySettingsAsync(new JsonObject { ["CaravanBattleWon_DurationDays"] = "2" }, CaravanMood);
        await WaitDefValuesAsync((BattleWonDays, 2));
        foreach (var name in new[] { Veteran, Recruit, Rookie })
        {
            await host.RequestAsync("colonist", "spawned", new JsonObject
            {
                ["name"] = name,
                ["work"] = new JsonArray(),
                ["only"] = true,
            }, ct);
        }

        await BothHaveAsync();
        await UndecideMemoryAsync(host);
        var first = await RememberBattleAsync(Veteran);

        await SetColonySettingsAsync(new JsonObject { ["CaravanBattleWon_DurationDays"] = "0" }, CaravanMood);
        await WaitDefValuesAsync((BattleWonDays, 0));
        MatchClientConfigsToHost();
        var join = await WarmJoinAsync();
        await host.InvokeAsync("pause", ct);
        await WaitDefValuesAsync((BattleWonDays, 0));
        await UndecideMemoryAsync(client);
        var ofNoDays = await RememberBattleAsync(Recruit);
        await SetColonySettingsAsync(new JsonObject { ["CaravanBattleWon_DurationDays"] = "2" }, CaravanMood);
        await WaitDefValuesAsync((BattleWonDays, 2));
        var last = await RememberBattleAsync(Rookie);
        return new JsonObject
        {
            ["first"] = first,
            ["join"] = join,
            ["of_no_days"] = ofNoDays,
            ["last"] = last,
        };
    }

    // As in a game that did not start in dev mode, which decides at startup.
    private async Task UndecideMemoryAsync(Peer peer)
    {
        await peer.RequestAsync("undecide memory", "memory_undecided", new JsonObject { ["thought"] = BattleWon }, ct);
    }

    // Has a pawn who remembers no won battle remember one. The game is paused, so even a memory of no days is still there.
    private async Task<JsonNode> RememberBattleAsync(string pawn)
    {
        var state = new JsonObject { ["memories"] = new JsonArray(pawn) };
        return await NamingDivergenceAsync<JsonNode>(state, async () =>
        {
            var before = await WaitPeersAsync(state, []);
            await client.RequestAsync("give memory", "memory_given", new JsonObject
            {
                ["pawn"] = pawn,
                ["thought"] = BattleWon,
            }, ct);
            var after = await WaitPeersAsync(state, []);
            var evidence = new JsonObject
            {
                ["before"] = Arr(before),
                ["after"] = Arr(after),
            };
            var (had, has) = (BattlesRemembered(before[0], pawn), BattlesRemembered(after[0], pawn));
            if ((had != 0) || (has != 1))
            {
                throw new CaseFailure($"{pawn} remembered {had} won battles before the award and {has} after it on both "
                    + "peers, not 0 and 1", evidence);
            }

            return evidence;
        });
    }

    private static int BattlesRemembered(JsonObject report, string pawn)
    {
        return report["state"]!["memories"]![pawn]!.AsArray().Count(m => (string?)m == BattleWon);
    }

    // The mod's settings in the order of its window, and the def field that each one is.
    private static readonly string[] _moodSettingNames =
    [
        "CaravanEventActive_MoodEffect", "CaravanTraveling_MoodEffect", "CaravanForming_MoodEffect",
        "CaravanEventSuccess_MoodEffect", "CaravanEventSuccess_DurationDays", "CaravanBattleWon_MoodEffect",
        "CaravanBattleWon_DurationDays",
    ];

    private static readonly string[] _moodDefs =
    [
        "CaravanEventActive.stages.0.baseMoodEffect", "CaravanTraveling.stages.0.baseMoodEffect",
        "CaravanForming.stages.0.baseMoodEffect", "CaravanEventSuccess.stages.0.baseMoodEffect",
        "CaravanEventSuccess.durationDays", "CaravanBattleWon.stages.0.baseMoodEffect", "CaravanBattleWon.durationDays",
    ];

    private static JsonObject MoodSettings(params string[] values)
    {
        return new JsonObject(_moodSettingNames.Zip(values, (n, v) => KeyValuePair.Create(n, (JsonNode?)v)));
    }

    private static string MoodReads(params string[] values)
    {
        return string.Join(", ", _moodDefs.Zip(values, (d, v) => $"{d}={v}"));
    }

    private async Task SetTravelingEffectAsync(int effect)
    {
        await host.InvokeAsync("pause", ct);
        await SetColonySettingsAsync(new JsonObject { ["CaravanTraveling_MoodEffect"] = $"{effect}" }, CaravanMood);
        await WaitDefValuesAsync((TravelingEffect, effect));
    }

    // Waits until these def fields have these values on both peers.
    private async Task WaitDefValuesAsync(params (string Field, double Value)[] values)
    {
        var state = new JsonObject { ["def_values"] = new JsonArray(values.Select(v => (JsonNode?)v.Field).ToArray()) };
        await WaitPeersAsync(state, [], r => values.All(v => DefValue(r, v.Field) == v.Value));
    }

    private static double DefValue(JsonObject report, string field)
    {
        return ParseNumber(report["state"]!["def_values"]![field]!);
    }

    // A colonist travels in a caravan for a while. Both peers must have the effect in the def and in the colonist's thought,
    // and the same mood, which the effect has taken up or down.
    private async Task<JsonNode> TripAsync(string part, int effect)
    {
        var traveller = $"set01{part} traveller";
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("disband caravans", "caravans_disbanded", new JsonObject(), ct);
        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = traveller,
            ["work"] = new JsonArray(),
            ["only"] = true,
            ["joy"] = 1,
        }, ct);
        await SetAsync(traveller, "needs.mood.CurLevel", StartMood);
        await host.RequestAsync("caravan", "caravan_formed", new JsonObject
        {
            ["name"] = $"set01{part} caravan",
            ["pawns"] = new JsonArray(traveller),
        }, ct);
        await BothHaveAsync();

        var state = new JsonObject
        {
            ["def_values"] = new JsonArray(TravelingEffect),
            ["caravan_moods"] = new JsonArray(traveller),
        };
        return await NamingDivergenceAsync<JsonNode>(state, async () =>
        {
            var before = await WaitPeersAsync(state, [],
                r => (DefValue(r, TravelingEffect) == effect) && (bool)MoodOf(r, traveller)["travels"]!);
            await RunAndStopAsync("ticks", new JsonObject { ["count"] = MoodTicks }, "Ultrafast");
            var after = await WaitPeersAsync(state, []);
            var evidence = new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
            foreach (var peer in after)
            {
                var mood = MoodOf(peer, traveller);
                if (mood["traveling"] is not { } traveling || (ParseNumber(traveling) != effect))
                {
                    throw new CaseFailure($"Traveling adds {mood["traveling"]?.ToJsonString() ?? "nothing"} to the mood of "
                        + $"{traveller} on both peers, not {effect}", evidence);
                }

                var (from, to) = (ParseNumber(MoodOf(before[0], traveller)["mood"]!), ParseNumber(mood["mood"]!));
                if ((effect > 0) ? (to <= from) : (to >= from))
                {
                    throw new CaseFailure($"The mood of {traveller} went from {from} to {to} on both peers with a traveling "
                        + $"effect of {effect}", evidence);
                }
            }

            return evidence;
        });
    }

    private static JsonObject MoodOf(JsonObject report, string pawn)
    {
        return report["state"]!["caravan_moods"]![pawn]!.AsObject();
    }

    // SET06: Social Experience from Trade gives a negotiator the value of what they trade as Social experience, times a
    // multiplier for what is bought and one for what is sold.
    private const string BuyingSlider = "slider 2";
    private const string SellingSlider = "slider 3";
    private const string TraderKind = "Caravan_Outlander_BulkGoods";

    // Two kinds, so that the experience is of more than one row of the deal; both far from the daily limit of 4000.
    private static readonly (string Def, int Count)[] _bought = [("Steel", 50), ("Cloth", 30)];
    private static readonly (string Def, int Count)[] _boughtAndSold = [("Steel", -40), ("Cloth", 30)];

    private async Task<JsonNode> TradeAtStartAsync()
    {
        await WaitSettingAsync(TradeExperience, "BuyingMultiplier", "1");
        return await TradeAsync("a", _bought, buying: 1, selling: 1);
    }

    private async Task<JsonNode> TradeMidGameAsync()
    {
        await host.InvokeAsync("pause", ct);
        // The sliders round to a tenth each time they draw: a multiplier in between, as a settings file can hold, must stay
        // as it is until the player moves its slider.
        const string BetweenSteps = "1.25";
        await SetColonySettingsAsync(new JsonObject { ["BuyingMultiplier"] = "1", ["InspiredMultiplier"] = BetweenSteps },
            TradeExperience);
        await WaitSettingAsync(TradeExperience, "InspiredMultiplier", BetweenSteps);
        var used = await UseSettingsAsync(client, TradeExperience, [(BuyingSlider, 3)], idle: 5);
        await WaitSettingAsync(TradeExperience, "BuyingMultiplier", "3");
        await WaitSettingAsync(TradeExperience, "InspiredMultiplier", BetweenSteps, timeoutSeconds: 0);
        return new JsonObject { ["set"] = used, ["trade"] = await TradeAsync("b", _bought, buying: 3, selling: 1) };
    }

    // SET06c: the changes are in the game the client loads as it joins again.
    private async Task<JsonNode> TradeAfterRejoinAsync()
    {
        await host.InvokeAsync("pause", ct);
        // By the goods' market value, 0, as for what is bought; the mod starts with the price, which depends on the
        // negotiator.
        await SetColonySettingsAsync(new JsonObject { ["SellingDeterminer"] = "0" }, TradeExperience);
        var used = await UseSettingsAsync(client, TradeExperience, [(BuyingSlider, 3), (SellingSlider, 2)]);
        await WaitSettingAsync(TradeExperience, "SellingMultiplier", "2");
        MatchClientConfigsToHost();
        var join = await WarmJoinAsync();
        await WaitSettingAsync(TradeExperience, "BuyingMultiplier", "3");
        await WaitSettingAsync(TradeExperience, "SellingMultiplier", "2");
        await WaitSettingAsync(TradeExperience, "SellingDeterminer", "MarketValue");
        return new JsonObject
        {
            ["set"] = used,
            ["join"] = join,
            ["trade"] = await TradeAsync("c", _boughtAndSold, buying: 3, selling: 2),
        };
    }

    // SET06d.
    private async Task<JsonNode> TradeColoniesAsync()
    {
        await host.InvokeAsync("pause", ct);
        await SetColonySettingsAsync(new JsonObject
        {
            ["BuyingDeterminer"] = "1",
            ["SellingDeterminer"] = "2",
            ["InspiredMultiplier"] = "1.5",
            ["BuyingMultiplier"] = "2.5",
            ["SellingMultiplier"] = "3.5",
            ["RespectDailyLearningLimit"] = "False",
        }, TradeExperience);
        await WaitSettingAsync(TradeExperience, "SellingMultiplier", "3.5");
        var switched = (JsonObject)(await host.RequestAsync("settings colonies", "settings_colonies", new JsonObject
        {
            ["mod"] = TradeExperience,
            ["settings"] = "SocialEXPFromTrade.Settings",
            ["values"] = new JsonObject
            {
                ["BuyingDeterminer"] = "3",
                ["SellingDeterminer"] = "0",
                ["InspiredMultiplier"] = "4",
                ["BuyingMultiplier"] = "5",
                ["SellingMultiplier"] = "6",
                ["RespectDailyLearningLimit"] = "True",
            },
        }, ct)).DeepClone();
        return await SettingsColoniesAsync(switched,
            own: ExperienceReads("RelativeValue", "HigherValue", "1.5", "2.5", "3.5", "False"),
            initial: ExperienceReads("MarketValue", "RelativeValue", "1", "1", "1", "True"),
            other: ExperienceReads("LowerValue", "MarketValue", "4", "5", "6", "True"));
    }

    private static string ExperienceReads(string buying, string selling, string inspired, string bought, string sold,
        string limit)
    {
        return $"BuyingDeterminer={buying}, SellingDeterminer={selling}, InspiredMultiplier={inspired}, "
            + $"BuyingMultiplier={bought}, SellingMultiplier={sold}, RespectDailyLearningLimit={limit}";
    }

    // The client makes a deal with a trader caravan. The negotiator must learn the same on both peers, and what these
    // multipliers make of the goods' market value.
    private async Task<JsonNode> TradeAsync(string part, (string Def, int Count)[] deal, double buying, double selling)
    {
        var table = $"set06{part} table";
        var negotiator = $"set06{part} negotiator";
        var trader = $"set06{part} trader";
        await host.InvokeAsync("pause", ct);
        // On a floor, which needs the cells around it free: SET02's bedroom, which has no door, is near the map's centre.
        await SpawnOnFloor("Concrete", false, (table, "Table1x2c"));
        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = negotiator,
            ["near"] = table,
            ["work"] = new JsonArray("Warden"),
            ["only"] = true,
            ["joy"] = 1,
        }, ct);
        (string Def, int Count)[] own = [("Silver", 500), .. deal.Where(d => d.Count < 0).Select(d => (d.Def, -d.Count))];
        foreach (var (def, count) in own)
        {
            var stack = $"set06{part} {def}";
            await host.RequestAsync("spawn", "spawned", new JsonObject
            {
                ["name"] = stack,
                ["def"] = def,
                ["count"] = count,
                ["near"] = table,
            }, ct);
            // A trader takes only what lies in the home area or a storage.
            await host.RequestAsync("home", "home_set", new JsonObject { ["at"] = stack, ["home"] = true }, ct);
        }

        await BothHaveAsync();
        await BringTrader(client, trader, TraderKind, stock: deal.Where(d => d.Count > 0).ToArray());
        await OpenTradeAsync(client, negotiator, trader);
        await SetTradeCountsAsync(client, trader, deal);
        var state = new JsonObject
        {
            ["experience"] = new JsonArray(negotiator),
            ["learn_rates"] = new JsonArray(negotiator),
            ["market_values"] = new JsonArray(deal.Select(d => (JsonNode?)d.Def).ToArray()),
        };
        return await NamingDivergenceAsync<JsonNode>(state, async () =>
        {
            // The game stands still while the trade is open, and the deal is made before it goes on.
            var before = (await WaitPeersAsync(state, []))[0]["state"]!.AsObject();
            var accepted = (await AcceptTradeAsync(client, trader)).DeepClone();
            var after = await WaitPeersAsync(state, []);
            var evidence = new JsonObject
            {
                ["before"] = before.DeepClone(),
                ["deal"] = accepted,
                ["after"] = Arr(after),
            };
            var worth = deal.Sum(d => Math.Abs(d.Count) * ParseNumber(before["market_values"]![d.Def]!)
                * ((d.Count > 0) ? buying : selling));
            var expected = worth * ParseNumber(before["learn_rates"]![negotiator]!);
            foreach (var peer in after)
            {
                var learned = Experience(peer["state"]!.AsObject(), negotiator, "Social")
                    - Experience(before, negotiator, "Social");
                if (Math.Abs(learned - expected) > (expected / 200))
                {
                    throw new CaseFailure($"{negotiator} learned {learned:F1} Social from the deal on both peers, not "
                        + $"{expected:F1}", evidence);
                }
            }

            return evidence;
        });
    }
}
