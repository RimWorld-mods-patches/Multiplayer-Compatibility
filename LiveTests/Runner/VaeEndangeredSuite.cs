using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LiveTests.Runner;

/// <summary>
/// Vanilla Animals Expanded - Endangered: the button that releases a tame animal to the wild, with its confirmation, and the
/// animals that feed themselves or pass by, also with other options for them. The client presses and confirms, unless a case
/// says otherwise.
/// </summary>
internal sealed class VaeEndangeredSuite : CompatSuite
{
    private const string ModId = "vanillaexpanded.vaeendandext";

    private const string Animal = "animal";

    private const string Release = "VAEE.ReleaseToRepopulate", Confirm = "Confirm", Cancel = "VAEE.Cancel";

    // An animal of the mod's list, one that eats ants, one that digs up fish, and one that is not the mod's.
    private const string Thylacine = "AEXP_Thylacine", Pangolin = "AEXP_Pangolin", Penguin = "AEXP_RockhopperPenguin", Husky = "Husky";

    // What the factions of these kinds think better of the colony once an animal is back in the wild.
    private const int Thanks = 2;

    private static readonly string[] Thankful = ["OutlanderCivil", "OutlanderRough", "TribeCivil", "TribeRough"];

    // Vanilla Expanded Framework's options for animal behaviours, and the one that only changes a label.
    private const string OptionsClass = "VEF.AnimalBehaviours.AnimalBehaviours_Mod", Digging = "flagDigWhenHungry", Lives = "flagResurrection";

    // How the options' labels in the settings window start.
    private static readonly string[] OptionLabels =
    [
        "Allow corpse decaying", "Allow digging when hungry", "Allows animals digging for things", "Allow animal particles",
        "Allow asexual", "Allow \"blink\"", "Allow animals building", "Allow animals recharging", "Allow animals' eggs",
        "Allow animals \"hovering\"", "Allow animals changing graphics", "Allows animals causing", "Allow health regeneration",
        "Allow animals to auto-resurrect", "Allow some animals to be untameable",
    ];

