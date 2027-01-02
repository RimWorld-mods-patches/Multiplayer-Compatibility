using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using LudeonTK;
using Multiplayer.Client;
using Multiplayer.Client.Persistent;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using MP = Multiplayer.Client.Multiplayer;

namespace LiveTests;

// Vehicle Framework: orders to a flying vehicle, on the map and in the air, and where it lands.
public static partial class Actions
{
    private const string CaseSettlement = "settlement";

    // The settlement of a case goes by its name, which a peer that rejoins still has.
    private const string SettlementName = "Live test";

    private const string CaseSite = "site";

    private static Site SiteOfCase => Find.WorldObjects.Sites.SingleOrDefault(s => s.customLabel == SettlementName);

    private static Settlement SettlementOfCase => Find.WorldObjects.Settlements.SingleOrDefault(s => s.Name == SettlementName);

    private static void RegisterVehicleFlight()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlaceSettlement));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(PlaceSite));
        Sync.RegisterSyncMethod(typeof(Actions), nameof(ClearVehicleLog));
        GuiHarmony.Patch(AccessTools.Method("Vehicles.VehiclePawn:SpawnSetup"),
            postfix: new HarmonyMethod(typeof(Actions), nameof(LogVehicleSpawn)));
    }

    private static void LogVehicleSpawn(Pawn __instance)
    {
        worldLog.Add($"{Find.TickManager.TicksGame}: {__instance.def.defName} on map tile {__instance.Map.Tile.tileId} at {__instance.Position}");
    }

    /// <summary>Forgets, on every peer, where vehicles were seen so far: a peer that rejoined has seen none of it.</summary>
    [DebugAction(Category, "Live: clear vehicle log", allowedGameStates = AllowedGameStates.Playing)]
    public static void ClearVehicleLogRequest()
    {
        ClearVehicleLog();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ClearVehicleLog()
    {
        RequireSynchronized("Clearing the log must be synchronized");
        worldLog.Clear();
        worldSeen.Clear();
        Emit("vehicle_log_cleared", new { });
    }

    /// <summary>Founds a settlement of a hostile faction, or a "friendly" one, "steps" tiles from the colony, on every peer.</summary>
    [DebugAction(Category, "Live: place settlement", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PlaceSettlementRequest()
    {
        PlaceSettlement(Int(Request(), "steps", 3), Flag(Request(), "friendly"));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlaceSettlement(int steps, bool friendly)
    {
        RequireSynchronized("Founding a settlement must be synchronized");
        // A friendly one with room for the goodwill of a gift.
        var faction = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => !f.IsPlayer
            && f.HostileTo(Faction.OfPlayer) == !friendly && f.def.settlementGenerationWeight > 0
            && (!friendly || f.PlayerGoodwill <= 80));
        Require(faction != null, "No faction fits the settlement");
        var settlement = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
        settlement.Tile = TileToLandOn(steps);
        settlement.SetFaction(faction);
        settlement.Name = SettlementName;
        Find.WorldObjects.Add(settlement);
        Emit("settlement_placed", new { tile = settlement.Tile.tileId, faction = faction.def.defName });
    }

    /// <summary>Puts a site without enemies, a lump of ore, "steps" tiles from the colony, on every peer.</summary>
    [DebugAction(Category, "Live: place site", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void PlaceSiteRequest()
    {
        PlaceSite(Int(Request(), "steps", 3));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void PlaceSite(int steps)
    {
        RequireSynchronized("Making a site must be synchronized");
        var site = SiteMaker.MakeSite(DefDatabase<SitePartDef>.GetNamed("PreciousLump"), TileToLandOn(steps), null);
        site.customLabel = SettlementName;
        Find.WorldObjects.Add(site);
        Emit("site_placed", new { tile = site.Tile.tileId });
    }

    // The flattest one: the mod may land a vehicle at a map's edge under a roof, whose fall can destroy it.
    private static PlanetTile TileToLandOn(int steps)
    {
        return ReachableTiles(Find.Maps.First().Tile, [], steps).OrderBy(t => Find.WorldGrid[t].hilliness).First();
    }

    private static void ClearSettlement()
    {
        SettlementOfCase?.Destroy();
        SiteOfCase?.Destroy();
    }

    // "to" is a tile "steps" away, "camp", "settlement" or "site". The button starts a targeter on the world map, whose click hands
    // the button's owner the target and what to do there: the option with the label of "option", or the first.
    private static object Fly(int steps, string to, string option)
    {
        // In the air the button is the world object's.
        var flight = Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.GetType().Name == "AerialVehicleInFlight");
        var flyer = (Pawn)(flight == null ? NamedThing(Flyer) : ReadPath(flight, "vehicle"));
        if (flight == null)
        {
            SelectOnly(flyer);
        }

        var buttons = flight == null ? flyer.GetGizmos() : flight.GetGizmos();
        var button = buttons.OfType<Command>().FirstOrDefault(c => c.Label == "CommandLaunchGroup".Translate());
        Require(button != null, "The flying vehicle has no launch button");
        Press(button);
        var launcher = ReadPath(flyer, "CompVehicleLauncher");
        var goal = to switch
        {
            "camp" => new GlobalTargetInfo(Find.WorldObjects.AllWorldObjects.Single(o => o.def == WorldObjectDefOf.Camp)),
            CaseSettlement => new GlobalTargetInfo(SettlementOfCase),
            CaseSite => new GlobalTargetInfo(SiteOfCase),
            _ => new GlobalTargetInfo(ReachableTile(Find.Maps.First().Tile, [], steps)),
        };
        var options = ((IEnumerable)Call(launcher, "OptionsAt", goal)).Cast<object>().ToList();
        var chosen = option == null ? options.FirstOrDefault()
            : options.FirstOrDefault(o => ReadPath(o, "label").ToString() == option.Translate(goal.WorldObject.Label).ToString());
        Require(chosen != null, $"The flying vehicle can't do that there, only: {string.Join(", ", options.Select(o => ReadPath(o, "label")))}");
        var data = Activator.CreateInstance(AccessTools.Method(launcher.GetType(), "Launch").GetParameters()[0].ParameterType);
        ((IList)ReadPath(data, "targets")).Add(goal);
        var source = flight ?? launcher;
        source.GetType().GetInterfaces().First(i => i.Name.StartsWith("ITargeterSource"))
            .GetMethod("OnTargetingFinished").Invoke(source, [data, chosen]);
        // The click ends the world's targeter.
        CameraJumper.TryHideWorld();
        return new { tile = goal.Tile.tileId, option = ReadPath(chosen, "label").ToString() };
    }

    // The entry a player gets for a vehicle that waits over a map for them to say where it lands.
    private static void ChooseToLand()
    {
        var map = Find.Maps.Last();
        var session = map.MpComp().sessionManager.AllSessions.SingleOrDefault(s => s.GetType().Name == "FlyingVehicleTargetedLandingSession");
        Require(session != null, "No vehicle waits to land");
        ((FloatMenuOption)Call(session, "GetBlockingWindowOptions", new ColonistBar.Entry(null, map, 0))).action();
    }

    // A click with the landing targeter, on the first cell from the corner of the map where the vehicle may land.
    private static object ClickLanding()
    {
        var targeter = AccessTools.Property("Vehicles.LandingTargeter:Instance").GetValue(null);
        Require((bool)ReadPath(targeter, "IsTargeting"), "No landing place is being chosen");
        var map = (Map)ReadPath(targeter, "map");
        var state = AccessTools.Method(targeter.GetType(), "GetPosState");
        var cell = CellRect.WholeMap(map).ContractedBy(12).Cells
            .First(c => state.Invoke(targeter, [new LocalTargetInfo(c), false]).ToString() == "Valid");
        ((Delegate)ReadPath(targeter, "action")).DynamicInvoke(new LocalTargetInfo(cell), ReadPath(targeter, "landingRotation"));
        Call(targeter, "StopTargeting");
        return cell.ToString();
    }

    // One of the cheapest thing the settlement sells, chosen like in the trade window.
    private static object BuyOne()
    {
        var session = MP.WorldComp.trading.Single();
        MpTradeSession.SetTradeSession(session);
        try
        {
            var item = session.deal.AllTradeables.Where(t => !t.IsCurrency && t.TraderWillTrade && t.HasAnyThing && t.AnyThing is not Pawn
                && t.CountHeldBy(Transactor.Trader) > 0).MinBy(t => t.GetPriceFor(TradeAction.PlayerBuys));
            SyncFieldUtil.FieldWatchPrefix();
            SyncFields.SyncTradeableCount.Watch(new MpTransferableReference(session, item));
            item.AdjustTo(1);
            SyncFieldUtil.FieldWatchPostfix();
            return item.ThingDef.defName;
        }
        finally
        {
            MpTradeSession.SetTradeSession(null);
        }
    }

    // All of a def that the caravan carries, chosen like in the trade window once it shows gifts.
    private static void GiveAll(string def)
    {
        var session = MP.WorldComp.trading.Single();
        Require(session.giftMode, "The trade window does not show gifts");
        MpTradeSession.SetTradeSession(session);
        try
        {
            var item = session.deal.AllTradeables.Single(t => t.ThingDef?.defName == def);
            var count = item.CountHeldBy(Transactor.Colony);
            SyncFieldUtil.FieldWatchPrefix();
            SyncFields.SyncTradeableCount.Watch(new MpTransferableReference(session, item));
            item.AdjustTo(item.PositiveCountDirection == TransferablePositiveCountDirection.Destination ? count : -count);
            SyncFieldUtil.FieldWatchPostfix();
        }
        finally
        {
            MpTradeSession.SetTradeSession(null);
        }
    }

    private static object[] TradeStates()
    {
        return MP.WorldComp.trading.Select(t => (object)new
        {
            with = t.Label, negotiator = ThingName(t.playerNegotiator), gifts = t.giftMode,
            chosen = t.deal.AllTradeables.Where(i => !i.IsCurrency && i.CountToTransfer != 0).Select(i => $"{i.ThingDef.defName} {i.CountToTransfer}").ToArray(),
        }).ToArray();
    }

    // What the settlement of the case has to sell, once a visit has made its stock.
    private static object SettlementStock()
    {
        return SettlementOfCase?.trader is { EverVisited: true } trader
            ? trader.StockListForReading.GroupBy(t => t.def.defName).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Sum(t => t.stackCount))
            : null;
    }

    // The buttons of the flying vehicle's items tab: all of a thing with "count" 0, or that many of it.
    private static void DropInFlight(string def, int count)
    {
        var flight = Find.WorldObjects.AllWorldObjects.Single(o => o.GetType().Name == "AerialVehicleInFlight");
        var flyer = (Pawn)ReadPath(flight, "vehicle");
        var thing = flyer.inventory.innerContainer.FirstOrDefault(t => t.def.defName == def);
        Require(thing != null, $"The flying vehicle carries no {def}");
        var helper = AccessTools.TypeByName("Vehicles.World.AerialVehicleAbandonOrBanishHelper");
        var button = count == 0 ? "TryAbandonOrBanishViaInterface" : "TryAbandonSpecificCountViaInterface";
        AccessTools.Method(helper, button, [typeof(Thing), flight.GetType()]).Invoke(null, [thing, flight]);
        if (count == 0)
        {
            var asked = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Last();
            asked.Close(doCloseSound: false);
            asked.buttonAAction();
        }
        else
        {
            var slider = Find.WindowStack.Windows.OfType<Dialog_Slider>().Last();
            slider.Close(doCloseSound: false);
            ((Action<int>)ReadPath(slider, "confirmAction"))(count);
        }
    }
}
