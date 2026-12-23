using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Pick Up And Haul by Mehni</summary>
    /// <see href="https://github.com/Mehni/PickUpAndHaul/"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=1279012058"/>
    [MpCompatFor("Mehni.PickUpAndHaul")]
    public class PickupAndHaul
    {
        public PickupAndHaul(ModContentPack mod)
        {
            // Sorts carriedThings
            MpCompat.harmony.Patch(AccessTools.Method("PickUpAndHaul.JobDriver_UnloadYourHauledInventory:FirstUnloadableThing"),
                transpiler: new HarmonyMethod(typeof(PickupAndHaul), nameof(FirstUnloadableThingTranspiler)));

            // Colonists, and the jobs they find, read these in the tick, from each player's own settings.
            var settings = AccessTools.TypeByName("PickUpAndHaul.Settings");
            SyncedModSettings.Register(mod, AccessTools.TypeByName("PickUpAndHaul.Modbase"),
            [
                new SyncedModSettings.Setting<bool>("allowCorpses", Field<bool>(settings, "_allowCorpses")),
                new SyncedModSettings.Setting<bool>("allowAnimals", Field<bool>(settings, "_allowAnimals")),
                new SyncedModSettings.Setting<bool>("allowMechanoids", Field<bool>(settings, "_allowMechanoids")),
                new SyncedModSettings.Setting<float>("maximumOccupiedCapacityToConsiderHauling",
                    Field<float>(settings, "_maximumOccupiedCapacityToConsiderHauling")),
            ]);
        }

        private static AccessTools.FieldRef<T> Field<T>(Type settings, string name)
        {
            return AccessTools.StaticFieldRefAccess<T>(AccessTools.DeclaredField(settings, name));
        }

        private static IEnumerable<CodeInstruction> FirstUnloadableThingTranspiler(IEnumerable<CodeInstruction> instr)
        {
            var patched = false;
            foreach(var ci in instr)
            {
                yield return ci;
                if(!patched && ci.operand is MethodInfo m && m.Name.Contains("ThenBy"))
                {
                    yield return CodeInstruction.Call(typeof(PickupAndHaul), nameof(SortByThingIDNumber));
                    patched = true;
                }
            }

            if (!patched)
                throw new Exception("Failed patching Pickup and Haul: FirstUnloadableThing");
        }

        private static IOrderedEnumerable<Thing> SortByThingIDNumber(IOrderedEnumerable<Thing> carriedThings) => carriedThings.ThenBy(x => x.thingIDNumber);
    }
}