using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-311: nice to have with the next update of this suite: wait and pause in one request
// (RunAndStopAsync). Don't run the suite only for this.
/// <summary>
/// Smart Medicine - Continued: stock-up counts, copy and paste, clear and stop, a wound's care priority, the drop side
/// effect and the temporary tend spot's cancel button, each from the client; and a guard on the doctor's own tending.
/// </summary>
internal sealed class SmartMedicineSuite : CompatSuite
{
    // In-game ticks the stock-up and tending cases run: one hour.
    private const int HourTicks = 2500;

    private const string StockUp = "SmartMedicine.StockUpUtility";

    private const string CareMenu = "SmartMedicine.HediffRowPriorityCare";

    private const string SmartMedicineMod = "SmartMedicine.Mod";

    private const string StockUpEnough = "settings.stockUpEnough";

    // The mod's default for "Stock Up only if there's enough available": 150%.
    private const string DefaultStockUpEnough = "1.5";

    private const string Herbal = "MedicineHerbal";

    // A stack of herbal medicine near the map's centre: what the doctor stocks up on, and where colonists are spawned.
    private const string Supply = "supply";

    private const string Doctor = "doctor";

    private const string Nurse = "nurse";

    private const string Patient = "patient";

    private const string Stock = "stock";

    private const string Spot = "spot";

    private const string Carried = "carried:" + Herbal;

    private const string MedCare = "playerSettings.medCare";

    private static readonly JsonObject StockUpState = Components("SmartMedicine.SmartMedicineGameComp");

