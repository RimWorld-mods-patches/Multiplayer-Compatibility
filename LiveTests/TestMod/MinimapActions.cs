using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LiveTests;

// Dubs Mint Minimap: a player's own window over the map, whose ping every player sees.
public static partial class Actions
{
    private const string PingDef = "Mote_PlayerPing";

    private const string PingKey = "MintMenus_PingTool";

    private const string Shooter = "shooter";

    private const string ShotAt = "shot at";

    // Every ping this peer has shown since the last layout. One is gone after a few seconds.
    private static readonly List<object> Pings = [];

    // The key a request presses. It is down once, when the mod next asks for it.
    private static string pressedKey;

    // Where the mouse is over the map when that key is down, or invalid for where it really is.
    private static IntVec3 mouseCell = IntVec3.Invalid;

    private static void RegisterMinimap()
    {
        if (AccessTools.TypeByName("DubsMintMinimap.MainTabWindow_MiniMap") == null)
        {
            return;
        }

        Sync.RegisterSyncMethod(typeof(Actions), nameof(MinimapLayout));
        StateGroups["pings"] = _ => Pings.ToArray();
        StateGroups["shooting"] = _ => new[] { Shooter, ShotAt }.ToDictionary(n => n, n => NamedThing(n) is Pawn { Spawned: true } p
            ? new
            {
                cell = p.Position.ToString(), job = p.CurJobDef?.defName, health = p.health.summaryHealth.SummaryHealthPercent,
                injuries = p.health.hediffSet.hediffs.Count,
            }
            // Dead, or carried off.
            : null);
        StateGroups["minimap"] = _ => MinimapState();
        GuiHarmony.Patch(AccessTools.Method(typeof(Mote), nameof(Mote.SpawnSetup)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(RecordPing)));
        GuiHarmony.Patch(AccessTools.PropertyGetter(typeof(KeyBindingDef), nameof(KeyBindingDef.KeyDownEvent)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(PressKey)));
        GuiHarmony.Patch(AccessTools.Method(typeof(UI), nameof(UI.MouseMapPosition)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(PointMouse)));
    }

    private static void RecordPing(Mote __instance)
    {
        if (__instance.def.defName == PingDef)
        {
            Pings.Add(new
            {
                map = Find.Maps.IndexOf(__instance.Map), cell = __instance.Position.ToString(),
                alert = (bool)ReadPath(__instance, "MinimapOnly"),
            });
        }
    }

    private static void PressKey(KeyBindingDef __instance, ref bool __result)
    {
        if (pressedKey != null && __instance.defName == pressedKey)
        {
            pressedKey = null;
            __result = true;
        }
    }

    private static void PointMouse(ref Vector3 __result)
    {
        if (mouseCell.IsValid && pressedKey == null)
        {
            __result = mouseCell.ToVector3Shifted();
            mouseCell = IntVec3.Invalid;
        }
    }

    /// <summary>
    /// Clears open ground near the first map's centre and forgets the earlier pings, on every peer. With "shooter" a
    /// colonist who waits there is in the sight of an enemy with a gun.
    /// </summary>
    [DebugAction(Category, "Live: minimap layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void MinimapLayoutRequest()
    {
        MinimapLayout(Flag(Request(), Shooter));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MinimapLayout(bool shooter)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        var map = Find.Maps.First();
        var center = SiteCenter(map);
        foreach (var name in new[] { Shooter, ShotAt }.Where(Named.ids.ContainsKey))
        {
            if (NamedThing(name) is Pawn { Destroyed: false } old)
            {
                old.Destroy();
            }
        }

        ClearSite(map, SiteAround(center));
        Pings.Clear();
        // The mod gives no alert in the first quarter of a day, nor so soon after another one.
        AccessTools.Field("DubsMintMinimap.MainTabWindow_MiniMap:AlertTicks").SetValue(null, -20000);
        if (shooter)
        {
            var target = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            GenSpawn.Spawn(target, center + new IntVec3(-5, 0, 0), map);
            Named.ids[ShotAt] = target.thingIDNumber;
            target.jobs.StartJob(LongWait(), JobCondition.InterruptForced);

            var enemy = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Pirate,
                Find.FactionManager.FirstFactionOfDef(FactionDefOf.Pirate), mustBeCapableOfViolence: true));
            enemy.equipment.DestroyAllEquipment();
            var gun = ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Gun_Revolver"));
            enemy.equipment.AddEquipment((ThingWithComps)gun);
            GenSpawn.Spawn(enemy, center + new IntVec3(5, 0, 0), map);
            Named.ids[Shooter] = enemy.thingIDNumber;
            enemy.jobs.StartJob(JobMaker.MakeJob(JobDefOf.AttackStatic, target), JobCondition.InterruptForced);
        }

        Emit("minimap_layout", new { cell = center.ToString() });
    }

    /// <summary>
    /// Uses the minimap on this peer like a player. "action" is "toggle" (its button in the corner, by its key),
    /// "locator" (the button in its window, which is set directly, not clicked), "ping" (the window's ping button, then a
    /// click on the map) or "ping key" (the key, with the mouse over the map). The pings go "dx" and "dz" from the
    /// centre of the map in view.
    /// </summary>
    [DebugAction(Category, "Live: use minimap", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void UseMinimap()
    {
        RequireInterface("Use the minimap from the interface, like a player");
        var request = Request();
        var action = Str(request, "action");
        var cell = Find.CurrentMap.Center + new IntVec3(Int(request, "dx", 0), 0, Int(request, "dz", 0));
        var window = AccessTools.Field("DubsMintMinimap.MainTabWindow_MiniMap:minimapWindow").GetValue(null) as Window;
        switch (action)
        {
            case "toggle":
                pressedKey = "MintMenus_MiniMap";
                break;
            case "ping key":
                mouseCell = cell;
                pressedKey = PingKey;
                break;
            case "locator":
                Require(window is { IsOpen: true }, "The minimap is not open");
                Traverse.Create(window).Field("ThingLocator").SetValue(true);
                break;
            case "ping":
                Require(window is { IsOpen: true }, "The minimap is not open");
                // The window draws the button only once the mod knows Multiplayer.
                Require((bool)AccessTools.Field("DubsMintMinimap.MP_Util:Active").GetValue(null), "The minimap has no ping button");
                ((Designator)AccessTools.Field("DubsMintMinimap.MainTabWindow_MiniMap:MapPingTool").GetValue(null)).ProcessInput(null);
                Find.DesignatorManager.SelectedDesignator.DesignateSingleCell(cell);
                Find.DesignatorManager.Deselect();
                break;
            default:
                Require(false, $"The minimap has no {action}");
                break;
        }

        Emit("minimap_used", new { action, cell = cell.ToString(), map = Find.CurrentMap.Index });
    }

    // What this player has of the minimap. It is each player's own.
    private static object MinimapState()
    {
        var settings = AccessTools.Field("DubsMintMinimap.DubsMintMinimapMod:Settings").GetValue(null);
        var window = AccessTools.Field("DubsMintMinimap.MainTabWindow_MiniMap:minimapWindow").GetValue(null) as Window;
        return new
        {
            wanted = (bool)ReadPath(settings, "MinimapOpen"),
            open = window is { IsOpen: true },
            attack_alerts = (bool)ReadPath(settings, "AttackAlerts"),
            fires = (bool)ReadPath(settings, "ShowFires"),
            locator = window != null && (bool)Traverse.Create(window).Field("ThingLocator").GetValue(),
        };
    }
}
