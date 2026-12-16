using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>One line of the user's file: where to look, for what, and the Revit category it means.</summary>
    public sealed class I2rRuleLine
    {
        /// <summary>name, group, class, system, layer, material, any, exact, or rest.</summary>
        public string Field = "name";
        /// <summary>Words or phrases with commas between them; for class, IFC class names; for exact, "property = value", as it stands.</summary>
        public string Words = "";
        /// <summary>OST_... or a category name as Revit shows it.</summary>
        public string Target = "";

        public bool Usable { get { return Words.Trim(' ', ',').Length > 0 && Target.Length > 0 && I2rMap.Fields.Contains(Field); } }
        public override string ToString() { return Field + ": " + Words + " | " + Target; }
    }

    /// <summary>
    /// The IFC class to Revit category list, the categories to choose from, and the user's own file. Compiled into both the add-in and
    /// the RevoBIM IFC Converter app, whose settings window edits that file, so it must never reference the Revit API.
    /// </summary>
    public static class I2rMap
    {
        public static readonly string[] Fields = { "name", "group", "class", "system", "layer", "material", "any", Exact, Rest };
        /// <summary>One value of one property, or one name in the tree (I2rModel.TreeKey). The app's Inspect and match window writes these.</summary>
        public const string Exact = "exact";
        /// <summary>The same, but only for the elements that nothing else finds a category for.</summary>
        public const string Rest = "rest";

        public static I2rRuleLine ExactLine(string property, string value, string target, bool rest = false) { return new I2rRuleLine { Field = rest ? Rest : Exact, Words = property + " = " + value, Target = target }; }

        /// <summary>The two halves of an exact rule. False if it has not got them.</summary>
        public static bool ExactParts(I2rRuleLine line, out string property, out string value)
        {
            int at = line.Words.IndexOf(" = ", StringComparison.Ordinal);
            property = at < 0 ? "" : line.Words.Substring(0, at).Trim();
            value = at < 0 ? "" : line.Words.Substring(at + 3).Trim();
            return property.Length > 0 && value.Length > 0;
        }

        /// <summary>A heading, then "category: classes". An empty category is one that only its name or its type can settle.</summary>
        private static readonly string[] Text =
        {
            "Structure and fabric",
            "OST_Walls: IfcWall IfcWallStandardCase IfcWallElementedCase", "OST_Floors: IfcSlab IfcSlabStandardCase IfcSlabElementedCase",
            "OST_Roofs: IfcRoof", "OST_Columns: IfcColumn IfcColumnStandardCase",
            "OST_StructuralFraming: IfcBeam IfcBeamStandardCase IfcMember IfcMemberStandardCase",
            "OST_StructuralFoundation: IfcFooting IfcPile IfcDeepFoundation IfcCaissonFoundation", "OST_Rebar: IfcReinforcingBar IfcReinforcingMesh IfcTendon",
            "OST_Doors: IfcDoor IfcDoorStandardCase", "OST_Windows: IfcWindow IfcWindowStandardCase", "OST_Stairs: IfcStair IfcStairFlight",
            "OST_Ramps: IfcRamp IfcRampFlight", "OST_StairsRailing: IfcRailing", "OST_CurtainWallPanels: IfcCurtainWall",
            "OST_Furniture: IfcFurniture IfcFurnishingElement IfcSystemFurnitureElement", "OST_SpecialityEquipment: IfcTransportElement",
            "OST_StructConnections: IfcMechanicalFastener IfcFastener",
            ": IfcCovering IfcPlate IfcPlateStandardCase IfcBuildingElementPart IfcDiscreteAccessory",

            "Pipework and plumbing",
            "OST_PipeCurves: IfcPipeSegment", "OST_PipeFitting: IfcPipeFitting",
            "OST_PipeAccessory: IfcValve IfcFilter IfcFlowMeter IfcFlowInstrument IfcInterceptor",
            "OST_PlumbingFixtures: IfcSanitaryTerminal IfcWasteTerminal IfcStackTerminal", "OST_Sprinklers: IfcFireSuppressionTerminal",

            "Ductwork and plant",
            "OST_DuctCurves: IfcDuctSegment", "OST_DuctFitting: IfcDuctFitting", "OST_DuctAccessory: IfcDamper IfcDuctSilencer IfcAirTerminalBox",
            "OST_DuctTerminal: IfcAirTerminal",
            "OST_MechanicalEquipment: IfcUnitaryEquipment IfcAirToAirHeatRecovery IfcCondenser IfcTank IfcHeatExchanger IfcPump IfcChiller " +
                "IfcCoolingTower IfcBoiler IfcCoil IfcSpaceHeater IfcCompressor IfcHumidifier IfcFan IfcEvaporator IfcEvaporativeCooler " +
                "IfcCooledBeam IfcBurner IfcEngine IfcTubeBundle",

            "Electrical",
            "OST_CableTray: IfcCableCarrierSegment", "OST_CableTrayFitting: IfcCableCarrierFitting",
            "OST_ElectricalEquipment: IfcElectricDistributionBoard IfcElectricDistributionPoint IfcTransformer IfcElectricGenerator " +
                "IfcElectricFlowStorageDevice IfcSolarDevice IfcMotorConnection IfcElectricMotor IfcProtectiveDevice",
            "OST_ElectricalFixtures: IfcOutlet IfcJunctionBox IfcElectricAppliance", "OST_LightingFixtures: IfcLightFixture IfcLamp",
            "OST_LightingDevices: IfcSwitchingDevice", "OST_CommunicationDevices: IfcCommunicationsAppliance IfcAudioVisualAppliance",
            "OST_FireAlarmDevices: IfcAlarm", ": IfcCableSegment IfcCableFitting IfcSensor IfcController IfcActuator IfcUnitaryControlElement",

            "Says little by itself (settled by type or name)",
            ": IfcBuildingElementProxy IfcBuiltElement IfcBuildingElement IfcProxy IfcDistributionElement IfcDistributionFlowElement " +
                "IfcDistributionControlElement IfcDistributionChamberElement IfcFlowSegment IfcFlowFitting IfcFlowTerminal IfcFlowController " +
                "IfcFlowMovingDevice IfcFlowStorageDevice IfcFlowTreatmentDevice IfcEnergyConversionDevice IfcElectricalElement IfcEquipmentElement",
        };

        // Imported as shapes too, though nothing is to be done with them, so they are part of the count.
        private const string Others = "IfcOpeningElement IfcOpeningStandardCase IfcVoidingFeature IfcDistributionPort IfcSpace IfcElementAssembly IfcVirtualElement " +
                                      "IfcGeographicElement IfcCivilElement IfcAnnotation";

        public sealed class ClassDefault
        {
            public string Group = "", Class = "", Category = "";
        }

        public static readonly List<ClassDefault> Classes = Build();
        public static readonly Dictionary<string, string> ByClass =
            Classes.Where(c => c.Category.Length > 0).ToDictionary(c => c.Class, c => c.Category, StringComparer.OrdinalIgnoreCase);
        /// <summary>Upper case, as an IFC file writes them, to the name as it is spelt.</summary>
        private static readonly Dictionary<string, string> Products =
            Classes.Select(c => c.Class).Concat(Others.Split(' ')).ToDictionary(c => c.ToUpperInvariant(), c => c);

        private static List<ClassDefault> Build()
        {
            var all = new List<ClassDefault>();
            string group = "";
            foreach (string line in Text)
            {
                int colon = line.IndexOf(':');
                if (colon < 0) { group = line; continue; }
                foreach (string name in line.Substring(colon + 1).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    all.Add(new ClassDefault { Group = group, Class = name, Category = line.Substring(0, colon) });
            }
            return all;
        }

        /// <summary>The categories names and properties are read for, and offered first of all. Name as Revit shows it in English, and its built-in name.</summary>
        public static readonly List<KeyValuePair<string, string>> Categories = (
            "Air Terminals=OST_DuctTerminal;Cable Tray Fittings=OST_CableTrayFitting;Cable Trays=OST_CableTray;Casework=OST_Casework;Ceilings=OST_Ceilings;" +
            "Columns=OST_Columns;Communication Devices=OST_CommunicationDevices;Conduit Fittings=OST_ConduitFitting;Conduits=OST_Conduit;" +
            "Curtain Panels=OST_CurtainWallPanels;Curtain Wall Mullions=OST_CurtainWallMullions;Data Devices=OST_DataDevices;Doors=OST_Doors;" +
            "Duct Accessories=OST_DuctAccessory;Duct Fittings=OST_DuctFitting;Ducts=OST_DuctCurves;Electrical Equipment=OST_ElectricalEquipment;" +
            "Electrical Fixtures=OST_ElectricalFixtures;Fire Alarm Devices=OST_FireAlarmDevices;Flex Ducts=OST_FlexDuctCurves;Flex Pipes=OST_FlexPipeCurves;" +
            "Floors=OST_Floors;Furniture=OST_Furniture;Furniture Systems=OST_FurnitureSystems;Generic Models=OST_GenericModel;" +
            "Lighting Devices=OST_LightingDevices;Lighting Fixtures=OST_LightingFixtures;Mechanical Equipment=OST_MechanicalEquipment;" +
            "Nurse Call Devices=OST_NurseCallDevices;Parking=OST_Parking;Pipe Accessories=OST_PipeAccessory;Pipe Fittings=OST_PipeFitting;Pipes=OST_PipeCurves;" +
            "Planting=OST_Planting;Plumbing Fixtures=OST_PlumbingFixtures;Railings=OST_StairsRailing;Ramps=OST_Ramps;Roads=OST_Roads;Roofs=OST_Roofs;" +
            "Security Devices=OST_SecurityDevices;Site=OST_Site;Specialty Equipment=OST_SpecialityEquipment;Sprinklers=OST_Sprinklers;Stairs=OST_Stairs;" +
            "Structural Columns=OST_StructuralColumns;Structural Connections=OST_StructConnections;Structural Foundations=OST_StructuralFoundation;" +
            "Structural Framing=OST_StructuralFraming;Structural Rebar=OST_Rebar;Structural Stiffeners=OST_StructuralStiffener;" +
            "Telephone Devices=OST_TelephoneDevices;Topography=OST_Topography;Walls=OST_Walls;Windows=OST_Windows")
            .Split(';').Select(Pair).ToList();

        private static KeyValuePair<string, string> Pair(string pair) { return new KeyValuePair<string, string>(pair.Split('=')[0].Trim(), pair.Split('=')[1].Trim()); }

        /// <summary>The rest of Revit's model categories: only ever chosen by the user, never worked out from a name.</summary>
        public static readonly List<KeyValuePair<string, string>> Rarer = (
            "Abutments=OST_BridgeAbutments;Audio Visual Devices=OST_AudioVisualDevices;Bearings=OST_BridgeBearings;Bridge Cables=OST_BridgeCables;Bridge Decks=OST_BridgeDecks;" +
            "Bridge Framing=OST_BridgeFraming;Curtain Systems=OST_CurtaSystem;Duct Insulations=OST_DuctInsulations;Duct Linings=OST_DuctLinings;Entourage=OST_Entourage;" +
            "Expansion Joints=OST_ExpansionJoints;Fire Protection=OST_FireProtection;Food Service Equipment=OST_FoodServiceEquipment;Hardscape=OST_Hardscape;Mass=OST_Mass;" +
            "Mechanical Control Devices=OST_MechanicalControlDevices;Medical Equipment=OST_MedicalEquipment;MEP Ancillary Framing=OST_MEPAncillaryFraming;" +
            "MEP Fabrication Containment=OST_FabricationContainment;MEP Fabrication Ductwork=OST_FabricationDuctwork;MEP Fabrication Ductwork Stiffeners=OST_FabricationDuctworkStiffeners;" +
            "MEP Fabrication Hangers=OST_FabricationHangers;MEP Fabrication Pipework=OST_FabricationPipework;Piers=OST_BridgePiers;Pipe Insulations=OST_PipeInsulations;" +
            "Plumbing Equipment=OST_PlumbingEquipment;Signage=OST_Signage;Structural Area Reinforcement=OST_AreaRein;Structural Beam Systems=OST_StructuralFramingSystem;" +
            "Structural Fabric Areas=OST_FabricAreas;Structural Fabric Reinforcement=OST_FabricReinforcement;Structural Path Reinforcement=OST_PathRein;" +
            "Structural Rebar Couplers=OST_Coupler;Structural Tendons=OST_StructuralTendons;Structural Trusses=OST_StructuralTruss;Temporary Structures=OST_TemporaryStructure;" +
            "Toposolid=OST_Toposolid;Vertical Circulation=OST_VerticalCirculation;Vibration Management=OST_VibrationManagement").Split(';').Select(Pair).ToList();

        // What people call them, for Revit's own name is not always the one looked for.
        private static readonly string[] OtherNames =
        {
            "Beams=OST_StructuralFraming", "Structural Beams=OST_StructuralFraming", "Bracing=OST_StructuralFraming", "Slabs=OST_Floors", "Piles=OST_StructuralFoundation",
            "Handrails=OST_StairsRailing", "Plates and Bolts=OST_StructConnections", "Reinforcement=OST_Rebar",
        };

        // Swapped whole, as names are asked for while a file is read in the background.
        private static Dictionary<string, string> labels = Named(Categories.Concat(Rarer));

        private static Dictionary<string, string> Named(IEnumerable<KeyValuePair<string, string>> all)
        {
            return all.GroupBy(c => c.Value, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Key, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>"Pipe Fittings" for OST_PipeFitting; anything not in the list as it is.</summary>
        public static string Label(string category) { return labels.TryGetValue(category, out string name) ? name : category; }

        /// <summary>Where each Revit notes the categories it lets an imported shape be in, "name=OST_..." on a line.</summary>
        public static string AcceptedFile(string folder, string year) { return Path.Combine(folder, "ifc_revit_categories_" + year + ".txt"); }

        /// <summary>Every category to choose from, by name, with the other names among them. Once a Revit has noted what it takes, what none of them takes is gone and what was missing is there.</summary>
        public static List<KeyValuePair<string, string>> Offered(string folder = null)
        {
            var accepted = new List<KeyValuePair<string, string>>();
            try
            {
                foreach (string file in Directory.GetFiles(folder ?? Path.GetDirectoryName(UserFile()), "ifc_revit_categories_*.txt"))
                    accepted.AddRange(File.ReadAllLines(file).Where(line => line.IndexOf('=') > 0).Select(Pair));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            var taken = new HashSet<string>(accepted.Select(c => c.Value), StringComparer.OrdinalIgnoreCase);
            List<KeyValuePair<string, string>> all = Categories.Concat(Rarer.Where(c => taken.Count == 0 || taken.Contains(c.Value))).Concat(accepted).ToList();
            labels = Named(Categories.Concat(Rarer).Concat(accepted));
            return Named(all).Select(c => new KeyValuePair<string, string>(c.Value, c.Key))
                .Concat(OtherNames.Select(Pair).Select(c => new KeyValuePair<string, string>(c.Key + " (" + Label(c.Value) + ")", c.Value)))
                .OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ============================================================ the user's file

        public static string UserFile()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "ifc_to_revit_rules.txt");
        }

        public const string Starter =
            "# RevoBIM IFC to Revit - your own category rules. The RevoBIM IFC Converter's Categories window edits this file.\r\n" +
            "# One rule a line:   where: words, more words | Revit category\r\n" +
            "#   where   name (name, type or description), group (a name above it in the file's tree), class, system, layer, material or any.\r\n" +
            "#           Left out, it is name.\r\n" +
            "#   words   whole words or phrases, separated by commas. Any one is enough. For class, IFC class names.\r\n" +
            "#   exact: property = value | category   is one whole value, from the Inspect and match window. (tree) is a name in the file's tree.\r\n" +
            "#   rest: property = value | category    is the same, only for the elements that would otherwise stay in Generic Models.\r\n" +
            "# These come before the built-in rules and apply to every element: exact ones first, then words, the first that fits, then classes.\r\n";

        /// <summary>The usable rules in the lines. problems is given the ones that are not.</summary>
        public static List<I2rRuleLine> Parse(IEnumerable<string> lines, List<string> problems)
        {
            var rules = new List<I2rRuleLine>();
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                int bar = line.LastIndexOf('|');
                var rule = new I2rRuleLine { Words = bar < 0 ? "" : line.Substring(0, bar).Trim(), Target = bar < 0 ? "" : line.Substring(bar + 1).Trim() };
                int colon = rule.Words.IndexOf(':');
                if (colon >= 0)
                {
                    rule.Field = rule.Words.Substring(0, colon).Trim().ToLowerInvariant();
                    rule.Words = rule.Words.Substring(colon + 1).Trim();
                }
                if (rule.Usable) rules.Add(rule);
                else if (problems != null) problems.Add(line);
            }
            return rules;
        }

        public static List<I2rRuleLine> Load(string path, List<string> problems)
        {
            return File.Exists(path) ? Parse(File.ReadAllLines(path), problems) : new List<I2rRuleLine>();
        }

        /// <summary>Written beside the file and swapped in. Lines that could not be read are kept, as notes.</summary>
        public static void Save(string path, IEnumerable<I2rRuleLine> rules)
        {
            var unread = new List<string>();
            List<string> kept = File.Exists(path) ? File.ReadAllLines(path).Where(line => line.StartsWith("# not read: ", StringComparison.Ordinal)).ToList() : new List<string>();
            Load(path, unread);
            kept.AddRange(unread.Select(line => "# not read: " + line));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string fresh = path + ".new";
            File.WriteAllText(fresh, Starter + string.Concat(kept.Distinct().Select(line => line + "\r\n")) +
                                     string.Concat(rules.Where(rule => rule.Usable).Select(rule => rule + "\r\n")), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(fresh, path, null);
            else File.Move(fresh, path);
        }

        // ============================================================ what is in a file

        public static bool IsProduct(string ifcClass) { return Products.ContainsKey(ifcClass.ToUpperInvariant()); }

        /// <summary>IfcSlab for IFCSLAB. One that is not listed only has its start put right.</summary>
        public static string Spelling(string upper)
        {
            return Products.TryGetValue(upper, out string name) ? name : upper == "IFCPROJECT" ? "IfcProject" : upper.Length > 4 ? "Ifc" + upper[3] + upper.Substring(4).ToLowerInvariant() : upper;
        }

        /// <summary>How many of each class of thing an .ifc holds, read straight through its text. Empty for .ifczip and .ifcxml.</summary>
        public static Dictionary<string, int> Scan(string path)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (!path.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase)) return counts;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
            using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1 << 20))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length < 8 || line[0] != '#') continue;
                    int at = line.IndexOf('=');
                    if (at < 0) continue;
                    at++;
                    while (at < line.Length && line[at] == ' ') at++;
                    int end = line.IndexOf('(', at);
                    if (end < 0 || end - at > 40) continue;
                    if (!Products.TryGetValue(line.Substring(at, end - at).TrimEnd().ToUpperInvariant(), out string name)) continue;
                    counts.TryGetValue(name, out int count);
                    counts[name] = count + 1;
                }
            }
            return counts;
        }
    }
}
