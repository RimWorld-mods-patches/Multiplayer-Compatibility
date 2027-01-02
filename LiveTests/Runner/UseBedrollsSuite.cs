using System.Text.Json.Nodes;

namespace LiveTests.Runner;

// TODO RIMW-315: nice to have with the next update of this suite: wait and pause in one request
// (RunAndStopAsync). Don't run the suite only for this.
/// <summary>
/// Use Bedrolls: a drafted colonist's 'pick back up bed' button, and the owner cards' cancel options on a bed claimed by a
/// travelling colonist and on a placed bedroll. Compat has no patch for the mod: the button starts the job straight from
/// the interface, and the cancel options edit the mod's saved components, so each changes only the peer that clicks.
/// The guard case checks the mod's own flow, which runs in the colonists' AI and stays in step.
/// </summary>
internal sealed class UseBedrollsSuite : CompatSuite
{
    // Wall-clock seconds the guard case lets a colonist place or take back a bedroll.
    private const int FlowSeconds = 180;

    private const string HomeBeds = "UseBedrolls.HomeBedComp";

    private const string PlacedBeds = "UseBedrolls.PlacedBedsMapComponent";

    private const string OwnerCard = "UseBedrolls.BedOwnerGizmo";

    private const string Camper = "camper";

    private const string Traveler = "traveler";

    private const string Carrier = "carrier";

    // The traveler of the second case, under its own name in the guard case.
    private const string Sleeper = "sleeper";

    private const string Drafted = "drafter.Drafted";

    private const string Inventory = "inventory.innerContainer.Count";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "use-bedrolls",
        "Use Bedrolls pick-up button and owner-card cancel options, and the colonists' own bedroll flow",
        [
            new("memegoddess.usebedrolls", "Use Bedrolls - Continued", "https://steamcommunity.com/sharedfiles/filedetails/?id=3534169351"),
            Compat,
        ],
        (h, c, t) => new UseBedrollsSuite(h, c, t));

    public UseBedrollsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "UB";

    // Compat has no patch for Use Bedrolls, so it logs no initialization for it.
    protected override string[] CompatFor => [];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("UB01", "Client presses 'pick back up bed' on a drafted colonist with a placed bedroll", PickBackUpAsync),
            new("UB02", "Client cancels a travelling colonist's claim from the bed's owner card", CancelHomeBedAsync),
            new("UB03", "Client cancels 'carried by' on a placed bedroll's owner card", CancelCarriedByAsync),
            new("UB04", "An exhausted colonist places the bedroll it carries, sleeps, and takes it back", PlaceAndTakeBackAsync),
        ];
    }

    // The button calls StartJob on the clicking peer's pawn; Multiplayer syncs ordered jobs, not this.
    private async Task<JsonNode> PickBackUpAsync()
    {
        await NameColonistAsync(Camper, 0);
        await SpawnBedAsync(Camper + " bed", "Bedroll");
        await PutAsync(PlacedBeds, "placedBeds", Camper, Camper + " bed");
        await PressLabel(host, Camper, "CommandDraftLabel");
        await WaitPeersAsync(null, [(Camper, Drafted)], r => ReadValue(r, Camper, Drafted) == "True");
        await PressLabel(client, Camper, "TD.PickBackUpBed");
        var state = new JsonObject { ["jobs"] = new JsonArray(Camper) };
        return Arr(await WaitPeersAsync(state, [], r => Job(r, Camper) == "TakeBedroll"));
    }

    // The option removes the claim from the saved game component and unclaims the bed.
    private async Task<JsonNode> CancelHomeBedAsync()
    {
        var traveler = await NameColonistAsync(Traveler, 1);
        await SpawnBedAsync(Traveler + " bed", "Bed");
        await CallAsync(HomeBeds, "Set", Traveler, Traveler + " bed");
        var state = new JsonObject { ["components"] = new JsonArray(HomeBeds) };
        var before = await WaitPeersAsync(state, [], r => Holds(r, HomeBeds, traveler));
        await GizmoOptionAsync(client, Traveler + " bed", OwnerCard, "CancelButton");
        var after = await WaitPeersAsync(state, [], r => !Holds(r, HomeBeds, traveler));
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    // The option removes the carrier's entry from the saved map component.
    private async Task<JsonNode> CancelCarriedByAsync()
    {
        var carrier = await NameColonistAsync(Carrier, 2);
        await SpawnBedAsync(Carrier + " bed", "Bedroll");
        await PutAsync(PlacedBeds, "placedBeds", Carrier, Carrier + " bed");
        var state = new JsonObject { ["components"] = new JsonArray(PlacedBeds) };
        var before = await WaitPeersAsync(state, [], r => Holds(r, PlacedBeds, carrier));
        await GizmoOptionAsync(client, Carrier + " bed", OwnerCard, "CancelButton");
        var after = await WaitPeersAsync(state, [], r => !Holds(r, PlacedBeds, carrier));
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    // The mod places a bedroll only away from home unless each player turns on "also in colonies"; the test map is home.
    private async Task<JsonNode> PlaceAndTakeBackAsync()
    {
        var sleeper = await NameColonistAsync(Sleeper, 1);
        // Without the claim the previous case may have left, so the colonist claims the bedroll it places.
        await CallAsync(HomeBeds, "Remove", Sleeper);
        await SetStaticAsync("UseBedrolls.Mod", "settings.alsoColonies", "true");
        try
        {
            await GiveMinifiedAsync(Sleeper, "Bedroll");
            await BothHaveAsync();
            var carried = await WaitPeersAsync(null, [(Sleeper, Inventory)]);
            await SetAsync(Sleeper, "needs.rest.CurLevel", "0.05");
            var state = new JsonObject { ["components"] = new JsonArray(PlacedBeds), ["jobs"] = new JsonArray(Sleeper) };
            await RunUntilStateAsync(state, r => Placed(r, sleeper), FlowSeconds);
            var placed = await WaitPeersAsync(state, [(Sleeper, Inventory)], r => Holds(r, PlacedBeds, sleeper));
            await SetAsync(Sleeper, "needs.rest.CurLevel", "1");
            await RunUntilStateAsync(state, r => !Placed(r, sleeper), FlowSeconds);
            var count = ReadValue(carried[0], Sleeper, Inventory);
            var takenBack = await WaitPeersAsync(state, [(Sleeper, Inventory)],
                r => !Holds(r, PlacedBeds, sleeper) && ReadValue(r, Sleeper, Inventory) == count);
            return new JsonObject { ["carried"] = Arr(carried), ["placed"] = Arr(placed), ["taken_back"] = Arr(takenBack) };
        }
        finally
        {
            await SetStaticAsync("UseBedrolls.Mod", "settings.alsoColonies", "false");
        }
    }

    // A medical bed, so no colonist sleeps in it while a later case runs the game: beds cannot be forbidden.
    private async Task SpawnBedAsync(string name, string def)
    {
        await Spawn((name, def));
        await SetAsync(name, "Medical", "true");
    }

    private static string? Job(JsonObject report, string pawn)
    {
        return (string?)report["state"]?["jobs"]?[pawn]?["def"];
    }

    // Whether a component's saved dictionary holds the pawn, by its load ID.
    private static bool Holds(JsonObject report, string component, string loadId)
    {
        return SavedComponent(report["state"]!.AsObject(), component).Contains("<li>" + loadId + "</li>");
    }

    private static bool Placed(JsonObject state, string loadId)
    {
        return SavedComponent(state, PlacedBeds).Contains("<li>" + loadId + "</li>");
    }
}