    // The longest an animal takes to the edge of the map, at a jog.
    private const int WalkTicks = 20_000;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vae-endangered",
        "Vanilla Animals Expanded - Endangered's release button and animals",
        [
            VanillaExpandedFramework,
            new(ModId, "Vanilla Animals Expanded - Endangered", "https://steamcommunity.com/sharedfiles/filedetails/?id=2366589898"),
            Compat,
        ],
        (h, c, t) => new VaeEndangeredSuite(h, c, t));

    public VaeEndangeredSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VAEE";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VAEE01", "Client releases an animal; it is wild at once and leaves the map, and the same factions are thankful in both games", ReleaseAsync),
            new("VAEE02", "Client presses the button and cancels; the animal stays the colony's in both games", CancelAsync),
            new("VAEE03", "Both players confirm for the same animal at the same time; it leaves once", () => AttributedAsync(BothReleaseAsync)),
            new("VAEE04", "Client joins again while a released animal walks away; it still leaves in both games",
                () => WithOrdinaryPauseAsync(RejoinAsync)),
            new("VAEE05", "The animal has left when the client confirms; nothing more happens in either game", () => AttributedAsync(LeftAsync)),
            new("VAEE06", "The animal has died when the client confirms; nothing happens in either game", () => AttributedAsync(DeadAsync)),
            new("VAEE07", "Only the client has the button on all animals; they release a husky in both games", AllAnimalsAsync),
            new("VAEE08", "A hungry pangolin eats ants; it is as full in both games", PangolinAsync),
            new("VAEE09", "A hungry rockhopper penguin digs up fish; the same fish in both games", PenguinAsync),
            new("VAEE10", "Rare animals pass by; the same ones in both games", PassingAsync),
            new("VAEE11", "The animal is walking away when the client confirms too; it leaves once in both games", () => AttributedAsync(WalkingAsync)),
            new("VAEE18", "The colony has sold the animal when the client confirms; the trader keeps it in both games", () => AttributedAsync(SoldAsync)),
            new("VAEE12", "Client switches all of the framework's animal options off and on during the game; both games' penguin obeys", OptionsAsync) { NeedsWindow = true },
            // Best effort: written from the framework's code for a game with Odyssey, and never run with it, as we have no
            // computer with that DLC. The first run with it may need corrections here.
            new("VAEE14", "Client stops and allows a trained animal's digging when hungry; it obeys in both games",
                () => ButtonAsync("DigWhenHungry", "VEF_DisableDigging", "VEF_EnableDigging", Penguin, food: 10), Dlc.Odyssey),
            new("VAEE15", "Client stops and allows a trained animal's digging at intervals; it obeys in both games",
                () => ButtonAsync("DigPeriodically", "VEF_DisableDigging", "VEF_EnableDigging"), Dlc.Odyssey),
            new("VAEE16", "Client stops and allows a trained animal's gas; it obeys in both games",
                () => ButtonAsync("GasProducer", "VEF_DisableGas", "VEF_EnableGas"), Dlc.Odyssey),
            new("VAEE17", "Client stops and allows a trained animal's decaying of corpses; it obeys in both games",
                () => ButtonAsync("CorpseDecayer", "VEF_DisableCorpseDecaying", "VEF_EnableCorpseDecaying"), Dlc.Odyssey),
            // Last, as the client's game keeps the options of its own file.
            new("VAEE13", "Client joins with digging switched off in their own settings; the penguin digs up the same fish in both games",
                () => WithOrdinaryPauseAsync(OwnOptionsAsync)),
        ];
    }

    private async Task<JsonNode> ReleaseAsync()
    {
        var before = await LayOutAsync(Thylacine);
        await AskAsync(client);
        await PickInDialog(client, Confirm);
        var released = await ReleasedAsync();
        return Evidence(("before", before), ("released", released), ("after", await GoneAsync(before)));
    }

    private async Task<JsonNode> CancelAsync()
    {
        var before = await LayOutAsync(Thylacine);
        await AskAsync(client);
        await PickInDialog(client, Cancel);
        await RunAsync(120);
        var after = await StateAsync("release");
        var animal = after["animal"];
        return Check(animal != null && (bool)animal["tame"]! && (string?)animal["area"] == (string?)before["animal"]!["area"]
            && (string?)animal["job"] != "AEXP_GotoTheWild" && Changes(before, after).All(c => c.Change == 0),
            "The animal did not stay as it was", ("before", before), ("after", after));
    }

    private async Task<JsonNode> BothReleaseAsync()
    {
        var before = await LayOutAsync(Thylacine);
        await AskAsync(client);
        await AskAsync(host);
        await host.EventAsync("hold commands", "commands_held", ct);
        await PickInDialog(client, Confirm);
        await PickInDialog(host, Confirm);
        JsonNode? waited = null;
        await Until(async () => (waited = (await host.EventAsync("held commands", "held_commands", ct))["waited"]?.DeepClone()) != null, 25,
            "The host's game did not go on");
        // The server decides whose command comes first.
        if (waited is not JsonArray order || !order.Select(w => (string?)w).Order().SequenceEqual(["other", "own"]))
        {
            throw new CaseFailure("The two players did not act at once: " + waited?.ToJsonString());
        }

        var released = await ReleasedAsync();
        return Evidence(("waited", waited), ("released", released), ("after", await GoneAsync(before)));
    }

    private async Task<JsonNode> RejoinAsync()
    {
        var before = await LayOutAsync(Thylacine);
        await AskAsync(client);
        await PickInDialog(client, Confirm);
        await ReleasedAsync();
        await RunAsync(60);
        var walking = await StateAsync("release", r => (string?)r["animal"]?["job"] == "AEXP_GotoTheWild");
        var join = await WarmJoinAsync();
        return Evidence(("before", before), ("walking", walking), ("join", join), ("after", await GoneAsync(before)));
    }

    private async Task<JsonNode> LeftAsync()
    {
        var before = await LayOutAsync(Thylacine);
        await AskAsync(client);
        await AskAsync(host);
        await PickInDialog(host, Confirm);
        await ReleasedAsync();
        var left = await GoneAsync(before);
        await PickInDialog(client, Confirm);
        await RunAsync(120);
        var after = await StateAsync("release");
        return Check(JsonNode.DeepEquals(left, after), "The second confirmation changed something", ("left", left), ("after", after));
    }

    // The second confirmation changes nothing, as the animal is no longer the colony's.
    private async Task<JsonNode> WalkingAsync()
    {
        var before = await LayOutAsync(Thylacine);
        await AskAsync(client);
        await AskAsync(host);
        await PickInDialog(host, Confirm);
        await RunAsync(60);
        var walking = await ReleasedAsync();
        await PickInDialog(client, Confirm);
        await RunAsync(60);
        var again = await ReleasedAsync();
        if ((string?)again["animal"]!["to"] != (string?)walking["animal"]!["to"])
        {
            throw new CaseFailure("The second confirmation sent the animal to another exit", Evidence(("walking", walking), ("again", again)));
        }

        return Evidence(("walking", walking), ("again", again), ("after", await GoneAsync(before)));
    }

    private async Task<JsonNode> DeadAsync()
    {
        await LayOutAsync(Thylacine);
        await AskAsync(client);
        await host.RequestAsync("kill animal", "animal_killed", [], ct);
        var dead = await StateAsync("release", r => r["animal"] == null && r["corpse"] != null);
        await PickInDialog(client, Confirm);
        await RunAsync(120);
        var after = await StateAsync("release");
        return Check(JsonNode.DeepEquals(dead, after), "The confirmation changed something", ("dead", dead), ("after", after));
    }

    // The trader is still on the map, so the animal is too.
    private async Task<JsonNode> SoldAsync()
    {
        await LayOutAsync(Thylacine);
        await AskAsync(client);
        var fired = await FireIncident(host, "TraderCaravanArrival");
        if ((bool?)fired["fired"] != true)
        {
            throw new CaseFailure("No trader came: " + fired.ToJsonString());
        }

        await host.RequestAsync("sell animal", "animal_sold", [], ct);
        var sold = await StateAsync("release", r => r["animal"]?["trader"] != null);
        await PickInDialog(client, Confirm);
        await RunAsync(120);
        var after = await StateAsync("release");
        var animal = after["animal"];
        return Check(animal != null && (string?)animal["trader"] == (string?)sold["animal"]!["trader"] && (string?)animal["job"] != "AEXP_GotoTheWild"
            && Changes(sold, after).All(c => c.Change == 0), "The confirmation took the animal from the trader", ("sold", sold), ("after", after));
    }

    // The option decides who sees the button, and is each player's own.
    private async Task<JsonNode> AllAnimalsAsync()
    {
        var before = await LayOutAsync(Husky);
        await AllAnimalsOptionAsync(true);
        try
        {
            await AskAsync(client);
        }
        finally
        {
            await AllAnimalsOptionAsync(false);
        }

        await PickInDialog(client, Confirm);
        var released = await ReleasedAsync();
        return Evidence(("before", before), ("released", released), ("after", await GoneAsync(before)));
    }

    private Task AllAnimalsOptionAsync(bool on)
    {
        return client.RequestAsync("set static", "set", new JsonObject
        {
            ["type"] = "VanillaAnimalsExpandedEndangered.VanillaAnimalsExpandedEndangeredMod", ["path"] = "settings.addBanishToAllAnimals",
            ["value"] = on ? "true" : "false",
        }, ct);
    }

    // It looks for ants every 250 ticks and eats for 1,000.
    private async Task<JsonNode> PangolinAsync()
    {
        const int hungry = 40;
        await LayOutAsync(Pangolin, hungry);
        await RunAsync(300);
        var eating = await StateAsync("animals", a => (string?)a["animals"]![0]!["job"] == "AEXP_IngestAnts");
        await RunAsync(1_100);
        var after = await StateAsync("animals");
        return Check((double)after["animals"]![0]!["food"]! > hungry / 100.0, "The pangolin is not fuller than before", ("eating", eating), ("after", after));
    }

    private async Task<JsonNode> PenguinAsync()
    {
        await LayOutAsync(Penguin, food: 10);
        return await DigAsync();
    }

    private async Task<JsonNode> DigAsync()
    {
        await RunAndStopAsync("fish dug", new JsonObject { ["within"] = 10_000 }, "Ultrafast");
        return await StateAsync("animals", a => a["fish"]!.AsArray().Count > 0);
    }

    private async Task<JsonNode> OptionsAsync()
    {
        await LayOutAsync(Penguin, food: 10);
        var off = await SwitchOptionsAsync(false);
        // A hungry one that may dig does so in its first ticks.
        await RunAsync(300);
        var idle = await StateAsync("animals");
        if (idle["fish"]!.AsArray().Count > 0)
        {
            throw new CaseFailure("The penguin digs though the option is off", Evidence(("off", off), ("idle", idle)));
        }

        var on = await SwitchOptionsAsync(true);
        return Evidence(("off", off), ("idle", idle), ("on", on), ("dug", await DigAsync()));
    }

    // Every option but the one for a label is the game's, so the host's game has the client's change too.
    private async Task<JsonNode> SwitchOptionsAsync(bool value)
    {
        await UseSettingsAsync(client, VanillaExpandedFramework.PackageId, OptionLabels.Select(l => (l, (JsonNode)value)).ToArray(),
            modClass: OptionsClass);
        // The change is a command, which a paused game runs too.
        return await OptionsStateAsync((name, onHost, onClient) => onClient == value && onHost == (name == Lives || value));
    }

    // The two games' options, once each is as it should be.
    private async Task<JsonNode> OptionsStateAsync(Func<string, bool, bool, bool> right)
    {
        JsonNode? options = null;
        string[] wrong = [];
        try
        {
            await Until(async () =>
            {
                var onHost = (await host.EventAsync("animal options", "animal_options", ct))["options"]!.AsObject();
                var onClient = (await client.EventAsync("animal options", "animal_options", ct))["options"]!.AsObject();
                options = Evidence(("host", onHost), ("client", onClient));
                wrong = onHost.Where(o => !right(o.Key, (bool)o.Value!, (bool)onClient[o.Key]!)).Select(o => o.Key).ToArray();
                return onHost.Count == OptionLabels.Length && wrong.Length == 0;
            }, 10, "The options are not as they should be");
        }
        catch (TimeoutException)
        {
            throw new CaseFailure("These options are not as they should be in the two games: " + string.Join(", ", wrong), options);
        }

        return options!;
    }

    private async Task<JsonNode> OwnOptionsAsync()
    {
        var file = VanillaExpandedFramework.PackageId + ":AnimalBehaviours_Mod";
        client.WriteModConfigs(new Dictionary<string, string> { [file] = OptionsFile(false) });
        try
        {
            var join = await WarmJoinAsync();
            await LayOutAsync(Penguin, food: 10);
            // The label's option shows that the client's game has read the file.
            await OptionsStateAsync((name, onHost, onClient) => name != Lives || (onHost && !onClient));
            var dug = await DigAsync();
            var options = await OptionsStateAsync((name, onHost, onClient) => onHost && onClient == (name != Lives));
            return Evidence(("join", join), ("dug", dug), ("options", options));
        }
        finally
        {
            client.WriteModConfigs(new Dictionary<string, string> { [file] = OptionsFile(true) });
        }
    }

    private static string OptionsFile(bool value)
    {
        return new XElement("SettingsBlock", new XElement("ModSettings", new XAttribute("Class", "VEF.AnimalBehaviours.AnimalBehaviours_Settings"),
            new XElement(Digging, value), new XElement(Lives, value))).ToString();
    }

    // The switch stays off only for an animal with the training, which is Odyssey's.
    private async Task<JsonNode> ButtonAsync(string behaviour, string stop, string allow, string kind = Husky, int food = 100)
    {
        await LayOutAsync(kind, food, behaviour);
        await PressLabel(client, Animal, stop);
        var off = await StateAsync("behaviour", b => !(bool)b["on"]!);
        // Each of these animals has a turn at least every 120 ticks.
        await RunAsync(1_200);
        var idle = await StateAsync("behaviour");
        if ((bool)idle["on"]! || (bool)idle["acted"]!)
        {
            throw new CaseFailure("The animal goes on though it was stopped", Evidence(("off", off), ("idle", idle)));
        }

        await PressLabel(client, Animal, allow);
        var on = await StateAsync("behaviour", b => (bool)b["on"]!);
        await RunAndStopAsync("animal acted", new JsonObject { ["within"] = 10_000 }, "Ultrafast");
        var acted = await StateAsync("behaviour", b => (bool)b["acted"]!);
        // A client that joins has the animal without the behaviour that the layout gave it, so it must not stay.
        await LayOutAsync(null);
        return Evidence(("off", off), ("idle", idle), ("on", on), ("acted", acted));
    }

    private async Task<JsonNode> PassingAsync()
    {
        await LayOutAsync(null);
        var fired = await FireIncident(host, "AEXP_ExtintAnimalsPasses");
        if ((bool?)fired["fired"] != true)
        {
            throw new CaseFailure("No animals came: " + fired.ToJsonString());
        }

        var came = await StateAsync("animals", a => a["animals"]!.AsArray().Count == 2 && a["letters"]!.AsArray().Count == 1);
        await RunAsync(600);
        var after = await StateAsync("animals", a => a["animals"]!.AsArray().All(x => (bool)x!["wild"]!));
        return Evidence(("came", came), ("after", after));
    }

    // Paused, with both players at the colony.
    private async Task<JsonNode> LayOutAsync(string? kind, int food = 100, string? behaviour = null)
    {
        await host.InvokeAsync("pause", ct);
        foreach (var peer in Peers)
        {
            await peer.RequestAsync("view", "view_requested", [], ct);
        }

        await WaitPair(p => p.All(v => (string?)v["view"] == "map"));
        await host.RequestAsync("animal layout", "animal_layout", new JsonObject { ["kind"] = kind, ["food"] = food, ["behaviour"] = behaviour }, ct);
        // The animal of the case before can look the same.
        await BothHaveAsync();
        return await StateAsync("release", r => (string?)r["animal"]?["kind"] == kind && (kind == null || (bool)r["animal"]!["tame"]!));
    }

    // Presses the button, which asks this player alone.
    private async Task AskAsync(Peer peer)
    {
        await PressLabel(peer, Animal, Release);
        if ((await OpenDialogs(peer)).Count != 1)
        {
            throw new CaseFailure($"The button did not ask the {peer.Role}");
        }
    }

    private Task<JsonNode> ReleasedAsync()
    {
        return StateAsync("release", r => r["animal"] is { } animal && !(bool)animal["tame"]! && animal["area"] == null
            && (string?)animal["job"] == "AEXP_GotoTheWild");
    }

    private async Task<JsonNode> GoneAsync(JsonNode before)
    {
        await RunAndStopAsync("gone", new JsonObject { ["thing"] = Animal, ["within"] = WalkTicks }, "Ultrafast");
        var after = await StateAsync("release", r => r["animal"] == null);
        var changes = Changes(before, after);
        if (after["corpse"] != null || changes.All(c => c.Change == 0) || changes.Any(c => c.Change != (Thankful.Contains(c.Def) ? Thanks : 0)))
        {
            throw new CaseFailure($"The thankful factions do not each think {Thanks} better of the colony, once", Evidence(("before", before), ("after", after)));
        }

        return after;
    }

    private static List<(string Def, int Change)> Changes(JsonNode before, JsonNode after)
    {
        return before["goodwill"]!.AsArray().Zip(after["goodwill"]!.AsArray(),
            (b, a) => ((string)b!["def"]!, (int)a!["value"]! - (int)b["value"]!)).ToList();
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
