using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LiveTests;

// Simple Sidearms: colonists with several weapons, and enemies to use them on. The layout runs as a synchronized command.
// The clicks run from one peer's interface, through the mod's own gizmo.
public static partial class Actions
{
    private const string SidearmGizmo = "SimpleSidearms.rimworld.Gizmo_SidearmsList";

    // The pawns a layout may name. The next layout replaces them.
    private static readonly string[] _sidearmPawns = ["fighter", "attacker", "target"];

    // Weapon switches the mod made on this peer, in order. A game that rejoins starts without them.
    private static readonly List<(int Tick, int Pawn, object Entry)> _sidearmSwitches = [];

    // Settings that are each player's own, or that the settings window keeps for itself.
    private static readonly string[] _ownSidearmSettings =
        ["NeedsResaving", "ActiveTab", "SettingsEverOpened", "ShowAlertsMissingSidearm", "PlaySounds", "ShowBrainscope"];

    // The point to click on the curve in the mod's settings, on its next draw, and the request that asked for it.
    private static Vector2? _curveClick;
    private static bool _curveClicked;
    private static Event _curveInput;
    private static string _curveRequestId;

    private static AccessTools.FieldRef<object, IList> _rememberedWeapons;
    private static Func<Pawn, object> _sidearmMemoryOf;

    private static void RegisterSidearms()
    {
        var memory = AccessTools.TypeByName("SimpleSidearms.rimworld.CompSidearmMemory");
        if (memory == null)
        {
            return;
        }

        _rememberedWeapons = AccessTools.FieldRefAccess<IList>(memory, "rememberedWeapons");
        var memoryOf = AccessTools.DeclaredMethod(memory, "GetMemoryCompForPawn");
        _sidearmMemoryOf = pawn => memoryOf.Invoke(null, [pawn, true]);
        Sync.RegisterSyncMethod(typeof(Actions), nameof(SidearmLayout));
        StateGroups["sidearms"] = SidearmsState;
        StateGroups["sidearm_switches"] = SidearmSwitchesState;
        StateGroups["sidearm_settings"] = _ => SidearmSettingsState();
        ExactConditions["weapon held"] = request =>
        {
            var pawn = NamedPawn(Str(request, "pawn"));
            var weapon = Str(request, "weapon");
            var id = weapon == null ? -1 : NamedThing(weapon).thingIDNumber;
            return () => (pawn.equipment.Primary?.thingIDNumber ?? -1) == id;
        };
        ExactConditions["weapon carried"] = request =>
        {
            var pawn = NamedPawn(Str(request, "pawn"));
            var weapon = NamedThing(Str(request, "weapon"));
            return () => pawn.inventory.innerContainer.Contains(weapon);
        };
        ExactConditions["weapon dropped"] = request =>
        {
            var weapon = NamedThing(Str(request, "weapon"));
            return () => weapon.Spawned;
        };
        GuiHarmony.Patch(AccessTools.DeclaredMethod("PeteTimesSix.SimpleSidearms.Utilities.WeaponAssingment:equipSpecificWeapon"),
            prefix: new HarmonyMethod(typeof(Actions), nameof(BeforeSidearmSwitch)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(AfterSidearmSwitch)));
        GuiHarmony.Patch(AccessTools.DeclaredMethod("PeteTimesSix.SimpleSidearms.UI.Verse.CurveEditorPublic:DoCurveEditor"),
            prefix: new HarmonyMethod(typeof(Actions), nameof(BeforeSidearmCurve)),
            postfix: new HarmonyMethod(typeof(Actions), nameof(AfterSidearmCurve)),
            transpiler: new HarmonyMethod(typeof(Actions), nameof(ReadSidearmCurveInput)));
        GuiHarmony.Patch(AccessTools.DeclaredMethod("PeteTimesSix.SimpleSidearms.UI.SidearmsSpecificExtensions:DrawIconForWeapon",
            [typeof(ThingDef), typeof(Rect), typeof(Vector2), typeof(bool)]),
            postfix: new HarmonyMethod(typeof(Actions), nameof(UseSidearmIcon)));
    }

    private static void BeforeSidearmSwitch(Pawn pawn, out ThingWithComps __state)
    {
        __state = pawn.equipment?.Primary;
    }

