using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// What the suites with vehicles share: a new vehicle on open ground for each case, alike on both peers, what the client
/// does with it, and the vehicle's state once the peers agree on it.
/// </summary>
internal abstract class VehicleSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    protected const double Tank = 80;

    // Vehicle Framework works out the world's costs in the background, and logs errors when its game is replaced meanwhile.
    protected override Task BeforeHostingAsync()
    {
        var request = new JsonObject { ["vehicle_world_ready"] = true };
        return Until(async () => (bool)(await host.RequestAsync("state", "state", request.DeepClone().AsObject(), ct))["vehicle_world_ready"]!,
            60, "Vehicle Framework did not finish the world's costs for vehicles");
    }

    protected async Task LookAtColonyAsync()
    {
        await host.RequestAsync("look at colony", "looking_at_colony", [], ct);
        await client.RequestAsync("look at colony", "looking_at_colony", [], ct);
    }

    protected async Task LayOutAsync(JsonObject layout)
    {
        // The game stops logging after 10000 messages, and with it the events the cases read. The suite is longer than that.
        foreach (var peer in new[] { host, client })
        {
            await peer.RequestAsync("renew log", "log_renewed", new JsonObject(), ct);
        }

        // Runs also after a case that failed on a map that has since closed.
        await LookAtColonyAsync();
        await host.InvokeAsync("pause", ct);
        layout["def"] ??= "VVE_Highwayman";
        var laidOut = await host.RequestAsync("vehicle layout", "vehicle_layout", layout, ct);
        // The host has it now, the client a moment later. Until then the client still has the vehicle of the case before.
        await WaitPeersAsync(new JsonObject { ["vehicle_laid_out"] = true }, [], r => (int?)r["state"]!["vehicle_laid_out"] == (int)laidOut["id"]!);
        await PeersAsync();
    }

    protected static JsonObject Crewed()
    {
        return new JsonObject { ["fuel"] = Tank, ["seated"] = new JsonObject { ["driver"] = "driver" } };
    }

    protected static JsonObject Stack(string name, string def, int count, int dx, int dz)
    {
        return new JsonObject { ["name"] = name, ["def"] = def, ["count"] = count, ["dx"] = dx, ["dz"] = dz };
    }

    protected async Task UseAsync(string action, JsonObject? with = null)
    {
        var request = with ?? [];
        request["do"] = action;
        await client.RequestAsync("use vehicle", "vehicle_used", request, ct);
    }

    protected async Task StartEngineAsync()
    {
        await UseAsync("engine");
        await PeersAsync(v => (bool)v["engine_on"]!);
    }

    protected async Task HitAsync()
    {
        await host.RequestAsync("hit vehicle", "vehicle_hit", new JsonObject { ["amount"] = 10 }, ct);
    }

    // The vehicle on both peers, once they agree on it and the condition holds.
    protected async Task<JsonObject> PeersAsync(Func<JsonObject, bool>? condition = null)
    {
        var pair = await WaitPeersAsync(VehicleRequest(), [], condition == null ? null : r => condition(State(r)));
        return State(pair[0]);
    }

    // Runs until the vehicle stands at an offset from where it was.
    protected Task RunToAsync(JsonObject from, int dx, int dz, string? speed = null)
    {
        var start = Coordinates(from);
        return RunAndStopAsync("vehicle stopped", new JsonObject { ["x"] = start[0] + dx, ["z"] = start[2] + dz }, speed);
    }

    // The vehicle is still on its way after it: a cell takes more ticks than the 14 that a stop can come late.
    protected Task RunOneCellAsync(JsonObject from)
    {
        return RunAndStopAsync("vehicle at", new JsonObject { ["x"] = Coordinates(from)[0] + 1 });
    }

    protected Task RunForAsync(int ticks, string? speed = null)
    {
        return RunAndStopAsync("ticks", new JsonObject { ["count"] = ticks }, speed);
    }

    protected static JsonObject VehicleRequest() => new() { ["vehicle"] = true };

    protected static JsonObject State(JsonObject report) => report["state"]!["vehicle"]!.DeepClone().AsObject();

    protected static string? Cell(JsonNode vehicle) => (string?)vehicle["cell"];

    // A cell reads "(x, 0, z)".
    protected static string CellFrom(JsonNode vehicle, int dx, int dz)
    {
        var parts = Coordinates(vehicle);
        return $"({parts[0] + dx}, {parts[1]}, {parts[2] + dz})";
    }

    protected static int[] Coordinates(JsonNode vehicle) => Cell(vehicle)!.Trim('(', ')').Split(',').Select(int.Parse).ToArray();

    protected static int Facing(JsonNode vehicle) => (int)vehicle["facing"]!;

    protected static double Health(JsonNode vehicle) => (double)vehicle["health"]!;

    protected static int Aboard(JsonNode vehicle) => vehicle["seats"]!.AsObject().Sum(s => s.Value!.AsArray().Count);

    protected static bool Sits(JsonNode vehicle, string seat, string pawn) => vehicle["seats"]![seat]!.AsArray().Any(p => (string?)p == pawn);

    protected static int Cargo(JsonNode vehicle, string def) => (int?)vehicle["cargo"]![def] ?? 0;

    protected static int Ground(JsonNode vehicle, string def) => (int?)vehicle["ground"]![def] ?? 0;

    protected static int ToLoad(JsonNode vehicle, string thing) =>
        vehicle["to_load"]!.AsArray().Where(t => (string?)t!["thing"] == thing).Sum(t => (int)t!["count"]!);

    protected static JsonObject Evidence(params (string Name, JsonNode Value)[] parts)
    {
        return new JsonObject(parts.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)p.Value.DeepClone())));
    }

    protected static JsonNode Check(bool passed, string failure, params (string Name, JsonNode Value)[] parts)
    {
        var evidence = Evidence(parts);
        return passed ? evidence : throw new CaseFailure(failure + ": " + parts[^1].Value.ToJsonString(), evidence);
    }
}
