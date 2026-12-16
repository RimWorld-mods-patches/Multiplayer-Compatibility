using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// TD Find Lib's auto-refresh, as Ctrl F starts it from its list: a game component remakes each registered search every
/// 60 ticks, inside the game tick, on the peer that registered it only. A search reads needs, health and stats, the
/// last through stat and room caches, so a refresh on one peer can make that peer's simulation drift. Permanent
/// refreshers are saved with the game; compat fixes TD Find Lib's save of them, which kept none. The suite records
/// desync traces, so a desync names the diverging frame.
/// </summary>
internal sealed class FindLibRefreshSuite : CompatSuite
{
    // A day, run fast.
    private const int DayTicks = 60000;

    private const string Speed = "Ultrafast";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "find-lib-refresh",
        "Continuous Ctrl F searches on one peer do not desync the game",
        [
            new("memegoddess.tdsbugfixes", "TDS Bug Fixes - Continued",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3529433984"),
            new("memegoddess.tdfindlib", "TD Find Lib - Continued",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3529443295"),
            new("memegoddess.ctrlf", "Ctrl F - Continued",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3529520961"),
            Compat,
        ],
        (h, c, t) => new FindLibRefreshSuite(h, c, t));

    private bool _colony;

    public FindLibRefreshSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "TDF";

    protected override string[] CompatFor => ["memegoddess.tdfindlib"];

    protected override bool ResyncAfterFailure => true;

    protected override bool DesyncTraces => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("TDF01", "The client refreshes searches over needs, health and rooms continuously while the colony works a day",
                () => AttributedAsync(ClientRefreshAsync)),
            new("TDF02", "The host saves with permanent refreshers, the client joins again and both run them",
                () => AttributedAsync(PermanentAsync)),
        ];
    }

    private async Task<JsonNode> ClientRefreshAsync()
    {
        await ColonyAsync();
        var started = await client.RequestAsync("ctrlf refresh", "ctrlf_refresh", new JsonObject(), ct);
        var hostBefore = await host.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var start = (int)(await host.SnapshotAsync(ct))["game_tick"]!;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var ran = await RunPairUntil(p => p.All(s => (int?)s["game_tick"] >= (start + DayTicks)), timeoutSeconds: 2400, speed: Speed);
        var seconds = (int)clock.Elapsed.TotalSeconds;
        var clientAfter = await client.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var hostAfter = await host.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var evidence = new JsonObject
        {
            ["started"] = started.DeepClone(),
            ["host_before"] = hostBefore.DeepClone(),
            ["client_after"] = clientAfter.DeepClone(),
            ["host_after"] = hostAfter.DeepClone(),
            ["ran"] = Arr(ran),
            ["day_real_seconds"] = seconds,
        };

        // The case means something only if the client's searches kept remaking in the tick and the host had none.
        var refreshers = clientAfter["refreshers"] as JsonArray ?? [];
        var stale = refreshers.Where(r => (int?)r?["last_remake_tick"] < (start + DayTicks - 120)).Select(r => (string?)r?["name"]).ToList();
        if (refreshers.Count != 3 || stale.Count > 0 || (hostAfter["refreshers"] as JsonArray)?.Count != 0)
        {
            throw new CaseFailure($"The refresh did not run as set up: client refreshers {refreshers.ToJsonString()}, "
                + $"host {hostAfter["refreshers"]?.ToJsonString()}", evidence);
        }

        return evidence;
    }

