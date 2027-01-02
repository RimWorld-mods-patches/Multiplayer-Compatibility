using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Vanilla Factions Expanded - Settlers by Oskar Potocki, LimeTreeSnake, Kikohi</summary>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=2052918119"/>
    /// <see href="https://github.com/Vanilla-Expanded/VanillaFactionsExpanded-Settlers"/>
    [MpCompatFor("OskarPotocki.VanillaFactionsExpanded.SettlersModule")]
    class VanillaFactionsSettlers
    {
        private static AccessTools.FieldRef<object> _settings;
        private static AccessTools.FieldRef<object, int> _minReward;
        private static AccessTools.FieldRef<object, int> _maxReward;
        private static AccessTools.FieldRef<object, bool> _chemsined;

        public VanillaFactionsSettlers(ModContentPack mod)
        {
            var type = AccessTools.TypeByName("VFE_Settlers.Utilities.UtilityEvent");

            // Protection fee event. Multiplayer itself makes the dialog of a map's incident one that all players share.
            ProtectionFeeChoices.Patch(type);
            // Caravan gizmo - turn in wanted criminal to settlement. The criminal is gone when two players press it at once.
            MpCompat.RegisterLambdaDelegate(type, "CommandTurnInWanted", 0)[0].CancelIfAnyFieldNull();
            // Five fingers fillet table
            PatchingUtilities.PatchUnityRand("VFE_Settlers.JobGivers.JobDriver_PlayFiveFingerFillet:WatchTickAction", false);

            // Read from each player's own file while the game runs: the range of a new bounty, and whether a muffalo goes
            // for chemshine.
            var modType = AccessTools.TypeByName("VFE_Settlers.VFESMod");
            var settingsType = AccessTools.TypeByName("VFE_Settlers.VFESModSettings");
            _settings = AccessTools.StaticFieldRefAccess<object>(AccessTools.DeclaredField(modType, "settings"));
            _minReward = AccessTools.FieldRefAccess<int>(settingsType, "MinReward");
            _maxReward = AccessTools.FieldRefAccess<int>(settingsType, "MaxReward");
            _chemsined = AccessTools.FieldRefAccess<bool>(settingsType, "Chemsined");
            SyncedModSettings.Register(mod, modType,
            [
                new SyncedModSettings.Setting<int>("MinReward", () => ref _minReward(_settings())),
                new SyncedModSettings.Setting<int>("MaxReward", () => ref _maxReward(_settings())),
                new SyncedModSettings.Setting<bool>("Chemsined", () => ref _chemsined(_settings())),
            ]);
        }
    }

    /// <summary>
    /// The two answers to the protection fee, in a form that Multiplayer can save while the dialog is open, as it does when
    /// a player joins. The mod's own hold a list it cannot save, in a type it does not load. These hold the incident's
    /// parameters and the fee, and call the mod's own once a player chooses. It derives from IncidentWorker only because
    /// Multiplayer loads a dialog's actions from such types; there is never one.
    /// </summary>
    internal abstract class ProtectionFeeChoices : IncidentWorker
    {
        private static FastInvokeHandler _pay;
        private static FastInvokeHandler _refuse;
        private static FastInvokeHandler _silverInHome;
        private static string _payName;
        private static Type _closureType;
        private static AccessTools.FieldRef<object, IEnumerable<Thing>> _silver;
        private static AccessTools.FieldRef<object, int> _fee;
        private static AccessTools.FieldRef<object, IncidentParms> _parms;

        public static void Patch(Type utilityEvent)
        {
            var pay = MpMethodUtil.GetLambda(utilityEvent, "ProtectionFee", lambdaOrdinal: 0);
            var refuse = MpMethodUtil.GetLambda(utilityEvent, "ProtectionFee", lambdaOrdinal: 1);
            _pay = MethodInvoker.GetHandler(pay);
            _refuse = MethodInvoker.GetHandler(refuse);
            _payName = pay.Name;
            _silverInHome = MethodInvoker.GetHandler(
                AccessTools.DeclaredMethod("VFE_Settlers.Utilities.UtilityThing:GetSilverInHome"));

            _closureType = pay.DeclaringType;
            _silver = AccessTools.FieldRefAccess<IEnumerable<Thing>>(_closureType, "silver");
            _fee = AccessTools.FieldRefAccess<int>(_closureType, "fee");
            _parms = AccessTools.FieldRefAccess<IncidentParms>(_closureType, "parms");

            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(utilityEvent, "ProtectionFee"),
                transpiler: new HarmonyMethod(typeof(ProtectionFeeChoices), nameof(ReplaceAddWindow)));
        }

        private static IEnumerable<CodeInstruction> ReplaceAddWindow(IEnumerable<CodeInstruction> instr, MethodBase baseMethod)
        {
            return instr.ReplaceMethod(
                AccessTools.DeclaredMethod(typeof(WindowStack), nameof(WindowStack.Add)),
                AccessTools.DeclaredMethod(typeof(ProtectionFeeChoices), nameof(AddFeeDialog)),
                baseMethod, expectedReplacements: 1);
        }

        private static void AddFeeDialog(WindowStack windows, Window window)
        {
            foreach (var option in ((Dialog_NodeTree)window).curNode.options)
            {
                var closure = option.action?.Target;
                if (closure?.GetType() != _closureType)
                {
                    continue;
                }

                option.action = option.action.Method.Name == _payName
                    ? Pay(_parms(closure), _fee(closure))
                    : Refuse(_parms(closure), _fee(closure));
            }

            windows.Add(window);
        }

        // Two methods, so that each action holds the parameters and nothing else.
        private static Action Pay(IncidentParms parms, int fee) => () => _pay(Closure(parms, fee));

        private static Action Refuse(IncidentParms parms, int fee) => () => _refuse(Closure(parms, fee));

        // The mod too counts the silver when a player answers, not when the dialog opens.
        private static object Closure(IncidentParms parms, int fee)
        {
            var closure = Activator.CreateInstance(_closureType);
            _silver(closure) = (IEnumerable<Thing>)_silverInHome(null, (Map)parms.target);
            _fee(closure) = fee;
            _parms(closure) = parms;
            return closure;
        }
    }
}
