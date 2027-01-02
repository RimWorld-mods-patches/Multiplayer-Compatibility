using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Map Preview with Geological Landforms: the client looks at the world and selects tiles, and its game alone generates
/// their previews, on the mod's own thread and with the game's own map generator. The colony runs meanwhile, and a caravan
/// makes both games generate a real map. A player also rerolls the map seed of a tile, which must be the same for everyone.
/// </summary>
internal sealed class MapPreviewSuite : CompatSuite
{
    private const string Landforms = "m00nl1ght.geologicallandforms";

    private const string Workshop = "https://steamcommunity.com/sharedfiles/filedetails/?id=";

    // The third button of the time controls.
    private const string Speed3 = "Superfast";

    private const string Reroll = "ButtonRerollMap";

    private const string Undo = "ButtonRerollMapUndo";

    // Its maps ask for the tile's seed in more places than one without a landform does.
    private const string Valley = "GL_Valley";

    // Rerolled before the game is hosted.
    private const string Cliff = "GL_Cliff";

    private const int Tiles = 10;

    // The caravan's last ticks before the client begins to select tiles. The first preview is held until the map begins.
    private const int ArrivalTicks = 60;

    // For a difference to show as a desync.
    private const int TicksAfter = 1000;

    private const int GenerateSeconds = 180;

    // The previews of the reroll window to wait for, and the one to choose: not the first, which has the tile's own seed.
    private const int WindowPreviews = 4;