    private async Task<JsonNode> PermanentAsync()
    {
        await ColonyAsync();
        var started = await host.RequestAsync("ctrlf refresh", "ctrlf_refresh", new JsonObject { ["permanent"] = true }, ct);
        var permanent = (started["refreshers"] as JsonArray ?? []).Count(r => (bool?)r?["permanent"] == true);
        if (permanent != 3)
        {
            throw new CaseFailure($"The host has {permanent} permanent refreshers, not 3: {started.ToJsonString()}");
        }

        // The join saves the host's game and loads it on both peers.
        var offsets = Peers.ToDictionary(p => p, LogLength);
        var join = await WarmJoinAsync();
        var hostAfter = await host.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var clientAfter = await client.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var start = (int)(await host.SnapshotAsync(ct))["game_tick"]!;
        var ran = await RunPairUntil(p => p.All(s => (int?)s["game_tick"] >= (start + 5000)), timeoutSeconds: 300, speed: Speed);
        var hostRan = await host.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var clientRan = await client.RequestAsync("ctrlf state", "ctrlf_state", new JsonObject(), ct);
        var evidence = new JsonObject
        {
            ["started"] = started.DeepClone(),
            ["join"] = join,
            ["host_after_join"] = hostAfter.DeepClone(),
            ["client_after_join"] = clientAfter.DeepClone(),
            ["ran"] = Arr(ran),
            ["host_ran"] = hostRan.DeepClone(),
            ["client_ran"] = clientRan.DeepClone(),
        };

        // Without compat the save logs an error per refresher, for its tag, and both peers load none.
        var errors = Peers.SelectMany(p => NewErrors(p, offsets[p]).Select(e => $"[{p.Role}] {e}")).ToList();
        if (errors.Count > 0)
        {
            throw new CaseFailure($"{errors.Count} error(s) from the join on: " + string.Join(" | ", errors.Take(3)),
                evidence);
        }

        foreach (var (role, after) in new[] { ("host", hostAfter), ("client", clientAfter) })
        {
            var kept = (after["refreshers"] as JsonArray ?? []).Count(r => (bool?)r?["permanent"] == true);
            if (kept != permanent)
            {
                throw new CaseFailure(
                    $"After the join the {role} has {kept} permanent refreshers, not the {permanent} the host saved",
                    evidence);
            }
        }

        // Each refresher remakes its search every 60 ticks on both peers. Both view the same map, so their results
        // match.
        var end = Math.Min((int)hostRan["tick"]!, (int)clientRan["tick"]!);
        var hostRows = Rows(hostRan);
        var clientRows = Rows(clientRan);
        foreach (var (name, row) in hostRows)
        {
            if (!clientRows.TryGetValue(name, out var other))
            {
                throw new CaseFailure($"The client has no refresher {name} after the run", evidence);
            }

            var stale = new[] { ("host", row), ("client", other) }
                .Where(r => (int?)r.Item2["last_remake_tick"] < end - 120)
                .Select(r => r.Item1)
                .ToList();
            if (stale.Count > 0)
            {
                throw new CaseFailure($"Refresher {name} stopped remaking on the {string.Join(" and ", stale)}",
                    evidence);
            }

            if ((int?)row["results"] != (int?)other["results"])
            {
                throw new CaseFailure(
                    $"Refresher {name} finds {row["results"]} things on the host and {other["results"]} on the client",
                    evidence);
            }
        }

        return evidence;
    }

    private static Dictionary<string, JsonNode> Rows(JsonNode state)
    {
        return (state["refreshers"] as JsonArray ?? [])
            .Where(r => r != null)
            .ToDictionary(r => (string)r!["name"]!, r => r!);
    }

    private static long LogLength(Peer peer)
    {
        return File.Exists(peer.LogPath) ? new FileInfo(peer.LogPath).Length : 0;
    }

    private static IEnumerable<string> NewErrors(Peer peer, long offset)
    {
        if (!File.Exists(peer.LogPath))
        {
            return [];
        }

        using var stream = new FileStream(peer.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        stream.Seek(Math.Min(offset, stream.Length), SeekOrigin.Begin);
        using var reader = new StreamReader(stream);
        return Acceptance.LoggedErrors(reader.ReadToEnd(), []).ToList();
    }

    // Beds, whose surgery factor reads their room, and goods to haul, once per run.
    private async Task ColonyAsync()
    {
        if (_colony)
        {
            return;
        }

        await Spawn(("tdf bed a", "Bed"), ("tdf bed b", "Bed"), ("tdf steel", "Steel"), ("tdf wood", "WoodLog"));
        _colony = true;
    }
}
