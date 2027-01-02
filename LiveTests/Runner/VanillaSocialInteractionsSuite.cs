using System.Text.Json.Nodes;

namespace LiveTests.Runner;

/// <summary>
/// Vanilla Social Interactions Expanded: what the mod remembers about pawns through a load, the traits and inspirations it
/// gives, its settings, and colonists who teach, vent and work together. The mod has no buttons for players; the client
/// changes its settings, looks at a prisoner, puts colonists to work and joins again. What the game decides by itself, such
/// as an interaction, is a command of the test.
/// </summary>
internal sealed class VanillaSocialInteractionsSuite : CompatSuite
{
    private const string ModId = "vanillaexpanded.vanillasocialinteractionsexpanded";

    private const string Teacher = "teacher", Pupil = "pupil";

    private const string WorkTogether = "Enable many hands make light work", Inspirations = "Enable inspirations";

    // A pawn's mood, and with it a prisoner's reputation, is worked out every 150 ticks.
    private const int MoodTicks = 150;

    public static readonly SuiteDefinition Definition = MultiplayerSuite.Define(
        "vanilla-social-interactions-expanded",
        "Vanilla Social Interactions Expanded",
        [
            VanillaExpandedFramework,
            new(ModId, "Vanilla Social Interactions Expanded", "https://steamcommunity.com/sharedfiles/filedetails/?id=2439736083"),
            Compat,
        ],
        (h, c, t) => new VanillaSocialInteractionsSuite(h, c, t));

    public VanillaSocialInteractionsSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
        : base(hostPeer, clientPeer, token)
    {
    }

    protected override string Prefix => "VSIE";

    protected override string[] CompatFor => [ModId];

    protected override bool ResyncAfterFailure => true;

    protected override IEnumerable<ModCase> ModCases()
    {
        return
        [
            new("VSIE01", "A prisoner's reputation turns bad just before the client rejoins; both peers have the new one, and a lesson then teaches alike",
                () => WithOrdinaryPauseAsync(ReputationAsync)),
            new("VSIE03", "Client switches off that colonists learn faster side by side; both peers follow", LearningAsync) { NeedsWindow = true },
            new("VSIE04", "Client switches the mod's inspirations off and on again; the same ones can occur on both peers", InspirationsAsync) { NeedsWindow = true },
            new("VSIE05", "Only the client looks at a prisoner's needs while their reputation changes; their mood stays the same on both peers",
                WatchedPrisonerAsync) { NeedsWindow = true },
            new("VSIE06", "Client rejoins while two colonists build side by side; the time they have worked together goes on alike",
                () => WithOrdinaryPauseAsync(BuildersAsync)),
            new("VSIE07", "A colonist whose mood breaks vents to a friend instead; alike on both peers", VentAsync),
            // The last two: without the fixes the host's list of traits stays short, and the client cannot join any more.
            new("VSIE02", "Colonists develop new traits, then the client rejoins; the colonists who come after that have the same traits on both peers",
                TraitsAsync),
            new("VSIE08", "A client whose own setting has inspirations off joins the game, and has the game's setting there", JoinWithOwnSettingAsync),
        ];
    }

    // The mod keeps a reputation for an hour. The host stays in the same process while the client starts a new one.
    private async Task<JsonNode> ReputationAsync()
    {
        await LayOutAsync(prisoners: true);
        await host.RequestAsync("set reputation", "reputation_set", new JsonObject { ["opinion"] = 60 }, ct);
        await RunAsync(3 * MoodTicks);
        var good = await StateAsync("reputation", r => (double?)r["average"] > 10);
        await host.RequestAsync("set reputation", "reputation_set", new JsonObject { ["opinion"] = -60 }, ct);
        await DeselectAsync();
        var join = await WarmJoinAsync();
        await RunAsync(3 * MoodTicks);
        var bad = await StateAsync("reputation", r => (double?)r["average"] < 0);
        var before = await StateAsync("colonists");
        await host.RequestAsync("teach", "taught", [], ct);
        var after = await StateAsync("colonists", c => (double)c[Pupil]!["xp"]! > (double)before[Pupil]!["xp"]!);
        await StateAsync("manager_current", m => (bool)m);
        return Check((double)after[Teacher]!["xp"]! > (double)before[Teacher]!["xp"]!, "The teacher learned nothing from the lesson",
            ("good", good), ("join", join), ("bad", bad), ("before", before), ("after", after));
    }

