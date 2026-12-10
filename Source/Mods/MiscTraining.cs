using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Misc. Training by HaploX1</summary>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=717575199"/>
    [MpCompatFor("Haplo.Miscellaneous.Training")]
    class MiscTraining
    {
        public MiscTraining(ModContentPack mod)
        {
            PatchingUtilities.PatchPushPopRand("TrainingFacility.JobDriver_Archery:ShootArrow");

            // Repair toggle (0) and auto-rearm toggle (2); 1 is the auto-rearm button's isActive getter
            MpCompat.RegisterLambdaMethod("TrainingFacility.Building_ShootingRange", "GetGizmos", 0, 2);
            // Repair toggle
            MpCompat.RegisterLambdaMethod("TrainingFacility.Building_MartialArtsTarget", "GetGizmos", 0);
        }
    }
}
