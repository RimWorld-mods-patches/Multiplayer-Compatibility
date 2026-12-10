using System.Text.Json.Nodes;

namespace LiveTests.Runner;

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
            Mod("dogard.treatdyingfirst", "Treat Dying First", 3636672522),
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

    // The mods of the list that compat patches.
    protected override string[] CompatFor =>
    [
        "unlimitedhugs.hugslib",
        "unlimitedhugs.allowtool",
        "avilmask.commonsense",
        "haplo.miscellaneous.training",
        "mehni.pickupandhaul",
        "hatti.qualitybuilder",
        "sandy.rpgstyleinventory.avilmask.revamped",
        "petetimessix.simplesidearms",
        "dhultgren.smarterconstruction",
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
            new("DM01", "The colony runs an in-game hour on both peers", async () =>
            {
                var start = (int)(await WaitInspect())[0]["tick"]!;
                var running = await RunUntil(i => (int)i["tick"]! >= (start + RunTicks), timeoutSeconds: 180);
                var paused = await WaitInspect();
                return new JsonObject
                {
                    ["running"] = Arr(running),
                    ["paused"] = Arr(paused),
                };
            }),
        ];
    }
}