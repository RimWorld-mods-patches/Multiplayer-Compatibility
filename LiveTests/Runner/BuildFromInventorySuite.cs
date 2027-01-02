using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-297: nice to have with the next update of this suite: wait and pause in one request
// (RunAndStopAsync). Don't run the suite only for this.
/// <summary>
/// Build From Inventory: colonists deliver construction materials from their own and other colonists' inventories.
/// On 1.7 vanilla's GenConstruct.CanGetResources_NewTemp turns such a delivery down before the mod's patch runs; compat
/// asks the mod's inventory check there too. The mod keeps a map component that caches, per tick, whether a faction's
/// pawns hold an item, and clears it only at the end of the tick; a right-click menu built between ticks would fill it on
/// one peer, so a delivery job searched in the next tick could see stale availability on that peer only. Compat counts
/// without the cache from the interface.
/// </summary>
internal sealed class BuildFromInventorySuite : CompatSuite
{
    // A steel wall costs 5 steel.
    private const int WallSteel = 5;

    private const string Carrier = "carrier";

    private const string Builder = "builder";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "build-from-inventory",
        "Build From Inventory deliveries from colonists' inventories",
        [
            new("memegoddess.buildfrominventory", "Build From Inventory - Continued",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=3534185281"),
            Compat,
        ],
        (h, c, t) => new BuildFromInventorySuite(h, c, t));

    public BuildFromInventorySuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "BFI";

    protected override string[] CompatFor => ["memegoddess.buildfrominventory"];

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            // A failed case ends the suite, so the delivery case, which the mod's 1.7 build can fail on its own, comes last.
            new("BFI02", "Client right-clicks a blueprint with a builder selected; a colonist picks the steel up as the builder "
                + "looks for a delivery job, and the jobs agree", RightClickThenPickUpAsync),
            new("BFI01", "A steel wall blueprint whose only steel is in a colonist's inventory is delivered on both peers alike",
                DeliverFromInventoryAsync),
        ];
    }

    private async Task<JsonNode> DeliverFromInventoryAsync()
    {
        await RemoveAllAsync("Steel");
        await PlaceBlueprintAsync("wall", "Wall", "Steel");
        await host.RequestAsync("give", "given", new JsonObject { ["to"] = Carrier, ["def"] = "Steel", ["count"] = WallSteel }, ct);
        string[] counted = ["Frame_Wall", "Wall", "Steel"];
        var before = await WaitInspect(i => Spawned(i, "wall") && (Count(i, "counts", "Steel") == 0), counted);
        var built = Count(before[0], "counts", "Frame_Wall") + Count(before[0], "counts", "Wall");

        // Delivering to a blueprint replaces it with a frame, which takes the steel; a builder may finish the wall too.
        JsonObject[] running;
        try
        {
            running = await RunUntil(i => !Spawned(i, "wall") && ((Count(i, "counts", "Frame_Wall") + Count(i, "counts", "Wall")) == (built + 1)),
                counted, timeoutSeconds: 120);
        }
        catch (TimeoutException)
        {
            // Paused, the peers must still agree; then the failure is the mod's, alike on both.
            var stuck = await WaitInspect(count: counted);
            throw new CaseFailure($"No colonist delivered the {Carrier}'s steel in 120 s on either peer: wall is still a blueprint "
                + $"(spawned {Spawned(stuck[0], "wall")}), Frame_Wall {Count(stuck[0], "counts", "Frame_Wall")}, "
                + $"colonists {stuck[0]["colonists"]?.ToJsonString()}");
        }

        var paused = await WaitInspect(count: counted);
        return new JsonObject { ["before"] = Arr(before), ["running"] = Arr(running), ["paused"] = Arr(paused) };
    }

    // The menu runs vanilla's delivery work giver on the client only, which the mod patches. The steel is forbidden on
    // the ground, so vanilla counts none available and the mod asks its cache whether an inventory holds some: none
    // does yet. Picking it up in the same tick changes that answer on both peers, but the client's cache keeps the old
    // one until the tick ends.
    private async Task<JsonNode> RightClickThenPickUpAsync()
    {
        await NameBuilderAsync(Carrier, 0);
        await NameBuilderAsync(Builder, 1);
        await RemoveAllAsync("Steel");
        await SpawnForbidden(("steel", "Steel"));
        await PlaceBlueprintAsync("wall2", "Wall", "Steel");
        var jobs = new JsonObject { ["jobs"] = new JsonArray(Builder, Carrier) };
        var before = await WaitState(jobs);

        await Select(client, Builder);
        var menu = await OpenRightClickMenu(client, "wall2");
        await host.RequestAsync("pick up and deliver", "delivering",
            new JsonObject { ["carrier"] = Carrier, ["item"] = "steel", ["builder"] = Builder, ["to"] = "wall2" }, ct);
        var after = await WaitStatesAgreeAsync(jobs, i => !Spawned(i, "steel"));
        return new JsonObject { ["before"] = Arr(before), ["menu"] = menu.DeepClone(), ["after"] = Arr(after) };
    }

    // Compares the state groups as soon as the condition holds on both peers' named things, before Multiplayer's own
    // desync check can stop the session, so a difference is reported by the entry that differs.
    private async Task<JsonObject[]> WaitStatesAgreeAsync(JsonObject request, Func<JsonObject, bool> condition)
    {
        await WaitInspect(condition, allowRunning: true);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        var looks = new Looks();
        while (true)
        {
            var pair = new[]
            {
                await host.RequestAsync("state", "state", (JsonObject)request.DeepClone(), ct),
                await client.RequestAsync("state", "state", (JsonObject)request.DeepClone(), ct),
            };
            var differences = Acceptance.Differences(pair[0], pair[1], host.Role, client.Role);
            if (differences.Count == 0)
            {
                await WaitPair();
                return pair;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new CaseFailure("Peers differ: " + string.Join("; ", differences.Take(10)));
            }

            await looks.NextAsync(ct);
        }
    }

    private async Task NameBuilderAsync(string name, int index)
    {
        await host.RequestAsync("name builder", "named", new JsonObject { ["name"] = name, ["index"] = index }, ct);
        await WaitInspect(i => i["things"]?[name] is not null);
    }

    private async Task RemoveAllAsync(string def)
    {
        await host.RequestAsync("remove all", "removed", new JsonObject { ["def"] = def }, ct);
    }

    private async Task PlaceBlueprintAsync(string name, string def, string stuff)
    {
        await host.RequestAsync("blueprint", "placed", new JsonObject { ["name"] = name, ["def"] = def, ["stuff"] = stuff }, ct);
        await WaitInspect(i => Spawned(i, name));
    }
}
