using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LiveTests;

// Fixtures for Defensive Positions' cases. The mod keeps each player's saved positions, mode and squads in a map and a
// world component and changes them from its button and hotkeys on the peer that uses them; these actions press that
// button and those hotkeys on one peer, as a player would, and report what the components hold on each peer.
public static partial class Actions
{
    private const string DpNamespace = "DefensivePositions.";

    private static void RegisterDefensivePositions()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(Teleport));
    }

    /// <summary>
    /// What Defensive Positions holds on this peer: advanced mode and the last advanced slot used (world component),
    /// each pawn's saved slots, only those holding a cell, as {"pawn": {"slot": [x, z]}}, and each squad's members in
    /// order, on the home map, whichever map this peer looks at. Pawns and members are named things' names, or def and
    /// ID. Read without adding anything: drawing the mod's button adds an empty entry for the pawn on the peer that
    /// draws it.
    /// </summary>
    [DebugAction(Category, "Live: dp state", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DpState()
    {
        var world = DpWorldComponent();
        var mapComponent = DpMapComponent(Find.AnyPlayerHomeMap);
        var positions = new SortedDictionary<string, SortedDictionary<string, int[]>>();
        foreach (DictionaryEntry entry in Traverse.Create(mapComponent).Field("handlers").GetValue<IDictionary>())
        {
            var cells = Traverse.Create(entry.Value).Field("savedPositions").GetValue<List<IntVec3>>() ?? new List<IntVec3>();
            var slots = new SortedDictionary<string, int[]>();
            for (var slot = 0; slot < cells.Count; slot++)
            {
                if (cells[slot].IsValid)
                {
                    slots[slot.ToString()] = new[] { cells[slot].x, cells[slot].z };
                }
            }

            if (slots.Count > 0)
            {
                positions[ThingName((Pawn)entry.Key)] = slots;
            }
        }

        var squads = new SortedDictionary<string, string[]>();
        foreach (var squad in Traverse.Create(mapComponent).Field("pawnSquads").GetValue<IList>())
        {
            var members = Traverse.Create(squad).Field("members").GetValue<List<Thing>>() ?? new List<Thing>();
            squads[Traverse.Create(squad).Property("SquadId").GetValue<int>().ToString()] = members.Select(ThingName).ToArray();
        }

        Emit("dp_state", new
        {
            advanced_mode = Traverse.Create(world).Field("advancedModeEnabled").GetValue<bool>(),
            last_advanced_control = Traverse.Create(world).Field("lastAdvancedControlUsed").GetValue<int>(),
            mode_switch_scheduled = Traverse.Create(mapComponent).Field("modeSwitchScheduled").GetValue<bool>(),
            positions,
            squads,
        });
    }

    /// <summary>
    /// Uses a named pawn's Defensive Positions button on this peer, as a player does with that pawn selected: "click"
    /// left-clicks slot "slot" with a modifier held (left, shift, control or alt), or "option_key" picks an option of
    /// the slot's right-click menu by its label key. Slots count from 0, while the mod's labels count from 1, so the
    /// slot labelled 3 is slot 2. In basic mode the button has only slot 0. For example
    /// {"thing": "alice", "slot": 0, "option_key": "DefPos_context_assignPosition"}.
    /// </summary>
    [DebugAction(Category, "Live: dp gizmo", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DpGizmo()
    {
        RequireInterface("Use the button from the interface, like a player");
        var request = Request();
        var name = Str(request, "thing");
        var pawn = NamedThing(name) as Pawn;
        Require(pawn is { Spawned: true }, $"{name} is not a spawned pawn");
        var slot = Int(request, "slot", 0);
        Require(slot is >= 0 and < 4, $"Slot {slot} is not 0 to 3");
        Find.Selector.ClearSelection();
        Find.Selector.Select(pawn, playSound: false, forceDesignatorDeselect: false);
        var gizmos = pawn.GetGizmos().ToList();
        var gizmo = gizmos.OfType<Command>().FirstOrDefault(g => g.GetType().FullName is DpNamespace + "Gizmo_DefensivePositionButton"
            or DpNamespace + "Gizmo_QuadButtonPanel");
        Require(gizmo != null, $"{name} has no Defensive Positions button (is it drafted?); it has: "
            + string.Join(", ", gizmos.Select(g => g.GetType().Name)));
        var advanced = gizmo.GetType().Name == "Gizmo_QuadButtonPanel";
        Require(advanced || slot == 0, $"In basic mode the button has only slot 0, not {slot}");
        if (advanced)
        {
            // The panel reads the slot under the mouse from this static, which its drawing sets.
            Traverse.Create(gizmo.GetType()).Field("hoveredControlIndex").SetValue(slot);
        }

        var handler = Traverse.Create(gizmo).Field("interactionHandler").GetValue();
        var hadPosition = Traverse.Create(handler).Method("HasSavedPosition", slot).GetValue<bool>();
        string done;
        if (Str(request, "option_key") is { } key)
        {
            var options = gizmo.RightClickFloatMenuOptions.ToList();
            var option = options.FirstOrDefault(o => LabelMatches(key, o.Label));
            Require(option?.action != null && !option.Disabled, $"{gizmo.GetType().Name} offers no option with key {key}; it offers: "
                + string.Join(", ", options.Select(o => $"\"{o.Label}\"")));
            option.Chosen(colonistOrdering: true, null);
            done = option.Label;
        }
        else
        {
            done = Str(request, "click") ?? "left";
            Require(done is "left" or "shift" or "control" or "alt", $"Unknown click {done}; use left, shift, control or alt");
            Click(gizmo, done);
        }

        Emit("dp_gizmo", new { thing = name, gizmo = gizmo.GetType().Name, slot, had_position = hadPosition, done });
    }

    // The button reads the modifiers from the current event, as during a real click.
    private static void Click(Command gizmo, string modifier)
    {
        var previous = Event.current;
        var click = new Event
        {
            type = EventType.MouseDown,
            button = 0,
            modifiers = modifier switch
            {
                "shift" => EventModifiers.Shift,
                "control" => EventModifiers.Control,
                "alt" => EventModifiers.Alt,
                _ => EventModifiers.None,
            },
        };
        try
        {
            Event.current = click;
            gizmo.ProcessInput(click);
        }
        finally
        {
            Event.current = previous;
        }
    }

    /// <summary>
    /// Presses the squad hotkey "squad" (1 to 9) on this peer, as a key-down event reaches the mod's hotkey handler:
    /// with "control" it assigns the selected things to the squad, without it selects the squad. For example
    /// {"squad": 1, "control": true}.
    /// </summary>
    [DebugAction(Category, "Live: dp squad key", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void DpSquadKey()
    {
        RequireInterface("Press the hotkey from the interface, like a player");
        var request = Request();
        var squad = Int(request, "squad", 0);
        var binding = DefDatabase<KeyBindingDef>.GetNamedSilentFail("DPSquad" + squad);
        Require(binding != null, $"No squad hotkey DPSquad{squad}");
        Require(KeyPrefs.KeyPrefsData.keyPrefs.TryGetValue(binding, out var keys) && keys.keyBindingA != KeyCode.None,
            $"DPSquad{squad} has no key bound");
        // The mod handles squad hotkeys on the component of the map the player looks at.
        var handler = Traverse.Create(DpMapComponent(Find.CurrentMap)).Field("squadHandler").GetValue();
        var previous = Event.current;
        var press = new Event
        {
            type = EventType.KeyDown,
            keyCode = keys.keyBindingA,
            modifiers = Flag(request, "control") ? EventModifiers.Control : EventModifiers.None,
        };
        try
        {
            Event.current = press;
            Traverse.Create(handler).Method("OnGUI").GetValue();
        }
        finally
        {
            Event.current = previous;
        }

        Require(press.type == EventType.Used, $"The mod did not take the key {keys.keyBindingA} for DPSquad{squad}");
        Emit("dp_squad_key", new { squad, control = press.control, key = keys.keyBindingA.ToString(), selected = Selected() });
    }

    /// <summary>
    /// Moves a named pawn on every peer to the cell at an offset from where it stands, as if it had walked there. For
    /// example {"thing": "alice", "dx": 3, "dz": 0}.
    /// </summary>
    [DebugAction(Category, "Live: teleport", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void TeleportRequest()
    {
        var request = Request();
        var name = Str(request, "thing");
        var pawn = NamedThing(name) as Pawn;
        Require(pawn is { Spawned: true }, $"{name} is not a spawned pawn");
        var cell = pawn.Position + new IntVec3(Int(request, "dx", 0), 0, Int(request, "dz", 0));
        Require(cell.InBounds(pawn.Map) && cell.Standable(pawn.Map), $"{name} cannot stand at {cell}");
        Teleport(name, cell.x, cell.z);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Teleport(string name, int x, int z)
    {
        RequireSynchronized("Moving a pawn must be synchronized");
        var pawn = (Pawn)NamedThing(name);
        pawn.Position = new IntVec3(x, 0, z);
        pawn.Notify_Teleported(endCurrentJob: true, resetTweenedPos: true);
        Emit("teleported", new { thing = name, cell = new[] { x, z } });
    }

    private static MapComponent DpMapComponent(Map map)
    {
        var component = map.components.FirstOrDefault(c => c.GetType().FullName == DpNamespace + "DefensivePositionsMapComponent");
        Require(component != null, "No DefensivePositionsMapComponent; is Defensive Positions loaded?");
        return component;
    }

    private static WorldComponent DpWorldComponent()
    {
        var component = Find.World.components.FirstOrDefault(c => c.GetType().FullName == DpNamespace + "DefensivePositionsWorldComponent");
        Require(component != null, "No DefensivePositionsWorldComponent; is Defensive Positions loaded?");
        return component;
    }
}