    private static readonly JsonObject CareState = Components("SmartMedicine.PriorityCareSettingsComp", "SmartMedicine.DefaultCareFix");

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "smart-medicine",
        "Smart Medicine stock-up settings, wound care priority, drop and tend-spot cancel, and the doctor's tending",
        [
            new("memegoddess.smartmedicine", "Smart Medicine - Continued", "https://steamcommunity.com/sharedfiles/filedetails/?id=3526251680"),
            Compat,
        ],
        (h, c, t) => new SmartMedicineSuite(h, c, t));

    private readonly HashSet<string> _fixtures = [];

    public SmartMedicineSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "SM";

    protected override string[] CompatFor => ["Memegoddess.SmartMedicine"];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("SM01", "Client sets a doctor's stock-up count of herbal medicine; the doctor stocks up on both", StockCountAsync),
            new("SM02", "Client copies one pawn's stock-up settings and pastes them on another", PasteAsync),
            new("SM03", "Client clears, then stops, a pawn's stock-up", ClearAndStopAsync),
            new("SM04", "Client sets a wound's care priority from the health tab menu", WoundPriorityAsync),
            new("SM05", "Client drops a stocked medicine from the gear tab; the stock-up entry goes on both", DropAsync),
            new("SM06", "Client presses a temporary tend spot's cancel button", CancelTendSpotAsync),
            new("SM07", "A doctor tends a wound with raised care priority; medical care and its rollback stay equal", TendGuardAsync),
        ];
    }

    // The stock-up dialog sets the count as its text field changes.
    private async Task<JsonNode> StockCountAsync()
    {
        await ColonistAsync(Doctor);
        // By default a pawn stocks up only while stockpiles hold 150% of what every colonist stocks up on, and the
        // supply lies on open ground, which the mod does not count. Each player sets 0% for this case, so the doctor
        // stocks up, and then the mod's default again: the run's fresh profiles start from it.
        await SetStaticAsync(SmartMedicineMod, StockUpEnough, "0");
        try
        {
            await UiCallAsync(client, StockUp, "SetStockCount", Doctor, Herbal, "3");
            var set = await WaitPeersAsync(StockUpState, [(Doctor, Carried)]);
            var start = (int)set[0]["state"]!["tick"]!;
            var running = await RunUntil(i => (int)i["tick"]! >= (start + HourTicks));
            var stocked = await WaitPeersAsync(StockUpState, [(Doctor, Carried)], r => ReadValue(r, Doctor, Carried) == "3");
            return new JsonObject { ["set"] = Arr(set), ["running"] = Arr(running), ["stocked"] = Arr(stocked) };
        }
        finally
        {
            await SetStaticAsync(SmartMedicineMod, StockUpEnough, DefaultStockUpEnough);
        }
    }

    // The gear tab's copy button keeps the pawn on the clicking peer; paste copies its settings to the selected pawn.
    private async Task<JsonNode> PasteAsync()
    {
        await ColonistAsync(Doctor);
        await ColonistAsync(Nurse);
        var before = await StockOnBothAsync(Doctor, 2);
        await UiCallAsync(client, StockUp, "StockUpCopySettings", Doctor);
        await UiCallAsync(client, StockUp, "StockUpPasteSettings", Nurse);
        var after = await WaitPeersAsync(StockUpState, []);
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    private async Task<JsonNode> ClearAndStopAsync()
    {
        await ColonistAsync(Doctor);
        var before = await StockOnBothAsync(Doctor, 2);
        await UiCallAsync(client, StockUp, "StockUpClearSettings", Doctor);
        var cleared = await WaitPeersAsync(StockUpState, []);
        await StockOnBothAsync(Doctor, 2);
        await UiCallAsync(client, StockUp, "StockUpStop", Doctor, Herbal);
        var stopped = await WaitPeersAsync(StockUpState, []);
        return new JsonObject { ["before"] = Arr(before), ["cleared"] = Arr(cleared), ["stopped"] = Arr(stopped) };
    }

    // A right click on the wound's row opens the menu; the option writes the mod's saved priority for the wound.
    private async Task<JsonNode> WoundPriorityAsync()
    {
        await ColonistAsync(Patient);
        await InjureAsync(Patient, downed: false);
        var before = await WaitPeersAsync(CareState, []);
        await HediffOptionAsync(client, Patient, "MedicalCareCategory_Best");
        var after = await WaitPeersAsync(CareState, []);
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    // Multiplayer syncs the drop. The mod's postfix on it stops the stock-up, and also runs on the clicking peer while
    // Multiplayer only queues the drop there.
    private async Task<JsonNode> DropAsync()
    {
        await ColonistAsync(Doctor);
        await host.RequestAsync("give", "given", new JsonObject { ["to"] = Doctor, ["def"] = Herbal, ["count"] = 3, ["name"] = Stock }, ct);
        var before = await StockOnBothAsync(Doctor, 3);
        await Invoke(client, "RimWorld.ITab_Pawn_Gear", "InterfaceDrop", [Stock], select: Doctor, newInstance: true);
        var after = await WaitPeersAsync(StockUpState, [(Doctor, Carried)], r => ReadValue(r, Doctor, Carried) == "0");
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    // The mod makes these spots for field tending; its cancel button destroys the spot. The spot removes itself after
    // an idle in-game hour, so the case runs paused.
    private async Task<JsonNode> CancelTendSpotAsync()
    {
        await SupplyAsync();
        await Spawn((Spot, "TempSleepSpot"));
        await PressLabel(client, Spot, "DesignatorCancel");
        return Arr(await WaitInspect(i => !Spawned(i, Spot), timeoutSeconds: 30));
    }

    // While the doctor counts the medicine a wound with raised priority needs, the mod raises the patient's medical care
    // and records the original in its DefaultCareFix component, to restore later; both peers must do the same.
    private async Task<JsonNode> TendGuardAsync()
    {
        await FixtureAsync("guard", async () =>
        {
            await SpawnColonistAsync("medic", Supply, "Doctor");
            await SpawnColonistAsync("wounded", Supply, "Hauling");
            await InjureAsync("wounded", downed: true);
            // Set on each peer, as each player would, so both start equal whether or not the menu is synced.
            await HediffOptionAsync(host, "wounded", "MedicalCareCategory_Best");
            await HediffOptionAsync(client, "wounded", "MedicalCareCategory_Best");
        });
        var reads = new[] { ("wounded", "tended"), ("wounded", MedCare) };
        var before = await WaitPeersAsync(CareState, reads);
        // Colonists leave a patient lying on open ground untended, so the client orders the tending, as a player
        // would: draft the medic, then right-click the patient. Multiplayer syncs the ordered job.
        await PressLabel(client, "medic", "CommandDraftLabel");
        await WaitPeersAsync(null, [("medic", "drafter.Drafted")], r => ReadValue(r, "medic", "drafter.Drafted") == "True");
        await Select(client, "medic");
        await RightClick(client, "wounded", "Tend");
        var start = (int)before[0]["state"]!["tick"]!;
        var running = await RunUntil(i => (int)i["tick"]! >= (start + HourTicks));
        var tended = await WaitPeersAsync(CareState, reads, r => ReadValue(r, "wounded", "tended") != "0");
        return new JsonObject { ["before"] = Arr(before), ["running"] = Arr(running), ["tended"] = Arr(tended) };
    }

    // Sets the stock-up count on each peer's interface, so both start equal whether or not the call is synced.
    private async Task<JsonObject[]> StockOnBothAsync(string pawn, int count)
    {
        await UiCallAsync(host, StockUp, "SetStockCount", pawn, Herbal, count.ToString());
        await UiCallAsync(client, StockUp, "SetStockCount", pawn, Herbal, count.ToString());
        return await WaitPeersAsync(StockUpState, []);
    }

    private Task SupplyAsync()
    {
        return FixtureAsync(Supply, async () =>
        {
            await Spawn((Supply, Herbal));
            await SetAsync(Supply, "stackCount", "10");
        });
    }

    // A new colonist who can doctor, next to the supply, made once per run.
    private Task ColonistAsync(string name)
    {
        return FixtureAsync(name, async () =>
        {
            await SupplyAsync();
            await SpawnColonistAsync(name, Supply, "Doctor");
        });
    }

    // A fixture is set up once, when the first case needing it runs; a half-made one is not retried.
    private async Task FixtureAsync(string name, Func<Task> setUp)
    {
        if (!_fixtures.Add(name))
        {
            return;
        }

        await setUp();
    }

    private async Task SpawnColonistAsync(string name, string near, string work)
    {
        await host.RequestAsync("spawn colonist", "spawned", new JsonObject { ["name"] = name, ["near"] = near, ["work"] = work }, ct);
        await WaitInspect(i => Spawned(i, name));
    }

    private async Task InjureAsync(string pawn, bool downed)
    {
        await host.RequestAsync("injure", "injured",
            new JsonObject { ["pawn"] = pawn, ["hediff"] = "Cut", ["severity"] = 6, ["downed"] = downed }, ct);
        // The inspection doesn't compare wounds, and the client opens the wound's menu next.
        await BothHaveAsync();
        await WaitInspect();
    }

    private Task UiCallAsync(Peer peer, string type, string method, params string[] args)
    {
        return peer.RequestAsync("ui call", "ui_called", new JsonObject
        {
            ["type"] = type, ["method"] = method, ["args"] = new JsonArray(args.Select(a => (JsonNode)a).ToArray()),
        }, ct);
    }

    private Task HediffOptionAsync(Peer peer, string pawn, string optionKey)
    {
        return peer.RequestAsync("hediff option", "hediff_option", new JsonObject
        {
            ["pawn"] = pawn, ["type"] = CareMenu, ["method"] = "CreateCareMenuOptions", ["option_key"] = optionKey,
        }, ct);
    }

    private static JsonObject Components(params string[] types)
    {
        return new JsonObject { ["components"] = new JsonArray(types.Select(t => (JsonNode)t).ToArray()) };
    }
}
