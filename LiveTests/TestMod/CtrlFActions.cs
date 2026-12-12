using System;
using System.Collections;
using System.Linq;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Verse;

namespace LiveTests;

// Fixtures for TD Find Lib's auto-refresh: Ctrl F's continuous refresh, started on one peer as its list's refresh button
// does, and what each peer's refreshers hold. A refresh remakes its search in the game tick of the peer that started it.
public static partial class Actions
{
    private const string FindLibNamespace = "TD_Find_Lib.";

    /// <summary>
    /// Starts Ctrl F's continuous refresh on this game only, as its list's refresh button does
    /// (CtrlFThingListDrawer.DrawIconButtons), for three searches over all maps: colonists' food need, any health
    /// condition, and the surgery success factor beds take from their room. With {"permanent": true} the refreshers are
    /// marked permanent, which Ctrl F never does itself (test only): permanent ones are saved with the game. Reports
    /// each refresher and its first result count.
    /// </summary>
    [DebugAction(Category, "Live: ctrlf refresh", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void CtrlFRefreshRequest()
    {
        RequireInterface("Start a refresh from the interface, like a player");
        var request = Request();
        var permanent = Flag(request, "permanent");
        var comp = FindLibComp();
        // The library shows a one-time tutorial box for a new search; a player has long dismissed it.
        var settings = AccessTools.Field(AccessTools.TypeByName(FindLibNamespace + "Mod"), "settings").GetValue(null);
        Traverse.Create(settings).Field("warnedListing").SetValue(true);
        var queries = new[]
        {
            ("need", Query("ThingQueryNeed", null)),
            ("health", Query("ThingQueryHealth", null)),
            ("room", Query("ThingQueryStat", StatDefOf.SurgerySuccessChanceFactor)),
        };
        foreach (var (name, query) in queries)
        {
            var search = AccessTools.CreateInstance(AccessTools.TypeByName(FindLibNamespace + "QuerySearch"));
            Traverse.Create(search).Field("name").SetValue("live " + name);
            Traverse.Create(search).Field("active").SetValue(true);
            Traverse.Create(search).Method("SetSearchAllMaps", [typeof(bool)]).GetValue(false);
            Traverse.Create(search).Property("Children").Method("Add", [AccessTools.TypeByName(FindLibNamespace + "ThingQuery"), typeof(int), typeof(bool), typeof(bool)])
                .GetValue(query, -1, false, false);
            var refresh = Activator.CreateInstance(AccessTools.TypeByName("Ctrl_F.CtrlFRefresh"), search);
            if (permanent)
            {
                Traverse.Create(refresh).Field("permanent").SetValue(true);
            }

            Traverse.Create(comp).Method("RegisterRefresh", [AccessTools.TypeByName(FindLibNamespace + "RefreshQuerySearch")]).GetValue(refresh);
            Traverse.Create(search).Method("RemakeList").GetValue();
        }

        Emit("ctrlf_refresh", CtrlFState());
    }

    /// <summary>This game's refreshers: name, period, permanent, result count and the tick of the last remake.</summary>
    [DebugAction(Category, "Live: ctrlf state", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void CtrlFStateRequest()
    {
        Emit("ctrlf_state", CtrlFState());
    }

    private static object CtrlFState()
    {
        var refreshers = ((IEnumerable)Traverse.Create(FindLibComp()).Field("searchRefreshers").GetValue()).Cast<object>().Select(r =>
        {
            var search = Traverse.Create(r).Field("search").GetValue();
            var result = Traverse.Create(search).Field("result").GetValue();
            return new
            {
                name = Traverse.Create(search).Field<string>("name").Value,
                type = r.GetType().Name,
                period = Traverse.Create(r).Field<int>("period").Value,
                permanent = Traverse.Create(r).Field<bool>("permanent").Value,
                results = ((ICollection)Traverse.Create(result).Field("allThings").GetValue()).Count,
                last_remake_tick = Traverse.Create(search).Field<int>("lastRemakeTick").Value,
            };
        }).ToArray();
        return new { tick = Find.TickManager.TicksGame, refreshers };
    }

    private static object FindLibComp()
    {
        var comp = Current.Game.components.FirstOrDefault(c => c.GetType().FullName == FindLibNamespace + "TDFindLibGameComp");
        Require(comp != null, "TD Find Lib's game component is not loaded");
        return comp;
    }

    // A query made as the library's query menu makes it, with an option chosen when given.
    private static object Query(string type, Def option)
    {
        var maker = AccessTools.TypeByName(FindLibNamespace + "ThingQueryMaker");
        var query = AccessTools.Method(maker, "MakeQuery", Type.EmptyTypes).MakeGenericMethod(AccessTools.TypeByName(FindLibNamespace + type))
            .Invoke(null, null);
        if (option != null)
        {
            Traverse.Create(query).Property("sel").SetValue(option);
            // As the menu does after a choice: the stat query's value range becomes the stat's full range.
            AccessTools.Method(query.GetType(), "PostChosen")?.Invoke(query, null);
        }

        return query;
    }
}
