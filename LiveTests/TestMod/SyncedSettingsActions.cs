using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using Multiplayer.Client.Factions;
using RimWorld;
using UnityEngine;
using Verse;

namespace LiveTests;

// A mod's settings window used as a player uses it, for settings compat makes part of the game: it changes a control
// while the window draws, which is where compat looks for changes. The harness's own setting action writes the field
// before the window opens.
public static partial class Actions
{
    // How many times the window may draw before the request gives up on a control it never drew.
    private const int ControlDraws = 300;

    // A player colony that exists only for SettingsColonies: it is in no faction list, so it changes nothing else.
    private const int OtherColony = 990000121;

    private static readonly Queue<(string Control, JsonElement Value)> ControlSteps = new();
    private static readonly List<object> ControlsUsed = [];
    private static Window controlWindow;
    private static string controlRequestId;
    private static bool controlsHooked, controlUsedThisDraw, controlWindowDrawing;
    private static JsonElement? controlCloseState;
    private static int slidersDrawn;
    private static int controlDrawsLeft, controlIdleDraws, controlDraws;

    private static void RegisterSyncedSettings()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SettingsColonies));
        StateGroups["settings_colonies"] = _ => colonyReads.ToArray();
        // Patched before anything calls them, so that no caller can have them inlined.
        var synced = AccessTools.TypeByName("Multiplayer.Compat.SyncedModSettings");
        if (synced != null)
        {
            GuiHarmony.Patch(AccessTools.Method(synced, "IsMouseHeld"),
                postfix: new HarmonyMethod(typeof(Actions), nameof(HoldMouse)));
            GuiHarmony.Patch(AccessTools.Method(synced, "ChangeSettings"),
                postfix: new HarmonyMethod(typeof(Actions), nameof(CountSettingsCommand)));
            GuiHarmony.Patch(AccessTools.Method(synced, "ChangeSharedSettings"),
                postfix: new HarmonyMethod(typeof(Actions), nameof(CountSettingsCommand)));
        }

        StateGroups["messages"] = _ => LiveMessages().Select(m => m.text).ToArray();
    }

    // The messages the game shows at the top left now.
    private static readonly AccessTools.FieldRef<List<Message>> LiveMessages =
        AccessTools.StaticFieldRefAccess<List<Message>>(AccessTools.Field(typeof(Messages), "liveMessages"));

    private static bool mouseHeld;
    private static int settingsCommands;

    // The mouse button cannot be pressed from here, so compat is told it is held while a request drags a slider.
    private static void HoldMouse(ref bool __result)
    {
        __result |= mouseHeld;
    }

    // The method also runs, and is skipped, on the peer that sends the command.
    private static void CountSettingsCommand()
    {
        if (Multiplayer.Client.Multiplayer.ExecutingCmds)
        {
            settingsCommands++;
        }
    }

    /// <summary>How many changes to synced settings have run on this peer since its game started.</summary>
    [DebugAction(Category, "Live: settings commands", allowedGameStates = AllowedGameStates.Playing)]
    public static void SettingsCommands()
    {
        Emit("settings_commands", new { count = settingsCommands });
    }

    // What the last SettingsColonies read on this peer.
    private static List<string> colonyReads = [];

    /// <summary>
    /// Changes the settings compat keeps for "mod" for this player's colony, "values" by setting name, with the command
    /// its settings window sends; with "shared", those it keeps for the whole game.
    /// </summary>
    [DebugAction(Category, "Live: colony settings", allowedGameStates = AllowedGameStates.Playing)]
    public static void ColonySettings()
    {
        RequireInterface("Send the change from the interface, like the settings window");
        var request = Request();
        var values = request.GetProperty("values").EnumerateObject().ToList();
        var command = Flag(request, "shared") ? "ChangeSharedSettings" : "ChangeSettings";
        AccessTools.Method("Multiplayer.Compat.SyncedModSettings:" + command).Invoke(null,
        [
            Str(request, "mod"), values.Select(v => v.Name).ToArray(),
            values.Select(v => v.Value.GetString()).ToArray(), "test",
        ]);
        Emit("colony_settings", new { });
    }

    /// <summary>
    /// Opens the settings window of "mod" (a package ID) on this peer, uses its controls and closes it. "class" is the
    /// full name of its Mod class, for a mod with several, and "window" a name in SettingsWindows, for settings in another
    /// window. "steps" lists what to do, one step in each draw: "control" is the start of a control's label, or "slider 3"
    /// for the third slider the window draws, for one without a label, and "value" what it gives the window, a bool for a
    /// checkbox, a number for a slider and true for a radio button. "field Size" types a number into the field whose whole
    /// label, drawn just before it, is Size. With the value true, "tab General" opens the tab with that label, "row Lake"
    /// clicks a table's row by its whole label, "button Reset" clicks the button whose label starts so, "dialog" answers a
    /// message box with its first button, and "menu Low" chooses that option of an open menu.
    /// "idle" is how many more times the window then draws untouched, and with "hold" the mouse button counts as held until
    /// the window closes, as in a slider's drag. "state" is a state request, answered as "at_close" right after the window
    /// closed, before any command it sent can run. For example {"mod": "author.mymod", "steps":
    /// [{"control": "Fast mode", "value": true}], "idle": 5}.
    /// </summary>
    [DebugAction(Category, "Live: use settings", allowedGameStates = AllowedGameStates.Playing)]
    public static void UseSettings()
    {
        RequireInterface("Change settings from the interface, like a player");
        Require(controlWindow == null && settingWindow == null, "A settings window is still open");
        var request = Request();
        var name = Str(request, "class");
        var other = Str(request, "window");
        var mod = other != null ? null : name == null ? ModHandle(Str(request, "mod")) : LoadedModManager.GetMod(AccessTools.TypeByName(name));
        Require(mod != null || other != null, $"No loaded mod has the Mod class {name}");
        ControlSteps.Clear();
        ControlsUsed.Clear();
        foreach (var step in request.GetProperty("steps").EnumerateArray())
        {
            ControlSteps.Enqueue((Str(step, "control"), step.GetProperty("value")));
        }

        controlCloseState = request.TryGetProperty("state", out var state) ? state : null;
        controlIdleDraws = request.TryGetProperty("idle", out var idle) ? idle.GetInt32() : 0;
        controlDrawsLeft = ControlDraws;
        controlDraws = 0;
        mouseHeld = Flag(request, "hold");
        HookControls();
        // Counts what the game draws from here on, for the give up settings action.
        HookGui();
        guiEvents = 0;
        lastGuiError = null;
        controlRequestId = RequestId;
        controlWindow = other == null ? new Dialog_ModSettings(mod) : SettingsWindows[other](request);
        Find.WindowStack.Add(controlWindow);
    }

    /// <summary>
    /// Gives up the use settings request that has not been answered, if there is one: closes its window and drops the
    /// steps left, so that the next request can start. Needs nothing to be drawn. Answers as the gui status action does,
    /// with the OnGUI events since the request, and with how often its window was drawn and the control it waited for.
    /// </summary>
    [DebugAction(Category, "Live: give up settings", allowedGameStates = AllowedGameStates.Invalid)]
    public static void GiveUpSettings()
    {
        var window = controlWindow;
        var next = ControlSteps.Count > 0 ? ControlSteps.Peek().Control : null;
        controlWindow = null;
        controlWindowDrawing = false;
        controlCloseState = null;
        ControlSteps.Clear();
        window?.Close(doCloseSound: false);
        mouseHeld = false;
        Emit("gui_status", new
        {
            events = guiEvents, error = lastGuiError, waiting = window != null, draws = controlDraws,
            used = ControlsUsed.ToArray(), next,
        });
    }

    private static void HookControls()
    {
        if (controlsHooked)
        {
            return;
        }

        GuiHarmony.Patch(AccessTools.Method(typeof(Dialog_ModSettings), nameof(Dialog_ModSettings.DoWindowContents)),
            prefix: new HarmonyMethod(typeof(Actions), nameof(ControlWindowDrawing)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(ControlWindowDrawn)));
        GuiHarmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.CheckboxLabeled)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(UseCheckbox)));
        GuiHarmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.RadioButtonLabeled)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(UseRadioButton)));
        GuiHarmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.HorizontalSlider),
            [
                typeof(Rect), typeof(float), typeof(float), typeof(float), typeof(bool), typeof(string), typeof(string),
                typeof(string), typeof(float),
            ]),
            postfix: new HarmonyMethod(typeof(Actions), nameof(UseNumberedSlider)));
        GuiHarmony.Patch(AccessTools.Method(typeof(Listing_Standard), nameof(Listing_Standard.SliderLabeled)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(UseSlider)));
        GuiHarmony.Patch(AccessTools.Method(typeof(TabRecord), nameof(TabRecord.Draw)),
            prefix: new HarmonyMethod(typeof(Actions), nameof(UseTab)));
        GuiHarmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.Label), [typeof(Rect), typeof(string)]),
            postfix: new HarmonyMethod(typeof(Actions), nameof(RememberLabel)));
        GuiHarmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonInvisible)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(UseRow)));
        GuiHarmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonText),
            [typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?)]),
            postfix: new HarmonyMethod(typeof(Actions), nameof(UseButton)));
        GuiHarmony.Patch(AccessTools.FirstMethod(typeof(Widgets), m => m.Name == nameof(Widgets.TextFieldNumeric))
                .MakeGenericMethod(typeof(float)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(UseNumberField)));
        controlsHooked = true;
    }

    // Windows other than the game's own that change a mod's settings, by the name a request gives as "window".
    private static readonly Dictionary<string, Func<JsonElement, Window>> SettingsWindows = new();
    private static readonly HashSet<Type> HookedWindows = [];

    // What such a window calls the row it is drawing, for rows whose buttons have no label of their own.
    private static string settingRow;

    // Lets the steps of a request use the controls of this window.
    private static void HookSettingsWindow(Type type)
    {
        if (HookedWindows.Add(type))
        {
            // First, so that a message box or a menu is answered before compat looks at the window, as in the game.
            GuiHarmony.Patch(AccessTools.Method(type, nameof(Window.DoWindowContents)),
                prefix: new HarmonyMethod(typeof(Actions), nameof(ControlWindowDrawing)) { priority = Priority.First },
                postfix: new HarmonyMethod(typeof(Actions), nameof(ControlWindowDrawn)));
        }
    }

    private static void ControlWindowDrawing(Window __instance)
    {
        controlWindowDrawing = ReferenceEquals(__instance, controlWindow);
        controlUsedThisDraw = false;
        slidersDrawn = 0;
        lastLabel = null;
        settingRow = null;
        AnswerDialog();
    }

    // The label drawn last: a table's row draws its label, then an invisible button over it.
    private static string lastLabel;

    private static void RememberLabel(string label)
    {
        if (controlWindowDrawing)
        {
            lastLabel = label;
        }
    }

    private static void UseTab(TabRecord __instance)
    {
        if (TakeStep("tab " + __instance.label, out _, whole: true))
        {
            ControlsUsed.Add(new { control = "tab " + __instance.label });
            __instance.clickedAction();
        }
    }

    private static void UseRow(ref bool __result)
    {
        if (lastLabel != null && TakeStep("row " + lastLabel, out _, whole: true))
        {
            ControlsUsed.Add(new { control = "row " + lastLabel });
            __result = true;
        }
    }

    private static void UseButton(string label, ref bool __result)
    {
        if (TakeStep("button " + label, out _))
        {
            ControlsUsed.Add(new { control = "button " + label });
            __result = true;
        }
        else if (settingRow != null && TakeStep($"{settingRow} {label}", out _, whole: true))
        {
            ControlsUsed.Add(new { control = $"{settingRow} {label}" });
            __result = true;
        }
    }

    // The text goes with the number, as when a player has typed all of it.
    private static void UseNumberField(ref float val, ref string buffer)
    {
        if (lastLabel != null && TakeStep("field " + lastLabel, out var value, whole: true))
        {
            ControlsUsed.Add(new { control = "field " + lastLabel, before = val, after = value.GetSingle() });
            val = value.GetSingle();
            buffer = val.ToString();
        }
    }

    private static void AnswerDialog()
    {
        var dialog = Find.WindowStack.WindowOfType<Dialog_MessageBox>();
        if (dialog != null && TakeStep("dialog", out _, whole: true))
        {
            ControlsUsed.Add(new { control = "dialog", text = dialog.text.ToString() });
            dialog.Close(doCloseSound: false);
            dialog.buttonAAction?.Invoke();
        }

        if (Find.WindowStack.WindowOfType<FloatMenu>() is { } menu)
        {
            foreach (var option in (List<FloatMenuOption>)ReadPath(menu, "options"))
            {
                if (TakeStep("menu " + option.Label, out _, whole: true))
                {
                    ControlsUsed.Add(new { control = "menu " + option.Label });
                    option.Chosen(false, menu);
                    menu.Close(doCloseSound: false);
                    break;
                }
            }
        }
    }

    private static void UseNumberedSlider(ref float __result)
    {
        if (controlWindowDrawing)
        {
            slidersDrawn++;
            UseSlider($"slider {slidersDrawn}", ref __result);
        }
    }

    private static void UseCheckbox(string label, ref bool checkOn)
    {
        if (TakeStep(label, out var value))
        {
            ControlsUsed.Add(new { control = label, before = checkOn, after = value.GetBoolean() });
            checkOn = value.GetBoolean();
        }
    }

    private static void UseRadioButton(string __1, bool __2, ref bool __result)
    {
        if (TakeStep(__1, out var value))
        {
            ControlsUsed.Add(new { control = __1, before = __2, after = value.GetBoolean() });
            __result = value.GetBoolean();
        }
    }

    private static void UseSlider(string label, ref float __result)
    {
        if (TakeStep(label, out var value))
        {
            ControlsUsed.Add(new { control = label, before = __result, after = value.GetSingle() });
            __result = value.GetSingle();
        }
    }

    // One step in each draw, so that the mod and compat see every change on its own.
    private static bool TakeStep(string label, out JsonElement value, bool whole = false)
    {
        value = default;
        if (!controlWindowDrawing || controlUsedThisDraw || ControlSteps.Count == 0 || label == null
            || !label.StartsWith(ControlSteps.Peek().Control, StringComparison.Ordinal)
            || (whole && label != ControlSteps.Peek().Control))
        {
            return false;
        }

        value = ControlSteps.Dequeue().Value;
        controlUsedThisDraw = true;
        return true;
    }

    private static void ControlWindowDrawn(Window __instance)
    {
        if (!ReferenceEquals(__instance, controlWindow))
        {
            return;
        }

        controlWindowDrawing = false;
        controlDraws++;
        controlDrawsLeft--;
        string missing = null;
        if (ControlSteps.Count > 0)
        {
            if (controlDrawsLeft > 0)
            {
                return;
            }

            missing = ControlSteps.Peek().Control;
        }
        else if (!controlUsedThisDraw && controlIdleDraws-- > 0)
        {
            return;
        }
        else if (controlUsedThisDraw && __instance.IsOpen)
        {
            // Close in a later draw, as a player does.
            return;
        }

        var window = controlWindow;
        controlWindow = null;
        if (window.IsOpen)
        {
            window.Close(doCloseSound: false);
        }

        mouseHeld = false;
        Emit("settings_used", new
        {
            used = ControlsUsed.ToArray(), draws = controlDraws, missing,
            at_close = controlCloseState is { } state ? StateOf(state) : null,
        }, controlRequestId);
    }

    /// <summary>
    /// On every peer, gives a second colony of its own values for the settings compat keeps for "mod", "values" by
    /// setting name, and switches from this colony to the other and back the ways Multiplayer does, nested. Reports in
    /// each colony the values of the static fields of "settings" (a type), or of the def fields "defs", which the mod
    /// derives from the settings, and what a switch costs. A def field is "RecipeDef/Make_Stew.workAmount"; a number in
    /// the path is an index in a list.
    /// </summary>
    [DebugAction(Category, "Live: settings colonies", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SettingsColoniesRequest()
    {
        var request = Request();
        var values = request.GetProperty("values").EnumerateObject().ToList();
        var defs = request.TryGetProperty("defs", out var list)
            ? list.EnumerateArray().Select(d => d.GetString()).ToArray()
            : new string[0];
        SettingsColonies(Str(request, "mod"), Str(request, "settings"), defs, values.Select(v => v.Name).ToArray(),
            values.Select(v => v.Value.GetString()).ToArray());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SettingsColonies(string mod, string settings, string[] defs, string[] names, string[] values)
    {
        RequireSynchronized("Both peers must give the colony its settings");
        var type = settings == null ? null : AccessTools.TypeByName(settings);
        Require(settings == null || type != null, $"No type {settings}; is its mod loaded?");
        var fields = type == null ? [] : names.Select(n => AccessTools.DeclaredField(type, n)).ToArray();
        string Read() => string.Join(", ", fields.Select(f => $"{f.Name}={f.GetValue(null)}")
            .Concat(defs.Select(d => $"{d.Substring(d.IndexOf('/') + 1)}={ReadDefField(d)}")));

        var own = Find.FactionManager.OfPlayer;
        var other = new Faction { loadID = OtherColony, def = own.def };
        var reads = new List<string> { "own: " + Read() };

        // The full switch a pawn's tick makes.
        FactionExtensions.PushFaction(null, other);
        try
        {
            reads.Add("other, before its change: " + Read());
            // What the command does when a player of the other colony sends it.
            AccessTools.Method("Multiplayer.Compat.SyncedModSettings:ChangeSettings")
                .Invoke(null, [mod, names, values, "test"]);
            reads.Add("other: " + Read());
            FactionExtensions.PushFaction(null, own);
            reads.Add("own, nested: " + Read());
            FactionExtensions.PopFaction();
            reads.Add("other again: " + Read());
        }
        finally
        {
            FactionExtensions.PopFaction();
        }

        reads.Add("own again: " + Read());

        // The switch made while a new colony is created, which changes only the player faction.
        FactionContext.Push(other);
        reads.Add("other, raw: " + Read());
        FactionContext.Pop();
        reads.Add("own, after raw: " + Read());

        colonyReads = reads;

        const int rounds = 100000;
        MeasureSwitches(other, 1000);
        var (different, allocated) = MeasureSwitches(other, rounds);
        var (same, sameAllocated) = MeasureSwitches(own, rounds);
        Emit("settings_colonies", new
        {
            reads, rounds, different_ns = different, different_bytes = allocated, same_ns = same,
            same_bytes = sameAllocated,
        });
    }

    // "RecipeDef/Make_Stew.workAmount": a def's type, name and field path.
    private static string ReadDefField(string field)
    {
        var parts = field.Split('/', '.');
        var type = GenTypes.GetTypeInAnyAssembly(parts[0]);
        Require(type != null && typeof(Def).IsAssignableFrom(type), $"No def type {parts[0]}");
        object value = GenDefDatabase.GetDefSilentFail(type, parts[1], false);
        Require(value != null, $"No {parts[0]} {parts[1]}");
        foreach (var part in parts.Skip(2))
        {
            value = int.TryParse(part, out var index)
                ? ((System.Collections.IList)value)[index]
                : AccessTools.Field(value.GetType(), part).GetValue(value);
        }

        return value is Def def ? def.defName : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    // Nanoseconds and bytes for one forced switch to the colony and back.
    private static (double Nanoseconds, double Bytes) MeasureSwitches(Faction to, int rounds)
    {
        var bytes = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < rounds; i++)
        {
            FactionExtensions.PushFaction(null, to, force: true);
            FactionExtensions.PopFaction();
        }

        watch.Stop();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        return (watch.Elapsed.TotalMilliseconds * 1e6 / rounds, (double)bytes / rounds);
    }
}
