using System.Collections;
using System.Linq;
using HarmonyLib;
using LudeonTK;
using Verse;

namespace LiveTests;

// Nuzzle Me keeps each animal's petting cooldown in a static dictionary that is never saved and is cleared whenever a
// game loads: what one peer holds.
public static partial class Actions
{
    /// <summary>This game's Nuzzle Me cooldowns: animal ID and the tick each ends.</summary>
    [DebugAction(Category, "Live: nuzzle cooldowns", allowedGameStates = AllowedGameStates.Playing)]
    public static void NuzzleCooldownsRequest()
    {
        var field = AccessTools.Field(AccessTools.TypeByName("NuzzleMe.NuzzleCooldownManager"), "cooldowns");
        Require(field != null, "Nuzzle Me's cooldowns are not loaded");
        var cooldowns = ((IDictionary)field.GetValue(null)).Cast<DictionaryEntry>()
            .ToDictionary(e => e.Key.ToString(), e => (int)e.Value);
        Emit("nuzzle_cooldowns", new { tick = Find.TickManager.TicksGame, cooldowns });
    }
}