    // Multiplayer keeps a click's call from running until its command does, and only what ran changed the weapon.
    private static void AfterSidearmSwitch(Pawn pawn, ThingWithComps __state)
    {
        if ((Current.Game == null) || (pawn.equipment?.Primary == __state) || !Named.ids.ContainsValue(pawn.thingIDNumber))
        {
            return;
        }

        var tick = Find.TickManager.TicksGame;
        _sidearmSwitches.Add((tick, pawn.thingIDNumber, new
        {
            tick,
            from = __state == null ? null : ThingName(__state),
            to = pawn.equipment.Primary == null ? null : ThingName(pawn.equipment.Primary),
            dropped = __state?.Spawned == true,
        }));
    }

    /// <summary>
    /// Lays out a case on open, cleared ground near the first map's centre on every peer, in place of the earlier one.
    /// "pawns" lists the fighter, the attacker and the target, of which each case has those it needs: "name", "dx", "dz",
    /// "enemy" for a pawn of a hostile faction rather than a colonist, "shooting" and "melee" for its skill levels, "attacks"
    /// for the pawn it goes for with its fists, and "stunned" for one that only stands there. "weapons" lists theirs:
    /// "name", "def", "of" for the pawn, and "place", which is "equipped", "carried", "ground" or, for one that the pawn
    /// remembers but does not have, "lost". The pawn remembers an equipped or carried weapon as a sidearm, unless it is
    /// "unknown". For example {"pawns": [{"name": "fighter", "shooting": 10}], "weapons": [{"name": "revolver", "def":
    /// "Gun_Revolver", "of": "fighter", "place": "equipped"}]}.
    /// </summary>
    [DebugAction(Category, "Live: sidearm layout", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SidearmLayoutRequest()
    {
        SidearmLayout(Request().GetRawText());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void SidearmLayout(string json)
    {
        RequireSynchronized("Laying out a case must be synchronized");
        using var parsed = JsonDocument.Parse(json);
        var layout = parsed.RootElement;
        var map = Find.Maps.First();
        foreach (var name in _sidearmPawns)
        {
            if (Named.ids.TryGetValue(name, out var id) && (ById(id) is { } earlier))
            {
                earlier.Destroy();
            }

            Named.ids.Remove(name);
        }

        var center = SiteCenter(map);
        ClearSite(map, SiteAround(center));
        foreach (var entry in layout.GetProperty("pawns").EnumerateArray())
        {
            var name = Str(entry, "name");
            Require(_sidearmPawns.Contains(name), $"A layout has no pawn called {name}");
            var pawn = Flag(entry, "enemy") ? SidearmEnemy() : TraitPawn(TraitDefOf.Kind);
            pawn.equipment.DestroyAllEquipment();
            pawn.inventory.DestroyAll();
            SetSidearmSkill(pawn, SkillDefOf.Shooting, Int(entry, "shooting", 10));
            SetSidearmSkill(pawn, SkillDefOf.Melee, Int(entry, "melee", 5));
            GenSpawn.Spawn(pawn, center + Offset(entry), map);
            pawn.needs.food.CurLevel = pawn.needs.food.MaxLevel;
            pawn.needs.rest.CurLevel = pawn.needs.rest.MaxLevel;
            Named.ids[name] = pawn.thingIDNumber;
            if (Flag(entry, "stunned"))
            {
                pawn.stances.stunner.StunFor(GenDate.TicksPerDay, null, addBattleLog: false, showMote: false);
            }
        }

        foreach (var entry in layout.GetProperty("weapons").EnumerateArray())
        {
            PlaceSidearm(entry, center, map);
        }

        foreach (var entry in layout.GetProperty("pawns").EnumerateArray().Where(e => Str(e, "attacks") != null))
        {
            var job = JobMaker.MakeJob(JobDefOf.AttackMelee, NamedThing(Str(entry, "attacks")));
            job.expiryInterval = GenDate.TicksPerDay;
            NamedPawn(Str(entry, "name")).jobs.StartJob(job, JobCondition.InterruptForced);
        }

        Emit("sidearm_layout", new { center = center.ToString() });
    }

    // By skill, the mod compares the passions first and the levels only if they are equal.
    private static void SetSidearmSkill(Pawn pawn, SkillDef def, int level)
    {
        var skill = pawn.skills.GetSkill(def);
        skill.passion = Passion.None;
        skill.Level = level;
    }

    private static Pawn SidearmEnemy()
    {
        var faction = Find.FactionManager.FirstFactionOfDef(FactionDefOf.Pirate)
            ?? Find.FactionManager.RandomEnemyFaction(allowNonHumanlike: false);
        Require(faction != null, "The world has no hostile faction to take an enemy from");
        var pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Pirate, faction, mustBeCapableOfViolence: true));
        foreach (var hediff in pawn.health.hediffSet.hediffs.ToList())
        {
            pawn.health.RemoveHediff(hediff);
        }

        return pawn;
    }

    private static void PlaceSidearm(JsonElement entry, IntVec3 center, Map map)
    {
        var def = DefDatabase<ThingDef>.GetNamed(Str(entry, "def"));
        var weapon = (ThingWithComps)ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
        var name = Str(entry, "name");
        Named.ids[name] = weapon.thingIDNumber;
        var place = Str(entry, "place");
        if (place == "ground")
        {
            GenSpawn.Spawn(weapon, center + Offset(entry), map);
            return;
        }

        var pawn = NamedPawn(Str(entry, "of"));
        if (!Flag(entry, "unknown"))
        {
            // Compat syncs this method, and inside a command it runs at once.
            Traverse.Create(_sidearmMemoryOf(pawn)).Method("InformOfAddedSidearm", [typeof(Thing)]).GetValue(weapon);
        }

        switch (place)
        {
            case "equipped":
                pawn.equipment.AddEquipment(weapon);
                break;
            case "carried":
                Require(pawn.inventory.innerContainer.TryAdd(weapon), $"{ThingName(pawn)} has no room for {name}");
                break;
            case "lost":
                Named.ids.Remove(name);
                weapon.Destroy();
                break;
            default:
                throw new InvalidOperationException($"No place {place} for {name}");
        }
    }

    /// <summary>
    /// Clicks an icon of the named pawn "pawn"'s sidearm gizmo on this peer: "icon" is "ranged", "skill", "melee" or
    /// "unarmed"; or "weapon" is a named weapon the pawn has; or "memory" is the def of one it only remembers. "button" is 1
    /// for a right click. The gizmo handles the click as if it had just drawn it. For example {"pawn": "fighter", "weapon":
    /// "knife"}.
    /// </summary>
    [DebugAction(Category, "Live: sidearm click", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SidearmClick()
    {
        RequireInterface("Click the sidearm gizmo from the interface, like a player");
        var request = Request();
        var pawn = NamedPawn(Str(request, "pawn"));
        var gizmo = FindGizmo(pawn, SidearmGizmo, null);
        var fields = Traverse.Create(gizmo);
        var remembered = _rememberedWeapons(_sidearmMemoryOf(pawn)).Cast<object>().ToList();
        string clicked;
        if (Str(request, "weapon") is { } name)
        {
            var weapon = (ThingWithComps)NamedThing(name);
            Require(fields.Field("carriedWeapons").GetValue<List<ThingWithComps>>().Contains(weapon), $"The gizmo shows no {name}");
            clicked = remembered.Any(p => SidearmPairOf(p) == (weapon.def, weapon.Stuff)) ? "Weapon" : "UnmemorisedWeapon";
            fields.Field("interactionWeapon").SetValue(weapon);
        }
        else if (Str(request, "memory") is { } def)
        {
            clicked = "WeaponMemory";
            var pair = remembered.FirstOrDefault(p => SidearmPairOf(p).Def.defName == def);
            Require(pair != null, $"The pawn remembers no {def}");
            Require(fields.Field("carriedWeapons").GetValue<List<ThingWithComps>>().All(w => w.def.defName != def),
                $"The pawn has the {def}, so the gizmo shows no memory of it");
            fields.Field("interactionWeaponType").SetValue(pair);
        }
        else
        {
            clicked = Str(request, "icon") switch
            {
                "ranged" => "SelectorRanged",
                "skill" => "SelectorSkill",
                "melee" => "SelectorMelee",
                "unarmed" => "Unarmed",
                var other => throw new InvalidOperationException($"The gizmo has no icon {other}"),
            };
        }

        var interaction = fields.Field("interactedWith");
        interaction.SetValue(System.Enum.Parse(interaction.GetValueType(), clicked));
        gizmo.ProcessInput(new Event { type = EventType.Used, button = Int(request, "button", 0) });
        Emit("sidearm_clicked", new { clicked });
    }

    // For the use settings action: the step "weapon Gun_Revolver" clicks that weapon in a list of the mod's settings window.
    private static void UseSidearmIcon(ThingDef weaponDef, bool isBackground, ref bool __result)
    {
        if (!isBackground && (weaponDef != null) && TakeStep("weapon " + weaponDef.defName, out _, whole: true))
        {
            ControlsUsed.Add(new { control = "weapon " + weaponDef.defName });
            __result = true;
        }
    }

    private static (ThingDef Def, ThingDef Stuff) SidearmPairOf(object pair)
    {
        var fields = Traverse.Create(pair);
        return (fields.Field("thing").GetValue<ThingDef>(), fields.Field("stuff").GetValue<ThingDef>());
    }

    // What each named pawn has in hand and in its inventory, all the mod remembers for it, and the named weapons that lie on
    // the map.
    private static object SidearmsState(JsonElement request)
    {
        var pawns = new Dictionary<string, object>();
        foreach (var name in request.EnumerateArray().Select(e => e.GetString()))
        {
            var pawn = NamedPawn(name);
            var memory = _sidearmMemoryOf(pawn);
            var fields = Traverse.Create(memory);
            string Pair(string field)
            {
                return ShowSidearmPair(fields.Field(field).GetValue());
            }

            pawns[name] = new
            {
                equipped = pawn.equipment.Primary == null ? null : ThingName(pawn.equipment.Primary),
                carried = pawn.inventory.innerContainer.Select(ThingName).ToArray(),
                remembered = _rememberedWeapons(memory).Cast<object>().Select(ShowSidearmPair).ToArray(),
                mode = fields.Field("primaryWeaponMode").GetValue().ToString(),
                forced = Pair("forcedWeaponEx"),
                forcedUnarmed = fields.Field("forcedUnarmedEx").GetValue<bool>(),
                draftedForced = Pair("forcedWeaponWhileDraftedEx"),
                draftedForcedUnarmed = fields.Field("forcedUnarmedWhileDraftedEx").GetValue<bool>(),
                defaultRanged = Pair("defaultRangedWeaponEx"),
                preferredMelee = Pair("preferredMeleeWeaponEx"),
                preferredUnarmed = fields.Field("preferredUnarmedEx").GetValue<bool>(),
                drafted = pawn.Drafted,
                cell = pawn.Position.ToString(),
                job = pawn.CurJobDef?.defName,
                health = pawn.health.summaryHealth.SummaryHealthPercent.ToString("R"),
            };
        }

        var weapons = Find.Maps.First().listerThings.AllThings.Where(t => t.def.IsWeapon).ToDictionary(t => t.thingIDNumber);
        var ground = Named.ids.Where(n => weapons.ContainsKey(n.Value))
            .OrderBy(n => n.Key, StringComparer.Ordinal)
            .ToDictionary(n => n.Key, n => weapons[n.Value].Position.ToString());
        return new { pawns, ground };
    }

    private static string ShowSidearmPair(object pair)
    {
        if (pair == null)
        {
            return null;
        }

        var (def, stuff) = SidearmPairOf(pair);
        return stuff == null ? def.defName : $"{def.defName}/{stuff.defName}";
    }

    private static object SidearmSwitchesState(JsonElement request)
    {
        var pawn = NamedPawn(Str(request, "pawn")).thingIDNumber;
        var since = Int(request, "since", 0);
        return _sidearmSwitches.Where(e => (e.Pawn == pawn) && (e.Tick > since)).Select(e => e.Entry).ToArray();
    }

    /// <summary>
    /// Clicks the curve of the chance to keep a weapon, in the Misc tab of the mod's settings window, at skill level "skill"
    /// and "percent", on this peer, and chooses the first option of the menu that opens: add a point there, or move the one of
    /// that level. The window stays open for a moment, as for a player, and then closes. For example {"skill": 10,
    /// "percent": 0}.
    /// </summary>
    [DebugAction(Category, "Live: sidearm curve", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void SidearmCurve()
    {
        RequireInterface("Change settings from the interface, like a player");
        Require(_curveClick == null, "The last click on the curve is not over");
        var request = Request();
        var settings = Traverse.Create(SidearmSettings());
        var tab = settings.Field("ActiveTab");
        tab.SetValue(System.Enum.Parse(tab.GetValueType(), "Misc"));
        _curveClick = new Vector2(Int(request, "skill", 0), Int(request, "percent", 0) / 100f);
        _curveClicked = false;
        _curveRequestId = RequestId;
        Find.WindowStack.Add(new Dialog_ModSettings(ModHandle("petetimessix.simplesidearms")));
    }

    // The real mouse is elsewhere. The game ignores a click outside the area it draws, unless a control holds the mouse.
    private static void BeforeSidearmCurve(Rect screenRect, SimpleCurve curve, out int __state)
    {
        __state = GUIUtility.hotControl;
        if ((_curveClick is not { } point) || _curveClicked || (Event.current.type != EventType.Repaint))
        {
            return;
        }

        var position = SimpleCurveDrawer.CurveToScreenCoordsInsideScreenRect(screenRect, curve.View.rect, point);
        _curveInput = new Event { type = EventType.MouseDown, button = 0, mousePosition = screenRect.position + position };
        GUIUtility.hotControl = int.MaxValue;
    }

    private static void AfterSidearmCurve(int __state)
    {
        if (_curveInput == null)
        {
            return;
        }

        GUIUtility.hotControl = __state;
        _curveInput = null;
        _curveClicked = true;
        // The menu closes itself as it is drawn, as the real mouse is far from it.
        var menu = Find.WindowStack.WindowOfType<FloatMenu>();
        var option = menu == null ? null : Traverse.Create(menu).Field("options").GetValue<List<FloatMenuOption>>().FirstOrDefault();
        Find.CameraDriver.StartCoroutine(ChooseOnSidearmCurve(menu, option));
    }

    // Only the editor itself reads the click: the drawing in it moves the current event back to the real mouse.
    private static IEnumerable<CodeInstruction> ReadSidearmCurveInput(IEnumerable<CodeInstruction> instructions)
    {
        return instructions
            .MethodReplacer(AccessTools.PropertyGetter(typeof(Event), nameof(Event.current)),
                AccessTools.DeclaredMethod(typeof(Actions), nameof(SidearmCurveInput)))
            .MethodReplacer(AccessTools.DeclaredMethod(typeof(Mouse), nameof(Mouse.IsOver)),
                AccessTools.DeclaredMethod(typeof(Actions), nameof(IsOverSidearmCurve)));
    }

    private static Event SidearmCurveInput()
    {
        return _curveInput ?? Event.current;
    }

    private static bool IsOverSidearmCurve(Rect rect)
    {
        return (_curveInput != null) || Mouse.IsOver(rect);
    }

    // The menu's choice, then a few draws of the window that show it, and the window closes.
    private static IEnumerator ChooseOnSidearmCurve(FloatMenu menu, FloatMenuOption option)
    {
        yield return null;
        option?.Chosen(false, menu);
        for (var i = 0; i < 5; i++)
        {
            yield return null;
        }

        Find.WindowStack.WindowOfType<Dialog_ModSettings>()?.Close(doCloseSound: false);
        _curveClick = null;
        Emit("sidearm_curve", new { chosen = option?.Label }, _curveRequestId);
    }

    private static object SidearmSettings()
    {
        return AccessTools.Property("PeteTimesSix.SimpleSidearms.SimpleSidearms:Settings").GetValue(null);
    }

    // Every setting the game goes by, as text.
    private static object SidearmSettingsState()
    {
        var settings = SidearmSettings();
        return settings.GetType().GetFields()
            .Where(f => !f.IsStatic && !_ownSidearmSettings.Contains(f.Name))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(f => f.Name, f => f.GetValue(settings) switch
            {
                HashSet<ThingDef> defs => string.Join(",", defs.Select(d => d.defName).OrderBy(n => n, StringComparer.Ordinal)),
                SimpleCurve curve => string.Join(" ", curve.Points.Select(p => $"{p.x:R}:{p.y:R}")),
                float number => number.ToString("R"),
                var value => value?.ToString(),
            });
    }
}
