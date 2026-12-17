using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Tools.IfcExport;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>One thing in an IFC file, with its place in the file's own tree and everything its property sets say.</summary>
    public sealed class I2rElement
    {
        public string Guid = "", Class = "", Name = "", Description = "", ObjectType = "", TypeName = "", TypeClass = "", Material = "", System = "";
        /// <summary>It has geometry of its own. A heading in the tree has none.</summary>
        public bool Shape;
        /// <summary>Other things hang under it in the tree.</summary>
        public bool HasParts;
        public I2rElement Above;
        /// <summary>Its number in the file, the one after the #.</summary>
        public int Id;
        internal readonly List<Dictionary<string, string>> Sets = new List<Dictionary<string, string>>();

        /// <summary>The names over it in the tree, nearest first. The project itself is left out.</summary>
        public IEnumerable<string> Tree()
        {
            I2rElement at = Above;
            for (int depth = 0; at != null && depth < 40; depth++, at = at.Above)
                if (at.Name.Length > 0 && !at.Class.Equals("IfcProject", StringComparison.OrdinalIgnoreCase)) yield return at.Name;
        }

        /// <summary>What it has for a property, or for one of I2rModel's own names. "" for nothing. Not for the tree, which has many.</summary>
        public string Value(string property)
        {
            switch (property)
            {
                case I2rModel.ClassKey: return Class;
                case I2rModel.TypeKey: return TypeName;
                case I2rModel.ObjectTypeKey: return ObjectType;
                case I2rModel.MaterialKey: return Material;
                case I2rModel.SystemKey: return System;
            }
            foreach (var set in Sets)
                if (set.TryGetValue(property, out string value) && value.Length > 0) return value;
            return "";
        }

        /// <summary>Every property once, as Value gives it.</summary>
        public IEnumerable<KeyValuePair<string, string>> Properties()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in Sets.SelectMany(set => set))
                if (pair.Value.Length > 0 && seen.Add(pair.Key)) yield return pair;
        }
    }

    /// <summary>
    /// An .ifc read straight from its text: what is in it, the tree it is arranged in and its properties. For files whose IFC classes say
    /// little and whose own groups and properties say it all. The app shows it for matching and the add-in reads it again when converting,
    /// so both go by the same thing. No Revit API in here.
    /// </summary>
    public sealed class I2rModel
    {
        // Looked up like properties. The brackets keep them apart from a property of the same name.
        public const string TreeKey = "(tree)", ClassKey = "(class)", TypeKey = "(type)", ObjectTypeKey = "(object type)", MaterialKey = "(material)", SystemKey = "(system)";

        /// <summary>Everything placed in the file, by its GUID.</summary>
        public readonly Dictionary<string, I2rElement> ByGuid = new Dictionary<string, I2rElement>(StringComparer.Ordinal);
        /// <summary>The things with a shape that a category can be given to.</summary>
        public List<I2rElement> Elements = new List<I2rElement>();

        private static readonly string[] None = Array.Empty<string>();
        private readonly Dictionary<string, string> texts = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<int, I2rElement> things = new Dictionary<int, I2rElement>();
        private readonly Dictionary<int, KeyValuePair<string, string>> values = new Dictionary<int, KeyValuePair<string, string>>();
        private readonly Dictionary<int, int[]> sets = new Dictionary<int, int[]>();
        private readonly Dictionary<int, Dictionary<string, string>> filled = new Dictionary<int, Dictionary<string, string>>();
        private readonly Dictionary<int, KeyValuePair<I2rElement, int[]>> types = new Dictionary<int, KeyValuePair<I2rElement, int[]>>();
        private readonly Dictionary<int, KeyValuePair<string, int[]>> materials = new Dictionary<int, KeyValuePair<string, int[]>>();
        // Relation, the one, the many.
        private readonly List<KeyValuePair<string, KeyValuePair<int, int[]>>> links = new List<KeyValuePair<string, KeyValuePair<int, int[]>>>();

        /// <summary>Null for .ifczip and .ifcxml, which are not plain text of this kind.</summary>
        public static I2rModel Read(string path)
        {
            if (!path.EndsWith(".ifc", StringComparison.OrdinalIgnoreCase)) return null;
            var model = new I2rModel();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true, 1 << 20))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length < 8 || line[0] != '#') continue;
                    if (!Ends(line))
                    {
                        // One record over several lines.
                        var whole = new StringBuilder(line);
                        string more;
                        while ((more = reader.ReadLine()) != null)
                        {
                            whole.Append(more);
                            if (Ends(more)) break;
                        }
                        line = whole.ToString();
                    }
                    model.Record(line);
                }
            }
            model.Join();
            return model;
        }

        private static bool Ends(string line)
        {
            for (int at = line.Length - 1; at >= 0; at--)
                if (line[at] != ' ' && line[at] != '\t') return line[at] == ';';
            return false;
        }

        // ============================================================ one record

        private void Record(string line)
        {
            int at = line.IndexOf('=');
            if (at < 0 || !int.TryParse(line.Substring(1, at - 1), NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture, out int id)) return;
            at++;
            while (at < line.Length && line[at] == ' ') at++;
            int open = line.IndexOf('(', at);
            if (open < 0 || open - at > 60) return;
            string kind = line.Substring(at, open - at).TrimEnd().ToUpperInvariant();
            if (kind == "IFCPROPERTYSINGLEVALUE" || kind == "IFCPROPERTYENUMERATEDVALUE")
            {
                List<string> parts = Parts(line, open);
                if (parts.Count < 3) return;
                string value = Plain(parts[2]);
                if (value.Length > 0) values[id] = new KeyValuePair<string, string>(Shared(Text(parts[0])), Shared(value));
                return;
            }
            if (kind.StartsWith("IFCMATERIAL", StringComparison.Ordinal))
            {
                List<string> parts = Parts(line, open);
                materials[id] = kind == "IFCMATERIAL" ? new KeyValuePair<string, int[]>(Shared(Text(parts[0])), Array.Empty<int>())
                                                      : new KeyValuePair<string, int[]>("", parts.SelectMany(Ids).ToArray());
                return;
            }
            // Everything else of use starts with a GUID.
            int first = open + 1;
            while (first < line.Length && line[first] == ' ') first++;
            if (first + 23 >= line.Length || line[first] != '\'' || line[first + 23] != '\'') return;
            List<string> fields = Parts(line, open);
            if (kind.StartsWith("IFCREL", StringComparison.Ordinal)) Relation(kind, fields);
            else if (kind == "IFCPROPERTYSET") { if (fields.Count > 4) sets[id] = Ids(fields[4]).ToArray(); }
            else if (kind.EndsWith("TYPE", StringComparison.Ordinal) || kind.EndsWith("STYLE", StringComparison.Ordinal))
            {
                if (fields.Count > 5)
                    types[id] = new KeyValuePair<I2rElement, int[]>(new I2rElement { Class = Shared(kind), Name = Shared(Text(fields[2])) }, Ids(fields[5]).ToArray());
            }
            else if (fields.Count > 4 && !kind.StartsWith("IFCPROPERTY", StringComparison.Ordinal) && kind != "IFCELEMENTQUANTITY")
            {
                things[id] = new I2rElement
                {
                    Id = id,
                    Guid = line.Substring(first + 1, 22), Class = I2rMap.Spelling(kind), Name = Shared(Text(fields[2])), Description = Shared(Text(fields[3])),
                    ObjectType = Shared(Text(fields[4])), Shape = kind != "IFCPROJECT" && fields.Count > 6 && fields[6].StartsWith("#", StringComparison.Ordinal),
                };
            }
        }

        private void Relation(string kind, List<string> fields)
        {
            if (fields.Count < 6) return;
            switch (kind)
            {
                case "IFCRELAGGREGATES": case "IFCRELNESTS": case "IFCRELVOIDSELEMENT": case "IFCRELFILLSELEMENT": // the one, then the many
                    Link(kind, fields[4], fields[5]);
                    break;
                case "IFCRELCONTAINEDINSPATIALSTRUCTURE": case "IFCRELDEFINESBYPROPERTIES": case "IFCRELDEFINESBYTYPE": case "IFCRELASSOCIATESMATERIAL":
                    Link(kind, fields[5], fields[4]);
                    break;
                case "IFCRELASSIGNSTOGROUP":
                    if (fields.Count > 6) Link(kind, fields[6], fields[4]);
                    break;
            }
        }

        private void Link(string kind, string one, string many)
        {
            // IFC 4 allows several property sets at once here.
            foreach (int id in Ids(one)) links.Add(new KeyValuePair<string, KeyValuePair<int, int[]>>(kind, new KeyValuePair<int, int[]>(id, Ids(many).ToArray())));
        }

        private string Shared(string text)
        {
            if (texts.TryGetValue(text, out string known)) return known;
            texts[text] = text;
            return text;
        }

        // ============================================================ joining up

        private void Join()
        {
            // Being a part of something says more than the storey it stands on, so that is asked first.
            foreach (string[] kinds in new[] { new[] { "IFCRELAGGREGATES", "IFCRELNESTS" }, new[] { "IFCRELCONTAINEDINSPATIALSTRUCTURE" }, new[] { "IFCRELVOIDSELEMENT", "IFCRELFILLSELEMENT" } })
                foreach (var link in links.Where(link => kinds.Contains(link.Key)))
                {
                    if (!things.TryGetValue(link.Value.Key, out I2rElement over)) continue;
                    foreach (I2rElement under in Of(link.Value.Value))
                    {
                        if (under.Above != null || under == over) continue;
                        under.Above = over;
                        if (kinds.Length == 2 && kinds[0] == "IFCRELAGGREGATES") over.HasParts = true;
                    }
                }
            foreach (var link in links)
            {
                int one = link.Value.Key;
                switch (link.Key)
                {
                    case "IFCRELDEFINESBYPROPERTIES":
                        Dictionary<string, string> set = Set(one);
                        if (set != null) foreach (I2rElement thing in Of(link.Value.Value)) thing.Sets.Add(set);
                        break;
                    case "IFCRELASSIGNSTOGROUP":
                        if (things.TryGetValue(one, out I2rElement group))
                            foreach (I2rElement thing in Of(link.Value.Value)) if (thing.System.Length == 0) thing.System = group.Name;
                        break;
                    case "IFCRELASSOCIATESMATERIAL":
                        string material = Shared(string.Join(", ", Material(one, 0).Distinct()));
                        foreach (I2rElement thing in Of(link.Value.Value)) thing.Material = material;
                        break;
                }
            }
            // After the element's own sets, which come first.
            foreach (var link in links.Where(link => link.Key == "IFCRELDEFINESBYTYPE"))
            {
                if (!types.TryGetValue(link.Value.Key, out var type)) continue;
                List<Dictionary<string, string>> shared = type.Value.Select(Set).Where(set => set != null).ToList();
                foreach (I2rElement thing in Of(link.Value.Value))
                {
                    thing.TypeName = type.Key.Name;
                    thing.TypeClass = type.Key.Class;
                    thing.Sets.AddRange(shared);
                }
            }
            foreach (I2rElement thing in things.Values)
            {
                ByGuid[thing.Guid] = thing;
                if (thing.Shape && !I2rRules.IsContainer(thing)) Elements.Add(thing);
            }
            things.Clear();
            values.Clear();
            sets.Clear();
            filled.Clear();
            types.Clear();
            materials.Clear();
            links.Clear();
            texts.Clear();
        }

        private IEnumerable<I2rElement> Of(int[] ids)
        {
            foreach (int id in ids)
                if (things.TryGetValue(id, out I2rElement thing)) yield return thing;
        }

        private Dictionary<string, string> Set(int id)
        {
            if (filled.TryGetValue(id, out var set)) return set;
            if (!sets.TryGetValue(id, out int[] members)) return null;
            set = new Dictionary<string, string>(members.Length, StringComparer.OrdinalIgnoreCase);
            foreach (int member in members)
                if (values.TryGetValue(member, out var pair) && !set.ContainsKey(pair.Key)) set[pair.Key] = pair.Value;
            filled[id] = set;
            return set;
        }

        private IEnumerable<string> Material(int id, int depth)
        {
            if (depth > 5 || !materials.TryGetValue(id, out var material)) return None;
            return material.Key.Length > 0 ? new[] { material.Key } : material.Value.SelectMany(part => Material(part, depth + 1));
        }

        // ============================================================ the text of a record

        /// <summary>What is between the brackets, parted at the commas that are not inside text or inner brackets.</summary>
        private static List<string> Parts(string line, int open)
        {
            var parts = new List<string>();
            int depth = 0, from = open + 1;
            bool quoted = false;
            for (int at = open + 1; at < line.Length; at++)
            {
                char ch = line[at];
                if (ch == '\'') quoted = !quoted; // a doubled quote turns it off and on again
                else if (quoted) continue;
                else if (ch == '(') depth++;
                else if (ch == ')')
                {
                    if (depth-- > 0) continue;
                    parts.Add(line.Substring(from, at - from).Trim());
                    return parts;
                }
                else if (ch == ',' && depth == 0)
                {
                    parts.Add(line.Substring(from, at - from).Trim());
                    from = at + 1;
                }
            }
            parts.Add(line.Substring(from).Trim());
            return parts;
        }

        private static IEnumerable<int> Ids(string part)
        {
            for (int at = part.IndexOf('#'); at >= 0; at = part.IndexOf('#', at))
            {
                int id = 0;
                for (at++; at < part.Length && part[at] >= '0' && part[at] <= '9'; at++) id = id * 10 + part[at] - '0';
                yield return id;
                if (at >= part.Length) yield break;
            }
        }

        /// <summary>A value worth telling things apart by: text, whole numbers, yes and no. Measurements come to nothing.</summary>
        private static string Plain(string part)
        {
            part = part.TrimStart('(', ' ');
            int open = part.IndexOf('(');
            if (open < 0) return "";
            string kind = part.Substring(0, open).ToUpperInvariant();
            if (kind != "IFCLABEL" && kind != "IFCTEXT" && kind != "IFCIDENTIFIER" && kind != "IFCBOOLEAN" && kind != "IFCLOGICAL" && kind != "IFCINTEGER") return "";
            string inner = Parts(part, open)[0];
            return inner == ".T." ? "Yes" : inner == ".F." ? "No" : inner.StartsWith("'", StringComparison.Ordinal) ? Text(inner) : inner.Trim('.');
        }

        /// <summary>'...' with the file's escapes undone, on one line. "" for $ and *.</summary>
        internal static string Text(string part)
        {
            if (part.Length < 2 || part[0] != '\'') return "";
            string text = part.Substring(1, part.Length - 2);
            if (text.IndexOf('\'') >= 0) text = text.Replace("''", "'");
            if (text.IndexOf('\\') >= 0)
            {
                var output = new StringBuilder();
                for (int at = 0; at < text.Length; at++)
                {
                    if (text[at] != '\\') { output.Append(text[at]); continue; }
                    if (Code(text, at, "\\X2\\") || Code(text, at, "\\X4\\"))
                    {
                        int width = text[at + 2] == '2' ? 4 : 8;
                        for (at += 4; at + width <= text.Length && text[at] != '\\'; at += width)
                            if (int.TryParse(text.Substring(at, width), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                                output.Append(width == 4 ? ((char)code).ToString() : code > 0 && code < 0x110000 && (code < 0xD800 || code > 0xDFFF) ? char.ConvertFromUtf32(code) : "");
                        at = Code(text, at, "\\X0\\") ? at + 3 : at - 1;
                    }
                    else if (Code(text, at, "\\X\\") && at + 5 <= text.Length && int.TryParse(text.Substring(at + 3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int one))
                    {
                        output.Append((char)one);
                        at += 4;
                    }
                    else if (Code(text, at, "\\S\\") && at + 3 < text.Length)
                    {
                        output.Append((char)(text[at + 3] + 128));
                        at += 3;
                    }
                    else
                    {
                        output.Append('\\');
                        if (Code(text, at, "\\\\")) at++;
                    }
                }
                text = output.ToString();
            }
            if (text.Any(char.IsControl)) text = new string(text.Select(ch => char.IsControl(ch) ? ' ' : ch).ToArray());
            return text.Trim();
        }

        private static bool Code(string text, int at, string code) { return string.CompareOrdinal(text, at, code, 0, code.Length) == 0; }

        // ============================================================ ways of grouping

        /// <summary>One way to part a model's elements: by a level of its tree or by a property.</summary>
        public sealed class Way
        {
            /// <summary>What a rule looks in: TreeKey, one of the other keys, or a property's name.</summary>
            public string Key = "";
            /// <summary>For the tree, the level counted from the top.</summary>
            public int Level;
            public string Title = "";
            public int Values, Covered;
            /// <summary>The share of the elements that a category can be suggested for, from 0 to 1.</summary>
            public double Suggested;

            /// <summary>Nearly a value for every element, such as a number of its own: no use for matching.</summary>
            public bool Single { get { return Values > 12 && Values * 4 > Covered; } }

            public string Of(I2rElement element)
            {
                if (Key != TreeKey) return element.Value(Key);
                List<string> down = element.Tree().Reverse().ToList();
                return Level < down.Count ? down[Level] : "";
            }
        }

        private const int MostValues = 400;

        /// <summary>The tree's levels, then the properties, each with the most telling first. Ones with a single value, or a new one for nearly every element, are left out.</summary>
        public List<Way> Ways()
        {
            var counts = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
            var levels = new List<Dictionary<string, int>>();
            void Count(Dictionary<string, int> into, string value)
            {
                if (value.Length == 0) return;
                into.TryGetValue(value, out int count);
                into[value] = count + 1;
            }
            void Add(string key, string value)
            {
                if (!counts.TryGetValue(key, out var into)) counts[key] = into = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                Count(into, value);
            }
            foreach (I2rElement element in Elements)
            {
                List<string> down = element.Tree().Reverse().ToList();
                for (int level = 0; level < down.Count; level++)
                {
                    if (level == levels.Count) levels.Add(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
                    Count(levels[level], down[level]);
                }
                foreach (string key in new[] { ClassKey, TypeKey, ObjectTypeKey, MaterialKey, SystemKey }) Add(key, element.Value(key));
                foreach (var pair in element.Properties()) Add(pair.Key, pair.Value);
            }
            Way Make(string key, int level, string title, Dictionary<string, int> found)
            {
                return new Way
                {
                    Key = key, Level = level, Title = title, Values = found.Count, Covered = found.Values.Sum(),
                    Suggested = Elements.Count == 0 ? 0 : found.Where(pair => I2rSuggest.For(pair.Key).Length > 0).Sum(pair => pair.Value) / (double)Elements.Count,
                };
            }
            var names = new Dictionary<string, string> { { ClassKey, "IFC class" }, { TypeKey, "Type name" }, { ObjectTypeKey, "Object type" }, { MaterialKey, "Material" }, { SystemKey, "System" } };
            List<Way> tree = levels.Select((found, level) => Make(TreeKey, level, "Tree level " + (level + 1), found)).Where(way => way.Values > 1 && way.Values <= MostValues).ToList();
            IEnumerable<Way> properties = counts.Where(pair => pair.Value.Count > 1 && pair.Value.Count <= MostValues && pair.Key.IndexOf(" = ", StringComparison.Ordinal) < 0 && pair.Key.Length > 0)
                .Select(pair => Make(pair.Key, 0, names.TryGetValue(pair.Key, out string title) ? title : pair.Key, pair.Value));
            // The IFC class comes after the tree, and is offered even where the whole file has only one.
            return tree.Concat(counts.Where(pair => pair.Key == ClassKey).Select(pair => Make(ClassKey, 0, names[ClassKey], pair.Value)))
                .Concat(properties.Where(way => way.Key != ClassKey).OrderBy(way => way.Single).ThenByDescending(way => way.Suggested).ThenByDescending(way => way.Covered).ThenBy(way => way.Title, StringComparer.OrdinalIgnoreCase)).ToList();
        }

        /// <summary>The way to show first: the one that explains itself best, with the tree given the benefit of the doubt.</summary>
        public static Way Best(List<Way> ways) { return ways.OrderByDescending(way => way.Suggested * (way.Key == TreeKey ? 1.2 : way.Key == ClassKey ? 0.5 : 1) * (way.Single ? 0.1 : 1)).FirstOrDefault(); }
    }

    /// <summary>The Revit category a group's name points to, for offering to the user. Never applied by itself.</summary>
    public static class I2rSuggest
    {
        // One of these settles it.
        private static readonly List<IfcFamilyRules.FamilyRule> Particular = IfcFamilyRules.Parse(
            string.Join(";", I2rMap.Categories.Where(c => c.Key != "Generic Models" && c.Key.Contains(" ")).Select(c => c.Key.TrimEnd('s') + " | " + c.Value)) + ";" +
            "curtain wall, curtain panel, curtain mesh, cladding | OST_CurtainWallPanels;" +
            "floor drain, floor drains, gully, gulley | OST_PlumbingFixtures;" +
            "bolt assembly, lifting socket, lifting anchor, end anchor, anchor bolt, shear stud, base plate, end plate, gusset, cleat | OST_StructConnections;" +
            "stair steel | OST_Stairs;" +
            "cable ladder, cable basket, trunking | OST_CableTray;" +
            "air terminal, diffuser, grille, louvre | OST_DuctTerminal;" +
            "luminaire, light fitting, lighting | OST_LightingFixtures");

        // Two of these pointing different ways ("beams, columns and slabs") settle nothing.
        private static readonly List<IfcFamilyRules.FamilyRule> General = IfcFamilyRules.Parse(
            "wall, partition, blockwork | OST_Walls;" +
            "slab, floor, screed, topping, grating | OST_Floors;" +
            "foundation, footing, pile, piling, pilling, pile cap, raft, ground beam | OST_StructuralFoundation;" +
            "column, pillar, stanchion | OST_StructuralColumns;" +
            "beam, joist, purlin, truss, bracing, lintel, rafter, girder, steelwork | OST_StructuralFraming;" +
            "plate, bolt, cutpart, weld, screw, washer, nut, embedment | OST_StructConnections;" +
            "vessel, tank, storage equipment | OST_MechanicalEquipment;" +
            "rebar, reinforcement | OST_Rebar;" +
            "stair, staircase, stairs, stringer, tread, step | OST_Stairs;" +
            "ramp | OST_Ramps;" +
            "roof, roofing, flashing | OST_Roofs;" +
            "ceiling | OST_Ceilings;" +
            "door | OST_Doors;" +
            "window | OST_Windows;" +
            "railing, handrail, balustrade, guardrail | OST_StairsRailing;" +
            "duct, ductwork | OST_DuctCurves;" +
            "pipe, pipework | OST_PipeCurves;" +
            "conduit | OST_Conduit;" +
            "sprinkler | OST_Sprinklers");

        /// <summary>The category a property names outright, as an export from Revit does: "Floors", "Floors: Slab Edges". "" for any other.</summary>
        public static string Named(string value)
        {
            int colon = value.IndexOf(':');
            if (colon >= 0) value = value.Substring(0, colon).Trim();
            return value.Length == 0 ? "" : Labels.TryGetValue(value, out string category) ? category : "";
        }

        private static readonly Dictionary<string, string> Labels = I2rMap.Categories.Where(c => c.Key != "Generic Models").ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase);

        // Properties that say what a thing is, not where it is or when it is built.
        private static readonly string[] Telling = { "class", "category", "type", "family", "element", "component", "equipment", "object", "function", "uniclass", "omniclass", "composition", "asset" };
        private static readonly string[] Misleading = { "room", "area", "level", "zone", "location", "activity", "phase", "host", "id" };

        /// <summary>What most of its telling properties point to. "" when they say nothing, or disagree evenly.</summary>
        public static string Vote(I2rElement element)
        {
            var votes = new Dictionary<string, int>();
            foreach (var pair in element.Properties())
            {
                if (!IsTelling(pair.Key)) continue;
                string one = For(pair.Value);
                if (one.Length == 0) continue;
                votes.TryGetValue(one, out int count);
                votes[one] = count + 1;
            }
            var order = votes.OrderByDescending(vote => vote.Value).ToList();
            return order.Count == 0 || order.Count > 1 && order[0].Value == order[1].Value ? "" : order[0].Key;
        }

        private static readonly Dictionary<string, bool> Told = new Dictionary<string, bool>(StringComparer.Ordinal);

        private static bool IsTelling(string property)
        {
            lock (Told)
            {
                if (Told.TryGetValue(property, out bool telling)) return telling;
                string[] words = IfcFamilyRules.Normal(property, true).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                telling = words.Any(Telling.Contains) && !words.Skip(1).Any(Misleading.Contains);
                return Told[property] = telling;
            }
        }

        private static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>OST_..., or "" when its name does not say.</summary>
        public static string For(string value)
        {
            lock (Known)
            {
                if (Known.TryGetValue(value, out string known)) return known;
                string[] keys = IfcFamilyRules.Keys(value);
                // Some exports say what the category was in Revit.
                string found = I2rMap.Categories.Where(c => c.Key != "Generic Models" && c.Key.Equals(value, StringComparison.OrdinalIgnoreCase)).Select(c => c.Value).FirstOrDefault() ??
                               Particular.FirstOrDefault(rule => rule.Matches(keys))?.Class ?? "";
                if (found.Length == 0)
                {
                    List<string> all = General.Where(rule => rule.Matches(keys)).Select(rule => rule.Class).Distinct().ToList();
                    if (all.Count == 1) found = all[0];
                }
                if (Known.Count > 50000) Known.Clear();
                return Known[value] = found;
            }
        }
    }
}
