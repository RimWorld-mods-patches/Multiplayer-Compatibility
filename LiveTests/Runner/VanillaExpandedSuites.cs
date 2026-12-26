using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LiveTests.Runner;

// Vanilla Expanded content mods, which run on Vanilla Expanded Framework. The framework's own suite is in
// VanillaExpandedFrameworkSuite.cs.

// TODO RIMW-322: nice to have with the next update of this suite: wait and pause in one request
// (RunUntilStoppedAsync). Don't run the suite only for this.
/// <summary>VFE Security: the deploy and submerge buttons of its concealed barrier, which compat syncs per building.</summary>
internal sealed class VfeSecuritySuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("vfe-security", "Vanilla Furniture Expanded - Security concealed barrier",
        [VanillaExpandedFramework,
            new("vanillaexpanded.vfesecurity", "Vanilla Furniture Expanded - Security",
                "https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Security"), Compat],
        (h, c, t) => new VfeSecuritySuite(h, c, t));

    // The barrier's cooldown between transitions, from its def.
    private const int CooldownTicks = 10 * 60;

    protected override string Prefix => "VFES";
    protected override string[] CompatFor => ["vanillaexpanded.vfesecurity"];

    // Saved only when false.
    private static bool Powered(XElement barrier) => Value(barrier, "powerOn") == null;
    private static bool Submerged(XElement barrier) => Value(barrier, "submerged") == "True";

    // Ready for the next transition: powered and past the cooldown.
    private Task<JsonObject[]> UntilReady() =>
        RunUntil(i => Powered(Thing(i)) && (int)i["tick"]! - int.Parse(Value(Thing(i), "lastUsedTick") ?? "0") >= CooldownTicks);

    private static XElement Thing(JsonObject inspected) => XElement.Parse((string)inspected["things"]!["barrier"]!["saved"]!);

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("VFES01", "Concealed barrier with a charged battery", async () =>
            new JsonObject { ["spawned"] = await SpawnPowered(("barrier", "VFES_ConcealedBarrier")), ["ready"] = Arr(await UntilReady()) }),
        // The mod's own action transitions every selected barrier, and compat makes the synced call act on the one
        // pressed: without the sync, only the presser's barrier goes down.
        new("VFES02", "Client submerges it", async () =>
        {
            await PressLabel(client, "barrier", "VFES_Submerge");
            var running = await RunUntilThings(t => Submerged(t["barrier"]));
            var paused = await WaitThings(t => Submerged(t["barrier"]));
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
        new("VFES03", "Host deploys it after the cooldown", async () =>
        {
            await UntilReady();
            await PressLabel(host, "barrier", "VFES_Deploy");
            var running = await RunUntilThings(t => !Submerged(t["barrier"]));
            var paused = await WaitThings(t => !Submerged(t["barrier"]));
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
        new("VFES04", "Save/reload keeps a submerged barrier", async () =>
        {
            await UntilReady();
            await PressLabel(client, "barrier", "VFES_Submerge");
            await RunUntilThings(t => Submerged(t["barrier"]));
            return await SaveReloadKeeps(("barrier", "submerged"), ("barrier", "lastUsedTick"));
        }),
    ];
}

/// <summary>Vanilla Furniture Expanded: the cleanup slider of its bins, a field compat watches while the gizmo draws.</summary>
internal sealed class VanillaFurnitureExpandedSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("vanilla-furniture-expanded", "Vanilla Furniture Expanded bin cleanup slider",
        [VanillaExpandedFramework, VanillaExpanded("vanillaexpanded.vfecore", "Vanilla Furniture Expanded", "VanillaFurnitureExpanded"), Compat],
        (h, c, t) => new VanillaFurnitureExpandedSuite(h, c, t));

    private const string Slider = "VanillaFurnitureEC.Command_CleanupTarget", Comp = "comp:VanillaFurnitureEC.CompBinClean";

    protected override string Prefix => "VFE";
    protected override string[] CompatFor => ["vanillaexpanded.vfecore"];

    private static string? Target(XElement bin) => Value(bin, "cleanupTarget");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("VFE01", "Synchronized small bin", () => Spawn(("bin", "Bin_Small"))),
        new("VFE02", "Client drags the cleanup slider to 50%", async () =>
        {
            var set = await GuiGizmo(client, "bin", Slider, Comp, "cleanupTarget", 0.5f);
            return new JsonObject { ["set"] = set.DeepClone(), ["both"] = Arr(await WaitThings(t => Target(t["bin"]) == "0.5")) };
        }),
        new("VFE03", "Host drags it to 25%", async () =>
        {
            await GuiGizmo(host, "bin", Slider, Comp, "cleanupTarget", 0.25f);
            return Arr(await WaitThings(t => Target(t["bin"]) == "0.25"));
        }),
        new("VFE04", "Save/reload keeps the threshold", () => SaveReloadKeeps(("bin", "cleanupTarget"))),
    ];
}

