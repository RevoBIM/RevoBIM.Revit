using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using RevoBIM.Tools.TransferSingle;

namespace RevoBIM.Tools.FamilyHarvester
{
    /// <summary>
    /// Where a family sits in the Family Harvester list. The discipline headings are Transfer Single's (TsCore.DisciplinesOf:
    /// Tags, Mechanical &amp; Plumbing, Electrical, Hangers, Architecture, Structure, Civil, Detail Symbols, Misc), so both tools group
    /// families the same way. On top of that each discipline has a "System Families" folder: the categories that belong to
    /// Revit's system families (pipes, ducts, cable trays, conduits, walls, floors, stairs, railings ...) and the loadable
    /// families that only exist to serve them (fittings, curtain panels, mullions, balusters, profiles). Those are not
    /// harvested by default: All leaves them unticked.
    /// </summary>
    public static class FhvGroups
    {
        public const string SystemFolder = PathRules.SystemFolder;

        /// <summary>By BuiltInCategory name and by the English name Revit shows, so a category one Revit version lacks or names differently still lands.</summary>
        private static readonly HashSet<string> SystemCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Mechanical & Plumbing
            "OST_PipeFitting", "OST_PipeCurves", "OST_FlexPipeCurves", "OST_PipeInsulations", "OST_PlaceHolderPipes",
            "OST_DuctFitting", "OST_DuctCurves", "OST_FlexDuctCurves", "OST_DuctInsulations", "OST_DuctLinings", "OST_PlaceHolderDucts",
            "OST_FabricationDuctwork", "OST_FabricationDuctworkStiffeners", "OST_FabricationPipework", "OST_FabricationHangers",
            "Pipe Fittings", "Pipes", "Flex Pipes", "Pipe Insulations", "Pipe Placeholders",
            "Duct Fittings", "Ducts", "Flex Ducts", "Duct Insulations", "Duct Linings", "Duct Placeholders",
            "MEP Fabrication Ductwork", "MEP Fabrication Ductwork Stiffeners", "MEP Fabrication Pipework", "MEP Fabrication Hangers",
            // Electrical
            "OST_CableTrayFitting", "OST_CableTray", "OST_ConduitFitting", "OST_Conduit", "OST_Wire", "OST_FabricationContainment",
            "Cable Tray Fittings", "Cable Trays", "Conduit Fittings", "Conduits", "Wires", "MEP Fabrication Containment",
            // Architecture
            "OST_Walls", "OST_Floors", "OST_Roofs", "OST_Ceilings", "OST_Ramps", "OST_CurtainWallPanels", "OST_CurtaSystem",
            "OST_CurtainWallMullions", "OST_Stairs", "OST_StairsRuns", "OST_StairsLandings", "OST_StairsSupports", "OST_Railings",
            "OST_StairsRailing", "OST_RailingSupport", "OST_RailingTermination", "OST_RailingHandRail", "OST_RailingTopRail",
            "OST_StairsRailingBaluster", "OST_ShaftOpening",
            "Walls", "Floors", "Roofs", "Ceilings", "Ramps", "Curtain Panels", "Curtain Systems", "Curtain Wall Mullions", "Stairs",
            "Railings", "Shaft Openings",
            // Structure
            "OST_StructuralFramingSystem", "OST_Rebar", "OST_FabricReinforcement", "OST_FabricAreas", "OST_AreaRein", "OST_PathRein",
            "Structural Beam Systems", "Structural Rebar", "Structural Fabric Reinforcement", "Structural Fabric Areas",
            "Structural Area Reinforcement", "Structural Path Reinforcement",
            // Civil
            "OST_Topography", "OST_Toposolid", "OST_BuildingPad", "OST_Roads",
            "Topography", "Toposolid", "Building Pads", "Roads",
            // Misc: families that only serve the system families above
            "OST_ProfileFamilies", "OST_RebarShape", "OST_DivisionProfile",
            "Profiles", "Balusters", "Supports", "Terminations", "Handrails", "Top Rails", "Rebar Shape", "Division Profiles",
        };

        /// <summary>The discipline headings of a family category and whether it goes in the System Families folder.</summary>
        public static List<string> Classify(Category category, out bool isSystem)
        {
            isSystem = false;
            if (category != null)
            {
                string bic = "";
                try
                {
                    long v = category.Id.Value;
                    if (v < 0 && Enum.IsDefined(typeof(BuiltInCategory), (int)v)) bic = ((BuiltInCategory)(int)v).ToString();
                }
                catch (Exception)
                {
                }
                isSystem = (bic.Length > 0 && SystemCategories.Contains(bic)) || SystemCategories.Contains(category.Name ?? "");
            }
            // Transfer Single lists a category that serves two disciplines (Fire Protection) under both. A harvested family
            // has one folder, so here Mechanical & Plumbing keeps it and Electrical does not show it.
            var disciplines = new List<string>(TsCore.DisciplinesOf(category));
            if (disciplines.Contains(TsCore.DiscMechanical)) disciplines.Remove(TsCore.DiscElectrical);
            return disciplines;
        }
    }
}
