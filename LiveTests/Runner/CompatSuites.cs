namespace LiveTests.Runner;

// One suite per mod Multiplayer Compatibility patches. Without --suite the runner runs the first.
internal static partial class Suites
{
    static partial void RegisterCasePack(List<SuiteDefinition> suites) => suites.AddRange(
    [
        // Most popular first; see LiveTests/COMPAT-COVERAGE.md.
        LoadOnlySuite.Define("hugslib", "HugsLib; compat only guards its map-init long event", "HUGS", CompatSuite.HugsLib),
        VanillaExpandedFrameworkSuite.Definition,
        // The framework's production buildings, which no compat patch of its own covers.
        VfeFactorySuite.Definition,
        PickUpAndHaulSuite.Definition,
        AllowToolSuite.Definition,
        LoadOnlySuite.Define("humanoid-alien-races", "Humanoid Alien Races; its styling-station patch needs a race mod", "HAR",
            new("erdelf.humanoidalienraces", "Humanoid Alien Races", "https://github.com/erdelf/AlienRaces")),
        VanillaFurnitureExpandedSuite.Definition,
        CommonSenseSuite.Definition,
        SmarterConstructionSuite.Definition,
        LoadOnlySuite.Define("dubs-mint-menus", "Dubs Mint Menus; compat hands it Multiplayer's sync methods", "DMM",
            new("dubwise.dubsmintmenus", "Dubs Mint Menus", "https://github.com/Dubwise56/Dubs-Mint-Menus")),
        SimpleSidearmsSuite.Definition,
        VfeFarmingSuite.Definition,
        VfeSecuritySuite.Definition,
        VfePowerSuite.Definition,
        LoadOnlySuite.Define("vanilla-events-expanded", "Vanilla Events Expanded; its synced choices are in letters and debug tools",
            "VEE", CompatSuite.VanillaExpanded("vanillaexpanded.vee", "Vanilla Events Expanded", "VanillaEventsExpanded"), CompatSuite.VanillaExpandedFramework),
        LoadOnlySuite.Define("vanilla-fishing-expanded", "Vanilla Fishing Expanded; its fish size menu needs a fishing zone",
            "VCEF", CompatSuite.VanillaExpanded("vanillaexpanded.vcef", "Vanilla Fishing Expanded", "VanillaFishingExpanded"), CompatSuite.VanillaExpandedFramework),
        VehicleFrameworkSuite.Definition,
        VanillaHairExpandedSuite.Definition,
        DubsBadHygieneSuite.Definition,
        VanillaVehiclesExpandedSuite.Definition,
        VanillaTraitsExpandedSuite.Definition,
        VanillaTraitsExpandedColoniesSuite.Definition,
        DubsMintMinimapSuite.Definition,
        VanillaBrewingExpandedSuite.Definition,
        RpgStyleInventorySuite.Definition,
        CommonSenseRpgInventorySuite.Definition,
        VanillaSocialInteractionsSuite.Definition,
        QualityBuilderSuite.Definition,
        VfeSettlersSuite.Definition,
        VfePiratesSuite.Definition,
        VpeMorePlantsSuite.Definition,
        VaeEndangeredSuite.Definition,
        RunAndGunSuite.Definition,
        DeepStorageSuite.Definition,
        Insectoids2Suite.Definition,
        TheGeneratorSuite.Definition,
        VpeMushroomsSuite.Definition,
        LoadOnlySuite.Define("designator-shapes", "Designator Shapes; its undo history is per player", "DS",
            new("merthsoft.designatorshapes", "Designator Shapes", "https://github.com/merthsoft/designator-shapes")),
        // Mods of the player's default list that compat patches, with cases from the December 2026 code audit.
        MiscTrainingSuite.Definition,
        UseBedrollsSuite.Definition,
        SmartMedicineSuite.Definition,
        NiceHealthTabSuite.Definition,
        BuildFromInventorySuite.Definition,
        SpoilingFirstSuite.Definition,
        ReplaceStuffSuite.Definition,
        DefensivePositionsSuite.Definition,
        OneSpotPerMapSuite.Definition,
        FindLibRefreshSuite.Definition,
        // No compat patch covers it yet (RIMW-261).
        RoadsOfTheRimSuite.Definition,
        // Its previews during play; no compat patch covers the mod yet (RIMW-262).
        MapPreviewSuite.Definition,
        WarmJoinSuite.Definition,
        // Simulation settings, synced at the join and changed mid-game.
        ModSettingsSuite.Definition,
        // The same settings with two colonies, each with its own pawns and player (RIMW-121).
        TwoColoniesSuite.Definition,
        // Search and Rescue's triage, and a mid-game join while it runs (RIMW-139).
        SearchAndRescueSuite.Definition,
        // Maps made during the game (RIMW-29). Its settings are in the mod-settings suite.
        GeologicalLandformsSuite.Definition,
        // What follows a trade or a gift: four mods of the default list (RIMW-32).
        TradeSuite.Definition,
        // A player's whole mod list rather than one mod.
        DefaultModsSuite.Definition,
    ]);
}
