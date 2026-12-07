using System;
using System.Runtime.CompilerServices;
using LudeonTK;
using Multiplayer.Client;
using RimWorld;
using Verse;

namespace LiveTests;

// Multiplayer Compatibility's own test mod actions.
public static partial class Actions
{
    static partial void RegisterCasePack()
    {
        Sync.RegisterSyncMethod(typeof(Actions), nameof(GiveNamed));
    }

    /// <summary>Puts "count" of item "def" into the inventory of the named pawn "to", on every peer.</summary>
    [DebugAction(Category, "Live: give", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    public static void GiveRequest()
    {
        var request = Request();
        var def = DefDatabase<ThingDef>.GetNamedSilentFail(Str(request, "def") ?? "");
        Require(def != null, $"Unknown def {Str(request, "def")}");
        GiveNamed(Str(request, "to"), def.defName, request.GetProperty("count").GetInt32());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void GiveNamed(string to, string defName, int count)
    {
        RequireSynchronized("Giving must be synchronized");
        var pawn = NamedThing(to) as Pawn;
        Require(pawn?.inventory != null, $"{to} is not a pawn with an inventory");
        var def = DefDatabase<ThingDef>.GetNamed(defName);
        var left = count;
        while (left > 0)
        {
            var stack = ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
            stack.stackCount = Math.Min(left, def.stackLimit);
            left -= stack.stackCount;
            Require(pawn.inventory.innerContainer.TryAdd(stack), $"{to} could not take {defName}");
        }

        Emit("given", new { to, def = defName, count, mass = MassUtility.GearAndInventoryMass(pawn), capacity = MassUtility.Capacity(pawn) });
    }
}
