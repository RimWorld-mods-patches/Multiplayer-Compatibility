using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LiveTests.Runner;

/// <summary>
/// A case of a compatibility suite: its ID, its name, what it does, and the DLC it needs. The ID is the suite's prefix
/// and the case's number in its ticket, such as MT01, so a report names the case as the ticket does. Without one of the
/// DLC active the case is BLOCKED rather than run, and the run can still pass. A later case that uses what a DLC case
/// set up must name that DLC too.
/// </summary>
internal sealed record ModCase(string Id, string Name, Func<Task<JsonNode>> Run, params Dlc[] Needs)
{
    /// <summary>
    /// Why the case cannot show what it tests on any game today, such as a setting the game never consults. The case is
    /// then BLOCKED with this reason rather than run, and the suite goes on to the next.
    /// </summary>
    public string? BlockedBecause { get; init; }

    /// <summary>
    /// Whether the case only works while a game draws its interface: a field changed while a window, tab or gizmo draws,
    /// a mod's settings window used, or something done to what the camera shows. A headless run draws nothing, and
    /// reports the case BLOCKED instead of running it. A later case that uses what this one sets up needs the mark too.
    /// </summary>
    public bool NeedsWindow { get; init; }
}

/// <summary>
/// Multiplayer Compatibility against one mod. Every suite starts by joining and checking that compat initialized for
/// the mod on both peers; its own cases then press the mod's buttons on one peer and compare the named things on both.
/// Any error compat logs while patching fails the run through the log check.
/// </summary>
internal abstract class CompatSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : MultiplayerSuite(hostPeer, clientPeer, token)
{
    // The local build or bundle supplies compat itself (source "self" in livetests.json).
    public static readonly ModRequirement Compat = new("rwmt.multiplayercompatibility", "Multiplayer Compatibility",
        "https://github.com/rwmt/Multiplayer-Compatibility");

    // HugsLib Workshop item 818773962 only lists versions through 1.6. This suite needs the 1.7 port.
    public static readonly ModRequirement HugsLib = new("unlimitedhugs.hugslib", "HugsLib",
        "1.7 port: https://github.com/UnlimitedHugs/RimworldHugsLib/pull/118");

    public static readonly ModRequirement VanillaExpandedFramework = new("oskarpotocki.vanillafactionsexpanded.core",
        "Vanilla Expanded Framework", "https://steamcommunity.com/sharedfiles/filedetails/?id=2023507013");

    public static ModRequirement WorkshopMod(string packageId, string name, long workshopId) =>
        new(packageId, name, $"https://steamcommunity.com/sharedfiles/filedetails/?id={workshopId}");

    private List<CaseResult>? cases;
    private List<ModCase>? modCases;

    /// <summary>Case ID prefix, such as VEF. Every case's ID starts with it.</summary>
    protected abstract string Prefix { get; }

    /// <summary>Package IDs compat must report "Initialized compatibility for".</summary>
    protected abstract string[] CompatFor { get; }

    protected abstract IEnumerable<ModCase> ModCases();

    /// <summary>
    /// Whether the host syncs its mod settings at the join, and how the client answers when its own differ (see
    /// <see cref="MultiplayerSuite.Connect"/>). The join case's evidence holds the comparison.
    /// </summary>
    protected virtual ConfigSync JoinConfigs => ConfigSync.Off;

    /// <summary>Whether the game holds several colonies; the client then joins as a spectator.</summary>
    protected virtual bool Multifaction => false;

    /// <summary>
    /// Waits for what must end before the host's game is hosted, which replaces it. A mod may still work on it in the
    /// background just after the start, soonest seen in a headless run.
    /// </summary>
    protected virtual Task BeforeHostingAsync() => Task.CompletedTask;

    /// <summary>Window types whose open count each peer reports, and the peers must agree on.</summary>
    protected virtual string[] Windows => [];

    // The setup cases, which come first: they get IDs of their own, so the mod's cases keep their tickets' numbers.
    private const int SetupCases = 2;

    private List<ModCase> AllCases => modCases ??= CheckIds(
    [
        new($"{Prefix}-join", JoinConfigs == ConfigSync.Off ? "Host and direct join" : $"Host and direct join, config sync: {JoinConfigs}",
            HostAndJoinAsync),
        new($"{Prefix}-compat", "Multiplayer Compatibility initializes on both peers", CompatInitialized),
        .. ModCases(),
    ]);

    public override List<CaseResult> Cases => cases ??= AllCases.Select(c => new CaseResult(c.Id, c.Name) { NeedsWindow = c.NeedsWindow }).ToList();

