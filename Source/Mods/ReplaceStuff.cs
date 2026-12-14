using HarmonyLib;
using Multiplayer.API;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Replace Stuff - Continued by Memegoddess, a continuation of Uuugggg's Replace Stuff</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3526354009"/>
[MpCompatFor("Memegoddess.ReplaceStuff")]
internal class ReplaceStuff
{
    private static AccessTools.FieldRef<Designator, ThingDef> _replaceStuffDefField;

    // The loader passes the mod's content pack; this patch has no use for it.
    public ReplaceStuff(ModContentPack _)
    {
        // The stuff picked in the replace designator's menu. Multiplayer builds a new designator for each synced
        // designation, whose constructor resets the stuff to wood: send it with the designation.
        var type = AccessTools.TypeByName("Replace_Stuff.Designator_ReplaceStuff");
        _replaceStuffDefField = AccessTools.FieldRefAccess<ThingDef>(type, "stuffDef");
        MP.RegisterSyncWorker<Designator>(SyncReplaceStuffDesignator, type, shouldConstruct: true);
    }

    private static void SyncReplaceStuffDesignator(SyncWorker sync, ref Designator designator)
    {
        if (sync.isWriting)
        {
            sync.Write(_replaceStuffDefField(designator));
        }
        else
        {
            _replaceStuffDefField(designator) = sync.Read<ThingDef>();
        }
    }
}