    // For a new trait the mod draws until one fits. The seeds are fixed, so every run draws the same ones.
    private async Task<JsonNode> TraitsAsync()
    {
        await LayOutAsync();
        var series = (await host.RequestAsync("develop traits", "traits_developed", [], ct)).DeepClone();
        var developed = await StateAsync("traits_developed", t => t.AsArray().Any(line => (string?)line != ""));
        if ((int)series["drawn"]! <= (int)series["gained"]!)
        {
            throw new CaseFailure("Every trait the mod drew fitted, so the case shows nothing", Evidence(("series", series)));
        }

        await DeselectAsync();
        var join = await WarmJoinAsync();
        await host.RequestAsync("make newcomers", "newcomers_made", [], ct);
        var newcomers = await StateAsync("newcomers", t => t.AsArray().Any(line => (string?)line != ""));
        return Evidence(("series", series), ("developed", developed), ("join", join), ("newcomers", newcomers));
    }

    private async Task<JsonNode> LearningAsync()
    {
        const double faster = 0.05;
        await LayOutAsync(frames: true);
        await BuildAsync();
        var on = await StateAsync("learning");
        await UseSettingsAsync(client, ModId, [(WorkTogether, false)]);
        var off = await StateAsync("learning", l => Less(l, Teacher) && Less(l, Pupil));
        await RunAsync(60);
        var later = await StateAsync("learning", l => Less(l, Teacher) && Less(l, Pupil));
        await UseSettingsAsync(client, ModId, [(WorkTogether, true)]);
        var again = await StateAsync("learning", l => Same(l, Teacher) && Same(l, Pupil));
        return Evidence(("on", on), ("off", off), ("later", later), ("again", again));

        bool Less(JsonNode l, string who) => Math.Abs((double)on[who]! - (double)l[who]! - faster) < 0.001;

        bool Same(JsonNode l, string who) => Math.Abs((double)on[who]! - (double)l[who]!) < 0.001;
    }

    private async Task<JsonNode> InspirationsAsync()
    {
        await LayOutAsync();
        var before = await StateAsync("inspirations", i => OfTheMod(i) > 0);
        await UseSettingsAsync(client, ModId, [(Inspirations, false)]);
        // Without the fix the setting is the client's own, and with it off they cannot join again: see VSIE08.
        var off = await WithCleanup(() => StateAsync("inspirations", i => OfTheMod(i) == 0 && i.AsArray().Any(d => d is not null)),
            () => UseSettingsAsync(client, ModId, [(Inspirations, true)]));
        var again = await StateAsync("inspirations", i => JsonNode.DeepEquals(i, before));
        return Evidence(("before", before), ("off", off), ("again", again));

        static int OfTheMod(JsonNode inspirations) => inspirations.AsArray().Count(d => ((string?)d)?.StartsWith("VSIE_") == true);
    }

    // The mod works a reputation out when it is asked for it and the last one is an hour old, and drawing the prisoner's
    // needs asks too. Here the client's interface is the first to ask, and then the inmate changes their mind.
    private async Task<JsonNode> WatchedPrisonerAsync()
    {
        await LayOutAsync(prisoners: true);
        await host.RequestAsync("set reputation", "reputation_set", new JsonObject { ["opinion"] = 60 }, ct);
        await RunAsync(3 * MoodTicks);
        var good = await StateAsync("reputation", r => (double?)r["average"] > 10);
        await host.RequestAsync("expire reputation", "reputation_expired", [], ct);
        // Else the client asks for the reputation before it has expired there, and the case shows nothing.
        await BothHaveAsync();
        await client.RequestAsync("watch prisoner", "prisoner_watched", [], ct);
        await Until(async () => (int)(await client.RequestAsync("state", "state", new JsonObject { ["reputation_asked"] = true }, ct))["reputation_asked"]! > 0,
            20, "The client's needs tab did not show what the prisoner thinks of their reputation");
        await host.RequestAsync("set reputation", "reputation_set", new JsonObject { ["opinion"] = -60 }, ct);
        await RunAsync(4 * MoodTicks);
        var bad = await StateAsync("reputation", r => (double?)r["average"] < 0);
        await DeselectAsync();
        return Evidence(("good", good), ("bad", bad));
    }

    private async Task<JsonNode> BuildersAsync()
    {
        const int longer = 600;
        await LayOutAsync(frames: true);
        await BuildAsync();
        await RunAsync(300);
        var before = await StateAsync("worked_together", w => (int?)w[Teacher] > 0 && (int?)w[Pupil] > 0);
        await DeselectAsync();
        var join = await WarmJoinAsync();
        await RunAsync(longer);
        // The mod counts every 60 ticks.
        var after = await StateAsync("worked_together", w => Longer(w, Teacher) && Longer(w, Pupil));
        return Evidence(("before", before), ("join", join), ("after", after));

        bool Longer(JsonNode w, string who) => (int?)w[who] >= (int)before[who]! + longer - 60;
    }

