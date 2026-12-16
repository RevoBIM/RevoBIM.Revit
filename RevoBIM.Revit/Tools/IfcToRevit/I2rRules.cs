using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Tools.IfcExport;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>What the IFC says about one imported element: everything a rule can look at.</summary>
    public sealed class I2rFacts
    {
        public string Class = "";
        /// <summary>The class of its type, which in IFC 2x3 is often the only exact one (IfcFlowTerminal typed by IfcAirTerminalType).</summary>
        public string TypeClass = "";
        public string Name = "";
        public string TypeName = "";
        public string ObjectType = "";
        public string Description = "";
        public string System = "";
        public string Layer = "";
        public string Material = "";
        /// <summary>The same thing as the IFC file has it, with its tree and properties. Null when the file could not be read or has no such thing.</summary>
        public I2rElement Element;

        internal IEnumerable<string> Field(string field)
        {
            switch (field)
            {
                case "class": return new[] { Class, TypeClass };
                case "group": return Element == null ? new string[0] : Element.Tree();
                case "system": return new[] { System };
                case "layer": return new[] { Layer };
                case "material": return new[] { Material };
                case "any": return new[] { Class, TypeClass, Name, TypeName, ObjectType, Description, System, Layer, Material };
                default: return new[] { Name, TypeName, ObjectType, Description };
            }
        }
    }

    /// <summary>What to do with one element. Target "" is leave it where it is, and Why says the reason.</summary>
    public sealed class I2rDecision
    {
        /// <summary>A BuiltInCategory name (OST_...) or, from the user's own rules, a category name as Revit shows it.</summary>
        public string Target = "";
        public string Why = "";
        /// <summary>Nothing matched, as opposed to something that belongs in Generic Models. These are the ones to look at.</summary>
        public bool Unresolved;
    }

    /// <summary>
    /// Which Revit category an imported IFC element belongs in. In order: the groups and properties the user matched, the user's other
    /// rules (any element), then for elements Revit left in Generic Models an exact IFC class, then words in the name. No Revit API in here.
    /// </summary>
    public sealed class I2rRules
    {
        private sealed class UserRule
        {
            public string Field;
            public IfcFamilyRules.FamilyRule Words;
        }

        private readonly List<UserRule> mine = new List<UserRule>();
        // The user's class rules: exact class names, tried after the ones that go by words.
        private readonly Dictionary<string, string> mineByClass = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Lines of the user's file that could not be read.</summary>
        public readonly List<string> Problems = new List<string>();
        // Property to value to category. The properties in the order they first come in the file: that is the order they are tried in.
        private readonly List<string> exactOrder = new List<string>();
        private readonly Dictionary<string, Dictionary<string, string>> exact = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        public int MineCount { get { return mine.Count + mineByClass.Count + exact.Values.Sum(values => values.Count); } }

        public static string UserFile() { return I2rMap.UserFile(); }

        // ============================================================ the user's file

        /// <summary>The rules, with the user's file read in. The file is made, holding only notes, if it is not there.</summary>
        public static I2rRules Load()
        {
            var rules = new I2rRules();
            string path = UserFile();
            try
            {
                if (File.Exists(path)) rules.Read(File.ReadAllLines(path));
                else I2rMap.Save(path, new I2rRuleLine[0]);
            }
            catch (Exception error) { rules.Problems.Add(path + ": " + error.Message); }
            return rules;
        }

        public void Read(IEnumerable<string> lines)
        {
            foreach (I2rRuleLine line in I2rMap.Parse(lines, Problems))
            {
                if (line.Field == I2rMap.Exact)
                {
                    if (!I2rMap.ExactParts(line, out string property, out string value)) { Problems.Add(line.ToString()); continue; }
                    if (!exact.TryGetValue(property, out var values))
                    {
                        exact[property] = values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        exactOrder.Add(property);
                    }
                    if (!values.ContainsKey(value)) values[value] = line.Target;
                    continue;
                }
                if (line.Field == "class")
                {
                    foreach (string name in line.Words.Split(',').Select(Plain).Where(name => name.Length > 0))
                        if (!mineByClass.ContainsKey(name)) mineByClass[name] = line.Target;
                    continue;
                }
                var words = new IfcFamilyRules.FamilyRule(line.Words, line.Target);
                if (words.Usable) mine.Add(new UserRule { Field = line.Field, Words = words });
                else Problems.Add(line.ToString());
            }
        }

        // ============================================================ built in

        private const string Keep = ""; // belongs in Generic Models

        // Exact classes. Revit's importer handles many of these itself; they are here for the ones it leaves generic.
        private static readonly Dictionary<string, string> ByClass = I2rMap.ByClass;

        // Where a name rule's class (IfcFamilyRules) goes when the class alone does not settle it.
        private static readonly Dictionary<string, string> ByPredefined = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "IfcSensor.HEATSENSOR", "OST_FireAlarmDevices" }, { "IfcSensor.SMOKESENSOR", "OST_FireAlarmDevices" },
            { "IfcSensor.FIRESENSOR", "OST_FireAlarmDevices" }, { "IfcSensor.MOVEMENTSENSOR", "OST_LightingDevices" },
            { "IfcSensor", "OST_MechanicalEquipment" }, { "IfcController", "OST_ElectricalEquipment" }, { "IfcActuator", "OST_MechanicalEquipment" },
            { "IfcUnitaryControlElement.ALARMPANEL", "OST_FireAlarmDevices" }, { "IfcUnitaryControlElement.THERMOSTAT", "OST_MechanicalEquipment" },
            { "IfcUnitaryControlElement", "OST_ElectricalEquipment" },
            { "IfcSwitchingDevice.TOGGLESWITCH", "OST_LightingDevices" }, { "IfcSwitchingDevice.DIMMERSWITCH", "OST_LightingDevices" },
            { "IfcSwitchingDevice.SWITCHDISCONNECTOR", "OST_ElectricalEquipment" }, { "IfcSwitchingDevice.EMERGENCYSTOP", "OST_ElectricalFixtures" },
            { "IfcSwitchingDevice", "OST_ElectricalEquipment" },
            { "IfcOutlet.DATAOUTLET", "OST_DataDevices" }, { "IfcCommunicationsAppliance.NETWORKAPPLIANCE", "OST_DataDevices" },
            { "IfcAudioVisualAppliance.CAMERA", "OST_SecurityDevices" }, { "IfcCableSegment.BUSBARSEGMENT", "OST_ElectricalEquipment" },
            { "IfcBuildingElementProxy", Keep }, { "IfcDiscreteAccessory", Keep },
        };

        // Before the export tools' list, which has no need of these: there the Revit category has already said so.
        private static readonly List<IfcFamilyRules.FamilyRule> First = IfcFamilyRules.Parse(
            "sprinkler | OST_Sprinklers");

        // After it, so "pipe support" and "fire damper, duct mounted" are caught by the more particular word.
        private static readonly List<IfcFamilyRules.FamilyRule> Last = IfcFamilyRules.Parse(
            "cable tray, cable basket, cable ladder, basket tray, ladder rack, trunking, dado trunking | OST_CableTray;" +
            "conduit | OST_Conduit;" +
            "flexible duct, flex duct, flexi duct | OST_FlexDuctCurves;" +
            "air terminal, diffuser, grille, louvre, louver, register, swirl | OST_DuctTerminal;" +
            "luminaire, light fitting, light fixture, downlight, emergency light, exit sign, LED panel, batten | OST_LightingFixtures;" +
            "WC, toilet, basin, sink, urinal, shower, bath | OST_PlumbingFixtures;" +
            "duct, ductwork, ducting | OST_DuctCurves;" +
            "pipe, pipework, piping | OST_PipeCurves");

        private static readonly IfcFamilyRules.FamilyRule FittingWords = new IfcFamilyRules.FamilyRule(
            "elbow, bend, tee, reducer, transition, coupling, union, offset, take off, takeoff, end cap, fitting", "x");

        private static readonly Dictionary<string, string> Fittings = new Dictionary<string, string>
        {
            { "OST_PipeCurves", "OST_PipeFitting" }, { "OST_DuctCurves", "OST_DuctFitting" },
            { "OST_CableTray", "OST_CableTrayFitting" }, { "OST_Conduit", "OST_ConduitFitting" },
        };

        // Classes that say nothing about what a thing is, so its name may. A wall or a plate is never moved by a word in its name.
        private static readonly HashSet<string> Vague = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "", "IfcBuildingElementProxy", "IfcBuiltElement", "IfcBuildingElement", "IfcElement", "IfcProduct", "IfcProxy", "IfcObject",
            "IfcDistributionElement", "IfcDistributionFlowElement", "IfcDistributionControlElement", "IfcFlowSegment", "IfcFlowFitting",
            "IfcFlowTerminal", "IfcFlowController", "IfcFlowMovingDevice", "IfcFlowStorageDevice", "IfcFlowTreatmentDevice",
            "IfcEnergyConversionDevice", "IfcElectricalElement", "IfcEquipmentElement", "IfcController", "IfcSensor", "IfcActuator",
            "IfcUnitaryControlElement", "IfcDistributionChamberElement", "IfcCableSegment", "IfcCableFitting",
        };

        // Not things in themselves: their shapes repeat what is inside them.
        private static readonly HashSet<string> Containers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "IfcProject", "IfcSite", "IfcBuilding", "IfcBuildingStorey", "IfcSpace", "IfcZone", "IfcSpatialZone", "IfcSystem",
            "IfcDistributionSystem", "IfcBuildingSystem", "IfcGroup", "IfcElementAssembly", "IfcOpeningElement", "IfcGrid", "IfcAnnotation",
            "IfcVirtualElement", "IfcDistributionPort",
        };

        public const string Heading = "a heading in the file's tree, with no shape of its own";

        public static bool IsContainer(string ifcClass) { return Containers.Contains(Plain(ifcClass)); }

        /// <summary>"IfcPipeSegmentType.RIGIDSEGMENT" to "IfcPipeSegment".</summary>
        public static string Plain(string ifcClass)
        {
            string name = (ifcClass ?? "").Trim();
            int dot = name.IndexOf('.');
            if (dot >= 0) name = name.Substring(0, dot);
            return name.EndsWith("Type", StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - 4) : name;
        }

        // ============================================================ deciding

        /// <summary>By the properties in their order; in the tree, the nearest name that was matched. Null when none was.</summary>
        public I2rDecision Match(I2rElement element)
        {
            if (element == null) return null;
            foreach (string property in exactOrder)
            {
                Dictionary<string, string> values = exact[property];
                foreach (string value in property == I2rModel.TreeKey ? element.Tree() : new[] { element.Value(property) })
                    if (value.Length > 0 && values.TryGetValue(value, out string target))
                        return new I2rDecision { Target = target, Why = "your match: " + property + " = " + value };
            }
            return null;
        }

        /// <summary>A heading in the file's tree made of a class that says nothing: no shape, only other things under it.</summary>
        public static bool IsHeading(I2rElement element) { return element != null && !element.Shape && element.HasParts && Vague.Contains(Plain(element.Class)); }

        public I2rDecision Decide(I2rFacts facts, bool generic)
        {
            string own = Plain(facts.Class), typed = Plain(facts.TypeClass);
            if (Containers.Contains(own)) return new I2rDecision { Why = "a container (" + own + ")" };
            if (IsHeading(facts.Element)) return new I2rDecision { Why = Heading };
            I2rDecision matched = Match(facts.Element);
            if (matched != null) return matched;

            foreach (UserRule rule in mine)
                foreach (string text in facts.Field(rule.Field))
                    if (Hit(rule.Words, text))
                        return new I2rDecision { Target = rule.Words.Class, Why = "your rule: " + rule.Field + ": " + rule.Words.Words };

            // The type's class says more than the element's in IFC 2x3, and a vague class never overrules a type that is known.
            if (mineByClass.TryGetValue(typed, out string chosen)) return new I2rDecision { Target = chosen, Why = "your rule: class: " + typed };
            if (!(Vague.Contains(own) && ByClass.ContainsKey(typed)) && mineByClass.TryGetValue(own, out chosen))
                return new I2rDecision { Target = chosen, Why = "your rule: class: " + own };

            if (!generic) return new I2rDecision { Why = "Revit's own mapping" };

            foreach (string name in new[] { own, typed })
                if (ByClass.TryGetValue(name, out string category))
                    return new I2rDecision { Target = category, Why = "class " + name };

            if (!Vague.Contains(own))
                return new I2rDecision { Unresolved = true, Why = "no rule for " + own };

            foreach (var list in new[] { First, IfcFamilyRules.BuiltIn, Last })
                foreach (string text in new[] { facts.Name, facts.TypeName, facts.ObjectType })
                {
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    IfcFamilyRules.FamilyRule rule = IfcFamilyRules.Find(list, text);
                    if (rule == null) continue;
                    string target = CategoryFor(rule.Class);
                    if (list == Last && Fittings.ContainsKey(target) &&
                        (own.EndsWith("Fitting", StringComparison.OrdinalIgnoreCase) || Hit(FittingWords, facts.Name) || Hit(FittingWords, facts.TypeName)))
                        target = Fittings[target];
                    return new I2rDecision { Target = target, Why = "name: " + rule.Words + (target.Length == 0 ? " (belongs in Generic Models)" : "") };
                }
            // A sensor or a controller whose name says nothing more: the likeliest place for its class.
            if (ByPredefined.TryGetValue(own, out string likely) && likely.Length > 0)
                return new I2rDecision { Target = likely, Why = "class " + own };
            return new I2rDecision { Unresolved = true, Why = "nothing in its name matched" };
        }

        private static bool Hit(IfcFamilyRules.FamilyRule rule, string text)
        {
            return !string.IsNullOrWhiteSpace(text) && rule.Matches(IfcFamilyRules.Keys(text));
        }

        private static string CategoryFor(string ifcClass)
        {
            if (ifcClass.StartsWith("OST_", StringComparison.Ordinal)) return ifcClass;
            string category;
            if (ByPredefined.TryGetValue(ifcClass, out category)) return category;
            string plain = Plain(ifcClass);
            if (ByPredefined.TryGetValue(plain, out category)) return category;
            return ByClass.TryGetValue(plain, out category) ? category : Keep;
        }
    }
}
