using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.API;
using RimWorld;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>[PL] Trading Spot by ProgrammerLily, a continuation of Kiame Vivacity's Trading Spot</summary>
    /// <see href="https://github.com/sam2332/rimworld-tradingspot"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3507108484"/>
    [MpCompatFor("tradingpost.programmerlily.com")]
    public class TradingSpot
    {
        private const string SpotDefName = "TradingSpot";

        private static System.Type spotType;

        public TradingSpot(ModContentPack mod)
        {
            // The mod keeps one spot per map: a new spot's constructor destroys the old one on Find.CurrentMap, the map
            // the local player views, not the one the spot is built on. In multiplayer the constructor looks at no map,
            // and once the new spot spawns, the old one on its own map is destroyed.
            spotType = AccessTools.TypeByName("TradingSpot.TradingSpot");
            MpCompat.harmony.Patch(AccessTools.DeclaredConstructor(spotType, []),
                transpiler: new HarmonyMethod(typeof(TradingSpot), nameof(NoViewedMapInMultiplayer)));

            // The spot does not override SpawnSetup, so this patches Building's, for every building; the postfix
            // returns at once for any other.
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Building), nameof(Building.SpawnSetup)),
                postfix: new HarmonyMethod(typeof(TradingSpot), nameof(ReplaceSpotOnOwnMap)));
        }

        // A constructor runs inside the tick or a command, where each player views their own map, and when a game
        // loads: in multiplayer it gets no map, so it destroys nothing.
        private static Map CurrentMapOutsideMultiplayer(Game game) => MP.IsInMultiplayer ? null : game.CurrentMap;

        private static IEnumerable<CodeInstruction> NoViewedMapInMultiplayer(IEnumerable<CodeInstruction> instr,
            MethodBase baseMethod)
        {
            var target = AccessTools.DeclaredPropertyGetter(typeof(Game), nameof(Game.CurrentMap));
            var replacement = MpMethodUtil.MethodOf(CurrentMapOutsideMultiplayer);
            var replacedCount = 0;

            foreach (var ci in instr)
            {
                if (ci.Calls(target))
                {
                    ci.opcode = OpCodes.Call;
                    ci.operand = replacement;
                    replacedCount++;
                }

                yield return ci;
            }

            // Once for the null check and once for the map's buildings.
            const int expected = 2;
            if (replacedCount != expected)
            {
                Log.Warning("Patched incorrect number of Game.CurrentMap calls "
                    + $"(patched {replacedCount}, expected {expected}) "
                    + $"for method {baseMethod.DeclaringType?.Name}:{baseMethod.Name}");
            }
        }

        private static void ReplaceSpotOnOwnMap(Building __instance, Map map, bool respawningAfterLoad)
        {
            if (!MP.IsInMultiplayer || respawningAfterLoad || __instance.GetType() != spotType)
                return;

            // The new spot is already listed among the map's buildings.
            var old = map.listerBuildings.allBuildingsColonist
                .FirstOrDefault(b => b != __instance && b.def.defName == SpotDefName);
            if (old == null)
                return;

            old.Destroy();
            Messages.Message("TradingSpot.AlreadyOnMap".Translate(), MessageTypeDefOf.NegativeEvent);
        }
    }
}
