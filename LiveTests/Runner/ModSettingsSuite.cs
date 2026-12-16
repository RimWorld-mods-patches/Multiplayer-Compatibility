using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LiveTests.Runner;

/// <summary>
/// Mod settings that change the simulation. The client starts with settings of its own and takes the host's through
/// Multiplayer's config sync at the join, so after its restart each setting's effect is equal on both peers (part a of
/// a case). A change mid-game reaches only the peer that makes it, so the effect then differs (part b): Multiplayer
/// syncs settings only at the join, and the expected fix is a warning, or holding the change until a restart. Every
/// part a runs first, right after the join, while the client still plays by the settings it took there. After each case
/// the client's own settings files are made the host's again, so a client that restarts, as the warm join after a
/// failed case or a part b does, joins without a mismatch.
/// </summary>
internal sealed class ModSettingsSuite : CompatSuite
{
    private const string RealisticRooms = "lucifer.realisticrooms";
    private const string Stonecutting = "scherub.stonecuttingextended";
    private const string FullArmor = "stevezero.fullarmorhandsfeet";
    private const string DestroyItem = "garwel.destroyitem";
    private const string TradingSpot = "tradingpost.programmerlily.com";
    private const string TreatDyingFirst = "dogard.treatdyingfirst";
    private const string CookSpoilingFirst = "dogard.cookspoilingfirst";
    private const string CommonSense = "avilmask.commonsense";
    private const string XmlExtensions = "imranfish.xmlextensions";
    private const string ChemfuelXp = "kattalisk.chemfuelproductionxp";
    private const string Landforms = "m00nl1ght.geologicallandforms";

    private const string Workshop = "https://steamcommunity.com/sharedfiles/filedetails/?id=";

    // Stonecutting Extended writes its skill into every Make_StoneBlocks recipe, the vanilla granite one among them.
    private const string GraniteBlocks = "Make_StoneBlocksGranite";

    // A 5x5 bedroom with a bed scores 23 x 1.4 + 2 x 0.5 = 33.2 space: "somewhat spacious" from Realistic Rooms' 28.5,
    // "average-sized" below the client's 40.
    private const float SpaciousFrom = 40f;
    private const string SomewhatSpacious = "somewhat spacious";

    // Full Armor makes armor that covers the arms cover the hands too; the client's override takes them off marine
    // armor.
    private const string MarineArmor = "Apparel_PowerArmor";

    // Chemfuel Production Gives XP's XML Extensions setting, which its patches write into the chemfuel recipes at
    // startup.
    private const string ChemfuelRecipe = "Make_ChemfuelFromWood";
    private const string ChemfuelXmlMod = "CFGrantsXP";
    private const string ChemfuelKey = "refiningSkillLearnFactor";
    private const string ChemfuelFactor = "0.2";

    // Wall-clock seconds a case lets a worker reach its job at normal speed.
    private const int WorkSeconds = 180;

    // Treat Dying First reorders WorkGiver_Tend.PotentialWorkThingsGlobal. WorkGiver_Tend is not Prioritized, so
    // JobGiver_Work takes ClosestThingReachable: a region search for the closest patient, with the list only as the
    // fallback after the region scan, where the closest still wins. The order breaks only exact distance ties beyond
    // the scan, which no fixed layout holds on every map. The case's layout is kept for when that changes.
    private const string TendOrderUnused = "Treat Dying First's order never decides the patient on RimWorld 1.7: "
        + "vanilla tends the closest reachable patient (WorkGiver_Tend is not Prioritized), so the setting has no "
        + "effect to compare, on or off";

    // Common Sense's separate meals only turns a stack RimWorld allows into one it refuses. It refuses human meat,
    // which vanilla's HumanMeat merge tag already keeps apart, and ingredients whose meat has a negative "ate as
    // ingredient" thought, which no Core flesh type sets. Ideology gives insect meat the InsectMeat merge tag, so
    // vanilla keeps that apart too. The case's layout is kept for when such an ingredient exists.
    private const string MealsAlreadyApart = "Common Sense's separate meals changes no stack we know of: it keeps "
        + "human meat apart, which RimWorld 1.7's HumanMeat merge tag already does, and meat with a negative "
        + "ate-as-ingredient thought, which no Core flesh type has (with Ideology, vanilla's InsectMeat tag keeps "
        + "insect meat apart), so the setting has no effect to compare, on or off";