    private List<ModCase> CheckIds(List<ModCase> all)
    {
        if (all.FirstOrDefault(c => !c.Id.StartsWith(Prefix, StringComparison.Ordinal)) is { } other)
            throw new InvalidOperationException($"Case {other.Id} of a {Prefix} suite does not start with {Prefix}");
        if (all.GroupBy(c => c.Id).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new InvalidOperationException($"Two {Prefix} cases have the ID {twice.Key}");
        return all;
    }

    /// <summary>
    /// Whether a failed case of the mod is followed by the next one rather than stopping the suite. The client rejoins
    /// in between, so it reloads the host's game and the next case starts from one state on both peers. For suites
    /// whose cases are independent and several of which are expected to fail until compat syncs them.
    /// </summary>
    protected virtual bool ResyncAfterFailure => false;

    public override async Task RunAsync()
    {
        for (var i = 0; i < AllCases.Count; i++)
        {
            if (AllCases[i].BlockedBecause is { } reason)
            {
                Block(i, reason);
                continue;
            }

            try
            {
                await Step(Cases[i].Id, AllCases[i].Run, AllCases[i].Needs);
            }
            // The setup cases set up the session; nothing after them can run without it.
            catch (CaseFailure) when (ResyncAfterFailure && i >= SetupCases && i < (AllCases.Count - 1))
            {
                await ResyncAsync();
            }
        }
    }

    // Reports a case BLOCKED for its own reason, without running it.
    private void Block(int index, string reason)
    {
        var result = Cases[index];
        RunStatus.Current.CaseStarted(result);
        result.Status = "BLOCKED";
        result.Detail = reason;
        RunStatus.Current.CaseEnded();
        Console.WriteLine($"[{index + 1}/{Cases.Count}] {result.Id} {result.Name} ... BLOCKED: {reason}");
    }

    /// <summary>
    /// Warm-joins the client, so the next case starts from a fresh join point, whatever state the failed case left the
    /// client in. A rejoin would replay every command since the last join point, and a command the client sent while the
    /// peers differed need not replay the way it ran: Smart Medicine's tend-spot cancel destroys the spot on the client
    /// alone, and the synced call inside that destroy names a thing the client no longer has. Replaying it desynced the
    /// client, and so can a client's warm cache (RIMW-61); the warm join replays nothing and starts a new client process.
    /// </summary>
    private async Task ResyncAsync()
    {
        Console.WriteLine("Warm-joining the client, so the next case starts from the host's game...");
        await ResyncClientAsync();
    }

    private async Task<JsonNode> HostAndJoinAsync()
    {
        await BeforeHostingAsync();
        return await Connect(JoinConfigs, Multifaction);
    }

    private Task<JsonNode> CompatInitialized()
    {
        var lines = CompatFor.Select(id => "MPCompat :: Initialized compatibility for " + id.ToLowerInvariant()).ToList();
        foreach (var peer in Peers)
            foreach (var line in lines)
                if (!peer.LogContains(line))
                    throw new CaseFailure($"No \"{line}\" on {peer.Role}");
        return Task.FromResult<JsonNode>(new JsonArray(lines.Select(l => (JsonNode)l).ToArray()));
    }

    /// <summary>Spawns player-owned buildings on the host through a synchronized command.</summary>
    protected Task<JsonNode> Spawn(params (string Name, string Def)[] things) => Spawn(false, things);

    /// <summary>Spawns construction frames with all materials delivered.</summary>
    protected Task<JsonNode> SpawnFrames(params (string Name, string Def)[] things) => Spawn(true, things);

    /// <summary>
    /// Spawns construction frames holding <paramref name="materials"/> times their cost. A colonist can fail a
    /// construction, which drops half of the frame's materials and puts a blueprint back, whose frame takes the cost
    /// again: with its cost alone the frame is never rebuilt, and n failures of one frame take about n + 1 times its cost.
    /// A finished frame destroys what it holds beyond its cost.
    /// </summary>
    protected Task<JsonNode> SpawnFrames(int materials, params (string Name, string Def)[] things) =>
        Spawn(true, things, materials: materials);

    /// <summary>Spawns forbidden items.</summary>
    protected Task<JsonNode> SpawnForbidden(params (string Name, string Def)[] things) => Spawn(false, things, forbidden: true);

    /// <summary>Spawns buildings, each with a charged battery next to it; they are powered once the game runs.</summary>
    protected Task<JsonNode> SpawnPowered(params (string Name, string Def)[] things) => Spawn(false, things, powered: true);

    /// <summary>Spawns a building on a floor laid first, for buildings that need one, such as factory floor.</summary>
    protected Task<JsonNode> SpawnOnFloor(string floor, bool powered, params (string Name, string Def)[] things) =>
        Spawn(false, things, powered: powered, floor: floor);

    private async Task<JsonNode> Spawn(bool frame, (string Name, string Def)[] things, bool forbidden = false, bool powered = false,
        string? floor = null, int materials = 1)
    {
        foreach (var (name, def) in things)
            await host.RequestAsync("spawn", "spawned", new JsonObject
            {
                ["name"] = name, ["def"] = def, ["frame"] = frame, ["forbidden"] = forbidden, ["powered"] = powered, ["floor"] = floor,
                ["materials"] = materials,
            }, ct);
        return Arr(await WaitInspect(i => things.All(x => Spawned(i, x.Name))));
    }

    /// <summary>Presses the command a comp keeps in a field.</summary>
    protected Task PressField(Peer peer, string thing, string comp, string field) =>
        peer.RequestAsync("press", "pressed", new JsonObject { ["thing"] = thing, ["comp"] = comp, ["field"] = field }, ct);

    /// <summary>Presses the gizmo labelled with the translation of a key.</summary>
    protected Task PressLabel(Peer peer, string thing, string labelKey) =>
        peer.RequestAsync("press", "pressed", new JsonObject { ["thing"] = thing, ["label_key"] = labelKey }, ct);

    /// <summary>Finishes research projects on both peers.</summary>
    protected async Task<JsonNode> Research(params string[] projects)
    {
        foreach (var project in projects)
            await host.RequestAsync("research", "researched", new JsonObject { ["research"] = new JsonArray(project) }, ct);
        return Arr(await WaitInspect());
    }

    /// <summary>Gives a name to an existing thing on both peers: "colonist", or "apparel" worn by another named thing.</summary>
    protected async Task<JsonNode> Name(string name, string pick, string? of = null)
    {
        await host.RequestAsync("name", "named", new JsonObject { ["name"] = name, ["pick"] = pick, ["of"] = of }, ct);
        return Arr(await WaitInspect(i => i["things"]?[name] is not null));
    }

    /// <summary>Spawns a factionless pawn near the colony on the host, unconscious when downed.</summary>
    protected async Task<JsonNode> SpawnPawn(string name, string kind, bool downed = false)
    {
        await host.RequestAsync("spawn pawn", "spawned", new JsonObject { ["name"] = name, ["kind"] = kind, ["downed"] = downed }, ct);
        return Arr(await WaitInspect(i => Spawned(i, name)));
    }

    /// <summary>
    /// Calls a mod method from the interface of one peer, as its UI would; with chooseOption, also chooses the float
    /// menu option the method returns.
    /// </summary>
    /// <param name="on">A named thing, or "window" for the open window of the type, to call the method on.</param>
    /// <param name="optionKey">With several options, the label key of the one to choose.</param>
    /// <param name="closeWindow">Closes the window afterwards, as its confirm button does.</param>
    protected Task Invoke(Peer peer, string type, string method, string[]? args = null, string? select = null,
        bool newInstance = false, bool chooseOption = false, string? on = null, string? optionKey = null, bool closeWindow = false) =>
        peer.RequestAsync("invoke", "invoked", new JsonObject
        {
            ["type"] = type, ["method"] = method, ["new"] = newInstance, ["select"] = select, ["choose_option"] = chooseOption,
            ["on"] = on, ["option_key"] = optionKey, ["close_window"] = closeWindow,
            ["args"] = new JsonArray((args ?? []).Select(a => (JsonNode)a).ToArray()),
        }, ct);

    /// <summary>
    /// Draws a named thing's gizmo of this type on one peer, in a real OnGUI event, and changes a field of "on"
    /// ("thing" or "comp:Type") while it draws, as its slider or list would.
    /// </summary>
    protected Task<JsonObject> GuiGizmo(Peer peer, string thing, string gizmo, string on, string field, JsonNode value) =>
        GuiRequest(peer, new JsonObject
        {
            ["target"] = "gizmo", ["thing"] = thing, ["gizmo"] = gizmo, ["on"] = on, ["field"] = field, ["value"] = value,
        });

    /// <summary>Changes a field of the open window of this type on one peer while it draws.</summary>
    protected Task<JsonObject> GuiWindow(Peer peer, string window, string field, JsonNode value) =>
        GuiRequest(peer, new JsonObject
        {
            ["target"] = "window", ["window"] = window, ["on"] = "window", ["field"] = field, ["value"] = value,
        });

    /// <summary>
    /// Opens an inspect tab of a named thing on one peer, as a player does, and while "draw" (Type:Method, a method the
    /// tab calls as it draws, such as one row) runs, calls "invoke" (a static Type:Method taking the thing), as the
    /// row's button does when clicked.
    /// </summary>
    protected Task<JsonObject> GuiTabInvokeAsync(Peer peer, string thing, string tab, string draw, string invoke)
    {
        return GuiRequest(peer, new JsonObject
        {
            ["target"] = "tab", ["thing"] = thing, ["tab"] = tab, ["draw"] = draw, ["invoke"] = invoke,
            ["args"] = new JsonArray(thing),
        });
    }

    /// <summary>As GuiTabInvokeAsync, but sets a field of the thing by path while the row draws, as a widget that writes it does.</summary>
    protected Task<JsonObject> GuiTabFieldAsync(Peer peer, string thing, string tab, string draw, string field, JsonNode value)
    {
        return GuiRequest(peer, new JsonObject
        {
            ["target"] = "tab", ["thing"] = thing, ["tab"] = tab, ["draw"] = draw, ["on"] = "thing", ["field"] = field, ["value"] = value,
        });
    }

    /// <summary>
    /// Requests an action that answers once the peer's game has drawn, and is BLOCKED when the game draws nothing. The
    /// action must reset the count that the harness's "gui status" reports. For an action whose request "gui status"
    /// does not know, so that it never reports it as waiting; the harness's WaitDrawn needs that.
    /// </summary>
    protected async Task<JsonObject> DrawnAsync(Peer peer, string action, string phase, JsonObject request)
    {
        RequireDrawing(peer, action);
        try
        {
            return await peer.RequestAsync(action, phase, request, ct);
        }
        catch (TimeoutException)
        {
            var status = await peer.EventAsync("gui status", "gui_status", ct);
            // RimWorld 1.7's engine runs no OnGUI for a window that is not shown.
            if ((int?)status["events"] == 0)
                throw new CaseBlocked($"the {peer.Role} game drew nothing: 0 OnGUI events while '{action}' waited. "
                    + "RimWorld 1.7 draws no UI for a window that is not shown. Keep both game windows visible, the session "
                    + "unlocked and the display on, and run the suite again");
            throw new CaseFailure($"{peer.Role} did not make the change: {status.ToJsonString()}");
        }
    }

    // A headless game never draws, so there is nothing to wait for. A case marked with NeedsWindow does not get here.
    private static void RequireDrawing(Peer peer, string action)
    {
        if (peer.Headless)
        {
            throw new CaseBlocked($"'{action}' waits for the {peer.Role} game to draw, and a headless game draws nothing. "
                + "Run it without --headless");
        }
    }

    /// <summary>
    /// Clears the ground around a named thing on both peers, so a fixture that needs open ground has it on whatever
    /// map the game generated.
    /// </summary>
    protected async Task<JsonNode> ClearAroundAsync(string around, int radius)
    {
        await host.RequestAsync("clear", "cleared", new JsonObject { ["around"] = around, ["radius"] = radius }, ct);
        await BothHaveAsync();
        return Arr(await WaitInspect());
    }

    /// <summary>Reads named things' fields or properties on one peer by path, keyed "thing:path"; see the read action.</summary>
    protected async Task<JsonObject> ReadAsync(Peer peer, (string Thing, string Path)[] reads)
    {
        var request = new JsonObject
        {
            ["reads"] = new JsonArray(reads.Select(r => (JsonNode)new JsonObject { ["thing"] = r.Thing, ["path"] = r.Path }).ToArray()),
        };
        var result = await peer.RequestAsync("read", "read", request, ct);
        return result["values"]!.DeepClone().AsObject();
    }

    /// <summary>The value of a read, as WaitPeersAsync returns it.</summary>
    protected static string? ReadValue(JsonObject report, string thing, string path)
    {
        return (string?)report["reads"]?[thing + ":" + path];
    }

    /// <summary>Sets a named thing's field or property by path on both peers, through a synchronized command.</summary>
    protected async Task SetAsync(string thing, string path, string value)
    {
        await host.RequestAsync("set", "set", new JsonObject { ["thing"] = thing, ["path"] = path, ["value"] = value }, ct);
    }

    /// <summary>Sets a static field by path on each peer, as each player sets their own mod settings.</summary>
    protected async Task SetStaticAsync(string type, string path, string value)
    {
        foreach (var peer in Peers)
        {
            await peer.RequestAsync("set static", "set", new JsonObject { ["type"] = type, ["path"] = path, ["value"] = value }, ct);
        }
    }

    /// <summary>
    /// Uses the controls of a mod's settings window on one peer, one in each draw, then closes it; see the use settings
    /// action; <paramref name="modClass"/> names its Mod class if it has several. BLOCKED when the peer draws nothing. A
    /// request that times out is given up, so the next one can start.
    /// </summary>
    protected async Task<JsonObject> UseSettingsAsync(Peer peer, string mod, (string Control, JsonNode Value)[] steps,
        int idle = 0, bool hold = false, JsonObject? state = null, string? modClass = null, string? window = null)
    {
        var request = new JsonObject
        {
            ["mod"] = mod, ["class"] = modClass, ["window"] = window, ["idle"] = idle, ["hold"] = hold,
            ["steps"] = new JsonArray(steps.Select(s => (JsonNode?)new JsonObject
            {
                ["control"] = s.Control, ["value"] = s.Value.DeepClone(),
            }).ToArray()),
        };
        if (state != null)
        {
            request["state"] = state;
        }

        // The answer belongs to the event it came in; a case adds a copy to its evidence.
        var used = (JsonObject)(await WaitDrawn(peer, "use settings", "settings_used", request, timeoutSeconds: 30,
            status: "give up settings")).DeepClone();
        return (string?)used["missing"] is { } missing
            ? throw new CaseFailure($"The settings window of {mod} drew no control \"{missing}\"", used)
            : used;
    }

    /// <summary>Calls a mod's static method with named things on both peers, through a synchronized command.</summary>
    protected async Task CallAsync(string type, string method, params string[] args)
    {
        var request = new JsonObject
        {
            ["type"] = type, ["method"] = method, ["args"] = new JsonArray(args.Select(a => (JsonNode)a).ToArray()),
        };
        await host.RequestAsync("call", "called", request, ct);
    }

    /// <summary>Sets a dictionary entry of a mod's component to named things on both peers, through a synchronized command.</summary>
    protected async Task PutAsync(string component, string field, string key, string value)
    {
        var request = new JsonObject { ["component"] = component, ["field"] = field, ["key"] = key, ["value"] = value };
        await host.RequestAsync("put", "put", request, ct);
    }

    /// <summary>
    /// Names the free colonist at this index, in thing ID order, on both peers. Returns its load ID, as saved games
    /// refer to it.
    /// </summary>
    protected async Task<string> NameColonistAsync(string name, int index)
    {
        var named = await host.RequestAsync("name colonist", "named", new JsonObject { ["name"] = name, ["index"] = index }, ct);
        return "Thing_" + (string?)named["def"] + (int)named["id"]!;
    }

    /// <summary>Puts a minified building into a named pawn's inventory on both peers.</summary>
    protected async Task GiveMinifiedAsync(string to, string def)
    {
        await host.RequestAsync("give minified", "given", new JsonObject { ["to"] = to, ["def"] = def }, ct);
    }

    /// <summary>Chooses an option of a named thing's gizmo's right-click menu on one peer, by the option's label key.</summary>
    protected async Task GizmoOptionAsync(Peer peer, string thing, string gizmo, string optionKey)
    {
        var request = new JsonObject { ["thing"] = thing, ["gizmo"] = gizmo, ["option_key"] = optionKey };
        await peer.RequestAsync("gizmo option", "gizmo_option", request, ct);
    }

    // TODO RIMW-295: suites move to RunAndStopAsync, which waits and pauses in one request.
    /// <summary>
    /// Runs the game at normal speed until the condition holds on the host's state report, then pauses. The peers are
    /// compared once paused, with WaitPeersAsync: while the game runs the client is a few ticks behind.
    /// </summary>
    protected async Task<JsonObject> RunUntilStateAsync(JsonObject state, Func<JsonObject, bool> condition, int timeoutSeconds = 120)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        var looks = new Looks();
        await host.InvokeAsync("resume", ct);
        try
        {
            while (true)
            {
                var report = await host.RequestAsync("state", "state", (JsonObject)state.DeepClone(), ct);
                if (condition(report))
                {
                    return report;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    throw new CaseFailure("The host's state did not reach the condition: " + report.ToJsonString());
                }

                await looks.NextAsync(ct);
            }
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }
    }

