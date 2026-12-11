using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Mod settings that change the simulation. The client starts with settings of its own and takes the host's through
/// Multiplayer's config sync at the join, so after its restart each setting's effect is equal on both peers (part a of a
/// case). A change mid-game reaches only the peer that makes it, so the effect then differs (part b): Multiplayer syncs
/// settings only at the join, and the expected fix is a warning, or holding the change until a restart.
/// </summary>
internal sealed class ModSettingsSuite : CompatSuite
{
    private const string Stonecutting = "scherub.stonecuttingextended";

    // Stonecutting Extended writes its skill into every Make_StoneBlocks recipe, the vanilla granite one among them.
    private const string GraniteBlocks = "Make_StoneBlocksGranite";

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "mod-settings",
        "Simulation settings sync at the join, and differ after a mid-game change",
        [
            new(Stonecutting, "Stonecutting Extended", "https://steamcommunity.com/sharedfiles/filedetails/?id=2571676542"),
            Compat,
        ],
        (h, c, t) => new ModSettingsSuite(h, c, t),
        new Dictionary<string, string>
        {
            [Stonecutting] = """
                <SettingsBlock>
                  <ModSettings Class="StonecuttingExtended.Settings.StonecuttingSettings">
                    <UsedSkill>Art</UsedSkill>
                  </ModSettings>
                </SettingsBlock>
                """,
        });

    public ModSettingsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "SET";

    protected override string[] CompatFor => [];

    protected override ConfigSync JoinConfigs => ConfigSync.Accept;

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            // The ticket's SET03 has two parts; they are two cases here.
            new("SET03a", "Stonecutting Extended's skill, Artistic on the client at start, is the host's Crafting after config sync", StonecuttingAtJoinAsync),
            new("SET03b", "Client sets Stonecutting Extended's skill to Artistic mid-game; the stone block recipe's skill agrees", StonecuttingMidGameAsync),
        ];
    }

    private async Task<JsonNode> StonecuttingAtJoinAsync()
    {
        var differing = JoinEvidence()["join_configs"]?["differing"]?.AsArray().Select(d => (string?)d).ToList() ?? [];
        if (!differing.Any(d => d?.StartsWith(Stonecutting + "/", StringComparison.OrdinalIgnoreCase) == true))
        {
            throw new CaseFailure("The client's Stonecutting Extended settings did not differ from the host's at the join: "
                + string.Join(", ", differing));
        }
        return await WaitRecipeSkillAsync("Crafting");
    }

    private async Task<JsonNode> StonecuttingMidGameAsync()
    {
        var set = await SetSetting(client, Stonecutting, "usedSkill", "Art");
        var state = await WaitRecipeSkillAsync("Artistic");
        return new JsonObject { ["set"] = set.DeepClone(), ["state"] = state };
    }

    // The join case's evidence, which holds Multiplayer's comparison of the settings.
    private JsonObject JoinEvidence()
    {
        return Case($"{Prefix}-join").Evidence as JsonObject
            ?? throw new CaseFailure("The join case reported no config comparison");
    }

    private async Task<JsonNode> WaitRecipeSkillAsync(string skill)
    {
        await host.InvokeAsync("pause", ct);
        var request = new JsonObject
        {
            ["defs"] = new JsonArray(new JsonObject { ["def"] = "RecipeDef", ["name"] = GraniteBlocks, ["fields"] = new JsonArray("workSkill") }),
        };
        var pair = await WaitState(request, s => (string?)s["defs"]?[$"RecipeDef/{GraniteBlocks}"]?["workSkill"] == skill);
        return Arr(pair);
    }
}
