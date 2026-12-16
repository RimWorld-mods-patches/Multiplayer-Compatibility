using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Xml;
using HarmonyLib;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>TD Find Lib - Continued by Memegoddess</summary>
    /// <see href="https://github.com/MemeGoddess/RimWorld-TDFindLib"/>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3529443295"/>
    [MpCompatFor("memegoddess.tdfindlib")]
    public class TDFindLib
    {
        private const string RefreshersLabel = "refreshers";

        private static Type refresherType;
        private static Type querySearchType;
        private static Type refreshGroupType;
        private static AccessTools.FieldRef<object, object> searchRefreshersField;

        public TDFindLib(ModContentPack mod)
        {
            // The library saves a game's permanent search refreshers, but no save keeps them, in multiplayer or not. A
            // warm join loads a save, so after one no peer has any. These patches fix the save format in every game;
            // nothing else changes.
            refresherType = AccessTools.TypeByName("TD_Find_Lib.RefreshQuerySearch");
            querySearchType = AccessTools.TypeByName("TD_Find_Lib.QuerySearch");
            var compType = AccessTools.TypeByName("TD_Find_Lib.TDFindLibGameComp");
            refreshGroupType = AccessTools.TypeByName("TD_Find_Lib.RefreshGroup");
            searchRefreshersField = AccessTools.FieldRefAccess<object>(compType, "searchRefreshers");

            // A refresher saves its tag, a string, with Scribe_Deep, which only takes an IExposable: it logs an error
            // and writes nothing.
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(refresherType, nameof(IExposable.ExposeData)),
                transpiler: new HarmonyMethod(typeof(TDFindLib), nameof(SaveTagAsValue)));
            // The game component saves the refreshers as a list but loads them as a refresh group, which reads a node
            // the list does not have, so it loads none.
            MpCompat.harmony.Patch(AccessTools.DeclaredMethod(compType, nameof(GameComponent.ExposeData)),
                prefix: new HarmonyMethod(typeof(TDFindLib), nameof(LoadRefreshersAsList)));
        }

        private static IEnumerable<CodeInstruction> SaveTagAsValue(IEnumerable<CodeInstruction> instr,
            MethodBase baseMethod)
        {
            // Look<T>(ref T target, string label, params object[] ctorArgs), the overload without saveDestroyedThings.
            var target = typeof(Scribe_Deep).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m => m.Name == nameof(Scribe_Deep.Look) && m.GetParameters().Length == 3)
                .MakeGenericMethod(typeof(string));
            var replacement = MpMethodUtil.MethodOf(LookTag);
            var replacedCount = 0;

            foreach (var ci in instr)
            {
                if (ci.Calls(target))
                {
                    ci.opcode = OpCodes.Call;
                    ci.operand = replacement;
                    replacedCount++;
                }

                yield return ci;
            }

            const int expected = 1;
            if (replacedCount != expected)
            {
                Log.Warning("Patched incorrect number of Scribe_Deep.Look<string> calls "
                    + $"(patched {replacedCount}, expected {expected}) "
                    + $"for method {baseMethod.DeclaringType?.Name}:{baseMethod.Name}");
            }
        }

        // Takes the replaced call's arguments. Every save so far has no tag, so a loaded refresher keeps the one its
        // constructor set.
        private static void LookTag(ref string tag, string label, object[] ctorArgs)
        {
            var constructorTag = tag;
            Scribe_Values.Look(ref tag, label);
            if (Scribe.mode == LoadSaveMode.LoadingVars && tag == null)
                tag = constructorTag;
        }

        private static bool LoadRefreshersAsList(object __instance)
        {
            // Saving stays the library's: the list of permanent refreshers. Scribe_Deep, which the library loads with,
            // does nothing past LoadingVars, and neither does this.
            if (Scribe.mode == LoadSaveMode.Saving)
                return true;
            if (Scribe.mode != LoadSaveMode.LoadingVars)
                return false;

            // A save without the node, made before the library was added, gets an empty group, where the library's
            // Scribe_Deep leaves null and the component's tick then throws.
            var refreshers = (IList)Activator.CreateInstance(refreshGroupType);
            if (Scribe.EnterNode(RefreshersLabel))
            {
                try
                {
                    foreach (XmlNode node in Scribe.loader.curXmlParent.ChildNodes)
                    {
                        if (LoadRefresher(node) is { } refresher)
                            refreshers.Add(refresher);
                    }
                }
                finally
                {
                    Scribe.ExitNode();
                }
            }

            searchRefreshersField(__instance) = refreshers;
            return false;
        }

        private static IExposable LoadRefresher(XmlNode node)
        {
            // Refreshers have no constructor without arguments, which vanilla needs to load one. Ctrl F's, the only
            // kind, takes the search, which ExposeData then loads.
            var className = node.Attributes?["Class"]?.Value;
            var type = className == null
                ? null
                : BackCompatibility.GetBackCompatibleType(refresherType, className, node);
            object[] ctorArgs;
            if (type == null || !refresherType.IsAssignableFrom(type))
            {
                Log.Warning($"TD Find Lib: skipped a saved refresher of unknown class {className}");
                return null;
            }

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            if (type.GetConstructor(flags, null, Type.EmptyTypes, null) != null)
                ctorArgs = [];
            else if (type.GetConstructor(flags, null, [querySearchType], null) != null)
                ctorArgs = [null];
            else
            {
                Log.Warning($"TD Find Lib: skipped a saved refresher of class {className}, "
                    + "which has no constructor to load it with");
                return null;
            }

            return ScribeExtractor.SaveableFromNode<IExposable>(node, ctorArgs);
        }
    }
}
