using System.Text.Json.Nodes;

namespace LiveTests.Runner;

internal sealed class VpeMushroomsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : CompatSuite(hostPeer, clientPeer, token)
{
    private const string ModId = "vanillaexpanded.vplantsemushrooms";
    private const string DefaultCrop = "VPE_Plant_Timbercap";
    private const string NewCrop = "VPE_Plant_Redcap";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vpe-mushrooms", "Vanilla Plants Expanded - Mushrooms growing zones",
        [
            VanillaExpandedFramework,
            new(ModId, "Vanilla Plants Expanded - Mushrooms", "https://steamcommunity.com/sharedfiles/filedetails/?id=3006389281"),
            Compat,
        ],
        (h, c, t) => new VpeMushroomsSuite(h, c, t));

    protected override string Prefix => "VPEM";
    protected override string[] CompatFor => [ModId];

    private JsonObject site = new();
    private JsonNode? neighbor;
    private int targetId;

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("VPEM01", "Client draws two adjacent mushroom zones", DrawAsync),
        new("VPEM02", "Client disables cutting, then sowing, on the first zone only", DisableAsync),
        new("VPEM03", "Client chooses redcap and both zones survive save/reload", CropAsync),
        new("VPEM04", "Client restores cutting and sowing separately after reload", RestoreAsync),
        new("VPEM05", "Client joins again and draws a third zone, which has the same color in both games", ColorAfterJoinAsync),
    ];

    private Task<JsonObject[]> ZonesAsync(Func<JsonNode, bool> condition) =>
        WaitPeersAsync(new JsonObject { ["mushrooms"] = site.DeepClone() }, [],
            r => condition(r["state"]!["mushrooms"]!));

    private static bool Matches(JsonNode? zone, bool cut, bool sow, string crop) =>
        (int?)zone?["cells"] == 1 && (bool?)zone?["cut"] == cut && (bool?)zone?["sow"] == sow && (string?)zone?["crop"] == crop;

    private async Task<JsonNode> DrawAsync()
    {
        await host.InvokeAsync("pause", ct);
        await WaitPair();
        var drawn = await client.RequestAsync("mushroom zone", "mushroom_drawn", new JsonObject(), ct);
        site = new JsonObject { ["x"] = (int)drawn["x"]!, ["z"] = (int)drawn["z"]! };
        var first = await ZonesAsync(z => Matches(z["target"], true, true, DefaultCrop) && z["neighbor"] == null);
        targetId = (int)first[0]["state"]!["mushrooms"]!["target"]!["id"]!;
        await client.RequestAsync("mushroom zone", "mushroom_drawn", (JsonObject)site.DeepClone(), ct);
        var both = await ZonesAsync(z => Matches(z["target"], true, true, DefaultCrop)
            && (int?)z["target"]!["id"] == targetId && Matches(z["neighbor"], true, true, DefaultCrop)
            && (int?)z["neighbor"]!["id"] != targetId);
        neighbor = both[0]["state"]!["mushrooms"]!["neighbor"]!.DeepClone();
        return new JsonObject { ["site"] = site.DeepClone(), ["first"] = Arr(first), ["both"] = Arr(both) };
    }

    private async Task<JsonNode> CheckAsync(bool cut, bool sow, string crop, string? command = null)
    {
        if (command != null)
        {
            var request = (JsonObject)site.DeepClone();
            request["command"] = command;
            request["plant"] = crop;
            await client.RequestAsync("mushroom command", "mushroom_command", request, ct);
        }

        return Arr(await ZonesAsync(z => Matches(z["target"], cut, sow, crop)
            && (int?)z["target"]!["id"] == targetId && JsonNode.DeepEquals(neighbor, z["neighbor"])));
    }

    private async Task<JsonNode> DisableAsync() => new JsonObject
    {
        ["cut_off"] = await CheckAsync(false, true, DefaultCrop, "CommandAllowCut"),
        ["sow_off"] = await CheckAsync(false, false, DefaultCrop, "CommandAllowSow"),
    };

    private async Task<JsonNode> CropAsync()
    {
        var before = await CheckAsync(false, false, NewCrop, "crop");
        await SaveReloadKeeps();
        return new JsonObject { ["before"] = before, ["after"] = await CheckAsync(false, false, NewCrop) };
    }

    // The host has given out the colors of two zones by now, and the client's new game none.
    private async Task<JsonNode> ColorAfterJoinAsync()
    {
        var join = await WarmJoinAsync();
        var drawn = await client.RequestAsync("mushroom zone", "mushroom_drawn", new JsonObject(), ct);
        var third = new JsonObject { ["x"] = (int)drawn["x"]!, ["z"] = (int)drawn["z"]! };
        // Both games must show the same zone, its color included.
        var zones = await WaitPeersAsync(new JsonObject { ["mushrooms"] = third.DeepClone() }, [],
            r => Matches(r["state"]!["mushrooms"]!["target"], true, true, DefaultCrop));
        return new JsonObject { ["join"] = join, ["third"] = Arr(zones) };
    }

    private async Task<JsonNode> RestoreAsync() => new JsonObject
    {
        ["cut_on"] = await CheckAsync(true, false, NewCrop, "CommandAllowCut"),
        ["sow_on"] = await CheckAsync(true, true, NewCrop, "CommandAllowSow"),
    };
}
