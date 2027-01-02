using Verse;

namespace LiveTests;

// Vanilla Furniture Expanded - Security: what a concealed barrier does, for waits.
public static partial class Actions
{
    // The barrier's cooldown between transitions, from its def.
    private const int BarrierCooldown = 10 * 60;

    private static void RegisterBarriers()
    {
        // The barrier "thing" can start its next transition: it has power, is in none and is past the cooldown.
        ExactConditions["barrier ready"] = request =>
        {
            var barrier = BarrierNamed(Str(request, "thing"));
            var power = barrier.parent.GetComp<RimWorld.CompPowerTrader>();
            return () => power.PowerOn && (int)ReadPath(barrier, "transitionTicks") == 0
                && Find.TickManager.TicksGame - (int)ReadPath(barrier, "lastUsedTick") >= BarrierCooldown;
        };
        // It is down, or up without "submerged".
        ExactConditions["barrier submerged"] = request =>
        {
            var barrier = BarrierNamed(Str(request, "thing"));
            var submerged = Flag(request, "submerged");
            return () => (bool)ReadPath(barrier, "submerged") == submerged;
        };
    }

    private static ThingComp BarrierNamed(string name)
    {
        var comp = (NamedThing(name) as ThingWithComps)?.AllComps.Find(c => c.GetType().Name == "CompConcealed");
        Require(comp != null, $"{name} is no concealed building");
        return comp;
    }
}
