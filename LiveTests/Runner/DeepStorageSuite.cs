using System.Text.Json.Nodes;

namespace LiveTests.Runner;

internal sealed class DeepStorageSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : CompatSuite(hostPeer, clientPeer, token)
{
    private const string Mod = "lwm.deepstorage";

    // The original item (1617282896) points to this continuation. It keeps both the package ID and the inventory tab.
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "deep-storage", "LWM's Deep Storage inventory and shelf limits",
        [new(Mod, "LWM's Deep Storage", "https://steamcommunity.com/sharedfiles/filedetails/?id=3532608331"), Compat],
        (h, c, t) => new DeepStorageSuite(h, c, t));

    protected override string Prefix => "LWMD";
    protected override string[] CompatFor => [Mod];

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("LWMD01", "Client ejects steel from the Contents tab, leaving wood on the shelf", EjectAsync),
        new("LWMD02", "Client forbids the remaining stack", () => ChangeAsync("forbid", 4)),
        new("LWMD03", "Client lowers the shelf limit to two stacks per cell", () => ChangeAsync("limit", 2)),
        new("LWMD04", "Client resets the shelf limit to four stacks per cell", () => ChangeAsync("reset", 4)),
        new("LWMD05", "Client changes and resets a blueprint limit without changing the built shelf", BlueprintAsync),
        new("LWMD06", "Client names a single shelf and removes the name from its settings", NameAsync),
        new("LWMD07", "Client turns the storing delay off in the settings window; a colonist's steel reaches the shelf on the same tick", StoreAsync) { NeedsWindow = true },
        new("LWMD08", "Client changes the big shelf's total mass and priority in the mod's window; old and new shelves have the mass for both, and a new one the priority", MassAsync) { NeedsWindow = true },
        new("LWMD09", "Client chooses another default priority; a shelf built then has it for both", PriorityAsync) { NeedsWindow = true },
        new("LWMD10", "Client changes the limit of one of two linked shelves; both shelves have it for both", LinkedAsync),
        new("LWMD11", "Two colonies each keep their own shelf cost and building limits as the game switches between them", ColoniesAsync),
        new("LWMD13", "Client may not switch a kind of storage off or change what it takes; both games keep it, and the client is told", RefusedAsync) { NeedsWindow = true },
        new("LWMD12", "Client leaves and has its own values in the defs again; as it rejoins, shelves have the game's", RejoinAsync) { NeedsWindow = true },
    ];

    protected override bool ResyncAfterFailure => true;

    private const string Hauler = "shelf hauler";
    private const string Delay = "If you really want to TURN OFF the delay while storing, uncheck this.";

    // One stack of steel lies apart; the client allows it and a colonist puts it on the shelf with the highest priority.
    private async Task<JsonNode> StoreAsync()
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("name hauler", "hauler_named", new JsonObject { ["name"] = Hauler }, ct);
        await host.RequestAsync("haul layout", "haul_layout", new JsonObject
        {
            ["hauler"] = Hauler,
            ["items"] = new JsonArray(new JsonObject { ["name"] = "loose steel", ["def"] = "Steel", ["count"] = 20, ["dx"] = -4, ["dz"] = 0 }),
        }, ct);
        await host.RequestAsync("deep store layout", "deep_store_layout", new JsonObject { ["hauler"] = Hauler, ["shelf"] = "store shelf" }, ct);
        await BothHaveAsync();
        var used = await UseSettingsAsync(client, Mod, [(Delay, false)]);
        var settings = await SettingsAsync(s => !(bool)s["takesTime"]!);
        await Designate(client, "RimWorld.Designator_Unforbid", at: "loose steel");
        await RunUntilStateAsync(new JsonObject { ["haul_log"] = true },
            s => s["haul_log"]!.AsArray().Any(e => (string?)e!["what"] == "shelved" && (string?)e["def"] == "Steel"), timeoutSeconds: 60);
        // The tick is in the log, so both games must have stored it on the same one.
        var logs = await WaitPeersAsync(new JsonObject { ["haul_log"] = true }, []);
        return new JsonArray(used, Arr(settings), Arr(logs));
    }

    private async Task<JsonNode> MassAsync()
    {
        await Spawn(("old shelf", "LWM_BigShelf"));
        await SettingsAsync(s => (double)s["mass"]! == 260 && Mass(s, "old shelf") is > 260 and < 260.01, "old shelf");
        var used = await UseSettingsAsync(client, Mod, [("total mass", 100), ("priority", "Critical"), ("button Accept", true)], window: "LWM_BigShelf");
        await SettingsAsync(s => (double)s["mass"]! == 100 && (string?)s["priority"] == "Critical", "old shelf");
        await Spawn(("new shelf", "LWM_BigShelf"));
        var after = await SettingsAsync(s => Mass(s, "old shelf") is > 100 and < 100.01 && Mass(s, "new shelf") is > 100 and < 100.01
                && (string?)s["shelves"]!["old shelf"]!["priority"] == "Important" && (string?)s["shelves"]!["new shelf"]!["priority"] == "Critical",
            "old shelf", "new shelf");
        return new JsonArray(used, Arr(after));
    }

    private async Task<JsonNode> PriorityAsync()
    {
        var used = await UseSettingsAsync(client, Mod, [("button important", true), ("menu low", true)]);
        await SettingsAsync(s => (string?)s["priority"] == "Low");
        await Spawn(("low shelf", "LWM_BigShelf"));
        return new JsonArray(used, Arr(await SettingsAsync(s => (string?)s["shelves"]!["low shelf"]!["priority"] == "Low", "low shelf")));
    }

    private async Task<JsonNode> LinkedAsync()
    {
        await Spawn(("first", "LWM_BigShelf"), ("second", "LWM_BigShelf"));
        await host.RequestAsync("link deep shelves", "shelves_linked", new JsonObject { ["first"] = "first", ["second"] = "second" }, ct);
        await SettingsAsync(s => Stacks(s, "first") == 4 && Stacks(s, "second") == 4, "first", "second");
        await client.RequestAsync("deep shelf limit", "deep_shelf_limit", new JsonObject { ["name"] = "first", ["limit"] = 3 }, ct);
        return Arr(await SettingsAsync(s => Stacks(s, "first") == 3 && Stacks(s, "second") == 3, "first", "second"));
    }

    // As in the suite mod-settings: a second colony that has no map or pawns, in one command on both peers.
    private async Task<JsonNode> ColoniesAsync()
    {
        var switched = (JsonObject)(await host.RequestAsync("settings colonies", "settings_colonies", new JsonObject
        {
            ["mod"] = Mod, ["defs"] = new JsonArray("ThingDef/Shelf.costStuffCount", "ThingDef/LWM_BigShelf.building.maxItemsInCell"),
            ["values"] = new JsonObject { ["shelfCost"] = "80", ["units"] = "LWM_BigShelf=2;50;70;4" },
        }, ct)).DeepClone();
        var pair = await WaitPeersAsync(new JsonObject { ["settings_colonies"] = true }, []);
        var reads = pair[0]["state"]!["settings_colonies"]!.AsArray().Select(r => (string)r!).ToArray();
        const string own = "Shelf.costStuffCount=60, LWM_BigShelf.building.maxItemsInCell=4";
        const string other = "Shelf.costStuffCount=80, LWM_BigShelf.building.maxItemsInCell=2";
        string[] expected =
        [
            $"own: {own}", $"other, before its change: {own}", $"other: {other}", $"own, nested: {own}", $"other again: {other}",
            $"own again: {own}", $"other, raw: {other}", $"own, after raw: {own}",
        ];
        return reads.SequenceEqual(expected)
            ? new JsonObject { ["reads"] = Arr(pair), ["switch"] = switched }
            : throw new CaseFailure("A colony did not have its own values", new JsonArray(Arr(pair), switched));
    }

    private async Task<JsonNode> RefusedAsync()
    {
        var before = (int)(await SettingsAsync(s => (bool)s["inGame"]!))[0]["state"]!["deepSettings"]!["takes"]!;
        var evidence = new JsonObject
        {
            ["switched_off"] = await UseSettingsAsync(client, Mod, [("switch off", true), ("button Close", true)], window: "storage kinds"),
        };
        await ToldAsync("cannot be switched off");
        evidence["filter"] = await UseSettingsAsync(client, Mod, [("own filter", true), ("button Accept", true)], window: "LWM_BigShelf");
        await ToldAsync("What a kind of storage takes");
        evidence["after"] = Arr(await SettingsAsync(s => (bool)s["inGame"]! && (int)s["takes"]! == before));
        return evidence;

        async Task ToldAsync(string text)
        {
            var messages = (await client.RequestAsync("state", "state", new JsonObject { ["messages"] = true }, ct))["messages"]!.AsArray();
            if (!messages.Any(m => ((string)m!).Contains(text)))
                throw new CaseFailure("The client was not told that the change is refused", messages.DeepClone());
        }
    }

    private async Task<JsonNode> RejoinAsync()
    {
        await Spawn(("kept shelf", "LWM_BigShelf"));
        var used = await UseUnitWindowAsync(150);
        await SettingsAsync(s => Mass(s, "kept shelf") is > 150 and < 150.01, "kept shelf");
        await client.EventAsync("disconnect", "disconnected", ct);
        JsonNode own = new JsonObject();
        await Until(async () =>
        {
            own = (await client.EventAsync("deep own settings", "deep_own_settings", ct))["settings"]!.DeepClone();
            return (double)own["mass"]! == 260 && (string?)own["priority"] == "Important" && (bool)own["takesTime"]!;
        }, 30, "The client's own values (260 kg, Important, storing takes time) did not come back after it left");
        await client.RequestAsync("join", "join_requested", new JsonObject(), ct);
        var pair = await WaitPair(timeoutSeconds: 180);
        return new JsonArray(used, own, Arr(pair), Arr(await SettingsAsync(
            s => (double)s["mass"]! == 150 && Mass(s, "kept shelf") is > 150 and < 150.01, "kept shelf")));
    }

    private Task<JsonObject> UseUnitWindowAsync(int mass) =>
        UseSettingsAsync(client, Mod, [("total mass", mass), ("button Accept", true)], window: "LWM_BigShelf");

    private static double? Mass(JsonNode settings, string shelf) => (double?)settings["shelves"]![shelf]!["mass"];

    private static int? Stacks(JsonNode settings, string shelf) => (int?)settings["shelves"]![shelf]!["stacks"];

    // The settings must be the same on both peers, and what the case expects.
    private Task<JsonObject[]> SettingsAsync(Func<JsonNode, bool> expected, params string[] shelves) => WaitPeersAsync(
        new JsonObject { ["deepSettings"] = new JsonArray(shelves.Select(s => (JsonNode)s).ToArray()) }, [], r => expected(r["state"]!["deepSettings"]!));

    private async Task<JsonNode> EjectAsync()
    {
        await Spawn(("shelf", "LWM_BigShelf"), ("steel", "Steel"), ("wood", "WoodLog"));
        await host.RequestAsync("stock deep shelf", "shelf_stocked", new JsonObject(), ct);
        var before = await ShelfAsync(false, false, 4);
        return new JsonObject { ["before"] = before, ["after"] = await ChangeAsync("eject", 4) };
    }

    private async Task<JsonNode> BlueprintAsync()
    {
        await host.RequestAsync("blueprint", "placed", new JsonObject { ["name"] = "plan", ["def"] = "LWM_BigShelf" }, ct);
        await WaitInspect(i => Spawned(i, "plan"));
        return new JsonObject
        {
            ["lowered"] = await ChangeAsync("plan limit", 4, blueprintLimit: 2),
            ["reset"] = await ChangeAsync("plan reset", 4, blueprintLimit: 4),
        };
    }

    private async Task<JsonNode> NameAsync() => new JsonObject
    {
        ["named"] = await ChangeAsync("rename", 4, blueprintLimit: 4, group: "Metals"),
        ["cleared"] = await ChangeAsync("remove name", 4, blueprintLimit: 4),
    };

    private async Task<JsonNode> ChangeAsync(string command, int limit, int? blueprintLimit = null, string? group = null)
    {
        await client.RequestAsync("deep shelf", "shelf_command", new JsonObject { ["command"] = command }, ct);
        return await ShelfAsync(true, command != "eject", limit, blueprintLimit, group);
    }

    private async Task<JsonNode> ShelfAsync(bool ejected, bool forbidden, int limit, int? blueprintLimit = null, string? group = null) =>
        Arr(await WaitPeersAsync(new JsonObject { ["deepStorage"] = true }, [], r =>
        {
            var s = r["state"]!["deepStorage"]!;
            return (int)s["stacks"]! == (ejected ? 1 : 2) && (bool)s["steelStored"]! == !ejected
                && ((string)s["steel"]! != (string)s["cell"]!) == ejected && (int)s["steelCount"]! == 13
                && (bool)s["woodStored"]! && (string)s["wood"]! == (string)s["cell"]! && (int)s["woodCount"]! == 7
                && (bool)s["forbidden"]! == forbidden && (int)s["limit"]! == limit
                && (int?)s["blueprintLimit"] == blueprintLimit && (string?)s["group"] == group
                && (int)s["members"]! == (group == null ? 0 : 1);
        }));
}
