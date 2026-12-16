using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.IfcExport
{
    /// <summary>
    /// The right IFC class for building services categories.
    ///
    /// Revit decides an element's class from, in order: the "Export to IFC As" parameters on the element and its type, then the
    /// category mapping table. Autodesk's own table sends whole services categories (Mechanical Equipment, Electrical Fixtures,
    /// Duct Accessories and more) to IfcBuildingElementProxy, "an object of no particular kind", and no tick box on the IFC
    /// dialog changes that. Here one export gets a copy of the user's own table with those rows, and only those, given a class.
    /// A category somebody has already mapped to something else is left as they set it, and a class set on a type still wins.
    ///
    /// Revit 2023 and 2024 read the table from a text file, so the copy is a file. From 2025 it is an element in the model, so the
    /// copy is made inside the export's transaction and deleted again before that is committed.
    /// </summary>
    public static class IfcClasses
    {
        public const string Proxy = "IfcBuildingElementProxy";

        public sealed class Rule
        {
            public readonly long Category;
            public readonly string Name;
            /// <summary>The class from IFC 4 on, where the element itself is specific.</summary>
            public readonly string Ifc4;
            /// <summary>In IFC 2x3 the element is general and its type is specific, so the type is what is named.</summary>
            public readonly string Ifc2x3;

            public Rule(long category, string name, string ifc4, string ifc2x3)
            {
                Category = category;
                Name = name;
                Ifc4 = ifc4;
                Ifc2x3 = ifc2x3;
            }

            public string For(bool ifc4) { return ifc4 ? Ifc4 : Ifc2x3; }
        }

        // Every class here is in the exporter's list of those allowed in IFC 2x3 CV2.0 (right) and IFC 4 Reference View (left).
        // Generic Models and Specialty Equipment are left out on purpose: they hold anything, so no one class is right.
        public static readonly List<Rule> Rules = new List<Rule>
        {
            new Rule(-2001040, "Electrical Equipment", "IfcElectricDistributionBoard", "IfcFlowController"),
            new Rule(-2001060, "Electrical Fixtures", "IfcOutlet", "IfcOutletType"),
            new Rule(-2008087, "Lighting Devices", "IfcSwitchingDevice", "IfcSwitchingDeviceType"),
            new Rule(-2008081, "Communication Devices", "IfcCommunicationsAppliance", "IfcElectricApplianceType"),
            new Rule(-2008079, "Security Devices", "IfcSensor", "IfcSensorType"),
            new Rule(-2001140, "Mechanical Equipment", "IfcUnitaryEquipment", "IfcUnitaryEquipmentType"),
            new Rule(-2008016, "Duct Accessories", "IfcDamper", "IfcDamperType"),
            new Rule(-2008234, "Plumbing Equipment", "IfcEnergyConversionDevice", "IfcEnergyConversionDevice"),
            new Rule(-2008193, "MEP Fabrication Ductwork", "IfcDuctSegment", "IfcDuctSegmentType"),
            new Rule(-2008208, "MEP Fabrication Pipework", "IfcPipeSegment", "IfcPipeSegmentType"),
            new Rule(-2008212, "MEP Fabrication Containment", "IfcCableCarrierSegment", "IfcCableCarrierSegmentType"),
            new Rule(-2008203, "MEP Fabrication Hangers", "IfcDiscreteAccessory", "IfcDiscreteAccessory"),
            new Rule(-2008228, "MEP Fabrication Ductwork Stiffeners", "IfcDiscreteAccessory", "IfcDiscreteAccessory"),
        };

        /// <summary>"ifc.version" values from IFC 4 on.</summary>
        public static bool IsIfc4(string version)
        {
            version = version ?? "";
            return version.StartsWith("IFC4", StringComparison.OrdinalIgnoreCase) ||
                   version.Equals("IFCSG", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsProxy(string name)
        {
            name = (name ?? "").Trim();
            return name.Equals(Proxy, StringComparison.OrdinalIgnoreCase) || name.Equals(Proxy + "Type", StringComparison.OrdinalIgnoreCase);
        }

        // ============================================================
        // the mapping file (Revit 2023 and 2024)
        // ============================================================

        /// <summary>
        /// The table's lines with a class given to the services rows still mapped to a proxy. Columns are category, subcategory,
        /// class, type, user type, id. A subcategory's row goes with its category. Changed gets "category -> class" once each.
        /// </summary>
        public static List<string> Rewrite(IEnumerable<string> lines, bool ifc4, List<string> changed)
        {
            var output = new List<string>();
            foreach (string line in lines)
            {
                string[] cells = line.Split('\t');
                if (line.StartsWith("#", StringComparison.Ordinal) || cells.Length < 3 || !IsProxy(cells[2]))
                {
                    output.Add(line);
                    continue;
                }
                long id;
                long.TryParse(cells[cells.Length - 1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
                string category = cells[0].Trim().TrimEnd(':');
                Rule rule = Rules.FirstOrDefault(r => r.Category == id) ??
                            Rules.FirstOrDefault(r => r.Name.Equals(category, StringComparison.OrdinalIgnoreCase));
                if (rule == null)
                {
                    output.Add(line);
                    continue;
                }
                cells[2] = rule.For(ifc4);
                output.Add(string.Join("\t", cells));
                string note = rule.Name + " -> " + rule.For(ifc4);
                if (!changed.Contains(note)) changed.Add(note);
            }
            return output;
        }

        /// <summary>The mapping file Revit itself would use: the one its ini names, else the one it was installed with. "" when neither is there.</summary>
        internal static string CurrentMapFile(Autodesk.Revit.ApplicationServices.Application app)
        {
            string year = app.VersionNumber;
            try
            {
                string ini = Path.Combine(app.CurrentUsersDataFolderPath, "Revit.ini");
                if (File.Exists(ini))
                {
                    string named = IniValue(File.ReadAllLines(ini), "ExportToClassIFC");
                    if (named.Length > 0)
                    {
                        // written relative to the folder Revit runs from
                        string from = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName) ?? "";
                        string full = Path.GetFullPath(Path.Combine(from, named));
                        if (File.Exists(full)) return full;
                    }
                }
            }
            catch (Exception) { }
            string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk",
                                            "RVT " + year, "exportlayers-ifc-IAI.txt");
            return File.Exists(installed) ? installed : "";
        }

        internal static string IniValue(IEnumerable<string> lines, string key)
        {
            foreach (string line in lines)
            {
                int at = line.IndexOf('=');
                if (at > 0 && line.Substring(0, at).Trim().Equals(key, StringComparison.OrdinalIgnoreCase)) return line.Substring(at + 1).Trim();
            }
            return "";
        }

        /// <summary>Write the corrected copy of source and return where it is. Kept after the export so it can be read by eye.</summary>
        public static string WriteMapFile(string source, string folder, string year, bool ifc4, List<string> changed)
        {
            // Read whatever it was saved as; Revit writes and expects UTF-16.
            List<string> lines = Rewrite(File.ReadAllLines(source), ifc4, changed);
            Directory.CreateDirectory(folder);
            string target = Path.Combine(folder, "classes_" + year + (ifc4 ? "_ifc4" : "_ifc2x3") + ".txt");
            File.WriteAllLines(target, lines, Encoding.Unicode);
            return target;
        }

        internal static string MapFolder()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "IfcClasses");
        }

        // ============================================================
        // one export
        // ============================================================

        /// <summary>
        /// What an export changes for its own use and puts back. Prepare inside the export's transaction, Restore before it is
        /// committed. Neither throws: an export with Revit's own classes is worth more than no export.
        /// </summary>
        public sealed class Session
        {
            private readonly Document doc;
            private readonly Action<string> log;
            /// <summary>Why the classes could not be corrected, for the report. "" when they were, or were not asked for.</summary>
            public string Problem = "";
#if !REVIT2023 && !REVIT2024
            private const string TemplateName = "RevoBIM temporary IFC classes";
            private ElementId template = ElementId.InvalidElementId;
#endif
#if !REVIT2023 && !REVIT2024 && !REVIT2025
            private bool[] before;
#endif

            public Session(Document doc, Action<string> log)
            {
                this.doc = doc;
                this.log = log ?? (text => { });
            }

            public void Prepare(IFCExportOptions options, bool correct, bool ifc4, string namedMapping, bool[] propertySets)
            {
                try { SetPropertySets(propertySets); }
                catch (Exception error) { log("IFC property set switches could not be set: " + error.Message); }
                try { SetClasses(options, correct, ifc4, namedMapping ?? ""); }
                catch (Exception error)
                {
                    Problem = error.Message;
                    log("IFC classes: could not be corrected, Revit's own were used - " + error);
                }
            }

#if REVIT2023 || REVIT2024
            private void SetClasses(IFCExportOptions options, bool correct, bool ifc4, string namedMapping)
            {
                if (!correct) return;
                string source = CurrentMapFile(doc.Application);
                if (source.Length == 0)
                {
                    Problem = "Revit's IFC mapping file was not found";
                    log("IFC classes: " + Problem + "; Revit's own classes were used");
                    return;
                }
                var changed = new List<string>();
                string target = WriteMapFile(source, MapFolder(), doc.Application.VersionNumber, ifc4, changed);
                options.FamilyMappingFile = target;
                log("IFC classes: from " + source + ", written to " + target);
                log("IFC classes: " + (changed.Count > 0 ? string.Join("; ", changed) : "nothing left to correct"));
            }

            private void SetPropertySets(bool[] wanted) { }

            public void Restore() { }
#else
            private void SetClasses(IFCExportOptions options, bool correct, bool ifc4, string namedMapping)
            {
                IFCCategoryTemplate named = namedMapping.Length > 0 ? IFCCategoryTemplate.FindByName(doc, namedMapping) : null;
                if (!correct)
                {
                    if (named != null) options.AddOption("CategoryMapping", namedMapping);
                    return;
                }
                IFCCategoryTemplate left = IFCCategoryTemplate.FindByName(doc, TemplateName);
                if (left != null) doc.Delete(left.Id); // an export that was killed before it could tidy up

                IFCCategoryTemplate source = named ?? IFCCategoryTemplate.GetActiveTemplate(doc) ??
                                             IFCCategoryTemplate.GetOrCreateInSessionTemplate(doc);
                IFCCategoryTemplate copy = null;
                try { copy = source?.CopyTemplate(doc, TemplateName); }
                catch (Exception error) { log("IFC classes: the current mapping could not be copied (" + error.Message + "); Revit's default is the base"); }
                copy = copy ?? IFCCategoryTemplate.Create(doc, TemplateName);
                template = copy.Id;
                copy.UpdateCategoryList(doc);

                var changed = new List<string>();
                var refused = new List<string>();
                foreach (Rule rule in Rules)
                {
                    ElementId id = RevitCompat.Id(rule.Category);
                    ExportIFCCategoryInfo info = copy.GetMappingInfoById(doc, id, CustomSubCategoryId.None);
                    if (info != null && !info.IFCExportFlag) continue;
                    if (info != null && !string.IsNullOrWhiteSpace(info.IFCEntityName) && !IsProxy(info.IFCEntityName)) continue;
                    Category category = Category.GetCategory(doc, id);
                    if (category == null) continue;
                    var key = new ExportIFCCategoryKey(category.Name, "", CustomSubCategoryId.None);
                    copy.SetMappingInfo(key, new ExportIFCCategoryInfo(true, rule.For(ifc4), "", "", info?.IFCPresentationLayerName ?? ""));
                    string now = copy.GetMappingInfoById(doc, id, CustomSubCategoryId.None)?.IFCEntityName ?? "";
                    (now == rule.For(ifc4) ? changed : refused).Add(rule.Name + " -> " + rule.For(ifc4));
                }
                doc.Regenerate();
                options.AddOption("CategoryMapping", TemplateName);
                log("IFC classes: " + (changed.Count > 0 ? string.Join("; ", changed) : "nothing left to correct"));
                if (refused.Count > 0)
                {
                    Problem = "Revit did not take the class for " + string.Join(", ", refused);
                    log("IFC classes: " + Problem);
                }
            }

#if REVIT2025
            private void SetPropertySets(bool[] wanted) { }
#else
            /// <summary>From Revit 2026 these five are read from the model's in-session parameter template, not from the options.</summary>
            private void SetPropertySets(bool[] wanted)
            {
                IFCParameterTemplate parameters = IFCParameterTemplate.GetOrCreateInSessionTemplate(doc);
                if (parameters == null) return;
                before = new[]
                {
                    parameters.ExportIFCCommonPropertySets, parameters.ExportRevitElementParameters, parameters.ExportRevitMaterialParameters,
                    parameters.ExportRevitSchedules, parameters.ExportIFCBaseQuantities,
                };
                Apply(parameters, wanted);
            }

            private static void Apply(IFCParameterTemplate parameters, bool[] values)
            {
                parameters.ExportIFCCommonPropertySets = values[0];
                parameters.ExportRevitElementParameters = values[1];
                parameters.ExportRevitMaterialParameters = values[2];
                parameters.ExportRevitSchedules = values[3];
                parameters.ExportIFCBaseQuantities = values[4];
            }
#endif

            public void Restore()
            {
                try
                {
                    if (template != ElementId.InvalidElementId) doc.Delete(template);
                }
                catch (Exception error) { log("IFC classes: the temporary mapping could not be removed from the model: " + error.Message); }
                template = ElementId.InvalidElementId;
#if !REVIT2025
                try
                {
                    if (before != null) Apply(IFCParameterTemplate.GetOrCreateInSessionTemplate(doc), before);
                }
                catch (Exception error) { log("IFC property set switches could not be put back: " + error.Message); }
                before = null;
#endif
            }
#endif
        }

        // ============================================================
        // what came out
        // ============================================================

        /// <summary>How many elements of each class an .ifc holds, and what the ones without a class are.</summary>
        public sealed class Tally
        {
            public Dictionary<string, int> Classes = new Dictionary<string, int>(StringComparer.Ordinal);
            public Dictionary<string, int> Proxies = new Dictionary<string, int>(StringComparer.Ordinal);

            public int Total { get { return Classes.Values.Sum(); } }
            public int ProxyCount { get { return Proxies.Values.Sum(); } }

            public string ClassText()
            {
                return string.Join(", ", Classes.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)
                                                .Select(p => p.Value + " " + p.Key));
            }

            public string ProxyText(int limit)
            {
                var rows = Proxies.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();
                string text = string.Join(", ", rows.Take(limit).Select(p => p.Key + " (" + p.Value + ")"));
                return rows.Count > limit ? text + " and " + (rows.Count - limit) + " more" : text;
            }
        }

        // Rooted things that are not elements in the building.
        private static readonly HashSet<string> NotElements = new HashSet<string>(StringComparer.Ordinal)
        {
            "IFCPROJECT", "IFCSITE", "IFCBUILDING", "IFCBUILDINGSTOREY", "IFCPROPERTYSET", "IFCELEMENTQUANTITY", "IFCGROUP", "IFCSYSTEM",
            "IFCDISTRIBUTIONSYSTEM", "IFCDISTRIBUTIONPORT", "IFCZONE", "IFCGRID", "IFCPRESENTATIONLAYERASSIGNMENT", "IFCTYPEPRODUCT",
            "IFCTYPEOBJECT", "IFCDOORSTYLE", "IFCWINDOWSTYLE", "IFCOPENINGELEMENT", "IFCANNOTATION", "IFCBUILDINGSYSTEM",
        };

        /// <summary>Read a plain .ifc line by line. Null for another file type or one that cannot be read.</summary>
        public static Tally Count(string path)
        {
            try
            {
                if (!string.Equals(Path.GetExtension(path), ".ifc", StringComparison.OrdinalIgnoreCase)) return null;
                var tally = new Tally();
                using (var reader = new StreamReader(path, Encoding.ASCII, false, 1 << 16))
                {
                    string line;
                    while ((line = reader.ReadLine()) != null) Add(tally, line);
                }
                return tally;
            }
            catch (Exception) { return null; }
        }

        internal static void Add(Tally tally, string line)
        {
            // #123= IFCFLOWTERMINAL('22 character guid',#42,'Family:Type:345678',...
            if (line.Length < 30 || line[0] != '#') return;
            int equals = line.IndexOf('=');
            if (equals < 0) return;
            int start = equals + 1;
            while (start < line.Length && line[start] == ' ') start++;
            int open = line.IndexOf('(', start);
            // the owner history comes next: a reference, or $ where IFC 4 leaves it out
            if (open < 0 || open + 26 >= line.Length || line[open + 1] != '\'' || line[open + 24] != '\'' || line[open + 25] != ',' ||
                (line[open + 26] != '#' && line[open + 26] != '$')) return;
            string name = line.Substring(start, open - start);
            if (name.StartsWith("IFCREL", StringComparison.Ordinal) || name.StartsWith("IFCPROPERTY", StringComparison.Ordinal) ||
                name.StartsWith("IFCQUANTITY", StringComparison.Ordinal) || name.StartsWith("IFCMATERIAL", StringComparison.Ordinal) ||
                name.EndsWith("PROPERTIES", StringComparison.Ordinal) || name.EndsWith("TYPE", StringComparison.Ordinal) ||
                NotElements.Contains(name)) return;
            int count;
            tally.Classes.TryGetValue(name, out count);
            tally.Classes[name] = count + 1;
            // a builder's work opening is meant to be a proxy: IFC has no closer class for it
            if (name != "IFCBUILDINGELEMENTPROXY" || line.Contains(".PROVISIONFORVOID.")) return;
            string label = ElementName(line, open + 25);
            tally.Proxies.TryGetValue(label, out count);
            tally.Proxies[label] = count + 1;
        }

        /// <summary>The name after the owner history, without the element id Revit adds on the end.</summary>
        private static string ElementName(string line, int from)
        {
            int quote = line.IndexOf('\'', from);
            int end = quote < 0 ? -1 : line.IndexOf('\'', quote + 1);
            if (end < 0) return "(no name)";
            string name = line.Substring(quote + 1, end - quote - 1);
            int colon = name.LastIndexOf(':');
            if (colon > 0 && name.Skip(colon + 1).All(char.IsDigit)) name = name.Substring(0, colon);
            return name.Length > 0 ? name : "(no name)";
        }
    }
}