    /// <summary>
    /// Runs the game until it pauses itself, as soon as a condition of the test mod's run until action holds on the host. For
    /// a case that acts on something while it still goes on: the pause of <see cref="RunUntilStateAsync"/> is a request after
    /// the one that saw the condition, and by then a drive or a flight can be over. With "within" the wait also fails after
    /// that many ticks.
    /// </summary>
    private async Task RunUntilStoppedAsync(string until, JsonObject? with = null, string speed = "Normal", int timeoutSeconds = 180)
    {
        var request = with ?? [];
        request["until"] = until;
        request["speed"] = speed;
        try
        {
            var stopped = await host.RequestAsync("run until", "run_stopped", request, ct, timeoutSeconds);
            if ((bool?)stopped["late"] == true)
            {
                await WaitPair(p => p.All(MultiplayerAcceptance.Paused));
                throw new CaseFailure($"The game did not reach this in {request["within"]} ticks: {request.ToJsonString()}");
            }
        }
        catch (TimeoutException)
        {
            await host.RequestAsync("run until", "run_stopped", new JsonObject { ["until"] = "nothing" }, ct);
            // A desync also stops the game; the failure then names it.
            await WaitPair();
            throw new CaseFailure($"The game did not reach this in {timeoutSeconds} s: {request.ToJsonString()}");
        }

        await WaitPair(p => p.All(MultiplayerAcceptance.Paused));
    }

