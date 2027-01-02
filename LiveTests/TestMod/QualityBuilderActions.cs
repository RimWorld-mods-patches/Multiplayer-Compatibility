using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;
using Verse.AI;

namespace LiveTests;

// Fixtures for QualityBuilder's cases: a builder put to work on a frame, the map's default settings set through the
// mod's settings window, and what the mod keeps per peer, saved or not.
public static partial class Actions
{
    private const string QbNamespace = "QualityBuilder.";

    private static void RegisterQualityBuilder()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(QbBuild));
    }

    /// <summary>
    /// Starts a named pawn finishing a named frame on every peer, as a job it found on its own (not forced by a player).
    /// The mod refuses that job to a builder below its skill bar, so a case that needs one at work starts it here.
    /// For example {"pawn": "novice", "frame": "bed"}.
    /// </summary>
    [DebugAction(Category, "Live: qb build", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void QbBuildRequest()
    {
        var request = Request();
        Require(NamedThing(Str(request, "pawn")) is Pawn { Spawned: true }, $"{Str(request, "pawn")} is not a spawned pawn");
        Require(NamedThing(Str(request, "frame")) is Frame { Spawned: true }, $"{Str(request, "frame")} is not a spawned frame");
        QbBuild(Str(request, "pawn"), Str(request, "frame"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void QbBuild(string pawnName, string frameName)
    {
        RequireSynchronized("Starting a job must be synchronized");
        var pawn = (Pawn)NamedThing(pawnName);
        var frame = NamedThing(frameName);
        // A colonist who started on the frame by themselves holds it.
        foreach (var other in pawn.Map.mapPawns.FreeColonistsSpawned.Where(p => p != pawn && p.CurJob?.targetA.Thing == frame).ToList())
        {
            other.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
        }

        var job = JobMaker.MakeJob(JobDefOf.FinishFrame, frame);
        pawn.jobs.StartJob(job, JobCondition.InterruptForced);
        Require(pawn.CurJob == job, $"{pawnName} did not take the job: it is on {pawn.CurJob?.def.defName ?? "none"}");
        Emit("qb_building", new { pawn = pawnName, frame = frameName, player_forced = job.playerForced });
    }

    /// <summary>
    /// Sets the minimum quality of the map this peer looks at in QualityBuilder's settings window, as a player does:
    /// selects the current map's settings, ticks "use map settings", opens the minimum quality menu and picks
    /// "quality" (a QualityCategory name). Settings windows are each player's own, so this runs on one peer. For example
    /// {"quality": "Excellent"}.
    /// </summary>
    [DebugAction(Category, "Live: qb map settings", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void QbMapSettings()
    {
        RequireInterface("Settings are changed from the interface, like a player");
        var quality = Str(Request(), "quality");
        var mod = LoadedModManager.ModHandles.FirstOrDefault(m => m.GetType().FullName == QbNamespace + "QualityBuilderMod");
        Require(mod != null, "No QualityBuilderMod; is QualityBuilder loaded?");
        var component = QbMapComponent(Find.CurrentMap);
        var settings = Traverse.Create(component).Property("settings").GetValue();
        // The window's settings selector, set to "current map", and its "use map settings" checkbox.
        Traverse.Create(mod).Field("isCurentMapSelected").SetValue(true);
        Traverse.Create(mod).Field("currentSelectedSetting").SetValue(settings);
        Traverse.Create(component).Property("useMapSettings").SetValue(true);
        Traverse.Create(mod).Method("buildMinQualityFloatMenu").GetValue();
        var menu = Find.WindowStack.WindowOfType<FloatMenu>();
        Require(menu != null, "The minimum quality menu did not open");
        var options = Traverse.Create(menu).Field("options").GetValue<List<FloatMenuOption>>();
        var key = "QualityCategory_" + quality;
        var option = options.FirstOrDefault(o => LabelMatches(key, o.Label));
        Require(option != null, $"The minimum quality menu offers no {key}; it offers: " + string.Join(", ", options.Select(o => $"\"{o.Label}\"")));
        option.Chosen(colonistOrdering: false, menu);
        menu.Close(doCloseSound: false);
        Emit("qb_map_settings", QbState());
    }

    /// <summary>
    /// What QualityBuilder holds on this peer for the map it looks at: whether it uses the map's own settings and their
    /// default minimum quality and switch, and the unsaved kick cooldown, as {"frame name": tick of the last kick}.
    /// </summary>
    [DebugAction(Category, "Live: qb state", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void QbStateRequest()
    {
        Emit("qb_state", QbState());
    }

    private static object QbState()
    {
        var component = QbMapComponent(Find.CurrentMap);
        var settings = Traverse.Create(component).Property("settings").GetValue();
        var kicks = new SortedDictionary<string, int>();
        var cooldown = AccessTools.TypeByName(QbNamespace + "_WorkGiver_ConstructFinishFrames");
        foreach (DictionaryEntry entry in Traverse.Create(cooldown).Field("lastKickTick").GetValue<IDictionary>())
        {
            var id = (int)entry.Key;
            kicks[Named.ids.FirstOrDefault(p => p.Value == id).Key ?? "#" + id] = (int)entry.Value;
        }

        return new
        {
            use_map_settings = Traverse.Create(component).Property("useMapSettings").GetValue<bool>(),
            default_min_quality = Traverse.Create(settings).Property("defaultMinQualitySetting").GetValue().ToString(),
            default_use = Traverse.Create(settings).Property("defaultUseQualityBuilder").GetValue<bool>(),
            kicks,
        };
    }

    private static MapComponent QbMapComponent(Map map)
    {
        var type = AccessTools.TypeByName(QbNamespace + "QualityBuilder_MapComponent");
        Require(type != null, "No QualityBuilder_MapComponent; is QualityBuilder loaded?");
        // The mod's own accessor, which adds the component to a map that has none, as the settings window does.
        var component = Traverse.Create(type).Method("getAndEnsure", map).GetValue<MapComponent>();
        Require(component != null, "QualityBuilder made no map component");
        return component;
    }
}
