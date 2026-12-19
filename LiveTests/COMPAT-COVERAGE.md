# Multiplayer Compatibility coverage

Which mods Multiplayer Compatibility patches, how popular they are, and which have a live-test suite. Suites are
listed by `multiplayer-compat-livetests --help` and run with `--suite <name>`; see [README.md](README.md#running-it).

## How the ranking was made

On 2026-12-05, from `codex/rimworld-1.7-integration` of Multiplayer Compatibility:

- Every patch file's `[MpCompatFor]` package IDs and its Steam Workshop links: 217 patch files, 245 package IDs,
  204 Workshop items that still exist.
- Current subscribers from Steam's public `GetPublishedFileDetails`. These count everyone subscribed, on any game
  version, not active 1.7 players.
- The Workshop item's `1.7` tag, and a source repository from the Workshop description or the Vanilla Expanded
  GitHub organization. A mod on GitHub can be tested from a clone; a Workshop-only mod needs the tester to be
  subscribed.

| Share of all subscriptions | Items | Subscriptions |
|---|---|---|
| Top 10 | 10 | 26% |
| Top 30 | 30 | 52% |
| Top 50 | 50 | 66% |
| Tagged 1.7 | 120 | 70% |
| Tagged 1.7, source on GitHub | 89 | 62.5% |
| Not tagged 1.7 | 84 | 30% |

The most popular mods without a 1.7 tag are HugsLib, Pick Up And Haul, Allow Tool, Simple Sidearms, Adaptive
Storage Framework, Hospitality, QualityBuilder, RunAndGun and Blueprints. HugsLib and Allow Tool have unmerged
1.7 ports by anatolix (UnlimitedHugs/RimworldHugsLib#118, UnlimitedHugs/RimworldAllowTool#66, with built
assemblies), which their suites run against through `--mod`. QualityBuilder's original is not updated, but pkp24's
continuation ([Workshop 3512466087](https://steamcommunity.com/sharedfiles/filedetails/?id=3512466087),
[GitHub](https://github.com/pkp24/QualityBuilder)) keeps its package ID and ships a 1.7 build, which its suite runs
against. Simple Sidearms' Workshop build lists 1.6 at most, but loads and plays on 1.7, so its suite takes it as
installed (`AnyGameVersion`). The others wait for 1.7 releases; their unofficial continuations use other package
IDs, which compat does not patch.

Vanilla Furniture Expanded and Vanilla Hair Expanded are tagged 1.7 on the Workshop, but their GitHub `About.xml` still
lists 1.6 only; their load folders run the 1.6 assemblies on 1.7, and their suites use those through `--mod`.

## Top 60

DLC is what the mod itself requires; a tester without it cannot run that suite. "(load)" suites check that compat
initializes for the mod and patches it without errors, because the patch has nothing a test can press here yet:
Vanilla Fishing Expanded's menu needs a fishing zone on water, and Vanilla Events Expanded's synced choices are in
event letters and debug tools. The vanilla-furniture-expanded and vanilla-hair-expanded suites change a field while
its gizmo or window draws, so they need both game windows visible, as do vfe-pirates, vfe-factory and
vqe-the-generator.

Beyond the top 60, vfe-insectoids-2 (#68) switches a hive's insect from the client, and vqe-the-generator (#87) moves
a genetron's maintenance slider in its tuning window. vfe-factory covers Vanilla Expanded Framework's production
overclock window through VFE Factory's smelter, on the factory floor it needs. Each of these and vfe-pirates fails
with its compat sync removed, with the client changed and the host not. The framework's ability autocast toggle and
hire dialog have no case yet: no mod found uses the first, and the second needs a hireable faction and a comms console.

Some compat code runs only when two mods are loaded together: common-sense-rpg-inventory covers Common Sense's unload
options in RPG Style Inventory's gear tab. default-mods loads one player's whole list of 65 mods, in its load order,
on a host and a client: compat must initialize for each mod it patches and the colony must run an in-game hour, with no
error in either log. It takes the player's Workshop copies, including those whose About.xml does not list 1.7.

search-and-rescue tests Search and Rescue (Workshop 3796056278, 0.1.0-alpha.28, 1.6 and 1.7), which compat does not
patch, for what it promises: a doctor tends the patient who dies soonest, not the nearest. A map component scores every
responder and patient pair, an urgency that grows as the blood-loss deadline nears against the route, and matches them;
its work givers hand out vanilla `TendPatient` jobs. Its README says it takes only patients marked with Orders, Search
and rescue, but that holds only in its `MarkedOnly` mode: in `EmergencyAuto`, the default, it admits unmarked colonists
who need stabilizing. Each case lays a patient in a sleeping spot 3 cells from a doctor, who does Doctor and the mod's
Field Rescue work, and another 15 cells away who dies sooner: in one layout a near bruise and a far colonist dying of
flu, neither urgent for vanilla; in the other two bleeding colonists, both urgent, the far one bleeding out sooner. Each
case sets `MedicalCoordinationMode` identically on both peers, as it is each player's own setting, lays out while
paused, makes the doctor not free from the client, lets a quarter in-game hour pass with no one tending, then frees the
doctor from the client, and compares the doctor's job on both peers. SAR00, the control, admits only marked patients and
marks none: the doctor's Doctor and Field Rescue work is off for the settle and an allowed area keeps it by the near
patient, then both are lifted, and the near patient must come first in both layouts. In SAR03 and SAR04, in the default
mode with no mark, the doctor is drafted for the settle and then undrafted, as after a fight, and the far patient must
come first. In all three, a doctor standing no nearer the near patient after the settle fails as a layout problem. SAR05
joins the client mid-game, once before the mod has seen new patients and once while the doctor is on the mod's tend job;
the mod saves neither its schedule clock nor its assignments, and both peers must give the doctor the same jobs
afterwards. Cases that free the doctor by turning its work on in the default mode are left out: the mod takes a newly
free doctor only at its next periodic rebuild, so their pick is a race with the doctor's idle wander, which the mod lost
in 4 of 26 samples (RIMW-139, the rebuild-interval report). Each case also records the mod's scheduler dump, its
schedule clock when the doctor is freed and its urgency for both patients, and runs on to the end of the doctor's first
tend. Against 15cc583, built against the game's assemblies, on 2026-12-19 (runs 20261219-002429 and 20261219-003215):
all four pass in both runs. SAR00 takes the near patient in both layouts, SAR03 and SAR04 the far one on the undraft
tick, and in SAR05 both peers give the doctor the same jobs in both parts. The peers agree throughout. So the mod works
in multiplayer and its triage is usually right; its gap is an idle doctor's first tend, as above.

search-and-rescue-race, search-and-rescue-m1 and search-and-rescue-m2 are not checks of compat but a record of
RIMW-139's before/after comparison of Search and Rescue's rebuild timing, kept so it can be repeated. They are listed
only when the environment variable `LIVETESTS_SAR_MEASURE` is 1, so `all` and the default list leave them out, and each
runs its own games to stay under vanilla's log limit. Each starts with SARbuild, which records the sha256 of the Search
and Rescue dll each peer loaded. The race suite turns the doctor's work on after the settle in the five cases left out
above (SAR01, SAR02, SAR01m and SAR02m marked from Orders, SAR01a in `AllTending`); M1 has a busy doctor building a bed
when three bleeding patients appear, and records the mod's decisions and schedule clock at each job change; M2 repeats
the toggle race at seven settles. On the unmodified mod (15cc583) the race cases flip from run to run: the doctor took
the near patient first in 4 of 26 idle samples (20261218-120953, -122032, -123450 and -141228), and M1 got the mod's
order for 7 of 8 first tends (20261218-140120, -142339, -152102). On the patched build,
RimWorld-mods-patches/SearchAndRescue#1, all 20 samples went the mod's way: the race cases 10 of 10 (20261218-144409,
-151423), M2 7 of 7 (20261218-150052) and M1 3 of 3 (20261218-145334). The recovered code was run again on the patched
build (4fb14c3, dll d8ba3813…) on 2026-12-19: the race suite 8 of 8 and M1 6 of 6 in 20261219-005149, whose M2 suite
stopped at its join (RIMW-138), and M2 10 of 10 in 20261219-010558.

| # | Mod | Subscribers | 1.7 | DLC | Source | Compat patch | Suite |
|---|---|---|---|---|---|---|---|
| 1 | HugsLib | 2,504,985 | port | | [1.7 port, PR #118](https://github.com/UnlimitedHugs/RimworldHugsLib/pull/118) | `HugsLib.cs` | hugslib (load) |
| 2 | Vanilla Expanded Framework | 2,059,883 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaExpandedFramework) | `VanillaExpandedFramework.cs` | vanilla-expanded-framework |
| 3 | Pick Up And Haul | 1,778,050 | no |  | [GitHub](https://github.com/Mehni/PickUpAndHaul) | `PickupAndHaul.cs` | waiting: no 1.7 tag |
| 4 | Allow Tool | 1,386,479 | port | | [1.7 port, PR #66](https://github.com/UnlimitedHugs/RimworldAllowTool/pull/66) | `AllowTool.cs` | allow-tool |
| 5 | Humanoid Alien Races | 1,132,232 | yes |  | [GitHub](https://github.com/erdelf/AlienRaces) | `AlienRace.cs` | humanoid-alien-races (load) |
| 6 | Vanilla Furniture Expanded | 1,120,493 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded) | `VanillaFurnitureExpanded.cs` || vanilla-furniture-expanded |
| 7 | Common Sense | 1,095,128 | yes |  | [GitHub](https://github.com/catgirlfighter/RimWorld_CommonSense) | `CommonSense.cs` | common-sense, common-sense-rpg-inventory |
| 8 | Smarter Construction | 1,026,930 | yes |  | [GitHub](https://github.com/dhultgren/rimworld-smarter-construction) | `SmarterConstruction.cs` | smarter-construction |
| 9 | Dubs Mint Menus | 1,022,941 | yes |  | [GitHub](https://github.com/Dubwise56/Dubs-Mint-Menus) | `DubsMintMenu.cs` | dubs-mint-menus (load) |
| 10 | Simple sidearms | 970,601 | no, runs |  | [GitHub](https://github.com/PeteTimesSix/SimpleSidearms) | `SimpleSidearms.cs` | simple-sidearms |
| 11 | Adaptive Storage Framework | 942,149 | no |  | [GitHub](https://github.com/bbradson/Adaptive-Storage-Framework) | `AdaptiveStorageFramework.cs` | waiting: no 1.7 tag |
| 12 | Vanilla Furniture Expanded - Farming | 917,821 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Farming) | `VanillaFurnitureExpandedFarming.cs` |  |
| 13 | Vanilla Furniture Expanded - Security | 905,573 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Security) | `VanillaFurnitureExpandedSecurity.cs` || vfe-security |
| 14 | Vanilla Furniture Expanded - Power | 898,576 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Power) | `VanillaFurnitureExpandedPower.cs` |  |
| 15 | Vanilla Events Expanded | 837,252 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaEventsExpanded) | `VanillaEventsExpanded.cs` || vanilla-events-expanded (load) |
| 16 | Vanilla Fishing Expanded | 814,250 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFishingExpanded) | `VanillaFishingExpanded.cs` || vanilla-fishing-expanded (load) |
| 17 | Vehicle Framework | 799,264 | yes |  | [GitHub](https://github.com/SmashPhil/Vehicle-Framework) | `VehicleFramework.cs` |  |
| 18 | Hospitality | 765,303 | no |  | Workshop only | `Hospitality.cs` | waiting: no 1.7 tag |
| 19 | Vanilla Hair Expanded | 711,924 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaHairExpanded) | `VanillaHairExpanded.cs` || vanilla-hair-expanded |
| 20 | Dubs Bad Hygiene | 664,879 | yes |  | [GitHub](https://github.com/Dubwise56/Dubs-Bad-Hygiene) | `BadHygiene.cs` | dubs-bad-hygiene |
| 21 | Vanilla Traits Expanded | 659,774 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaTraitsExpanded) | `VanillaTraitsExpanded.cs` |  |
| 22 | Dubs Mint Minimap | 656,410 | yes |  | [GitHub](https://github.com/Dubwise56/Dubs-Mint-Minimap) | `DubsMintMinimap.cs` |  |
| 23 | Vanilla Vehicles Expanded | 620,647 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaVehiclesExpanded) | `VanillaVehiclesExpanded.cs` |  |
| 24 | Vanilla Outposts Expanded | 608,729 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaOutpostsExpanded) | `VanillaOutpostsExpanded.cs` |  |
| 25 | Vanilla Ideology Expanded - Memes and Structures | 605,755 | yes |  | Workshop only | `VanillaIdeologyMemes.cs` |  |
| 26 | Vanilla Brewing Expanded | 603,143 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaBrewingExpanded) | `VanillaBrewingExpanded.cs` |  |
| 27 | Vanilla Psycasts Expanded | 602,093 | yes | Royalty | [GitHub](https://github.com/Vanilla-Expanded/VanillaPsycastsExpanded) | `VanillaPsycastsExpanded.cs` |  |
| 28 | Vanilla Social Interactions Expanded | 584,018 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaSocialInteractionsExpanded) | `VanillaSocialInteractions.cs` |  |
| 29 | RPG Style Inventory Revamped | 579,725 | yes |  | [GitHub](https://github.com/catgirlfighter/-1.0-RPG-Style-Inventory-V3.0-) | `RPGStyleInventory.cs` | rpg-style-inventory, common-sense-rpg-inventory |
| 30 | QualityBuilder | 526,088 | continuation |  | [GitHub (continuation)](https://github.com/pkp24/QualityBuilder) | `QualityBuilder.cs` | quality-builder |
| 31 | Vanilla Factions Expanded - Settlers | 504,054 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Settlers) | `VanillaFactionsSettlers.cs` |  |
| 32 | Vanilla Factions Expanded - Pirates | 482,819 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Pirates) | `VanillaFactionsPirates.cs` |  |
| 33 | Vanilla Plants Expanded - More Plants | 466,944 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaPlantsExpanded-MorePlants) | `VanillaPlantsMorePlants.cs` || vfe-pirates |
| 34 | Misc. Training | 465,989 | yes |  | Workshop only | `MiscTraining.cs` |  |
| 35 | Vanilla Animals Expanded — Endangered | 458,087 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaAnimalsExpanded-Endangered) | `VanillaAnimalsEndangered.cs` |  |
| 36 | RunAndGun | 456,028 | no |  | [GitHub](https://github.com/rheirman/RunAndGun) | `RunandGun.cs` | waiting: no 1.7 tag |
| 37 | Blueprints | 455,637 | no |  | [GitHub](https://github.com/fluffy-mods/Blueprints) | `Blueprints.cs` | waiting: no 1.7 tag |
| 38 | Alpha Animals | 430,164 | yes |  | [GitHub](https://github.com/juanosarg/AlphaAnimals) | `AlphaAnimals.cs` |  |
| 39 | Vanilla Factions Expanded - Empire | 414,624 | yes | Royalty | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Empire) | `VanillaFactionsEmpire.cs` |  |
| 40 | Vanilla Genetics Expanded | 412,198 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaGeneticsExpanded) | `VanillaGeneticsExpanded.cs` |  |
| 41 | LWM's Deep Storage | 403,086 | no |  | [GitHub](https://github.com/lilwhitemouse/RimWorld-LWM.DeepStorage) | `DeepStorage.cs` | waiting: no 1.7 tag |
| 42 | Performance Optimizer | 400,408 | no |  | [GitHub](https://github.com/Taranchuk/PerformanceOptimizer) | `PerformanceOptimizer.cs` | waiting: no 1.7 tag |
| 43 | JecsTools [Deprecated] | 399,106 | no |  | [GitHub](https://github.com/roxxploxx/RimWorldModGuide) | `JecsTools.cs` | waiting: no 1.7 tag |
| 44 | Medical Tab | 394,396 | no |  | [GitHub](https://github.com/fluffy-mods/MedicalTab) | `MedicalTab.cs` | waiting: no 1.7 tag |
| 45 | Vanilla Nutrient Paste Expanded | 381,315 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaNutrientPasteExpanded) | `VanillaNutrientPasteExpanded.cs` |  |
| 46 | Vanilla Factions Expanded - Classical | 364,378 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Classical) | `VanillaFactionsClassical.cs` |  |
| 47 | Vanilla Ideology Expanded - Dryads | 359,924 | yes | Ideology | [GitHub](https://github.com/Vanilla-Expanded/VanillaIdeologyExpanded-Dryads) | `VanillaIdeologyDryads.cs` |  |
| 48 | Vanilla Races Expanded - Sanguophage | 357,982 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Sanguophage) | `VanillaRacesSanguophage.cs` |  |
| 49 | Vanilla Races Expanded - Android | 352,596 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Android) | `VanillaRacesAndroid.cs` |  |
| 50 | Animals Logic | 352,283 | yes |  | [GitHub](https://github.com/quicksilverfox/RimworldMods) | `AnimalLogic.cs` |  |
| 51 | Vanilla Persona Weapons Expanded | 346,702 | yes | Royalty | [GitHub](https://github.com/Vanilla-Expanded/VanillaPersonaWeaponsExpanded) | `VanillaPersonaWeaponsExpanded.cs` |  |
| 52 | Misc. Robots | 341,664 | yes |  | [GitHub](https://github.com/HaploX1/RimWorld-Miscellaneous_Source) | `MiscRobots.cs` |  |
| 53 | Vanilla Factions Expanded - Mechanoids | 337,346 | no |  | Workshop only | `VanillaFactionsMechanoid.cs` | waiting: no 1.7 tag |
| 54 | Designator Shapes | 331,657 | yes |  | [GitHub](https://github.com/merthsoft/designator-shapes) | `DesignatorShapes.cs` | designator-shapes (load) |
| 55 | Vanilla Plants Expanded - Mushrooms | 331,624 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaPlantsExpanded-Mushrooms) | `VanillaPlantsMushrooms.cs` |  |
| 56 | Vanilla Factions Expanded - Medieval 2 | 328,274 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Medieval2) | `VanillaFactionsMedieval2.cs` |  |
| 57 | Vanilla Races Expanded - Hussar | 324,050 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Hussar) | `VanillaRacesHussar.cs` |  |
| 58 | Vanilla Temperature Expanded | 323,627 | yes |  | [GitHub](https://github.com/Vanilla-Expanded/VanillaTemperatureExpanded) | `VanillaTemperatureExpanded.cs` |  |
| 59 | Vanilla Races Expanded - Saurid | 322,639 | yes | Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaRacesExpanded-Saurid) | `VanillaRacesSaurid.cs` |  |
| 60 | Vanilla Psycasts Expanded - Hemosage | 318,509 | yes | Royalty, Biotech | [GitHub](https://github.com/Vanilla-Expanded/VanillaPsycastsExpanded-Hemosage) | `VanillaPsycastsExpandedHemosage.cs` |  |

## What the suites found

Against the mods' current 1.7 builds, on 2026-12-05:

| Suite | Found | Fixed in compat |
|---|---|---|
| vanilla-expanded-framework | The animal draft gizmo moved out of the `Pawn.GetGizmos` postfix, so compat threw while patching it; the toggle itself stayed synced through Multiplayer's `Drafted` setter | `b0c4aa0` |
| rpg-style-inventory | Dropping from the gear tab threw a NullReferenceException on every peer: the tab built by the sync worker has no `cachedPawn` | `8224f7d` |
| allow-tool | Compat failed to load against the 1.7 port: the newer compiler captures the finish-off closure differently. AT04 then uses the finish-off menu option; with compat's registration removed it fails, because Multiplayer's own job sync loses the melee verb | `738a5ab` |
| quality-builder | Compat failed to load against the 1.7 continuation: its quality menus' lambdas moved, the gizmo's into a closure over the selection and the designator's onto the designator itself, so the `<>c` classes compat looked for are gone. QB02, QB04 and QB06 each fail with their compat sync removed; without the designator's sync worker the quality picked for it is lost, because Multiplayer builds a new designator for each synced designation | `72bacae` |
| common-sense-rpg-inventory, default-mods | Compat failed to load for Common Sense with RPG Style Inventory active: the 1.7 build moved its patches to `CommonSense.Patches`, so the gear-tab menu patch was not found, and the wander postfix compat patched for Unity's random numbers is gone (it no longer uses them). Then the unload mark reached the other peer on a checker comp created without its "was in inventory" flag, which Common Sense uses to put carried items back. CSRPG02 and CSRPG03 each fail with their compat sync removed | `408cb30` |
| common-sense-rpg-inventory | Looking at a pawn's gear changed only the looking player's game: drawing a gear row asks Common Sense for the item's checker, which created the comp and set its "was in inventory" flag on that peer alone. In the interface compat now hands Common Sense a detached checker, and a synced change resolves it to the real comp on every peer; loading a save still creates the real one. CSRPG02 fails without it. CSRPG05–07 cover cancelling the unload of an overloaded colonist, which drops the item | `4db40fc` |
| vfe-security | Deploy and submerge moved only the presser's concealed barrier: compat's prefix did the transition itself and skipped the method body, where Multiplayer's sync is. Compat also logged an error looking for the turret attack prefix, which the 1.7 build made a postfix | `fb31a4e` |

## Adding a suite

A suite is a class in `Runner/` (see `ModSuites.cs`) registered in `CompatSuites.cs`. It names the mods
it needs, and its cases use the test mod's generic actions: spawn a building or a frame, name a colonist or its
apparel, press a button, call a mod method from the interface, use a designator, run the game, and compare
everything the named things save on both peers. Pressing on one peer and comparing both is what makes a missing
sync patch fail: without it, only the presser's game changes. A case for a DLC-only feature passes the DLC as its
last argument, so it is BLOCKED instead of failing on a game without it.
