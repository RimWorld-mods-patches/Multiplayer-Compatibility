using System;
using HarmonyLib;
using Multiplayer.API;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Defensive Positions - Forked by GonDragon</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3550360467"/>
[MpCompatFor("gondragon.defensivepositions")]
internal class DefensivePositions
{
    private const string Namespace = "DefensivePositions.";

    private static Type _mapComponentType;

    private static FastInvokeHandler _getOrAddPawnHandler;

    private static AccessTools.FieldRef<object, Pawn> _handlerOwner;

    private static AccessTools.FieldRef<object, object> _squadHandler;

    private static AccessTools.FieldRef<object, MapComponent> _squadHandlerMapComponent;

    // The loader passes the mod's content pack; this patch has no use for it.
    public DefensivePositions(ModContentPack _)
    {
        _mapComponentType = AccessTools.TypeByName(Namespace + "DefensivePositionsMapComponent");
        var positionsType = AccessTools.TypeByName(Namespace + "PawnSavedPositions");
        var handlerType = AccessTools.TypeByName(Namespace + "PawnSavedPositionHandler");
        var squadHandlerType = AccessTools.TypeByName(Namespace + "PawnSquadHandler");
        if (_mapComponentType == null || positionsType == null || handlerType == null || squadHandlerType == null)
        {
            Log.Error("Defensive Positions: one of its types is missing, so compat patches nothing for the mod.");
            return;
        }

        _getOrAddPawnHandler = MethodInvoker.GetHandler(AccessTools.DeclaredMethod(_mapComponentType, "GetOrAddPawnHandler"));
        _squadHandler = AccessTools.FieldRefAccess<object>(_mapComponentType, "squadHandler");
        _handlerOwner = AccessTools.FieldRefAccess<Pawn>(positionsType, "owner");
        _squadHandlerMapComponent = AccessTools.FieldRefAccess<MapComponent>(squadHandlerType, "mapComponent");

        // The button and its menu save and clear a colonist's slots in the map component of the peer that uses them.
        // Both read the cell from the colonist's own position or drafted destination, which every peer has alike.
        MP.RegisterSyncMethod(handlerType, "SetDefensivePosition");
        MP.RegisterSyncMethod(handlerType, "DiscardSavedPosition");
        MP.RegisterSyncWorker<object>(SyncHandler, handlerType);

        // Advanced mode is a world component's switch, flipped in the map component's next tick once it is scheduled.
        MP.RegisterSyncMethod(_mapComponentType, "ScheduleAdvancedModeToggle");

        // Ctrl+<n> gives squad n the things the player selected, or clears it when nothing is. The selection is the
        // player's own, so it is read before the call and sent with it. Selecting a squad with <n> stays local.
        MP.RegisterSyncMethod(squadHandlerType, "ReassignSquadMembers");
        MP.RegisterSyncMethod(squadHandlerType, "ClearSquad");
        MP.RegisterSyncWorker<object>(SyncSquadHandler, squadHandlerType);
    }

    // A colonist's handler, by its owner. Drawing the button adds an empty handler on the drawing peer, so the peer
    // that reads may have none yet: it adds one, as drawing would.
    private static void SyncHandler(SyncWorker sync, ref object handler)
    {
        if (sync.isWriting)
        {
            sync.Write(_handlerOwner(handler));
        }
        else
        {
            var owner = sync.Read<Pawn>();
            handler = _getOrAddPawnHandler(owner.Map.GetComponent(_mapComponentType), owner);
        }
    }

    private static void SyncSquadHandler(SyncWorker sync, ref object squadHandler)
    {
        if (sync.isWriting)
        {
            sync.Write(_squadHandlerMapComponent(squadHandler));
        }
        else
        {
            squadHandler = _squadHandler(sync.Read<MapComponent>());
        }
    }
}
