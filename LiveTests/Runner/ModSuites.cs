using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LiveTests.Runner;

// One suite per mod Multiplayer Compatibility patches, most popular first (COMPAT-COVERAGE.md). A suite without its
// own cases still checks that compat initializes for the mod on both peers and logs no error while patching it.

/// <summary>Common Sense: the "clean before cooking" toggle every bill workbench gets.</summary>
internal sealed class CommonSenseSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("common-sense", "Common Sense workbench cleaning toggle",
        [new("avilmask.commonsense", "Common Sense", "https://steamcommunity.com/sharedfiles/filedetails/?id=1561769193"), Compat],
        (h, c, t) => new CommonSenseSuite(h, c, t));

    protected override string Prefix => "CS";
    protected override string[] CompatFor => ["avilmask.commonsense"];

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("CS01", "Synchronized stove", () => Spawn(("stove", "FueledStove"))),
        // Saved only when off: the default is on.
        new("CS02", "Client turns cleaning off", async () =>
        {
            await PressLabel(client, "stove", "DoCleanCompToggleLabel");
            return Arr(await WaitThings(t => Value(t["stove"], "active") == "False"));
        }),
        new("CS03", "Host turns cleaning back on", async () =>
        {
            await PressLabel(host, "stove", "DoCleanCompToggleLabel");
            return Arr(await WaitThings(t => Value(t["stove"], "active") == null));
        }),
        new("CS04", "Save/reload keeps the toggle", async () =>
        {
            await PressLabel(client, "stove", "DoCleanCompToggleLabel");
            await WaitThings(t => Value(t["stove"], "active") == "False");
            return await SaveReloadKeeps(("stove", "active"));
        }),
    ];
}

/// <summary>Smarter Construction: its random construction order and caches, while colonists build.</summary>
internal sealed class SmarterConstructionSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("smarter-construction", "Smarter Construction while colonists build",
        [new("dhultgren.smarterconstruction", "Smarter Construction", "https://github.com/dhultgren/rimworld-smarter-construction/releases"), Compat],
        (h, c, t) => new SmarterConstructionSuite(h, c, t));

    private static readonly string[] Walls = ["wall1", "wall2", "wall3", "wall4"];

    protected override string Prefix => "SC";
    protected override string[] CompatFor => ["dhultgren.smarterconstruction"];

    protected override IEnumerable<ModCase> ModCases() =>
    [
        // Ten times the wood: enough to rebuild a wall after about nine failed attempts, so SC02 never waits on wood.
        new("SC01", "Wall frames with their materials delivered", () => SpawnFrames(10, Walls.Select(w => (w, "Wall")).ToArray())),
        // Smarter Construction picks the next frame with its own random number generator, which compat redirects.
        new("SC02", "Colonists finish the walls in the same order on both peers", async () =>
        {
            // The quicktest map has walls of its own.
            var before = Count((await WaitInspect(count: ["Wall"]))[0], "counts", "Wall");
            var running = await RunUntil(i => Count(i, "counts", "Wall") == before + Walls.Length, ["Wall"], 180);
            var paused = await WaitInspect(i => Count(i, "counts", "Wall") == before + Walls.Length, ["Wall"]);
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
    ];
}

/// <summary>Dubs Bad Hygiene: the two designators whose settings compat sends with the designation.</summary>
internal sealed class DubsBadHygieneSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("dubs-bad-hygiene", "Dubs Bad Hygiene fertilizer and plumbing designators",
        [new("dubwise.dubsbadhygiene", "Dubs Bad Hygiene", "https://github.com/Dubwise56/Dubs-Bad-Hygiene"), Compat],
        (h, c, t) => new DubsBadHygieneSuite(h, c, t));

    private const string Fertilizer = "DubsBadHygiene.Designator_AreaPlaceFertilizer";
    private const string RemovePlumbing = "DubsBadHygiene.Designator_RemovePlumbing";

    protected override string Prefix => "DBH";
    protected override string[] CompatFor => ["dubwise.dubsbadhygiene"];

    private static int FertilizerCells(JsonObject i) => Count(i, "areas", "Area_Fertilizer");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("DBH01", "Client adds a fertilizer area cell", async () =>
        {
            await Designate(client, Fertilizer, new JsonObject { ["Adding"] = true });
            return Arr(await WaitInspect(i => FertilizerCells(i) == 1));
        }),
        // A designator built on the other peer starts with Adding = true; only the sync worker carries false.
        new("DBH02", "Client removes it again", async () =>
        {
            await Designate(client, Fertilizer, new JsonObject { ["Adding"] = false });
            return Arr(await WaitInspect(i => FertilizerCells(i) == 0));
        }),
        new("DBH03", "Synchronized sewage pipe", () => Spawn(("pipe", "sewagePipeStuff"))),
        new("DBH04", "Client marks the pipe for removal", async () =>
        {
            await Designate(client, RemovePlumbing, new JsonObject { ["RemovalMode"] = "sewagePipeStuff" }, at: "pipe");
            return Arr(await WaitInspect(i => Count(i, "designations", "Deconstruct") == 1));
        }),
    ];
}

