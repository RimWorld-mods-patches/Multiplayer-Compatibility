using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LiveTests.Runner;

// TODO RIMW-314: nice to have with the next update of this suite: wait and pause in one request
// (RunUntilStoppedAsync). Don't run the suite only for this.
/// <summary>
/// Two colonies in one game, each with its own map, pawns and player: the host's, colony A, and one the client founds
/// after it joined, colony B. Compat keeps a mod's settings for each colony, so a pawn works by its own colony's on any
/// map. Shown with Destroy Item: colony A keeps the host's settings, and colony B turns instant destruction on. The
/// client's own settings file has it on too, so a game that used that file would show. An item has the hit points for
/// many of the job's 60-tick rounds, so the first round tells the two settings apart: it either destroys the item or
/// leaves it damaged.
/// </summary>
internal sealed class TwoColoniesSuite : CompatSuite
{
    private const string DestroyItem = "garwel.destroyitem";

    private const string ColonyB = "Live colony B";

    // The name of colony B's map for the fixtures, and of the starting pawn that does its work.
    private const string MapB = "B";
    private const string Founder = "colony b founder";

    // Colony A's worker, on its own map from the start.
    private const string WorkerA = "colony a worker";

    // What both colonies start with, the host's settings, and what colony B has after its player's change.
    private const string HostSettings = "destructionSpeed=1, instantDestruction=False, maxDestroyers=2";
    private const string InstantSettings = "destructionSpeed=1, instantDestruction=True, maxDestroyers=2";

    // Wall-clock seconds a case lets the workers reach their items at normal speed.
    private const int WorkSeconds = 180;