// TODO RIMW-316: nice to have with the next update of this suite: wait and pause in one request
// (RunUntilStoppedAsync). Don't run the suite only for this.
/// <summary>
/// Vanilla Hair Expanded: the hairstyle window a colonist's job opens at a barber table on every peer. Compat syncs
/// the choice, watched while the window draws, and the confirm and close.
/// </summary>
internal sealed class VanillaHairExpandedSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("vanilla-hair-expanded", "Vanilla Hair Expanded hairstyle window",
        [VanillaExpandedFramework, VanillaExpanded("vanillaexpanded.vhe", "Vanilla Hair Expanded", "VanillaHairExpanded"), Compat],
        (h, c, t) => new VanillaHairExpandedSuite(h, c, t));

    private const string Dialog = "VanillaHairExpanded.Dialog_ChangeHairstyle";

    private string? newHair;

    protected override string Prefix => "VHE";
    protected override string[] CompatFor => ["vanillaexpanded.vhe"];
    protected override string[] Windows => [Dialog];

    private static bool Open(JsonObject inspected) => Count(inspected, "windows", Dialog) == 1;
    private static string? Hair(JsonObject inspected) => Style(inspected, "colonist")?.Split(' ')[0];

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("VHE01", "A barber table and a colonist", async () =>
            new JsonObject { ["table"] = await Spawn(("table", "VHE_TableBarber")), ["colonist"] = await Name("colonist", "colonist") }),
        // The order is a job, which Multiplayer syncs; the job opens the window inside the simulation, so on both peers.
        new("VHE02", "Client sends the colonist to change hairstyle; the window opens on both peers", async () =>
        {
            await Invoke(client, "VanillaHairExpanded.Building_HairdressingTable", "GetFloatMenuOptions", args: ["colonist"],
                on: "table", chooseOption: true, optionKey: "VanillaHairExpanded.ChangeHairstyle");
            var running = await RunUntil(Open, timeoutSeconds: 180);
            var paused = await WaitInspect(Open);
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
        new("VHE03", "Client picks another hairstyle in the window", async () =>
        {
            var current = Hair((await WaitInspect(Open))[0]);
            newHair = current == "Scatman" ? "Revolt" : "Scatman";
            var set = await GuiWindow(client, Dialog, "newHairBeardCombo.hairDef", newHair);
            return new JsonObject { ["from"] = current, ["set"] = set.DeepClone() };
        }),
        // Confirm sets the job's new hairstyle and closes the window; the colonist then restyles at the table.
        new("VHE04", "Client confirms; the colonist gets the new hair on both peers", async () =>
        {
            await Invoke(client, Dialog, "SetHairstyle", on: "window", closeWindow: true);
            var running = await RunUntil(i => !Open(i) && Hair(i) == newHair, timeoutSeconds: 180);
            var paused = await WaitInspect(i => !Open(i) && Hair(i) == newHair);
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(paused) };
        }),
    ];
}

