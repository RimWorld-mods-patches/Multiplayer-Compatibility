using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-319: nice to have with the next update of this suite: wait and pause in one request
// (RunAndStopAsync). Don't run the suite only for this.
/// <summary>
/// Vanilla Furniture Expanded - Farming. Its scarecrow frightens small animals nearby every 600 ticks, and a button makes
/// it frighten tame ones too, which compat syncs. Its sprinkler helps the plants around it once a day, and in the same
/// tick throws drops of water with random speeds, but only in the game of a player who views that map: compat keeps
/// those random numbers out of the shared ones. The client alone presses, chooses and looks elsewhere; the host only
/// lays a case out, except where the case says otherwise.
/// </summary>
internal sealed class VfeFarmingSuite : CompatSuite
{
    private const string ModId = "vanillaexpanded.vfefarming";

    private const string TameHare = "tame hare";

    private const string WildHare = "wild hare";

    private const string MapB = "B";

    // The scarecrow frightens animals this often.
    private const int Pulse = 600;

    // What the sprinkler adds to a plant's growth. A plant grows by itself in the meantime, well below half of this.
    private const double Boost = 0.04;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vfe-farming",
        "Vanilla Furniture Expanded - Farming's scarecrow, sprinkler and planter box",
        [
            VanillaExpandedFramework,
            new(ModId, "Vanilla Furniture Expanded - Farming", "https://steamcommunity.com/sharedfiles/filedetails/?id=1957158779"),
            Compat,
        ],
        (h, c, t) => new VfeFarmingSuite(h, c, t));

    // The second map is saved in the host's game, so a warm join after a failed case keeps it.
    private int? _mapB;

    public VfeFarmingSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VFEF";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VFEF01", "A new scarecrow frightens a wild hare and leaves a tame one alone, on both peers", NewScarecrowAsync),
            new("VFEF02", "Client makes the scarecrow frighten tame animals; the tame hare flees on both peers", SwitchOnAsync),
            new("VFEF03", "Client switches that off again; only the wild hare flees", SwitchOffAsync),
            new("VFEF04", "Save/reload with the button on; the hares do the same on both peers, and the client's button "
                + "still works", ReloadAsync),
            new("VFEF05", "The sprinkler runs with the client's camera in a far corner of the map; the plants in its reach "
                + "grow alike", () => SprinkleAsync(hostOnB: false, clientOnB: false)) { NeedsWindow = true },
            new("VFEF06", "The sprinkler runs on map A while the client views map B", () => SprinkleAsync(hostOnB: false, clientOnB: true)),
            new("VFEF07", "The sprinkler runs on map A, which the client views, while the host views map B",
                () => SprinkleAsync(hostOnB: true, clientOnB: false)),
            new("VFEF08", "Client chooses a crop for the planter box; a colonist sows it on both peers", PlanterAsync),
        ];
    }

    private async Task<JsonNode> NewScarecrowAsync()
    {
        await NewSiteAsync();
        return await PulseAsync(buttonOn: false, tameFlees: false);
    }

    private async Task<JsonNode> SwitchOnAsync()
    {
        await NewSiteAsync();
        await PressAsync(on: true);
        return await PulseAsync(buttonOn: true, tameFlees: true);
    }

    private async Task<JsonNode> SwitchOffAsync()
    {
        await NewSiteAsync();
        await PressAsync(on: true);
        await PressAsync(on: false);
        return await PulseAsync(buttonOn: false, tameFlees: false);
    }

    private async Task<JsonNode> ReloadAsync()
    {
        await NewSiteAsync();
        await PressAsync(on: true);
        var reload = await SaveReloadKeeps(("scarecrow", "shouldScare"));
        // The mod saves what the button shows, not what the scarecrow goes by, so after any load the button is on and
        // tame animals are left alone, in single player too. The case records that and asks only that the peers agree.
        var loaded = await PulseAsync(buttonOn: true, tameFlees: null);
        await PressAsync(on: false);
        await PressAsync(on: true);
        return new JsonObject
        {
            ["reload"] = reload, ["loaded"] = loaded, ["pressed_twice"] = await PulseAsync(buttonOn: true, tameFlees: true),
        };
    }

    private static bool FledHaresMoved(JsonNode now, JsonNode placed)
    {
        return new[] { WildHare, TameHare }.All(h => !Fled(now, h) || (string?)now["hares"]![h] != (string?)placed["hares"]![h]);
    }

    private async Task NewSiteAsync()
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("scarecrow layout", "scarecrow_layout", new JsonObject(), ct);
        await BothHaveAsync();
        await WaitInspect(i => Spawned(i, "scarecrow"));
    }

    // The button changes what the scarecrow goes by along with what it shows.
    private async Task PressAsync(bool on)
    {
        await PressLabel(client, "scarecrow", "VFEF_ScarecrowGizmo");
        await WaitPeersAsync(ScarecrowRequest(), [],
            r => (bool)Scarecrow(r)["button_on"]! == on && (bool)Scarecrow(r)["scares_tame"]! == on);
    }

    /// <summary>
    /// Places the hares next to the scarecrow and runs until it has frightened the wild one, which shows that it was at
    /// work, then compares who fled, when and where to. With <paramref name="tameFlees"/> null either is fine for the
    /// tame one.
    /// </summary>
    private async Task<JsonNode> PulseAsync(bool buttonOn, bool? tameFlees)
    {
        await host.RequestAsync("place hares", "hares_placed", new JsonObject(), ct);
        var placed = await WaitPeersAsync(ScarecrowRequest(), [],
            r => Hare(r, TameHare) != null && Hare(r, WildHare) != null && Scarecrow(r)["scared"]!.AsArray().Count == 0);
        var start = (int)placed[0]["state"]!["tick"]!;
        // A frightened hare is on its cell for some ticks more.
        await RunAsync(ScarecrowRequest(), s => (Fled(s["scarecrow"]!, WildHare) && FledHaresMoved(s["scarecrow"]!, Scarecrow(placed[0])))
            || (int)s["tick"]! > start + (2 * Pulse));
        var after = await WaitPeersAsync(ScarecrowRequest(), []);
        var evidence = new JsonObject { ["placed"] = Arr(placed), ["after"] = Arr(after) };
        var state = Scarecrow(after[0]);
        if (!Fled(state, WildHare) || Hare(after[0], WildHare) == Hare(placed[0], WildHare))
        {
            throw new CaseFailure("The scarecrow did not frighten the wild hare, so the case shows nothing", evidence);
        }

        if ((bool)state["button_on"]! != buttonOn)
        {
            throw new CaseFailure($"The scarecrow's button is {(buttonOn ? "off" : "on")} on both peers", evidence);
        }

        // Both hares wait on their cell until frightened.
        var fled = Fled(state, TameHare);
        var moved = Hare(after[0], TameHare) != Hare(placed[0], TameHare);
        if (fled != moved)
        {
            throw new CaseFailure($"The tame hare {(fled ? "was frightened but stayed" : "moved without being frightened")}", evidence);
        }

        return tameFlees == null || fled == tameFlees
            ? evidence
            : throw new CaseFailure($"The tame hare {(fled ? "fled" : "stayed")} on both peers", evidence);
    }

    private async Task<JsonNode> SprinkleAsync(bool hostOnB, bool clientOnB)
    {
        await host.InvokeAsync("pause", ct);
        if (_mapB == null)
        {
            var made = await host.RequestAsync("new map", "map_created", new JsonObject { ["name"] = MapB }, ct, 180);
            _mapB = (int)made["id"]!;
            await BothHaveAsync(180);
        }

        await ViewBothAsync(hostOnB, clientOnB);
        var layout = await host.RequestAsync("sprinkler layout", "sprinkler_layout", new JsonObject(), ct);
        await BothHaveAsync();
        await WaitInspect(i => Spawned(i, "sprinkler"));
        var before = await WaitPeersAsync(SprinklerRequest(), []);
        if (!hostOnB && !clientOnB)
        {
            await host.RequestAsync("camera", "camera_moved", new JsonObject { ["at"] = "sprinkler" }, ct);
            await client.RequestAsync("camera", "camera_moved", new JsonObject { ["corner"] = true }, ct);
        }

        var start = (int)before[0]["state"]!["tick"]!;
        // The sprinkler throws water for 500 ticks; the peers are compared well after that too.
        await RunAsync(SprinklerRequest(), s => (int)s["tick"]! >= start + 1200);
        var after = await WaitPeersAsync(SprinklerRequest(), []);
        var drops = new[] { await DropsAsync(host), await DropsAsync(client) };
        var evidence = new JsonObject
        {
            ["layout"] = layout.DeepClone(), ["before"] = Arr(before), ["after"] = Arr(after),
            ["host_drops"] = drops[0], ["client_drops"] = drops[1],
        };
        RequireBoost(before[0], after[0], evidence);
        // What makes the case: only a player who views the map gets the drops, and with them the random numbers.
        return drops[0] > 0 == !hostOnB && drops[1] > 0 == !clientOnB
            ? evidence
            : throw new CaseFailure($"The host saw {drops[0]} drops of water and the client {drops[1]}, though "
                + $"{(hostOnB ? "the host" : clientOnB ? "the client" : "neither")} viewed another map", evidence);
    }

    // The crops in reach grew by what the sprinkler adds, once; the crop out of reach and the tree did not.
    private static void RequireBoost(JsonObject before, JsonObject after, JsonObject evidence)
    {
        if (!(bool)Sprinkler(after)["powered"]!)
        {
            throw new CaseFailure("The sprinkler has no power, so it cannot run", evidence);
        }

        foreach (var (plant, boosted) in new[] { ("near plant", true), ("edge plant", true), ("tree", false), ("far plant", false) })
        {
            var from = (double?)Sprinkler(before)["growth"]![plant];
            var to = (double?)Sprinkler(after)["growth"]![plant];
            var least = boosted ? Boost : 0;
            if (!(to - from >= least - 0.0001 && to - from < least + (Boost / 2)))
            {
                throw new CaseFailure($"The {plant} grew from {from} to {to} on both peers; the sprinkler should have added "
                    + $"{(boosted ? Boost.ToString(System.Globalization.CultureInfo.InvariantCulture) : "nothing")}", evidence);
            }
        }
    }

    // The choice goes through Multiplayer's own sync of the game's crop button, here on the mod's class of planter.
    private async Task<JsonNode> PlanterAsync()
    {
        const string crop = "Plant_Rice";
        await host.InvokeAsync("pause", ct);
        await ViewBothAsync(hostOnB: false, clientOnB: false);
        await host.RequestAsync("planter layout", "planter_layout", new JsonObject(), ct);
        await BothHaveAsync();
        var before = await WaitPeersAsync(PlanterRequest(), []);
        if ((string?)Planter(before[0])["crop"] == crop || Planter(before[0])["plants"]!.AsArray().Count > 0)
        {
            throw new CaseFailure($"The new planter already grows {crop} or holds plants", Arr(before));
        }

        var chosen = await client.RequestAsync("choose crop", "crop_chosen", new JsonObject { ["thing"] = "planter", ["plant"] = crop }, ct);
        await WaitPeersAsync(PlanterRequest(), [], r => (string?)Planter(r)["crop"] == crop);
        await RunAsync(PlanterRequest(), s => s["planter"]!["plants"]!.AsArray().Count >= 2);
        var after = await WaitPeersAsync(PlanterRequest(), [],
            r => Planter(r)["plants"]!.AsArray() is { Count: >= 2 } plants && plants.All(p => (string?)p!["def"] == crop));
        return new JsonObject { ["before"] = Arr(before), ["chosen"] = chosen.DeepClone(), ["after"] = Arr(after) };
    }

    // Multiplayer stops a desynced game, so the wait then ends by its timeout; the failure names the desync instead.
    private async Task RunAsync(JsonObject state, Func<JsonObject, bool> condition)
    {
        try
        {
            await RunUntilStateAsync(state, condition, timeoutSeconds: 90);
        }
        catch (CaseFailure)
        {
            await WaitPair();
            throw;
        }
    }

    private async Task<int> DropsAsync(Peer peer)
    {
        return (int)(await peer.RequestAsync("state", "state", new JsonObject { ["water_drops"] = true }, ct))["water_drops"]!;
    }

    // Each case sets both views itself, so none has to put them back, which could hide why it failed.
    private async Task ViewBothAsync(bool hostOnB, bool clientOnB)
    {
        await ViewAsync(host, hostOnB);
        await ViewAsync(client, clientOnB);
        await WaitPair(p => OnB(p[0]) == hostOnB && OnB(p[1]) == clientOnB);
    }

    private Task ViewAsync(Peer peer, bool onB)
    {
        return peer.RequestAsync("view", "view_requested", onB ? new JsonObject { ["map"] = MapB } : new JsonObject(), ct);
    }

    private bool OnB(JsonObject snapshot) => _mapB != null && (int?)snapshot["current_map"] == _mapB;

    private static JsonObject ScarecrowRequest() => new() { ["scarecrow"] = true };

    private static JsonObject SprinklerRequest() => new() { ["sprinkler"] = true };

    private static JsonObject PlanterRequest() => new() { ["planter"] = true };

    private static JsonNode Scarecrow(JsonObject report) => report["state"]!["scarecrow"]!;

    private static JsonNode Sprinkler(JsonObject report) => report["state"]!["sprinkler"]!;

    private static JsonNode Planter(JsonObject report) => report["state"]!["planter"]!;

    private static string? Hare(JsonObject report, string name) => (string?)Scarecrow(report)["hares"]?[name];

    private static bool Fled(JsonNode scarecrow, string hare)
    {
        return scarecrow["scared"]!.AsArray().Any(s => (string?)s!["animal"] == hare);
    }
}
