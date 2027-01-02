using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Vanilla Plants Expanded - More Plants: its aquatic, sandy and flower garden zones, and its two plants with a random
/// outcome. The client draws the zones and uses their buttons.
/// </summary>
internal sealed class VpeMorePlantsSuite : CompatSuite
{
    private const string ModId = "vanillaexpanded.vplantsemore";

    private const string Aquatic = "Aquatic", Sandy = "Sandy", Garden = "FlowerGarden";

    private const string Sow = "CommandAllowSow", Cut = "CommandAllowCut";

    private const string Rose = "Plant_Rose", Weed = "Plant_Potato";

    // Each peanut plant seeds each of the eight cells around it with a chance of 25%, and each pepper turns yellow with one
    // of 25%. So none at all comes less than once in 90,000 runs.
    private const int Peppers = 40;

    // A plant's long tick comes every 2,000 ticks.
    private const int LongTick = 2_000;

    // The longest a colonist next to the garden takes for a few cells.
    private const int GardenTicks = 10_000;

    private static readonly string[] Kinds = [Aquatic, Sandy, Garden];

    private static readonly Dictionary<string, (string Default, string Other)> Crops = new()
    {
        [Aquatic] = ("VCE_Taro", "VCE_Watercress"), [Sandy] = ("VCE_ButternutSquash", "VCE_Melon"), [Garden] = (Rose, "VCE_Tulip"),
    };

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vpe-more-plants",
        "Vanilla Plants Expanded - More Plants' growing zones and random plants",
        [
            VanillaExpandedFramework,
            new("vanillaexpanded.vplantse", "Vanilla Plants Expanded", "https://steamcommunity.com/sharedfiles/filedetails/?id=2134308522"),
            new(ModId, "Vanilla Plants Expanded - More Plants", "https://steamcommunity.com/sharedfiles/filedetails/?id=2748889667"),
            Compat,
        ],
        (h, c, t) => new VpeMorePlantsSuite(h, c, t));

    public VpeMorePlantsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VPEMP";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VPEMP01", "Client switches sowing of an aquatic zone off and on; the zone next to it stays as it was", () => SwitchAsync(Aquatic, Sow)),
            new("VPEMP02", "Client switches cutting of an aquatic zone off and on; the zone next to it stays as it was", () => SwitchAsync(Aquatic, Cut)),
            new("VPEMP03", "Client switches sowing of a sandy zone off and on; the zone next to it stays as it was", () => SwitchAsync(Sandy, Sow)),
            new("VPEMP04", "Client switches cutting of a sandy zone off and on; the zone next to it stays as it was", () => SwitchAsync(Sandy, Cut)),
            new("VPEMP05", "Client switches sowing of a flower garden off and on; the zone next to it stays as it was", () => SwitchAsync(Garden, Sow)),
            new("VPEMP06", "Client switches cutting of a flower garden off and on; the zone next to it stays as it was", () => SwitchAsync(Garden, Cut)),
            new("VPEMP07", "Client expands a zone of each kind and chooses another crop; a save and reload keeps both and the switches", CropAsync),
            new("VPEMP08", "Client forbids sowing, then cutting, in a flower garden; the gardener obeys in both games", GardenerAsync),
            new("VPEMP09", "Client joins again and draws a zone of each kind, which has the same color in both games", ColorAfterJoinAsync),
            new("VPEMP10", "Peanut plants seed the cells around them; the same cells in both games", PeanutsAsync),
            new("VPEMP11", "Ripe bell peppers turn yellow; the same ones in both games", PeppersAsync),
        ];
    }

    private async Task<JsonNode> SwitchAsync(string kind, string command)
    {
        await LayOutAsync();
        await DrawAsync(kind, 0);
        await DrawAsync(kind, 1);
        var drawn = await ZonesAsync(kind, z => z.Count == 2 && z.All(x => IsNew(x!, kind)));
        await PressAsync(kind, command);
        var off = await ZonesAsync(kind, z => Switched(z, drawn, command, on: false));
        await PressAsync(kind, command);
        var on = await ZonesAsync(kind, z => Switched(z, drawn, command, on: true));
        return Evidence(("drawn", drawn), ("off", off), ("on", on));
    }

    // Only the pressed switch of the first zone differs from what was drawn.
    private static bool Switched(JsonArray now, JsonArray drawn, string command, bool on)
    {
        var expected = drawn.DeepClone().AsArray();
        expected[0]![command == Sow ? "sow" : "cut"] = on;
        return JsonNode.DeepEquals(expected, now);
    }

    private async Task<JsonNode> CropAsync()
    {
        await LayOutAsync();
        foreach (var kind in Kinds)
        {
            await DrawAsync(kind, 0);
            await ZonesAsync(kind, z => z.Count == 1 && IsNew(z[0]!, kind));
            await DrawAsync(kind, 1, from: 0);
            await PressAsync(kind, "crop", Crops[kind].Other);
        }

        // Another switch off in each kind, so that a value of one cannot stand in for another.
        await PressAsync(Aquatic, Sow);
        await PressAsync(Sandy, Cut);
        await PressAsync(Garden, Sow);
        var before = await StateAsync("zones", s => Kinds.All(k => s[k]!.AsArray() is { Count: 1 } zones && (int)zones[0]!["cells"]! == 2
            && (string?)zones[0]!["crop"] == Crops[k].Other && (bool)zones[0]!["sow"]! == (k == Sandy) && (bool)zones[0]!["cut"]! == (k != Sandy)));
        await SaveReloadKeeps();
        var after = await StateAsync("zones");
        return Check(JsonNode.DeepEquals(before, after), "The save and reload changed a zone", ("before", before), ("after", after));
    }

    // The garden has four cells, and a potato plant stands on the third.
    private async Task<JsonNode> GardenerAsync()
    {
        const int cells = 4, weed = 2;
        await LayOutAsync();
        await DrawAsync(Garden, 0);
        await ZonesAsync(Garden, z => z.Count == 1);
        for (var column = 1; column < cells; column++)
        {
            await DrawAsync(Garden, column, from: 0);
            var covered = column + 1;
            await ZonesAsync(Garden, z => z.Count == 1 && (int)z[0]!["cells"]! == covered);
        }

        await PressAsync(Garden, Sow);
        await PressAsync(Garden, Cut);
        await ZonesAsync(Garden, z => !(bool)z[0]!["sow"]! && !(bool)z[0]!["cut"]!);
        await host.RequestAsync("garden layout", "garden_layout", new JsonObject { ["weed"] = weed }, ct);
        await StateAsync("site_plants", p => Count(p, Weed) == 1);
        await RunAsync(1_500);
        var forbidden = await StateAsync("site_plants");
        if (forbidden.AsArray().Count != 1)
        {
            throw new CaseFailure("The gardener worked in the garden in both games, where the client had forbidden it", forbidden);
        }

        await PressAsync(Garden, Sow);
        await ZonesAsync(Garden, z => (bool)z[0]!["sow"]!);
        await SownAsync(cells - 1);
        // Time to cut the potato too, if anyone would.
        await RunAsync(1_500);
        var sown = await StateAsync("site_plants");
        if (Count(sown, Weed) != 1 || Count(sown, Rose) != cells - 1)
        {
            throw new CaseFailure("The gardener did not sow around the potato plant, which the client had forbidden to cut", sown);
        }

        await PressAsync(Garden, Cut);
        await ZonesAsync(Garden, z => (bool)z[0]!["cut"]!);
        await SownAsync(cells);
        var cut = await StateAsync("site_plants", p => Count(p, Weed) == 0 && Count(p, Rose) == cells);
        return Evidence(("forbidden", forbidden), ("sown", sown), ("cut", cut));
    }

    private Task SownAsync(int count)
    {
        return RunAndStopAsync("sown", new JsonObject { ["def"] = Rose, ["count"] = count, ["within"] = GardenTicks }, "Ultrafast");
    }

    // The client's new game counts the colors from the start. The host's must not be there by chance: the mod has five
    // colors for each kind.
    private async Task<JsonNode> ColorAfterJoinAsync()
    {
        await LayOutAsync();
        var columns = new Dictionary<string, int>();
        foreach (var kind in Kinds)
        {
            var column = 0;
            do
            {
                await DrawAsync(kind, column);
                column++;
                var count = column;
                await ZonesAsync(kind, z => z.Count == count);
            }
            while (column < 3 && (int)(await NextColorsAsync(host))[kind]! == 0);
            columns[kind] = column;
        }

        var next = await NextColorsAsync(host);
        if (Kinds.Any(k => (int)next[k]! == 0))
        {
            throw new CaseFailure("The host's next colors are the first ones, so the case shows nothing", next);
        }

        var join = await WarmJoinAsync();
        foreach (var kind in Kinds)
        {
            await DrawAsync(kind, columns[kind]);
        }

        var zones = await StateAsync("zones", s => Kinds.All(k => s[k]!.AsArray().Count == columns[k] + 1));
        return Evidence(("next_before", next), ("join", join), ("zones", zones));
    }

    private async Task<JsonNode> PeanutsAsync()
    {
        await StartAsync();
        var placed = await host.RequestAsync("place peanuts", "peanuts_placed", [], ct);
        var plants = (int)placed["peanuts"]!;
        var after = await StateAsync("site_plants", p => Count(p, "VCE_Peanut") == plants);
        var seeded = Count(after, "VCE_PeanutSecondary");
        return Check(seeded > 0 && seeded < 8 * plants, $"{plants} peanut plants seeded {seeded} cells", ("after", after));
    }

    private async Task<JsonNode> PeppersAsync()
    {
        await StartAsync();
        await host.RequestAsync("place peppers", "peppers_placed", new JsonObject { ["count"] = Peppers }, ct);
        await StateAsync("site_plants", p => Count(p, "VCE_BellPepper") == Peppers);
        await RunAsync(LongTick + 60);
        var after = await StateAsync("site_plants");
        var yellow = Count(after, "VCE_YellowBellPepper");
        return Check(yellow > 0 && Count(after, "VCE_BellPepper") == Peppers - yellow, $"{yellow} of {Peppers} peppers turned yellow",
            ("after", after));
    }

    private async Task LayOutAsync()
    {
        await StartAsync();
        await host.RequestAsync("zone ground", "zone_ground", [], ct);
        // Without a zone from the case before, the state is the same as before the request.
        await BothHaveAsync();
        await StateAsync("zones", s => Kinds.All(k => s[k]!.AsArray().Count == 0));
    }

    private Task DrawAsync(string kind, int column, int? from = null)
    {
        var request = new JsonObject { ["kind"] = kind, ["column"] = column };
        if (from != null)
        {
            request["from"] = from;
        }

        return client.RequestAsync("draw zone", "zone_drawn", request, ct);
    }

    private Task PressAsync(string kind, string command, string? plant = null)
    {
        return client.RequestAsync("zone button", "zone_button",
            new JsonObject { ["kind"] = kind, ["column"] = 0, ["command"] = command, ["plant"] = plant }, ct);
    }

    private Task<JsonObject> NextColorsAsync(Peer peer)
    {
        return peer.RequestAsync("next zone colors", "next_zone_colors", [], ct);
    }

    private static bool IsNew(JsonNode zone, string kind)
    {
        return (int)zone["cells"]! == 1 && (bool)zone["sow"]! && (bool)zone["cut"]! && (string?)zone["crop"] == Crops[kind].Default;
    }

    private static int Count(JsonNode plants, string def)
    {
        return plants.AsArray().Count(p => (string?)p!["def"] == def);
    }

    private async Task<JsonArray> ZonesAsync(string kind, Func<JsonArray, bool> condition)
    {
        return (await StateAsync("zones", s => condition(s[kind]!.AsArray())))[kind]!.DeepClone().AsArray();
    }

    // Paused, with both players at the colony.
    private async Task StartAsync()
    {
        await host.InvokeAsync("pause", ct);
        foreach (var peer in Peers)
        {
            await peer.RequestAsync("view", "view_requested", [], ct);
        }

        await WaitPair(p => p.All(v => (string?)v["view"] == "map"));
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