// TODO RIMW-320: nice to have with the next update of this suite: wait and pause in one request
// (RunUntilStoppedAsync). Don't run the suite only for this.
/// <summary>
/// VFE Pirates: the warcasket customization window, which a colonist's entombing job opens on every peer. Compat sends
/// colour changes made while it draws, and the accept.
/// </summary>
internal sealed class VfePiratesSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("vfe-pirates", "Vanilla Factions Expanded - Pirates warcasket window",
        [VanillaExpandedFramework, VanillaExpanded("oskarpotocki.vfe.pirates", "Vanilla Factions Expanded - Pirates",
            "VanillaFactionsExpanded-Pirates"), Compat],
        (h, c, t) => new VfePiratesSuite(h, c, t));

    private const string Dialog = "VFEPirates.Buildings.Dialog_WarcasketCustomization";

    protected override string Prefix => "VFEP";
    protected override string[] CompatFor => ["oskarpotocki.vfe.pirates"];
    protected override string[] Windows => [Dialog];

    private static bool Open(JsonObject inspected) => Count(inspected, "windows", Dialog) == 1;
    private static XElement Foundry(JsonObject inspected) => XElement.Parse((string)inspected["things"]!["foundry"]!["saved"]!);
    private static string? Helmet(JsonObject inspected) => Value(Foundry(inspected), "colorHelmet");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("VFEP01", "Warcasket research, a powered foundry and a colonist who can fight", async () =>
        {
            var research = await Research("VFEP_Warcaskets");
            var foundry = await SpawnPowered(("foundry", "VFEP_WarcasketFoundry"));
            var colonist = await Name("colonist", "fighter");
            await RunUntil(i => Value(Foundry(i), "powerOn") == null);
            return new JsonObject { ["research"] = research, ["foundry"] = foundry, ["colonist"] = colonist };
        }),
        // The order is a job, which Multiplayer syncs; the colonist walks to the foundry, and the entombing job opens
        // the window inside the simulation, so on both peers.
        new("VFEP02", "Client orders the colonist entombed; the window opens on both peers", async () =>
        {
            await Invoke(client, "VFEPirates.Building_WarcasketFoundry", "GetFloatMenuOptions", args: ["colonist"],
                on: "foundry", chooseOption: true, optionKey: "VFEPirates.EntombInWarcasket");
            var running = await RunUntil(Open, timeoutSeconds: 180);
            return new JsonObject { ["running"] = Arr(running), ["paused"] = Arr(await WaitInspect(Open)) };
        }),
        new("VFEP03", "Client paints the helmet red while the window draws", async () =>
            (JsonNode)(await GuiWindow(client, Dialog, "project.colorHelmet", new JsonArray(1f, 0f, 0f, 1f))).DeepClone()),
        // Accept closes the window and hands the project to the foundry, which saves it.
        new("VFEP04", "Client accepts; both foundries keep the red helmet", async () =>
        {
            await Invoke(client, Dialog, "OnAcceptKeyPressed", on: "window");
            var both = await WaitInspect(i => !Open(i) && Helmet(i) == "RGBA(1.000, 0.000, 0.000, 1.000)");
            return Arr(both);
        }),
    ];
}

/// <summary>VQE The Generator: the steam tuning window, opened by a genetron's button, whose slider compat watches.</summary>
internal sealed class TheGeneratorSuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("vqe-the-generator", "Vanilla Quests Expanded - The Generator tuning window",
        [VanillaExpandedFramework, VanillaExpanded("vanillaquestsexpanded.generator", "Vanilla Quests Expanded - The Generator",
            "VanillaQuestsExpanded-TheGenerator"), Compat],
        (h, c, t) => new TheGeneratorSuite(h, c, t));

    private const string Tuning = "VanillaQuestsExpandedTheGenerator.Window_SteamTuning";

    protected override string Prefix => "VQEG";
    protected override string[] CompatFor => ["vanillaquestsexpanded.generator"];

    private static string? Maintenance(XElement genetron) => Value(genetron, "maintenanceMultiplier");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("VQEG01", "Synchronized steam genetron", () => Spawn(("genetron", "VQE_Genetron_SteamPowered"))),
        // The button opens the window on the clicker's game only, as in play; compat syncs the slider's field.
        new("VQEG02", "Client opens steam tuning and moves the maintenance slider", async () =>
        {
            await PressLabel(client, "genetron", "VQE_GenetronSteamTuning");
            var set = await GuiWindow(client, Tuning, "building.maintenanceMultiplier", 1.5f);
            return new JsonObject { ["set"] = set.DeepClone(), ["both"] = Arr(await WaitThings(t => Maintenance(t["genetron"]) == "1.5")) };
        }),
        new("VQEG03", "Save/reload keeps the setting", () => SaveReloadKeeps(("genetron", "maintenanceMultiplier"))),
    ];
}

