using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LiveTests;

/// <summary>
/// What Nice Health Tab's buttons do when clicked, for the harness's gui action to call while the tab draws the button's
/// row: each method takes the pawn whose tab is open. The mod's own calls go through its NHTSync class, which the 1.7
/// build no longer registers with Multiplayer, so they are called by reflection, as the mod calls them.
/// </summary>
public static class NiceHealthTabUi
{
    private const string Sync = "NiceHealthTab.NHTSync";

    // The self-tend row's checkbox.
    public static void ToggleSelfTend(Pawn pawn)
    {
        CallSync("SetSelfTend", pawn, !pawn.playerSettings.selfTend);
    }

    // An option of the food row's menu: the first food policy the pawn does not follow.
    public static void ChooseOtherFoodPolicy(Pawn pawn)
    {
        var current = pawn.foodRestriction.CurrentFoodPolicy;
        var other = Current.Game.foodRestrictionDatabase.AllFoodRestrictions.FirstOrDefault(p => p != current);
        if (other == null)
        {
            throw new InvalidOperationException("The game has only one food policy");
        }

        CallSync("SetFoodPolicy", pawn, other.id);
    }

    // The medicine row's dropdown, in the mod's default style: vanilla's menu, whose options Multiplayer watches.
    public static void ChooseHerbalOrWorse(Pawn pawn)
    {
        var generate = AccessTools.Method(typeof(MedicalCareUtility), "MedicalCareSelectButton_GenerateMenu");
        var menu = (IEnumerable<Widgets.DropdownMenuElement<MedicalCareCategory>>)generate.Invoke(null, [pawn]);
        var element = menu.FirstOrDefault(e => e.payload == MedicalCareCategory.HerbalOrWorse);
        if (element.option?.action == null)
        {
            throw new InvalidOperationException("The medical care menu has no HerbalOrWorse option");
        }

        element.option.action();
    }

    // The Operations tab's add buttons create surgery bills through vanilla, which Multiplayer syncs.
    public static void AddAnesthetize(Pawn pawn)
    {
        HealthCardUtility.CreateSurgeryBill(pawn, DefDatabase<RecipeDef>.GetNamed("Anesthetize"), null, null, false);
    }

    // A peg leg is never on the map, so the bill stays queued.
    public static void AddPegLeg(Pawn pawn)
    {
        var leg = pawn.RaceProps.body.GetPartsWithDef(BodyPartDefOf.Leg).First();
        HealthCardUtility.CreateSurgeryBill(pawn, DefDatabase<RecipeDef>.GetNamed("InstallPegLeg"), leg, null, false);
    }

    // The pause button on the first surgery's icon.
    public static void SuspendFirstBill(Pawn pawn)
    {
        CallSync("SetBillSuspended", pawn, 0, true);
    }

    // Dragging the second surgery above the first: the new order, as indexes into the old one.
    public static void MoveSecondBillFirst(Pawn pawn)
    {
        CallSync("ReorderMedicalBills", pawn, new[] { 1, 0 });
    }

    // The delete button on the first surgery's row.
    public static void DeleteFirstBill(Pawn pawn)
    {
        pawn.BillStack.Delete(pawn.BillStack.Bills[0]);
    }

    private static void CallSync(string method, params object[] args)
    {
        var target = AccessTools.Method(Sync + ":" + method);
        if (target == null)
        {
            throw new InvalidOperationException($"No {Sync}.{method}; is Nice Health Tab loaded?");
        }

        target.Invoke(null, args);
    }
}