    // Every landform Geological Landforms 1.7 gives world tiles, all disabled in the client's settings for SET12a.
    private static readonly string[] AllLandforms =
    [
        "Archipelago", "Atoll", "Badlands", "Caldera", "Canyon", "CaveEntrance", "Cirque", "Cliff", "CliffAndCoast",
        "CliffCorner", "Coast", "CoastCorner", "CoastalIsland", "Cove", "CoveWithIsland", "Crater", "DesertPlateau",
        "DryLake", "Fjord", "Glacier", "Gorge", "IceOasis", "Island", "Lake", "LakeWithIsland", "Landbridge",
        "LoneMountain", "Oasis", "Peninsula", "Rift", "River", "RiverConfluence", "RiverDelta", "RiverIsland",
        "RiverSource", "RiverTerrain", "SecludedCove", "SecludedValley", "Sinkhole", "Skerry", "SurfaceCave",
        "SwampHill", "Tombolo", "Valley",
    ];

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "mod-settings",
        "Simulation settings sync at the join, and differ after a mid-game change",
        [
            // XML Extensions loads before the mod whose setting it keeps.
            new(XmlExtensions, "XML Extensions", Workshop + "2574315206"),
            new(Landforms, "Geological Landforms", Workshop + "2773943594"),
            // These list RimWorld 1.6 at most; the game loads them as it does on the player's list.
            new(RealisticRooms, "Realistic Rooms Rewritten", Workshop + "2558042766", AnyGameVersion: true),
            new(Stonecutting, "Stonecutting Extended", Workshop + "2571676542"),
            new(FullArmor, "Full Armor - Hands and Feet", Workshop + "3530977354"),
            new(DestroyItem, "Destroy Item", Workshop + "2423311270"),
            new(TradingSpot, "[PL] Trading Spot", Workshop + "3507108484", AnyGameVersion: true),
            new(TreatDyingFirst, "Treat Dying First", Workshop + "3636672522", AnyGameVersion: true),
            new(CookSpoilingFirst, "Cook Spoiling First", Workshop + "3613496333", AnyGameVersion: true),
            new(CommonSense, "Common Sense", Workshop + "1561769193"),
            new(ChemfuelXp, "Chemfuel Production Gives XP", Workshop + "3539076000", AnyGameVersion: true),
            Compat,
        ],
        (h, c, t) => new ModSettingsSuite(h, c, t),
        // The client's own settings at start, each unlike the default the host keeps: what part a of each case takes
        // back at the join. Geological Landforms' are given at SET12a's own join, as they change every world tile.
        new Dictionary<string, string>
        {
            [RealisticRooms + ":RealisticRoomsMod"] = Settings("RealisticRoomsRewritten.RealisticRoomsSettings",
                new XElement("minSpaceSomewhatSpacious", SpaciousFrom)),
            [Stonecutting] = Settings("StonecuttingExtended.Settings.StonecuttingSettings",
                new XElement("UsedSkill", "Art")),
            [FullArmor + ":FullArmor"] = Settings("FullArmor.FullArmorSettingsData", new XElement("apparelOverrides",
                new XElement("li", new XElement("apparelDef", MarineArmor), new XElement("coversHands", "False"),
                    new XElement("coversFeet", "True")))),
            [DestroyItem + ":DestroyItemMod"] = Settings("DestroyItem.Settings",
                new XElement("instantDestruction", "True")),
            [TradingSpot + ":SettingsController"] = Settings("TradingSpot.Settings",
                new XElement("TradingSpot.VisitorsGotoTradeSpot", "False")),
            [TreatDyingFirst + ":TreatDyingFirstMod"] = Settings("TreatDyingFirst.TreatDyingFirstSettings",
                new XElement("modEnabled", "False")),
            [CookSpoilingFirst + ":CookSpoilingFirstMod"] = Settings("CookSpoilingFirst.CookSpoilingFirstSettings",
                new XElement("restrictToHomeZone", "False")),
            [CommonSense + ":CommonSense"] = Settings("CommonSense.Settings", new XElement("separate_meals", "False")),
            [XmlExtensions + ":XmlMod"] = Settings("XmlExtensions.XmlModBaseSettings", new XElement("dataDict",
                new XElement("keys", new XElement("li", $"{ChemfuelXmlMod};{ChemfuelKey}")),
                new XElement("values", new XElement("li", "1")))),
        });

    // The fixtures a case's part a and part b share, built once.
    private readonly HashSet<string> _built = [];

    private Dictionary<string, byte[]>? _hostConfigs;

    public ModSettingsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "SET";

    // Compat patches these two since #36 and #39.
    protected override string[] CompatFor => [TradingSpot, CookSpoilingFirst];

    protected override ConfigSync JoinConfigs => ConfigSync.Accept;

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        // The ticket's cases have two parts each; they are two cases here, every part a first. SET01 and SET06 are
        // RIMW-110's.
        return
        [
            new("SET02a", "Realistic Rooms' space stages, the client's at start, are the host's after config sync: "
                + "a 5x5 bedroom's stage agrees",
                () => AtJoinAsync(RealisticRooms, () => RoomStageAsync(false))),
            new("SET03a", "Stonecutting Extended's skill, Artistic on the client at start, is the host's Crafting "
                + "after config sync",
                () => AtJoinAsync(Stonecutting, () => WaitRecipeSkillAsync("Crafting"))),
            new("SET04a", "Full Armor's override, marine armor without hands on the client at start, is the host's "
                + "after config sync",
                () => AtJoinAsync(FullArmor, () => ArmorHandsAsync(false))),
            new("SET05a", "Destroy Item's instant destruction, on for the client at start, is the host's after config "
                + "sync: the item's hit points agree",
                () => AtJoinAsync(DestroyItem, () => DestroyAsync("a", false))),
            new("SET07a", "Trading Spot's visitors setting, off for the client at start, is the host's after config "
                + "sync: the visitors' chill spot agrees",
                () => AtJoinAsync(TradingSpot, () => VisitorsAsync("a", false))),
            new("SET08a", "Treat Dying First, off for the client at start, is the host's after config sync: the "
                + "doctor's first patient agrees",
                () => AtJoinAsync(TreatDyingFirst, () => FirstPatientAsync("a", false)))
            {
                BlockedBecause = TendOrderUnused,
            },
            new("SET09a", "Cook Spoiling First's home-zone limit, off for the client at start, is the host's after "
                + "config sync: the cook's pick agrees",
                () => AtJoinAsync(CookSpoilingFirst, () => CookPickAsync("a", false))),
            new("SET10a", "Common Sense's separate meals, off for the client at start, is the host's after config "
                + "sync: the meals stack alike",
                () => AtJoinAsync(CommonSense, () => MealsAsync("a", false)))
            {
                BlockedBecause = MealsAlreadyApart,
            },
            new("SET11a", "Chemfuel Production XP's learn factor, 1 on the client at start, is the host's after config "
                + "sync",
                () => AtJoinAsync(XmlExtensions, ChemfuelFactorAsync)),
            new("SET02b", "Client raises Realistic Rooms' somewhat-spacious threshold mid-game; the 5x5 bedroom's "
                + "space stage agrees",
                () => MidGameAsync(() => RoomStageAsync(true))),
            new("SET03b", "Client sets Stonecutting Extended's skill to Artistic mid-game; the stone block recipe's "
                + "skill agrees",
                () => MidGameAsync(StonecuttingMidGameAsync)),
            new("SET04b", "Client takes the hands off marine armor in Full Armor mid-game; the armor's body part "
                + "groups agree",
                () => MidGameAsync(() => ArmorHandsAsync(true))),
            new("SET05b", "Client turns on Destroy Item's instant destruction mid-game; the item's hit points after "
                + "the job's first 60 ticks agree",
                () => MidGameAsync(() => DestroyAsync("b", true))),
            new("SET07b", "Client turns off Trading Spot's visitors setting mid-game; a visitor lord's chill spot "
                + "agrees",
                () => MidGameAsync(() => VisitorsAsync("b", true))),
            new("SET08b", "Client turns off Treat Dying First mid-game; the doctor's first patient agrees",
                () => MidGameAsync(() => FirstPatientAsync("b", true)))
            {
                BlockedBecause = TendOrderUnused,
            },
            new("SET09b", "Client turns off Cook Spoiling First's home-zone limit mid-game; the cook's pick agrees",
                () => MidGameAsync(() => CookPickAsync("b", true))),
            new("SET10b", "Client turns off Common Sense's separate meals mid-game; a meal put down on an insect-meat "
                + "meal stacks alike",
                () => MidGameAsync(() => MealsAsync("b", true)))
            {
                BlockedBecause = MealsAlreadyApart,
            },
            new("SET11b", "Client sets Chemfuel Production XP's learn factor mid-game and restarts; the recipe's learn "
                + "factor agrees",
                () => MidGameAsync(ChemfuelRestartAsync)),
            new("SET12a", "Geological Landforms with every landform disabled on the returning client takes the host's "
                + "at the join: a new map's landform agrees",
                () => MidGameAsync(LandformsAtJoinAsync)),
            new("SET12b", "Client disables every Geological Landforms landform mid-game; the landforms of a new map "
                + "and of SET12a's map agree",
                () => MidGameAsync(LandformsMidGameAsync)),
        ];
    }

    // Part a: the mod's settings differed at the join, and the client took the host's. The client's settings files are
    // then the host's, so a warm join after a failure meets no mismatch.
    private async Task<JsonNode> AtJoinAsync(string mod, Func<Task<JsonNode>> check)
    {
        HostConfigs();
        try
        {
            var differing = JoinEvidence()["join_configs"]?["differing"]?.AsArray().Select(d => (string?)d).ToList()
                ?? [];
            if (!differing.Any(d => d?.StartsWith(mod + "/", StringComparison.OrdinalIgnoreCase) == true))
            {
                throw new CaseFailure($"The client's {mod} settings did not differ from the host's at the join: "
                    + string.Join(", ", differing));
            }

            return new JsonObject
            {
                ["differing_at_join"] = new JsonArray(differing.Select(d => (JsonNode?)d).ToArray()),
                ["check"] = await check(),
            };
        }
        finally
        {
            MatchClientConfigsToHost();
        }
    }

    // Part b: the client changes a setting mid-game. Afterwards its settings files are the host's again, and a client
    // still playing by the change is brought back by a warm join, so the next case starts from the host's settings.
    private async Task<JsonNode> MidGameAsync(Func<Task<JsonNode>> change)
    {
        HostConfigs();
        try
        {
            var evidence = await change();
            MatchClientConfigsToHost();
            await ResyncClientAsync();
            return evidence;
        }
        finally
        {
            MatchClientConfigsToHost();
        }
    }

    /// <summary>
    /// Gives the client's own Config folder the settings files of the suite's mods the host had when it began hosting,
    /// byte for byte, and no other: what a client game reads when it restarts without taking the host's settings, so it
    /// then joins without a mismatch. Multiplayer's server sends the settings it read when hosting began, so a file the
    /// host's game writes later, as SET09 does, is left out.
    /// </summary>
    private void MatchClientConfigsToHost()
    {
        var clientConfig = Path.Combine(client.Profile, "Config");
        foreach (var pattern in SettingsPatterns())
        {
            foreach (var stale in Directory.GetFiles(clientConfig, pattern))
            {
                File.Delete(stale);
            }
        }

        foreach (var (name, contents) in HostConfigs())
        {
            File.WriteAllBytes(Path.Combine(clientConfig, name), contents);
        }
    }

    // The host's settings files of the suite's mods, read when the first case of the mod starts, before it runs: the
    // host hosts by then, and no case has changed its settings yet.
    private Dictionary<string, byte[]> HostConfigs()
    {
        if (_hostConfigs == null)
        {
            var hostConfig = Path.Combine(host.Profile, "Config");
            _hostConfigs = SettingsPatterns()
                .SelectMany(p => Directory.GetFiles(hostConfig, p))
                .ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);
        }

        return _hostConfigs;
    }

    private IEnumerable<string> SettingsPatterns()
    {
        foreach (var mod in Definition.Mods.Where(m => m.PackageId != Multiplayer.PackageId))
        {
            if (client.ModFolders.TryGetValue(mod.PackageId.ToLowerInvariant(), out var folder))
            {
                yield return $"Mod_{folder.Loaded}_*.xml";
            }
        }
    }

    // The join case's evidence, which holds Multiplayer's comparison of the settings.
    private JsonObject JoinEvidence()
    {
        return Case($"{Prefix}-join").Evidence as JsonObject
            ?? throw new CaseFailure("The join case reported no config comparison");
    }

    private static string Settings(string type, params XElement[] fields)
    {
        var settings = new XElement("ModSettings", new XAttribute("Class", type), fields);
        return new XElement("SettingsBlock", settings).ToString();
    }

    // Sets one setting to the same value on both peers, as each player sets their own. Records in "before" what each
    // peer had, as each change is made, so a restore puts back only what was changed.
    private async Task SetOnBothAsync(string mod, string field, JsonNode value, Dictionary<Peer, JsonNode?> before)
    {
        foreach (var peer in Peers)
        {
            var set = await SetSetting(peer, mod, field, value);
            // The setting action shows a value as text; a bool goes back as a bool.
            var shown = (string?)set["before"];
            before[peer] = bool.TryParse(shown, out var flag) ? JsonValue.Create(flag) : set["before"]?.DeepClone();
        }
    }

    // Puts back on each peer the value SetOnBothAsync found there.
    private async Task RestoreOnBothAsync(string mod, string field, Dictionary<Peer, JsonNode?> before)
    {
        foreach (var (peer, value) in before)
        {
            if (value != null)
            {
                await SetSetting(peer, mod, field, value);
            }
        }
    }

    // SET02: a 5x5 bedroom, and its space stage under Realistic Rooms' thresholds, which its settings window writes
    // into the Space room stat each time it draws.
    private async Task<JsonNode> RoomStageAsync(bool midGame)
    {
        const string Bed = "set02 bed";
        if (_built.Add(Bed))
        {
            await host.RequestAsync("spawn stuffed", "spawned", new JsonObject
            {
                ["name"] = Bed, ["def"] = "Bed", ["stuff"] = "WoodLog", ["platform"] = 5,
            }, ct);
            await host.RequestAsync("room", "room_built", new JsonObject { ["around"] = Bed, ["radius"] = 2 }, ct);
            await WaitInspect(i => Spawned(i, Bed));
        }

        var set = midGame
            ? await SetSetting(client, RealisticRooms, "minSpaceSomewhatSpacious", SpaciousFrom, window: true)
            : null;
        await host.InvokeAsync("pause", ct);
        var state = new JsonObject { ["rooms"] = new JsonArray(Bed) };
        var pair = await WaitState(state, s => (string?)s["rooms"]?[Bed]?["space_stage"] == SomewhatSpacious);
        return new JsonObject { ["set"] = set?.DeepClone(), ["state"] = Arr(pair) };
    }

    private async Task<JsonNode> StonecuttingMidGameAsync()
    {
        var set = await SetSetting(client, Stonecutting, "usedSkill", "Art");
        var state = await WaitRecipeSkillAsync("Artistic");
        return new JsonObject { ["set"] = set.DeepClone(), ["state"] = state };
    }

    private async Task<JsonNode> WaitRecipeSkillAsync(string skill)
    {
        await host.InvokeAsync("pause", ct);
        var request = DefRequest("RecipeDef", GraniteBlocks, "workSkill");
        var pair = await WaitState(request,
            s => (string?)s["defs"]?[$"RecipeDef/{GraniteBlocks}"]?["workSkill"] == skill);
        return Arr(pair);
    }

    // SET04: Full Armor adds the hands to armor covering the arms once, at startup, from its overrides.
    private async Task<JsonNode> ArmorHandsAsync(bool midGame)
    {
        JsonObject? call = null, setting = null;
        if (midGame)
        {
            call = await client.RequestAsync("mod call", "mod_called", new JsonObject
            {
                ["mod"] = FullArmor, ["method"] = "ApplySettingsItem",
                ["args"] = new JsonArray(MarineArmor, "false", "true"), ["write"] = true,
            }, ct);
            // Read back, so the evidence shows the client's setting changed: (hands, feet).
            setting = await client.RequestAsync("mod call", "mod_called", new JsonObject
            {
                ["mod"] = FullArmor, ["method"] = "GetSettingWithOverride", ["args"] = new JsonArray(MarineArmor),
            }, ct);
            if ((string?)setting["result"] != "(False, True)")
            {
                throw new CaseFailure($"The client's Full Armor setting for {MarineArmor} is {setting["result"]}, "
                    + "not (False, True)");
            }
        }

        await host.InvokeAsync("pause", ct);
        var key = $"ThingDef/{MarineArmor}/apparel.bodyPartGroups";
        var request = new JsonObject
        {
            ["def_lists"] = new JsonArray(new JsonObject
            {
                ["def"] = "ThingDef", ["name"] = MarineArmor, ["field"] = "apparel.bodyPartGroups",
            }),
        };
        var pair = await WaitState(request,
            s => ((string?)s["def_lists"]?[key])?.Split(", ").Contains("Hands") == true);
        return new JsonObject
        {
            ["call"] = call?.DeepClone(), ["setting"] = setting?.DeepClone(), ["state"] = Arr(pair),
        };
    }

    // SET05: a hauler destroys a designated item; each 60 ticks of the job it either damages the item, or with instant
    // destruction destroys it. Compared after the job's first such tick.
    private async Task<JsonNode> DestroyAsync(string part, bool midGame)
    {
        var item = $"set05{part} log";
        var destroyer = $"set05{part} destroyer";
        await host.InvokeAsync("pause", ct);
        // The other part's log, damaged and still designated, would draw this part's destroyer to it first.
        await host.RequestAsync("destroy", "destroyed", new JsonObject
        {
            ["names"] = new JsonArray("set05a log", "set05b log"), ["if_present"] = true,
        }, ct);
        // Earlier destroyers stop hauling, this part's is the only one.
        await host.RequestAsync("work off", "work_off", new JsonObject { ["work"] = "Hauling" }, ct);
        await Spawn((item, "WoodLog"));
        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = destroyer, ["near"] = item, ["work"] = new JsonArray("Hauling"), ["only"] = true, ["joy"] = 1,
        }, ct);
        await Designate(host, "DestroyItem.Designator_DestroyItem", at: item);
        var before = await WaitInspect(i => Spawned(i, destroyer));
        var start = Health(before[0], item) ?? throw new CaseFailure($"{item} has no hit points");
        var set = midGame ? await SetSetting(client, DestroyItem, "instantDestruction", true) : null;
        JsonObject[] running, after;
        try
        {
            running = await RunUntil(i => !Spawned(i, item) || (Health(i, item) < start), timeoutSeconds: WorkSeconds);
            after = await WaitInspect();
        }
        catch (Exception e) when (e is CaseFailure or TimeoutException)
        {
            // A desync stops the comparison; name what each peer did to the item.
            var seen = new List<string>();
            foreach (var peer in Peers)
            {
                var own = await peer.RequestAsync("inspect", "inspected", new JsonObject(), ct);
                seen.Add(Spawned(own, item)
                    ? $"{peer.Role}: {item} at {Health(own, item)} of {start} hit points"
                    : $"{peer.Role}: {item} destroyed");
            }

            throw new CaseFailure($"{e.Message}; {string.Join(", ", seen)}");
        }

        if (!Spawned(after[0], item))
        {
            throw new CaseFailure($"The host destroyed {item} at once: instant destruction is on there");
        }

        return new JsonObject
        {
            ["set"] = set?.DeepClone(), ["start_hit_points"] = start, ["hit_points"] = Health(after[0], item),
            ["running"] = Arr(running),
        };
    }

    private static int? Health(JsonObject inspected, string name)
    {
        var saved = (string?)inspected["things"]?[name]?["saved"];
        if (saved == null)
        {
            return null;
        }

        return int.TryParse(Value(XElement.Parse(saved), "health"), out var health) ? health : null;
    }

    // SET07: a trading spot points visitor lords at itself every 60 ticks, while its setting is on.
    private async Task<JsonNode> VisitorsAsync(string part, bool midGame)
    {
        var spot = $"set07{part} spot";
        var visitor = $"set07{part} visitor";
        await host.InvokeAsync("pause", ct);
        // A new spot destroys any other, so the case's is the only one.
        await host.RequestAsync("remove buildings", "buildings_removed",
            new JsonObject { ["def"] = "TradingSpot" }, ct);
        await Spawn((spot, "TradingSpot"));
        var reads = new JsonObject { ["reads"] = await ReadAsync(host, [(spot, "Position")]) };
        var cell = ReadValue(reads, spot, "Position");
        var set = midGame ? await SetSetting(client, TradingSpot, "VisitorsGoToTradeSpot", false) : null;
        await host.RequestAsync("visitor", "spawned", new JsonObject
        {
            ["name"] = visitor, ["near"] = spot, ["distance"] = 15,
        }, ct);
        var state = new JsonObject { ["lords"] = new JsonArray(visitor) };
        // The spot was made in one synchronized command, so its 60-tick rounds fall on the same ticks on both peers: by
        // the tick the host's lord moves, the client's has moved too, unless its setting is off. Each peer's own report
        // at that tick is compared, before a desync the divergence leads to can stop the client or hold the host.
        var moved = await RunUntilStateAsync(state, r => (string?)r["lords"]?[visitor]?["chill_spot"] == cell, 60);
        var own = await OwnStatesAtHostTickAsync(state);
        var spots = own.Select(r => (string?)r["lords"]?[visitor]?["chill_spot"]).ToArray();
        var evidence = new JsonObject
        {
            ["spot"] = cell, ["set"] = set?.DeepClone(), ["moved"] = moved.DeepClone(), ["own"] = Arr(own),
        };
        if (spots[0] != spots[1])
        {
            throw new CaseFailure($"Peers differ: lords.{visitor}.chill_spot: host {spots[0]}, client {spots[1]}, at "
                + $"the host's tick {own[0]["tick"]} (the client's {own[1]["tick"]})", evidence);
        }

        var pair = await NamingDivergenceAsync(state, async () =>
        {
            // Two of the spot's 60-tick rounds more, so a peer that moves the lord later has done it too.
            var tick = (int)own[0]["tick"]!;
            await RunUntilStateAsync(state, r => (int)r["tick"]! >= (tick + 120), 60);
            return await WaitPeersAsync(state, []);
        });
        evidence["state"] = Arr(pair);
        return evidence;
    }

    /// <summary>
    /// Each peer's own state report with the game paused, host first: the client's once it has caught up with the tick
    /// the host paused at, or, when it stopped before that tick (a desync stops it), where it stopped. Unlike
    /// WaitPeersAsync, a desynced client is still read.
    /// </summary>
    private async Task<JsonObject[]> OwnStatesAtHostTickAsync(JsonObject state, int timeoutSeconds = 15)
    {
        var onHost = await host.RequestAsync("state", "state", (JsonObject)state.DeepClone(), ct);
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (true)
        {
            var onClient = await client.RequestAsync("state", "state", (JsonObject)state.DeepClone(), ct);
            if (((int)onClient["tick"]! >= (int)onHost["tick"]!) || (DateTime.UtcNow >= deadline))
            {
                return [onHost, onClient];
            }

            await Task.Delay(200, ct);
        }

    }

    // SET08 (BLOCKED, see TendOrderUnused): a doctor and two downed, bleeding player animals, one near with a light
    // cut, one dying further away. Treat Dying First orders the tend work giver's patients, animals only with "include
    // pets", set on both peers for the case and back to what each had afterwards.
    private async Task<JsonNode> FirstPatientAsync(string part, bool midGame)
    {
        var spot = $"set08{part} spot";
        var doctor = $"set08{part} doctor";
        var near = $"set08{part} near";
        var dying = $"set08{part} dying";
        await host.InvokeAsync("pause", ct);
        var includePets = new Dictionary<Peer, JsonNode?>();
        try
        {
            await SetOnBothAsync(TreatDyingFirst, "includePets", true, includePets);
            await host.RequestAsync("work off", "work_off", new JsonObject { ["work"] = "Doctor" }, ct);
            await Spawn((spot, "SleepingSpot"));
            await host.RequestAsync("colonist", "spawned", new JsonObject
            {
                ["name"] = doctor, ["near"] = spot, ["work"] = new JsonArray("Doctor"), ["only"] = true, ["joy"] = 1,
            }, ct);
            await host.RequestAsync("player animal", "spawned", new JsonObject
            {
                ["name"] = near, ["kind"] = "Husky", ["near"] = doctor, ["distance"] = 3, ["cut"] = 3,
            }, ct);
            await host.RequestAsync("player animal", "spawned", new JsonObject
            {
                ["name"] = dying, ["kind"] = "Husky", ["near"] = doctor, ["distance"] = 12, ["cut"] = 18,
            }, ct);
            await WaitInspect(i => Spawned(i, doctor) && Spawned(i, near) && Spawned(i, dying));
            var set = midGame ? await SetSetting(client, TreatDyingFirst, "modEnabled", false) : null;
            var state = new JsonObject { ["jobs"] = new JsonArray(doctor) };
            var (tending, pair) = await NamingDivergenceAsync(state, async () =>
            {
                var first = await RunUntilStateAsync(state, r => (string?)r["jobs"]?[doctor]?["def"] == "TendPatient",
                    WorkSeconds);
                return (first, await WaitPeersAsync(state, []));
            });
            return new JsonObject
            {
                ["first_patient"] = (string?)tending["jobs"]?[doctor]?["targets"]?[0], ["set"] = set?.DeepClone(),
                ["state"] = Arr(pair),
            };
        }
        finally
        {
            await RestoreOnBothAsync(TreatDyingFirst, "includePets", includePets);
        }
    }

    // SET09: a cook's bill takes potatoes. Fresh ones lie near the stove in the home area, ones that rot sooner lie
    // further away outside it: Cook Spoiling First picks those only without its home-zone limit. The pick is each
    // peer's own logged ingredient search (the test mod's bill_search event), not the cook's job once the game pauses.
    private async Task<JsonNode> CookPickAsync(string part, bool midGame)
    {
        var stove = $"set09{part} stove";
        var cook = $"set09{part} cook";
        var near = $"set09{part} near";
        var far = $"set09{part} far";
        await host.InvokeAsync("pause", ct);
        // Common Sense also makes cooks prefer food that rots sooner, wherever it lies; off on both peers for the case,
        // the pick is Cook Spoiling First's alone.
        var preferSpoiling = new Dictionary<Peer, JsonNode?>();
        try
        {
            await SetOnBothAsync(CommonSense, "prefer_spoiling_ingredients", false, preferSpoiling);
            await host.RequestAsync("destroy", "destroyed", new JsonObject
            {
                ["names"] = new JsonArray(), ["if_present"] = true, ["defs"] = new JsonArray("RawPotatoes"),
            }, ct);
            // A stove spawned while paused gets power once the game runs; unpowered, it offers its cook no job.
            await SpawnPowered((stove, "ElectricStove"));
            await host.InvokeAsync("resume", ct);
            await WaitPeersAsync(null, [(stove, "PowerComp.PowerOn")],
                r => ReadValue(r, stove, "PowerComp.PowerOn") == "True", 60);
            await host.InvokeAsync("pause", ct);
            await host.RequestAsync("colonist", "spawned", new JsonObject
            {
                ["name"] = cook, ["near"] = stove, ["work"] = new JsonArray("Cooking"), ["only"] = true, ["joy"] = 1,
            }, ct);
            await SpawnRottingAsync(near, stove, 2, 0f);
            await SpawnRottingAsync(far, stove, 10, 0.5f);
            await host.RequestAsync("home", "home_set", new JsonObject { ["at"] = far, ["home"] = false }, ct);
            var set = midGame ? await SetSetting(client, CookSpoilingFirst, "restrictToHomeZone", false) : null;
            var home = (await WaitPeersAsync(new JsonObject { ["home"] = new JsonArray(near, far) }, []))[0];
            // The bill comes last, so the cook's first search is one the case watches.
            var step = await BillSearchCheckpointAsync();
            await host.RequestAsync("add bill", "bill_added", new JsonObject
            {
                ["on"] = stove, ["recipe"] = "CookMealSimple", ["pawn"] = cook, ["only"] = "RawPotatoes",
            }, ct);
            var searches = await NextBillSearchAsync(step, cook, WorkSeconds);
            var evidence = new JsonObject
            {
                ["set"] = set?.DeepClone(), ["home"] = home["state"]?["home"]?.DeepClone(),
                ["searches"] = Arr(searches),
            };
            var (onHost, onClient) = (BillSearches.Pick(searches[0]), BillSearches.Pick(searches[1]));
            if (onHost != onClient)
            {
                throw new CaseFailure("The cook's first ingredient search picked differently: the host "
                    + $"{BillSearches.Describe(searches[0])}, the client {BillSearches.Describe(searches[1])}",
                    evidence);
            }

            if (onHost != near)
            {
                throw new CaseFailure($"Both peers' cooks {BillSearches.Describe(searches[0])}, not {near}, "
                    + "the only potatoes the host's home-zone limit allows", evidence);
            }

            return evidence;
        }
        finally
        {
            await RestoreOnBothAsync(CommonSense, "prefer_spoiling_ingredients", preferSpoiling);
        }
    }

    private async Task SpawnRottingAsync(string name, string near, int distance, float rot)
    {
        await host.RequestAsync("spawn rotting", "spawned", new JsonObject
        {
            ["name"] = name, ["near"] = near, ["distance"] = distance, ["rot"] = rot, ["def"] = "RawPotatoes",
            ["count"] = 20,
        }, ct);
        await WaitInspect(i => Spawned(i, name));
    }

    // SET10 (BLOCKED, see MealsAlreadyApart): a fine meal is put down on a fine meal cooked with insect meat, as a
    // hauler puts one down. With Common Sense's optimal patching, its stack patch exists only if separate meals was on
    // at startup: the client takes the host's setting, on, at the join, so the patch is there when part b turns it off.
    private async Task<JsonNode> MealsAsync(string part, bool midGame)
    {
        var spot = $"set10{part} spot";
        var first = $"set10{part} meal a";
        var second = $"set10{part} meal b";
        await host.InvokeAsync("pause", ct);
        await Spawn((spot, "SleepingSpot"));
        await host.RequestAsync("meal", "meal_placed", new JsonObject
        {
            ["name"] = first, ["def"] = "MealFine", ["ingredients"] = "Meat_Megaspider,RawPotatoes", ["near"] = spot,
            ["distance"] = 3,
        }, ct);
        await WaitInspect(i => Spawned(i, first));
        var set = midGame ? await SetSetting(client, CommonSense, "separate_meals", false) : null;
        var placed = await host.RequestAsync("meal", "meal_placed", new JsonObject
        {
            ["name"] = second, ["def"] = "MealFine", ["ingredients"] = "Meat_Cow,RawPotatoes", ["onto"] = first,
        }, ct);
        var pair = await WaitInspect(i => Spawned(i, first), ["MealFine"]);
        return new JsonObject { ["set"] = set?.DeepClone(), ["placed"] = placed.DeepClone(), ["meals"] = Arr(pair) };
    }

    // SET11a: XML Extensions patched the chemfuel recipe with the setting each game read at startup.
    private async Task<JsonNode> ChemfuelFactorAsync()
    {
        await host.InvokeAsync("pause", ct);
        return Arr(await WaitChemfuelFactorAsync());
    }

    // SET11b: the setting takes effect only when the game starts again. The client changes it in a game that plays by
    // its own settings files, so the change lands there; nothing changes until it restarts, and when it does it joins
    // again and Multiplayer offers it the host's settings, which it takes.
    private async Task<JsonNode> ChemfuelRestartAsync()
    {
        MatchClientConfigsToHost();
        var own = await WarmJoinAsync(ConfigSync.Decline);
        var set = await XmlSetting(client, ChemfuelXmlMod, ChemfuelKey, "1");
        var midGame = await WaitChemfuelFactorAsync();
        var join = await WarmJoinAsync(ConfigSync.Accept);
        var differing = join["join_configs"]?["differing"]?.AsArray().Select(d => (string?)d).ToList() ?? [];
        if (!differing.Any(d => d?.StartsWith(XmlExtensions + "/", StringComparison.OrdinalIgnoreCase) == true))
        {
            throw new CaseFailure("The restarted client's XML Extensions settings did not differ from the host's at "
                + "the join: " + string.Join(", ", differing));
        }

        var after = await WaitChemfuelFactorAsync();
        return new JsonObject
        {
            ["own_configs_join"] = own, ["set"] = set.DeepClone(), ["mid_game"] = Arr(midGame), ["join"] = join,
            ["after"] = Arr(after),
        };
    }

    private async Task<JsonObject[]> WaitChemfuelFactorAsync()
    {
        await host.InvokeAsync("pause", ct);
        var request = DefRequest("RecipeDef", ChemfuelRecipe, "workSkillLearnFactor");
        return await WaitState(request,
            s => (string?)s["defs"]?[$"RecipeDef/{ChemfuelRecipe}"]?["workSkillLearnFactor"] == ChemfuelFactor);
    }

    // SET12a: the client returns with every landform disabled, and Multiplayer offers it the host's settings.
    private async Task<JsonNode> LandformsAtJoinAsync()
    {
        MatchClientConfigsToHost();
        var disabled = new XElement("DisabledLandforms", AllLandforms.Select(l => new XElement("li", l)));
        var join = await WarmJoinAsync(ConfigSync.Accept, new Dictionary<string, string>
        {
            [Landforms + ":GeologicalLandformsMod"] =
                Settings("GeologicalLandforms.GeologicalLandformsSettings", disabled),
        });
        var map = await NewMapLandformAsync("set12 a");
        return new JsonObject { ["join"] = join, ["map"] = map };
    }

    private async Task<JsonNode> LandformsMidGameAsync()
    {
        var set = await client.RequestAsync("landforms", "landforms", new JsonObject
        {
            ["disable"] = new JsonArray("all"),
        }, ct);
        // The tile the new map gets may have no landform; SET12a's map, generated with one, is compared too.
        var map = await NewMapLandformAsync("set12 b", "set12 a");
        return new JsonObject { ["set"] = set.DeepClone(), ["map"] = map };
    }

    // A new map next to the home tile, made on both peers, and the landforms and terrain of its tile and of the earlier
    // maps named, on both.
    private async Task<JsonNode> NewMapLandformAsync(string name, params string[] earlier)
    {
        await host.InvokeAsync("pause", ct);
        var created = await host.RequestAsync("new map", "map_created", new JsonObject { ["name"] = name }, ct,
            timeoutSeconds: 300);
        var maps = new[] { name }.Concat(earlier).ToArray();
        var state = new JsonObject { ["map_tiles"] = new JsonArray(maps.Select(m => (JsonNode?)m).ToArray()) };
        var pair = await WaitState(state, timeoutSeconds: 120);
        if (maps.All(m => string.IsNullOrEmpty((string?)pair[0]["map_tiles"]?[m]?["landforms"])))
        {
            throw new CaseFailure("No map compared has a landform on the host, so landform settings cannot show: "
                + pair[0]["map_tiles"]?.ToJsonString());
        }

        return new JsonObject { ["created"] = created.DeepClone(), ["state"] = Arr(pair) };
    }

    // Runs work that compares the peers' state. A desync stops the comparison before it names what differs, so each
    // peer's own report of the state is added to the failure.
    private async Task<T> NamingDivergenceAsync<T>(JsonObject state, Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (Exception e) when (e is CaseFailure or TimeoutException)
        {
            var seen = new List<string>();
            foreach (var peer in Peers)
            {
                var own = await peer.RequestAsync("state", "state", (JsonObject)state.DeepClone(), ct);
                own.Remove("tick");
                seen.Add($"{peer.Role}: {own.ToJsonString()}");
            }

            throw new CaseFailure($"{e.Message}; {string.Join("; ", seen)}", (e as CaseFailure)?.Evidence);
        }
    }

    private static JsonObject DefRequest(string type, string name, string field)
    {
        return new JsonObject
        {
            ["defs"] = new JsonArray(new JsonObject
            {
                ["def"] = type, ["name"] = name, ["fields"] = new JsonArray(field),
            }),

        };
    }
}