/// <summary>RPG Style Inventory: dropping worn apparel from its gear tab.</summary>
internal sealed class RpgStyleInventorySuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("rpg-style-inventory", "RPG Style Inventory gear tab",
        [new("sandy.rpgstyleinventory.avilmask.revamped", "RPG Style Inventory Revamped",
            "https://steamcommunity.com/sharedfiles/filedetails/?id=2478833213"), Compat],
        (h, c, t) => new RpgStyleInventorySuite(h, c, t));

    protected override string Prefix => "RPG";
    protected override string[] CompatFor => ["sandy.rpgstyleinventory.avilmask.revamped"];

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("RPG01", "A colonist and the apparel they wear", async () =>
            new JsonArray(await Name("colonist", "colonist"), await Name("apparel", "apparel", of: "colonist"))),
        new("RPG02", "Client drops the apparel from the gear tab", async () =>
        {
            await Invoke(client, "Sandy_Detailed_RPG_Inventory.Sandy_Detailed_RPG_GearTab", "InterfaceDrop",
                args: ["apparel"], select: "colonist", newInstance: true);
            var running = await RunUntil(i => Spawned(i, "apparel"));
            var paused = await WaitInspect(i => Spawned(i, "apparel"));
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
    ];
}

/// <summary>Allow Tool: its allow-all designator, whose work compat syncs as one call.</summary>
internal sealed class AllowToolSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("allow-tool", "Allow Tool allow-all designator",
        [HugsLib, new("unlimitedhugs.allowtool", "Allow Tool", "1.7 port: https://github.com/UnlimitedHugs/RimworldAllowTool/pull/66"), Compat],
        (h, c, t) => new AllowToolSuite(h, c, t));

    protected override string Prefix => "AT";
    protected override string[] CompatFor => ["unlimitedhugs.allowtool"];

    // Saved only while forbidden.
    private static bool Forbidden(XElement saved) => Value(saved, "forbidden") == "True";

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("AT01", "Forbidden steel and wood", () => SpawnForbidden(("steel", "Steel"), ("wood", "WoodLog"))),
        new("AT02", "Client allows everything on the map", async () =>
        {
            await Invoke(client, "AllowTool.Designator_AllowAll", "AllowAllTheThings", newInstance: true);
            return Arr(await WaitThings(t => !Forbidden(t["steel"]) && !Forbidden(t["wood"])));
        }),
        new("AT03", "A colonist who can fight and a downed hare", async () =>
            new JsonArray(await Name("hunter", "fighter"), await SpawnPawn("hare", "Hare", downed: true))),
        // The option's delegate is synced through compat's worker for its closure, the code its 1.7 fix changed.
        // Without it Multiplayer syncs the ordered job instead, which loses the job's melee verb: the hare still dies
        // by another attack, so only the warning about the unresolved verb tells the two apart.
        new("AT04", "Client orders the hare finished off from the right-click menu", async () =>
        {
            await Invoke(client, "AllowTool.WorkGiver_FinishOff", "InjectThingFloatOptionIfNeeded",
                args: ["hare", "hunter"], chooseOption: true);
            var running = await RunUntil(i => !Spawned(i, "hare"));
            var paused = await WaitInspect(i => !Spawned(i, "hare"));
            foreach (var peer in Peers)
                if (peer.LogContains("Could not resolve reference to object with loadID Verb"))
                    throw new CaseFailure($"The finish-off job reached {peer.Role} without its melee verb: it went through Multiplayer's job sync, not compat's");
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
    ];
}