/// <summary>VFE Insectoids 2: choosing which insect an artificial hive breeds.</summary>
internal sealed class Insectoids2Suite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("vfe-insectoids-2", "Vanilla Factions Expanded - Insectoids 2 hive insect choice",
        [VanillaExpandedFramework, VanillaExpanded("oskarpotocki.vfe.insectoid2", "Vanilla Factions Expanded - Insectoids 2",
            "VanillaFactionsExpanded-Insectoids2"), Compat],
        (h, c, t) => new Insectoids2Suite(h, c, t));

    protected override string Prefix => "VFEI";
    protected override string[] CompatFor => ["oskarpotocki.vfe.insectoid2"];

    private static string? Kind(XElement hive) => Value(hive, "chosenKind");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("VFEI01", "Synchronized sorne hive", () => Spawn(("hive", "VFEI2_ArtificialSorneHive"))),
        // The hive gizmo's menu calls ChangePawnKind; the harness calls it from the interface, as that menu does.
        new("VFEI02", "Client switches the hive to megapedes", async () =>
        {
            var target = Kind((await Things())["hive"]) == "VFEI2_Megapede" ? "Megaspider" : "VFEI2_Megapede";
            await Invoke(client, "VFEInsectoids.CompHive", "ChangePawnKind", args: [target], on: "hive");
            return Arr(await WaitThings(t => Kind(t["hive"]) == target));
        }),
        new("VFEI03", "Save/reload keeps the choice", () => SaveReloadKeeps(("hive", "chosenKind"))),
    ];
}

