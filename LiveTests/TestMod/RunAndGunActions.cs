using System.Collections;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;
using Verse.AI;

namespace LiveTests;

public static partial class Actions
{
    private static Pawn Gunner => (Pawn)NamedThing("gunner");

    private static void RegisterRunAndGun()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(MakeRange));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PanicGunner));
        StateGroups["rag"] = _ =>
        {
            var pawn = Gunner;
            var target = NamedThing("scyther");
            var comp = pawn.AllComps.Single(c => c.GetType().FullName == "RunAndGun.CompRunAndGun");
            return new
            {
                fleeing = pawn.MentalStateDef == MentalStateDefOf.PanicFlee,
                sharedRoll = pawn.MentalStateDef == MentalStateDefOf.PanicFlee && UsesGameRandom(),
                enabled = (bool)ReadPath(comp, "isEnabled"),
                drafted = pawn.Drafted, fire = pawn.drafter.FireAtWill,
                pawn.Position.x, pawn.Position.z, target = target.Position.ToString(),
                moving = pawn.pather.Moving, shots = pawn.records.GetValue(RecordDefOf.ShotsFired),
                aimed = (pawn.stances.curStance as Stance_Busy)?.focusTarg.Thing == target,
                stance = pawn.stances.curStance.GetType().Name,
            };
        };
        StateGroups["rag_settings"] = _ => RagSettings();
        SettingsWindows["RunAndGun"] = _ => RagSettingsWindow();
        ExactConditions["moving shot"] = _ =>
        {
            var pawn = Gunner;
            var start = pawn.Position;
            var shots = pawn.records.GetValue(RecordDefOf.ShotsFired);
            return () => pawn.Position != start && pawn.records.GetValue(RecordDefOf.ShotsFired) > shots;
        };
    }

    // What the simulation reads of the mod's settings.
    private static object RagSettings()
    {
        object Value(string handle) => ReadPath(RagHandle(handle), "Value");
        string[] Selected(string handle) => Value(handle) is { } list
            ? ((IDictionary)ReadPath(list, "InnerList")).Keys.Cast<string>()
                .Where(w => (bool)ReadPath(((IDictionary)ReadPath(list, "InnerList"))[w], "isSelected")).OrderBy(w => w, System.StringComparer.Ordinal).ToArray()
            : null;
        return new
        {
            ai = Value("enableForAI"), flee = Value("enableForFleeChance"), accuracy = Value("accuracyPenalty"),
            heavyPenalty = Value("movementPenaltyHeavy"), lightPenalty = Value("movementPenaltyLight"),
            limit = Value("weightLimitFilter"), heavy = Selected("weaponSelecter"), forbidden = Selected("weaponForbidder"),
        };
    }

    /// <summary>The mod's settings on this peer alone, also in the menu, and what its settings file has for the mod.</summary>
    [DebugAction(Category, "Live: rag own settings", allowedGameStates = AllowedGameStates.Invalid)]
    public static void RagOwnSettings()
    {
        var packs = AccessTools.PropertyGetter(AccessTools.TypeByName("HugsLib.HugsLibController"), "SettingsManager").Invoke(null, null);
        var file = (string)AccessTools.Method(packs.GetType(), "GetSettingsFilePath").Invoke(packs, ["ModSettings.xml"]);
        Emit("rag_own_settings", new
        {
            settings = RagSettings(),
            file = File.Exists(file) ? XDocument.Load(file).Root?.Element("RunAndGun")?.ToString() ?? "" : "",
        });
    }

    private static bool ragWindowHooked;

    // HugsLib's window for the mod. The step "accuracyPenalty +" clicks the + button of that setting, and
    // "icon Gun_Revolver" a weapon in one of the lists.
    private static Window RagSettingsWindow()
    {
        var type = AccessTools.TypeByName("HugsLib.Settings.Dialog_ModSettings");
        HookSettingsWindow(type);
        if (!ragWindowHooked)
        {
            GuiHarmony.Patch(AccessTools.Method(type, "DrawHandleEntry"),
                prefix: new HarmonyMethod(typeof(Actions), nameof(SettingRowDrawing)));
            GuiHarmony.Patch(AccessTools.Method("RunAndGun.Utilities.DrawUtility:DrawIconForWeapon"),
                postfix: new HarmonyMethod(typeof(Actions), nameof(UseWeaponIcon)));
            ragWindowHooked = true;
        }

        return (Window)System.Activator.CreateInstance(type, ReadPath(RagHandle("accuracyPenalty"), "ParentPack"));
    }

    private static void SettingRowDrawing(object handle)
    {
        settingRow = (string)ReadPath(handle, "Name");
    }

    private static object RagHandle(string name)
    {
        return AccessTools.Field(AccessTools.TypeByName("RunAndGun.Base"), name).GetValue(null);
    }

    private static void UseWeaponIcon(ThingDef weapon, ref bool __result)
    {
        if (TakeStep("icon " + weapon.defName, out _, whole: true))
        {
            ControlsUsed.Add(new { control = "icon " + weapon.defName });
            __result = true;
        }
    }

    // With default settings every fleeing pawn enables firing. That alone would also pass
    // with the mod's wall-clock seed, which can split peers at intermediate percentages.
    // Probe the same roll in an isolated stream and check that it consumes a game draw.
    private static bool UsesGameRandom()
    {
        Rand.PushState(42);
        try
        {
            Rand.Range(1, 100);
            var expected = Rand.Int;
            Rand.Seed = 42;
            AccessTools.Method("RunAndGun.Harmony.MentalStateHandler_TryStartMentalState:shouldRunAndGun").Invoke(null, null);
            return Rand.Int == expected;
        }
        finally
        {
            Rand.PopState();
        }
    }

    [DebugAction(Category, "Live: rag panic", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void RagPanic()
    {
        PanicGunner();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PanicGunner()
    {
        RequireSynchronized("Start panic on both peers");
        Gunner.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.PanicFlee, forced: true);
        Emit("panic", new { });
    }

    [DebugAction(Category, "Live: rag range", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void RagRange()
    {
        MakeRange();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void MakeRange()
    {
        RequireSynchronized("Make the firing range on both peers");
        var pawn = Gunner;
        var map = pawn.Map;
        if (Named.ids.ContainsKey("scyther"))
        {
            NamedThing("scyther").Destroy();
        }

        // Keep the whole lane clear so the pawn can shoot the same target from either end.
        var start = GenRadial.RadialCellsAround(map.Center, 65, true).FirstOrDefault(c =>
            CellRect.FromLimits(c, c + new IntVec3(20, 0, 10)).Cells.All(p =>
                p.Standable(map) && !p.Fogged(map) && p.GetEdifice(map) == null && p.GetFirstPawn(map) == null));
        Require(start != default, "No clear 21 by 11 firing lane near the map center");
        pawn.Position = start;
        pawn.Notify_Teleported();
        var target = PawnGenerator.GeneratePawn(PawnKindDefOf.Mech_Scyther, Faction.OfMechanoids);
        GenSpawn.Spawn(target, start + new IntVec3(10, 0, 10), map);
        target.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Wait, 3000), JobCondition.InterruptForced);
        // A hit would end its wait, and it would fight back.
        target.stances.stunner.StunFor(3000, null, addBattleLog: false);
        Named.ids["scyther"] = target.thingIDNumber;
        // Only now: a case goes on after the answer, and needs the range to be there.
        Emit("range", new { });
    }

    [DebugAction(Category, "Live: rag move", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void RagMove()
    {
        RequireInterface("Order the gunner from the client");
        Gunner.jobs.TryTakeOrderedJob(JobMaker.MakeJob(JobDefOf.Goto, Gunner.Position + IntVec3.East * 20));
        Emit("moving", new { });
    }
}