    private async Task<JsonNode> VentAsync()
    {
        await LayOutAsync();
        await host.RequestAsync("break down", "broken_down", [], ct);
        var venting = await StateAsync("colonists", c => (string?)c[Teacher]!["job"] == "VSIE_VentToFriend" && c[Teacher]!["mental_state"] is null);
        await RunUntilAsync("vented", 3000);
        var vented = await StateAsync("colonists", c => Has(c, Teacher, "VSIE_SharingBurden") && Has(c, Pupil, "VSIE_VentedOnMe"));
        return Evidence(("venting", venting), ("vented", vented));

        static bool Has(JsonNode c, string who, string memory) => c[who]!["memories"]!.AsArray().Any(m => (string?)m == memory);
    }

    // The setting is read as the game starts, so the client changes it in the menu and starts RimWorld again. The mod itself
    // takes its inspirations off the client's list of defs then, and Multiplayer compares those when a player joins.
    private async Task<JsonNode> JoinWithOwnSettingAsync()
    {
        const string setting = "EnableInspirations";
        await host.InvokeAsync("pause", ct);
        await DeselectAsync();
        await client.EventAsync("disconnect", "disconnected", ct);
        await Until(async () => ((await host.SnapshotAsync(ct))["players"] as JsonArray)?.Count == 1, 60, "The host still lists the client after it left");
        await client.RequestAsync("setting", "setting", new JsonObject { ["mod"] = ModId, ["field"] = setting, ["value"] = false }, ct);
        await host.EventAsync("arm reload", "reload_armed", ct);
        await host.InvokeAsync("save reload", ct);
        await Until(async () => await host.SnapshotAsync(ct) is var v
            && (bool?)v["reload_reconstructed"] == true && (bool?)v["connected"] == true && (bool?)v["accepting"] == true, 90, "The host made no join point");
        await client.RestartAsync(new Dictionary<string, string>(), ct);
        var own = (await ReadSetting(client, ModId, setting))["after"]!.DeepClone();
        await client.RequestAsync("join", "join_requested", new JsonObject(), ct);
        try
        {
            await WaitPair(timeoutSeconds: 60);
        }
        catch (Exception e) when (e is TimeoutException or CaseFailure)
        {
            throw new CaseFailure("The client could not join with inspirations off in their own settings", new JsonObject { ["own"] = own, ["why"] = e.Message });
        }

        var (onHost, onClient) = ((await ReadSetting(host, ModId, setting))["after"]!, (await ReadSetting(client, ModId, setting))["after"]!);
        return Check((string?)own == "False" && (string?)onHost == "True" && (string?)onClient == "True",
            "The client's own setting was not off, or the game's not on", ("own", own), ("host", onHost), ("client", onClient));
    }

    private async Task LayOutAsync(bool frames = false, bool prisoners = false)
    {
        await host.InvokeAsync("pause", ct);
        await host.RequestAsync("social layout", "social_layout", new JsonObject { ["frames"] = frames, ["prisoners"] = prisoners }, ct);
        await StateAsync("colonists", c => c[Teacher] is not null && c[Pupil] is not null);
    }

    // The client gives both colonists building as their only work, and lets them go. Each takes a frame.
    private async Task BuildAsync()
    {
        foreach (var name in new[] { Teacher, Pupil })
        {
            await client.RequestAsync("work", "work", new JsonObject { ["pawn"] = name, ["work"] = new JsonArray("Construction"), ["priority"] = 1 }, ct);
            await client.RequestAsync("draft", "draft", new JsonObject { ["pawn"] = name, ["drafted"] = false }, ct);
        }

        await RunUntilAsync("both build", 1000);
    }

    // A client that leaves with something selected still draws it; see the vehicle-framework suite.
    private Task DeselectAsync() => client.RequestAsync("select", "selected", new JsonObject { ["things"] = new JsonArray() }, ct);

    private Task RunAsync(int ticks) => RunUntilAsync("ticks", ticks + 60, new JsonObject { ["count"] = ticks });

    private Task RunUntilAsync(string until, int within, JsonObject? with = null)
    {
        with ??= [];
        with["within"] = within;
        return RunAndStopAsync(until, with, "Ultrafast");
    }

    // A state group of the test mod, once both peers agree on it and the condition holds.
    private async Task<JsonNode> StateAsync(string group, Func<JsonNode, bool>? condition = null)
    {
        var pair = await WaitPeersAsync(new JsonObject { [group] = true }, [], r => r["state"]![group] is { } s && (condition == null || condition(s)));
        return pair[0]["state"]![group]!.DeepClone();
    }

    private static JsonObject Evidence(params (string Name, JsonNode Value)[] parts)
    {
        return new JsonObject(parts.Select(p => KeyValuePair.Create(p.Name, (JsonNode?)p.Value.DeepClone())));
    }

    private static JsonNode Check(bool passed, string failure, params (string Name, JsonNode Value)[] parts)
    {
        var evidence = Evidence(parts);
        return passed ? evidence : throw new CaseFailure(failure, evidence);
    }
}
