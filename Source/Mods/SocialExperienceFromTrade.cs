using System;
using HarmonyLib;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Social Experience from Trade by Krelinos</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3400608063"/>
[MpCompatFor("krelinos.socialexpfromtrade")]
internal class SocialExperienceFromTrade
{
    public SocialExperienceFromTrade(ModContentPack mod)
    {
        // A deal gives its negotiator experience by these, from each player's own settings. NotifyPlayer, a message on
        // the player's own screen, stays theirs. GlobalMultiplier is only what the mod gives the buying and selling ones
        // when it loads a settings file without them.
        var settings = AccessTools.TypeByName("SocialEXPFromTrade.Settings");
        SyncedModSettings.Register(mod, AccessTools.TypeByName("SocialEXPFromTrade.SocialEXPFromTrade"),
        [
            Determiner("BuyingDeterminer"),
            Determiner("SellingDeterminer"),
            Multiplier("InspiredMultiplier"),
            Multiplier("BuyingMultiplier"),
            Multiplier("SellingMultiplier"),
            new SyncedModSettings.Setting<bool>("RespectDailyLearningLimit",
                AccessTools.StaticFieldRefAccess<bool>(AccessTools.DeclaredField(settings, "RespectDailyLearningLimit"))),
        ]);

        SyncedModSettings.Setting Determiner(string name)
        {
            var field = AccessTools.DeclaredField(settings, name);
            return new SyncedModSettings.Setting<int>(name, AccessTools.StaticFieldRefAccess<int>(field),
                valid: value => Enum.IsDefined(field.FieldType, value));
        }

        SyncedModSettings.Setting Multiplier(string name)
        {
            // The window's sliders round to one decimal each time they draw.
            return new SyncedModSettings.Setting<float>(name,
                AccessTools.StaticFieldRefAccess<float>(AccessTools.DeclaredField(settings, name)),
                (a, b) => Math.Round(a, 1) == Math.Round(b, 1));
        }
    }
}
