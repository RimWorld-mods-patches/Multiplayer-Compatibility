using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-301: nice to have with the next update of this suite: wait and pause in one request
// (RunAndStopAsync). Don't run the suite only for this.
/// <summary>
/// Dubs Mint Minimap: a player's own window over the map. Compat registers its ping with Multiplayer, so every player sees
/// it; the window, its settings and its alerts stay each player's own.
/// </summary>
internal sealed class DubsMintMinimapSuite : CompatSuite
{
    private const string ModId = "dubwise.dubsmintminimap";

    private const string MapB = "B";

    // The mod's checkboxes are clicked by the label drawn last, and it draws a row's own label after the click. So each of
    // these names the row above: a click switches the attack alerts, and the fires.
    private const string AlertsRow = "row Coordinates";

    private const string FiresRow = "row Attack Alerts";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "dubs-mint-minimap",
        "Dubs Mint Minimap's shared ping, and what stays each player's own",
        [
            new(ModId, "Dubs Mint Minimap", "https://steamcommunity.com/sharedfiles/filedetails/?id=1662119905"),
            Compat,
        ],
        (h, c, t) => new DubsMintMinimapSuite(h, c, t));

    public DubsMintMinimapSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "DMMM";

    protected override string[] CompatFor => [ModId];

    // Multiplayer's default for a host. It then compares the settings files of a joining player, but not this mod's.
    protected override ConfigSync JoinConfigs => ConfigSync.Accept;

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("DMMM01", "Client closes the minimap, opens it and turns its locator on; the host's window and the game are unchanged",
                WindowAsync) { NeedsWindow = true },
            new("DMMM02", "Client changes the minimap's settings; the host's are unchanged, and the client keeps them when they join again",
                SettingsAsync) { NeedsWindow = true },
            new("DMMM03", "Client pings with the minimap's button; both players see it at that cell", () => PingAsync("ping")) { NeedsWindow = true },
            new("DMMM04", "Client pings with the key; both players see it at the cell under the mouse",
                () => PingAsync("ping key")) { NeedsWindow = true },
            new("DMMM05", "Client turns attack alerts on and an enemy shoots; only the client is alerted, and the peers stay alike",
                AlertAsync) { NeedsWindow = true },
            new("DMMM06", "Client pings on a second map while the host looks at the first; it is on the second map for both",
                SecondMapAsync) { NeedsWindow = true },
        ];
    }

    private async Task<JsonNode> WindowAsync()
    {
        await LayOutAsync();
        var before = await MinimapsAsync();
        await UseAsync("toggle");
        var closed = await MinimapsAsync(c => !(bool)c["open"]!);
        await UseAsync("toggle");
        await MinimapsAsync(c => (bool)c["open"]!);
        await UseAsync("locator");
        await RunForAsync(300);
        var after = await MinimapsAsync(c => (bool)c["locator"]!);
        var pings = await PingsAsync(0);
        return Check((bool)before[0]["open"]! && JsonNode.DeepEquals(before[0], closed[0]) && JsonNode.DeepEquals(before[0], after[0]),
            "The host's minimap changed", ("before", Arr(before)), ("closed", Arr(closed)), ("after", Arr(after)), ("pings", pings));
    }

    private async Task<JsonNode> SettingsAsync()
    {
        await LayOutAsync();
        var before = await MinimapsAsync();
        var fires = (bool)before[1]["fires"]!;
        await UseSettingsAsync(client, ModId, [(FiresRow, true)]);
        return await WithCleanup(async () =>
        {
            await RunForAsync(120);
            var changed = await MinimapsAsync(c => (bool)c["fires"]! != fires);
            var join = await LeaveAndJoinAsync();
            var joined = await MinimapsAsync();
            return Check(JsonNode.DeepEquals(before[0], changed[0]) && (bool)joined[1]["fires"]! != fires
                    && (bool)joined[0]["fires"]! == fires && join["differing"]!.AsArray().Count == 0,
                "The host's settings changed, or the client's were not kept",
                ("before", Arr(before)), ("changed", Arr(changed)), ("join", join), ("joined", Arr(joined)));
        }, () => UseSettingsAsync(client, ModId, [(FiresRow, true)]));
    }

    private async Task<JsonNode> PingAsync(string action)
    {
        await LayOutAsync();
        var used = await UseAsync(action, 7, -3);
        var pings = await PingsAsync(1);
        await RunForAsync(300);
        var after = await PingsAsync(1);
        return Check((string?)pings[0]!["cell"] == (string?)used["cell"] && (int)pings[0]!["map"]! == 0 && !(bool)pings[0]!["alert"]!,
            "The ping is not where the client put it", ("used", used), ("pings", pings), ("after", after));
    }

    // The alert appears only for the player who wants it, and must not make the games differ.
    private async Task<JsonNode> AlertAsync()
    {
        await UseSettingsAsync(client, ModId, [(AlertsRow, true)]);
        return await WithCleanup(async () =>
        {
            await LayOutAsync(shooter: true);
            var before = await MinimapsAsync(c => (bool)c["attack_alerts"]!);
            await RunForAsync(600);
            var host = await PeerPingsAsync(this.host);
            var client = await PeerPingsAsync(this.client);
            await RunForAsync(300);
            var after = await WaitPeersAsync(new JsonObject { ["shooting"] = true }, []);
            return Check(!(bool)before[0]["attack_alerts"]! && host.Count == 0 && client.Count == 1 && (bool)client[0]!["alert"]!,
                "The alert did not come to the client alone",
                ("before", Arr(before)), ("host", host), ("client", client), ("after", Arr(after)));
        }, () => UseSettingsAsync(client, ModId, [(AlertsRow, true)]));
    }

    private async Task<JsonNode> SecondMapAsync()
    {
        await LayOutAsync();
        await host.RequestAsync("new map", "map_created", new JsonObject { ["name"] = MapB }, ct, 180);
        await BothHaveAsync(180);
        await client.RequestAsync("view", "view_requested", new JsonObject { ["map"] = MapB }, ct);
        await WaitPair(p => (string?)p[1]["view"] == "map" && (int?)p[1]["current_map"] != (int?)p[0]["current_map"]);
        await MinimapsAsync(c => (bool)c["open"]!);
        var used = await UseAsync("ping", 7, -3);
        var pings = await PingsAsync(1);
        await RunForAsync(120);
        return Check((int)used["map"]! == 1 && (int)pings[0]!["map"]! == 1 && (string?)pings[0]!["cell"] == (string?)used["cell"],
            "The ping is not on the map the client looks at", ("used", used), ("pings", pings));
    }

    // The client leaves the game and joins again. The answer has the mods whose settings files Multiplayer finds different.
    private async Task<JsonNode> LeaveAndJoinAsync()
    {
        await client.EventAsync("disconnect", "disconnected", ct);
        await Until(async () => ((await host.SnapshotAsync(ct))["players"] as JsonArray)?.Count == 1, 60,
            "The host still lists the client after it disconnected");
        // A fresh join point, which Multiplayer does not make in a game that stands still.
        await host.EventAsync("arm reload", "reload_armed", ct);
        await host.InvokeAsync("save reload", ct);
        await Until(async () => await host.SnapshotAsync(ct) is var v
            && (bool?)v["reload_reconstructed"] == true && (bool?)v["connected"] == true, 90, "The host made no join point");
        var configs = await client.RequestAsync("join", "join_configs", new JsonObject { ["configs"] = "decline" }, ct, 60);
        await WaitPair();
        return configs.DeepClone();
    }

    private async Task LayOutAsync(bool shooter = false)
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("minimap layout", "minimap_layout", new JsonObject { ["shooter"] = shooter }, ct);
        await BothHaveAsync();
        await PingsAsync(0);
    }

    private async Task<JsonObject> UseAsync(string action, int dx = 0, int dz = 0)
    {
        var request = new JsonObject { ["action"] = action, ["dx"] = dx, ["dz"] = dz };
        return (await client.RequestAsync("use minimap", "minimap_used", request, ct)).DeepClone().AsObject();
    }

    // The pings both peers have shown since the layout, once there are this many.
    private async Task<JsonArray> PingsAsync(int count)
    {
        var pair = await WaitPeersAsync(new JsonObject { ["pings"] = true }, [], r => r["state"]!["pings"]!.AsArray().Count == count);
        return pair[0]["state"]!["pings"]!.DeepClone().AsArray();
    }

    private async Task<JsonArray> PeerPingsAsync(Peer peer)
    {
        return (await peer.RequestAsync("state", "state", new JsonObject { ["pings"] = true }, ct))["pings"]!.DeepClone().AsArray();
    }

    // Each player's own minimap, host first, once the client's is as asked. They may differ, so they are not compared.
    private async Task<JsonObject[]> MinimapsAsync(Func<JsonObject, bool>? condition = null)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var pair = new JsonObject[2];
            for (var i = 0; i < 2; i++)
            {
                var report = await (i == 0 ? host : client).RequestAsync("state", "state", new JsonObject { ["minimap"] = true }, ct);
                pair[i] = report["minimap"]!.DeepClone().AsObject();
            }

            if (condition == null || condition(pair[1]))
            {
                return pair;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new CaseFailure("The client's minimap is not as asked: " + pair[1].ToJsonString(), Arr(pair));
            }

            await Task.Delay(300, ct);
        }
    }

    private async Task RunForAsync(int ticks)
    {
        var start = (int)(await host.RequestAsync("state", "state", new JsonObject { ["pings"] = true }, ct))["tick"]!;
        await RunUntilStateAsync(new JsonObject { ["pings"] = true }, r => (int)r["tick"]! >= start + ticks);
        await WaitPair();
    }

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