/// <summary>
/// Vanilla Expanded Framework's production buildings, through VFE Factory: the overclock window, whose slider compat
/// watches while it draws.
/// </summary>
internal sealed class VfeFactorySuite(Peer hostPeer, Peer clientPeer, CancellationToken token) : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define("vfe-factory", "Vanilla Expanded Framework production overclock, through VFE Factory",
        [VanillaExpandedFramework, VanillaExpanded("vanillaexpanded.vfefactory", "Vanilla Furniture Expanded - Factory",
            "VanillaFurnitureExpanded-Factory"), Compat],
        (h, c, t) => new VfeFactorySuite(h, c, t));

    private const string Overclock = "PipeSystem.Window_Overclock";

    protected override string Prefix => "VEFP";
    // The overclock patch is the framework's; Factory's own patch is for its conveyors and hoppers.
    protected override string[] CompatFor => [VanillaExpandedFramework.PackageId];
    protected override bool ResyncAfterFailure => true;

    private static string? Multiplier(XElement smelter) => Value(smelter, "overclockMultiplier");

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("VEFP01", "Synchronized automated smelter on factory floor", () => SpawnOnFloor("VFEF_FactoryFloor", false, ("smelter", "VFEFactory_AutomatedSmelter"))),
        new("VEFP02", "Client opens overclock and moves the slider to 150%", async () =>
        {
            await PressLabel(client, "smelter", "VFEFactory_Overclock");
            var set = await GuiWindow(client, Overclock, "building.overclockMultiplier", 1.5f);
            return new JsonObject { ["set"] = set.DeepClone(), ["both"] = Arr(await WaitThings(t => Multiplier(t["smelter"]) == "1.5")) };
        }),
        new("VEFP03", "Save/reload keeps the overclock", () => SaveReloadKeeps(("smelter", "overclockMultiplier"))),
        new("VEFP04", "Client overclocks a smelter at work and closes the window: it finishes sooner, at the same tick for both", OverclockAtWorkAsync),
        new("VEFP05", "Host and client overclock the same smelter at work, each in their own window, and close them one after the other", OverclockTogetherAsync),
        new("VEFP06", "Client overclocks a smelter at work and sets it back: the time left is as before", OverclockAndBackAsync),
    ];

    private async Task<JsonNode> OverclockAtWorkAsync()
    {
        var before = await StartSmelterAsync();
        await PressLabel(client, Factory, "VFEFactory_Overclock");
        await OverclockAsync(client, 1.5f);
        await CloseAsync(client);
        var after = await FactoryAsync();
        RequireTime(before, after, 1.5);

        await RunUntilStoppedAsync("factory finished", new JsonObject { ["within"] = Left(after) + 500 }, "Ultrafast");
        var end = await FactoryAsync();
        return end["finished"]!.AsArray().Count == 1 && (int)end["steel"]! == 15
            ? Evidence(before, after, end)
            : throw new CaseFailure("The smelter did not put out 15 steel once", Evidence(before, after, end));
    }

    private async Task<JsonNode> OverclockTogetherAsync()
    {
        var before = await StartSmelterAsync();
        await PressLabel(client, Factory, "VFEFactory_Overclock");
        await PressLabel(host, Factory, "VFEFactory_Overclock");
        await OverclockAsync(client, 1.5f);
        await OverclockAsync(host, 2f);
        await CloseAsync(client);
        var first = await FactoryAsync();
        // In single player the window pauses the game. Here the smelter works on while the host still has theirs open.
        await RunAsync(GenRareTicks);
        var worked = await FactoryAsync();
        await CloseAsync(host);
        var second = await FactoryAsync();
        RequireTime(before, first, 2);
        RequireTime(before, worked, 2);
        RequireTime(before, second, 2);
        if (Worked(first, worked) == 0)
        {
            throw new CaseFailure("The smelter did not work while the host's window was open", Evidence(before, first, worked, second));
        }

        return Evidence(before, first, worked, second);
    }

    private async Task<JsonNode> OverclockAndBackAsync()
    {
        var before = await StartSmelterAsync();
        await PressLabel(client, Factory, "VFEFactory_Overclock");
        await OverclockAsync(client, 1.5f);
        await OverclockAsync(client, 1f);
        await CloseAsync(client);
        var after = await FactoryAsync();
        RequireTime(before, after, 1);
        return Evidence(before, after);
    }

    // A powered smelter that has worked on its first process for at least one rare tick, just after such a tick.
    private async Task<JsonNode> StartSmelterAsync()
    {
        var id = (int)(await host.RequestAsync("factory layout", "factory_layout", new JsonObject(), ct))["id"]!;
        // Until then the client still has the smelter of the case before, or none.
        await FactoryAsync(f => (int)f["id"]! == id);
        await client.RequestAsync("processor menu", "processor_menu", new JsonObject { ["thing"] = Factory, ["menu"] = "add", ["index"] = 0 }, ct);
        await FactoryAsync(f => (string?)f["process"] == "VFEFactory_SmeltMetalFromSlag");
        await host.RequestAsync("fill processor", "processor_filled", new JsonObject { ["thing"] = Factory }, ct);
        await RunAsync(GenRareTicks + 10);
        await RunUntilStoppedAsync("after rare tick",
            new JsonObject { ["thing"] = Factory, ["ticks"] = 10, ["within"] = 2 * GenRareTicks }, "Ultrafast");
        return await FactoryAsync(f => Left(f) > 0 && Left(f) < (int)f["ticks"]!);
    }

    private const string Factory = "factory";

    // How often a smelter works, in ticks.
    private const int GenRareTicks = 250;

    private async Task OverclockAsync(Peer peer, float multiplier)
    {
        await GuiWindow(peer, Overclock, "building.overclockMultiplier", multiplier);
        await FactoryAsync(f => (float)f["overclock"]! == multiplier);
    }

    private Task CloseAsync(Peer peer) => Invoke(peer, Overclock, "Close", ["false"], on: "window");

    private Task RunAsync(int ticks) =>
        RunUntilStoppedAsync("ticks", new JsonObject { ["count"] = ticks, ["within"] = ticks + 60 }, "Ultrafast");

    // The smelter, once both peers agree on it and the condition holds.
    private async Task<JsonNode> FactoryAsync(Func<JsonNode, bool>? condition = null)
    {
        var pair = await WaitPeersAsync(new JsonObject { [Factory] = true }, [], r => r["state"]![Factory] is { } f && (condition == null || condition(f)));
        return pair[0]["state"]![Factory]!.DeepClone();
    }

    private static int Left(JsonNode factory) => (int)factory["ticks_left"]!;

    // The ticks it has worked in between. The game runs on for a moment after a stop, so they are counted, not assumed.
    private static int Worked(JsonNode before, JsonNode after) => ((int)after["rare_ticks"]! - (int)before["rare_ticks"]!) * GenRareTicks;

    // Each change cuts both times to whole ticks.
    private static void RequireTime(JsonNode before, JsonNode after, double overclock)
    {
        var (left, ticks) = (Left(before) / overclock - Worked(before, after), (int)before["ticks"]! / overclock);
        if (Math.Abs(Left(after) - left) > 2 || Math.Abs((int)after["ticks"]! - ticks) > 2)
        {
            throw new CaseFailure($"At {overclock:P0} there should be {left:F0} of {ticks:F0} ticks left", Evidence(before, after));
        }
    }

    private static JsonArray Evidence(params JsonNode[] states) => new(states.Select(s => (JsonNode?)s.DeepClone()).ToArray());
}
