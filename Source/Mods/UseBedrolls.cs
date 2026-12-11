using Verse;

namespace Multiplayer.Compat;

/// <summary>Use Bedrolls - Continued by Memegoddess</summary>
/// <remarks>Syncs the drafted pick-up button and the owner cards' cancel options</remarks>
/// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3534169351"/>
[MpCompatFor("Memegoddess.UseBedrolls")]
public class UseBedrollsCompat
{
    public UseBedrollsCompat(ModContentPack mod)
    {
        // Pick back up bed (drafted colonist with a placed bedroll): starts the TakeBedroll job.
        MpCompat.RegisterLambdaDelegate("UseBedrolls.PickBackUpBedGizmo", "Postfix", 0);
        // Owner card on a travelling colonist's home bed: right-click cancel forgets the home bed.
        MpCompat.RegisterLambdaDelegate("UseBedrolls.TempBedGizmo", "Postfix", 0);
        // Owner card on a placed bedroll: right-click cancel forgets who carries it.
        MpCompat.RegisterLambdaDelegate("UseBedrolls.TravelerBedGizmo", "Postfix", 0);
    }
}
