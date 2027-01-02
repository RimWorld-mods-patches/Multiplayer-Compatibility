using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-305: nice to have with the next update of this suite: wait and pause in one request
// (RunAndStopAsync). Don't run the suite only for this.
/// <summary>
/// Pick Up And Haul: a colonist takes several stacks into its inventory and unloads them at a stockpile, instead of
/// carrying one stack at a time. Three things in it could split the peers. Its haul menu reads the map's shared list of
/// things to haul on the clicking peer alone, and the game breaks ties between equally near things by that list's order.
/// The order it unloads in decides which cell each stack gets. And its settings, which each player has their own of,
/// decide in the tick what goes into an inventory. The client alone acts in every case, and the host only lays it out.
/// </summary>
internal sealed class PickUpAndHaulSuite : CompatSuite
{
    private const string Hauler = "hauler";

    private const string ModId = "mehni.pickupandhaul";

    // The only slider in the mod's settings window, which has no label: the free inventory space a colonist needs, in percent.
    private const string FreeSpaceSlider = "slider 1";

    private const string AllowCorpses = "Allow putting corpses into inventory";

    // Three stacks west of the hauler, of which two are of one def and do not stack, and the stockpile is east of it.
    private static readonly HaulItem[] KnivesAndSteel =
    [
        new("far knife", "MeleeWeapon_Knife", 1, -12, 1),
        new("near knife", "MeleeWeapon_Knife", 1, -8, -1),
        new("steel", "Steel", 10, -10, 0),
    ];

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "pick-up-and-haul",
        "Pick Up And Haul's inventory hauling, unloading, haul menu and settings",
        [
            new(ModId, "Pick Up And Haul", "https://steamcommunity.com/sharedfiles/filedetails/?id=1279012058",
                AnyGameVersion: true),
            Compat,
        ],
        (h, c, t) => new PickUpAndHaulSuite(h, c, t));

    public PickUpAndHaulSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    private sealed record HaulItem(string Name, string? Def, int Count, int Dx, int Dz, string? Kind = null);

    protected override string Prefix => "PUAH";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("PUAH01", "Client opens the haul menu and closes it; the shared list of things to haul keeps its order on "
                + "both peers, and the stacks are hauled alike", MenuKeepsOrderAsync),
            new("PUAH02", "Client allows two knives and a stack of steel; a colonist unloads them in the same order, on "
                + "the same cells of both peers", UnloadOrderAsync),
            new("PUAH03", "Client orders a haul from the menu; the colonist takes that thing first, then others with it",
                OrderedHaulAsync),
            new("PUAH04", "Client allows more steel than a colonist can carry; the stack splits, and all of it is stored",
                OverCapacityAsync),
            new("PUAH05", "Client drops a hauled thing from the Gear tab while the colonist holds more; all of it is stored",
                GearTabDropAsync),
            new("PUAH06", "Client drafts and undrafts a colonist who holds hauled things; they are still unloaded",
                DraftAsync),
            new("PUAH07", "Client rejoins while a colonist holds hauled things in inventory and hands; both peers unload "
                + "them alike", RejoinAsync),
            // Last: without synced settings the peers part here.
            new("PUAH08", "Client changes the free space a colonist needs and allows corpses; both peers haul by the new "
                + "settings", SettingsAsync) { NeedsWindow = true },
        ];
    }

    private async Task<JsonNode> MenuKeepsOrderAsync()
    {
        // Two pairs are equally near the hauler. The client allows them from the farthest to the nearest, so the list
        // starts in another order than the mod's, by distance.
        HaulItem[] items =
        [
            new("cloth", "Cloth", 10, -13, 0), new("steel", "Steel", 10, -9, 2), new("wood", "WoodLog", 10, -9, -2),
            new("far knife", "MeleeWeapon_Knife", 1, -6, 3), new("near knife", "MeleeWeapon_Knife", 1, -6, -3),
        ];
        await LayOutAsync(items);
        await AllowAsync(items);
        var request = new JsonObject
        {
            ["haulables"] = new JsonObject { ["pawn"] = Hauler }, ["jobs"] = new JsonArray(Hauler),
        };
        var before = await WaitPeersAsync(request, []);
        var order = before[0]["state"]!["haulables"]!.AsArray();
        var distances = order.Select(t => (int)t!["distance"]!).ToList();
        if (order.Count != items.Length || distances.Zip(distances.Skip(1)).All(d => d.First <= d.Second))
        {
            throw new CaseFailure("The case cannot show a sorted list: before the menu the list must hold the "
                + $"{items.Length} stacks with a farther one before a nearer one, but it is {order.ToJsonString()}", Arr(before));
        }

        await Select(client, Hauler);
        var menu = await OpenRightClickMenu(client, "wood");
        var evidence = new JsonObject { ["before"] = Arr(before), ["menu"] = menu.DeepClone() };
        if (menu["keys"]!.AsArray().All(k => (string?)k?.ToString() is not { } key || !key.StartsWith("PrioritizeGeneric", StringComparison.Ordinal)))
        {
            throw new CaseFailure($"The client's menu offers no hauling: {menu["options"]?.ToJsonString()}", evidence);
        }

        // Read at once, and not waited for: nothing that puts the order right again later may hide a change.
        foreach (var peer in Peers)
        {
            var after = await peer.RequestAsync("state", "state", (JsonObject)request.DeepClone(), ct);
            evidence["after_" + peer.Role] = after.DeepClone();
            foreach (var group in new[] { "haulables", "jobs" })
            {
                if (!JsonNode.DeepEquals(before[0]["state"]![group], after[group]))
                {
                    throw new CaseFailure($"The menu the client closed changed {group} on the {peer.Role}: "
                        + $"{before[0]["state"]![group]?.ToJsonString()} -> {after[group]?.ToJsonString()}", evidence);
                }
            }
        }

        evidence["stored"] = await StoreAllAsync(items);
        return evidence;
    }

    private async Task<JsonNode> UnloadOrderAsync()
    {
        await LayOutAsync(KnivesAndSteel);
        await AllowAsync(KnivesAndSteel);
        var stored = await StoreAllAsync(KnivesAndSteel);
        RequireHeld(stored, 3);
        return stored;
    }

    private async Task<JsonNode> OrderedHaulAsync()
    {
        await LayOutAsync(KnivesAndSteel);
        await AllowAsync(KnivesAndSteel);
        await Select(client, Hauler);
        // The farthest: left alone, the colonist starts with the nearest.
        var order = await RightClick(client, "far knife", "PrioritizeGeneric");
        var stored = await StoreAllAsync(KnivesAndSteel);
        RequireHeld(stored, 2);
        var first = PickedUp(stored).First();
        var clicked = await IdOfAsync("far knife");
        if ((int)first["id"]! != clicked)
        {
            throw new CaseFailure($"The colonist did not take the far knife ({clicked}) first: {first.ToJsonString()}", stored);
        }

        return new JsonObject { ["order"] = order.DeepClone(), ["stored"] = stored };
    }

    private async Task<JsonNode> OverCapacityAsync()
    {
        // 37.5 kg; a colonist carries 35 kg with its clothes.
        HaulItem[] items = [new("steel", "Steel", 75, -10, 0)];
        await LayOutAsync(items);
        await AllowAsync(items);
        var stored = await StoreAllAsync(items);
        var picked = PickedUp(stored).Select(p => (int)p["count"]!).FirstOrDefault();
        if (picked is <= 0 or >= 75)
        {
            throw new CaseFailure($"The stack did not split: the colonist took {picked} of 75 steel into its inventory", stored);
        }

        return stored;
    }

    private async Task<JsonNode> GearTabDropAsync()
    {
        var held = await HoldAsync(KnivesAndSteel, h => Inventory(h) >= 2);
        // A knife is never split or merged, so it keeps its ID; the near one is picked up first.
        var knife = await IdOfAsync("near knife");
        if (held[0]["state"]!["hauling"]!["inventory"]!.AsArray().All(t => (int)t!["id"]! != knife))
        {
            throw new CaseFailure("The colonist does not hold the near knife", Arr(held));
        }

        await Invoke(client, "RimWorld.ITab_Pawn_Gear", "InterfaceDrop", ["near knife"], select: Hauler, newInstance: true);
        var dropped = await WaitPeersAsync(HaulingRequest(), [],
            r => r["state"]!["hauling"]!["loose"]!.AsArray().Any(t => (int)t!["id"]! == knife) && Inventory(r["state"]!) >= 1);
        return new JsonObject
        {
            ["held"] = Arr(held), ["dropped"] = Arr(dropped), ["stored"] = await StoreAllAsync(KnivesAndSteel),
        };
    }

    private async Task<JsonNode> DraftAsync()
    {
        var held = await HoldAsync(KnivesAndSteel, h => Inventory(h) >= 2);
        await DraftHaulerAsync(true);
        var drafted = await WaitPeersAsync(HaulingRequest(), [], r => (bool)r["state"]!["hauling"]!["Drafted"]!);
        // The colonist stands for a moment, so the draft really ends its haul.
        var start = (int)drafted[0]["state"]!["tick"]!;
        await RunUntilStateAsync(HaulingRequest(), s => (int)s["tick"]! >= start + 120);
        var stood = await WaitPeersAsync(HaulingRequest(), [], r => Inventory(r["state"]!) >= 2);
        await DraftHaulerAsync(false);
        await WaitPeersAsync(HaulingRequest(), [], r => !(bool)r["state"]!["hauling"]!["Drafted"]!);
        return new JsonObject
        {
            ["held"] = Arr(held), ["stood"] = Arr(stood), ["stored"] = await StoreAllAsync(KnivesAndSteel),
        };
    }

    private async Task<JsonNode> RejoinAsync()
    {
        // Too much steel for the inventory: the colonist takes the knife and some of it there, and the rest in its hands.
        HaulItem[] items = [new("near knife", "MeleeWeapon_Knife", 1, -8, 0), new("steel", "Steel", 75, -12, 0)];
        var held = await HoldAsync(items, h => Inventory(h) >= 1 && h["hauling"]!["carried"] != null);
        var join = await WarmJoinAsync();
        // The mod queues an unload job again as the game loads, so the jobs are compared between the peers only.
        var request = HaulingRequest();
        request["jobs"] = new JsonArray(Hauler);
        var after = await WaitPeersAsync(request, []);
        if (!JsonNode.DeepEquals(held[0]["state"]!["hauling"], after[0]["state"]!["hauling"]))
        {
            throw new CaseFailure("The rejoin changed what the colonist holds", new JsonObject { ["held"] = Arr(held), ["after"] = Arr(after) });
        }

        // The new client game has noted nothing from before it joined, so only what follows is compared.
        var stored = await StoreAllAsync(items, since: await MapTickAsync());
        return new JsonObject { ["held"] = Arr(held), ["join"] = join, ["after"] = Arr(after), ["stored"] = stored };
    }

    private async Task<JsonNode> SettingsAsync()
    {
        // The mod's defaults: a colonist hauls with its inventory.
        await LayOutAsync(KnivesAndSteel);
        await AllowAsync(KnivesAndSteel);
        var defaults = await StoreAllAsync(KnivesAndSteel);
        RequireHeld(defaults, 2);
        var evidence = new JsonObject { ["defaults"] = defaults };

        // With 100% free space required, every colonist carries each stack in its hands.
        await LayOutAsync(KnivesAndSteel);
        evidence["free_space"] = await UseSettingsAsync(client, ModId, [(FreeSpaceSlider, 100)]);
        await AllowAsync(KnivesAndSteel);
        var byHand = await StoreAllAsync(KnivesAndSteel);
        evidence["by_hand"] = byHand;
        if (PickedUp(byHand).Any())
        {
            throw new CaseFailure("A colonist still hauled with its inventory after the client asked for 100% free space", evidence);
        }

        HaulItem[] corpse = [new("corpse", null, 1, -10, 0, "Hare"), new("steel", "Steel", 10, -8, 0)];
        await LayOutAsync(corpse);
        evidence["corpses"] = await UseSettingsAsync(client, ModId, [(FreeSpaceSlider, 20), (AllowCorpses, true)]);
        await AllowAsync(corpse);
        var withCorpse = await StoreAllAsync(corpse);
        evidence["with_corpse"] = withCorpse;
        return PickedUp(withCorpse).Any(p => ((string?)p["def"])?.StartsWith("Corpse_", StringComparison.Ordinal) == true)
            ? evidence
            : throw new CaseFailure("No colonist took the corpse into its inventory after the client allowed it", evidence);
    }

    private async Task LayOutAsync(HaulItem[] items)
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("name hauler", "hauler_named", new JsonObject { ["name"] = Hauler }, ct);
        await host.RequestAsync("haul layout", "haul_layout", new JsonObject
        {
            ["hauler"] = Hauler,
            ["items"] = new JsonArray(items.Select(i => (JsonNode)new JsonObject
            {
                ["name"] = i.Name, ["def"] = i.Def, ["kind"] = i.Kind, ["count"] = i.Count, ["dx"] = i.Dx, ["dz"] = i.Dz,
            }).ToArray()),
        }, ct);
        await BothHaveAsync();
        await WaitPeersAsync(HaulingRequest(), []);
    }

    // The client allows the stacks one by one, in this order, as with the Allow tool of the orders menu.
    private async Task AllowAsync(HaulItem[] items)
    {
        for (var i = 0; i < items.Length; i++)
        {
            await Designate(client, "RimWorld.Designator_Unforbid", at: items[i].Name);
            var allowed = i + 1;
            await WaitPeersAsync(HaulingRequest(), [], r => r["state"]!["hauling"]!["loose"]!.AsArray().Count == allowed);
        }
    }

    // Lays the stacks out, has the client allow them, and pauses once the colonist holds what the condition asks for.
    private async Task<JsonObject[]> HoldAsync(HaulItem[] items, Func<JsonNode, bool> condition)
    {
        await LayOutAsync(items);
        await AllowAsync(items);
        await RunHaulingAsync(condition);
        return await WaitPeersAsync(HaulingRequest(), [], r => condition(r["state"]!));
    }

    // Runs until the condition holds on the host. Multiplayer stops a desynced game, so nothing more is hauled in it: the
    // failure then names the desync rather than the wait.
    private async Task RunHaulingAsync(Func<JsonNode, bool> condition)
    {
        try
        {
            await RunUntilStateAsync(HaulingRequest(), condition, timeoutSeconds: 60);
        }
        catch (CaseFailure)
        {
            await WaitPair();
            throw;
        }
    }

    // Runs until every stack is stored and the colonist holds nothing, then compares the stacks, their cells and what
    // happened to them on the way. Steel that was split is stored as two stacks, and the game's own hauling then merges
    // them: the run goes on until it has, or the pause could find the colonist with one of them in hand. Returns the
    // host's report.
    private async Task<JsonObject> StoreAllAsync(HaulItem[] items, int since = 0)
    {
        var total = items.Sum(i => i.Count);
        bool Stored(JsonNode state)
        {
            var hauling = state["hauling"]!;
            var stored = hauling["stored"]!.AsArray();
            return Inventory(state) == 0 && hauling["carried"] == null && hauling["loose"]!.AsArray().Count == 0
                && stored.Sum(t => (int)t!["count"]!) == total && stored.Count(t => (string?)t!["def"] == "Steel") <= 1;
        }

        await RunHaulingAsync(Stored);
        var pair = await WaitPeersAsync(HaulingRequest(), [], r => Stored(r["state"]!));
        var logs = new JsonArray[2];
        for (var i = 0; i < 2; i++)
        {
            var log = await Peers[i].RequestAsync("state", "state", new JsonObject { ["haul_log"] = true }, ct);
            logs[i] = new JsonArray(log["haul_log"]!.AsArray().Where(e => (int)e!["tick"]! > since).Select(e => e!.DeepClone()).ToArray());
        }

        var differences = Acceptance.Differences(logs[0], logs[1], Peers[0].Role, Peers[1].Role);
        var evidence = new JsonObject
        {
            ["log"] = logs[0].DeepClone(), ["client_log"] = logs[1].DeepClone(), ["hauling"] = pair[0]["state"]!["hauling"]!.DeepClone(),
        };
        return differences.Count == 0
            ? evidence
            : throw new CaseFailure("The stacks were hauled differently: " + string.Join("; ", differences.Take(10)), evidence);
    }

    private static IEnumerable<JsonNode> PickedUp(JsonObject stored)
    {
        return stored["log"]!.AsArray().Where(e => (string?)e!["what"] == "picked up").Select(e => e!);
    }

    private static void RequireHeld(JsonObject stored, int stacks)
    {
        var most = PickedUp(stored).Select(p => (int)p["held"]!).DefaultIfEmpty(0).Max();
        if (most < stacks)
        {
            throw new CaseFailure($"The colonist held at most {most} stacks in its inventory, not {stacks}", stored);
        }
    }

    private async Task<int> IdOfAsync(string name)
    {
        var inspected = await WaitInspect();
        return (int)inspected[0]["things"]![name]!["id"]!;
    }

    private Task DraftHaulerAsync(bool drafted)
    {
        return client.RequestAsync("draft", "draft", new JsonObject { ["pawn"] = Hauler, ["drafted"] = drafted }, ct);
    }

    private static int Inventory(JsonNode state) => state["hauling"]!["inventory"]!.AsArray().Count;

    private static JsonObject HaulingRequest() => new() { ["hauling"] = new JsonObject { ["pawn"] = Hauler } };
}
