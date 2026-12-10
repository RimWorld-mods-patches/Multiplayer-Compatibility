using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Nice Health Tab: the overview's self-tend, medical care and food rows, and the Operations tab's surgery bills, each
/// changed from the client's health tab. The 1.6 build registered its NHTSync methods with Multiplayer; the 1.7 build
/// dropped the API and no compat patch exists, so what goes through NHTSync, or writes a field Multiplayer only watches
/// in vanilla's overview, changes one peer only. The mod draws its own tab instead of vanilla's overview, so the
/// medicine row's setter is not watched either; vanilla's dropdown, food policies and bill creation and deletion are.
/// </summary>
internal sealed class NiceHealthTabSuite : CompatSuite
{
    private const string HealthTab = "RimWorld.ITab_Pawn_Health";

    private const string Overview = "NiceHealthTab.OverviewTabWidget";

    private const string Ui = "LiveTests.NiceHealthTabUi";

    private const string Settings = "NiceHealthTab.NiceHediffTabSettings";

    private const string Renderer = "NiceHealthTab.NewTabViewRenderer";

    // Where colonists are spawned.
    private const string Marker = "marker";

    private const string Patient = "patient";

    private const string Operated = "operated";

    private const string MedCare = "playerSettings.medCare";

    private static readonly JsonObject BillsOfOperated = new() { ["bills"] = new JsonArray(Operated) };

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "nice-health-tab",
        "Nice Health Tab's self-tend, medical care and food rows, and suspending, reordering, adding and deleting surgeries",
        [
            new("andromeda.nicehealthtab", "Nice Health Tab", "https://steamcommunity.com/sharedfiles/filedetails/?id=3328729902"),
            Compat,
        ],
        (h, c, t) => new NiceHealthTabSuite(h, c, t));

    private readonly HashSet<string> _fixtures = [];

    public NiceHealthTabSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "NHT";

    // Compat has no Nice Health Tab patch.
    protected override string[] CompatFor => [];

    protected override bool ResyncAfterFailure => true;

    // Runner case IDs start at NHT03: NHT01 and NHT02 are the host/join and compat cases. The ticket's IDs are in brackets.
    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("[NHT01] Client toggles self-tend from the overview", SelfTendAsync),
            new("[NHT02] Client sets medical care with the medicine row's setter", MedicineSetterAsync),
            new("[NHT03] Client sets medical care with the medicine row's dropdown (control)", MedicineDropdownAsync),
            new("[NHT04] Client sets the food policy (control)", FoodPolicyAsync),
            new("[NHT05] Client adds two surgeries, suspends one, drags the second above the first and deletes one", SurgeriesAsync),
        ];
    }

    private async Task<JsonNode> SelfTendAsync()
    {
        var reads = new[] { (Patient, "playerSettings.selfTend") };
        var before = await OverviewAsync(reads);
        await GuiTabInvokeAsync(client, Patient, HealthTab, Overview + ":DrawSelfTendRow", Ui + ":ToggleSelfTend");
        var after = await WaitPeersAsync(null, reads, r => ReadValue(r, Patient, "playerSettings.selfTend") == "True");
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    // In the Icons style the row draws vanilla's MedicalCareSetter, which writes the pawn's field through a ref.
    private async Task<JsonNode> MedicineSetterAsync()
    {
        var reads = new[] { (Patient, MedCare) };
        var before = await OverviewAsync(reads);
        await SetStaticAsync(Settings, "MedicineStyle", "Icons");
        await GuiTabFieldAsync(client, Patient, HealthTab, Overview + ":DrawMedicineRow", MedCare, "NoMeds");
        var after = await WaitPeersAsync(null, reads, r => ReadValue(r, Patient, MedCare) == "NoMeds");
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    // In the default style the row draws vanilla's dropdown.
    private async Task<JsonNode> MedicineDropdownAsync()
    {
        var reads = new[] { (Patient, MedCare) };
        var before = await OverviewAsync(reads);
        await SetStaticAsync(Settings, "MedicineStyle", "Legacy");
        await GuiTabInvokeAsync(client, Patient, HealthTab, Overview + ":DrawMedicineRow", Ui + ":ChooseHerbalOrWorse");
        var after = await WaitPeersAsync(null, reads, r => ReadValue(r, Patient, MedCare) == "HerbalOrWorse");
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    // NHTSync.SetFoodPolicy sets the tracker's CurrentFoodPolicy, which Multiplayer syncs.
    private async Task<JsonNode> FoodPolicyAsync()
    {
        const string policy = "foodRestriction.CurrentFoodPolicy.id";
        var reads = new[] { (Patient, policy) };
        var before = await OverviewAsync(reads);
        var start = ReadValue(before[0], Patient, policy);
        await GuiTabInvokeAsync(client, Patient, HealthTab, Overview + ":DrawFoodRow", Ui + ":ChooseOtherFoodPolicy");
        var after = await WaitPeersAsync(null, reads, r => ReadValue(r, Patient, policy) != start);
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    // Each step is compared on its own. When a step changes the client only, the host takes the same step, so the next
    // step starts from equal bill stacks; the case fails at the end, naming every step that diverged.
    private async Task<JsonNode> SurgeriesAsync()
    {
        await FixtureAsync(Operated, () => SpawnColonistAsync(Operated));
        await SetStaticAsync(Renderer, "Instance.onOperationTab", "true");
        var before = await WaitPeersAsync(BillsOfOperated, []);
        var steps = new JsonObject();
        var diverged = new List<string>();
        foreach (var (step, helper, bills) in new[]
        {
            ("add anesthetize", "AddAnesthetize", 1),
            ("add peg leg", "AddPegLeg", 2),
            ("suspend the first", "SuspendFirstBill", 2),
            ("drag the second above the first", "MoveSecondBillFirst", 2),
            ("delete the first", "DeleteFirstBill", 1),
        })
        {
            var (report, difference) = await SurgeryStepAsync(helper, bills);
            steps[step] = report;
            if (difference != null)
            {
                diverged.Add($"{step}: {difference}");
            }
        }

        if (diverged.Count > 0)
        {
            throw new CaseFailure("Steps that changed the client only: " + string.Join("; ", diverged));
        }

        return new JsonObject { ["before"] = Arr(before), ["steps"] = steps };
    }

    // Runs a step from the client's Operations tab. Returns the reports and, when the peers differ, the difference.
    private async Task<(JsonNode Report, string? Difference)> SurgeryStepAsync(string helper, int bills)
    {
        await GuiTabInvokeAsync(client, Operated, HealthTab, "NiceHealthTab.OperationsTabWidget:Draw", Ui + ":" + helper);
        try
        {
            var equal = await WaitPeersAsync(BillsOfOperated, [], r => BillCount(r) == bills, timeoutSeconds: 10);
            return (Arr(equal), null);
        }
        catch (CaseFailure failure)
        {
            await GuiTabInvokeAsync(host, Operated, HealthTab, "NiceHealthTab.OperationsTabWidget:Draw", Ui + ":" + helper);
            var aligned = await WaitPeersAsync(BillsOfOperated, [], r => BillCount(r) == bills);
            return (new JsonObject { ["diverged"] = failure.Message, ["aligned"] = Arr(aligned) }, failure.Message);
        }
    }

    private static int BillCount(JsonObject report)
    {
        return report["state"]?["bills"]?[Operated]?.AsArray().Count ?? -1;
    }

    // The patient, made once per run, with the mod's health tab on its overview.
    private async Task<JsonObject[]> OverviewAsync((string Thing, string Path)[] reads)
    {
        await FixtureAsync(Patient, () => SpawnColonistAsync(Patient));
        await SetStaticAsync(Renderer, "Instance.onOperationTab", "false");
        return await WaitPeersAsync(null, reads);
    }

    private async Task SpawnColonistAsync(string name)
    {
        await FixtureAsync(Marker, async () =>
        {
            await Spawn((Marker, "MedicineHerbal"));
        });
        await host.RequestAsync("spawn colonist", "spawned", new JsonObject { ["name"] = name, ["near"] = Marker, ["work"] = "Doctor" }, ct);
        await WaitInspect(i => Spawned(i, name));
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
}
