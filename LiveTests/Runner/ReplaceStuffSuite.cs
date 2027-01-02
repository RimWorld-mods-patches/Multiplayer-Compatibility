using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-307: nice to have with the next update of this suite: wait and pause in one request
// (RunAndStopAsync). Don't run the suite only for this.
/// <summary>
/// Replace Stuff: the replace designator's chosen stuff, blueprints over fog and rock, bridge cancels, and settings
/// carried over to a replacement. Compat sends the replace designator's stuff with each designation, as Multiplayer
/// rebuilds the designator through its constructor, which resets the stuff to wood. Its fog fix reads the viewed map
/// inside the tick, which compat makes the blueprint's map, and each player's blueprint-over-rock toggle, which compat
/// sets to the mod's default for the re-check. The bridge cancel reads the local selection, which compat ignores in
/// multiplayer, and a storage replacement copies its settings through an unsaved scheduler, which compat makes at once.
/// </summary>
internal sealed class ReplaceStuffSuite : CompatSuite
{
    private const string Designator = "Replace_Stuff.Designator_ReplaceStuff";

    private const string Wall = "wall";

    private const string ReplaceFrame = "replace frame";

    private const string RoomWall = "room wall";

    private const string Lamp = "lamp";

    private const string Builder = "builder";

    // What the room around the lamp is: its size, whether it is outdoors, and its temperature.
    private static readonly (string Thing, string Path)[] RoomReads =
    [
        (Lamp, "room.CellCount"), (Lamp, "room.PsychologicallyOutdoors"), (Lamp, "room.Temperature"),
    ];

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "replace-stuff",
        "Replace Stuff's replace designator, fog and rock handling, bridge cancel and in-place replacement",
        [
            new("memegoddess.replacestuff", "Replace Stuff - Continued", "https://steamcommunity.com/sharedfiles/filedetails/?id=3526354009"),
            Compat,
        ],
        (h, c, t) => new ReplaceStuffSuite(h, c, t));

    public ReplaceStuffSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "RS";

    protected override string[] CompatFor => ["memegoddess.replacestuff"];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("RS01", "Client replaces a granite wall with steel through the replace designator", ReplaceWithSteelAsync),
            new("RS02", "Client builds a steel wall over a wood wall of a closed room; the room stays", BuildOverWallAsync),
            new("RS03", "A blueprint over fog is unfogged while host views map A and client views map B", FogWithSplitViewAsync),
            new("RS04", "A blueprint over fogged rock is unfogged; host's blueprint-over-rock toggle is off, client's on", FogWithTogglesAsync),
            new("RS05", "A bridge blueprint under a wall blueprint the host has selected is cancelled", BridgeCancelAsync),
            new("RS06", "Client rebuilds a workbench with bills in another stuff; the bills stay, equal on both peers", BenchBillsAsync),
            new("RS06s", "Client builds a small shelf over a shelf; its storage settings are copied on both peers", ShelfSettingsAsync),
            new("RS07", "Client warm-rejoins right after a shelf is replaced; the storage settings are equal", ShelfRejoinAsync),
        ];
    }

    // The designator's stuff is a private field: Multiplayer builds a new designator for each synced designation, whose
    // constructor resets the stuff to wood, so compat sends the field with the designation. Without it, a granite wall
    // gets a wood frame on both peers.
    private async Task<JsonNode> ReplaceWithSteelAsync()
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("spawn stuffed", "spawned", new JsonObject { ["name"] = Wall, ["def"] = "Wall", ["stuff"] = "BlocksGranite" }, ct);
        // The client designates only once the wall has reached its game.
        await WaitInspect(i => Spawned(i, Wall));
        await Designate(client, Designator, new JsonObject { ["stuffDef"] = "Steel" }, Wall);
        string[] frames = ["Wall_ReplaceStuff"];
        try
        {
            await WaitInspect(i => Count(i, "counts", frames[0]) == 1, frames, 15);
        }
        catch (TimeoutException)
        {
            var now = await WaitInspect(count: frames);
            throw new CaseFailure($"{Count(now[0], "counts", frames[0])} replace frames on {Wall} on both peers after the client chose Steel: "
                + "the designation never reached the game");
        }

        await host.RequestAsync("name at", "named", new JsonObject { ["name"] = ReplaceFrame, ["at"] = Wall, ["kind"] = "frame" }, ct);
        var stuff = Value((await Things())[ReplaceFrame], "stuff");
        if (stuff != "Steel")
        {
            throw new CaseFailure($"{ReplaceFrame} stuff: {stuff} on both peers, wanted Steel");
        }

        return new JsonObject { ["stuff"] = stuff };
    }

    // Building a wall of another stuff over a wall makes a replace frame: the old wall stands until the frame is done,
    // then takes the new stuff, so the room it closes never opens.
    private async Task<JsonNode> BuildOverWallAsync()
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("spawn stuffed", "spawned", new JsonObject
        {
            // Room for the walls, and the steel west of them.
            ["name"] = RoomWall, ["def"] = "Wall", ["stuff"] = "WoodLog", ["platform"] = 5,
        }, ct);
        // The wall closes the west side of a room whose inside is the 3x3 square east of it.
        var ring = 0;
        for (var dx = 0; dx <= 4; dx++)
        {
            for (var dz = -2; dz <= 2; dz++)
            {
                if (((dx is 0 or 4) || (dz is -2 or 2)) && !((dx == 0) && (dz == 0)))
                {
                    await host.RequestAsync("spawn stuffed", "spawned", new JsonObject
                    {
                        ["name"] = $"{RoomWall} {++ring}", ["def"] = "Wall", ["stuff"] = "WoodLog", ["near"] = RoomWall, ["dx"] = dx, ["dz"] = dz,
                    }, ct);
                }
            }
        }

        await host.RequestAsync("spawn stuffed", "spawned", new JsonObject { ["name"] = Lamp, ["def"] = "StandingLamp", ["near"] = RoomWall, ["dx"] = 2 }, ct);
        await host.RequestAsync("roof", "roofed", new JsonObject { ["around"] = Lamp, ["radius"] = 1 }, ct);
        await DropMaterialsAsync("steel", "Steel", RoomWall);
        // Near the steel, outside the room: a colonist made inside it could not get out.
        await OnlyBuilderAsync(Builder, "steel");
        await BothHaveAsync();
        var before = await WaitPeersAsync(null, RoomReads, r => ReadValue(r, Lamp, "room.PsychologicallyOutdoors") == "False");
        string[] frames = ["Wall_ReplaceStuff"];
        // Earlier cases may have left replace frames of their own.
        var framesBefore = Count((await WaitInspect(count: frames))[0], "counts", frames[0]);
        await UiBuildOverAsync(RoomWall, "Wall", "Steel");
        await WaitInspect(i => Count(i, "counts", frames[0]) == framesBefore + 1, frames, 15);
        await host.InvokeAsync("resume", ct);
        await RunUntilThings(t => Value(t[RoomWall], "stuff") == "Steel", 240);
        var after = await WaitPeersAsync(null, RoomReads, r => ReadValue(r, Lamp, "room.CellCount") != null);
        foreach (var (thing, path) in RoomReads.Take(2))
        {
            if (ReadValue(after[0], thing, path) != ReadValue(before[0], thing, path))
            {
                throw new CaseFailure($"{thing} {path}: {ReadValue(before[0], thing, path)} before the wall was replaced, "
                    + $"{ReadValue(after[0], thing, path)} after, on both peers");
            }
        }

        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    private const string RockToggle = "Replace_Stuff.OverMineable.PlaySettings_BlueprintOverRockToggle";

    // Lays a platform around "name" on the home map and a fogged blueprint over "hidden" two cells east of it.
    private async Task MakePocketAsync(string anchor, string blueprint, string hidden, string blueprintDef, string? fogMap)
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("spawn stuffed", "spawned", new JsonObject { ["name"] = anchor, ["def"] = "Wall", ["stuff"] = "WoodLog", ["platform"] = 3 }, ct);
        var request = new JsonObject
        {
            ["name"] = blueprint, ["near"] = anchor, ["dx"] = 2, ["hidden"] = hidden, ["blueprint"] = blueprintDef, ["fog_map"] = fogMap,
        };
        await host.RequestAsync("fog pocket", "fogged", request, ct);
        await WaitInspect(i => Spawned(i, blueprint));
    }

    // Sends one synchronized request and waits until both peers have received a command since, so both have run it. The
    // host gets its own command back from the server too, a moment after the request returns. A desync does not stop the
    // wait: the case still names what diverged. Returns whether either peer reported one.
    private async Task<bool> SendAndWaitAsync(Func<Task> send)
    {
        var before = (await WaitPair()).Select(v => (int?)v["received_commands"] ?? 0).ToArray();
        await send();
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            var pair = new[] { await host.SnapshotAsync(ct), await client.SnapshotAsync(ct) };
            if ((((int?)pair[0]["received_commands"] ?? 0) > before[0]) && (((int?)pair[1]["received_commands"] ?? 0) > before[1]))
            {
                return pair.Any(v => (bool?)v["desynced"] == true);
            }

            if (DateTime.UtcNow >= deadline)
            {
                var missing = string.Join(" and ", new[] { host.Role, client.Role }
                    .Where((_, i) => ((int?)pair[i]["received_commands"] ?? 0) <= before[i]));
                var desync = pair.Any(v => (bool?)v["desynced"] == true) ? " after a desync" : "";
                throw new CaseFailure($"Command not received by {missing}{desync} in 30 s");
            }

            await Task.Delay(250, ct);
        }
    }

    // Each peer's view of whether the named thing is still spawned, taken one after the other while paused.
    private async Task<bool[]> SpawnedOnEachAsync(string name)
    {
        var spawned = new bool[2];
        for (var i = 0; i < 2; i++)
        {
            var peer = i == 0 ? host : client;
            try
            {
                spawned[i] = Spawned(await peer.RequestAsync("inspect", "inspected", new JsonObject(), ct), name);
            }
            catch (TimeoutException)
            {
                var desynced = (bool?)(await peer.SnapshotAsync(ct))["desynced"] == true;
                throw new CaseFailure(desynced
                    ? $"Multiplayer reported a desync, and the {peer.Role} no longer answers an inspect of {name}"
                    : $"The {peer.Role} did not answer an inspect of {name}");
            }
        }

        return spawned;
    }

    private static void CompareSpawned(string name, bool[] spawned, bool desynced, string gone, string why)
    {
        var also = desynced ? " (Multiplayer also reported a desync)" : "";
        if (spawned[0] != spawned[1])
        {
            throw new CaseFailure($"{name}: {(spawned[0] ? "kept" : gone)} on the host, {(spawned[1] ? "kept" : gone)} on the client; {why}{also}");
        }

        if (desynced)
        {
            throw new CaseFailure($"Multiplayer reported a desync, though {name} is {(spawned[0] ? "kept" : gone)} on both peers");
        }
    }

    // Unfogs the blueprint's cell in a command and reports whether each peer still has the blueprint.
    private async Task<JsonNode> UnfogAndCompareAsync(string blueprint, string why)
    {
        var desynced = await SendAndWaitAsync(() => host.RequestAsync("unfog", "unfogged", new JsonObject { ["at"] = blueprint }, ct));
        CompareSpawned(blueprint, await SpawnedOnEachAsync(blueprint), desynced, "destroyed", why);
        return Arr(await WaitInspect());
    }

    // Replace Stuff re-checks a blueprint when its cell is unfogged, unless it is still under fog, which it reads on the
    // viewed map; compat makes it read the blueprint's map. Without that, the host sees map A unfogged and destroys the
    // blueprint over the hidden wall, while the client looks at map B, fogged at the same cell, and keeps it.
    private async Task<JsonNode> FogWithSplitViewAsync()
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("new map", "map_created", new JsonObject { ["name"] = "B" }, ct, 180);
        await MakePocketAsync("rs3 base", "rs3 blueprint", "Wall", "Sandbags", "B");
        await client.RequestAsync("view", "view_requested", new JsonObject { ["map"] = "B" }, ct);
        try
        {
            await WaitPair(p => ((string?)p[1]["view"] == "map") && ((int?)p[1]["current_map"] != (int?)p[0]["current_map"]));
            return await UnfogAndCompareAsync("rs3 blueprint", "the fog check read each peer's viewed map");
        }
        finally
        {
            // Back to the home map, so later cases see the same map on both peers.
            await client.RequestAsync("view", "view_requested", new JsonObject(), ct);
        }
    }

    // The toggle is each player's own and Replace Stuff reads it inside the tick; compat re-checks with the mod's
    // default, on, on every peer. Without that, the host, with it off, refuses the blueprint over rock and destroys it,
    // while the client, with it on, keeps it.
    private async Task<JsonNode> FogWithTogglesAsync()
    {
        await MakePocketAsync("rs4 base", "rs4 blueprint", "Granite", "Wall", null);
        // Without compat the fog check reads the viewed map (RS03): both peers look at the home map, where the pocket is.
        await WaitPair(p => p.All(v => ((string?)v["view"] == "map")
            && ((int?)v["current_map"] == v["maps"]!.AsArray().Min(m => (int)m!["id"]!))), 15);
        await host.RequestAsync("set static", "set", new JsonObject { ["type"] = RockToggle, ["path"] = "blueprintOverRock", ["value"] = "false" }, ct);
        try
        {
            return await UnfogAndCompareAsync("rs4 blueprint", "the placement check read each player's blueprint-over-rock toggle");
        }
        finally
        {
            await host.RequestAsync("set static", "set", new JsonObject { ["type"] = RockToggle, ["path"] = "blueprintOverRock", ["value"] = "true" }, ct);
        }
    }

    // Replace Stuff cancels what was planned above a bridge when the bridge is cancelled, unless the local player has it
    // selected; compat ignores the selection in multiplayer. Without that, the host keeps its selected wall blueprint and
    // the client removes it.
    private async Task<JsonNode> BridgeCancelAsync()
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("spawn stuffed", "spawned", new JsonObject { ["name"] = "rs5 base", ["def"] = "Wall", ["stuff"] = "WoodLog", ["platform"] = 3 }, ct);
        await host.RequestAsync("bridge pocket", "bridged", new JsonObject
        {
            ["bridge"] = "rs5 bridge", ["name"] = "rs5 wall", ["near"] = "rs5 base", ["dx"] = 2, ["blueprint"] = "Wall",
        }, ct);
        await WaitInspect(i => Spawned(i, "rs5 wall") && Spawned(i, "rs5 bridge"));
        await host.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray("rs5 wall") }, ct);
        var desynced = await SendAndWaitAsync(() => host.RequestAsync("cancel", "cancelled", new JsonObject { ["name"] = "rs5 bridge" }, ct));
        var spawned = await SpawnedOnEachAsync("rs5 wall");
        await host.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray() }, ct);
        CompareSpawned("rs5 wall", spawned, desynced, "cancelled", "the bridge cancel read each player's selection");
        return Arr(await WaitInspect());
    }

    private static (string Thing, string Path)[] ShelfReads(string shelf)
    {
        return [(shelf, "settings.Priority"), (shelf, "settings.filter.AllowedDefCount"), (shelf, "settings.filter.AnyAllowedDef")];
    }

    // A platform with a building of "def" made of "stuff" two cells east of its centre, steel west of it, and a colonist
    // who only builds and hauls.
    private async Task BuildSiteAsync(string anchor, string name, string def, string stuff, string builder, string material = "Steel")
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("spawn stuffed", "spawned", new JsonObject { ["name"] = anchor, ["def"] = "Wall", ["stuff"] = "WoodLog", ["platform"] = 4 }, ct);
        await host.RequestAsync("spawn stuffed", "spawned", new JsonObject
        {
            ["name"] = name, ["def"] = def, ["stuff"] = stuff, ["near"] = anchor, ["dx"] = 2,
        }, ct);
        await DropMaterialsAsync(anchor + " steel", material, anchor);
        await OnlyBuilderAsync(builder, anchor + " steel");
        await WaitInspect(i => Spawned(i, name) && Spawned(i, builder));
    }

    // Makes "name", a colonist near "near" who only builds and hauls, and the only one who builds, at the top skill. The
    // colonists the game starts with, and earlier cases' builders, could build too: one that takes the case's frame at a
    // low skill builds it for hours while the case's builder waits. A generated colonist's own skill could be as low, and
    // a low skill also fails constructions.
    private async Task OnlyBuilderAsync(string name, string near)
    {
        await host.RequestAsync("work off", "work_off", new JsonObject { ["work"] = "Construction" }, ct);
        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = name, ["near"] = near, ["work"] = new JsonArray("Construction", "Hauling"), ["only"] = true,
        }, ct);
        await host.RequestAsync("skill", "skill_set", new JsonObject { ["pawn"] = name, ["skill"] = "Construction", ["level"] = 20 }, ct);
    }

    // Three stacks west of "near", three times a building's cost: a failed construction destroys half of what was
    // delivered and the frame then takes its whole cost again, so its cost alone could never finish it.
    private async Task DropMaterialsAsync(string name, string def, string near)
    {
        for (var dz = -1; dz <= 1; dz++)
        {
            await host.RequestAsync("drop", "dropped", new JsonObject
            {
                ["name"] = dz == 0 ? name : $"{name} {dz + 2}", ["def"] = def, ["count"] = 75, ["near"] = near, ["dx"] = -2, ["dz"] = dz,
            }, ct);
        }
    }

    private Task UiBuildOverAsync(string thing, string def, string stuff)
    {
        return client.RequestAsync("ui call", "ui_called", new JsonObject
        {
            ["type"] = "LiveTests.Actions", ["method"] = "BuildOver", ["args"] = new JsonArray(thing, def, stuff),
        }, ct);
    }

    // A workbench rebuilt in another stuff is a replace frame: when it is done the old bench takes the new stuff and
    // keeps its bills, the same bill objects. A player does it with the replace designator: building a bench over a bench
    // is refused, as their interaction spots overlap. The bench starts as steel and the client picks wood, which a
    // designator reset to its default (RS01) would also reach.
    private async Task<JsonNode> BenchBillsAsync()
    {
        await BuildSiteAsync("rs6 base", "rs6 bench", "TableButcher", "Steel", "rs6 builder", "WoodLog");
        for (var i = 0; i < 2; i++)
        {
            await host.RequestAsync("add bill", "bill_added", new JsonObject { ["on"] = "rs6 bench", ["recipe"] = "ButcherCorpseFlesh", ["pawn"] = "rs6 builder" }, ct);
        }

        var bills = new JsonObject { ["bills"] = new JsonArray("rs6 bench") };
        var before = await WaitPeersAsync(bills, [], r => r["state"]?["bills"]?["rs6 bench"]?.AsArray().Count == 2);
        await Designate(client, Designator, new JsonObject { ["stuffDef"] = "WoodLog" }, "rs6 bench");
        await host.InvokeAsync("resume", ct);
        await RunUntilThings(t => Value(t["rs6 bench"], "stuff") == "WoodLog", 240);
        var after = await WaitPeersAsync(bills, []);
        if (!JsonNode.DeepEquals(before[0]["state"]?["bills"], after[0]["state"]?["bills"]))
        {
            throw new CaseFailure($"rs6 bench bills: {before[0]["state"]?["bills"]?.ToJsonString()} before the rebuild, "
                + $"{after[0]["state"]?["bills"]?.ToJsonString()} after, on both peers");
        }

        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    // A small shelf built over a shelf is a new thing; Replace Stuff copies the old shelf's storage settings to it on the
    // tick after it spawns. Shelves have no replace tag in vanilla, so the case gives them one, as Replace Stuff's lists
    // do for storage mods.
    private async Task<JsonNode> ShelfSettingsAsync()
    {
        await host.RequestAsync("replace tag", "tagged", new JsonObject { ["tag"] = "LiveTestShelves", ["defs"] = new JsonArray("Shelf", "ShelfSmall") }, ct);
        await BuildSiteAsync("rs6s base", "rs6 shelf", "Shelf", "WoodLog", "rs6s builder");
        await host.RequestAsync("storage", "storage_set", new JsonObject { ["on"] = "rs6 shelf", ["allow"] = "Steel", ["priority"] = "Important" }, ct);
        string[] shelves = ["ShelfSmall"];
        var count = Count((await WaitInspect(count: shelves))[0], "counts", shelves[0]);
        await UiBuildOverAsync("rs6 shelf", "ShelfSmall", "Steel");
        await host.InvokeAsync("resume", ct);
        await RunUntil(i => Count(i, "counts", shelves[0]) == count + 1, shelves, 240);
        await host.RequestAsync("name at", "named", new JsonObject { ["name"] = "rs6 small", ["at"] = "rs6s base", ["dx"] = 2, ["kind"] = "building", ["def"] = "ShelfSmall" }, ct);
        return await CheckShelfAsync("rs6 small", "the copy queued for the next tick never ran");
    }

    // The copy waits for the next tick in a scheduler the game does not save; compat makes it at once in multiplayer.
    // Without that, a join point made before that tick drops it: making the join point reloads the host's game too, so
    // neither peer runs it and the shelf keeps the default settings on both.
    private async Task<JsonNode> ShelfRejoinAsync()
    {
        await host.RequestAsync("replace tag", "tagged", new JsonObject { ["tag"] = "LiveTestShelves", ["defs"] = new JsonArray("Shelf", "ShelfSmall") }, ct);
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("spawn stuffed", "spawned", new JsonObject { ["name"] = "rs7 base", ["def"] = "Wall", ["stuff"] = "WoodLog", ["platform"] = 3 }, ct);
        await host.RequestAsync("spawn stuffed", "spawned", new JsonObject
        {
            ["name"] = "rs7 shelf", ["def"] = "Shelf", ["stuff"] = "WoodLog", ["near"] = "rs7 base", ["dx"] = 2,
        }, ct);
        await host.RequestAsync("storage", "storage_set", new JsonObject { ["on"] = "rs7 shelf", ["allow"] = "Steel", ["priority"] = "Important" }, ct);
        await WaitInspect(i => Spawned(i, "rs7 shelf"));
        await host.RequestAsync("spawn over", "spawned", new JsonObject { ["name"] = "rs7 small", ["def"] = "ShelfSmall", ["stuff"] = "Steel", ["over"] = "rs7 shelf" }, ct);
        await WaitInspect(i => Spawned(i, "rs7 small"));
        await WarmJoinAsync();
        await host.InvokeAsync("resume", ct);
        await RunUntil(i => (int)i["tick"]! > 0, timeoutSeconds: 10);
        await Task.Delay(1000, ct);
        await host.InvokeAsync("pause", ct);
        return await CheckShelfAsync("rs7 small", "the copy queued for the next tick was not in the join point the warm join made");
    }

    // The new shelf holds only steel at Important on both peers, as the old one did.
    private async Task<JsonNode> CheckShelfAsync(string shelf, string why)
    {
        await host.InvokeAsync("pause", ct);
        var reads = new JsonObject[2];
        for (var i = 0; i < 2; i++)
        {
            reads[i] = await ReadAsync(i == 0 ? host : client, ShelfReads(shelf));
        }

        foreach (var (thing, path) in ShelfReads(shelf))
        {
            var key = thing + ":" + path;
            if ((string?)reads[0][key] != (string?)reads[1][key])
            {
                throw new CaseFailure($"{thing} {path}: host {reads[0][key]}, client {reads[1][key]}");
            }
        }

        if (((string?)reads[0][shelf + ":settings.Priority"] != "Important") || ((string?)reads[0][shelf + ":settings.filter.AllowedDefCount"] != "1"))
        {
            throw new CaseFailure($"{shelf} kept its default settings on both peers ({why}): {reads[0].ToJsonString()}");
        }

        return new JsonObject { ["host"] = reads[0].DeepClone(), ["client"] = reads[1].DeepClone() };
    }
}
