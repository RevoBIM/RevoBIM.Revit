using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using RevoBIM.Tools.FamilyHarvester;

namespace RevoBIM.Tools.MarkupToRvt
{
    /// <summary>One type of the project to choose from.</summary>
    public sealed class MrOption
    {
        public long Id;
        /// <summary>As Revit shows it; what is remembered.</summary>
        public string Name = "";
        /// <summary>As the list shows it, with what is missing.</summary>
        public string Label = "";
        /// <summary>Told under the list when it is chosen.</summary>
        public string Note = "";
        /// <summary>Something the test needs is missing.</summary>
        public bool Lacking;
    }

    /// <summary>What was chosen last, by name, so it is offered again in another project that has it.</summary>
    [DataContract]
    public sealed class MrDefaults
    {
        [DataMember(Name = "ductType")] public string DuctType;
        [DataMember(Name = "roundType")] public string RoundType;
        [DataMember(Name = "system")] public string System;
        [DataMember(Name = "flexType")] public string FlexType;
        [DataMember(Name = "terminal")] public string Terminal;
        [DataMember(Name = "terminalHeight")] public double? TerminalHeight;

        private static string FileName { get { return Path.Combine(MrLog.Folder, "defaults.json"); } }

        public static MrDefaults Load()
        {
            try { return File.Exists(FileName) ? JsonFile.Read<MrDefaults>(FileName) ?? new MrDefaults() : new MrDefaults(); }
            catch (Exception error) { MrLog.Write("defaults not read: " + error.Message); return new MrDefaults(); }
        }

        public void Save()
        {
            try { JsonFile.Write(FileName, this); }
            catch (Exception error) { MrLog.Write("defaults not saved: " + error.Message); }
        }
    }

    /// <summary>The project's types the picker offers: rectangular and round duct types with their routing preferences, systems, flex types, air terminals.</summary>
    internal sealed class MrCatalogue
    {
        public List<MrOption> DuctTypes, RoundTypes, Systems, FlexTypes, Terminals;

        public static MrCatalogue Read(Document doc)
        {
            List<DuctType> ducts = Of<DuctType>(doc);
            return new MrCatalogue
            {
                DuctTypes = Shaped(doc, ducts, ConnectorProfileType.Rectangular),
                RoundTypes = Shaped(doc, ducts, ConnectorProfileType.Round),
                Systems = Of<MechanicalSystemType>(doc).OrderByDescending(type => type.SystemClassification == MEPSystemClassification.SupplyAir)
                    .ThenBy(type => type.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(type => new MrOption { Id = type.Id.Value, Name = type.Name, Label = type.Name, Note = "Classification: " + type.SystemClassification }).ToList(),
                FlexTypes = Of<FlexDuctType>(doc).OrderBy(type => type.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Select(type => new MrOption { Id = type.Id.Value, Name = type.FamilyName + " : " + type.Name, Label = type.FamilyName + " : " + type.Name }).ToList(),
                Terminals = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).OfCategory(BuiltInCategory.OST_DuctTerminal).Cast<FamilySymbol>()
                    .Select(Terminal).OrderBy(one => one.Lacking).ThenBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            };
        }

        private static List<T> Of<T>(Document doc) where T : Element { return new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>().ToList(); }

        private static List<MrOption> Shaped(Document doc, List<DuctType> ducts, ConnectorProfileType shape)
        {
            return ducts.Where(type => type.Shape == shape).Select(type => Routing(doc, type)).OrderBy(one => one.Lacking).ThenBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        private static MrOption Terminal(FamilySymbol symbol)
        {
            string name = symbol.FamilyName + " : " + symbol.Name;
            FamilyPlacementType places = symbol.Family.FamilyPlacementType;
            bool hosted = places != FamilyPlacementType.OneLevelBased && places != FamilyPlacementType.WorkPlaneBased;
            return new MrOption
            {
                Id = symbol.Id.Value, Name = name, Label = name + (hosted ? "  (needs a host)" : ""), Lacking = hosted,
                Note = hosted ? "This family only goes on a host such as a ceiling, so the test cannot place it. Choose another." :
                    places == FamilyPlacementType.WorkPlaneBased ? "Face based: it is placed on the level's plane and moved to the height." : "Placed on the level.",
            };
        }

        // ============================================================ routing preferences

        /// <summary>The fittings of a duct type's routing preferences that the test needs, and which are missing.</summary>
        private static MrOption Routing(Document doc, DuctType type)
        {
            var one = new MrOption { Id = type.Id.Value, Name = type.Name, Label = type.Name };
            try
            {
                RoutingPreferenceManager manager = type.RoutingPreferenceManager;
                List<FamilySymbol> bends = Parts(doc, manager, RoutingPreferenceRuleGroupType.Elbows), reducers = Parts(doc, manager, RoutingPreferenceRuleGroupType.Transitions),
                    junctions = Parts(doc, manager, RoutingPreferenceRuleGroupType.Junctions), round = Parts(doc, manager, RoutingPreferenceRuleGroupType.TransitionsRectangularToRound);
                List<FamilySymbol> taps = junctions.Where(IsTap).ToList();
                var missing = new List<string>();
                if (bends.Count == 0) missing.Add("bend");
                if (reducers.Count == 0) missing.Add("reducer");
                if (taps.Count == 0) missing.Add("tap");
                one.Lacking = missing.Count > 0;
                if (one.Lacking) one.Label += "  (no " + string.Join(", no ", missing) + ")";
                one.Note = "Bend: " + Names(bends) + "\nReducer: " + Names(reducers) + "\nTap: " + Names(taps) + "\nRectangular to round: " + Names(round) +
                           "\nPreferred junction: " + manager.PreferredJunctionType + (manager.PreferredJunctionType == PreferredJunctionType.Tap ? "" : ". The test still asks Revit for a takeoff, not a tee.");
            }
            catch (Exception error)
            {
                one.Lacking = true;
                one.Note = "Its routing preferences could not be read: " + error.Message;
            }
            return one;
        }

        private static List<FamilySymbol> Parts(Document doc, RoutingPreferenceManager manager, RoutingPreferenceRuleGroupType group)
        {
            var parts = new List<FamilySymbol>();
            for (int n = 0; n < manager.GetNumberOfRules(group); n++)
                if (doc.GetElement(manager.GetRule(group, n).MEPPartId) is FamilySymbol symbol) parts.Add(symbol);
            return parts;
        }

        private static bool IsTap(FamilySymbol symbol)
        {
            Parameter kind = symbol.Family.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);
            if (kind == null) return false;
            switch ((PartType)kind.AsInteger())
            {
                case PartType.TapPerpendicular: case PartType.TapAdjustable: case PartType.SpudPerpendicular: case PartType.SpudAdjustable: return true;
                default: return false;
            }
        }

        private static string Names(List<FamilySymbol> parts) { return parts.Count == 0 ? "none" : string.Join("; ", parts.Select(one => one.FamilyName + " : " + one.Name).Distinct()); }
    }
}