    // Set while a case runs in WithOrdinaryPauseAsync.
    private bool ordinaryPause;

    /// <summary>
    /// Runs the paused game until a condition of the test mod's holds, one of its <c>ExactConditions</c>, and both games stop
    /// themselves at the same tick, at the end of that step: at most 14 ticks late at Ultrafast, 5 at Superfast and none at
    /// Normal. It fails after "within" ticks, 10,000 without it. A case that needs something to be still going on names a
    /// slower speed than Ultrafast when 14 ticks are too many. In <see cref="WithOrdinaryPauseAsync"/> it is the ordinary
    /// pause, at Normal unless the wait names a speed.
    /// </summary>
    protected async Task RunAndStopAsync(string until, JsonObject? with = null, string? speed = null, int timeoutSeconds = 300)
    {
        if (ordinaryPause)
        {
            await RunUntilStoppedAsync(until, with, speed ?? "Normal", timeoutSeconds);
            return;
        }

        // Multiplayer sends nothing from a game that is loading, such as the world after a button of a caravan or a new map,
        // and both games have to send their part of the wait.
        await WaitPair(p => p.All(v => !(bool)v["loading"]!));
        await RunUntilExactAsync(until, with, speed ?? "Ultrafast", timeoutSeconds);
    }

    /// <summary>
    /// Runs a case with the ordinary pause throughout. For the cases about joining: they pause as players do, through the
    /// server, before somebody joins and after it.
    /// </summary>
    protected async Task<JsonNode> WithOrdinaryPauseAsync(Func<Task<JsonNode>> run)
    {
        ordinaryPause = true;
        try
        {
            return await run();
        }
        finally
        {
            ordinaryPause = false;
        }
    }

