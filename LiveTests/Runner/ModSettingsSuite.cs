using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LiveTests.Runner;

/// <summary>
/// Mod settings that change the simulation. The client starts with settings of its own and takes the host's through
/// Multiplayer's config sync at the join, so after its restart each setting's effect is equal on both peers (part a of
/// a case). Multiplayer syncs settings only at the join, so a change mid-game (part b) reaches only the peer that makes
/// it, unless compat makes the setting part of the game: the change then takes effect for the colony on both peers. Every
/// part a runs first, right after the join, while the client still plays by the settings it took there. After each case
/// the client's own settings files are made the host's again, so a client that restarts, as the warm join after a
/// failed case or a part b does, joins without a mismatch.
/// </summary>
internal sealed partial class ModSettingsSuite : CompatSuite
{
    private const string RealisticRooms = "lucifer.realisticrooms";
    private const string Stonecutting = "scherub.stonecuttingextended";
    private const string FullArmor = "stevezero.fullarmorhandsfeet";
    private const string DestroyItem = "garwel.destroyitem";
    private const string TradingSpot = "tradingpost.programmerlily.com";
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

    // Ticks a case lets a worker reach its job: three minutes at normal speed.
    private const int WorkTicks = 10800;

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
            new(CookSpoilingFirst, "Cook Spoiling First", Workshop + "3613496333", AnyGameVersion: true),
            new(CommonSense, "Common Sense", Workshop + "1561769193"),
            new(ChemfuelXp, "Chemfuel Production Gives XP", Workshop + "3539076000", AnyGameVersion: true),
            new(CaravanMood, "Caravan Mood Buff", Workshop + "2680751877"),
            new(TradeExperience, "Social Experience from Trade", Workshop + "3400608063"),
            Compat,
        ],
        (h, c, t) => new ModSettingsSuite(h, c, t),
        // The client's own settings at start, each unlike the default the host keeps: what part a of each case takes
        // back at the join. Geological Landforms' are given at SET12a's own join, as they change every world tile.
        new Dictionary<string, string>
        {
            [RealisticRooms + ":RealisticRoomsMod"] = Settings("RealisticRoomsRewritten.RealisticRoomsSettings",
                new XElement("minSpaceSomewhatSpacious", SpaciousFrom), new XElement("filthTweakEnabled", "False")),
            [Stonecutting] = Settings("StonecuttingExtended.Settings.StonecuttingSettings",
                new XElement("UsedSkill", "Art")),
            [FullArmor + ":FullArmor"] = Settings("FullArmor.FullArmorSettingsData", new XElement("apparelOverrides",
                new XElement("li", new XElement("apparelDef", MarineArmor), new XElement("coversHands", "False"),
                    new XElement("coversFeet", "True")))),
            [DestroyItem + ":DestroyItemMod"] = Settings("DestroyItem.Settings",
                new XElement("instantDestruction", "True")),
            [TradingSpot + ":SettingsController"] = Settings("TradingSpot.Settings",
                new XElement("TradingSpot.VisitorsGotoTradeSpot", "False")),
            [CookSpoilingFirst + ":CookSpoilingFirstMod"] = Settings("CookSpoilingFirst.CookSpoilingFirstSettings",
                new XElement("restrictToHomeZone", "False")),
            [CommonSense + ":CommonSense"] = Settings("CommonSense.Settings", new XElement("separate_meals", "False")),
            [XmlExtensions + ":XmlMod"] = Settings("XmlExtensions.XmlModBaseSettings", new XElement("dataDict",
                new XElement("keys", new XElement("li", $"{ChemfuelXmlMod};{ChemfuelKey}")),
                new XElement("values", new XElement("li", "1")))),
            [CaravanMood + ":CaravanMoodBuff"] = Settings("CaravanMoodBuff.CaravanMoodBuffSettings",
                new XElement("CaravanTraveling_MoodEffect", GloomyTrip)),
            [TradeExperience + ":SocialEXPFromTrade"] = Settings("SocialEXPFromTrade.Settings",
                new XElement("SocialEXPFromTrade_BuyingMultiplier", 5)),
        });

    // The fixtures a case's part a and part b share, built once.
    private readonly HashSet<string> _built = [];

    private Dictionary<string, byte[]>? _hostConfigs;

    public ModSettingsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "SET";

    protected override string[] CompatFor =>
        [
            DestroyItem, TradingSpot, CookSpoilingFirst, Stonecutting, RealisticRooms, Landforms, CaravanMood, TradeExperience,
        ];

    protected override ConfigSync JoinConfigs => ConfigSync.Accept;

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        // The ticket's cases have two parts each; they are two cases here, every part a first. SET01 and SET06 are
        // RIMW-110's, in a file of their own.
        return
        [
            new("SET01a", "Caravan Mood Buff's traveling effect, -60 on the client at start, is the host's 10 after config "
                + "sync: a caravan member's mood rises alike",
                () => AtJoinAsync(CaravanMood, TripAtStartAsync)),
            new("SET02a", "Realistic Rooms' space stages, the client's at start, are the host's after config sync: "
                + "a 5x5 bedroom's stage agrees",
                () => AtJoinAsync(RealisticRooms, RoomStageAtStartAsync)),
            new("SET03a", "Stonecutting Extended's skill, Artistic on the client at start, is the host's Crafting "
                + "after config sync",
                () => AtJoinAsync(Stonecutting, () => WaitRecipeSkillAsync("Crafting"))),
            new("SET04a", "Full Armor's override, marine armor without hands on the client at start, is the host's "
                + "after config sync",
                () => AtJoinAsync(FullArmor, () => ArmorHandsAsync(false))),
            new("SET05a", "Destroy Item's instant destruction, on for the client at start, is the host's after config "
                + "sync: the item's hit points agree",
                () => AtJoinAsync(DestroyItem, () => DestroyAsync("a", false))),
            new("SET06a", "Social Experience from Trade's buying multiplier, 5 on the client at start, is the host's 1 after "
                + "config sync: the negotiator learns the same from a trade",
                () => AtJoinAsync(TradeExperience, TradeAtStartAsync)),
            new("SET07a", "Trading Spot's visitors setting, off for the client at start, is the host's after config "
                + "sync: the visitors' chill spot agrees",
                () => AtJoinAsync(TradingSpot, VisitorsAsync)),
            new("SET09a", "Cook Spoiling First's home-zone limit, off for the client at start, is the host's after "
                + "config sync: the cook's pick agrees",
                () => AtJoinAsync(CookSpoilingFirst, () => CookPickAsync("a", false, farAllowed: false))),
            new("SET10a", "Common Sense's separate meals, off for the client at start, is the host's after config "
                + "sync: the meals stack alike",
                () => AtJoinAsync(CommonSense, () => MealsAsync("a", false)))
            {
                BlockedBecause = MealsAlreadyApart,
            },
            new("SET11a", "Chemfuel Production XP's learn factor, 1 on the client at start, is the host's after config "
                + "sync",
                () => AtJoinAsync(XmlExtensions, ChemfuelFactorAsync)),
            new("SET01b", "Client types -60 as Caravan Mood Buff's traveling effect mid-game; on both peers a caravan "
                + "member's mood falls",
                () => MidGameAsync(TripMidGameAsync)) { NeedsWindow = true },
            new("SET01c", "Client rejoins after the change to Caravan Mood Buff; a new caravan member's mood still falls on "
                + "both peers",
                () => WithOrdinaryPauseAsync(() => MidGameAsync(TripAfterRejoinAsync))) { NeedsWindow = true },
            new("SET01d", "Client resets Caravan Mood Buff's traveling effect and changes how long a won battle is "
                + "remembered; both peers have both, and a caravan member's mood rises",
                () => MidGameAsync(TripAfterResetAsync)) { NeedsWindow = true },
            new("SET01e", "Two colonies each keep their own Caravan Mood Buff settings as the game switches between them",
                () => MidGameAsync(TripColoniesAsync)),
            new("SET01f", "Client joins while Caravan Mood Buff lets a won battle be remembered for no time; once it is "
                + "for 2 days, a colonist remembers one on both peers",
                () => WithOrdinaryPauseAsync(() => MidGameAsync(MemoryOfNoDaysAsync))),
            new("SET02b", "Client raises Realistic Rooms' somewhat-spacious threshold mid-game; the 5x5 bedroom is only "
                + "average-sized on both peers",
                () => MidGameAsync(RoomStageMidGameAsync)) { NeedsWindow = true },
            new("SET02c", "Client rejoins after the change to Realistic Rooms; the 5x5 bedroom is still average-sized on "
                + "both peers",
                () => WithOrdinaryPauseAsync(() => MidGameAsync(RoomStageAfterRejoinAsync))) { NeedsWindow = true },
            new("SET02d", "Client turns off Realistic Rooms' filth tweak after only it has looked at a dirty bedroom; the "
                + "room and the pawn in it get the uglier dirt on both peers, and the room still after a rejoin",
                () => MidGameAsync(FilthTweakAsync)) { NeedsWindow = true },
            new("SET02e", "Two colonies with and without the filth tweak: a room has the beauty of its map's colony and a "
                + "pawn sees that of their own, whoever looks first",
                () => MidGameAsync(FilthColoniesAsync)),
            new("SET03b", "Client sets Stonecutting Extended's skill to Artistic mid-game; on both peers a pawn who cuts "
                + "blocks learns Artistic",
                () => MidGameAsync(StonecuttingMidGameAsync)) { NeedsWindow = true },
            new("SET03c", "Client rejoins after the change to Stonecutting Extended; a pawn who cuts blocks still learns "
                + "Artistic on both peers",
                () => WithOrdinaryPauseAsync(() => MidGameAsync(StonecuttingAfterRejoinAsync))) { NeedsWindow = true },
            new("SET03d", "Two colonies each keep their own stonecutting work and skill as the game switches between them, "
                + "and a skill the mod does not have is refused",
                () => MidGameAsync(StonecuttingColoniesAsync)),
            new("SET04b", "Client takes the hands off marine armor in Full Armor mid-game; the armor's body part "
                + "groups agree",
                () => MidGameAsync(() => ArmorHandsAsync(true))),
            new("SET05b", "Client turns on Destroy Item's instant destruction mid-game; both peers destroy the item at "
                + "the job's first step",
                () => MidGameAsync(() => DestroyAsync("b", true))) { NeedsWindow = true },
            new("SET05c", "Client rejoins after the change to Destroy Item; both peers still destroy an item at once",
                () => WithOrdinaryPauseAsync(() => MidGameAsync(DestroyAfterRejoinAsync))) { NeedsWindow = true },
            new("SET05d", "Client uses Destroy Item's settings window: drawing it sends nothing, a slider's drag is one "
                + "change, two changes in a row both count, and a change taken back at once is gone",
                () => MidGameAsync(DestroyWindowAsync)) { NeedsWindow = true },
            new("SET05e", "Client leaves the game and has its own Destroy Item settings again",
                () => MidGameAsync(DestroyOwnSettingsAsync)) { NeedsWindow = true },
            new("SET05f", "Two colonies each keep their own Destroy Item settings as the game switches between them",
                () => MidGameAsync(DestroyColoniesAsync)),
            new("SET06b", "Client sets Social Experience from Trade's buying multiplier to 3 mid-game; the negotiator learns "
                + "three times the goods' value on both peers",
                () => MidGameAsync(TradeMidGameAsync)) { NeedsWindow = true },
            new("SET06c", "Client changes what selling teaches and rejoins; the negotiator of a deal that buys and sells "
                + "learns by both multipliers on both peers",
                () => WithOrdinaryPauseAsync(() => MidGameAsync(TradeAfterRejoinAsync))) { NeedsWindow = true },
            new("SET06d", "Two colonies each keep their own Social Experience from Trade settings as the game switches "
                + "between them",
                () => MidGameAsync(TradeColoniesAsync)),
            new("SET07b", "Client turns off Trading Spot's visitors setting mid-game; both peers leave a visitor "
                + "lord's chill spot alone",
                () => MidGameAsync(VisitorsLeftAloneAsync)) { NeedsWindow = true },
            new("SET07d", "Client turns off Trading Spot's work to place mid-game; the host's deconstruction of a spot "
                + "and its new spot are done at once on both peers",
                () => MidGameAsync(SpotWithoutWorkAsync)) { NeedsWindow = true },
            new("SET09b", "Client turns off Cook Spoiling First's home-zone limit mid-game; on both peers the cook takes "
                + "the food that rots sooner outside the home area",
                () => MidGameAsync(() => CookPickAsync("b", true, farAllowed: true))) { NeedsWindow = true },
            new("SET09c", "Client rejoins after the change to Cook Spoiling First; a new cook still takes the food outside "
                + "the home area on both peers",
                () => WithOrdinaryPauseAsync(() => MidGameAsync(CookPickAfterRejoinAsync))) { NeedsWindow = true },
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
            new("SET12b", "Client disables landforms in Geological Landforms' window mid-game; it is told only the "
                + "host can, and both games keep the host's landforms, on a new map too",
                () => MidGameAsync(LandformsRefusedAsync)) { NeedsWindow = true },
            new("SET12c", "Host disables every landform in the window; on both peers earlier and new maps' tiles have "
                + "none, and a mountain only a landform made passable cannot be reached",
                () => MidGameAsync(LandformsDisabledAsync)) { NeedsWindow = true },
            new("SET12d", "Client, whose own files keep every landform, rejoins after the host disabled them; both "
                + "worlds stay without them and no settings file changed",
                () => MidGameAsync(LandformsAfterRejoinAsync)) { NeedsWindow = true },
            new("SET12e", "Reset of Geological Landforms' settings: the client is refused; the host's drops its unsent "
                + "change, takes effect on both peers and leaves its own options alone",
                () => MidGameAsync(LandformsResetAsync)) { NeedsWindow = true },
        ];
    }

    // The game stops logging after 10000 messages, and with it the events the cases read. The host plays through the
    // whole suite, long enough to get there; the client starts afresh with each join.
    private async Task RenewHostLogAsync()
    {
        await host.RequestAsync("renew log", "log_renewed", new JsonObject(), ct);
    }

    // Part a: the mod's settings differed at the join, and the client took the host's. The client's settings files are
    // then the host's, so a warm join after a failure meets no mismatch.
    private async Task<JsonNode> AtJoinAsync(string mod, Func<Task<JsonNode>> check)
    {
        await RenewHostLogAsync();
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
        await RenewHostLogAsync();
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
    private const string Bed = "set02 bed";
    private const string AverageSized = "average-sized";
    private const string SomewhatSpaciousSlider = "slider 3";
    private const string FilthLabel = "Enable Dirt and Sand filth to be -4 Beauty";

    private async Task<JsonNode> RoomStageAsync(string stage)
    {
        await BedroomAsync();
        await host.InvokeAsync("pause", ct);
        var state = new JsonObject { ["rooms"] = new JsonArray(Bed) };
        return Arr(await WaitState(state, s => (string?)s["rooms"]?[Bed]?["space_stage"] == stage));
    }

    private async Task<JsonNode> RoomStageAtStartAsync()
    {
        await WaitSettingAsync(RealisticRooms, "filthTweakEnabled", "True");
        return await RoomStageAsync(SomewhatSpacious);
    }

    private async Task<JsonNode> RoomStageMidGameAsync()
    {
        await RoomStageAsync(SomewhatSpacious);
        var used = await UseSettingsAsync(client, RealisticRooms, [(SomewhatSpaciousSlider, SpaciousFrom)]);
        return new JsonObject { ["set"] = used, ["state"] = await RoomStageAsync(AverageSized) };
    }

    // SET02c: SET02b's change is in the game the client loads as it joins again.
    private async Task<JsonNode> RoomStageAfterRejoinAsync()
    {
        // On its own too, whatever became of SET02b.
        await UseSettingsAsync(client, RealisticRooms, [(SomewhatSpaciousSlider, SpaciousFrom)]);
        await RoomStageAsync(AverageSized);
        MatchClientConfigsToHost();
        var join = await WarmJoinAsync();
        return new JsonObject { ["join"] = join, ["state"] = await RoomStageAsync(AverageSized) };
    }

    // The dirt SET02d and SET02e look at: one layer on this many of the bedroom's 25 cells.
    private const int DirtyCells = 10;

    // A dirty bedroom with a pawn who can see, the filth tweak on, and the game paused. Both games have all of it, and
    // neither has been asked for the room's beauty.
    private async Task<string> DirtyBedroomAsync(string part)
    {
        var looker = $"set02{part} looker";
        await BedroomAsync();
        await host.InvokeAsync("pause", ct);
        await SetColonySettingsAsync(new JsonObject { ["filthTweakEnabled"] = "True" }, RealisticRooms);
        await WaitSettingAsync(RealisticRooms, "filthTweakEnabled", "True");
        // Other cases' things in the room, near the map's centre, change its beauty as the game runs: SET05a's log is gone
        // once its colonist has destroyed it, and a colonist who walks about drops trash now and then.
        await host.RequestAsync("destroy", "destroyed", new JsonObject
        {
            ["names"] = new JsonArray("set02d looker", "set05a log", "set05a destroyer", "set01f veteran", "set01f recruit",
                "set01f rookie"),
            ["if_present"] = true, ["defs"] = new JsonArray("Filth_Dirt", "Filth_Trash"),
        }, ct);
        // No work, so they do not clean.
        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = looker, ["near"] = Bed, ["work"] = new JsonArray(), ["only"] = true, ["joy"] = 1,
        }, ct);
        await host.RequestAsync("dirt", "dirt", new JsonObject { ["in"] = Bed, ["count"] = DirtyCells }, ct);
        // The looker came after the earlier dirt went, so with both there the dirt is this case's.
        await WaitInspect(i => Spawned(i, looker) && Count(i, "counts", "Filth_Dirt") == DirtyCells, ["Filth_Dirt"]);
        // Stands still, so drops nothing either.
        await client.RequestAsync("draft", "draft", new JsonObject { ["pawn"] = looker, ["drafted"] = true }, ct);
        await WaitPeersAsync(null, [(looker, "drafter.Drafted")],
            r => (string?)r["reads"]?[looker + ":drafter.Drafted"] == "True");
        return looker;
    }

    // The beauty of one layer of dirt, 0.3 of it under a roof, with the tweak and without. A room of 25 cells divides
    // the beauty of its cells by 32.5.
    private const double TweakedDirt = -4 * 0.3;
    private const double UntweakedDirt = -12 * 0.3;
    private const double RoomDivisor = 32.5;

    // SET02d.
    private async Task<JsonNode> FilthTweakAsync()
    {
        var looker = await DirtyBedroomAsync("d");
        var state = new JsonObject { ["room_beauty"] = new JsonArray(Bed), ["beauty_needs"] = new JsonArray(looker) };
        // Only the client looks: its game keeps what it computed, for the room and, this tick, for the pawn.
        var before = await client.RequestAsync("state", "state", (JsonObject)state.DeepClone(), ct);
        var used = await UseSettingsAsync(client, RealisticRooms, [(FilthLabel, false)]);
        await WaitSettingAsync(RealisticRooms, "filthTweakEnabled", "False");
        var after = await WaitPeersAsync(state, []);
        var evidence = new JsonObject { ["set"] = used, ["before"] = before.DeepClone(), ["after"] = Arr(after) };
        // What the room would have without dirt, by what the client read before the change.
        var clean = RoomNumber(before, "beauty") - (RoomNumber(before, "dirt") * TweakedDirt / RoomDivisor);
        RequireUntweakedRoom(after, clean, evidence);
        foreach (var peer in after)
        {
            var now = peer["state"]!.AsObject();
            var loss = DirtyCells * (TweakedDirt - UntweakedDirt) / Seen(now, looker, "cells");
            RequireNear(Seen(now, looker, "sees"), Seen(before, looker, "sees") - loss, "What the pawn sees", evidence);
            // The game takes a tenth of it.
            RequireNear(Seen(now, looker, "level_now"), Seen(before, looker, "level_now") - (loss / 10),
                "The level the pawn's need goes to", evidence);
        }

        // The need follows what the pawn sees every 150 ticks: two rounds.
        await RunAndStopAsync("ticks", new JsonObject { ["count"] = 300 }, "Ultrafast");
        var later = await WaitPeersAsync(state, []);
        evidence["later"] = Arr(later);
        RequireUntweakedRoom(later, clean, evidence);

        MatchClientConfigsToHost();
        evidence["join"] = await WarmJoinAsync();
        await host.InvokeAsync("pause", ct);
        var joined = await WaitPeersAsync(state, []);
        evidence["joined"] = Arr(joined);
        RequireUntweakedRoom(joined, clean, evidence);
        return evidence;
    }

    // The dirt is counted each time: the pawn may carry some about.
    private static void RequireUntweakedRoom(JsonObject[] pair, double clean, JsonObject evidence)
    {
        foreach (var peer in pair)
        {
            var room = peer["state"]!.AsObject();
            var beauty = clean + (RoomNumber(room, "dirt") * UntweakedDirt / RoomDivisor);
            RequireNear(RoomNumber(room, "beauty"), beauty, "The room's beauty", evidence);
            RequireNear(RoomNumber(room, "impressiveness"), Impressiveness(room, beauty), "The room's impressiveness",
                evidence);
        }
    }

    private static void RequireNear(double value, double expected, string what, JsonObject evidence)
    {
        if (Math.Abs(value - expected) > 0.02)
        {
            throw new CaseFailure($"{what} is {value:F3}, not {expected:F3}", evidence);
        }
    }

    // As the game computes it, from the room's other stats.
    private static double Impressiveness(JsonObject room, double beauty)
    {
        double[] factors =
        [
            Factor(RoomNumber(room, "wealth") / 1500), Factor(beauty / 3), Factor(RoomNumber(room, "space") / 125),
            Factor(1 + (Math.Min(RoomNumber(room, "cleanliness"), 0) / 2.5)),
        ];
        var score = factors.Average() + ((factors.Min() - factors.Average()) * 0.35);
        var most = factors[2] * 5;
        return 100 * (score > most ? score + ((most - score) * 0.75) : score);

        static double Factor(double value)
        {
            return Math.Abs(value) < 1 ? value : Math.Sign(value) * (1 + Math.Log(Math.Abs(value)));
        }
    }

    private static double RoomNumber(JsonObject state, string name)
    {
        return ParseNumber(state["room_beauty"]![Bed]![name]!);
    }

    private static double Seen(JsonObject state, string pawn, string name)
    {
        return ParseNumber(state["beauty_needs"]![pawn]![name]!);
    }

    private static double ParseNumber(JsonNode number)
    {
        return double.Parse(number.ToString(), System.Globalization.CultureInfo.InvariantCulture);
    }

    // SET02e. Their own colony has the tweak, the other does not; the pawn and, but for a moment, the map are the first's.
    private async Task<JsonNode> FilthColoniesAsync()
    {
        var looker = await DirtyBedroomAsync("e");
        var measured = (JsonObject)(await host.RequestAsync("room colonies", "room_colonies", new JsonObject
        {
            ["mod"] = RealisticRooms, ["in"] = Bed, ["pawn"] = looker,
            ["values"] = new JsonObject { ["filthTweakEnabled"] = "False" },
        }, ct)).DeepClone();
        var state = new JsonObject
        {
            ["room_colonies"] = new JsonArray(), ["room_beauty"] = new JsonArray(Bed),
            ["beauty_needs"] = new JsonArray(looker),
        };
        var pair = await WaitPeersAsync(state, []);
        var evidence = new JsonObject { ["measured"] = measured, ["state"] = Arr(pair) };
        foreach (var peer in pair)
        {
            var now = peer["state"]!.AsObject();
            var reads = now["room_colonies"]!.AsObject();
            var own = reads["own colony"]!.AsObject();
            var loss = DirtyCells * (TweakedDirt - UntweakedDirt);
            foreach (var (when, read) in reads)
            {
                var othersMap = when == "map is the other colony's";
                var othersPawn = when == "pawn is the other colony's";
                var beauty = ParseNumber(own["beauty"]!) - (othersMap ? loss / RoomDivisor : 0);
                RequireNear(ParseNumber(read!["beauty"]!), beauty, $"\"{when}\": the room's beauty", evidence);
                RequireNear(ParseNumber(read["impressiveness"]!), Impressiveness(now, beauty),
                    $"\"{when}\": the room's impressiveness", evidence);
                var less = othersPawn ? loss / Seen(now, looker, "cells") : 0;
                RequireNear(ParseNumber(read["sees"]!), ParseNumber(own["sees"]!) - less,
                    $"\"{when}\": what the pawn sees", evidence);
                RequireNear(ParseNumber(read["level_now"]!), ParseNumber(own["level_now"]!) - (less / 10),
                    $"\"{when}\": the level the pawn's need goes to", evidence);
            }
        }

        return evidence;
    }

    private async Task BedroomAsync()
    {
        if (_built.Add(Bed))
        {
            await host.RequestAsync("spawn stuffed", "spawned", new JsonObject
            {
                ["name"] = Bed, ["def"] = "Bed", ["stuff"] = "WoodLog", ["platform"] = 5,
            }, ct);
            await host.RequestAsync("room", "room_built", new JsonObject { ["around"] = Bed, ["radius"] = 2 }, ct);
            await WaitInspect(i => Spawned(i, Bed));
        }
    }

    private async Task<JsonNode> StonecuttingMidGameAsync()
    {
        await host.InvokeAsync("pause", ct);
        await SetColonySettingsAsync(new JsonObject { ["usedSkill"] = "0" }, Stonecutting);
        await WaitRecipeSkillAsync("Crafting");
        // Its window closes with the change not sent yet, and the mod then writes its settings into the recipes: they
        // must be the colony's, not the change.
        var used = await UseSettingsAsync(client, Stonecutting, [("Artistic", true)], hold: true,
            state: DefRequest("RecipeDef", GraniteBlocks, "workSkill"));
        var atClose = (string?)used["at_close"]?["defs"]?[$"RecipeDef/{GraniteBlocks}"]?["workSkill"];
        if (atClose != "Crafting")
        {
            throw new CaseFailure($"The client's recipe has the skill {atClose} before the change is made", used);
        }

        await WaitRecipeSkillAsync("Artistic");
        return new JsonObject { ["set"] = used, ["cut"] = await CutBlocksAsync("b") };
    }

    // SET03c: SET03b's change is in the game the client loads as it joins again.
    private async Task<JsonNode> StonecuttingAfterRejoinAsync()
    {
        // On its own too, whatever became of SET03b.
        await host.InvokeAsync("pause", ct);
        await UseSettingsAsync(client, Stonecutting, [("Artistic", true)]);
        await WaitRecipeSkillAsync("Artistic");
        MatchClientConfigsToHost();
        var join = await WarmJoinAsync();
        await WaitRecipeSkillAsync("Artistic");
        return new JsonObject { ["join"] = join, ["cut"] = await CutBlocksAsync("c") };
    }

    // A colonist cuts one granite chunk into blocks, with the skill set to Artistic: that is what they must learn.
    private async Task<JsonNode> CutBlocksAsync(string part)
    {
        var table = $"set03{part} table";
        var cutter = $"set03{part} cutter";
        // A tenth of the work, so the case does not wait for it.
        await SetColonySettingsAsync(new JsonObject { ["workAmountMultiplier"] = "0.1" }, Stonecutting);
        await WaitSettingAsync(Stonecutting, "workAmountMultiplier", "0.1");
        await host.RequestAsync("destroy", "destroyed", new JsonObject
        {
            // An earlier case's cutter, whose table still has its bill, would take this one's chunk.
            ["names"] = new JsonArray("set03b table"), ["if_present"] = true, ["defs"] = new JsonArray("ChunkGranite"),
        }, ct);
        // On a floor, which needs the cells around it free: an earlier case's cook may have left food on the chunk's.
        await SpawnOnFloor("Concrete", false, (table, "TableStonecutter"));
        // Behind the table: an item spawned near the map's centre can land in SET02's bedroom, which has no door.
        await host.RequestAsync("drop", "dropped", new JsonObject
        {
            ["name"] = $"set03{part} chunk", ["def"] = "ChunkGranite", ["near"] = table, ["dz"] = 1,
        }, ct);
        await host.RequestAsync("colonist", "spawned", new JsonObject
        {
            ["name"] = cutter, ["near"] = table, ["work"] = new JsonArray("Crafting", "Art"), ["only"] = true, ["joy"] = 1,
        }, ct);
        await WaitInspect(i => Spawned(i, cutter));
        // From level 10 a skill decays every 200 ticks, at a high level by more than the chunk teaches.
        await host.RequestAsync("skill", "skill_set", new JsonObject
        {
            ["pawn"] = cutter, ["skill"] = "Artistic", ["level"] = 5,
        }, ct);
        await host.RequestAsync("add bill", "bill_added", new JsonObject
        {
            ["on"] = table, ["recipe"] = GraniteBlocks, ["pawn"] = cutter,
        }, ct);
        var state = new JsonObject { ["experience"] = new JsonArray(cutter) };
        var before = (await WaitPeersAsync(state, []))[0]["state"]!.AsObject();
        var after = await NamingDivergenceAsync(state, async () =>
        {
            await RunAndStopAsync("learned", new JsonObject
            {
                ["pawn"] = cutter, ["skills"] = new JsonArray("Artistic", "Crafting"), ["within"] = WorkTicks,
            }, "Ultrafast");
            return await WaitPeersAsync(state, []);
        });
        var evidence = new JsonObject { ["before"] = before.DeepClone(), ["after"] = Arr(after) };
        foreach (var peer in after)
        {
            var now = peer["state"]!.AsObject();
            if ((Experience(now, cutter, "Artistic") <= Experience(before, cutter, "Artistic"))
                || (Experience(now, cutter, "Crafting") > Experience(before, cutter, "Crafting")))
            {
                throw new CaseFailure("The pawn who cut blocks did not learn Artistic alone", evidence);
            }
        }

        return evidence;
    }

    private static double Experience(JsonObject state, string pawn, string skill)
    {
        return (double)state["experience"]![pawn]![skill]!;
    }

    // SET03d.
    private async Task<JsonNode> StonecuttingColoniesAsync()
    {
        await host.InvokeAsync("pause", ct);
        await SetColonySettingsAsync(new JsonObject
        {
            ["usedSkill"] = "1", ["workAmountMultiplier"] = "0.5", ["bulkWorkAmountMultiplier"] = "1.5",
            ["skillLearnFactor"] = "2",
        }, Stonecutting);
        await WaitSettingAsync(Stonecutting, "skillLearnFactor", "2");
        // Refused whole: the work in the same change stays as it was too.
        await SetColonySettingsAsync(new JsonObject { ["workAmountMultiplier"] = "1", ["usedSkill"] = "3" }, Stonecutting);
        const string Bulk = "Make_StoneBlocksBulkGranite";
        var switched = (JsonObject)(await host.RequestAsync("settings colonies", "settings_colonies", new JsonObject
        {
            ["mod"] = Stonecutting,
            ["defs"] = new JsonArray($"RecipeDef/{GraniteBlocks}.workSkill", $"RecipeDef/{GraniteBlocks}.workAmount",
                $"RecipeDef/{GraniteBlocks}.workSkillLearnFactor", $"RecipeDef/{Bulk}.workAmount",
                "StatDef/StonecuttingSpeed.skillNeedFactors.0.skill"),
            ["values"] = new JsonObject
            {
                ["usedSkill"] = "2", ["workAmountMultiplier"] = "1.5", ["bulkWorkAmountMultiplier"] = "0.5",
                ["skillLearnFactor"] = "1",
            },
        }, ct)).DeepClone();
        // The mod's work is 1600 times its setting, and 4800 times for a bulk recipe.
        static string Defs(string skill, string work, string learn, string bulk) =>
            $"{GraniteBlocks}.workSkill={skill}, {GraniteBlocks}.workAmount={work}, "
            + $"{GraniteBlocks}.workSkillLearnFactor={learn}, {Bulk}.workAmount={bulk}, "
            + $"StonecuttingSpeed.skillNeedFactors.0.skill={skill}";
        var own = Defs("Artistic", "800", "2", "7200");
        var initial = Defs("Crafting", "1600", "0.25", "3840");
        var other = Defs("Construction", "2400", "1", "2400");
        return await SettingsColoniesAsync(switched, own, initial, other);
    }

    // Checks what both peers read in each colony of the "settings colonies" action, and that a switch allocates nothing.
    private async Task<JsonNode> SettingsColoniesAsync(JsonObject switched, string own, string initial, string other)
    {
        string[] expected =
        [
            "own: " + own,
            // A colony that has changed nothing has the host's settings, not those of the colony before it.
            "other, before its change: " + initial,
            "other: " + other,
            "own, nested: " + own,
            "other again: " + other,
            "own again: " + own,
            "other, raw: " + other,
            "own, after raw: " + own,
        ];
        var pair = await WaitState(new JsonObject { ["settings_colonies"] = new JsonArray() },
            s => s["settings_colonies"]?.AsArray().Select(r => (string?)r).SequenceEqual(expected) == true);
        if (((double)switched["different_bytes"]! >= 1) || ((double)switched["same_bytes"]! >= 1))
        {
            throw new CaseFailure("A colony switch allocates memory", switched);
        }

        return new JsonObject { ["switched"] = switched, ["state"] = Arr(pair) };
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
    // destruction destroys it. Compared after the job's first such tick. "turnOn" has the client turn instant
    // destruction on first, in the mod's settings window; "instant" is what both peers must then do.
    private Task<JsonNode> DestroyAsync(string part, bool turnOn)
    {
        return DestroyAsync(part, turnOn, instant: turnOn);
    }

    private async Task<JsonNode> DestroyAsync(string part, bool turnOn, bool instant)
    {
        var item = $"set05{part} log";
        var destroyer = $"set05{part} destroyer";
        await host.InvokeAsync("pause", ct);
        // The other part's log, damaged and still designated, would draw this part's destroyer to it first.
        await host.RequestAsync("destroy", "destroyed", new JsonObject
        {
            ["names"] = new JsonArray("set05a log", "set05b log", "set05c log"), ["if_present"] = true,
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
        JsonObject? set = null;
        if (turnOn)
        {
            set = await UseSettingsAsync(client, DestroyItem, [("Instant destruction", true)]);
            await WaitSettingAsync(DestroyItem, "instantDestruction", "True");
        }

        JsonObject[] after;
        try
        {
            // A damaged item is gone after some 1500 ticks, long after the stop.
            await RunAndStopAsync("damaged", new JsonObject { ["thing"] = item, ["within"] = WorkTicks });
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

        if (Spawned(after[0], item) == instant)
        {
            throw new CaseFailure(instant
                ? $"Both peers only damaged {item}: instant destruction is off"
                : $"Both peers destroyed {item} at once: instant destruction is on");
        }

        return new JsonObject
        {
            ["set"] = set?.DeepClone(), ["start_hit_points"] = start, ["hit_points"] = Health(after[0], item),
        };
    }

    // SET05c: SET05b's change is in the game the client loads as it joins again.
    private async Task<JsonNode> DestroyAfterRejoinAsync()
    {
        // On its own too, whatever became of SET05b.
        await UseSettingsAsync(client, DestroyItem, [("Instant destruction", true)]);
        await WaitSettingAsync(DestroyItem, "instantDestruction", "True");
        MatchClientConfigsToHost();
        var join = await WarmJoinAsync();
        await WaitSettingAsync(DestroyItem, "instantDestruction", "True");
        return new JsonObject { ["join"] = join, ["destroy"] = await DestroyAsync("c", false, instant: true) };
    }

    // SET05d. The speed's slider moves in steps of a tenth of its power of ten, and the window rewrites the speed from it
    // each time it draws: a speed between two steps, as a settings file can hold, must stay as it is until the player
    // moves the slider.
    private async Task<JsonNode> DestroyWindowAsync()
    {
        const string BetweenSteps = "0.35";
        var evidence = new JsonObject();
        await host.InvokeAsync("pause", ct);
        await SetColonySettingsAsync(new JsonObject
        {
            ["instantDestruction"] = "False", ["destructionSpeed"] = BetweenSteps, ["maxDestroyers"] = "2",
        });
        await WaitSettingAsync(DestroyItem, "destructionSpeed", BetweenSteps);
        var before = await SettingsCommandsAsync();
        evidence["idle"] = await UseSettingsAsync(client, DestroyItem, [], idle: 20);
        // A drag over several values, let go only as the window closes. Its command also comes after any the idle draws
        // sent, so once it has landed there must have been one.
        evidence["drag"] = await UseSettingsAsync(client, DestroyItem, [("Max simultaneous destroyers", 3),
            ("Max simultaneous destroyers", 4), ("Max simultaneous destroyers", 5)], idle: 5, hold: true);
        await WaitSettingAsync(DestroyItem, "maxDestroyers", "5");
        await WaitSettingAsync(DestroyItem, "destructionSpeed", BetweenSteps, timeoutSeconds: 0);
        var sent = await SettingsCommandsAsync() - before;
        if (sent != 1)
        {
            throw new CaseFailure($"Idle draws and one drag sent {sent} commands, not 1", evidence);
        }

        // Two changes to a colony that already has values of its own, the second while the first may be on its way.
        evidence["two"] = await UseSettingsAsync(client, DestroyItem,
            [("Max simultaneous destroyers", 3), ("Destruction speed", 1)]);
        await WaitSettingAsync(DestroyItem, "maxDestroyers", "3");
        await WaitSettingAsync(DestroyItem, "destructionSpeed", "10");

        // On and off again in the next draw. The number set after it shows when both commands have landed.
        evidence["undo"] = await UseSettingsAsync(client, DestroyItem,
            [("Instant destruction", true), ("Instant destruction", false), ("Max simultaneous destroyers", 6)]);
        await WaitSettingAsync(DestroyItem, "maxDestroyers", "6");
        await WaitSettingAsync(DestroyItem, "instantDestruction", "False", timeoutSeconds: 0);
        return evidence;
    }

    // SET05e: the client plays by the colony's settings, not by its own file's, and its own come back in the menu.
    private async Task<JsonNode> DestroyOwnSettingsAsync()
    {
        await host.InvokeAsync("pause", ct);
        await UseSettingsAsync(client, DestroyItem, [("Instant destruction", true)]);
        await WaitSettingAsync(DestroyItem, "instantDestruction", "True");
        await client.EventAsync("disconnect", "disconnected", ct);
        // The host's defaults, which the client's files hold since it took the host's settings.
        string own = "";
        await Until(async () =>
        {
            var instant = (string?)(await ReadSetting(client, DestroyItem, "instantDestruction"))["after"];
            var speed = (string?)(await ReadSetting(client, DestroyItem, "destructionSpeed"))["after"];
            var most = (string?)(await ReadSetting(client, DestroyItem, "maxDestroyers"))["after"];
            own = $"{instant}, {speed}, {most}";
            return own == "False, 1, 2";
        }, 30, "The client's own Destroy Item settings (off, 1, 2) did not come back after it left");
        await client.RequestAsync("join", "join_requested", new JsonObject(), ct);
        var pair = await WaitPair(timeoutSeconds: 180);
        await WaitSettingAsync(DestroyItem, "instantDestruction", "True");
        return new JsonObject { ["own"] = own, ["joined_again"] = Arr(pair) };
    }

    // SET05f: the harness cannot start a game with two player colonies, so the switches Multiplayer makes between them
    // are made in one command on both peers, with a second colony that has no map or pawns.
    private async Task<JsonNode> DestroyColoniesAsync()
    {
        await host.InvokeAsync("pause", ct);
        await SetColonySettingsAsync(new JsonObject
        {
            ["instantDestruction"] = "False", ["destructionSpeed"] = "0.5", ["maxDestroyers"] = "4",
        });
        await WaitSettingAsync(DestroyItem, "maxDestroyers", "4");
        var switched = (JsonObject)(await host.RequestAsync("settings colonies", "settings_colonies", new JsonObject
        {
            ["mod"] = DestroyItem, ["settings"] = "DestroyItem.Settings",
            ["values"] = new JsonObject
            {
                ["instantDestruction"] = "True", ["destructionSpeed"] = "2", ["maxDestroyers"] = "7",
            },
        }, ct)).DeepClone();
        return await SettingsColoniesAsync(switched,
            own: "instantDestruction=False, destructionSpeed=0.5, maxDestroyers=4",
            initial: "instantDestruction=False, destructionSpeed=1, maxDestroyers=2",
            other: "instantDestruction=True, destructionSpeed=2, maxDestroyers=7");
    }

    // Waits until a setting has this value on both peers: a change made in the window is a command, which lands later.
    private async Task WaitSettingAsync(string mod, string field, string value, int timeoutSeconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (true)
        {
            var onHost = (string?)(await ReadSetting(host, mod, field))["after"];
            var onClient = (string?)(await ReadSetting(client, mod, field))["after"];
            if ((onHost == value) && (onClient == value))
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new CaseFailure($"{mod}'s {field} is not {value} on both peers: host {onHost}, client {onClient}");
            }

            await Task.Delay(200, ct);
        }
    }

    // How many settings changes the host has run, refused ones too.
    private Task<int> SettingsCommandsAsync()
    {
        return SettingsCommandsAsync(host);
    }

    private async Task<int> SettingsCommandsAsync(Peer peer)
    {
        return (int)(await peer.EventAsync("settings commands", "settings_commands", ct))["count"]!;
    }

    // Gives the colony these settings with compat's own command, for values the case does not set in the window, and
    // waits until both games have run it: a refused change, or one to the values it has, shows in no setting.
    private async Task SetColonySettingsAsync(JsonObject values, string mod = DestroyItem)
    {
        var (onHost, onClient) = (await SettingsCommandsAsync(host), await SettingsCommandsAsync(client));
        await client.RequestAsync("colony settings", "colony_settings",
            new JsonObject { ["mod"] = mod, ["values"] = values }, ct);
        await Until(async () => await SettingsCommandsAsync(host) > onHost && await SettingsCommandsAsync(client) > onClient,
            20, $"The change to the colony's settings of {mod} did not run on both peers");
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

    // SET07: a trading spot points visitor lords at itself on every tick, while its setting is on.
    private const string VisitorsLabel = "Visitors go to Trading Spot";
    private const string WorkLabel = "Requires Work To Place";

    // Pauses, and makes the case's own trading spot, the only one, and returns its name and cell.
    private async Task<(string Spot, string Cell)> SpotAsync(string part)
    {
        var spot = $"set07{part} spot";
        await host.InvokeAsync("pause", ct);
        // A new spot destroys any other, so the case's is the only one.
        await host.RequestAsync("remove buildings", "buildings_removed",
            new JsonObject { ["def"] = "TradingSpot" }, ct);
        await Spawn((spot, "TradingSpot"));
        var reads = new JsonObject { ["reads"] = await ReadAsync(host, [(spot, "Position")]) };
        return (spot, ReadValue(reads, spot, "Position")!);
    }

    private async Task<string> VisitorAsync(string part, string spot)
    {
        var visitor = $"set07{part} visitor";
        await host.RequestAsync("visitor", "spawned", new JsonObject
        {
            ["name"] = visitor, ["near"] = spot, ["distance"] = 15,
        }, ct);
        await WaitInspect(i => Spawned(i, visitor));
        return visitor;
    }

    private static string? ChillSpot(JsonObject state, string visitor)
    {
        return (string?)state["lords"]?[visitor]?["chill_spot"];
    }

    private async Task<JsonNode> VisitorsAsync()
    {
        var (spot, cell) = await SpotAsync("a");
        var visitor = await VisitorAsync("a", spot);
        var state = new JsonObject { ["lords"] = new JsonArray(visitor) };
        // The spot moves a lord on the first tick after it came, on both peers, unless the client's setting is off.
        var moved = await NamingDivergenceAsync(state, async () =>
        {
            await RunAndStopAsync("chill spot", new JsonObject
            {
                ["visitor"] = visitor, ["at"] = spot, ["within"] = 600,
            }, "Ultrafast");
            return await WaitPeersAsync(state, [], r => ChillSpot(r["state"]!.AsObject(), visitor) == cell);
        });
        var evidence = new JsonObject { ["spot"] = cell, ["moved"] = Arr(moved) };
        evidence["state"] = Arr(await RunOnAsync(state));
        return evidence;
    }

    // 120 ticks on, so a peer that moves a lord later has done it too.
    private Task<JsonObject[]> RunOnAsync(JsonObject state)
    {
        return NamingDivergenceAsync(state, async () =>
        {
            await RunAndStopAsync("ticks", new JsonObject { ["count"] = 120 }, "Ultrafast");
            return await WaitPeersAsync(state, []);
        });
    }

    // SET07b.
    private async Task<JsonNode> VisitorsLeftAloneAsync()
    {
        var (spot, cell) = await SpotAsync("b");
        var used = await UseSettingsAsync(client, TradingSpot, [(VisitorsLabel, false)]);
        await WaitSettingAsync(TradingSpot, "VisitorsGoToTradeSpot", "False");
        var visitor = await VisitorAsync("b", spot);
        var state = new JsonObject { ["lords"] = new JsonArray(visitor) };
        var start = await WaitPeersAsync(state, []);
        var before = ChillSpot(start[0]["state"]!.AsObject(), visitor);
        var pair = await RunOnAsync(state);
        var evidence = new JsonObject { ["spot"] = cell, ["set"] = used, ["chill_spot"] = before, ["state"] = Arr(pair) };
        foreach (var peer in pair)
        {
            var after = ChillSpot(peer["state"]!.AsObject(), visitor);
            if ((after == null) || (after != before) || (after == cell))
            {
                throw new CaseFailure($"The visitor's chill spot went from {before} to {after} with the setting off; "
                    + $"the trading spot is at {cell}", evidence);
            }
        }

        return evidence;
    }

    // SET07d. The spot that stands already has had its work read while it took work, as the game does for a raid or a
    // drop pod. RimWorld removes a building without work as soon as it is to be deconstructed, and builds one at once.
    private async Task<JsonNode> SpotWithoutWorkAsync()
    {
        var (spot, cell) = await SpotAsync("d");
        await UseSettingsAsync(client, TradingSpot, [(WorkLabel, true)]);
        await WaitSettingAsync(TradingSpot, "RequiresWorkToPlace", "True");
        var before = await WaitPeersAsync(null, [(spot, "IsClearableFreeBuilding")]);
        if (ReadValue(before[0], spot, "IsClearableFreeBuilding") != "False")
        {
            throw new CaseFailure("The trading spot takes no work before the change", before[0]);
        }

        var used = await UseSettingsAsync(client, TradingSpot, [(WorkLabel, false)]);
        await WaitSettingAsync(TradingSpot, "RequiresWorkToPlace", "False");
        await Spawn(("set07d log", "WoodLog"));
        await Designate(host, "RimWorld.Designator_Deconstruct", at: spot);
        var state = new JsonObject { ["built"] = new JsonArray("TradingSpot") };
        var evidence = new JsonObject { ["spot"] = cell, ["set"] = used, ["before"] = Arr(before) };
        evidence["deconstructed"] = Arr(await WaitPeersAsync(state, [], r => Built(r).Length == 0));
        await host.RequestAsync("build", "build", new JsonObject { ["def"] = "TradingSpot", ["at"] = "set07d log" }, ct);
        evidence["built"] = Arr(await WaitPeersAsync(state, [],
            r => Built(r) is [var only] && only.StartsWith("TradingSpot ", StringComparison.Ordinal)));
        return evidence;
    }

    private static string[] Built(JsonObject report)
    {
        return report["state"]!["built"]!["TradingSpot"]!.AsArray().Select(b => (string)b!).ToArray();
    }

    private async Task<JsonObject> CookLimitOffAsync()
    {
        var used = await UseSettingsAsync(client, CookSpoilingFirst,
            [("Restrict ingredient search to home zone", false)]);
        await WaitSettingAsync(CookSpoilingFirst, "restrictToHomeZone", "False");
        return used;
    }

    // SET09c: SET09b's change is in the game the client loads as it joins again.
    private async Task<JsonNode> CookPickAfterRejoinAsync()
    {
        // On its own too, whatever became of SET09b.
        await host.InvokeAsync("pause", ct);
        var used = await CookLimitOffAsync();
        MatchClientConfigsToHost();
        var join = await WarmJoinAsync();
        await WaitSettingAsync(CookSpoilingFirst, "restrictToHomeZone", "False");
        return new JsonObject
        {
            ["set"] = used, ["join"] = join, ["check"] = await CookPickAsync("c", false, farAllowed: true),
        };
    }

    // SET09: a cook's bill takes potatoes. Fresh ones lie near the stove in the home area, ones that rot sooner lie
    // further away outside it: Cook Spoiling First picks those only without its home-zone limit. The pick is each
    // peer's own logged ingredient search (the test mod's bill_search event), not the cook's job once the game pauses.
    private async Task<JsonNode> CookPickAsync(string part, bool midGame, bool farAllowed)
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
                // An earlier case's cook, whose stove still has its bill, would take this one's potatoes.
                ["names"] = new JsonArray("set09a stove", "set09b stove"), ["if_present"] = true,
                ["defs"] = new JsonArray("RawPotatoes"),
            }, ct);
            // A stove spawned while paused gets power once the game runs; unpowered, it offers its cook no job.
            await SpawnPowered((stove, "ElectricStove"));
            await RunAndStopAsync("powered", new JsonObject { ["thing"] = stove, ["within"] = 2500 }, "Ultrafast");
            // While the game ran, a pawn may have put potatoes of its own on the map, which the cook could take.
            await host.RequestAsync("destroy", "destroyed", new JsonObject
            {
                ["names"] = new JsonArray(), ["defs"] = new JsonArray("RawPotatoes"),
            }, ct);
            await host.RequestAsync("colonist", "spawned", new JsonObject
            {
                ["name"] = cook, ["near"] = stove, ["work"] = new JsonArray("Cooking"), ["only"] = true, ["joy"] = 1,
            }, ct);
            await SpawnRottingAsync(near, stove, 2, 0f);
            await SpawnRottingAsync(far, stove, 10, 0.5f);
            await host.RequestAsync("home", "home_set", new JsonObject { ["at"] = far, ["home"] = false }, ct);
            var set = midGame ? await CookLimitOffAsync() : null;
            var home = (await WaitPeersAsync(new JsonObject { ["home"] = new JsonArray(near, far) }, []))[0];
            // The bill comes last, so the cook's first search is one the case watches.
            var step = await BillSearchCheckpointAsync();
            await host.RequestAsync("add bill", "bill_added", new JsonObject
            {
                ["on"] = stove, ["recipe"] = "CookMealSimple", ["pawn"] = cook, ["only"] = "RawPotatoes",
            }, ct);
            var searches = await NextBillSearchAsync(step, cook);
            var evidence = new JsonObject
            {
                ["set"] = set, ["home"] = home["state"]?["home"]?.DeepClone(),
                ["searches"] = Arr(searches),
            };
            var (onHost, onClient) = (BillSearches.Pick(searches[0]), BillSearches.Pick(searches[1]));
            if (onHost != onClient)
            {
                throw new CaseFailure("The cook's first ingredient search picked differently: the host "
                    + $"{BillSearches.Describe(searches[0])}, the client {BillSearches.Describe(searches[1])}",
                    evidence);
            }

            var expected = farAllowed ? far : near;
            if (onHost != expected)
            {
                throw new CaseFailure($"Both peers' cooks {BillSearches.Describe(searches[0])}, not {expected}, "
                    + (farAllowed ? "which rot sooner and no home-zone limit rules out"
                        : "the only potatoes the host's home-zone limit allows"), evidence);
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

    private const string FeaturesTab = "tab Map Features";
    private const string BiomesTab = "tab Biome Config";
    private const string ResetButton = "button Reset everything to default";
    private const string OnlyHost = "Only the host can change the settings of Geological Landforms";

    // SET12b: the client clicks the row of a landform SET12a's map has, and of the home biome.
    private async Task<JsonNode> LandformsRefusedAsync()
    {
        await host.InvokeAsync("pause", ct);
        var before = await LandformWorldAsync();
        var maps = new JsonObject { ["map_tiles"] = new JsonArray("set12 a") };
        var landform = ((string?)(await WaitState(maps))[0]["map_tiles"]!["set12 a"]!["landforms"])?.Split(", ")[0];
        var rows = await client.EventAsync("landform rows", "landform_rows", ct);
        if (string.IsNullOrEmpty(landform) || (string?)rows["landforms"]?[landform] is not { } row)
        {
            throw new CaseFailure($"SET12a's map has no landform with a row in the window: {landform}");
        }

        // Map Preview is not in the suite: a thread of the test's reads tiles as it does while the window is used.
        var reader = await client.EventAsync("landform reader", "landform_reader", ct);
        var used = await UseSettingsAsync(client, Landforms, [(FeaturesTab, true), ("row " + row, true)], idle: 60,
            state: new JsonObject { ["messages"] = true });
        var read = await client.EventAsync("stop landform reader", "landform_reader_stopped", ct);
        if (read["misread"] is not null || (int)read["reads"]! < (int)reader["tiles"]!)
        {
            throw new CaseFailure("Another thread did not read the game's landforms while the client used the window: "
                + read.ToJsonString(), used);
        }

        var biome = await UseSettingsAsync(client, Landforms, [(BiomesTab, true), ("row " + rows["biome_row"], true)],
            idle: 2);
        var told = used["at_close"]?["messages"]?.AsArray().Any(m => ((string?)m)!.StartsWith(OnlyHost)) == true;
        if (!told)
        {
            throw new CaseFailure("The client was not told that only the host can change the settings", used);
        }

        // The commands themselves, without the window. The server takes the first from the host only; the second is for
        // settings each colony has. It lands after the first would have.
        var commands = await SettingsCommandsAsync();
        var values = new JsonObject { ["DisabledLandforms"] = "1:" + landform };
        await client.RequestAsync("colony settings", "colony_settings", new JsonObject
        {
            ["mod"] = Landforms, ["values"] = values.DeepClone(), ["shared"] = true,
        }, ct);
        await SetColonySettingsAsync(values, Landforms);
        var ran = await SettingsCommandsAsync() - commands;
        var after = await LandformWorldAsync();
        var evidence = new JsonObject
        {
            ["used"] = used, ["other_thread"] = read.DeepClone(), ["biome"] = biome, ["before"] = before.DeepClone(),
            ["after"] = after.DeepClone(), ["commands"] = ran,
        };
        if (ran != 1 || !JsonNode.DeepEquals(before, after))
        {
            throw new CaseFailure("The client changed the game's landforms", evidence);
        }

        // The tile the new map gets may have no landform; SET12a's map, generated with one, is compared too.
        evidence["map"] = await NewMapLandformAsync("set12 b", "set12 a");
        return evidence;
    }

    // SET12c: the host clicks every landform's row, and the home biome's.
    private async Task<JsonNode> LandformsDisabledAsync()
    {
        await host.InvokeAsync("pause", ct);
        var before = await LandformWorldAsync();
        if (before["mountain"] is null)
        {
            throw new CaseFailure("No mountain that a landform makes passable can be reached, so path costs cannot "
                + "show", before);
        }

        var used = await DisableLandformsAsync();
        var after = await LandformWorldAsync(before["mountain"]);
        var evidence = new JsonObject
        {
            ["used"] = used, ["before"] = before.DeepClone(), ["after"] = after.DeepClone(),
        };
        if ((bool)after["mountain_passable"]! || (bool)after["mountain_reachable"]!)
        {
            throw new CaseFailure("The mountain without a landform can still be crossed", evidence);
        }

        await NewMapAsync("set12 c");
        var state = new JsonObject { ["map_tiles"] = new JsonArray("set12 a", "set12 c") };
        var maps = await WaitState(state, timeoutSeconds: 120);
        evidence["maps"] = Arr(maps);
        if (maps[0]["map_tiles"]!.AsObject().Any(m => !string.IsNullOrEmpty((string?)m.Value!["landforms"])))
        {
            throw new CaseFailure("A map's tile still has a landform", evidence);
        }

        return evidence;
    }

    // SET12d: the save has landforms disabled that the client's own files, the host's of the start, do not.
    private async Task<JsonNode> LandformsAfterRejoinAsync()
    {
        await host.InvokeAsync("pause", ct);
        // On its own too, whatever became of SET12c.
        await DisableLandformsAsync();
        await ChangeInactiveListAsync();
        var before = await LandformWorldAsync();
        MatchClientConfigsToHost();
        var join = await WarmJoinAsync();
        await host.InvokeAsync("pause", ct);
        var after = await LandformWorldAsync();
        var evidence = new JsonObject
        {
            ["join"] = join, ["before"] = before.DeepClone(), ["after"] = after.DeepClone(),
        };
        foreach (var part in new[] { "saved_lists", "biomes_without", "passable_mountains" })
        {
            if (!JsonNode.DeepEquals(before[part], after[part]))
            {
                throw new CaseFailure($"The rejoin changed {part}", evidence);
            }
        }

        RequireLandformFilesUnchanged(evidence);
        return evidence;
    }

    // SET12e: the mouse counts as held, so the host's click on a row is not sent before the reset is.
    private async Task<JsonNode> LandformsResetAsync()
    {
        await host.InvokeAsync("pause", ct);
        await DisableLandformsAsync();
        await ChangeInactiveListAsync();
        var before = await LandformWorldAsync();
        var refused = await UseSettingsAsync(client, Landforms, [(ResetButton, true), ("dialog", true)], idle: 2);
        var evidence = new JsonObject { ["refused"] = refused };
        if (((string?)refused["used"]!.AsArray().Last()!["text"])?.StartsWith(OnlyHost) != true
            || !JsonNode.DeepEquals(before, await LandformWorldAsync()))
        {
            throw new CaseFailure("The client was not refused the reset", evidence);
        }

        var commands = await SettingsCommandsAsync();
        var biome = (await host.EventAsync("landform rows", "landform_rows", ct))["biome_row"];
        evidence["reset"] = await UseSettingsAsync(host, Landforms,
        [
            (BiomesTab, true), ("row " + biome, true), ("tab General", true),
            ("Show content source labels", false), (ResetButton, true), ("dialog", true),
        ], idle: 5, hold: true);
        await WaitState(new JsonObject { ["landform_world"] = true }, s => Count(s, "disabled") == 0);
        var after = await LandformWorldAsync();
        var ran = await SettingsCommandsAsync() - commands;
        evidence["after"] = after.DeepClone();
        evidence["commands"] = ran;
        if (ran != 1 || after["biomes_without"]!.AsArray().Count != 0 || (int)after["passable_mountains"]! == 0
            || (string?)after["saved_lists"]![InactiveList] != InactiveDefault)
        {
            throw new CaseFailure("The reset did not bring the defaults back in one change", evidence);
        }

        var labels = new JsonObject { ["landform_labels"] = true };
        foreach (var peer in Peers)
        {
            var own = await peer.RequestAsync("state", "state", (JsonObject)labels.DeepClone(), ct);
            if ((bool)own["landform_labels"]! != (peer == client))
            {
                throw new CaseFailure($"The {peer.Role}'s own option was not left alone", evidence);
            }
        }

        RequireLandformFilesUnchanged(evidence);
        return evidence;
    }

    // The landforms disabled with Odyssey, which the suite plays without, so no window shows them; the mod's defaults.
    private const string InactiveList = "Odyssey_DisabledLandforms";
    private const string InactiveDefault = "Archipelago,Cliff,CliffAndCoast,CliffCorner,Coast,CoastalIsland,Cove,"
        + "DryLake,Fjord,Lake,LakeWithIsland,Oasis,Peninsula,Valley";

    // Gives the game an inactive list unlike the default every player's own settings have.
    private async Task ChangeInactiveListAsync()
    {
        await host.RequestAsync("colony settings", "colony_settings", new JsonObject
        {
            ["mod"] = Landforms, ["values"] = new JsonObject { [InactiveList] = "1:Lake" }, ["shared"] = true,
        }, ct);
        await WaitState(new JsonObject { ["landform_world"] = true },
            s => (string?)s["landform_world"]!["saved_lists"]![InactiveList] == "Lake");
    }

    // Clicks, on the host, the row of every landform that is not disabled, and of the home biome if it has landforms.
    private async Task<JsonNode> DisableLandformsAsync()
    {
        var rows = await host.EventAsync("landform rows", "landform_rows", ct);
        var world = await LandformWorldAsync();
        var steps = new List<(string, JsonNode)>();
        if (rows["landforms"]!.AsObject().Count > 0)
        {
            steps.Add((FeaturesTab, true));
            steps.AddRange(rows["landforms"]!.AsObject().Select(r => ("row " + r.Value, (JsonNode)true)));
        }

        var biome = (string)rows["biome"]!;
        if (!world["biomes_without"]!.AsArray().Any(b => (string?)b == biome))
        {
            steps.AddRange([(BiomesTab, true), ("row " + rows["biome_row"], true)]);
        }

        if (steps.Count == 0)
        {
            return new JsonObject();
        }

        var used = await UseSettingsAsync(host, Landforms, steps.ToArray());
        var disabled = Count(new JsonObject { ["landform_world"] = world.DeepClone() }, "disabled")
            + rows["landforms"]!.AsObject().Count;
        await WaitState(new JsonObject { ["landform_world"] = true },
            s => Count(s, "disabled") == disabled && Count(s, "biomes_without") == 1);
        return used;
    }

    private static int Count(JsonObject state, string list)
    {
        return state["landform_world"]![list]!.AsArray().Count;
    }

    // What the settings make of the world, the same on both peers.
    private async Task<JsonObject> LandformWorldAsync(JsonNode? tile = null)
    {
        JsonNode request = tile == null ? true : new JsonObject { ["tile"] = tile.DeepClone() };
        var pair = await WaitState(new JsonObject { ["landform_world"] = request });
        return pair[0]["landform_world"]!.DeepClone().AsObject();
    }

    // Neither game may write the settings file of either player: they are those of the start still.
    private void RequireLandformFilesUnchanged(JsonObject evidence)
    {
        var start = HostConfigs().Where(c => c.Key.Contains("GeologicalLandforms")).ToDictionary();
        foreach (var peer in Peers)
        {
            var files = Directory.GetFiles(Path.Combine(peer.Profile, "Config"), "Mod_*GeologicalLandforms*.xml")
                .ToDictionary(f => Path.GetFileName(f), File.ReadAllBytes);
            if (files.Count != start.Count || files.Any(f => !start.TryGetValue(f.Key, out var own)
                    || !own.SequenceEqual(f.Value)))
            {
                throw new CaseFailure($"The {peer.Role}'s Geological Landforms settings file changed", evidence);
            }
        }
    }

    // Makes a map next to the home tile, and waits until both games have it: one asked about a map it does not have fails.
    private async Task<JsonObject> NewMapAsync(string name)
    {
        var created = (JsonObject)(await host.RequestAsync("new map", "map_created", new JsonObject { ["name"] = name }, ct,
            timeoutSeconds: 300)).DeepClone();
        await WaitInspect(i => i["maps"]?.AsArray().Any(m => (string?)m!["name"] == name) == true, timeoutSeconds: 120);
        return created;
    }

    // A new map next to the home tile, made on both peers, and the landforms and terrain of its tile and of the earlier
    // maps named, on both.
    private async Task<JsonNode> NewMapLandformAsync(string name, params string[] earlier)
    {
        await host.InvokeAsync("pause", ct);
        var created = await NewMapAsync(name);
        var maps = new[] { name }.Concat(earlier).ToArray();
        var state = new JsonObject { ["map_tiles"] = new JsonArray(maps.Select(m => (JsonNode?)m).ToArray()) };
        var pair = await WaitState(state, timeoutSeconds: 120);
        if (maps.All(m => string.IsNullOrEmpty((string?)pair[0]["map_tiles"]?[m]?["landforms"])))
        {
            throw new CaseFailure("No map compared has a landform on the host, so landform settings cannot show: "
                + pair[0]["map_tiles"]?.ToJsonString());
        }

        return new JsonObject { ["created"] = created, ["state"] = Arr(pair) };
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