    // How long each case plays on at the end, for a difference to show as a desync.
    private const int TicksAfter = 300;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "two-colonies",
        "Two colonies with their own pawns and players each keep their own mod settings",
        [
            new(DestroyItem, "Destroy Item", "https://steamcommunity.com/sharedfiles/filedetails/?id=2423311270"),
            Compat,
        ],
        (h, c, t) => new TwoColoniesSuite(h, c, t),
        new Dictionary<string, string>
        {
            [DestroyItem + ":DestroyItemMod"] = new XElement("SettingsBlock",
                new XElement("ModSettings", new XAttribute("Class", "DestroyItem.Settings"),
                    new XElement("instantDestruction", "True"))).ToString(),
        });

    // Colony IDs: 0 until the suite knows them.
    private int _a, _b;

    public TwoColoniesSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "TC";

    protected override string[] CompatFor => [DestroyItem];

    protected override bool ResyncAfterFailure => true;

    public override async Task RunAsync()
    {
        await host.EventAsync("multifaction", "multifaction_armed", ct);
        await base.RunAsync();
    }

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("TC01", "Client founds a second colony with its own pawns and map; both peers have it, with the host's "
                + "settings",
                FoundAsync),
            new("TC02", "Client turns on Destroy Item's instant destruction in the window; on both peers its colony has "
                + "it and the host's does not",
                ChangeAsync),
            new("TC03", "A pawn of each colony works on its own map at the same time: colony B's starting pawn destroys "
                + "its item at once, colony A's does not",
                OwnMapsAsync),
            new("TC04", "Colony B's pawn on colony A's map destroys the item at once",
                () => OnOtherMapAsync("tc04", client, onB: false, instant: true)),
            new("TC05", "Colony A's pawn on colony B's map does not destroy the item at once",
                () => OnOtherMapAsync("tc05", host, onB: true, instant: false)),
            new("TC06", "Client rejoins and takes its colony back; both colonies keep their settings, and colony B's "
                + "starting pawn still destroys an item at once",
                RejoinAsync),
        ];
    }

    private async Task<JsonNode> FoundAsync()
    {
        await host.InvokeAsync("pause", ct);
        var before = await ColoniesAsync(host);
        var joined = await ColoniesAsync(client);
        if (((bool?)before["own"]!["multifaction"] != true) || ((bool?)joined["own"]!["multifaction"] != true)
            || ((bool?)joined["own"]!["spectator"] != true) || ((bool?)before["own"]!["spectator"] == true))
        {
            throw new CaseFailure("setup: wanted a game for several colonies, the host in its colony and the client a "
                + $"spectator: host {before["own"]!.ToJsonString()}, client {joined["own"]!.ToJsonString()}");
        }

        _a = (int)before["own"]!["colony"]!;
        await NoThreatsAsync();
        var asked = (JsonObject)(await client.RequestAsync("found colony", "colony_requested",
            new JsonObject { ["name"] = ColonyB }, ct, timeoutSeconds: 120)).DeepClone();
        // Each peer generates the map in a long event of its own, and the client then takes the colony.
        JsonObject own = [];
        await Until(async () =>
        {
            foreach (var peer in Peers)
            {
                if ((await peer.SnapshotAsync(ct))["long_event"] != null)
                {
                    return false;
                }
            }

            own = await ColoniesAsync(client);
            return ColonyId(own) is { } id && (int?)own["own"]!["colony"] == id && ColonyId(await ColoniesAsync(host)) == id;
        }, 300, "The client's new colony did not appear on both peers");
        _b = ColonyId(own)!.Value;
        await client.EventAsync("close opening text", "opening_text_closed", ct);
        await client.RequestAsync("name colony map", "map_named", new JsonObject { ["name"] = MapB }, ct);

        // The pawns land in drop pods.
        var pawns = asked["pawns"]!.AsArray().Count;
        var landed = await RunUntilAsync(r => Colonists(r, _b).Count() == pawns,
            "Colony B's starting pawns did not land");
        var shared = landed["shared"]!;
        var maps = shared["maps"]!.AsArray();
        var mapB = maps.Where(m => (int?)m!["colony"] == _b).Select(m => (int)m!["id"]!).ToList();
        if ((maps.Count != 2) || (mapB.Count != 1) || Colonists(landed, _b).Any(c => (int)c["map"]! != mapB[0]))
        {
            throw new CaseFailure("Wanted one map for each colony, with colony B's pawns on its own", shared.DeepClone());
        }

        RequireSettings(landed, HostSettings, HostSettings);
        await client.RequestAsync("name hauler", "hauler_named", new JsonObject { ["name"] = Founder }, ct);
        await host.RequestAsync("work off", "work_off", new JsonObject { ["work"] = "Hauling" }, ct);
        await WorkerAsync(host, WorkerA, null);
        return new JsonObject { ["founded"] = asked, ["colonies"] = await PlayOnAsync() };
    }

    private async Task<JsonNode> ChangeAsync()
    {
        await StartCaseAsync();
        var used = await TurnOnInstantAsync();
        return new JsonObject { ["set"] = used, ["colonies"] = await PlayOnAsync() };
    }

    // On its own too, whatever became of TC02.
    private async Task<JsonNode?> TurnOnInstantAsync()
    {
        JsonObject? used = null;
        if (SettingsOf(await ColoniesAsync(host), _b) != InstantSettings)
        {
            used = await UseSettingsAsync(client, DestroyItem, [("Instant destruction", true)]);
        }

        await WaitColoniesAsync(r => SettingsOf(r, _b) == InstantSettings, "Colony B's change did not reach both peers");
        RequireSettings(await WaitColoniesAsync(), HostSettings, InstantSettings);
        return used;
    }

    private async Task<JsonNode> OwnMapsAsync()
    {
        await StartCaseAsync();
        await TurnOnInstantAsync();
        const string itemA = "tc03 a log", itemB = "tc03 b log";
        await DropAsync(host, itemA, WorkerA);
        await DropAsync(client, itemB, Founder);
        await DesignateItemAsync(host, itemA, onB: false);
        await DesignateItemAsync(client, itemB, onB: true);
        return await DestroyAsync((itemA, WorkerA, false), (itemB, Founder, true));
    }

    // A new pawn of the asking player's colony on the other colony's map. Moving one there takes a caravan, which has
    // nothing to do with what is tested.
    private async Task<JsonNode> OnOtherMapAsync(string part, Peer owner, bool onB, bool instant)
    {
        await StartCaseAsync();
        await TurnOnInstantAsync();
        var item = part + " log";
        var worker = part + " worker";
        // The map's own pawns must leave the item alone. It is also forbidden for them.
        foreach (var peer in Peers)
        {
            await peer.RequestAsync("work off", "work_off", new JsonObject { ["work"] = "Hauling" }, ct);
        }

        await DropAsync(owner, item, onB ? Founder : WorkerA);
        await WorkerAsync(owner, worker, item);
        await DesignateItemAsync(owner, item, onB);
        return await DestroyAsync((item, worker, instant));
    }

    private async Task<JsonNode> RejoinAsync()
    {
        await StartCaseAsync();
        await TurnOnInstantAsync();
        var join = await WarmJoinAsync();
        var spectator = await ColoniesAsync(client);
        if ((bool?)spectator["own"]!["spectator"] != true)
        {
            throw new CaseFailure("The client did not come back as a spectator: " + spectator["own"]!.ToJsonString());
        }

        await StartCaseAsync();
        RequireSettings(await WaitColoniesAsync(), HostSettings, InstantSettings);
        const string item = "tc06 log";
        // Its work again, after TC04 and TC05 turned it off.
        await client.RequestAsync("name hauler", "hauler_named", new JsonObject { ["name"] = Founder }, ct);
        await DropAsync(client, item, Founder);
        await DesignateItemAsync(client, item, onB: true);
        return new JsonObject { ["join"] = join, ["destroy"] = await DestroyAsync((item, Founder, true)) };
    }

    // Pauses, and gives the client colony B if it is a spectator, as after any rejoin.
    private async Task StartCaseAsync()
    {
        if (_b == 0)
        {
            throw new CaseFailure("There is no second colony: TC01 did not found one");
        }

        await host.InvokeAsync("pause", ct);
        if ((int?)(await ColoniesAsync(client))["own"]!["colony"] != _b)
        {
            await client.RequestAsync("take colony", "colony_taken", new JsonObject { ["name"] = ColonyB }, ct);
            await Until(async () => (int?)(await ColoniesAsync(client))["own"]!["colony"] == _b, 20,
                "The client did not get its colony back");
        }

        await NoThreatsAsync();
    }

    // Again after every load: the harness then sets them for the active colony only.
    private async Task NoThreatsAsync()
    {
        foreach (var peer in Peers)
        {
            await peer.EventAsync("no threats", "no_threats", ct);
        }
    }

    private Task WorkerAsync(Peer owner, string name, string? near)
    {
        return owner.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = name, ["near"] = near, ["work"] = new JsonArray("Hauling"), ["only"] = true, ["joy"] = 1,
        }, ct);
    }

    private Task DropAsync(Peer owner, string name, string near)
    {
        return owner.RequestAsync("item for colony", "item_dropped",
            new JsonObject { ["name"] = name, ["def"] = "WoodLog", ["near"] = near }, ct);
    }

    // Designations are each colony's own, and a player places them on the map they view.
    private async Task DesignateItemAsync(Peer owner, string item, bool onB)
    {
        await owner.RequestAsync("view", "view_requested",
            onB ? new JsonObject { ["map"] = MapB } : new JsonObject(), ct);
        await Designate(owner, "DestroyItem.Designator_DestroyItem", at: item);
    }

    /// <summary>
    /// Runs both maps until each item was worked on, then checks whether its worker destroyed it at once. An item seen
    /// damaged was not destroyed at once, whatever becomes of it while the other item's worker is still on the way.
    /// </summary>
    private async Task<JsonNode> DestroyAsync(params (string Item, string Worker, bool Instant)[] works)
    {
        var start = await WaitColoniesAsync();
        var full = works.ToDictionary(w => w.Item, w => Health(start, w.Item)
            ?? throw new CaseFailure($"{w.Item} is not on a map: {start["shared"]!["items"]!.ToJsonString()}"));
        var destroyedBefore = works.ToDictionary(w => w.Worker, w => DestroyedBy(start, w.Worker));
        var damaged = new HashSet<string>();
        await RunUntilAsync(r =>
        {
            damaged.UnionWith(works.Where(w => Health(r, w.Item) is { } left && left < full[w.Item]).Select(w => w.Item));
            return works.All(w => damaged.Contains(w.Item) || (Health(r, w.Item) == null));
        }, "Not every item was worked on");
        var after = await WaitColoniesAsync();
        var evidence = new JsonObject
        {
            ["start"] = start["shared"]!["items"]!.DeepClone(), ["after"] = after["shared"]!.DeepClone(),
        };
        foreach (var (item, worker, instant) in works)
        {
            var left = Health(after, item);
            var destroyed = DestroyedBy(after, worker) - destroyedBefore[worker];
            var atOnce = (left == null) && !damaged.Contains(item) && (destroyed == 1);
            if (instant ? !atOnce : !damaged.Contains(item))
            {
                throw new CaseFailure($"Wanted {item} {(instant ? "" : "not ")}destroyed at once by {worker}: "
                    + $"{left?.ToString() ?? "none"} of {full[item]} hit points left, "
                    + $"{(damaged.Contains(item) ? "" : "not ")}seen damaged, {worker} destroyed {destroyed} items",
                    evidence);
            }
        }

        evidence["played_on"] = await PlayOnAsync();
        return evidence;
    }

    // Every case ends with both maps running on for a while, without a desync and equal at the end.
    private async Task<JsonNode> PlayOnAsync()
    {
        var ticks = MapTicks(await WaitColoniesAsync());
        await RunUntilAsync(r =>
        {
            var now = MapTicks(r);
            return ticks.All(t => now.GetValueOrDefault(t.Key) >= t.Value + TicksAfter);
        }, $"Both maps did not run {TicksAfter} ticks");
        return (await WaitColoniesAsync())["shared"]!.DeepClone();
    }

    private static Dictionary<int, int> MapTicks(JsonObject report)
    {
        return report["shared"]!["maps"]!.AsArray().ToDictionary(m => (int)m!["id"]!, m => (int)m!["ticks"]!);
    }

    // Runs the game until the host's report meets the condition, then pauses and returns a report equal on both peers.
    private async Task<JsonObject> RunUntilAsync(Func<JsonObject, bool> condition, string otherwise)
    {
        var deadline = DateTime.UtcNow.AddSeconds(WorkSeconds);
        await host.InvokeAsync("resume", ct);
        try
        {
            while (true)
            {
                // Fails at once on a desync.
                await WaitPair();
                var report = await ColoniesAsync(host);
                if (condition(report))
                {
                    break;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    throw new CaseFailure($"{otherwise} in {WorkSeconds} s", report["shared"]!.DeepClone());
                }

                await Task.Delay(250, ct);
            }
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }

        return await WaitColoniesAsync();
    }

    // Waits until the paused game is equal on both peers, colony by colony, and meets the condition.
    private async Task<JsonObject> WaitColoniesAsync(Func<JsonObject, bool>? condition = null, string? otherwise = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            await WaitPair(p => p.All(MultiplayerAcceptance.Paused), PauseGraceSeconds);
            var (onHost, onClient) = (await ColoniesAsync(host), await ColoniesAsync(client));
            var differences = Acceptance.Differences((JsonObject)onHost["shared"]!, (JsonObject)onClient["shared"]!,
                host.Role, client.Role);
            if ((differences.Count == 0) && (condition?.Invoke(onHost) != false))
            {
                return onHost;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new CaseFailure(differences.Count > 0
                    ? "Peers differ: " + string.Join("; ", differences.Take(10))
                    : otherwise ?? "The condition was not met",
                    new JsonObject { ["host"] = onHost, ["client"] = onClient });
            }

            await Task.Delay(500, ct);
        }
    }

    private async Task<JsonObject> ColoniesAsync(Peer peer)
    {
        return (JsonObject)(await peer.RequestAsync("colonies", "colonies", new JsonObject
        {
            ["settings"] = "DestroyItem.Settings",
            ["fields"] = new JsonArray("destructionSpeed", "instantDestruction", "maxDestroyers"),
        }, ct)).DeepClone();
    }

    private void RequireSettings(JsonObject report, string ofA, string ofB)
    {
        if ((SettingsOf(report, _a) != ofA) || (SettingsOf(report, _b) != ofB))
        {
            throw new CaseFailure($"Wanted colony A with {ofA} and colony B with {ofB}: A has {SettingsOf(report, _a)}, "
                + $"B has {SettingsOf(report, _b)}");
        }
    }

    private static string? SettingsOf(JsonObject report, int colony)
    {
        return (string?)report["shared"]!["settings"]![colony.ToString()];
    }

    private static int? ColonyId(JsonObject report)
    {
        return (int?)report["shared"]!["colonies"]!.AsArray().FirstOrDefault(c => (string?)c!["name"] == ColonyB)?["id"];
    }

    private static IEnumerable<JsonNode> Colonists(JsonObject report, int colony)
    {
        return report["shared"]!["colonists"]!.AsArray().Where(c => (int?)c!["colony"] == colony).Select(c => c!);
    }

    // Null once the item is gone.
    private static int? Health(JsonObject report, string item)
    {
        return (int?)report["shared"]!["items"]![item];
    }

    private static int DestroyedBy(JsonObject report, string pawn)
    {
        return (int?)report["shared"]!["destroyers"]![pawn] ?? 0;
    }
}
