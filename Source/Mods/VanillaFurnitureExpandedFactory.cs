using HarmonyLib;
using Multiplayer.API;
using Verse;

namespace Multiplayer.Compat
{
    /// <summary>Vanilla Furniture Expanded - Factory by Oskar Potocki and dninemfive</summary>
    /// <see href="https://steamcommunity.com/sharedfiles/filedetails/?id=3686924415"/>
    /// <see href="https://github.com/Vanilla-Expanded/VanillaFurnitureExpanded-Factory"/>
    /// contribution to Multiplayer Compatibility by Sakura_TA
    [MpCompatFor("VanillaExpanded.VFEFactory")]
    class VanillaFurnitureExpandedFactory
    {
        /// <summary>
        /// Syncs the buttons of the conveyors, the hopper and the autofarmer. The processes of its machines and their
        /// overclock window are the framework's, and so is their patch: VanillaExpandedFramework.cs.
        /// </summary>
        /// <param name="mod"></param>
        public VanillaFurnitureExpandedFactory(ModContentPack mod)
        {
            LongEventHandler.ExecuteWhenFinished(LatePatch);
        }
        static void LatePatch()
        {
            // Gizmo fix
            {
                MpCompat.RegisterLambdaDelegate("VanillaFurnitureExpandedFactory.Building_Conveyor", "GetGizmos", 1, 2, 3, 4);

                MpCompat.RegisterLambdaMethod("VanillaFurnitureExpandedFactory.Building_FactoryHopper", "GetGizmos", 1, 3);

                MpCompat.RegisterLambdaDelegate("VanillaFurnitureExpandedFactory.Building_UndergroundConveyorBase", "GetGizmos", 2, 4);

                MpCompat.RegisterLambdaMethod("VanillaFurnitureExpandedFactory.Building_Autofarmer", "GetGizmos", 0, 1, 2, 3, 5, 7, 9);
            }
        }
    }
}