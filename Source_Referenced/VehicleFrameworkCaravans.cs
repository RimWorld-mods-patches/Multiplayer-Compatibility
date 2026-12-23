using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Vehicles;
using Vehicles.World;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>
    /// Vehicle caravans of Vehicle Framework. The mod builds on the game's form caravan window, for which Multiplayer has
    /// a window of its own that shows a session shared by the players. The seats the mod lets players choose are kept with
    /// that session here; the mod itself keeps them only for the open window.
    /// </summary>
    [MpCompatRequireMod("SmashPhil.VehicleFramework")]
    internal static class VehicleFrameworkCaravans
    {
        private enum Departure
        {
            Form,
            Reform,
            ReformLeavingVehicles,
        }

        private class Seats
        {
            public List<AssignedSeat> list = [];
        }

        private static readonly ConditionalWeakTable<object, Seats> sessionSeats = new();

        private static Type sessionType, windowType;
        private static AccessTools.FieldRef<object, List<TransferableOneWay>> transferablesField;
        private static AccessTools.FieldRef<object, PlanetTile> startingTileField, destinationTileField;
        private static AccessTools.FieldRef<object, bool> uiDirtyField;
        private static MethodInfo prepareWindow, removeSession, sendInstantly, tryFormAndSend, leaveVehicles;

        public static void Patch()
        {
            // On the world map: pause (1) and repair (3); (Dev) down (5) or kill (7) a pawn, teleport (9), repair all (10).
            MpCompat.RegisterLambdaMethod(typeof(VehicleCaravan), nameof(VehicleCaravan.GetGizmos), 1, 3);
            MpCompat.RegisterLambdaMethod(typeof(VehicleCaravan), nameof(VehicleCaravan.GetGizmos), 5, 7, 9, 10).SetDebugOnly();

            // The order to go to a tile. The mod takes it over from the game before MP gets to sync it.
            MP.RegisterSyncMethod(typeof(VehicleFrameworkCaravans), nameof(SyncedOrderToTile));
            Prefix(AccessTools.DeclaredMethod(typeof(Patch_WorldPathing), "AutoOrderVehicleCaravanPathing"), nameof(PreOrderToTile));

            // Leaving the caravan's vehicles behind, from a window each player has for themselves
            MP.RegisterSyncMethod(typeof(VehicleFrameworkCaravans), nameof(SyncedLeaveVehicles));
            Prefix(AccessTools.DeclaredMethod(typeof(Dialog_StashVehicle), nameof(Dialog_StashVehicle.TransferPawns)), nameof(PreLeaveVehicles));

            // Forming a caravan
            sessionType = AccessTools.TypeByName("Multiplayer.Client.CaravanFormingSession");
            windowType = AccessTools.TypeByName("Multiplayer.Client.CaravanFormingProxy");
            transferablesField = AccessTools.FieldRefAccess<List<TransferableOneWay>>(sessionType, "transferables");
            startingTileField = AccessTools.FieldRefAccess<PlanetTile>(sessionType, "startingTile");
            destinationTileField = AccessTools.FieldRefAccess<PlanetTile>(sessionType, "destinationTile");
            uiDirtyField = AccessTools.FieldRefAccess<bool>(sessionType, "uiDirty");
            prepareWindow = AccessTools.DeclaredMethod(sessionType, "PrepareDummyDialog");
            removeSession = AccessTools.DeclaredMethod(sessionType, "Remove");
            tryFormAndSend = MpMethodUtil.GetLocalFunc(typeof(CaravanFormation), nameof(CaravanFormation.TrySendVehicleCaravan), localFunc: "TryFormAndSendCaravan");
            leaveVehicles = MpMethodUtil.GetLambda(typeof(CaravanFormation), nameof(CaravanFormation.TryShowConfirmLeaveVehiclesDialog), lambdaOrdinal: 1);

            MP.RegisterSyncMethod(typeof(VehicleFrameworkCaravans), nameof(SyncedSetVehicle));
            MP.RegisterSyncMethod(typeof(VehicleFrameworkCaravans), nameof(SyncedChooseRoute));
            MP.RegisterSyncMethod(typeof(VehicleFrameworkCaravans), nameof(SyncedDepart));

            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(sessionType, "ExposeData"), postfix: Own(nameof(PostExposeSession)));
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(sessionType, "Reset"), postfix: Own(nameof(PostResetSession)));

            // MP's window counts as opened before, for which the mod adds no tabs and does not take note of the window.
            // Without that, even a caravan with no vehicle can't be sent.
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Dialog_FormCaravan), nameof(Dialog_FormCaravan.PostOpen)), postfix: Own(nameof(PostOpenWindow)));

            // The checkbox of a vehicle, and the window it opens to pick seats. Both change the counts of the session.
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(TransferableVehicleWidget), nameof(TransferableVehicleWidget.DrawCard)),
                prefix: Own(nameof(PreDrawVehicle)), postfix: Own(nameof(PostDrawVehicle)));
            Prefix(AccessTools.DeclaredMethod(typeof(Dialog_AssignSeats), nameof(Dialog_AssignSeats.FinalizeSeats)), nameof(PreFinalizeSeats));

            MpCompat.harmony.Patch(MpMethodUtil.GetLocalFunc(typeof(Patch_FormCaravanDialog), nameof(Patch_FormCaravanDialog.WorldRoutePannerReroute), localFunc: "ChoseVehicleRoute"),
                postfix: Own(nameof(PostChooseRoute)));

            Prefix(tryFormAndSend, nameof(PreForm));
            Prefix(AccessTools.DeclaredMethod(typeof(CaravanFormation), nameof(CaravanFormation.ReformInstantly)), nameof(PreReform));
            Prefix(leaveVehicles, nameof(PreReformLeavingVehicles));

            // (Dev) Send instantly. MP syncs it, but the mod's own patch comes first, and depends on the open window.
            sendInstantly = AccessTools.DeclaredMethod(sessionType, "DebugTryFormCaravanInstantly");
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Dialog_FormCaravan), nameof(Dialog_FormCaravan.DebugTryFormCaravanInstantly)),
                prefix: new HarmonyMethod(typeof(VehicleFrameworkCaravans), nameof(PreFormInstantly)) { priority = Priority.First },
                finalizer: Own(nameof(FinalizeFormInstantly)));
        }

        private static HarmonyMethod Own(string name) => new(typeof(VehicleFrameworkCaravans), name);

        private static void Prefix(MethodInfo method, string prefix) => MpCompat.harmony.Patch(method, prefix: Own(prefix));

        #region Sessions and seats

        private static object SessionOf(Map map) => MP.GetLocalSessionManager(map).AllSessions.FirstOrDefault(s => s.GetType() == sessionType);

        private static List<AssignedSeat> SeatsOf(object session) => sessionSeats.GetOrCreateValue(session).list;

        // The window of the player who is at it, when it shows a session.
        private static bool AtWindow(out Map map)
        {
            map = CaravanFormation.formation?.Map;
            return MP.IsInMultiplayer && MP.InInterface && CaravanFormation.formation?.Dialog.GetType() == windowType;
        }

        // The seats the mod works with: those of the session, and in a reformed caravan also those who sit in a vehicle.
        private static void FillSeats(VehicleAssignment seats, object session, bool reform)
        {
            seats.Clear();
            if (reform)
            {
                foreach (var vehicle in transferablesField(session).Select(t => t.AnyThing).OfType<VehiclePawn>())
                foreach (var handler in vehicle.handlers)
                foreach (var pawn in handler.thingOwner)
                    seats.SetAssignment(new AssignedSeat(pawn, handler));
            }

            foreach (var seat in SeatsOf(session))
                seats.SetAssignment(seat);
        }

        private static void RefillOpenWindow(object session)
        {
            // The mod still remembers a window that has closed, whose map may be gone.
            if (CaravanFormation.formation is { } open && open.Dialog.GetType() == windowType && Find.Maps.Contains(open.Map)
                && SessionOf(open.Map) == session)
                FillSeats(CaravanHelper.assignedSeats, session, open.Reform);
        }

        // Players who join while a caravan is being put together need its seats too.
        private static void PostExposeSession(object __instance)
        {
            var seats = sessionSeats.GetOrCreateValue(__instance);
            Scribe_Collections.Look(ref seats.list, "mpCompatVehicleSeats", LookMode.Deep);
            seats.list ??= [];
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
                seats.list.RemoveAll(s => s?.pawn == null || s.handler == null);
        }

        private static void PostResetSession(object __instance)
        {
            if (MP.InInterface)
                return;

            SeatsOf(__instance).Clear();
            RefillOpenWindow(__instance);
        }

        private static void PostOpenWindow(Dialog_FormCaravan __instance, Map ___map, List<TabRecord> ___tabsList)
        {
            if (!MP.IsInMultiplayer || __instance.GetType() != windowType || SessionOf(___map) is not { } session)
                return;

            ___tabsList.Clear();
            Patch_FormCaravanDialog.CreateTabListPostOpen(__instance, ___map, ___tabsList, false);
            Patch_FormCaravanDialog.SetInitialTab(__instance);
            RefillOpenWindow(session);
        }

        #endregion

        #region Choosing vehicles and their seats

        private static void PreDrawVehicle(TransferableOneWay transferable, List<TransferableOneWay> ___pawns, ref (int vehicle, int[] pawns)? __state)
        {
            // Only a click changes anything.
            if (Event.current.type is not (EventType.Layout or EventType.Repaint) && AtWindow(out _))
                __state = (transferable.CountToTransfer, ___pawns.Select(t => t.CountToTransfer).ToArray());
        }

        private static void PostDrawVehicle(TransferableOneWay transferable, List<TransferableOneWay> ___pawns, (int vehicle, int[] pawns)? __state)
        {
            if (__state is not { } before || transferable.CountToTransfer == before.vehicle || !AtWindow(out var map))
                return;

            // The session's counts change in the command, alike for everyone.
            var selected = transferable.CountToTransfer > 0;
            transferable.ForceTo(before.vehicle);
            for (var i = 0; i < before.pawns.Length; i++)
                ___pawns[i].ForceTo(before.pawns[i]);

            RefillOpenWindow(SessionOf(map));
            SyncedSetVehicle(map, (VehiclePawn)transferable.AnyThing, selected, [], []);
        }

        private static bool PreFinalizeSeats(Dialog_AssignSeats __instance, ref string failReason, ref bool __result)
        {
            if (!AtWindow(out var map))
                return true;

            failReason = string.Empty;
            var vehicle = __instance.vehicle;
            if (vehicle.handlers.Any(h => h.role.RequiredForCaravan && __instance.PreAssignedCount(h) < h.role.SlotsToOperate))
            {
                failReason = "VF_CantAssignVehicle".Translate(vehicle.LabelCap);
                __result = false;
                return false;
            }

            var seats = __instance.Assignments;
            SyncedSetVehicle(map, vehicle, true, seats.Select(s => s.pawn.thingIDNumber).ToList(), seats.Select(s => s.handler.uniqueID).ToList());
            __result = true;
            return false;
        }

        // Pawns are sent by ID, since MP can't sync those who sit in a vehicle.
        private static void SyncedSetVehicle(Map map, VehiclePawn vehicle, bool selected, List<int> pawnIds, List<int> handlerIds)
        {
            if (vehicle == null || SessionOf(map) is not { } session)
                return;

            var transferables = transferablesField(session);
            var seats = SeatsOf(session);
            TransferableOneWay Row(int id) => transferables.FirstOrDefault(t => t.things.Any(o => o.thingIDNumber == id));

            foreach (var pawn in seats.Where(s => s.Vehicle == vehicle).Select(s => s.pawn).Concat(vehicle.AllPawnsAboard))
                Row(pawn.thingIDNumber)?.ForceTo(0);
            seats.RemoveAll(s => s.Vehicle == vehicle);

            for (var i = 0; i < pawnIds.Count; i++)
            {
                var row = Row(pawnIds[i]);
                var handler = vehicle.handlers.FirstOrDefault(h => h.uniqueID == handlerIds[i]);
                if (row?.AnyThing is not Pawn pawn || handler == null)
                    continue;

                seats.RemoveAll(s => s.pawn == pawn);
                seats.Add(new AssignedSeat(pawn, handler));
                row.ForceTo(1);
            }

            var vehicleRow = Row(vehicle.thingIDNumber);
            vehicleRow?.ForceTo(selected ? vehicleRow.GetMaximumToTransfer() : 0);
            uiDirtyField(session) = true;
            RefillOpenWindow(session);
        }

        #endregion

        #region Route

        // The mod's own planner knows which way out of the map a vehicle can take, so its choice of both tiles is kept.
        private static void PostChooseRoute()
        {
            if (!AtWindow(out var map))
                return;

            var (from, to) = (CaravanFormation.formation.StartingTile, CaravanFormation.formation.DestinationTile);
            SyncedChooseRoute(map, from.tileId, from.Valid ? from.Layer.LayerID : 0, to.tileId, to.Valid ? to.Layer.LayerID : 0);
        }

        // As numbers, like the targets of flying vehicles.
        private static void SyncedChooseRoute(Map map, int startingTile, int startingLayer, int destinationTile, int destinationLayer)
        {
            if (SessionOf(map) is not { } session)
                return;

            startingTileField(session) = startingTile < 0 ? PlanetTile.Invalid : new PlanetTile(startingTile, startingLayer);
            destinationTileField(session) = destinationTile < 0 ? PlanetTile.Invalid : new PlanetTile(destinationTile, destinationLayer);
            uiDirtyField(session) = true;
        }

        #endregion

        #region Departure

        // The mod asks the player about its warnings before each of these, which stays with that player.
        private static bool PreForm(ref bool __result)
        {
            // Not sent yet: the window closes once the session is gone.
            __result = false;
            return !Depart(Departure.Form);
        }

        private static bool PreReform() => !Depart(Departure.Reform);

        private static bool PreReformLeavingVehicles() => !Depart(Departure.ReformLeavingVehicles);

        private static bool Depart(Departure how)
        {
            if (!AtWindow(out var map))
                return false;

            SyncedDepart(map, (int)how);
            return true;
        }

        private static void SyncedDepart(Map map, int how)
        {
            if (SessionOf(map) is not { } session)
                return;

            var before = UseSeats(session, (Departure)how != Departure.Form);
            try
            {
                var window = (Dialog_FormCaravan)prepareWindow.Invoke(session, []);
                CaravanFormation.formation = new FormationInfo(window, map);
                CaravanFormation.formation.RecacheTransferables();
                if (Leaves((Departure)how, window))
                    removeSession.Invoke(session, []);
            }
            finally
            {
                Restore(before);
            }
        }

        private static bool Leaves(Departure how, Dialog_FormCaravan window)
        {
            if (how == Departure.Form)
                return (bool)tryFormAndSend.Invoke(null, []);

            // Neither of these says whether the caravan left, only this check stops them.
            if (!CaravanFormation.CheckForErrors())
                return false;

            if (how == Departure.Reform)
            {
                CaravanFormation.ReformInstantly();
                return true;
            }

            var confirmed = Activator.CreateInstance(leaveVehicles.DeclaringType!);
            AccessTools.GetDeclaredFields(leaveVehicles.DeclaringType).Single(f => f.FieldType == typeof(Dialog_FormCaravan)).SetValue(confirmed, window);
            leaveVehicles.Invoke(confirmed, []);
            return true;
        }

        // What the mod keeps for the player's own window, set aside while a command works with the session.
        private static (FormationInfo formation, VehicleAssignment seats) UseSeats(object session, bool reform)
        {
            var before = (CaravanFormation.formation, CaravanHelper.assignedSeats);
            CaravanFormation.formation = null;
            CaravanHelper.assignedSeats = new VehicleAssignment();
            FillSeats(CaravanHelper.assignedSeats, session, reform);
            return before;
        }

        private static void Restore((FormationInfo formation, VehicleAssignment seats) before)
        {
            CaravanFormation.formation = before.formation;
            CaravanHelper.assignedSeats = before.seats;
        }

        private static bool PreFormInstantly(Dialog_FormCaravan __instance, Map ___map, bool ___reform, ref (FormationInfo formation, VehicleAssignment seats)? __state)
        {
            if (!MP.IsInMultiplayer || SessionOf(___map) is not { } session)
                return true;

            if (MP.InInterface)
            {
                sendInstantly.Invoke(session, []);
                return false;
            }

            __state = UseSeats(session, ___reform);
            CaravanFormation.formation = new FormationInfo(__instance, ___map);
            return true;
        }

        private static void FinalizeFormInstantly(ref bool __result, (FormationInfo formation, VehicleAssignment seats)? __state)
        {
            if (__state is not { } before)
                return;

            // The mod never says that its caravan left, for which MP waits to end the session.
            if (CaravanFormation.formation?.vehicles is { Count: > 0 } vehicles && vehicles.All(v => !v.Spawned))
                __result = true;
            Restore(before);
        }

        #endregion

        #region Orders on the world map

        private static bool PreOrderToTile(Caravan c, PlanetTile tile, ref bool __result)
        {
            if (!MP.IsInMultiplayer || !MP.InInterface || c is not VehicleCaravan caravan)
                return true;

            SyncedOrderToTile(caravan, tile);
            __result = false;
            return false;
        }

        private static void SyncedOrderToTile(VehicleCaravan caravan, PlanetTile tile)
        {
            if (caravan is { Destroyed: false })
                Patch_WorldPathing.AutoOrderVehicleCaravanPathing(caravan, tile);
        }

        #endregion

        #region Leaving vehicles behind

        private static bool PreLeaveVehicles(Dialog_StashVehicle __instance, ref bool __result)
        {
            if (!MP.IsInMultiplayer || !MP.InInterface)
                return true;

            var taken = __instance.transferables.Where(t => t.HasAnyThing && t.CountToTransfer > 0).ToList();
            SyncedLeaveVehicles(__instance.caravan, taken.Select(t => t.AnyThing.thingIDNumber).ToList(), taken.Select(t => t.CountToTransfer).ToList());
            // Closes this player's window.
            __result = true;
            return false;
        }

        private static void SyncedLeaveVehicles(VehicleCaravan caravan, List<int> thingIds, List<int> counts)
        {
            if (caravan is not { Destroyed: false })
                return;

            var window = new Dialog_StashVehicle(caravan);
            window.CalculateAndRecacheTransferables();
            for (var i = 0; i < thingIds.Count; i++)
            {
                var row = window.transferables.FirstOrDefault(t => t.things.Any(o => o.thingIDNumber == thingIds[i]));
                row?.ForceTo(Mathf.Min(counts[i], row.GetMaximumToTransfer()));
            }

            StashedVehicle.Create(caravan, out _, window.transferables);
        }

        #endregion
    }
}
