using System;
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
    /// <summary>Trade Ships Drop Spot by Smash Phil</summary>
    /// <see href="https://github.com/SmashPhil/TradeShips-Drop-Spot"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=1969732297"/>
    [MpCompatFor("smashphil.dropspot")]
    public class TradeShipsDropSpot
    {
        private static HashSet<Type> spotTypes;

        public TradeShipsDropSpot(ModContentPack mod)
        {
            // The mod keeps one drop spot per map: a new spot's constructor destroys the old one on Find.CurrentMap,
            // the map the local player views, not the one the spot is placed on. In multiplayer the constructor looks
            // at no map, and once the new spot spawns, the old one on its own map is destroyed. The mod ships a root
            // and a 1.6 assembly of the same name, and 1.7 loads the 1.6 one: every loaded type of the spot's name is
            // patched, whichever it is.
            spotTypes = new HashSet<Type>(
                AccessTools.AllTypes().Where(t => t.FullName == "DropSpot.DropSpotIndicator"));
            foreach (var type in spotTypes)
            {
                MpCompat.harmony.Patch(AccessTools.DeclaredConstructor(type, []),
                    transpiler: new HarmonyMethod(typeof(TradeShipsDropSpot), nameof(NoViewedMapInMultiplayer)));
            }

            // The spot does not override SpawnSetup, so this patches Building's, for every building; the postfix
            // returns at once for any other.
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(typeof(Building), nameof(Building.SpawnSetup)),
                postfix: new HarmonyMethod(typeof(TradeShipsDropSpot), nameof(ReplaceSpotOnOwnMap)));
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
            if (!MP.IsInMultiplayer || respawningAfterLoad || !spotTypes.Contains(__instance.GetType()))
                return;

            // The new spot is already listed among the map's buildings.
            var spotType = __instance.GetType();
            var old = map.listerBuildings.allBuildingsColonist
                .FirstOrDefault(b => b != __instance && spotType.IsInstanceOfType(b));
            if (old == null)
                return;

            old.Destroy();
            Messages.Message("DropSpotDestroyed".Translate(), MessageTypeDefOf.NeutralEvent, false);
        }
    }
}
