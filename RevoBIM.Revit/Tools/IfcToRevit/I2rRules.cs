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
        /// <summary>Worked out from names and properties, so its size is looked at before it is believed.</summary>
        public bool Guessed;
        /// <summary>Nothing of the user's nor of the built-in rules takes it out of Generic Models.</summary>
        public bool Open;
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
        private sealed class Values
        {
            internal readonly List<string> Order = new List<string>();
            internal readonly Dictionary<string, Dictionary<string, string>> Of = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            internal int Count { get { return Of.Values.Sum(values => values.Count); } }
        }
        private readonly Values exact = new Values(), rest = new Values();
        public int MineCount { get { return mine.Count + mineByClass.Count + exact.Count + rest.Count; } }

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
                if (line.Field == I2rMap.Exact || line.Field == I2rMap.Rest)
                {
                    Values into = line.Field == I2rMap.Rest ? rest : exact;
                    if (!I2rMap.ExactParts(line, out string property, out string value)) { Problems.Add(line.ToString()); continue; }
                    if (!into.Of.TryGetValue(property, out var values))
                    {
                        into.Of[property] = values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        into.Order.Add(property);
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
            { "IfcBuildingElementProxy", Keep }, { "IfcDiscreteAccessory", Keep }, // unless Guess knows better
        };

        // Before the export tools' list, which has no need of these: there the Revit category has already said so.
        private static readonly List<IfcFamilyRules.FamilyRule> First = IfcFamilyRules.Parse(
            "sprinkler | OST_Sprinklers;" +
            "lifting socket, lifting anchor, end anchor, anchor bolt | OST_StructConnections"); // not an electrical socket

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
            "IfcUnitaryControlElement", "IfcDistributionChamberElement", "IfcCableSegment", "IfcCableFitting", Assembly,
        };

        // Either a heading over its parts or, from some programs, a thing with a shape of its own.
        private const string Assembly = "IfcElementAssembly";

        // Holes, already cut out of what they are in.
        private static readonly HashSet<string> Voids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "IfcOpeningElement", "IfcOpeningStandardCase", "IfcVoidingFeature" };

        // Not things in themselves.
        private static readonly HashSet<string> Containers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "IfcProject", "IfcSite", "IfcBuilding", "IfcBuildingStorey", "IfcSpace", "IfcZone", "IfcSpatialZone", "IfcSystem",
            "IfcDistributionSystem", "IfcBuildingSystem", "IfcGroup", "IfcGrid", "IfcAnnotation",
            "IfcVirtualElement", "IfcDistributionPort",
        };

        public const string Heading = "a heading in the file's tree, with no shape of its own";

        public static bool IsVoid(string ifcClass) { return Voids.Contains(Plain(ifcClass)); }

        private static bool IsContainer(string own, I2rElement element)
        {
            return Containers.Contains(own) || Voids.Contains(own) || own.Equals(Assembly, StringComparison.OrdinalIgnoreCase) && (element == null || !element.Shape);
        }

        public static bool IsContainer(I2rElement element) { return IsContainer(Plain(element.Class), element); }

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
        public I2rDecision Match(I2rElement element) { return Match(element, exact, "your match: "); }

        /// <summary>The same by the matches that are only for what nothing else places.</summary>
        public I2rDecision Rest(I2rElement element) { return Match(element, rest, "your match for the rest: "); }

        private static I2rDecision Match(I2rElement element, Values by, string why)
        {
            if (element == null) return null;
            foreach (string property in by.Order)
            {
                Dictionary<string, string> values = by.Of[property];
                foreach (string value in property == I2rModel.TreeKey ? element.Tree() : new[] { element.Value(property) })
                    if (value.Length > 0 && values.TryGetValue(value, out string target))
                        return new I2rDecision { Target = target, Why = why + property + " = " + value };
            }
            return null;
        }

        /// <summary>A heading in the file's tree made of a class that says nothing: no shape, only other things under it.</summary>
        public static bool IsHeading(I2rElement element) { return element != null && !element.Shape && element.HasParts && Vague.Contains(Plain(element.Class)); }

        public I2rDecision Decide(I2rFacts facts, bool generic)
        {
            string own = Plain(facts.Class), typed = Plain(facts.TypeClass);
            I2rDecision settled = Settled(facts, generic, own, typed);
            if (settled != null) return settled;
            I2rDecision found = Automatic(facts, own, typed);
            found.Open = found.Target.Length == 0 || found.Target == "OST_GenericModel";
            return found.Open ? Rest(facts.Element) ?? found : found;
        }

        /// <summary>What is not a thing, what the user says, and what Revit has placed itself. Null for the built-in rules to settle.</summary>
        private I2rDecision Settled(I2rFacts facts, bool generic, string own, string typed)
        {
            if (IsHeading(facts.Element)) return new I2rDecision { Why = Heading };
            if (IsContainer(own, facts.Element)) return new I2rDecision { Why = (Voids.Contains(own) ? "a hole (" : "a container (") + own + ")" };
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

            return generic ? null : new I2rDecision { Why = "Revit's own mapping" };
        }

        private static I2rDecision Automatic(I2rFacts facts, string own, string typed)
        {
            foreach (string name in new[] { own, typed })
                if (ByClass.TryGetValue(name, out string category))
                    return new I2rDecision { Target = category, Why = "class " + name };

            if (!Vague.Contains(own)) return Guess(facts, own) ?? new I2rDecision { Unresolved = true, Why = "no rule for " + own };

            foreach (var list in new[] { First, IfcFamilyRules.BuiltIn, Last })
                foreach (string text in new[] { facts.Name, facts.TypeName, facts.ObjectType })
                {
                    if (string.IsNullOrWhiteSpace(text)) continue;
                    IfcFamilyRules.FamilyRule rule = IfcFamilyRules.Find(list, text);
                    if (rule == null) continue;
                    string target = CategoryFor(rule.Class);
                    if (target.Length == 0)
                    {
                        I2rDecision better = Guess(facts, own);
                        if (better != null) return better;
                    }
                    if (list == Last && Fittings.ContainsKey(target) &&
                        (own.EndsWith("Fitting", StringComparison.OrdinalIgnoreCase) || Hit(FittingWords, facts.Name) || Hit(FittingWords, facts.TypeName)))
                        target = Fittings[target];
                    return new I2rDecision { Target = target, Why = "name: " + rule.Words + (target.Length == 0 ? " (belongs in Generic Models)" : "") };
                }
            // A sensor or a controller whose name says nothing more: the likeliest place for its class.
            if (ByPredefined.TryGetValue(own, out string likely) && likely.Length > 0)
                return new I2rDecision { Target = likely, Why = "class " + own };
            return Guess(facts, own) ?? new I2rDecision { Unresolved = true, Why = "nothing in its name, tree or properties matched" };
        }

        // A plate is a connection plate unless one of these is near it.
        private static readonly List<IfcFamilyRules.FamilyRule> PlateWords = IfcFamilyRules.Parse(
            "curtain wall, curtain panel, curtain mesh, cladding, glazed, glazing, system panel | OST_CurtainWallPanels;" +
            "railing, handrail, balustrade | OST_StairsRailing;" +
            "grating, open mesh | OST_Floors;" +
            "stair, tread, stringer | OST_Stairs");

        // The building codes of the KKS numbering, "UXY_Access ramp": where a thing is, not what it is.
        private static bool IsPlace(string name) { return name.Length > 4 && name[0] == 'U' && name[3] == '_' && char.IsUpper(name[1]) && char.IsUpper(name[2]); }

        /// <summary>The last resort for what would stay in Generic Models: what the file says around it. Null when that is nothing.</summary>
        private static I2rDecision Guess(I2rFacts facts, string own)
        {
            I2rElement element = facts.Element;
            List<string> names = new[] { facts.Name, facts.TypeName, facts.ObjectType }.Where(text => !string.IsNullOrWhiteSpace(text)).ToList();
            List<string> tree = element == null ? new List<string>() : element.Tree().Where(name => !IsPlace(name)).ToList();

            if (own.StartsWith("IfcPlate", StringComparison.OrdinalIgnoreCase))
            {
                for (I2rElement above = element == null ? null : element.Above; above != null; above = above.Above)
                    if (Plain(above.Class).Equals("IfcCurtainWall", StringComparison.OrdinalIgnoreCase)) return Guessed("OST_CurtainWallPanels", "a plate in a curtain wall");
                foreach (string text in names.Concat(tree))
                {
                    IfcFamilyRules.FamilyRule rule = IfcFamilyRules.Find(PlateWords, text);
                    if (rule != null) return Guessed(rule.Class, "a plate, and: " + rule.Words);
                }
                return Guessed("OST_StructConnections", "a plate");
            }

            if (element != null)
            {
                string category = I2rSuggest.Named(element.Value("Category"));
                if (category.Length > 0) return Guessed(category, "property Category");
            }
            foreach (string text in names)
            {
                string one = I2rSuggest.For(text);
                if (one.Length > 0) return Guessed(one, "its name says so");
            }
            foreach (string text in tree)
            {
                string one = I2rSuggest.For(text);
                if (one.Length > 0) return Guessed(one, "the tree: " + text);
            }
            if (element != null)
            {
                string one = I2rSuggest.Named(element.Value("Original Category"));
                if (one.Length == 0) one = I2rSuggest.Vote(element);
                if (one.Length > 0) return Guessed(one, "its properties");
                // A layer or a piece of something is that thing.
                if (own.Equals("IfcBuildingElementPart", StringComparison.OrdinalIgnoreCase) && element.Above != null && ByClass.TryGetValue(Plain(element.Above.Class), out one))
                    return Guessed(one, "a part of " + element.Above.Class);
            }
            return own.Equals("IfcDiscreteAccessory", StringComparison.OrdinalIgnoreCase) ? Guessed("OST_StructConnections", "class " + own) : null;
        }

        private static I2rDecision Guessed(string target, string why) { return new I2rDecision { Target = target, Why = "worked out: " + why, Guessed = true }; }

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