/// <summary>
/// QualityBuilder: the toggle and right-click quality menu of its gizmo on a construction frame, which compat syncs,
/// and its two designators, which Multiplayer syncs. The 1.7 build is pkp24's continuation, under the original
/// package ID.
/// </summary>
internal sealed class QualityBuilderSuite : CompatSuite
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "quality-builder",
        "QualityBuilder gizmo and designators",
        [
            new(
                "hatti.qualitybuilder",
                "QualityBuilder",
                "1.7: https://steamcommunity.com/sharedfiles/filedetails/?id=3512466087 (source: https://github.com/pkp24/QualityBuilder)"),
            Compat,
        ],
        (h, c, t) => new QualityBuilderSuite(h, c, t));

    private const string Gizmo = "QualityBuilderCommand.Label";
    private const string ToggleCommand = "QualityBuilder.CompQualityBuilder+ToggleCommand";
    private const string Skilled = "QualityBuilder._Designator_SkilledBuilder";
    private const string Unskilled = "QualityBuilder._Designator_UnSkilledBuilder";

    public QualityBuilderSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "QB";
    protected override string[] CompatFor => ["hatti.qualitybuilder"];

    // The comp saves its switch as "Quality", only when on, and the minimum quality only when above Awful. The mod
    // marks the frame with one designation per minimum quality: SkilledBuilder for Awful, SkilledBuilder5 for Excellent.
    private static bool On(XElement bed)
    {
        return Value(bed, "Quality") == "True";
    }

    private static string? MinQuality(XElement bed)
    {
        return Value(bed, "desiredMinQuality");
    }

    private static bool Marked(JsonObject i, string designation)
    {
        return Count(i, "designations", designation) == 1;
    }

    private static bool Unmarked(JsonObject i)
    {
        return i["designations"]!.AsObject().All(d => !d.Key.StartsWith("SkilledBuilder"));
    }

    private static XElement Bed(JsonObject i)
    {
        return XElement.Parse((string)i["things"]!["bed"]!["saved"]!);
    }

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            // A frame rather than a blueprint: the mod's default setting marks every new blueprint on its own.
            new("QB01", "Bed frame with its materials delivered", () => SpawnFrames(("bed", "Bed"))),
            new("QB02", "Client turns Quality Builder on from the gizmo", async () =>
            {
                await PressLabel(client, "bed", Gizmo);
                return Arr(await WaitInspect(i => On(Bed(i)) && Marked(i, "SkilledBuilder")));
            }),
            new("QB03", "Host turns it off", async () =>
            {
                await PressLabel(host, "bed", Gizmo);
                return Arr(await WaitInspect(i => !On(Bed(i)) && Unmarked(i)));
            }),
            // The menu's choice acts on the selection it captured when it opened.
            new("QB04", "Client picks Excellent from the gizmo's right-click menu", async () =>
            {
                await Invoke(
                    client,
                    ToggleCommand,
                    "get_RightClickFloatMenuOptions",
                    select: "bed",
                    newInstance: true,
                    chooseOption: true,
                    optionKey: "QualityCategory_Excellent");
                return Arr(await WaitInspect(
                    i => On(Bed(i)) && (MinQuality(Bed(i)) == "Excellent") && Marked(i, "SkilledBuilder5")));
            }),
            new("QB05", "Client clears it with the Unset Quality Builder designator", async () =>
            {
                await Designate(client, Unskilled, at: "bed");
                return Arr(await WaitInspect(i => !On(Bed(i)) && Unmarked(i)));
            }),
            // The quality picked in the designator's right-click menu is the designator's own state. Multiplayer
            // builds a new designator for each synced designation, so only a sync worker that writes it keeps the pick.
            new("QB06", "Client marks it Good with the Set Quality Builder designator", async () =>
            {
                var fields = new JsonObject
                {
                    ["curQualityCat"] = "Good",
                };
                await Designate(client, Skilled, fields, at: "bed");
                return Arr(await WaitInspect(
                    i => On(Bed(i)) && (MinQuality(Bed(i)) == "Good") && Marked(i, "SkilledBuilder4")));
            }),
            new("QB07", "Save/reload keeps the minimum quality", async () =>
            {
                await Invoke(
                    host,
                    ToggleCommand,
                    "get_RightClickFloatMenuOptions",
                    select: "bed",
                    newInstance: true,
                    chooseOption: true,
                    optionKey: "QualityCategory_Masterwork");
                await WaitThings(t => MinQuality(t["bed"]) == "Masterwork");
                return await SaveReloadKeeps(("bed", "Quality"), ("bed", "desiredMinQuality"));
            }),
        ];
    }
}

