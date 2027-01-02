using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// What each peer's bill workers pick, search by search, for cases about Butcher and Cook Spoiling First. Both mods keep a
// static, unsaved cache of each (worker, bill) pick and, for 600 ticks after a fresh search, answer later searches with
// it. A case reads these events from each peer's log rather than the worker's job, which changes as the worker carries
// part of a stack, so it judges the search itself, at the tick it ran.
public static partial class Actions
{
    // The mods' caches: Dictionary<(Pawn, Bill), (pick, int tick)>.
    private static readonly string[] SpoilingFirstCaches =
    [
        "CookSpoilingFirst.WorkGiver_DoBill_TryFindBestBillIngredients_Patch:ingredientCache",
        "ButcherSpoilingFirst.WorkGiver_DoBill_TryFindBestBillIngredients_Patch:corpseCache",
    ];

    private static List<IDictionary> billSearchCaches;

    // The last event per worker, so a worker that gets the same answer from the cache again and again (a pick that no
    // longer exists starts and fails a job every tick) logs it once. The fixtures that start a case's next step (spawn,
    // destroy, end job) forget them, so the first search after one is always logged.
    private static readonly Dictionary<int, string> LastBillSearch = new();

    // The tick of each worker's last search that found ingredients, other than a player's interface's. Forgotten with the
    // events: the next step can start at the tick of the last search, and must not find that one.
    private static readonly Dictionary<string, int> LastFoundSearch = new();

    private static void ForgetBillSearches()
    {
        LastBillSearch.Clear();
        LastFoundSearch.Clear();
    }

    private static void RegisterBillSearch()
    {
        // The worker "pawn" has found ingredients at the tick "since" or later.
        ExactConditions["bill search"] = request =>
        {
            var worker = Str(request, "pawn");
            var since = Int(request, "since", 0);
            return () => LastFoundSearch.TryGetValue(worker, out var tick) && tick >= since;
        };
        Sync.RegisterSyncMethod(typeof(Actions), nameof(EndJob));
        new Harmony("rwmt.compat-live-tests.bill-search").Patch(
            AccessTools.Method(typeof(WorkGiver_DoBill), "TryFindBestBillIngredients"),
            postfix: new HarmonyMethod(typeof(Actions), nameof(BillSearched)) { priority = Priority.Last });
    }

    /// <summary>
    /// Logs a "bill_search" event for each ingredient search of a named worker, after the mods have changed its pick:
    /// the tick, the worker, the bill's load ID, whether the search found ingredients, the first one picked (by name
    /// when it is a named thing) and every pick, and where the pick came from. "source" is "fresh" when a mod searched
    /// and cached its pick at this tick, "cache" when it answered with a pick it cached at the earlier "cached_at" tick,
    /// "skipped" when the worker is already doing the bill (the mods leave its pick alone) and "none" when no mod
    /// cached anything for it. "interface" is true for a search a player's interface ran, such as the right-click menu,
    /// rather than the game tick or a synchronized command.
    /// </summary>
    private static void BillSearched(bool __result, Bill bill, Pawn pawn, List<ThingCount> chosen)
    {
        if (pawn == null || Current.Game == null || bill == null)
        {
            return;
        }

        var worker = NameOf(pawn);
        if (worker == null)
        {
            return;
        }

        var tick = Find.TickManager.TicksGame;
        var picks = chosen?.Where(c => c.Thing != null).Select(c => NameOf(c.Thing) ?? c.Thing.ThingID).ToArray() ?? [];
        int? cachedAt = CachedAt(pawn, bill);
        // A fresh search and a replay of it in the same tick both read "fresh": the stored tick is the current one.
        var source = !__result || picks.Length == 0 ? "none"
            : pawn.CurJob?.bill == bill ? "skipped"
            : cachedAt == null ? "none"
            : cachedAt == tick ? "fresh"
            : "cache";
        var inInterface = MP.InInterface;
        if (__result && !inInterface)
        {
            LastFoundSearch[worker] = tick;
        }

        var key = string.Join("|", bill.GetUniqueLoadID(), __result, string.Join(",", picks), source, cachedAt, inInterface);
        if (source == "cache" && LastBillSearch.TryGetValue(pawn.thingIDNumber, out var last) && last == key)
        {
            return;
        }

        LastBillSearch[pawn.thingIDNumber] = key;
        Emit("bill_search", new
        {
            tick, pawn = worker, bill = bill.GetUniqueLoadID(), result = __result, pick = picks.FirstOrDefault(), picks,
            source, cached_at = cachedAt, @interface = inInterface,
        });
    }

    // The tick a mod cached this worker's pick for the bill, or null.
    private static int? CachedAt(Pawn pawn, Bill bill)
    {
        // Resolved at the first search, when every mod's assembly is loaded; a mod that is not loaded has no cache.
        billSearchCaches ??= SpoilingFirstCaches
            .Select(FieldIn)
            .Where(field => field != null)
            .Select(field => (IDictionary)field.GetValue(null))
            .ToList();
        var key = (pawn, bill);
        foreach (var cache in billSearchCaches)
        {
            if (cache.Contains(key) && cache[key] is ITuple entry)
            {
                return (int)entry[1];
            }
        }

        return null;
    }

    private static FieldInfo FieldIn(string name)
    {
        var type = AccessTools.TypeByName(name.Split(':')[0]);
        return type == null ? null : AccessTools.Field(type, name.Split(':')[1]);
    }

    private static string NameOf(Thing thing)
    {
        var named = Current.Game.GetComponent<NamedThings>();
        foreach (var entry in named.ids)
        {
            if (entry.Value == thing.thingIDNumber)
            {
                return entry.Key;
            }
        }

        return null;
    }

    /// <summary>
    /// Ends the named pawn's job on every peer, as an interruption, after destroying whatever it carries, so it searches
    /// for a new job, and a bill worker for its ingredients, at a known tick. For example {"pawn": "worker 1"}.
    /// </summary>
    [DebugAction(Category, "Live: end job", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void EndJobRequest()
    {
        var name = Str(Request(), "pawn");
        var pawn = NamedThing(name) as Pawn;
        Require(pawn is { Spawned: true }, $"{name} is not a spawned pawn");
        EndJob(pawn);
    }

    // With the pawn rather than its name this is a command of the pawn's map, as a player's order is. So the search that it
    // brings about has the time of the map's clock; a command without anything on a map has the world's.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EndJob(Pawn pawn)
    {
        RequireSynchronized("Ending a job must be synchronized");
        var job = pawn.CurJob?.def.defName;
        ForgetBillSearches();
        var carried = pawn.carryTracker?.CarriedThing;
        var carriedId = carried == null ? null : $"{carried.ThingID} x{carried.stackCount}";
        carried?.Destroy();
        if (pawn.CurJob != null)
        {
            pawn.jobs.EndCurrentJob(Verse.AI.JobCondition.InterruptForced);
        }

        Emit("job_ended", new { pawn = NameOf(pawn), tick = Find.TickManager.TicksGame, job, carried = carriedId });
    }
}
