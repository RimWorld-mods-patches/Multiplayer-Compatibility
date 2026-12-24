using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Vanilla Traits Expanded in a game with several colonies. The game then runs the parts of a mod that belong to no map
/// without a colony of its own, so a mod that asks for "the player's faction" there does not get the pawn's.
/// </summary>
internal sealed class VanillaTraitsExpandedColoniesSuite : VanillaTraitsExpandedSuite
{
    // The name Multiplayer gives the colony of the harness's host.
    private const string HostColony = "MPLiveHost's faction";

    public static new readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vanilla-traits-expanded-colonies",
        "Vanilla Traits Expanded's cowards in a game with several colonies",
        Mods,
        (h, c, t) => new VanillaTraitsExpandedColoniesSuite(h, c, t));

    public VanillaTraitsExpandedColoniesSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VTEC";

    public override async Task RunAsync()
    {
        await host.EventAsync("multifaction", "multifaction_armed", ct);
        await base.RunAsync();
    }

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VTEC01", "Client takes a seat in the host's colony and drafts its cowards beside an enemy; one flees and none leaves",
                ColonyCowardAsync),
        ];
    }

    private async Task<JsonNode> ColonyCowardAsync()
    {
        await host.InvokeAsync("pause", ct);
        if ((bool?)(await OwnAsync())["multifaction"] != true)
        {
            throw new CaseFailure("setup: wanted a game for several colonies");
        }

        await client.RequestAsync("take colony", "colony_taken", new JsonObject { ["name"] = HostColony }, ct);
        await Until(async () => (bool?)(await OwnAsync())["spectator"] == false, 20, "The client got no colony");
        return await CowardAsync();
    }

    private async Task<JsonNode> OwnAsync()
    {
        var request = new JsonObject { ["settings"] = "VanillaTraitsExpanded.TraitsManager", ["fields"] = new JsonArray() };
        return (await client.RequestAsync("colonies", "colonies", request, ct))["own"]!;
    }
}
