using System;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace Multiplayer.Compat;

/// <summary>Destroy Item by Garwel</summary>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2423311270"/>
[MpCompatFor("garwel.destroyitem")]
internal class DestroyItem
{
    private static AccessTools.FieldRef<float> _speed;
    private static AccessTools.FieldRef<object, float> _speedPower;

    public DestroyItem(ModContentPack mod)
    {
        // The destroy job and its work giver read these in the tick, from each player's own settings.
        var settings = AccessTools.TypeByName("DestroyItem.Settings");
        var modType = AccessTools.TypeByName("DestroyItem.DestroyItemMod");
        _speed = AccessTools.StaticFieldRefAccess<float>(AccessTools.DeclaredField(settings, "destructionSpeed"));
        _speedPower = AccessTools.FieldRefAccess<float>(modType, "destructionSpeedPower");

        SyncedModSettings.Register(mod, modType,
        [
            // The window's slider sets the speed's power of ten in steps of 0.1, and rewrites the speed from it each
            // time it draws.
            new SyncedModSettings.Setting<float>("destructionSpeed", _speed, (a, b) => Power(a) == Power(b)),
            new SyncedModSettings.Setting<bool>("instantDestruction",
                AccessTools.StaticFieldRefAccess<bool>(AccessTools.DeclaredField(settings, "instantDestruction"))),
            new SyncedModSettings.Setting<int>("maxDestroyers",
                AccessTools.StaticFieldRefAccess<int>(AccessTools.DeclaredField(settings, "maxDestroyers"))),
        ], UpdateSlider);
    }

    // The slider's position is a field of its own, which the mod sets from the speed only at startup.
    private static void UpdateSlider(Mod mod)
    {
        _speedPower(mod) = Power(_speed());
    }

    private static float Power(float speed)
    {
        return (float)Math.Round(Mathf.Log10(speed), 1);
    }
}
