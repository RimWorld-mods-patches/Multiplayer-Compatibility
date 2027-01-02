# Multiplayer Compatibility coverage

**Snapshot of 30 December 2026** at compat commit [`e0ded0b`](https://github.com/RimOPS/Multiplayer-Compatibility/commit/e0ded0b059c9aea6abc1ce269aa46b7623e757b2).
Update this file only after running all suites for a release.
Record individual suites and fixes in the Multica document "Live-test coverage: Multiplayer-Compatibility".

Of the 60 most subscribed Workshop items on 2026-12-20, **28** have a dedicated suite.
Twenty-two exercise gameplay and six check loading only. The other 32 have suite tickets in the backlog.
The 28 account for 64.8% of subscriptions within the top 60. A registered suite can still have failing or blocked cases.

Use `multiplayer-compat-livetests --help` to list suites and `--suite <name>` to run one.
See [Running it](README.md#running-it) for setup.

## The last run of all suites

30 December 2026, every suite once, all with the same build. Nothing that was played failed.

| | |
|---|---|
| Suites | 47, of which 46 ran |
| Checks | 360 passed, 0 failed, 3 blocked. 92 of these 363 are the two that every suite begins with: both games join, and compat has loaded its patches |
| Compat | `e0ded0b`, from pull request #88 |
| Multiplayer | `integration`, `980fc06` |
| Test harness | `58839f8` |
| Game | RimWorld 1.7.5041, no DLC, macOS 27.2.1 on Apple silicon |

- **`dubs-mint-minimap` didn't start:** two functions of the test mod had the same name. With the fix (`6b2fbe0`, also in
  #88) it passed twice, 8 of 8.
- **Blocked:** QB11 in `quality-builder`, because the master builder sent no novice away from a bed frame. SET10a and SET10b
  in `mod-settings`, because Common Sense's "separate meals" changes nothing that they could compare.
- **What it doesn't say:** each suite ran once, on one computer, and not on Windows. A pass doesn't show that a case would
  notice a broken patch.

## How the ranking was made

At [integration commit 3f77c3e](https://github.com/RimOPS/Multiplayer-Compatibility/tree/3f77c3e219c7bf522e870a4e7646c113ac301ba9),
224 C# files in `Source/` and `Source_Referenced/` declare 250 distinct package IDs with `[MpCompatFor]`
(counted case-insensitively). Those files link to 231 distinct Steam Workshop IDs. Steam's
`GetPublishedFileDetails` returned details for 224 of them on 2026-12-20.

Each returned item ranks once by subscriptions across all game versions. Forks with separate Workshop IDs
count separately. The percentages below use all 58,139,670 subscriptions as the denominator. One player
can subscribe to many items. The GitHub subset counts items with a repository link in the Workshop description
or patch file. A link alone does not guarantee a usable build.

| Group | Items | Share of subscriptions |
|---|---:|---:|
| Top 10 | 10 | 24.2% |
| Top 30 | 30 | 49.0% |
| Top 50 | 50 | 63.6% |
| Top 60 | 60 | 69.4% |
| Tagged 1.7 | 133 | 70.7% |
| Tagged 1.7 with a GitHub link | 108 | 65.6% |
| Without a 1.7 tag | 91 | 29.3% |

## Top 60

Mod names link to the ranked Workshop items. **1.7** is the Workshop tag on that item. **DLC** lists
required expansions. **Suite** lists registered names from [the runner](Runner/CompatSuites.cs).
A dash in **Suite** means no dedicated suite. **Work** lists Multica tickets and selected compatibility fixes by commit.
A suite ticket beside a dash means the suite is planned. Load-only suites check the join and patch initialization.

| # | Mod | Subscribers | 1.7 | DLC | Source | Compat patch | Suite | Work |
|---:|---|---:|---|---|---|---|---|---|
| 1 | [HugsLib](https://steamcommunity.com/sharedfiles/filedetails/?id=818773962) | 2,487,111 | no |  | [1.7 port, PR #118](https://github.com/UnlimitedHugs/RimworldHugsLib/pull/118) | `HugsLib.cs` | hugslib (load) | — |
| 2 | [Vanilla Expanded Framework](https://steamcommunity.com/sharedfiles/filedetails/?id=2023507013) | 2,068,184 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaExpandedFramework) | `VanillaExpandedFramework.cs`, `VanillaExpandedFrameworkReferenced.cs` | vanilla-expanded-framework, vfe-factory | `2a9b2f0`, `b0c4aa0` |
| 3 | [Pick Up And Haul](https://steamcommunity.com/sharedfiles/filedetails/?id=1279012058) | 1,760,159 | no |  | [GitHub](https://github.com/Mehni/PickUpAndHaul) | `PickupAndHaul.cs` | pick-up-and-haul | Suite RIMW-150 |
| 4 | [Allow Tool](https://steamcommunity.com/sharedfiles/filedetails/?id=761421485) | 1,377,061 | no |  | [1.7 port, PR #66](https://github.com/UnlimitedHugs/RimworldAllowTool/pull/66) | `AllowTool.cs` | allow-tool | Suite RIMW-33, `738a5ab` |
| 5 | [Humanoid Alien Races](https://steamcommunity.com/sharedfiles/filedetails/?id=839005762) | 1,135,408 | yes |  | [GitHub](https://github.com/erdelf/AlienRaces) | `AlienRace.cs` | humanoid-alien-races (load) | — |
| 6 | [Vanilla Furniture Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=1718190143) | 1,124,054 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded) | `VanillaFurnitureExpanded.cs` | vanilla-furniture-expanded | — |
| 7 | [Common Sense](https://steamcommunity.com/sharedfiles/filedetails/?id=1561769193) | 1,100,923 | yes |  | [GitHub](https://github.com/catgirlfighter/RimWorld_CommonSense) | `CommonSense.cs` | common-sense, common-sense-rpg-inventory | Extend RIMW-35, `408cb30`, `4db40fc` |
| 8 | [Smarter Construction](https://steamcommunity.com/sharedfiles/filedetails/?id=2202185773) | 1,035,819 | yes |  | [GitHub](https://github.com/dhultgren/rimworld-smarter-construction) | `SmarterConstruction.cs` | smarter-construction | `ebee5cc` |
| 9 | [Dubs Mint Menus](https://steamcommunity.com/sharedfiles/filedetails/?id=1446523594) | 1,029,521 | yes |  | [GitHub](https://github.com/Dubwise56/Dubs-Mint-Menus) | `DubsMintMenu.cs` | dubs-mint-menus (load) | — |
| 10 | [Simple sidearms](https://steamcommunity.com/sharedfiles/filedetails/?id=927155256) | 961,929 | no |  | [GitHub](https://github.com/PeteTimesSix/SimpleSidearms) | `SimpleSidearms.cs` | simple-sidearms | Extend RIMW-34 |
| 11 | [Adaptive Storage Framework](https://steamcommunity.com/sharedfiles/filedetails/?id=3033901359) | 949,618 | no |  | [GitHub](https://github.com/bbradson/Adaptive-Storage-Framework) | `AdaptiveStorageFramework.cs` | — | Suite RIMW-151 |
| 12 | [Vanilla Furniture Expanded - Farming](https://steamcommunity.com/sharedfiles/filedetails/?id=1957158779) | 920,508 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Farming) | `VanillaFurnitureExpandedFarming.cs` | vfe-farming | Suite RIMW-152 |
| 13 | [Vanilla Furniture Expanded - Security](https://steamcommunity.com/sharedfiles/filedetails/?id=1845154007) | 911,281 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Security) | `VanillaFurnitureExpandedSecurity.cs` | vfe-security | `fb31a4e` |
| 14 | [Vanilla Furniture Expanded - Power](https://steamcommunity.com/sharedfiles/filedetails/?id=2062943477) | 902,819 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Power) | `VanillaFurnitureExpandedPower.cs` | vfe-power | Suite RIMW-153 |
| 15 | [Vanilla Events Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=1938420742) | 840,435 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaEventsExpanded) | `VanillaEventsExpanded.cs` | vanilla-events-expanded (load) | — |
| 16 | [Vanilla Fishing Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=1914064942) | 818,123 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFishingExpanded) | `VanillaFishingExpanded.cs` | vanilla-fishing-expanded (load) | `2a9b2f0` |
| 17 | [Vehicle Framework](https://steamcommunity.com/sharedfiles/filedetails/?id=3014915404) | 807,821 | yes |  | [GitHub](https://github.com/SmashPhil/Vehicle-Framework) | `VehicleFramework.cs` | vehicle-framework | Suite RIMW-154 |
| 18 | [Hospitality](https://steamcommunity.com/sharedfiles/filedetails/?id=753498552) | 756,987 | no |  | [GitHub](https://github.com/OrionFive/Hospitality) | `Hospitality.cs` | — | Suite RIMW-155 |
| 19 | [Vanilla Hair Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=1888705256) | 715,669 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaHairExpanded) | `VanillaHairExpanded.cs` | vanilla-hair-expanded | — |
| 20 | [Dubs Bad Hygiene](https://steamcommunity.com/sharedfiles/filedetails/?id=836308268) | 670,428 | yes |  | [GitHub](https://github.com/Dubwise56/Dubs-Bad-Hygiene) | `BadHygiene.cs` | dubs-bad-hygiene | — |
| 21 | [Vanilla Traits Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=2296404655) | 661,939 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaTraitsExpanded) | `VanillaTraitsExpanded.cs` | vanilla-traits-expanded, vanilla-traits-expanded-colonies | Suite RIMW-156 |
| 22 | [Dubs Mint Minimap](https://steamcommunity.com/sharedfiles/filedetails/?id=1662119905) | 658,037 | yes |  | [GitHub](https://github.com/Dubwise56/Dubs-Mint-Minimap) | `DubsMintMinimap.cs` | dubs-mint-minimap | Suite RIMW-157 |
| 23 | [Vanilla Vehicles Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=3014906877) | 627,541 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaVehiclesExpanded) | `VanillaVehiclesExpanded.cs` | vanilla-vehicles-expanded | Suite RIMW-158 |
| 24 | [Vanilla Outposts Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=2688941031) | 611,696 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaOutpostsExpanded) | `VanillaOutpostsExpanded.cs` | — | Suite RIMW-159 |
| 25 | [Vanilla Ideology Expanded - Memes and Structures](https://steamcommunity.com/sharedfiles/filedetails/?id=2636329500) | 608,026 | yes | Ideology | [GitHub](https://github.com/Vanilla-Expanded/VanillaIdeologyExpanded-Memes) | `VanillaIdeologyMemes.cs` | — | Suite RIMW-160 |
| 26 | [Vanilla Brewing Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=2186560858) | 606,196 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaBrewingExpanded) | `VanillaBrewingExpanded.cs` | — | Suite RIMW-161 |
| 27 | [Vanilla Psycasts Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=2842502659) | 605,584 | yes | Royalty | [GitHub](https://github.com/Vanilla-Expanded/VanillaPsycastsExpanded) | `VanillaPsycastsExpanded.cs` | — | Suite RIMW-162 |
| 28 | [Vanilla Social Interactions Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=2439736083) | 583,921 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaSocialInteractionsExpanded) | `VanillaSocialInteractions.cs` | vanilla-social-interactions-expanded | Suite RIMW-163 |
| 29 | [RPG Style Inventory Revamped](https://steamcommunity.com/sharedfiles/filedetails/?id=2478833213) | 581,253 | yes |  | [GitHub](https://github.com/catgirlfighter/-1.0-RPG-Style-Inventory-V3.0-) | `RPGStyleInventory.cs` | rpg-style-inventory, common-sense-rpg-inventory | Extend RIMW-36, `8224f7d` |
| 30 | [Replace Stuff - Continued](https://steamcommunity.com/sharedfiles/filedetails/?id=3526354009) | 557,630 | yes |  | [GitHub](https://github.com/MemeGoddess/RimWorld-ReplaceStuff) | `ReplaceStuff.cs` | replace-stuff | Suite RIMW-18, fixed RIMW-94 through RIMW-98 |
| 31 | [QualityBuilder](https://steamcommunity.com/sharedfiles/filedetails/?id=754637870) | 521,966 | no |  | [GitHub (continuation)](https://github.com/pkp24/QualityBuilder) | `QualityBuilder.cs` | quality-builder | Suite RIMW-22, `72bacae`, open RIMW-91 and RIMW-72 |
| 32 | [Vanilla Factions Expanded - Settlers](https://steamcommunity.com/sharedfiles/filedetails/?id=2052918119) | 506,796 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Settlers) | `VanillaFactionsSettlers.cs` | — | Suite RIMW-164 |
| 33 | [Vanilla Factions Expanded - Pirates](https://steamcommunity.com/sharedfiles/filedetails/?id=2723801948) | 488,112 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Pirates) | `VanillaFactionsPirates.cs` | vfe-pirates | — |
| 34 | [Vanilla Plants Expanded - More Plants](https://steamcommunity.com/sharedfiles/filedetails/?id=2748889667) | 470,527 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaPlantsExpanded-MorePlants) | `VanillaPlantsMorePlants.cs` | — | Suite RIMW-165 |
| 35 | [Misc. Training](https://steamcommunity.com/sharedfiles/filedetails/?id=717575199) | 465,964 | yes |  | Workshop | `MiscTraining.cs` | misc-training | Suite RIMW-19, fixed RIMW-41 |
| 36 | [Vanilla Animals Expanded — Endangered](https://steamcommunity.com/sharedfiles/filedetails/?id=2366589898) | 461,045 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaAnimalsExpanded-Endangered) | `VanillaAnimalsEndangered.cs` | — | Suite RIMW-166 |
| 37 | [Blueprints](https://steamcommunity.com/sharedfiles/filedetails/?id=708455313) | 452,182 | no |  | [GitHub](https://github.com/fluffy-mods/Blueprints) | `Blueprints.cs` | — | Suite RIMW-167 |
| 38 | [RunAndGun](https://steamcommunity.com/sharedfiles/filedetails/?id=1204108550) | 451,726 | no |  | [GitHub](https://github.com/rheirman/RunAndGun) | `RunandGun.cs` | — | Suite RIMW-168 |
| 39 | [Alpha Animals](https://steamcommunity.com/sharedfiles/filedetails/?id=1541721856) | 433,182 | yes |  | [GitHub](https://github.com/juanosarg/AlphaAnimals) | `AlphaAnimals.cs` | — | Suite RIMW-169 |
| 40 | [Vanilla Factions Expanded - Empire](https://steamcommunity.com/sharedfiles/filedetails/?id=2938820380) | 418,599 | yes | Royalty | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Empire) | `VanillaFactionsEmpire.cs` | — | Suite RIMW-170 |
| 41 | [Vanilla Genetics Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=2801160906) | 414,438 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaGeneticsExpanded) | `VanillaGeneticsExpanded.cs` | — | Suite RIMW-171 |
| 42 | [LWM's Deep Storage](https://steamcommunity.com/sharedfiles/filedetails/?id=1617282896) | 399,291 | no |  | [GitHub](https://github.com/lilwhitemouse/RimWorld-LWM.DeepStorage) | `DeepStorage.cs` | — | Suite RIMW-172 |
| 43 | [Performance Optimizer](https://steamcommunity.com/sharedfiles/filedetails/?id=2664723367) | 396,457 | no |  | [GitHub](https://github.com/Taranchuk/PerformanceOptimizer) | `PerformanceOptimizer.cs` | — | Suite RIMW-173, `2a9b2f0` |
| 44 | [JecsTools \[Deprecated\]](https://steamcommunity.com/sharedfiles/filedetails/?id=932008009) | 395,530 | no |  | [GitHub](https://github.com/jecrell/JecsTools) | `JecsTools.cs` | — | Suite RIMW-174 |
| 45 | [Medical Tab](https://steamcommunity.com/sharedfiles/filedetails/?id=715565817) | 392,297 | no |  | [GitHub](https://github.com/fluffy-mods/MedicalTab) | `MedicalTab.cs` | — | Suite RIMW-175 |
| 46 | [Vanilla Nutrient Paste Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=2920385763) | 384,635 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaNutrientPasteExpanded) | `VanillaNutrientPasteExpanded.cs` | — | Suite RIMW-176 |
| 47 | [Vanilla Factions Expanded - Classical](https://steamcommunity.com/sharedfiles/filedetails/?id=2787850474) | 367,155 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Classical) | `VanillaFactionsClassical.cs` | — | Suite RIMW-177 |
| 48 | [Vanilla Ideology Expanded - Dryads](https://steamcommunity.com/sharedfiles/filedetails/?id=2720631512) | 362,629 | yes | Ideology | [GitHub](https://github.com/Vanilla-Expanded/VanillaIdeologyExpanded-Dryads) | `VanillaIdeologyDryads.cs` | — | Suite RIMW-178 |
| 49 | [Vanilla Races Expanded - Sanguophage](https://steamcommunity.com/sharedfiles/filedetails/?id=2963116383) | 361,918 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Sanguophage) | `VanillaRacesSanguophage.cs` | — | Suite RIMW-179 |
| 50 | [Vanilla Races Expanded - Android](https://steamcommunity.com/sharedfiles/filedetails/?id=2975771801) | 356,372 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Android) | `VanillaRacesAndroid.cs` | — | Suite RIMW-180 |
| 51 | [Animals Logic](https://steamcommunity.com/sharedfiles/filedetails/?id=1098354593) | 351,261 | yes |  | [GitHub](https://github.com/quicksilverfox/RimworldMods) | `AnimalLogic.cs` | — | Suite RIMW-181 |
| 52 | [Vanilla Persona Weapons Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=2826922787) | 350,564 | yes | Royalty | [GitHub](https://github.com/Vanilla-Expanded/VanillaPersonaWeaponsExpanded) | `VanillaPersonaWeaponsExpanded.cs` | — | Suite RIMW-182 |
| 53 | [Misc. Robots](https://steamcommunity.com/sharedfiles/filedetails/?id=724602224) | 340,715 | yes |  | [GitHub](https://github.com/HaploX1/RimWorld-Miscellaneous_Source) | `MiscRobots.cs` | — | Suite RIMW-183 |
| 54 | [Vanilla Plants Expanded - Mushrooms](https://steamcommunity.com/sharedfiles/filedetails/?id=3006389281) | 335,800 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaPlantsExpanded-Mushrooms) | `VanillaPlantsMushrooms.cs` | — | Suite RIMW-184 |
| 55 | [Vanilla Factions Expanded - Mechanoids](https://steamcommunity.com/sharedfiles/filedetails/?id=2329011599) | 335,152 | no |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Mechanoid) | `VanillaFactionsMechanoid.cs` | — | Suite RIMW-185 |
| 56 | [Vanilla Factions Expanded - Medieval 2](https://steamcommunity.com/sharedfiles/filedetails/?id=3444347874) | 334,344 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Medieval2) | `VanillaFactionsMedieval2.cs` | — | Suite RIMW-186 |
| 57 | [Designator Shapes](https://steamcommunity.com/sharedfiles/filedetails/?id=1235181370) | 330,941 | yes |  | [GitHub](https://github.com/merthsoft/designator-shapes) | `DesignatorShapes.cs` | designator-shapes (load) | — |
| 58 | [Vanilla Temperature Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=3202046258) | 329,035 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaTemperatureExpanded) | `VanillaTemperatureExpanded.cs` | — | Suite RIMW-187 |
| 59 | [Vanilla Races Expanded - Hussar](https://steamcommunity.com/sharedfiles/filedetails/?id=2893586390) | 328,559 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Hussar) | `VanillaRacesHussar.cs` | — | Suite RIMW-188 |
| 60 | [Vanilla Races Expanded - Saurid](https://steamcommunity.com/sharedfiles/filedetails/?id=2880990495) | 326,140 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Saurid) | `VanillaRacesSaurid.cs` | — | Suite RIMW-189 |

### What load-only suites skip

- HugsLib guards a map initialization event. Dubs Mint Menus receives sync methods during startup.
  Designator Shapes keeps undo history local to each player.
- Humanoid Alien Races needs a race mod to exercise the styling station. Vanilla Events Expanded needs
  event letters or debug actions. Vanilla Fishing Expanded needs a water zone for its fish selection menu.
  With Odyssey, compat skips the custom zone patch when the mod uses vanilla fishing (`2a9b2f0`).

### Builds and shared coverage

- The HugsLib suite uses the linked 1.7 port via `--mod`. `allow-tool` uses the installed Workshop copies of HugsLib and
  Allow Tool with `AnyGameVersion`, as `default-mods` does; `--mod` still runs it on the 1.7 ports. QualityBuilder uses
  [pkp24's continuation](https://steamcommunity.com/sharedfiles/filedetails/?id=3512466087) with the
  original package ID. Simple sidearms uses the installed Workshop copy with `AnyGameVersion`.
- Medical Tab's patch also handles [Medical Tab - Continued](https://steamcommunity.com/sharedfiles/filedetails/?id=3658588582).
  [RunAndGun - Continued](https://steamcommunity.com/sharedfiles/filedetails/?id=3562365100) has its own patch,
  `RunandGunContinued.cs`. Both continuations have a 1.7 tag. Check the package ID before attributing results.
- `default-mods` (RIMW-40) loads 63 Workshop mods, checks nine compat registrations and covers an hour of play,
  a view switch, a rejoin and configuration sync. `warm-join` (RIMW-30) runs the same list for a day with three
  rejoins. Both include Pick Up And Haul. RIMW-39 plans a colony hauling check.
- `pick-up-and-haul` (RIMW-150) targets the order of the map's list of things to haul, the unload order and the
  mod's settings. It uses the installed Workshop copy with `AnyGameVersion`. Hauling by animals and mechanoids
  has no case.
- `allow-tool` (RIMW-33) covers one right-click menu option of each kind that compat treats differently, urgent hauling,
  drafted hunting and strip mining. Strip mining leaves each player's own spacing in their copy of the world, which AT10
  notes. AT11 to AT15 (RIMW-263) cover the urgent hauling list over time, the "no storage" alert, and orders given by
  dragging or with Shift held. RimWorld 1.7 never calls `FixedUpdate`, from which the alert looks for things, so the
  alert stays silent in play, and AT12 makes that call itself. In AT14 the host holds Shift, then Ctrl.
- `vfe-farming` (RIMW-152) runs the sprinkler with the players on one map and on two, as only a player who views
  its map sees its water. The runner downloads Farming and the framework from the Workshop.
- `vfe-power` (RIMW-153) covers the violence generator's button and two of the mod's settings, a corpse's fuel and the
  solar output. The nuclear plant, whose two settings sync the same way, has no case.
- `vehicle-framework` (RIMW-154) uses the vehicles of Vanilla Vehicles Expanded, which the runner downloads with the
  mod: fuel, crew, driving, cargo, the turret, paint, roads, vehicle caravans, three of the settings, what the world costs
  vehicles on a new day, and flying, also to trade, visit, attack and land at a site, and while the players view
  different maps. The mod's release build has fishing switched off, so the fishing cases switch it on themselves.
  Garage doors are in `vanilla-vehicles-expanded`, the settings of single vehicles RIMW-253. Upgrades have no case, as no vehicle of either
  mod has any.
- `vanilla-vehicles-expanded` (RIMW-158) covers the garage doors, also during a rejoin, the flamethrower that is loaded
  from the tank, and the refuelling pump. No 1.7 vehicle has the mod's fridge or smoke launcher and none of its wrecks can
  be restored, so the test mod adds these to defs of its own choice. The handbrake setting is shared, but has no effect on
  1.7, as Vehicle Framework takes the mod's handbrake away from every vehicle; VVE05 fails when that changes. The Ideology precepts about
  driving and the rocket launcher's smoke have no case.
- `vanilla-traits-expanded` (RIMW-156) covers the traits that react to orders, enemies and the colony's animals, and
  unticking traits in the settings during a game. `vanilla-traits-expanded-colonies` has the cowards in a game with several
  colonies. The traits that act by themselves, without a player's order, have no case.
- `dubs-mint-minimap` (RIMW-157) covers the map ping, which is the only thing the mod shares, and that the window, the
  settings and the attack alerts stay each player's own. The build tested has no synced settings.
- `vanilla-social-interactions-expanded` (RIMW-163) covers what the mod remembers about pawns through a rejoin, the traits
  and inspirations it gives, two of its settings (all fourteen sync the same way), teaching, venting to a friend and
  building side by side. The mod's gatherings and memories of events have no case: the game starts them by itself in the tick.
  Both game windows must be visible for it.
- `common-sense-rpg-inventory` tests the unload controls with both mods active. In `mod-settings` (RIMW-31),
  Common Sense's SET10a and SET10b are blocked because the test meals already stay apart in vanilla.
- Both game windows must be visible for the GUI cases in `vanilla-furniture-expanded`, `vanilla-hair-expanded`,
  `vfe-pirates`, `vfe-factory` and `vqe-the-generator`. A headless run reports these and every other case that needs a
  drawn window BLOCKED. The framework's production overclock case uses a Factory
  smelter. Ability autocast and the hire dialog still lack cases.

### Outside the top 60

[Vanilla Psycasts Expanded - Hemosage](https://steamcommunity.com/sharedfiles/filedetails/?id=2990596478)
moved from #60 to #64 (321,397 subscribers). RIMW-190 tracks its Bloodfocus and Bloodmist suite for
`VanillaPsycastsExpandedHemosage.cs` with Royalty and Biotech. Replace Stuff - Continued entered at #30
with a suite already in place.

`vfe-insectoids-2` (#68) changes a hive's insect from the client. `vqe-the-generator` (#87) moves the
genetron maintenance slider. These cases and the Factory and Pirates cases have reproduced one-sided
changes when the corresponding sync was removed.

## What the suites found

### Open findings

- **QualityBuilder** — QB10 reproduced a client-only map minimum quality on new blueprints (RIMW-91).
  QB09 passed. QB11 was blocked because the builder kept the reservation and no kick occurred.
  RIMW-72 separately tracks a suspected real-time cache divergence.
- **Replace Stuff** — RIMW-105 tracks the upstream fog report. RIMW-106 watches for new uses of unsaved delayed work.
  RIMW-141 tracks a test fixture change.

### Merged fixes

The table covers fixes found through the suites. The ranking also cites earlier compatibility changes,
including the Smarter Construction cache fix (`ebee5cc`) and the Performance Optimizer autosave fix
(`2a9b2f0`). Performance Optimizer still needs a suite.

| Suite | Found | Fixed in compat |
|---|---|---|
| vanilla-expanded-framework | The animal draft gizmo moved out of the `Pawn.GetGizmos` postfix, so compat threw while patching it; the toggle itself stayed synced through Multiplayer's `Drafted` setter | `b0c4aa0` |
| rpg-style-inventory | Dropping from the gear tab threw a NullReferenceException on every peer: the tab built by the sync worker has no `cachedPawn` | `8224f7d` |
| allow-tool | Compat failed to load against the 1.7 port: the newer compiler captures the finish-off closure differently. AT04 then uses the finish-off menu option; with compat's registration removed it fails, because Multiplayer's own job sync loses the melee verb | `738a5ab` |
| allow-tool | Four bugs in the patch. The list of urgent hauling was never made again with time, so an item allowed after the hauler had looked was not hauled. The "no storage" alert read that shared list and could find none. Finish Off and Harvest Fully Grown checked Shift and Ctrl on each player's own keyboard. Haul Urgently with Shift made only the dragging player's colonists look for a job. AT11 to AT15 cover them | RIMW-263 |
| quality-builder | Compat failed to load against the 1.7 continuation: its quality menus' lambdas moved, the gizmo's into a closure over the selection and the designator's onto the designator itself, so the `<>c` classes compat looked for are gone. QB02, QB04 and QB06 each fail with their compat sync removed; without the designator's sync worker the quality picked for it is lost, because Multiplayer builds a new designator for each synced designation | `72bacae` |
| common-sense-rpg-inventory, default-mods | Compat failed to load for Common Sense with RPG Style Inventory active: the 1.7 build moved its patches to `CommonSense.Patches`, so the gear-tab menu patch was not found, and the wander postfix compat patched for Unity's random numbers is gone (it no longer uses them). Then the unload mark reached the other peer on a checker comp created without its "was in inventory" flag, which Common Sense uses to put carried items back. CSRPG02 and CSRPG03 each fail with their compat sync removed | `408cb30` |
| common-sense-rpg-inventory | Looking at a pawn's gear changed only the looking player's game: drawing a gear row asks Common Sense for the item's checker, which created the comp and set its "was in inventory" flag on that peer alone. In the interface compat now hands Common Sense a detached checker, and a synced change resolves it to the real comp on every peer; loading a save still creates the real one. CSRPG02 fails without it. CSRPG05–07 cover cancelling the unload of an overloaded colonist, which drops the item | `4db40fc` |
| vfe-security | Deploy and submerge moved only the presser's concealed barrier: compat's prefix did the transition itself and skipped the method body, where Multiplayer's sync is. Compat also logged an error looking for the turret attack prefix, which the 1.7 build made a postfix | `fb31a4e` |
| misc-training | Repair changed the shooting range and its home-area cell on one peer. Auto-rearm also changed locally. The current cases are MT01 and MT02. | RIMW-41 (`7cfcf7c`) |
| replace-stuff | The replace designator lost the chosen material. Fog checks depended on the viewed map and local toggle. Bridge cancellation read the local selection. A join could lose shelf storage settings. | RIMW-94 through RIMW-98 (`c6c74c8`) |
| roads-of-the-rim | Compat had no patch for the mod. A construction site, its planned road, stopping work and removing a site changed only the game of the player who clicked (RR01 to RR03). Asking an ally for help (RR04) was equal already, because Multiplayer syncs the choices in the comms dialog. A player who joined during such a call broke it, though: Multiplayer did not save the mod's choices. RR05 to RR11 cover the planning, the mod's settings and a day of work | RIMW-261 |

## Adding a suite

Add a suite class in `Runner/` and register it in [CompatSuites.cs](Runner/CompatSuites.cs).
Declare the required mods and DLC, then perform the action on one peer. Verify the intended effect and compare
the relevant state on both peers. Keep the case IDs stable and report missing prerequisites as BLOCKED.

If cases fail, open or update **one fix ticket per mod** with all failing case IDs, reproduction steps and
evidence from both peers. Link it from the suite ticket. When the suite or fix lands, its coverage goes into the
Multica document, not into this file.