    /// <summary>
    /// The tick of a map's own clock, or of the first map's without an ID. What a mod or the test mod notes in the game's
    /// tick has the time of this clock. With async time the "game_tick" of a snapshot and the "tick" of a state report can
    /// be the world's, which runs ahead while a fight holds the map at normal speed.
    /// </summary>
    protected static int MapTick(JsonObject snapshot, int? map = null)
    {
        var maps = snapshot["maps"]!.AsArray();
        return (int)(map == null ? maps[0] : maps.Single(m => (int)m!["id"]! == map))!["ticks"]!;
    }

    /// <summary>The <see cref="MapTick"/> of the host's game now, for a step that starts in the paused game.</summary>
    protected async Task<int> MapTickAsync()
    {
        return MapTick(await host.SnapshotAsync(ct));
    }

    // How long a worker may take to its next ingredient search, in ticks.
    private const int BillWorkTicks = 10800;

    /// <summary>
    /// A step of a bill case, taken with the game paused: each peer's log from now, host first, and the map's tick.
    /// Only searches at or after the tick count, so nothing logged before the step can stand in for a search after it.
    /// </summary>
    protected async Task<(LogTail[] Tails, int Tick)> BillSearchCheckpointAsync()
    {
        LogTail[] tails = [new LogTail(host.LogPath), new LogTail(client.LogPath)];
        return (tails, await MapTickAsync());
    }

