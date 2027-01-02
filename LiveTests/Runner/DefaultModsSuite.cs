using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-299: nice to have with the next update of this suite: wait and pause in one request
// (RunAndStopAsync). Don't run the suite only for this.
/// <summary>
/// A player's own mod list, in its load order: the host and the client start with every mod, compat initializes for
/// each mod it patches, and the colony runs for an in-game hour on both. Any error a game logs while loading or
/// running fails the run, so a clean pass means the list starts and plays without exceptions. Mods whose About.xml
/// does not list 1.7 are loaded anyway, as RimWorld does for the player.
/// </summary>
internal sealed class DefaultModsSuite : CompatSuite
{
    // An in-game hour.
    private const int RunTicks = 2500;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "default-mods",
        "A player's default mod list starts and plays without errors",
        [
            Mod("m00nl1ght.geologicallandforms", "Geological Landforms", 2773943594),
            Compat,
            Mod("frozensnowfox.betterexplorationloot", "[FSF] Better Exploration Loot", 3526957922),
            Mod("frozensnowfox.filthvanisheswithrainandtime", "[FSF] Filth Vanishes With Rain And Time", 1508341791),
            Mod("tradingpost.programmerlily.com", "[PL] Trading Spot", 3507108484),
            Mod("unlimitedhugs.hugslib", "HugsLib", 818773962),
            Mod("unlimitedhugs.allowtool", "Allow Tool", 761421485),
            Mod("drinks.autobillrestore", "Auto Bill Restore", 3542342928),
            Mod("chaoticenrico.bettermountains", "Better Mountains", 3539609161),
            Mod("jm.bettertraders", "Better Traders", 2012774042),
            Mod("chaoticenrico.bettertrees", "Better Trees", 3539609975),
            Mod("memegoddess.buildfrominventory", "Build From Inventory - Continued", 3534185281),
            Mod("dogard.butcherspoilingfirst", "Butcher Spoiling First", 3603496749),
            Mod("syrus.caravanmoodbuff", "Caravan Mood Buff", 2680751877),
            Mod("petetimessix.categorizedcleaning.combo", "Categorized Cleaning - Combo", 3521792891),
            Mod("imranfish.xmlextensions", "XML Extensions", 2574315206),
            Mod("kattalisk.chemfuelproductionxp", "Chemfuel Production Gives XP", 3539076000),
            Mod("ih.clean.textures", "Clean Textures", 2865361569),
            Mod("ih.clean.textures.soil", "Clean Textures - Less Grass", 3061095040),
            Mod("avilmask.commonsense", "Common Sense", 1561769193),
            Mod("dogard.cookspoilingfirst", "Cook Spoiling First", 3613496333),
            Mod("memegoddess.tdfindlib", "TD Find Lib - Continued", 3529443295),
            Mod("memegoddess.ctrlf", "Ctrl F - Continued", 3529520961),
            Mod("caesarv6.damageindicators", "Damage Indicators [1.7]", 2016331497),
            Mod("gondragon.defensivepositions", "Defensive Positions - Forked", 3550360467),
            Mod("garwel.destroyitem", "Destroy Item", 2423311270),
            Mod("mlie.eatspoilingfoodfirst", "Eat Spoiling Food First (Continued)", 3092186754),
            Mod("hawkwood.floorsarealmostworthless", "Floors Are (Absolutely) Worthless", 2960126462),
            Mod("stevezero.fullarmorhandsfeet", "Full Armor - Hands and Feet [1.6]", 3530977354),
            Mod("mlie.justputitoverthere", "Just Put It Over There", 2856471776),
            Mod("m00nl1ght.mappreview", "Map Preview", 2800857642),
            Mod("memegoddess.mealsonwheels", "Meals On Wheels - Continued", 3538082807),
            Mod("haplo.miscellaneous.training", "Misc. Training", 717575199),
            Mod("andromeda.nicehealthtab", "Nice Health Tab", 3328729902),
            Mod("vesper.notmyfault", "Not My Fault", 2870045856),
            Mod("chaoticenrico.nuzzleme", "Nuzzle Me", 3573691945),
            Mod("andromeda.pawnquickinfo", "Pawn quick info", 3078081326),
            Mod("mehni.pickupandhaul", "Pick Up And Haul", 1279012058),
            Mod("m00nl1ght.unofficialupdates.preparelanding", "Prepare Landing (Continued)", 3221125358),
            Mod("dawnsglow.qualcolor", "Quality Colors (Continued)", 3513846773),
            Mod("hatti.qualitybuilder", "QualityBuilder Unofficial 1.6", 3512466087),
            Mod("lucifer.realisticrooms", "Realistic Rooms Rewritten", 2558042766),
            Mod("memegoddess.replacestuff", "Replace Stuff - Continued", 3526354009),
            Mod("jaxe.rimhud", "RimHUD", 1508850027),
            Mod("mlie.roadsoftherim", "Roads of the Rim (Continued)", 2280318231),
            Mod("sandy.rpgstyleinventory.avilmask.revamped", "RPG Style Inventory Revamped", 2478833213),
            Mod("mlie.shoo", "Shoo! (Continued)", 3550216763),
            Mod("mlie.showmeyourhands", "Show Me Your Hands", 2475965842),
            Mod("petetimessix.simplesidearms", "Simple sidearms", 927155256),
            Mod("memegoddess.smartmedicine", "Smart Medicine - Continued", 3526251680),
            Mod("dhultgren.smarterconstruction", "Smarter Construction", 2202185773),
            Mod("kattalisk.smgrantsxp", "Smelting Gives XP", 3454864808),
            Mod("krelinos.socialexpfromtrade", "Social Experience from Trade", 3400608063),
            Mod("scherub.stonecuttingextended", "Stonecutting Extended", 2571676542),
            Mod("memegoddess.tdsbugfixes", "TDS Bug Fixes - Continued", 3529433984),
            Mod("smashphil.dropspot", "Trade Ships Drop Spot", 1969732297),
            Mod("CH4AcKO3.SearchAndRescue", "Search and Rescue", 3796056278),
            Mod("ziamor.turretlos", "Turret Line of Sight (LOS) Overlay", 3552930249),
            Mod("madarauchiha.undraftaftertucking", "Undraft After Tucking", 2157495459),
            Mod("memegoddess.usebedrolls", "Use Bedrolls - Continued", 3534169351),
            Mod("mlie.wehadatrader", "We Had a Trader? (Continued)", 1541408076),
            Mod("tixiv.whoshotmylegoff", "Who shot my leg off?", 3491552121),
            Mod("cash.workpriorityoptimiser", "Work Priority Auto-Optimiser (WPO)", 3617850833),
            Mod("com.yayo.yayoani.continued", "Yayo's Animation (Continued)", 2877292196),
        ],
        (h, c, t) => new DefaultModsSuite(h, c, t));

    public DefaultModsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "DM";

    // The host sends its settings to joining clients, so DM04's client, which starts with its own, is asked to take them.
    protected override ConfigSync JoinConfigs => ConfigSync.Accept;

    /// <summary>
    /// One setting per mod of the list whose settings change what the colony does, not only what is drawn: the client
    /// sets it to <see cref="ClientSetting.Value"/>, unlike the default the host keeps. Chosen from the settings probe of
    /// 2026-12-12, which listed every ModSettings field of the list (kept in artifacts/rimw40/settings-probe.json).
    /// Search and Rescue joined the list later; its setting is the one its own suite uses. Some apply only when the game
    /// starts, which the client's restart covers.
    /// </summary>
    private sealed record ClientSetting(string Mod, string Field, JsonNode Value);

    private static readonly ClientSetting[] ClientSettings =
    [
        new("tradingpost.programmerlily.com", "VisitorsGoToTradeSpot", false),
        new("avilmask.CommonSense", "clean_before_work", false),
        new("dogard.cookspoilingfirst", "restrictToHomeZone", false),
        new("Garwel.DestroyItem", "maxDestroyers", 5),
        new("Haplo.Miscellaneous.Training", "learningXpMultiplierShooting", 2),
        new("Mehni.PickUpAndHaul", "_allowCorpses", true),
        new("Lucifer.RealisticRooms", "minSpaceAverageSized", 20),
        new("Memegoddess.SmartMedicine", "stockUp", false),
        new("Krelinos.SocialEXPFromTrade", "GlobalMultiplier", 2),
        new("Scherub.StonecuttingExtended", "workAmountMultiplier", 0.5),
        new("CH4AcKO3.SearchAndRescue", "MedicalCoordinationMode", "MarkedOnly"),
        new("Memegoddess.UseBedrolls", "unassignOnExit", false),
        new("Cash.WorkPriorityOptimiser", "highPriorityCount", 4),
        new("Mlie.WeHadATrader", "IgnoreGuests", true),
        new("Mlie.RoadsOfTheRim", "OverrideCosts", false),
    ];

    // The mods of the list that compat patches.
    protected override string[] CompatFor =>
    [
        "unlimitedhugs.hugslib",
        "unlimitedhugs.allowtool",
        "memegoddess.buildfrominventory",
        "avilmask.commonsense",
        "gondragon.defensivepositions",
        "haplo.miscellaneous.training",
        "mehni.pickupandhaul",
        "hatti.qualitybuilder",
        "sandy.rpgstyleinventory.avilmask.revamped",
        "petetimessix.simplesidearms",
        "dhultgren.smarterconstruction",
        "mlie.roadsoftherim",
    ];

    private static ModRequirement Mod(string packageId, string name, long workshopId)
    {
        return new ModRequirement(
            packageId,
            name,
            $"https://steamcommunity.com/sharedfiles/filedetails/?id={workshopId}",
            AnyGameVersion: true);
    }

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("DM01", "The colony runs an in-game hour on both peers", () => AttributedAsync(async () => await RunHourAsync())),
            new("DM02", "The client views the world and its colony again, then the colony runs an hour", () => AttributedAsync(async () =>
            {
                await client.RequestAsync("view", "view_requested", new JsonObject { ["world"] = true }, ct);
                var world = await WaitPair(p => (string?)p[1]["view"] == "world");
                await client.RequestAsync("view", "view_requested", new JsonObject(), ct);
                var map = await WaitPair(p => (string?)p[1]["view"] == "map");
                var hour = await RunHourAsync();
                hour["world_view"] = Arr(world);
                hour["map_view"] = Arr(map);
                return hour;
            })),
            new("DM03", "The client leaves and joins again, then the colony runs an hour", () => AttributedAsync(async () =>
            {
                // The host syncs its settings, and a mod's settings file can change during a session, so the returning
                // client may be asked to take them: it does, as a player would, and the evidence lists the mods that differed.
                var join = await WarmJoinAsync(ConfigSync.Accept);
                var hour = await RunHourAsync();
                hour["join"] = join;
                hour["differing_at_rejoin"] = join["join_configs"]?["differing"]?.DeepClone();
                return hour;
            })),
            // Last: after it, the client's settings are the host's again.
            new("DM04", "The client changed its settings since the last session, takes the host's at the join, and both play by them",
                () => AttributedAsync(TakeHostSettingsAsync)),
        ];
    }

    private async Task<JsonObject> RunHourAsync()
    {
        var start = (int)(await WaitInspect())[0]["tick"]!;
        JsonObject[] running;
        await host.InvokeAsync("resume", ct);
        try
        {
            running = await WaitInspect(i => (int)i["tick"]! >= (start + RunTicks), timeoutSeconds: 180, allowRunning: true);
        }
        catch (Exception e) when (e is CaseFailure or TimeoutException)
        {
            // Time stops while Multiplayer waits for a peer: say what each one is busy with.
            var why = new List<string>();
            foreach (var peer in new[] { host, client })
            {
                var s = await peer.SnapshotAsync(ct);
                why.Add($"{peer.Role}: timer {s["timer"]}, long event {s["long_event"]?.ToJsonString() ?? "none"}, simulating {s["simulating"]}, "
                    + $"maps {s["maps"]?.ToJsonString()}, last pause {s["last_map_pause"]}, last time component {s["last_map_time_comp"]}");
            }

            throw new CaseFailure($"{e.Message}; {string.Join("; ", why)}", (e as CaseFailure)?.Evidence);
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }

        var paused = await WaitInspect();
        return new JsonObject
        {
            ["running"] = Arr(running),
            ["paused"] = Arr(paused),
        };
    }

    private async Task<JsonNode> TakeHostSettingsAsync()
    {
        // The client leaves, writes each setting into its settings file at the main menu, as a player's settings window
        // does, and starts its game again; the host's synced settings then differ from them. Not during the game:
        // compat keeps the settings of a multiplayer game with that game, out of each player's own file.
        // After taking the host's settings, Multiplayer points the client's settings files, read and written, at its copy
        // of the host's until the game restarts on its own. A warm join that declines them restarts the client that way,
        // so the settings below land in its own Config folder.
        var ownConfigs = await WarmJoinAsync(ConfigSync.Decline);
        var hostValues = new Dictionary<ClientSetting, JsonNode?>();
        var clientValues = new Dictionary<ClientSetting, JsonNode?>();
        foreach (var setting in ClientSettings)
        {
            hostValues[setting] = (await ReadSetting(host, setting.Mod, setting.Field))["after"]?.DeepClone();
        }

        await client.EventAsync("disconnect", "disconnected", ct);
        await Until(async () => ((await host.SnapshotAsync(ct))["players"] as JsonArray)?.Count == 1, 60,
            "The host still lists the client after it left");
        // Its next game is at the main menu once it answers. The one it left is not, for a moment, and a snapshot then
        // fails: that game is gone, but still counts as played.
        await client.RestartAsync(new Dictionary<string, string>(), ct);
        foreach (var setting in ClientSettings)
        {
            var set = await SetSetting(client, setting.Mod, setting.Field, setting.Value);
            clientValues[setting] = set["after"]?.DeepClone();
        }

        // A new game holds only what the file gave it, so what it reads shows that the file has the client's value.
        await client.RestartAsync(new Dictionary<string, string>(), ct);
        var lost = new List<string>();
        foreach (var setting in ClientSettings)
        {
            var fromFile = (await ReadSetting(client, setting.Mod, setting.Field))["after"];
            if (!JsonNode.DeepEquals(fromFile, clientValues[setting]) || JsonNode.DeepEquals(fromFile, hostValues[setting]))
            {
                lost.Add($"{setting.Mod} {setting.Field}: set to {clientValues[setting]?.ToJsonString()}, "
                    + $"{fromFile?.ToJsonString()} after a restart, the host's is {hostValues[setting]?.ToJsonString()}");
            }
        }

        if (lost.Count > 0)
        {
            throw new CaseFailure("setup: the client's own file does not hold its settings: " + string.Join("; ", lost));
        }

        var join = await JoinWithOwnSettingsAsync();
        var differing = (join["join_configs"]?["differing"] as JsonArray ?? [])
            .Select(d => ((string?)d ?? "").Split('/')[0].ToLowerInvariant()).ToHashSet();
        var problems = new List<string>();
        var settings = new JsonArray();
        foreach (var setting in ClientSettings)
        {
            var onHost = (await ReadSetting(host, setting.Mod, setting.Field))["after"];
            var onClient = (await ReadSetting(client, setting.Mod, setting.Field))["after"];
            var row = $"{setting.Mod} {setting.Field}";
            if (!differing.Contains(setting.Mod.ToLowerInvariant()))
            {
                problems.Add($"{row}: the client's setting did not differ at the join");
            }

            if (!JsonNode.DeepEquals(onClient, hostValues[setting]) || !JsonNode.DeepEquals(onHost, hostValues[setting]))
            {
                problems.Add($"{row}: host {onHost?.ToJsonString()}, client {onClient?.ToJsonString()}, the host's was "
                    + $"{hostValues[setting]?.ToJsonString()} and the client wrote {setting.Value.ToJsonString()}");
            }

            settings.Add(new JsonObject
            {
                ["mod"] = setting.Mod,
                ["field"] = setting.Field,
                ["client_wrote"] = setting.Value.DeepClone(),
                ["client_before_join"] = clientValues[setting]?.DeepClone(),
                ["host_value"] = hostValues[setting]?.DeepClone(),
                ["host_after"] = onHost?.DeepClone(),
                ["client_after"] = onClient?.DeepClone(),
            });
        }

        var evidence = new JsonObject { ["own_configs_join"] = ownConfigs, ["join"] = join, ["settings"] = settings };
        if (problems.Count > 0)
        {
            throw new CaseFailure(string.Join("; ", problems), evidence);
        }

        // Both play an hour by the host's settings, the restarted client included, without a desync.
        evidence["hour"] = await RunHourAsync();
        return evidence;
    }

    /// <summary>
    /// The client's game, at its main menu, joins at a fresh join point and takes the host's settings, as the harness's
    /// warm join does from a game being played.
    /// </summary>
    private async Task<JsonNode> JoinWithOwnSettingsAsync()
    {
        await host.EventAsync("arm reload", "reload_armed", ct);
        await host.InvokeAsync("save reload", ct);
        await Until(async () => await host.SnapshotAsync(ct) is var s
            && (bool?)s["reload_reconstructed"] == true && (bool?)s["connected"] == true && (bool?)s["accepting"] == true, 90,
            "The host made no join point");
        var configs = await client.RequestAsync("join", "join_configs",
            new JsonObject { ["desync_traces"] = DesyncTraces, ["configs"] = "accept" }, ct, timeoutSeconds: 120);
        // No restart means that nothing differed, which the case reports for each setting.
        if (configs["restart"] is JsonObject restart)
        {
            await client.RestartAsync(restart.ToDictionary(v => v.Key, v => (string)v.Value!), ct);
        }

        return new JsonObject
        {
            ["join_configs"] = configs.DeepClone(), ["after"] = Arr(await WaitPair(timeoutSeconds: 300)),
        };
    }
}