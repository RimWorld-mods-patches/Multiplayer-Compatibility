using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Vanilla Brewing Expanded: what its drinks do to a colonist, and its stills and casks. These are item processors of the
/// Vanilla Expanded Framework, whose patch syncs their menus; no other suite covers a target quality, copying processes
/// or the repeat modes. The client alone acts; the host only lays a case out and lets the game run.
/// </summary>
internal sealed class VanillaBrewingExpandedSuite : CompatSuite
{
    private const string ModId = "vanillaexpanded.vbrewe";

    private const string Still = "still", OtherStill = "other still", Cask = "cask", Drink = "drink";

    private const string Distillery = "VBE_AmbrandyDistillery", WhiskeyCask = "VBE_WhiskeyCask", Ambrandy = "VBE_Ambrandy";

    private const string Cocktail = "VBE_ConsumedCocktail";

    private const string Once = "RepeatCount", UntilYouHave = "TargetCount", Forever = "Forever";

    // The ticks ambrandy takes to each quality, from awful to excellent.
    private const int Awful = 900000, Poor = 1200000, Normal = 1800000, Good = 2700000, Excellent = 3900000;

    // Drinking and the walk to the drink take far less.
    private const int DrinkTicks = 3000;

    // The buildings work this often.
    private const int RareTick = 250;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vanilla-brewing-expanded",
        "Vanilla Brewing Expanded",
        [
            VanillaExpandedFramework,
            new(ModId, "Vanilla Brewing Expanded", "https://steamcommunity.com/sharedfiles/filedetails/?id=2186560858"),
            Compat,
        ],
        (h, c, t) => new VanillaBrewingExpandedSuite(h, c, t));

    public VanillaBrewingExpandedSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VBE";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VBE01", "Client orders a colonist to drink a cocktail; its effects, joy and inspiration are alike on both peers", CocktailAsync),
            new("VBE02", "Of 200 cocktails under fixed seeds, the same ones inspire on both peers, and again when repeated", CocktailSeriesAsync),
            // Without a drawn interface nobody looks at the tab: the case would pass and show nothing.
            new("VBE03", "A colonist drinks soda while only the client watches their needs; its effect is the same on both peers", WatchedSodaAsync) { NeedsWindow = true },
            new("VBE04", "Client chooses another quality for ambrandy, before and while it ferments; quality and time left are alike", QualityAsync),
            new("VBE05", "Client copies a still's processes to another by the button and by the tab; count, repeat mode and quality arrive on both peers",
                PasteAsync) { NeedsWindow = true },
            new("VBE06", "Client takes ambrandy out early; a colonist fetches bottles of the same quality on both peers", ExtractAsync),
            new("VBE07", "Client orders masterwork ambrandy drunk, which inspires creativity, and then excellent, which does not; alike on both peers",
                InspirationAsync),
            new("VBE08", "Client sets a process to repeat forever, then back with plus and with minus; alike on both peers", RepeatAsync) { NeedsWindow = true },
            new("VBE09", "Client rejoins while ambrandy ferments and a colonist has had a cocktail; both go on alike",
                () => WithOrdinaryPauseAsync(RejoinAsync)),
            // Without a drawn interface nobody looks at the tab: the case would pass and show nothing.
            new("VBE10", "Only the client looks at a cask with two processes; it changes to the one with ingredients at the same time on both peers",
                WatchedCaskAsync) { NeedsWindow = true },
            new("VBE11", "Client moves a cask's process down, suspends and resumes one, and deletes both; alike on both peers", ButtonsAsync) { NeedsWindow = true },
            new("VBE12", "Client pastes over a still at work and then cancels the old process; its ingredients come back on both peers",
                CancelAfterPasteAsync) { NeedsWindow = true },
        ];
    }

    private async Task<JsonNode> CocktailAsync()
    {
        await LayOutAsync((Drink, "VBE_FineCocktail", -4, null));
        var before = await DrinkerAsync(d => Hediff(d, Cocktail) is null);
        await DrinkAsync();
        var after = await DrinkerAsync();
        await RunAsync(600);
        var later = await DrinkerAsync();
        return Check(Hediff(after, Cocktail) is { } had && Hediff(later, Cocktail) is { } has && (int)has["id"]! == (int)had["id"]!
                && (double)has["severity"]! < (double)had["severity"]! && Hediff(after, "AlcoholHigh") is not null
                && (double)after["joy"]! > (double)before["joy"]!,
            "The cocktail had no effect or no joy, or its effect does not wear off", ("before", before), ("after", after), ("later", later));
    }

    // One cocktail in twenty inspires. The mod draws that from a random number of its own, which nothing keeps alike.
    private async Task<JsonNode> CocktailSeriesAsync()
    {
        await LayOutAsync();
        await host.RequestAsync("cocktail series", "cocktail_series", [], ct);
        await host.RequestAsync("cocktail series", "cocktail_series", [], ct);
        var series = await StateAsync("cocktails", s => s.AsArray().Count == 2);
        var inspired = series[0]!.AsArray().Count;
        return Check(JsonNode.DeepEquals(series[0], series[1]) && inspired is > 0 and < 100,
            $"{inspired} of 200 cocktails inspired, or others the second time", ("series", series));
    }

    // The framework gives the effect of some drinks when something first asks for the thought's mood, and a player's open
    // needs tab does that too.
    private async Task<JsonNode> WatchedSodaAsync()
    {
        const string effect = "VBE_DrankSoda";
        await LayOutAsync((Drink, "VBE_Soda", -4, null));
        await OrderAsync();
        await client.RequestAsync("watch tab", "tab_watched", new JsonObject { ["thing"] = "drinker", ["tab"] = "RimWorld.ITab_Pawn_Needs" }, ct);
        await RunUntilDrunkAsync();
        var after = await DrinkerAsync();
        await RunAsync(300, "Normal");
        var later = await DrinkerAsync();
        var watching = (string?)(await client.RequestAsync("state", "state", new JsonObject { ["open_tab"] = true }, ct))["open_tab"];
        return Check(watching == "ITab_Pawn_Needs" && Hediff(after, effect) is not null && Hediff(later, effect) is not null
                && after["thoughts"]!.AsArray().Any(t => (string?)t == effect),
            $"The soda had no effect, or the client's tab closed: {watching}", ("after", after), ("later", later));
    }

    private async Task<JsonNode> QualityAsync()
    {
        await LayOutAsync((Still, Distillery, 4, null));
        await MenuAsync(Still, "add");
        var added = await StillAsync(p => (string?)p["quality"] == "Normal" && Left(p) == Normal);
        await MenuAsync(Still, "quality", "Good");
        var better = await StillAsync(p => (string?)p["quality"] == "Good" && Left(p) == Good);
        await FillAsync(Still);
        await RunAsync(4 * RareTick);
        var running = await StillAsync();
        var passed = Good - Left(running);
        await MenuAsync(Still, "quality", "Excellent");
        var best = await StillAsync(p => (string?)p["quality"] == "Excellent" && Left(p) == Excellent - passed);
        await MenuAsync(Still, "quality", "Awful");
        var worst = await StillAsync(p => (string?)p["quality"] == "Awful" && Left(p) == Awful - passed);
        await RunAsync(2 * RareTick);
        var after = await StillAsync();
        return Check(passed >= 3 * RareTick && Left(after) < Left(worst), "The ambrandy did not ferment",
            ("added", added), ("better", better), ("running", running), ("best", best), ("worst", worst), ("after", after));
    }

    // What is pasted has to be there, not only alike. The mod's button on a building pastes normal quality; its tab keeps it.
    private async Task<JsonNode> PasteAsync()
    {
        await LayOutAsync((Still, Distillery, 4, null), (OtherStill, Distillery, 8, null));
        await MenuAsync(Still, "add");
        await StillAsync(_ => true);
        await MenuAsync(Still, "repeat", UntilYouHave);
        await StillAsync(p => (string?)p["mode"] == UntilYouHave);
        await IconAsync(Still, "Plus");
        await IconAsync(Still, "Plus");
        var source = await StillAsync(p => (int)p["target"]! == 3);
        await IconAsync(Still, "Copy");
        await PressLabel(client, OtherStill, "PipeSystem_PasteAllRecipes");
        var byButton = await StillAsync(p => Pasted(p, "Normal"), OtherStill);
        await MenuAsync(OtherStill, "repeat", Once);
        await StillAsync(p => (string?)p["mode"] == Once, OtherStill);
        await MenuAsync(Still, "quality", "Excellent");
        await StillAsync(p => (string?)p["quality"] == "Excellent");
        await IconAsync(Still, "Copy");
        await IconAsync(OtherStill, "Paste");
        var byTab = await StillAsync(p => Pasted(p, "Excellent") && Left(p) == Excellent, OtherStill);
        return Evidence(("source", source), ("by_button", byButton), ("by_tab", byTab));

        static bool Pasted(JsonNode p, string quality) =>
            (string?)p["mode"] == UntilYouHave && (int)p["target"]! == 3 && (string?)p["quality"] == quality;
    }

    private async Task<JsonNode> ExtractAsync()
    {
        await LayOutAsync((Still, Distillery, 4, null));
        await MenuAsync(Still, "add");
        await StillAsync(_ => true);
        await FillAsync(Still);
        await host.RequestAsync("age process", "process_aged", new JsonObject { ["thing"] = Still, ["ticks"] = Poor + 1000 }, ct);
        var aged = await StillAsync(p => Left(p) == Normal - Poor - 1000);
        await PressLabel(client, Still, "PipeSystem_ExtractAtCurrentQuality");
        var extracted = await StillAsync(p => Left(p) == 10);
        await HaulAsync();
        await RunUntilAsync("bottled", 4000, new JsonObject { ["def"] = Ambrandy });
        var bottles = await StateAsync("bottles");
        return Check(bottles.AsArray().Sum(b => (int)b!["count"]!) == 3 && bottles.AsArray().All(b => (string?)b!["def"] == Ambrandy && (string?)b["quality"] == "Poor"),
            "The still did not give three bottles of poor ambrandy", ("aged", aged), ("extracted", extracted), ("bottles", bottles));
    }

    private async Task<JsonNode> InspirationAsync()
    {
        const string creativity = "Inspired_Creativity", effect = "VBE_AmbrandyInspiration";
        await LayOutAsync((Drink, Ambrandy, -4, "Masterwork"));
        await DrinkAsync();
        var masterwork = await DrinkerAsync();
        await LayOutAsync((Drink, Ambrandy, -4, "Excellent"));
        await DrinkAsync();
        var excellent = await DrinkerAsync();
        return Check((string?)masterwork["inspiration"] == creativity && Hediff(masterwork, effect) is not null
                && excellent["inspiration"] is null && Hediff(excellent, effect) is null && Hediff(excellent, "AlcoholHigh") is not null,
            "Not only the masterwork ambrandy inspired", ("masterwork", masterwork), ("excellent", excellent));
    }

    private async Task<JsonNode> RepeatAsync()
    {
        await LayOutAsync((Still, Distillery, 4, null));
        await MenuAsync(Still, "add");
        await StillAsync(p => (string?)p["mode"] == Once);
        await MenuAsync(Still, "repeat", Forever);
        var forever = await StillAsync(p => (string?)p["mode"] == Forever && (int)p["target"]! == -1);
        await IconAsync(Still, "Plus");
        var plus = await StillAsync(OnceAgain);
        await MenuAsync(Still, "repeat", Forever);
        await StillAsync(p => (string?)p["mode"] == Forever);
        await IconAsync(Still, "Minus");
        var minus = await StillAsync(OnceAgain);
        return Evidence(("forever", forever), ("plus", plus), ("minus", minus));

        static bool OnceAgain(JsonNode p) => (string?)p["mode"] == Once && (int)p["target"]! == 1 && (int)p["done"]! == 0;
    }

    private async Task<JsonNode> RejoinAsync()
    {
        await LayOutAsync((Still, Distillery, 4, null), (Drink, "VBE_FineCocktail", -4, null));
        await MenuAsync(Still, "add");
        await StillAsync(_ => true);
        await FillAsync(Still);
        await DrinkAsync();
        await RunAsync(2 * RareTick);
        var (still, drinker) = (await StillAsync(), await DrinkerAsync());
        // See the vehicle-framework suite: a client that leaves with a building selected still draws its buttons.
        await client.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray() }, ct);
        var join = await WarmJoinAsync();
        var (stillJoined, drinkerJoined) = (await StillAsync(), await DrinkerAsync());
        await RunAsync(4 * RareTick);
        var (stillAfter, drinkerAfter) = (await StillAsync(), await DrinkerAsync());
        return Check(Left(still) < Normal && Left(stillJoined) == Left(still) && Left(stillAfter) < Left(still)
                && JsonNode.DeepEquals(Hediff(drinkerJoined, Cocktail), Hediff(drinker, Cocktail)) && Hediff(drinkerAfter, Cocktail) is not null,
            "The ambrandy or the cocktail did not survive the rejoin", ("still", still), ("drinker", drinker), ("join", join),
            ("still_joined", stillJoined), ("drinker_joined", drinkerJoined), ("still_after", stillAfter), ("drinker_after", drinkerAfter));
    }

    // Whiskey mash is missing, so the cask turns to its second process once there is whiskey for it. It looks for that
    // every 250 ticks from the last time it was asked for its process, and drawing the cask or its tab asks too. The client
    // starts to look between two of the building's own ticks, so its questions come at other times than the game's.
    private async Task<JsonNode> WatchedCaskAsync()
    {
        const string whiskey = "VBE_Whiskey";
        await LayOutAsync((Cask, WhiskeyCask, 4, null));
        await host.RequestAsync("camera", "camera_moved", new JsonObject { ["corner"] = true }, ct);
        await RunUntilAsync("after rare tick", 2 * RareTick, new JsonObject { ["thing"] = Cask, ["ticks"] = 100 }, "Normal");
        await MenuAsync(Cask, "add");
        await StateAsync("processors", s => Processes(s, Cask).Count == 1);
        await MenuAsync(Cask, "add", index: 1);
        await StateAsync("processors", s => Processes(s, Cask).Count == 2);
        await client.RequestAsync("watch tab", "tab_watched", new JsonObject { ["thing"] = Cask, ["tab"] = "PipeSystem.ITab_Processor" }, ct);
        await HaulAsync();
        await RunAsync(2 * RareTick, "Normal");
        var before = await StateAsync("current_process");
        await host.RequestAsync("place for brewing", "placed_for_brewing",
            new JsonObject { ["name"] = "whiskey", ["def"] = whiskey, ["count"] = 50, ["dx"] = -4 }, ct);
        var steps = new JsonArray();
        for (var ticks = 0; ticks < 2 * RareTick; ticks += 25)
        {
            await RunAsync(25, "Normal");
            steps.Add(new JsonObject { ["job"] = (await DrinkerAsync())["job"]?.DeepClone(), ["process"] = await StateAsync("current_process") });
        }

        await RunAsync(1500);
        var (after, filled) = (await StateAsync("current_process"), await StateAsync("processors"));
        await host.RequestAsync("camera", "camera_moved", new JsonObject { ["at"] = "drinker" }, ct);
        return Check((string?)before[Cask] == "VBE_WhiskeyMashToWhiskey" && (string?)after[Cask] == "VBE_WhiskeyToDoubleWhiskey"
                && (int)Processes(filled, Cask)[1]!["filled"]![0]! == 50,
            "The cask did not turn to the whiskey, or nobody brought it", ("before", before), ("steps", steps), ("filled", filled), ("after", after));
    }

    private async Task<JsonNode> ButtonsAsync()
    {
        const string first = "VBE_WhiskeyMashToWhiskey", second = "VBE_WhiskeyToDoubleWhiskey";
        await LayOutAsync((Cask, WhiskeyCask, 4, null));
        await MenuAsync(Cask, "add");
        await CaskAsync(first);
        await MenuAsync(Cask, "add", index: 1);
        var added = await CaskAsync(first, second);
        await IconAsync(Cask, "ReorderDown");
        var reordered = await CaskAsync(second, first);
        await IconAsync(Cask, "Suspend");
        var suspended = await StateAsync("processors", s => Suspended(s) is [true, false]);
        await IconAsync(Cask, "Suspend");
        var resumed = await StateAsync("processors", s => Suspended(s) is [false, false]);
        // The progress bar has the first of these buttons, then each process in the list has one.
        await IconAsync(Cask, "Delete", 2);
        var deleted = await CaskAsync(second);
        await RunAsync(2 * RareTick);
        var after = await CaskAsync(second);
        await IconAsync(Cask, "Delete");
        var cancelled = await CaskAsync();
        return Evidence(("added", added), ("reordered", reordered), ("suspended", suspended), ("resumed", resumed), ("deleted", deleted),
            ("after", after), ("cancelled", cancelled));

        Task<JsonNode> CaskAsync(params string[] defs) =>
            StateAsync("processors", s => Processes(s, Cask).Select(p => (string?)p!["def"]).SequenceEqual(defs));

        static bool[] Suspended(JsonNode s) => Processes(s, Cask).Select(p => (bool)p!["suspended"]!).ToArray();
    }

    // A paste replaces the list, but the ambrandy that already ferments goes on outside of it. Only the progress bar's
    // button can still stop it.
    private async Task<JsonNode> CancelAfterPasteAsync()
    {
        const string must = "VBE_AmbrandyMust";
        await LayOutAsync((Still, Distillery, 4, null), (OtherStill, Distillery, 8, null));
        await MenuAsync(Still, "add");
        await StillAsync();
        await MenuAsync(OtherStill, "add");
        await StillAsync(still: OtherStill);
        await MenuAsync(OtherStill, "quality", "Good");
        await StillAsync(p => (string?)p["quality"] == "Good", OtherStill);
        await FillAsync(Still);
        await RunAsync(2 * RareTick);
        var old = await StillAsync(p => Left(p) < Normal);
        await IconAsync(OtherStill, "Copy");
        await IconAsync(Still, "Paste");
        var pasted = await StateAsync("processors", s => Processes(s, Still) is { Count: 1 } p && (string?)p[0]!["quality"] == "Good"
            && RunningId(s) == (string?)old["id"] && Left(s[Still]!["current"]!) == Left(old));
        await IconAsync(Still, "Delete");
        var cancelled = await StateAsync("processors", s => RunningId(s) != (string?)old["id"]);
        var returned = await StateAsync("bottles");
        await RunAsync(2 * RareTick);
        var after = await StateAsync("processors");
        var process = Processes(after, Still)[0]!;
        return Check(returned.AsArray() is { Count: 1 } things && (string?)things[0]!["def"] == must && (int)things[0]!["count"]! == (int)old["filled"]![0]!
                && RunningId(after) == (string?)process["id"] && Left(process) == Good,
            "The must did not come back, or the still did not turn to the pasted process",
            ("old", old), ("pasted", pasted), ("cancelled", cancelled), ("returned", returned), ("after", after));

        static string? RunningId(JsonNode s) => (string?)s[Still]!["current"]?["id"];
    }

    private async Task LayOutAsync(params (string Name, string Def, int Dx, string? Quality)[] things)
    {
        await host.InvokeAsync("pause", ct);
        var list = things.Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["def"] = t.Def, ["dx"] = t.Dx, ["quality"] = t.Quality });
        await host.RequestAsync("brewing layout", "brewing_layout", new JsonObject { ["things"] = new JsonArray(list.ToArray()) }, ct);
        await BothHaveAsync();
        await DrinkerAsync();
    }

    private Task OrderAsync() => client.RequestAsync("order drink", "drink_ordered", new JsonObject { ["drink"] = Drink }, ct);

    private async Task DrinkAsync()
    {
        await OrderAsync();
        await RunUntilDrunkAsync();
    }

    private async Task RunUntilDrunkAsync()
    {
        await DrinkerAsync(d => (string?)d["job"] == "Ingest");
        await RunUntilAsync("drunk", DrinkTicks, new JsonObject { ["drink"] = Drink });
    }

    private Task MenuAsync(string thing, string menu, string? option = null, int index = 0)
    {
        return client.RequestAsync("processor menu", "processor_menu",
            new JsonObject { ["thing"] = thing, ["menu"] = menu, ["option"] = option, ["index"] = index }, ct);
    }

    private async Task IconAsync(string thing, string icon, int nth = 0)
    {
        var report = await DrawnAsync(client, "processor icon", "processor_icon", new JsonObject { ["thing"] = thing, ["icon"] = icon, ["nth"] = nth });
        if (!(bool)report["pressed"]!)
        {
            throw new CaseFailure($"The tab of the {thing} drew no {icon} button");
        }
    }

    private Task FillAsync(string thing) => host.RequestAsync("fill processor", "processor_filled", new JsonObject { ["thing"] = thing }, ct);

    // The client gives the colonist hauling as their only work, and lets them go.
    private async Task HaulAsync()
    {
        await client.RequestAsync("work", "work", new JsonObject { ["pawn"] = "drinker", ["work"] = new JsonArray("Hauling"), ["priority"] = 1 }, ct);
        await client.RequestAsync("draft", "draft", new JsonObject { ["pawn"] = "drinker", ["drafted"] = false }, ct);
    }

    private Task RunAsync(int ticks, string speed = "Ultrafast") => RunUntilAsync("ticks", ticks + 60, new JsonObject { ["count"] = ticks }, speed);

    private Task RunUntilAsync(string until, int within, JsonObject with, string speed = "Ultrafast")
    {
        with["within"] = within;
        return RunAndStopAsync(until, with, speed);
    }

    private async Task<JsonNode> DrinkerAsync(Func<JsonNode, bool>? condition = null) => await StateAsync("drinker", condition);

    // The only process of a still, once both peers have it and the condition holds.
    private async Task<JsonNode> StillAsync(Func<JsonNode, bool>? condition = null, string still = Still)
    {
        var state = await StateAsync("processors", s => Processes(s, still) is { Count: 1 } p && (condition == null || condition(p[0]!)));
        return Processes(state, still)[0]!.DeepClone();
    }

    // A state group of the test mod, once both peers agree on it and the condition holds.
    private async Task<JsonNode> StateAsync(string group, Func<JsonNode, bool>? condition = null)
    {
        var pair = await WaitPeersAsync(new JsonObject { [group] = true }, [], r => r["state"]![group] is { } s && (condition == null || condition(s)));
        return pair[0]["state"]![group]!.DeepClone();
    }

    private static JsonArray Processes(JsonNode processors, string name) => processors[name]?["processes"]?.AsArray() ?? [];

    private static int Left(JsonNode process) => (int)process["ticks_left"]!;

    private static JsonNode? Hediff(JsonNode drinker, string def) => drinker["hediffs"]!.AsArray().FirstOrDefault(h => (string?)h!["def"] == def);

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