    /// <summary>
    /// Runs the paused game until the worker's first ingredient search since the step that found ingredients and that the
    /// game tick or a command ran, not a player's interface; a search a paused command runs counts too. Returns the host's
    /// bill_search event, then the client's (see <see cref="BillSearches"/>). Reading the search itself, rather than the
    /// worker's job once the game pauses, keeps what a case judges the same however far the game runs before it pauses.
    /// Two picks that differ are returned also when a desync stopped the game, as the picks say more.
    /// </summary>
    protected async Task<JsonObject[]> NextBillSearchAsync((LogTail[] Tails, int Tick) step, string worker)
    {
        Exception? stopped = null;
        try
        {
            await RunAndStopAsync("bill search", new JsonObject
            {
                ["pawn"] = worker, ["since"] = step.Tick, ["within"] = BillWorkTicks,
            });
            // At the same tick, so the client has made the host's searches too.
            await WaitPeersAsync([], []);
        }
        catch (Exception e) when (e is CaseFailure or TimeoutException)
        {
            stopped = e;
        }

        var found = step.Tails.Select(t => BillSearches.First(t.ReadNewLines(), worker, step.Tick)).ToArray();
        if (found is [{ } onHost, { } onClient]
            && (stopped == null || BillSearches.Pick(onHost) != BillSearches.Pick(onClient)))
        {
            return [onHost, onClient];
        }

        throw new CaseFailure($"{stopped?.Message ?? "The game stopped"}; {worker}'s first search: host "
            + $"{found[0]?.ToJsonString() ?? "none"}, client {found[1]?.ToJsonString() ?? "none"}",
            (stopped as CaseFailure)?.Evidence);
    }

    /// <summary>A component's saved XML in a state report, from every map, the game and the world.</summary>
    protected static string SavedComponent(JsonObject state, string component)
    {
        var found = state["components"]?[component]?.AsObject();
        return found == null ? "" : string.Join("\n", found.Select(f => (string?)f.Value));
    }

    /// <summary>
    /// Waits until both games have run every command that the host has run by now. The host answers a request such as a
    /// layout or a new map once it has run it itself, and the client runs it a moment later: until then the client still has
    /// what the case before left, and must not be asked to do something with the new things.
    /// </summary>
    protected async Task BothHaveAsync(int timeoutSeconds = 60)
    {
        // A command runs at the same timer in every game, also in a paused one, and the timer stands still in a long event.
        var ran = (int)(await host.SnapshotAsync(ct))["timer"]!;
        await WaitPair(p => p.All(v => (int)v["timer"]! > ran), timeoutSeconds);
    }

