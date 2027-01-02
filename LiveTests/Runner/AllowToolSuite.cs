using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LiveTests.Runner;

/// <summary>
/// Allow Tool: its allow-all and finish-off orders, the right-click menus of its order buttons, urgent hauling and its
/// alert, drafted hunting, strip mining, and orders given with Shift or Ctrl held. The client alone acts, and the host only
/// lays a case out; in AT14 it also holds Shift, then Ctrl. "Visible" in a menu means what the client's camera shows, so in
/// AT07 the host looks at another part of the map.
/// </summary>
internal sealed class AllowToolSuite : CompatSuite
{
    private const string ModId = "unlimitedhugs.allowtool";

    private const string Workshop = "https://steamcommunity.com/sharedfiles/filedetails/?id=";

    private const string HaulUrgently = "HaulUrgentlyDesignation";

    private const string HaulUrgentlyTool = "AllowTool.Designator_HaulUrgently";

    private const string Hauler = "hauler";

    private const string Hunter = "party hunter";

    private const string Prey = "prey";

    private const string LateKnife = "late knife";

    private const string Friend = "downed friend";

    private const int HourTicks = 2500;

    // Long enough for an idle colonist to look for work several times.
    private const int IdleTicks = 1000;

    // How far the two sites of AT07 are from the map's centre. A camera zoomed in fully shows about 20 cells to each side.
    private const int SiteDistance = 35;

    private const int RockWidth = 13;

    private const int RockHeight = 10;

    // The mod's default is 5 for both.
    private const int HorizontalSpacing = 2;

    private const int VerticalSpacing = 3;

    private static readonly string[] _menuItems = ["near steel", "near wood", "far steel", "far wood"];

    private static readonly string[] _stacks = ["far knife", "wood", "steel"];

    private static readonly string[] _trees = ["west tree", "middle tree", "east tree"];

    private static readonly string[] _crops = ["west rice", "middle rice", "east rice"];

