using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Caravan Mood Buff by Syrus</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2680751877"/>
[MpCompatFor("syrus.caravanmoodbuff")]
internal class CaravanMoodBuff
{
    public CaravanMoodBuff(ModContentPack mod)
    {
        // The mod keeps its settings, each player's own, nowhere but in the defs of its thoughts, which the pawns' moods
        // and memories follow in the tick.
        SyncedModSettings.Register(mod, AccessTools.TypeByName("CaravanMoodBuff.CaravanMoodBuff"),
        [
            MoodEffect("CaravanEventActive"),
            MoodEffect("CaravanTraveling"),
            MoodEffect("CaravanForming"),
            MoodEffect("CaravanEventSuccess"),
            Duration("CaravanEventSuccess"),
            MoodEffect("CaravanBattleWon"),
            Duration("CaravanBattleWon"),
        ]);
        LongEventHandler.ExecuteWhenFinished(DeclareMemories);
    }

    // The mod names no class for these thoughts. The game then takes them for memories if they last any time when it first
    // asks, for as long as it runs, so a player who joined a colony that had set 0 days would never get them again.
    private static void DeclareMemories()
    {
        Def("CaravanEventSuccess")().thoughtClass = typeof(Thought_Memory);
        Def("CaravanBattleWon")().thoughtClass = typeof(Thought_Memory);
    }

    private static SyncedModSettings.Setting MoodEffect(string thought)
    {
        var def = Def(thought);
        return new SyncedModSettings.Setting<float>(thought + "_MoodEffect", () => ref def().stages[0].baseMoodEffect);
    }

    private static SyncedModSettings.Setting Duration(string thought)
    {
        var def = Def(thought);
        return new SyncedModSettings.Setting<float>(thought + "_DurationDays", () => ref def().durationDays);
    }

    // The mod's own reference to the def, which the game fills in after compat loads.
    private static AccessTools.FieldRef<ThoughtDef> Def(string thought)
    {
        return AccessTools.StaticFieldRefAccess<ThoughtDef>(
            AccessTools.DeclaredField("CaravanMoodBuff.ThoughtDefOfCaravanMoodBuff:" + thought));
    }
}