    /// <summary>
    /// Waits until both peers are healthy and report the same state groups (the harness's state action; null for
    /// none) and the same reads, and the condition holds on the host's report. A difference that outlasts the
    /// timeout fails with each entry that differs. Returns the host's report, then the client's.
    /// </summary>
    protected async Task<JsonObject[]> WaitPeersAsync(JsonObject? state, (string Thing, string Path)[] reads,
        Func<JsonObject, bool>? condition = null, int timeoutSeconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        var looks = new Looks();
        while (true)
        {
            await WaitPair(timeoutSeconds: timeoutSeconds);
            var pair = new JsonObject[2];
            for (var i = 0; i < 2; i++)
            {
                var peer = i == 0 ? host : client;
                pair[i] = new JsonObject
                {
                    ["state"] = state == null ? null : (await peer.RequestAsync("state", "state", (JsonObject)state.DeepClone(), ct)).DeepClone(),
                    ["reads"] = reads.Length == 0 ? null : await ReadAsync(peer, reads),
                };
            }

            var differences = Acceptance.Differences(pair[0], pair[1], host.Role, client.Role);
            string last;
            if (differences.Count > 0)
            {
                last = "peers differ: " + string.Join("; ", differences.Take(10));
            }
            else if (condition == null || condition(pair[0]))
            {
                return pair;
            }
            else
            {
                last = "condition not met: " + pair[0].ToJsonString();
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new CaseFailure("Peers did not agree: " + last);
            }

            await looks.NextAsync(ct);
        }
    }

    /// <summary>Uses a designator from one peer, on a named thing's cell or on the first cell it accepts.</summary>
    protected Task Designate(Peer peer, string type, JsonObject? fields = null, string? at = null) =>
        peer.RequestAsync("designate", "designated", new JsonObject { ["type"] = type, ["fields"] = fields ?? [], ["at"] = at }, ct);

    // TODO RIMW-295: suites move to RunAndStopAsync, which waits and pauses in one request.
    /// <summary>Runs the game at normal speed until the condition holds on both peers, then pauses.</summary>
    protected async Task<JsonObject[]> RunUntil(Func<JsonObject, bool> condition, string[]? count = null, int timeoutSeconds = 120)
    {
        await host.InvokeAsync("resume", ct);
        try
        {
            return await WaitInspect(condition, count, timeoutSeconds, allowRunning: true);
        }
        finally
        {
            await host.InvokeAsync("pause", ct);
        }
    }

    // TODO RIMW-295: suites move to RunAndStopAsync, which waits and pauses in one request.
    /// <summary>As RunUntil, with the condition on the named things' saved XML.</summary>
    protected Task<JsonObject[]> RunUntilThings(Func<Dictionary<string, XElement>, bool> condition, int timeoutSeconds = 120) =>
        RunUntil(i => condition(Saved(i)), timeoutSeconds: timeoutSeconds);

