using System;
using HarmonyLib;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Vanilla Furniture Expanded - Power by Oskar Potocki and Sarg Bjornson</summary>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2062943477"/>
    /// <see href="https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Power"/>
    /// Contribution to Multiplayer Compatibility by Sokyran and Reshiram
    [MpCompatFor("VanillaExpanded.VFEPower")]
    class VanillaPowerExpanded
    {
        public VanillaPowerExpanded(ModContentPack mod)
        {
            // Violence generator
            var type = AccessTools.TypeByName("VanillaPowerExpanded.CompSoulsPowerPlant");
            MpCompat.RegisterLambdaMethod(type, "CompGetGizmosExtra", 1); // Toggle on/off

            // Generators read these in the tick, from each player's own settings. Only the placing player's game reads
            // tidalSeparation, but the helper has to know every setting the mod saves.
            var settings = AccessTools.TypeByName("VanillaPowerExpanded.VanillaPowerExpanded_Settings");
            SyncedModSettings.Register(mod, AccessTools.TypeByName("VanillaPowerExpanded.VanillaPowerExpanded_Mod"),
            [
                Setting<bool>(settings, "disableNuclearMeltdowns"),
                Setting<float>(settings, "nuclearOutputMultiplier"),
                Setting<float>(settings, "nuclearRadiationMultiplier"),
                Setting<float>(settings, "advSolarOutputMultiplier"),
                Setting<float>(settings, "fuelPerSoul"),
                Setting<float>(settings, "tidalOutputMultiplier"),
                Setting<float>(settings, "tidalSeparation"),
                Setting<float>(settings, "advWindmillOutputMultiplier"),
                Setting<float>(settings, "advWatermillOutputMultiplier"),
                Setting<float>(settings, "advGeothermalOutputMultiplier"),
            ]);
        }

        private static SyncedModSettings.Setting<T> Setting<T>(Type settings, string name)
            where T : struct, IConvertible
        {
            return new SyncedModSettings.Setting<T>(name, AccessTools.StaticFieldRefAccess<T>(AccessTools.DeclaredField(settings, name)));
        }
    }
}