    // No stockpile of the suite takes them.
    private static readonly string[] _unstorable = ["loose cloth", "loose silver"];

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "allow-tool",
        "Allow Tool's orders, right-click menus, urgent hauling, drafted hunting and strip mining",
        [
            new("unlimitedhugs.hugslib", "HugsLib", Workshop + "818773962", AnyGameVersion: true),
            new(ModId, "Allow Tool", Workshop + "761421485", AnyGameVersion: true),
            Compat,
        ],
        (h, c, t) => new AllowToolSuite(h, c, t));

    public AllowToolSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "AT";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("AT01", "Forbidden steel and wood", () => SpawnForbidden(("steel", "Steel"), ("wood", "WoodLog"))),
            new("AT02", "Client allows everything on the map", AllowAllAsync),
            new("AT03", "A colonist who can fight and a downed hare", async () =>
                new JsonArray(await Name("hunter", "fighter"), await SpawnPawn("hare", "Hare", downed: true))),
            new("AT04", "Client orders the hare finished off from the right-click menu", FinishOffAsync),
            new("AT07", "Client uses the right-click menus to allow, forbid and urgently haul what it sees, select similar "
                + "things and cancel all orders, while the host looks elsewhere", MenusAsync) { NeedsWindow = true },
            new("AT08", "Client marks three stacks for urgent hauling; the hauler does the same jobs in the same order on "
                + "both peers for an hour", HaulUrgentlyAsync),
            new("AT09", "Client turns on drafted hunting and turns off finishing off downed animals; the colonist hunts alike "
                + "on both peers", DraftedHuntAsync),
            new("AT10", "Client strip mines with its own spacing; both peers mark the same cells", StripMineAsync),
            new("AT11", "Client marks a forbidden knife for urgent hauling and allows it later; the hauler then hauls it alike "
                + "on both peers, without a new order", HaulOnceAllowedAsync),
            new("AT12", "When made to look, the alert about urgent hauling without storage lists the marked things for both "
                + "players after an order while paused, and after a reload", StorageAlertAsync),
            new("AT13", "Client marks a downed colonist to finish off, holding Shift; both peers have the order", FinishOffFriendAsync),
            new("AT14", "Client marks trees with Harvest Fully Grown while the host holds Shift, then crops while the host holds "
                + "Ctrl; both peers have the orders", HarvestAsync),
            new("AT15", "Client drags Haul Urgently over three stacks, holding Shift; the hauler goes at once, alike on both "
                + "peers", DragHaulUrgentlyAsync),
        ];
    }

    // Saved only while forbidden.
    private static bool Forbidden(XElement saved)
    {
        return Value(saved, "forbidden") == "True";
    }

    private async Task<JsonNode> AllowAllAsync()
    {
        await Invoke(client, "AllowTool.Designator_AllowAll", "AllowAllTheThings", newInstance: true);
        return Arr(await WaitThings(t => !Forbidden(t["steel"]) && !Forbidden(t["wood"])));
    }

    // The option's delegate is synced through compat's worker for its closure, the code its 1.7 fix changed. Without it
    // Multiplayer syncs the ordered job instead, which loses the job's melee verb: the hare still dies by another attack,
    // so only the warning about the unresolved verb tells the two apart.
    private async Task<JsonNode> FinishOffAsync()
    {
        await Invoke(client, "AllowTool.WorkGiver_FinishOff", "InjectThingFloatOptionIfNeeded",
            args: ["hare", "hunter"], chooseOption: true);
        await RunUntilGoneAsync("hare");
        var paused = await WaitInspect(i => !Spawned(i, "hare"));
        foreach (var peer in Peers)
        {
            if (peer.LogContains("Could not resolve reference to object with loadID Verb"))
            {
                throw new CaseFailure($"The finish-off job reached {peer.Role} without its melee verb: it went through Multiplayer's job sync, not compat's");
            }
        }

        return Arr(paused);
    }

    private async Task<JsonNode> MenusAsync()
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("place items", "items_placed", new JsonObject
        {
            ["items"] = new JsonArray(
                Item("near steel", "Steel", -SiteDistance, forbidden: true),
                Item("near wood", "WoodLog", -SiteDistance + 2, forbidden: false),
                Item("far steel", "Steel", SiteDistance, forbidden: true),
                Item("far wood", "WoodLog", SiteDistance + 2, forbidden: false)),
        }, ct);
        await BothHaveAsync();
        await LookAtAsync(client, -SiteDistance);
        await LookAtAsync(host, SiteDistance);
        await Select(host, "far wood");
        var evidence = new JsonObject
        {
            ["allow"] = await MenuAsync("AllowTool.Designator_Allow", "Designator_context_allow_visible",
                ("near steel", false, false), ("near wood", false, false), ("far steel", true, false), ("far wood", false, false)),
            ["forbid"] = await MenuAsync("AllowTool.Designator_Forbid", "Designator_context_forbid_visible",
                ("near steel", true, false), ("near wood", true, false), ("far steel", true, false), ("far wood", false, false)),
            // An urgent hauling order also allows the thing.
            ["haul_urgently"] = await MenuAsync("AllowTool.Designator_HaulUrgently", "Designator_context_urgent_visible",
                ("near steel", false, true), ("near wood", false, true), ("far steel", true, false), ("far wood", false, false)),
            ["select_similar"] = await SelectSimilarAsync(),
            ["cancel"] = await MenuAsync("RimWorld.Designator_Cancel", "Designator_context_cancel_desig",
                ("near steel", false, false), ("near wood", false, false), ("far steel", true, false), ("far wood", false, false)),
        };
        var left = await WaitInspect();
        evidence["left"] = left[0]["designations"]!.DeepClone();
        return left[0]["designations"]!.AsObject().Count == 0
            ? evidence
            : throw new CaseFailure($"Orders are left on the map: {left[0]["designations"]!.ToJsonString()}", evidence);
    }

    // Selecting is each player's own: the client's selection grows, and neither the host's nor the game changes.
    private async Task<JsonNode> SelectSimilarAsync()
    {
        await Select(client, "near steel");
        var before = await WaitPeersAsync(Marks(_menuItems), []);
        await ChooseAsync("AllowTool.Designator_SelectSimilar", "Designator_context_similar");
        var after = await WaitPeersAsync(Marks(_menuItems), []);
        var mine = Selection(await client.SnapshotAsync(ct));
        var hosts = Selection(await host.SnapshotAsync(ct));
        var evidence = new JsonObject
        {
            ["client"] = new JsonArray(mine.Select(s => (JsonNode)s).ToArray()),
            ["host"] = new JsonArray(hosts.Select(s => (JsonNode)s).ToArray()),
        };
        if (!mine.Contains("near steel") || !mine.Contains("far steel") || mine.Any(s => s.Contains("wood", StringComparison.OrdinalIgnoreCase)))
        {
            throw new CaseFailure($"The client selected [{string.Join(", ", mine)}], not the steel on the map", evidence);
        }

        if (!hosts.SequenceEqual(["far wood"]))
        {
            throw new CaseFailure($"The client's menu changed the host's selection to [{string.Join(", ", hosts)}]", evidence);
        }

        return JsonNode.DeepEquals(before[0]["state"]!["marks"], after[0]["state"]!["marks"])
            ? evidence
            : throw new CaseFailure("Selecting similar things changed the items", new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) });
    }

    private async Task<JsonNode> HaulUrgentlyAsync()
    {
        await LayOutHaulingAsync(StackItems());
        // From the farthest to the nearest, so the order they are marked in is not the order of distance.
        foreach (var stack in _stacks)
        {
            await OrderAsync(HaulUrgentlyTool, stack);
        }

        var marked = await WaitPeersAsync(Marks(_stacks), [], r => _stacks.All(s => IsMarked(r, s) && !IsForbidden(r, s)));
        var after = await HaulForAnHourAsync(_stacks, await MapTickAsync());
        return new JsonObject { ["marked"] = Arr(marked), ["after"] = Arr(after) };
    }

    private async Task<JsonNode> DraftedHuntAsync()
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = Hunter,
            ["violent"] = true,
            ["work"] = new JsonArray("Hunting", "Hauling", "Cleaning"),
            ["weapon"] = "Gun_Revolver",
        }, ct);
        await SpawnPawn(Prey, "Hare", downed: true);
        await host.RequestAsync("teleport", "teleported", new JsonObject { ["thing"] = Prey, ["dx"] = 4, ["dz"] = 0 }, ct);
        await BothHaveAsync();
        await client.RequestAsync("draft", "draft", new JsonObject { ["pawn"] = Hunter, ["drafted"] = true }, ct);
        await WaitPeersAsync(null, [(Hunter, "drafter.Drafted")], r => ReadValue(r, Hunter, "drafter.Drafted") == "True");

        await PressLabel(client, Hunter, "PartyHuntToggle_label");
        var on = await WaitPeersAsync(PartyHunt(), [], r => IsHunting(r) && FinishesOff(r));
        await GizmoOptionAsync(client, Hunter, "AllowTool.Command_PartyHunt", "setting_partyHuntFinish_label");
        var changed = await WaitPeersAsync(PartyHunt(), [], r => IsHunting(r) && !FinishesOff(r));

        // With finishing off turned on, the hunter would walk to the downed hare rather than shoot it from here.
        var request = Marks([Hunter]);
        request["job_log"] = new JsonObject { ["pawn"] = Hunter, ["since"] = await MapTickAsync() };
        var before = await WaitPeersAsync(request, []);
        await RunUntilGoneAsync(Prey);
        // The hunter would walk to the hare in this time, if finishing off were still on.
        await RunTicksAsync(IdleTicks);
        var after = await WaitPeersAsync(request, []);
        var evidence = new JsonObject
        {
            ["on"] = Arr(on),
            ["changed"] = Arr(changed),
            ["before"] = Arr(before),
            ["after"] = Arr(after),
        };
        if ((string?)Mark(before[0], Hunter)["cell"] != (string?)Mark(after[0], Hunter)["cell"])
        {
            throw new CaseFailure("The hunter left its place to finish the hare off, though the client turned that off", evidence);
        }

        RequireJobs(after[0], Hunter, evidence);
        await PressLabel(client, Hunter, "PartyHuntToggle_label");
        evidence["off"] = Arr(await WaitPeersAsync(PartyHunt(), [], r => !IsHunting(r)));
        return evidence;
    }

    private async Task<JsonNode> StripMineAsync()
    {
        await host.InvokeAsync("pause", ct);
        var size = new JsonObject { ["width"] = RockWidth, ["height"] = RockHeight };
        var layout = size.DeepClone().AsObject();
        layout["dx"] = -(RockWidth / 2);
        layout["dz"] = 20;
        await host.RequestAsync("rock layout", "rock_layout", layout, ct);
        await BothHaveAsync();
        var orders = new JsonObject { ["mine_orders"] = true };
        await WaitPeersAsync(orders, [], r => MineOrders(r).Count == 0);

        var request = size.DeepClone().AsObject();
        request["horizontal"] = HorizontalSpacing;
        request["vertical"] = VerticalSpacing;
        await client.RequestAsync("strip mine", "strip_mined", request, ct);
        var expected = Enumerable.Range(0, RockHeight).SelectMany(z => Enumerable.Range(0, RockWidth).Select(x => (X: x, Z: z)))
            .Where(c => (c.X % (HorizontalSpacing + 1)) == 0 || (c.Z % (VerticalSpacing + 1)) == 0)
            .Select(c => $"{c.X},{c.Z}").ToHashSet();

        // Without compat the orders come one by one, so the first ones are not the whole grid yet.
        var marked = await WaitPeersAsync(orders, [], r => MineOrders(r).Count >= expected.Count);
        var evidence = new JsonObject { ["marked"] = Arr(marked), ["settings"] = await StripMineSettingsAsync() };

        var wrong = MineOrders(marked[0]).ToHashSet();
        wrong.SymmetricExceptWith(expected);
        return wrong.Count == 0
            ? evidence
            : throw new CaseFailure("The marked cells do not have the client's spacing; wrong at, from the rock's corner: "
                + string.Join(" ", wrong.Take(10)), evidence);
    }

    // Not a failure: the tool saves its spacing and grid offset in the world of the player who used it alone. They only
    // fill in that player's window the next time, and a client that joins again gets the host's.
    private async Task<JsonNode> StripMineSettingsAsync()
    {
        var settings = new JsonObject();
        foreach (var peer in Peers)
        {
            var report = await peer.RequestAsync("state", "state", new JsonObject { ["strip_mine_settings"] = true }, ct);
            settings[peer.Role] = report["strip_mine_settings"]!.DeepClone();
        }

        settings["differ"] = !JsonNode.DeepEquals(settings[host.Role], settings[client.Role]);
        Console.WriteLine($"Note: strip mine settings saved in each game: {settings.ToJsonString()}");
        return settings;
    }

    // Every 60 ticks the mod drops the orders of things that cannot be hauled, so the game stays paused until the knife is
    // allowed again. Meanwhile the hauler looks for work once: its list of urgent hauling is then made without the knife.
    private async Task<JsonNode> HaulOnceAllowedAsync()
    {
        await LayOutHaulingAsync(HaulItem(LateKnife, "MeleeWeapon_Knife", 1, -8, 0));
        // The layout leaves the hauler without a job.
        await RunTicksAsync(IdleTicks);
        await OrderAsync(HaulUrgentlyTool, LateKnife);
        await WaitPeersAsync(Marks([LateKnife]), [], r => IsMarked(r, LateKnife) && !IsForbidden(r, LateKnife));
        await PressLabel(client, LateKnife, "CommandAllow");
        await WaitPeersAsync(Marks([LateKnife]), [], r => IsMarked(r, LateKnife) && IsForbidden(r, LateKnife));
        var ended = await host.RequestAsync("end job", "job_ended", new JsonObject { ["pawn"] = Hauler }, ct);
        if (ended["job"] == null)
        {
            throw new CaseFailure("The hauler had no job to end, so it did not look for work", ended.DeepClone());
        }

        await PressLabel(client, LateKnife, "CommandAllow");
        var allowed = await WaitPeersAsync(Marks([LateKnife]), [], r => IsMarked(r, LateKnife) && !IsForbidden(r, LateKnife));
        var after = await HaulForAnHourAsync([LateKnife], await MapTickAsync());
        return new JsonObject { ["allowed"] = Arr(allowed), ["after"] = Arr(after) };
    }

    // The game stays paused throughout, so only the interface asks for the things marked for urgent hauling.
    private async Task<JsonNode> StorageAlertAsync()
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("place items", "items_placed", new JsonObject
        {
            ["items"] = new JsonArray(
                // Beside the items AT07 leaves.
                Item(_unstorable[0], "Cloth", -SiteDistance + 4, forbidden: true),
                Item(_unstorable[1], "Silver", -SiteDistance + 6, forbidden: true)),
        }, ct);
        await BothHaveAsync();
        await OrderAsync(HaulUrgentlyTool, _unstorable[0]);
        await WaitPeersAsync(Marks(_unstorable), [], r => IsMarked(r, _unstorable[0]));
        var evidence = new JsonObject { ["ordered"] = await WaitAlertAsync(_unstorable[0]) };
        await SaveReloadKeeps();
        evidence["reloaded"] = await WaitAlertAsync(_unstorable[0]);
        await OrderAsync(HaulUrgentlyTool, _unstorable[1]);
        await WaitPeersAsync(Marks(_unstorable), [], r => IsMarked(r, _unstorable[1]));
        evidence["ordered_after_reload"] = await WaitAlertAsync(_unstorable);
        await DestroyAsync(_unstorable);
        return evidence;
    }

    private async Task<JsonNode> FinishOffFriendAsync()
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("spawn colonist", "spawned",
            new JsonObject { ["name"] = Friend, ["near"] = Hauler, ["work"] = "Hauling" }, ct);
        await host.RequestAsync("injure", "injured",
            new JsonObject { ["pawn"] = Friend, ["hediff"] = "Cut", ["severity"] = 1, ["downed"] = true }, ct);
        await BothHaveAsync();
        await WaitPeersAsync(Marks([Friend]), []);
        var marked = await WhileHoldingAsync(client, "Shift", async () =>
        {
            await OrderAsync("AllowTool.Designator_FinishOff", Friend);
            return await WaitPeersAsync(Marks([Friend]), [], r => HasOrder(r, Friend, "FinishOffDesignation"));
        });
        // Before the game runs again, as the other colonists would carry out the order.
        await DestroyAsync(Friend);
        return Arr(marked);
    }

    // With Shift held the tool takes only crops, and with Ctrl only trees, so the host's own keys would reject each order.
    private async Task<JsonNode> HarvestAsync()
    {
        await host.InvokeAsync("pause", ct);
        return new JsonObject
        {
            ["trees"] = await HarvestWhileHostHoldsAsync("Shift", _trees, "Plant_TreeOak"),
            ["crops"] = await HarvestWhileHostHoldsAsync("Control", _crops, "Plant_Rice"),
        };
    }

    private async Task<JsonNode> HarvestWhileHostHoldsAsync(string modifier, string[] plants, string def)
    {
        await host.RequestAsync("place plants", "plants_placed", new JsonObject
        {
            ["names"] = new JsonArray(plants.Select(p => (JsonNode)p).ToArray()), ["def"] = def, ["dx"] = -4, ["dz"] = -12,
        }, ct);
        await BothHaveAsync();
        await WaitPeersAsync(Marks(plants), []);
        var marked = await WhileHoldingAsync(host, modifier, async () =>
        {
            await DragAsync("AllowTool.Designator_HarvestFullyGrown", plants);
            return await WaitPeersAsync(Marks(plants), [], r => plants.All(p => HasOrder(r, p, "HarvestPlant")));
        });
        await DestroyAsync(plants);
        return Arr(marked);
    }

    // With Shift the tool makes every colonist look for a better job at once, so the hauler leaves for a stack while the
    // game is still paused.
    private async Task<JsonNode> DragHaulUrgentlyAsync()
    {
        await LayOutHaulingAsync(StackItems());
        await RunTicksAsync(IdleTicks);
        var request = Marks(_stacks);
        request["colonist_jobs"] = true;
        var before = await WaitPeersAsync(request, []);
        // The hauler can go by a name an earlier case gave it. The other colonists are drafted.
        var dragged = await WhileHoldingAsync(client, "Shift", async () =>
        {
            await DragAsync(HaulUrgentlyTool, _stacks);
            return await WaitPeersAsync(request, [], r => _stacks.All(s => IsMarked(r, s) && !IsForbidden(r, s))
                && r["state"]!["colonist_jobs"]!.AsObject().Any(j => _stacks.Contains((string?)j.Value?["target"])));
        });
        var after = await HaulForAnHourAsync(_stacks, await MapTickAsync());
        return new JsonObject { ["before"] = Arr(before), ["dragged"] = Arr(dragged), ["after"] = Arr(after) };
    }

    // Urgent hauling is the hauler's only work, so a stored stack was hauled urgently.
    private async Task LayOutHaulingAsync(params JsonNode[] items)
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("name hauler", "hauler_named", new JsonObject { ["name"] = Hauler }, ct);
        await host.RequestAsync("haul layout", "haul_layout",
            new JsonObject { ["hauler"] = Hauler, ["items"] = new JsonArray(items) }, ct);
        await BothHaveAsync();
        await SetWorkAsync("Hauling", 0);
        await SetWorkAsync("HaulingUrgent", 1);
    }

    // Runs an hour, after which both peers must have stored the stacks through the same jobs since the tick.
    private async Task<JsonObject[]> HaulForAnHourAsync(string[] stacks, int since)
    {
        var request = Hauling(stacks);
        request["job_log"] = new JsonObject { ["pawn"] = Hauler, ["since"] = since };
        await RunTicksAsync(HourTicks);
        var after = await WaitPeersAsync(request, []);
        var hauling = after[0]["state"]!["hauling"]!;
        if ((hauling["stored"]!.AsArray().Count != stacks.Length) || (hauling["loose"]!.AsArray().Count != 0))
        {
            throw new CaseFailure($"Not every stack was hauled within an hour: {hauling.ToJsonString()}", Arr(after));
        }

        if (stacks.Any(s => IsMarked(after[0], s)))
        {
            throw new CaseFailure("A stored stack still has its urgent hauling order", Arr(after));
        }

        RequireJobs(after[0], Hauler, Arr(after));
        return after;
    }

    // Two empty logs are equal too, and then the case has compared no jobs.
    private static void RequireJobs(JsonObject report, string pawn, JsonNode evidence)
    {
        if (report["state"]!["job_log"]!.AsArray().Count == 0)
        {
            throw new CaseFailure($"The job log of the {pawn} is empty in both games after they ran, so the case compared no jobs", evidence);
        }
    }

    // Makes each peer's alert look for things until it lists exactly these. It keeps what it found for a second.
    private async Task<JsonNode> WaitAlertAsync(params string[] things)
    {
        var alerts = new JsonObject();
        foreach (var peer in Peers)
        {
            var deadline = DateTime.UtcNow.AddSeconds(15);
            while (true)
            {
                var alert = (await peer.RequestAsync("scan storage alert", "storage_alert", new JsonObject(), ct)).DeepClone();
                alerts[peer.Role] = alert;
                if (alert["things"]!.AsArray().Select(t => (string?)t).SequenceEqual(things))
                {
                    break;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    throw new CaseFailure($"The alert of the {peer.Role} does not list [{string.Join(", ", things)}]: {alert.ToJsonString()}",
                        alerts);
                }

                // Not the shared schedule: every look is a new search of the alert.
                await Task.Delay(500, ct);
            }
        }

        return alerts;
    }

    // Both games must run what is meant to be ordered with the key held before it is released.
    private async Task<JsonObject[]> WhileHoldingAsync(Peer peer, string modifier, Func<Task<JsonObject[]>> act)
    {
        var held = await HoldAsync(peer, "Left" + modifier);
        if ((bool?)held[modifier.ToLowerInvariant()] != true)
        {
            throw new CaseFailure($"Allow Tool does not find {modifier} held on the {peer.Role}");
        }

        try
        {
            return await act();
        }
        finally
        {
            await HoldAsync(peer);
        }
    }

    private Task<JsonObject> HoldAsync(Peer peer, params string[] keys)
    {
        return peer.RequestAsync("hold keys", "keys_held",
            new JsonObject { ["keys"] = new JsonArray(keys.Select(k => (JsonNode)k).ToArray()) }, ct);
    }

    private async Task OrderAsync(string designator, string thing)
    {
        await client.RequestAsync("thing order", "thing_order", new JsonObject { ["designator"] = designator, ["thing"] = thing }, ct);
    }

    private async Task DragAsync(string designator, string[] things)
    {
        await client.RequestAsync("drag order", "dragged",
            new JsonObject { ["designator"] = designator, ["things"] = new JsonArray(things.Select(t => (JsonNode)t).ToArray()) }, ct);
    }

    private async Task DestroyAsync(params string[] names)
    {
        await host.RequestAsync("destroy", "destroyed",
            new JsonObject { ["names"] = new JsonArray(names.Select(n => (JsonNode)n).ToArray()) }, ct);
    }

    // A killed pawn is gone too: what is left is its corpse.
    private Task RunUntilGoneAsync(string thing)
    {
        return RunAndStopAsync("gone", new JsonObject { ["thing"] = thing });
    }

    private Task RunTicksAsync(int count)
    {
        return RunAndStopAsync("ticks", new JsonObject { ["count"] = count });
    }

    // Chooses the client's menu option, then waits until both peers have each item forbidden and marked as given.
    private async Task<JsonNode> MenuAsync(string designator, string optionKey,
        params (string Name, bool Forbidden, bool Marked)[] expected)
    {
        var chosen = await ChooseAsync(designator, optionKey);
        var after = await WaitPeersAsync(Marks(_menuItems), [],
            r => expected.All(e => IsForbidden(r, e.Name) == e.Forbidden && IsMarked(r, e.Name) == e.Marked));
        return new JsonObject { ["chosen"] = chosen, ["marks"] = after[0]["state"]!["marks"]!.DeepClone() };
    }

    private async Task<JsonNode> ChooseAsync(string designator, string optionKey)
    {
        var chosen = await client.RequestAsync("designator menu", "designator_menu",
            new JsonObject { ["designator"] = designator, ["option_key"] = optionKey }, ct);
        return chosen.DeepClone();
    }

    private async Task LookAtAsync(Peer peer, int dx)
    {
        await peer.RequestAsync("look at", "looked_at", new JsonObject { ["dx"] = dx, ["dz"] = 0 }, ct);
    }

    private async Task SetWorkAsync(string work, int priority)
    {
        await client.RequestAsync("work", "work", new JsonObject
        {
            ["pawn"] = Hauler,
            ["work"] = new JsonArray(work),
            ["priority"] = priority,
        }, ct);
    }

    private static JsonObject Item(string name, string def, int dx, bool forbidden)
    {
        return new JsonObject { ["name"] = name, ["def"] = def, ["count"] = 10, ["dx"] = dx, ["dz"] = 0, ["forbidden"] = forbidden };
    }

    private static JsonObject HaulItem(string name, string def, int count, int dx, int dz)
    {
        return new JsonObject { ["name"] = name, ["def"] = def, ["count"] = count, ["dx"] = dx, ["dz"] = dz };
    }

    private static JsonNode[] StackItems()
    {
        return
        [
            HaulItem("far knife", "MeleeWeapon_Knife", 1, -12, 1),
            HaulItem("wood", "WoodLog", 20, -8, -2),
            HaulItem("steel", "Steel", 20, -5, 2),
        ];
    }

    private static JsonObject Marks(string[] names)
    {
        return new JsonObject { ["marks"] = new JsonArray(names.Select(n => (JsonNode)n).ToArray()) };
    }

    private static JsonObject Hauling(string[] names)
    {
        var request = Marks(names);
        request["hauling"] = new JsonObject { ["pawn"] = Hauler };
        return request;
    }

    private static JsonObject PartyHunt()
    {
        return new() { ["party_hunt"] = true };
    }

    private static JsonNode Mark(JsonObject report, string name)
    {
        return report["state"]!["marks"]![name]!;
    }

    private static bool IsForbidden(JsonObject report, string name)
    {
        return (bool)Mark(report, name)["forbidden"]!;
    }

    private static bool IsMarked(JsonObject report, string name)
    {
        return HasOrder(report, name, HaulUrgently);
    }

    private static bool HasOrder(JsonObject report, string name, string designation)
    {
        return Mark(report, name)["designations"]!.AsArray().Any(d => (string?)d == designation);
    }

    private static bool IsHunting(JsonObject report)
    {
        return report["state"]!["party_hunt"]!["pawns"]!.AsArray().Any(p => (string?)p == Hunter);
    }

    private static bool FinishesOff(JsonObject report)
    {
        return (bool)report["state"]!["party_hunt"]!["auto_finish_off"]!;
    }

    private static List<string> MineOrders(JsonObject report)
    {
        return report["state"]!["mine_orders"]!.AsObject().Select(p => p.Key).ToList();
    }

    private static List<string> Selection(JsonObject snapshot)
    {
        return snapshot["selected"]!.AsArray().Select(s => (string)s!).ToList();
    }
}