    /// <summary>
    /// Waits until both peers are healthy and report identical named things, thing counts, areas and designations,
    /// and the condition holds on the host's report. While the game runs, the two reports are taken at different
    /// ticks, so only the condition is checked; the paused state is compared afterwards.
    /// </summary>
    protected async Task<JsonObject[]> WaitInspect(Func<JsonObject, bool>? condition = null, string[]? count = null,
        int timeoutSeconds = 60, bool allowRunning = false)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        var looks = new Looks();
        var request = new JsonObject
        {
            ["count"] = new JsonArray((count ?? []).Select(c => (JsonNode)c).ToArray()),
            ["windows"] = new JsonArray(Windows.Select(w => (JsonNode)w).ToArray()),
        };
        while (true)
        {
            if (!allowRunning) await WaitPair(timeoutSeconds: timeoutSeconds);
            var pair = new[]
            {
                await host.RequestAsync("inspect", "inspected", request, ct), await client.RequestAsync("inspect", "inspected", request, ct),
            };
            string last;
            if (!allowRunning && !JsonNode.DeepEquals(pair[0], pair[1]))
                last = "peers differ: " + Differences(pair[0], pair[1]);
            else if (condition == null || condition(pair[0]) && (!allowRunning || condition(pair[1])))
                return pair;
            else
                last = "condition not met: " + Summary(pair[0]);
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException("Peers did not converge: " + last);
            await looks.NextAsync(ct);
        }
    }

    /// <summary>As WaitInspect, with the condition on the named things' saved XML.</summary>
    protected Task<JsonObject[]> WaitThings(Func<Dictionary<string, XElement>, bool>? condition = null, int timeoutSeconds = 60) =>
        WaitInspect(condition == null ? null : i => condition(Saved(i)), timeoutSeconds: timeoutSeconds);

    protected static bool Spawned(JsonObject inspected, string name) => (bool?)inspected["things"]?[name]?["spawned"] == true;

    /// <summary>A named thing's cell in an inspect, from its saved XML.</summary>
    protected static (int X, int Z)? Pos(JsonNode? inspected, string name)
    {
        var saved = (string?)inspected?["things"]?[name]?["saved"];
        var match = saved == null ? null : System.Text.RegularExpressions.Regex.Match(saved, @"<pos>\((-?\d+), -?\d+, (-?\d+)\)</pos>");
        return match is { Success: true } ? (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value)) : null;
    }

    protected static int Count(JsonObject inspected, string group, string key) => (int?)inspected[group]?[key] ?? 0;

    /// <summary>A named pawn's hair, hair colour and beard.</summary>
    protected static string? Style(JsonObject inspected, string name) => (string?)inspected["things"]?[name]?["style"];

    /// <summary>The named things' saved XML, once both peers agree on it.</summary>
    protected async Task<Dictionary<string, XElement>> Things() => Saved((await WaitThings())[0]);

    /// <summary>Saves and reloads through Multiplayer's join point; the given saved values must survive.</summary>
    protected async Task<JsonNode> SaveReloadKeeps(params (string Thing, string Element)[] values)
    {
        var before = await WaitThings();
        await host.InvokeAsync("pause", ct);
        await Both(p => p.EventAsync("arm reload", "reload_armed", ct));
        await host.InvokeAsync("save reload", ct);
        await WaitPair(p => p.All(v => (bool?)v["reload_reconstructed"] == true), 90);
        var after = await WaitThings();
        var (b, a) = (Saved(before[0]), Saved(after[0]));
        foreach (var (thing, element) in values)
            if (Value(b[thing], element) != Value(a[thing], element))
                throw new CaseFailure($"Save/reload changed {thing} {element}: {Value(b[thing], element)} -> {Value(a[thing], element)}");
        return new JsonObject { ["before"] = Arr(before), ["after"] = Arr(after) };
    }

    /// <summary>The first saved element with this name, anywhere in the thing; null when absent.</summary>
    protected static string? Value(XElement saved, string element) =>
        saved.Descendants().FirstOrDefault(e => e.Name.LocalName == element)?.Value;

    private static Dictionary<string, XElement> Saved(JsonObject inspected) =>
        inspected["things"]!.AsObject()
            .Where(p => (bool?)p.Value!["spawned"] == true && p.Value["saved"] is not null)
            .ToDictionary(p => p.Key, p => XElement.Parse((string)p.Value!["saved"]!));

    // Also things that are not spawned, such as worn apparel.
    private static Dictionary<string, XElement> SavedAll(JsonObject inspected)
    {
        return inspected["things"]!.AsObject()
            .Where(p => p.Value!["saved"] is not null)
            .ToDictionary(p => p.Key, p => XElement.Parse((string)p.Value!["saved"]!));
    }

    // The saved XML is long; name what differs rather than print it.
    private static string Differences(JsonObject host, JsonObject client)
    {
        var parts = new List<string>();
        foreach (var group in new[] { "counts", "areas", "designations", "windows" })
            if (!JsonNode.DeepEquals(host[group], client[group]))
                parts.Add($"{group} host {host[group]?.ToJsonString()} client {client[group]?.ToJsonString()}");
        var (h, c) = (SavedAll(host), SavedAll(client));
        foreach (var n in h.Keys.Union(c.Keys).Order())
        {
            if (!h.TryGetValue(n, out var hx) || !c.TryGetValue(n, out var cx)) { parts.Add($"{n} exists on one peer only"); continue; }
            // Leaf elements of both, so an element saved on one peer only is named too.
            var diffs = hx.Descendants().Concat(cx.Descendants()).Where(e => !e.HasElements).Select(e => e.Name.LocalName).Distinct()
                .Select(name => (LocalName: name, Host: Value(hx, name), Client: Value(cx, name)))
                .Where(d => d.Host != d.Client).Take(5).Select(d => $"{d.LocalName} host {d.Host} client {d.Client}").ToList();
            if (diffs.Count > 0 || !XNode.DeepEquals(hx, cx)) parts.Add($"{n}: " + string.Join(", ", diffs.DefaultIfEmpty("saved XML differs")));
        }
        foreach (var n in host["things"]!.AsObject().Select(p => p.Key))
        {
            if (!JsonNode.DeepEquals(host["things"]![n]!["spawned"], client["things"]?[n]?["spawned"]))
                parts.Add($"{n} spawned on one peer only");
            if (Style(host, n) != Style(client, n))
                parts.Add($"{n} style host {Style(host, n)} client {Style(client, n)}");
        }
        return parts.Count == 0 ? "reports differ" : string.Join("; ", parts);
    }

    private static string Summary(JsonObject inspected)
    {
        var text = $"tick {inspected["tick"]}, colonists {inspected["colonists"]?.ToJsonString()}; "
            + string.Join("; ", Saved(inspected).Select(p => $"{p.Key}: {Shorten(p.Value)}"))
            + $" counts {inspected["counts"]?.ToJsonString()} areas {inspected["areas"]?.ToJsonString()} designations {inspected["designations"]?.ToJsonString()}"
            + $" windows {inspected["windows"]?.ToJsonString()} styles "
            + string.Join(", ", inspected["things"]!.AsObject().Where(p => p.Value?["style"] != null).Select(p => $"{p.Key}: {p.Value!["style"]}"));
        return text.Length > 1200 ? text[..1200] + "…" : text;
    }

    private static string Shorten(XElement saved)
    {
        var text = string.Join(" ", saved.Descendants().Where(e => !e.HasElements).Select(e => $"{e.Name.LocalName}={e.Value}"));
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}