    private const int Choice = 2;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "map-preview",
        "Map Preview's previews during play, next to a running colony and a real map",
        [],
        (h, c, t) => new MapPreviewSuite(h, c, t),
        // Not the sterile map of the other suites: plants, animals and weather draw random numbers all the time, so that a
        // preview that takes one shows as a desync.
        startingGame: new StartingGame("map-preview", NoThreats: true)) with
    {
        // Geological Landforms asks to load before Multiplayer, which otherwise misses the types that it loads itself.
        Mods =
        [
            new(Landforms, "Geological Landforms", Workshop + "2773943594"),
            Multiplayer,
            Compat,
            new("m00nl1ght.mappreview", "Map Preview", Workshop + "2800857642"),
        ],
    };

    // The tile that the host rerolled before the game was hosted, and its seed.
    private (int Tile, int Seed) _early;

    public MapPreviewSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "MPV";

    protected override string[] CompatFor => [Landforms, "m00nl1ght.mappreview"];

    protected override bool ResyncAfterFailure => true;

    // As a game hosted from Multiplayer's window has them: the preview thread's random numbers pass through them too.
    protected override bool DesyncTraces => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("MPV01", "Client selects ten world tiles in a row while the colony runs at speed 3; no desync, and both keep the speed",
                () => AttributedAsync(BrowseAsync)),
            new("MPV02", "A caravan arrives at a new site while the client's game generates a preview; both games generate the same map",
                () => AttributedAsync(() => ArriveAsync("travellers", "site", gap: false))),
            new("MPV03", "A caravan arrives just before the client's game begins with a preview; the preview waits for the real map",
                () => AttributedAsync(() => ArriveAsync("followers", "second site", gap: true))),
            new("MPV04", "Client rerolls a tile's map seed from the toolbar, then resets it; both have the same seed",
                () => AttributedAsync(RerollAsync)),
            new("MPV05", "Client rerolls in the window with previews; its previews change nobody's seed, only the choice does, for both",
                () => AttributedAsync(ChooseAsync)) { NeedsWindow = true },
            new("MPV08", "Client confirms the window's first preview, the seed the tile had when it opened, after the host rerolled it; both get that seed",
                () => AttributedAsync(ChooseFirstAsync)) { NeedsWindow = true },
            new("MPV06", "A map is generated on a tile that the client rerolled; both games use the new seed and generate the same map",
                () => AttributedAsync(GenerateAsync)),
            new("MPV07", "Client leaves and joins again; it gets the seeds that were rerolled before",
                () => WithOrdinaryPauseAsync(() => AttributedAsync(JoinAsync))),
        ];
    }

    // Single player: previews and rerolls work as without compat's patch, and the seed goes into the hosted game.
    protected override async Task BeforeHostingAsync()
    {
        await host.RequestAsync("view", "view_requested", new JsonObject { ["world"] = true }, ct);
        var (tile, seed) = await SelectAsync(host, Cliff);
        await PressAsync(host, Reroll);
        await WaitPreviewAsync(host, tile, seed + 1);
        _early = (tile, seed + 1);
        var seeds = (await host.RequestAsync("state", "state", new JsonObject { ["map_seeds"] = true }, ct))["map_seeds"]!;
        if (SeedOf(seeds, tile) != (seed + 1))
        {
            throw new CaseFailure($"The host's reroll in single player did not change the seed: {seeds.ToJsonString()}");
        }

        await host.RequestAsync("view", "view_requested", [], ct);
    }

    private async Task<JsonNode> BrowseAsync()
    {
        await client.RequestAsync("view", "view_requested", new JsonObject { ["world"] = true }, ct);
        await WaitPair(p => (string?)p[1]["view"] == "world");
        JsonObject[] own;
        await host.RequestAsync("resume at", "speed_requested", new JsonObject { ["speed"] = Speed3 }, ct);
        try
        {
            await WaitPair(p => p.All(v => (string?)v["maps"]?[0]?["speed"] == Speed3));
            await Both(p => p.EventAsync("watch speeds", "watching_speeds", ct));
            await client.RequestAsync("browse tiles", "browsing", new JsonObject { ["count"] = Tiles }, ct);
            await WaitBrowsedAsync();
            own = await Both(OwnAsync);
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }

        var evidence = new JsonObject { ["host"] = own[0], ["client"] = own[1] };
        RequirePreviews(own[1], evidence);
        foreach (var (peer, state) in new[] { (host, own[0]), (client, own[1]) })
        {
            var speeds = state["speeds"]!.AsArray().Select(s => (string?)s).ToList();
            if ((speeds.Count != 1) || (speeds[0] != $"map {Speed3}, game {Speed3}"))
            {
                throw new CaseFailure($"The {peer.Role}'s speed changed while the client selected tiles: {string.Join("; ", speeds)}", evidence);
            }
        }

        // A game that a preview set going again would not stop here.
        await WaitPair(p => p.All(MultiplayerAcceptance.Paused));
        evidence["after"] = await RunOnAsync();
        return evidence;
    }

    private async Task<JsonNode> ArriveAsync(string caravan, string site, bool gap)
    {
        var pawn = caravan + " pawn";
        await host.RequestAsync("view", "view_requested", [], ct);
        await client.RequestAsync("view", "view_requested", [], ct);
        await WaitPair(p => p.All(v => (string?)v["view"] == "map"));
        await host.RequestAsync("colonist", "spawned", new JsonObject { ["name"] = pawn }, ct);
        await WaitInspect(i => Spawned(i, pawn));
        var made = await host.RequestAsync("preview site", "preview_site_made", new JsonObject { ["name"] = site }, ct);
        var tile = (int)made["tile"]!;
        await host.RequestAsync("caravan", "caravan_formed",
            new JsonObject { ["name"] = caravan, ["pawns"] = new JsonArray(pawn) }, ct);
        // The state fails on a game that doesn't know the caravan by its name yet.
        await BothHaveAsync();
        await WaitState(new JsonObject { ["world_objects"] = new JsonArray(caravan, site) });
        // The client now looks at the world.
        var sent = await SendCaravan(client, caravan, site, "ApproachSite");
        await WaitCaravanSentAsync(sent);
        // A costly tile alone takes up to 30,000 ticks.
        await RunAndStopAsync("caravan near", new JsonObject { ["caravan"] = caravan, ["ticks"] = 2000, ["within"] = 60_000 },
            "Ultrafast", timeoutSeconds: 600);

        var before = (await WaitState(new JsonObject { ["all_maps"] = true }))[0]["all_maps"]!.AsObject().Count;
        await client.RequestAsync("browse tiles", "browsing",
            new JsonObject { ["count"] = Tiles, ["caravan"] = caravan, ["ticks"] = ArrivalTicks, ["gap"] = gap }, ct);
        await RunUntilArrivedAsync(sent, speed: Speed3);
        await WaitBrowsedAsync();
        var own = await Both(OwnAsync);
        var evidence = new JsonObject { ["host"] = own[0], ["client"] = own[1] };
        RequirePreviews(own[1], evidence);
        foreach (var (peer, state) in new[] { (host, own[0]), (client, own[1]) })
        {
            if ((string?)MapOf(state, tile)?["error"] is { } error)
            {
                throw new CaseFailure($"The site's map was not generated on the {peer.Role}: {error.Split('\n')[0]}", evidence);
            }
        }

        if (MapOf(own[1], tile)?[gap ? "before_preview_of" : "during_preview_of"] is null)
        {
            throw new CaseFailure($"setup: no preview was {(gap ? "about to begin" : "under way")} on the client when the site's map "
                + "was generated", evidence);
        }

        evidence["maps"] = Arr(await WaitState(new JsonObject { ["all_maps"] = true },
            s => s["all_maps"]!.AsObject().Count == (before + 1)));
        // Checked after the maps, so that a map that differs is reported as such.
        RequireApart(own[1], evidence);

        evidence["after"] = await RunOnAsync();
        return evidence;
    }

    private async Task<JsonNode> RerollAsync()
    {
        await ViewWorldAsync(client);
        var (tile, seed) = await SelectAsync(client, Valley);
        await PressAsync(client, Reroll);
        var evidence = new JsonObject { ["rerolled"] = Arr(await WaitSeedsAsync(tile, seed + 1)) };
        // The client's own preview follows, and its toolbar then offers the reset.
        await WaitPreviewAsync(client, tile, seed + 1);
        await PressAsync(client, Undo);
        evidence["reset"] = Arr(await WaitSeedsAsync(tile, null));
        await WaitPreviewAsync(client, tile, seed);
        evidence["after"] = await RunOnAsync();
        return evidence;
    }

    private async Task<JsonNode> ChooseAsync()
    {
        await ViewWorldAsync(host);
        await ViewWorldAsync(client);
        var (tile, seed) = await SelectAsync(client, Valley);
        await SelectAsync(host, Valley);

        // The host rerolls while the client only looks at the window's previews, then closes it.
        await OpenWindowAsync();
        var evidence = new JsonObject { ["previewing"] = Arr(await WaitSeedsAsync(tile, null)) };
        await PressAsync(host, Reroll);
        await WaitSeedsAsync(tile, seed + 1);
        await client.RequestAsync("close reroll window", "reroll_window_closed", [], ct);
        await BothHaveAsync();
        evidence["closed"] = Arr(await WaitSeedsAsync(tile, seed + 1));
        // The toolbar is disabled while a preview is generated.
        await UntilOwnAsync(client, s => s["previews"]!.AsArray().All(p => p!["to"] is not null), "did not finish its previews");

        // Its window now begins with the host's seed.
        var chosen = seed + 1 + Choice;
        var shown = await OpenWindowAsync();
        evidence["previewing_again"] = Arr(await WaitSeedsAsync(tile, seed + 1));
        await ConfirmAsync(Choice);
        evidence["chosen"] = Arr(await WaitSeedsAsync(tile, chosen));
        // What the client chose by is what both then see: each preview used its own seed, not the world's.
        var pictures = new JsonObject
        {
            ["chosen"] = shown.Single(p => (int)p["seed"]! == chosen)["picture"]!.DeepClone(),
            ["host"] = (await WaitPreviewAsync(host, tile, chosen))["picture"]!.DeepClone(),
            ["client"] = (await WaitPreviewAsync(client, tile, chosen))["picture"]!.DeepClone(),
        };
        evidence["pictures"] = pictures;
        if (pictures.Select(p => (int)p.Value!).Distinct().Count() != 1)
        {
            throw new CaseFailure($"The previews of seed {chosen} differ: {pictures.ToJsonString()}", evidence);
        }

        if (shown.Select(p => (int)p["picture"]!).Distinct().Count() != shown.Count)
        {
            throw new CaseFailure("The window showed the same preview for different seeds", evidence);
        }

        await PressAsync(client, Undo);
        await WaitSeedsAsync(tile, null);
        evidence["after"] = await RunOnAsync();
        return evidence;
    }

    // The host's reroll arrives while the client's window is open, and the client then confirms the seed that the tile had
    // before. That is a choice like any other, not a window closed without one.
    private async Task<JsonNode> ChooseFirstAsync()
    {
        await ViewWorldAsync(host);
        await ViewWorldAsync(client);
        var (tile, seed) = await SelectAsync(client, Valley);
        await SelectAsync(host, Valley);
        var evidence = new JsonObject { ["before"] = Arr(await WaitSeedsAsync(tile, null)) };

        // The tile's original seed, which the mod sets by a reset.
        await OpenWindowAsync();
        await PressAsync(host, Reroll);
        await WaitSeedsAsync(tile, seed + 1);
        evidence["confirmed_original"] = await ConfirmAsync(0);
        evidence["original"] = Arr(await WaitSeedsAsync(tile, null));
        await WaitPreviewAsync(client, tile, seed);
        await WaitPreviewAsync(host, tile, seed);

        // A seed that was rerolled before, which it sets by a commit.
        await PressAsync(client, Reroll);
        await WaitSeedsAsync(tile, seed + 1);
        await WaitPreviewAsync(client, tile, seed + 1);
        await WaitPreviewAsync(host, tile, seed + 1);
        await OpenWindowAsync();
        await PressAsync(host, Reroll);
        await WaitSeedsAsync(tile, seed + 2);
        evidence["confirmed_rerolled"] = await ConfirmAsync(0);
        evidence["rerolled"] = Arr(await WaitSeedsAsync(tile, seed + 1));
        await WaitPreviewAsync(client, tile, seed + 1);

        await PressAsync(client, Undo);
        await WaitSeedsAsync(tile, null);
        evidence["after"] = await RunOnAsync();
        return evidence;
    }

    private async Task<JsonNode> GenerateAsync()
    {
        await ViewWorldAsync(client);
        var (tile, seed) = await SelectAsync(client, Valley);
        await PressAsync(client, Reroll);
        await WaitSeedsAsync(tile, seed + 1);
        // The action needs a map in view.
        await host.RequestAsync("view", "view_requested", [], ct);
        await WaitPair(p => (string?)p[0]["view"] == "map");
        var made = await host.RequestAsync("landform map", "landform_map_made",
            new JsonObject { ["name"] = "rerolled", ["landform"] = Valley }, ct, timeoutSeconds: GenerateSeconds);
        await BothHaveAsync(GenerateSeconds);
        var maps = await WaitState(new JsonObject { ["map_contents"] = new JsonObject { ["map"] = "rerolled" } });
        var own = await Both(OwnAsync);
        var evidence = new JsonObject
        {
            ["made"] = made.DeepClone(),
            ["map"] = maps[0]["map_contents"]!.DeepClone(),
            ["host"] = MapOf(own[0], tile)?.DeepClone(),
            ["client"] = MapOf(own[1], tile)?.DeepClone(),
        };
        foreach (var state in own)
        {
            if ((int?)MapOf(state, tile)?["seed"] != (seed + 1))
            {
                throw new CaseFailure($"The map on tile {tile} was not generated with the seed {seed + 1} that the client chose", evidence);
            }
        }

        evidence["after"] = await RunOnAsync();
        return evidence;
    }

    private async Task<JsonNode> JoinAsync()
    {
        await ViewWorldAsync(client);
        var (tile, seed) = await SelectAsync(client, Valley);
        await PressAsync(client, Reroll);
        await WaitSeedsAsync(tile, seed + 1);
        // The mod logs errors when a game is left in the middle of a preview.
        await WaitPreviewAsync(client, tile, seed + 1);
        var evidence = new JsonObject { ["join"] = await WarmJoinAsync() };
        var seeds = await WaitSeedsAsync(tile, seed + 1);
        evidence["seeds"] = Arr(seeds);
        if (SeedOf(seeds[0]["map_seeds"]!, _early.Tile) != _early.Seed)
        {
            throw new CaseFailure($"Tile {_early.Tile} lost the seed {_early.Seed} that the host gave it before hosting", evidence);
        }

        evidence["after"] = await RunOnAsync();
        return evidence;
    }

    private async Task ViewWorldAsync(Peer peer)
    {
        await peer.RequestAsync("view", "view_requested", new JsonObject { ["world"] = true }, ct);
        await WaitPair(p => (string?)p[peer == host ? 0 : 1]["view"] == "world");
    }

    // Selects the nearest free tile with the landform. Returns it, and the seed that its preview had.
    private async Task<(int Tile, int Seed)> SelectAsync(Peer peer, string landform)
    {
        await peer.RequestAsync("browse tiles", "browsing", new JsonObject { ["landform"] = landform }, ct);
        var own = await UntilOwnAsync(peer, s => !(bool)s["browsing"]!, "did not select the tile");
        RequirePreviews(own, own, 1);
        var browsed = own["browsed"]![0]!;
        return ((int)browsed["tile"]!, (int)browsed["seed"]!);
    }

    private Task<JsonObject> PressAsync(Peer peer, string button, bool window = false)
    {
        return peer.RequestAsync("map toolbar", "map_toolbar_pressed", new JsonObject { ["button"] = button, ["window"] = window }, ct);
    }

    // Opens the client's reroll window. Returns the previews that it shows first.
    private async Task<List<JsonNode>> OpenWindowAsync()
    {
        var before = (await OwnAsync(client))["previews"]!.AsArray().Count;
        await PressAsync(client, Reroll, window: true);
        var own = await UntilOwnAsync(client, s => s["previews"]!.AsArray().Skip(before).Count(p => p!["to"] is not null) >= WindowPreviews,
            "did not show the previews of its reroll window");
        var shown = own["previews"]!.AsArray().Skip(before).Take(WindowPreviews).Select(p => p!).ToList();
        return shown.Any(p => p["error"] is not null) || (own["window"] is null)
            ? throw new CaseFailure("The client's reroll window failed", own)
            : shown;
    }

    // Clicks the confirm button of a preview in the client's reroll window, which closes the window.
    private async Task<JsonNode> ConfirmAsync(int index)
    {
        var confirmed = await DrawnAsync(client, "confirm reroll", "reroll_confirmed", new JsonObject { ["index"] = index });
        await UntilOwnAsync(client, s => s["window"] is null, "did not close its reroll window");
        return confirmed.DeepClone();
    }

    // Until the peer's last preview is that of the tile with the seed.
    private async Task<JsonNode> WaitPreviewAsync(Peer peer, int tile, int seed)
    {
        var own = await UntilOwnAsync(peer, s => s["previews"]!.AsArray().LastOrDefault() is { } last
            && ((int)last["tile"]! == tile) && ((int)last["seed"]! == seed) && (last["to"] is not null),
            $"did not preview tile {tile} with the seed {seed}");
        var last = own["previews"]!.AsArray().Last()!;
        return last["error"] is null ? last : throw new CaseFailure($"The {peer.Role}'s preview failed", own);
    }

    // The same seeds for both, with this one for the tile, or none.
    private Task<JsonObject[]> WaitSeedsAsync(int tile, int? seed)
    {
        return WaitState(new JsonObject { ["map_seeds"] = true }, s => SeedOf(s["map_seeds"]!, tile) == seed);
    }

    private static int? SeedOf(JsonNode seeds, int tile)
    {
        return (int?)seeds[$"tile {tile}"];
    }

    private static JsonNode? MapOf(JsonObject state, int tile)
    {
        return state["maps"]!.AsArray().LastOrDefault(m => (int)m!["tile"]! == tile);
    }

    // No preview was generated while a real map was.
    private static void RequireApart(JsonObject state, JsonObject evidence)
    {
        foreach (var map in state["maps"]!.AsArray())
        {
            var from = (long)map!["from"]! + (long)map["waited"]!;
            var to = (long)map["to"]!;
            if (state["previews"]!.AsArray().FirstOrDefault(p => ((long)p!["from"]! < to) && ((long)p["to"]! > from)) is { } preview)
            {
                throw new CaseFailure($"The client generated a preview of tile {preview["tile"]} at the same time as the map of tile "
                    + $"{map["tile"]}", evidence);
            }
        }
    }

    // What a peer's own game did.
    private async Task<JsonObject> OwnAsync(Peer peer)
    {
        var state = await peer.RequestAsync("state", "state", new JsonObject { ["map_previews"] = true }, ct);
        return state["map_previews"]!.DeepClone().AsObject();
    }

    // Also before the game is hosted, so it does not compare the two.
    private async Task<JsonObject> UntilOwnAsync(Peer peer, Func<JsonObject, bool> condition, string failure)
    {
        JsonObject own = [];
        await Until(async () => condition(own = await OwnAsync(peer)), 90, $"The {peer.Role} {failure}");
        return own;
    }

    // A desync during the wait fails at once.
    private async Task WaitBrowsedAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds((Tiles * 30) + 60);
        var looks = new Looks();
        while ((bool)(await OwnAsync(client))["browsing"]!)
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new CaseFailure("The client did not get through its tiles", await OwnAsync(client));
            }

            await WaitPair();
            await looks.NextAsync(ct);
        }
    }

    // Without previews the case shows nothing.
    private static void RequirePreviews(JsonObject state, JsonObject evidence, int tiles = Tiles)
    {
        var browsed = state["browsed"]!.AsArray();
        var failed = browsed.Where(b => (string?)b!["error"] is not null)
            .Select(b => $"tile {b!["tile"]}: {((string)b["error"]!).Split('\n')[0]}").ToList();
        if (failed.Count > 0)
        {
            throw new CaseFailure($"{failed.Count} of the player's previews failed: {string.Join("; ", failed)}", evidence);
        }

        var without = browsed.Where(b => !(bool)b!["previewed"]!).Select(b => b!["tile"]!.ToJsonString()).ToList();
        if ((browsed.Count != tiles) || (without.Count > 0))
        {
            throw new CaseFailure($"The player selected {browsed.Count} of {tiles} tiles; no preview for: {string.Join(", ", without)}", evidence);
        }
    }

    private async Task<JsonNode> RunOnAsync()
    {
        await RunAndStopAsync("ticks", new JsonObject { ["count"] = TicksAfter }, Speed3);
        return Arr(await WaitState(new JsonObject { ["all_maps"] = true }));
    }
}