/// <summary>
/// Common Sense with RPG Style Inventory: the unload and cancel-unload options Common Sense adds to the RPG gear tab's
/// item menu, which compat syncs only when both mods are loaded.
/// </summary>
internal sealed class CommonSenseRpgInventorySuite : CompatSuite
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "common-sense-rpg-inventory",
        "Common Sense unload options in the RPG Style Inventory gear tab",
        [
            new(
                "sandy.rpgstyleinventory.avilmask.revamped",
                "RPG Style Inventory Revamped",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=2478833213"),
            new("avilmask.commonsense", "Common Sense", "https://steamcommunity.com/sharedfiles/filedetails/?id=1561769193"),
            Compat,
        ],
        (h, c, t) => new CommonSenseRpgInventorySuite(h, c, t));

    private const string GearTab = "Sandy_Detailed_RPG_Inventory.Sandy_Detailed_RPG_GearTab";
    private const string Checker = "CommonSense.CompUnloadChecker";

    public CommonSenseRpgInventorySuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "CSRPG";
    protected override string[] CompatFor => ["avilmask.commonsense", "sandy.rpgstyleinventory.avilmask.revamped"];

    // Worn apparel is not spawned, so read its saved XML directly. Common Sense saves the mark only while it is set.
    private static bool MarkedToUnload(JsonObject i)
    {
        var saved = XElement.Parse((string)i["things"]!["apparel"]!["saved"]!);
        return Value(saved, "CommonSenseShouldUnload") == "True";
    }

    private Task ChooseFromItemMenu(Peer peer, string optionKey)
    {
        return Invoke(
            peer,
            GearTab,
            "PopupMenu",
            args: ["colonist", "apparel", "false"],
            select: "colonist",
            newInstance: true,
            chooseOption: true,
            optionKey: optionKey);
    }

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("CSRPG01", "A colonist and the apparel they wear", async () =>
                new JsonArray(await Name("colonist", "colonist"), await Name("apparel", "apparel", of: "colonist"))),
            // Drawing a gear row asks Common Sense for the item's checker, which used to create and mark it on the
            // client only.
            new("CSRPG02", "Client looks at the apparel in the gear tab; the peers stay the same", async () =>
            {
                await Invoke(client, Checker, "GetChecker", args: ["apparel", "false", "true"], select: "colonist");
                return Arr(await WaitInspect());
            }),
            new("CSRPG03", "Client marks the apparel to unload from the item menu", async () =>
            {
                await ChooseFromItemMenu(client, "UnloadThing");
                return Arr(await WaitInspect(MarkedToUnload));
            }),
            new("CSRPG04", "Host cancels the unload", async () =>
            {
                await ChooseFromItemMenu(host, "UnloadThingCancel");
                return Arr(await WaitInspect(i => !MarkedToUnload(i)));
            }),
            // Cancelling the unload of an overloaded pawn drops the item through the vanilla gear tab, for the pawn the
            // synced selection holds.
            new("CSRPG05", "An overloaded colonist: 150 steel in their inventory", async () =>
            {
                var given = await host.RequestAsync("give", "given", new JsonObject
                {
                    ["to"] = "colonist",
                    ["def"] = "Steel",
                    ["count"] = 150,
                }, ct);
                return new JsonObject
                {
                    ["given"] = given.DeepClone(),
                    ["both"] = Arr(await WaitInspect()),
                };
            }),
            new("CSRPG06", "Client marks the apparel to unload again", async () =>
            {
                await ChooseFromItemMenu(client, "UnloadThing");
                return Arr(await WaitInspect(MarkedToUnload));
            }),
            new("CSRPG07", "Host cancels it, and the overloaded colonist takes the apparel off and drops it", async () =>
            {
                await ChooseFromItemMenu(host, "UnloadThingCancel");
                var running = await RunUntil(i => Spawned(i, "apparel"));
                var paused = await WaitInspect(i => Spawned(i, "apparel"));
                return new JsonObject
                {
                    ["running"] = Arr(running),
                    ["paused"] = Arr(paused),
                };
            }),
        ];
    }
}

/// <summary>
/// Simple Sidearms: dropping a weapon through its weapon assignment, which its gizmo calls and compat syncs. Its
/// Workshop build lists RimWorld up to 1.6, and players run it on 1.7.
/// </summary>
internal sealed class SimpleSidearmsSuite : CompatSuite
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "simple-sidearms",
        "Simple Sidearms weapon drop",
        [
            new(
                "petetimessix.simplesidearms",
                "Simple sidearms",
                "https://steamcommunity.com/sharedfiles/filedetails/?id=927155256",
                AnyGameVersion: true),
            Compat,
        ],
        (h, c, t) => new SimpleSidearmsSuite(h, c, t));

    private const string WeaponAssignment = "PeteTimesSix.SimpleSidearms.Utilities.WeaponAssingment";

    public SimpleSidearmsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "SS";
    protected override string[] CompatFor => ["petetimessix.simplesidearms"];

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("SS01", "An armed colonist and their weapon", async () =>
                new JsonArray(await Name("colonist", "armed"), await Name("weapon", "weapon", of: "colonist"))),
            // Pawn, weapon, intentional drop, and forget it: a remembered sidearm is picked up again at once.
            new("SS02", "Client drops the weapon", async () =>
            {
                await Invoke(client, WeaponAssignment, "DropSidearm", args: ["colonist", "weapon", "true", "true"], select: "colonist");
                var running = await RunUntil(i => Spawned(i, "weapon"));
                var paused = await WaitInspect(i => Spawned(i, "weapon"));
                return new JsonObject
                {
                    ["running"] = Arr(running),
                    ["paused"] = Arr(paused),
                };
            }),
        ];
    }
}

/// <summary>Mods whose compat has no button a test can press here; the suite checks that compat patches them cleanly.</summary>
internal sealed class LoadOnlySuite(Peer hostPeer, Peer clientPeer, CancellationToken token, string prefix, string packageId)
    : CompatSuite(hostPeer, clientPeer, token)
{
    /// <param name="dependencies">Mods it needs loaded before it.</param>
    public static SuiteDefinition Define(string name, string description, string prefix, ModRequirement mod, params ModRequirement[] dependencies) =>
        MultiplayerSuite.Define(name, description + " (loads and patches only)", [.. dependencies, mod, Compat],
            (h, c, t) => new LoadOnlySuite(h, c, t, prefix, mod.PackageId));

    protected override string Prefix => prefix;
    protected override string[] CompatFor => [packageId];
    protected override IEnumerable<ModCase> ModCases() => [];
}
