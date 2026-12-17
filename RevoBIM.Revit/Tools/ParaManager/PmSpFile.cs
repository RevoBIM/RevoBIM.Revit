using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RevoBIM.Tools.ParaManager
{
    /// <summary>
    /// Shared parameter file round trip (port of pm_spfile.py). No WPF and no Revit.
    ///
    /// The file is kept as the lines it came in as. Anything not edited is written back character for character:
    /// comments, unknown lines, unknown columns, order, line endings and encoding. Only edited rows are rebuilt.
    /// </summary>
    public static class PmSpFile
    {
        public const string Yes = "1";
        public const string No = "0";

        public const string Template = "# This is a Revit shared parameter file.\r\n# Do not edit manually.\r\n" +
                                       "*META\tVERSION\tMINVERSION\r\nMETA\t2\t1\r\n*GROUP\tID\tNAME\r\n" +
                                       "*PARAM\tGUID\tNAME\tDATATYPE\tDATACATEGORY\tGROUP\tVISIBLE\tDESCRIPTION" +
                                       "\tUSERMODIFIABLE\tHIDEWHENNOVALUE\r\n";

        public static readonly string[] TemplateCols =
            { "GUID", "NAME", "DATATYPE", "DATACATEGORY", "GROUP", "VISIBLE", "DESCRIPTION", "USERMODIFIABLE", "HIDEWHENNOVALUE" };

        /// <summary>(file token, label). A token not listed still loads and saves as itself.</summary>
        public static readonly string[][] SpTypes =
        {
            new[] { "TEXT", "Text" }, new[] { "MULTILINETEXT", "Multiline Text" }, new[] { "INTEGER", "Integer" },
            new[] { "NUMBER", "Number" }, new[] { "LENGTH", "Length" }, new[] { "AREA", "Area" },
            new[] { "VOLUME", "Volume" }, new[] { "ANGLE", "Angle" }, new[] { "SLOPE", "Slope" },
            new[] { "CURRENCY", "Currency" }, new[] { "MASS_DENSITY", "Mass Density" }, new[] { "URL", "URL" },
            new[] { "MATERIAL", "Material" }, new[] { "IMAGE", "Image" }, new[] { "YESNO", "Yes/No" },
            new[] { "FAMILYTYPE", "Family Type" },
            new[] { "HVAC_AIR_FLOW", "Air Flow" }, new[] { "HVAC_DUCT_SIZE", "Duct Size" },
            new[] { "HVAC_DENSITY", "HVAC Density" }, new[] { "HVAC_ENERGY", "HVAC Energy" },
            new[] { "HVAC_FRICTION", "HVAC Friction" }, new[] { "HVAC_POWER", "HVAC Power" },
            new[] { "HVAC_PRESSURE", "HVAC Pressure" }, new[] { "HVAC_TEMPERATURE", "Temperature" },
            new[] { "HVAC_VELOCITY", "HVAC Velocity" }, new[] { "HVAC_CROSS_SECTION", "Cross Section" },
            new[] { "HVAC_HEAT_GAIN", "Heat Gain" }, new[] { "HVAC_ROUGHNESS", "HVAC Roughness" },
            new[] { "HVAC_FACTOR", "HVAC Factor" }, new[] { "HVAC_SLOPE", "HVAC Slope" },
            new[] { "ELECTRICAL_CURRENT", "Current" }, new[] { "ELECTRICAL_POTENTIAL", "Electrical Potential" },
            new[] { "ELECTRICAL_FREQUENCY", "Frequency" }, new[] { "ELECTRICAL_ILLUMINANCE", "Illuminance" },
            new[] { "ELECTRICAL_LUMINOUS_FLUX", "Luminous Flux" },
            new[] { "ELECTRICAL_LUMINOUS_INTENSITY", "Luminous Intensity" },
            new[] { "ELECTRICAL_EFFICACY", "Efficacy" }, new[] { "ELECTRICAL_WATTAGE", "Wattage" },
            new[] { "ELECTRICAL_POWER", "Electrical Power" },
            new[] { "ELECTRICAL_APPARENT_POWER", "Apparent Power" },
            new[] { "ELECTRICAL_TEMPERATURE", "Electrical Temperature" },
            new[] { "CONDUIT_SIZE", "Conduit Size" }, new[] { "CABLETRAY_SIZE", "Cable Tray Size" },
            new[] { "WIRE_SIZE", "Wire Size" },
            new[] { "PIPING_FLOW", "Piping Flow" }, new[] { "PIPING_PRESSURE", "Piping Pressure" },
            new[] { "PIPING_TEMPERATURE", "Piping Temperature" }, new[] { "PIPING_VELOCITY", "Piping Velocity" },
            new[] { "PIPING_DENSITY", "Piping Density" }, new[] { "PIPING_VISCOSITY", "Piping Viscosity" },
            new[] { "PIPING_FRICTION", "Piping Friction" }, new[] { "PIPING_ROUGHNESS", "Piping Roughness" },
            new[] { "PIPING_SLOPE", "Piping Slope" }, new[] { "PIPING_VOLUME", "Piping Volume" },
            new[] { "PIPE_SIZE", "Pipe Size" },
            new[] { "FORCE", "Force" }, new[] { "MOMENT", "Moment" }, new[] { "LINEAR_FORCE", "Linear Force" },
            new[] { "AREA_FORCE", "Area Force" }, new[] { "STRESS", "Stress" }, new[] { "MASS", "Mass" },
            new[] { "BAR_DIAMETER", "Bar Diameter" }, new[] { "SPEED", "Speed" }, new[] { "TIME", "Time" },
        };

        private static readonly Dictionary<string, string> Labels = SpTypes.ToDictionary(t => t[0], t => t[1]);
        private static readonly Dictionary<string, string> Tokens = SpTypes.ToDictionary(t => t[1], t => t[0]);

        public static string TypeLabel(string token)
        {
            string label;
            return token != null && Labels.TryGetValue(token, out label) ? label : token;
        }

        public static string TypeToken(string label)
        {
            string token;
            return label != null && Tokens.TryGetValue(label, out token) ? token : label;
        }

        public static string NewGuid()
        {
            return Guid.NewGuid().ToString();
        }

        // ---- decode / encode

        public static string Decode(byte[] data, out Encoding encoding, out byte[] bom)
        {
            if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
            {
                encoding = new UnicodeEncoding(false, false);
                bom = new byte[] { 0xFF, 0xFE };
                return encoding.GetString(data, 2, data.Length - 2);
            }
            if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
            {
                encoding = new UnicodeEncoding(true, false);
                bom = new byte[] { 0xFE, 0xFF };
                return encoding.GetString(data, 2, data.Length - 2);
            }
            if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            {
                encoding = new UTF8Encoding(false);
                bom = new byte[] { 0xEF, 0xBB, 0xBF };
                return encoding.GetString(data, 3, data.Length - 3);
            }
            bom = Array.Empty<byte>();
            try
            {
                var strict = new UTF8Encoding(false, true);
                string text = strict.GetString(data);
                encoding = new UTF8Encoding(false);
                return text;
            }
            catch (DecoderFallbackException)
            {
                // pyRevit fell back to cp1252. Latin-1 is used here (it exists on every .NET the add-in runs on) and
                // writes every byte back as it came in.
                encoding = Encoding.GetEncoding("iso-8859-1");
                return encoding.GetString(data);
            }
        }

        public static byte[] Encode(string text, Encoding encoding, byte[] bom)
        {
            byte[] body = encoding.GetBytes(text);
            var output = new byte[bom.Length + body.Length];
            Buffer.BlockCopy(bom, 0, output, 0, bom.Length);
            Buffer.BlockCopy(body, 0, output, bom.Length, body.Length);
            return output;
        }

        public static SpFile ParseText(string text)
        {
            var sp = new SpFile();
            sp.Newline = text.Contains("\r\n") ? "\r\n" : "\n";
            sp.FinalNewline = text.EndsWith("\n", StringComparison.Ordinal) || text.Length == 0;
            var lines = Regex.Split(text, "\r\n|\n").ToList();
            if (lines.Count > 0 && lines[lines.Count - 1] == "") lines.RemoveAt(lines.Count - 1);
            foreach (string line in lines)
            {
                string[] fields = line.Split('\t');
                string head = fields[0];
                if (head == "*PARAM")
                {
                    sp.Cols = fields.Skip(1).ToList();
                    sp.Items.Add(new SpItem("param_head", line, fields));
                }
                else if (head == "*GROUP")
                {
                    sp.Items.Add(new SpItem("group_head", line, fields));
                }
                else if (head == "GROUP" && fields.Length >= 3)
                {
                    var item = new SpItem("group", line, fields);
                    sp.Items.Add(item);
                    sp.Groups.Add(new SpGroup(fields[1], fields[2], item));
                }
                else if (head == "PARAM" && sp.Cols.Count > 0 && fields.Length >= 3)
                {
                    var item = new SpItem("param", line, fields);
                    sp.Items.Add(item);
                    sp.Rows.Add(RowFrom(sp.Cols, item));
                }
                else
                {
                    sp.Items.Add(new SpItem("raw", line, null));
                }
            }
            return sp;
        }

        private static SpRow RowFrom(List<string> cols, SpItem item)
        {
            var data = new Dictionary<string, string>();
            int n = Math.Min(cols.Count, item.Fields.Length - 1);
            for (int i = 0; i < n; i++) data[cols[i]] = item.Fields[i + 1];
            Func<string, string, string> get = (k, d) =>
            {
                string v;
                return data.TryGetValue(k, out v) ? v : d;
            };
            return new SpRow(get("GUID", ""), get("NAME", ""), get("DATATYPE", ""), get("DATACATEGORY", ""), get("GROUP", ""),
                             get("VISIBLE", Yes), get("DESCRIPTION", ""), get("USERMODIFIABLE", Yes), get("HIDEWHENNOVALUE", No), item);
        }

        public static SpFile ParseBytes(byte[] data)
        {
            Encoding encoding;
            byte[] bom;
            string text = Decode(data, out encoding, out bom);
            SpFile sp = ParseText(text);
            sp.Encoding = encoding;
            sp.Bom = bom;
            return sp;
        }

        public static SpFile Blank()
        {
            return ParseText(Template);
        }

        private static string Clean(string value)
        {
            return Regex.Replace(value ?? "", "[\t\r\n]+", " ");
        }

        private static string RowLine(List<string> cols, SpRow row)
        {
            var values = new Dictionary<string, string>
            {
                { "GUID", row.Guid }, { "NAME", row.Name }, { "DATATYPE", row.Dtype }, { "DATACATEGORY", row.Dcat },
                { "GROUP", row.GroupId }, { "VISIBLE", row.Visible }, { "DESCRIPTION", row.Desc },
                { "USERMODIFIABLE", row.User }, { "HIDEWHENNOVALUE", row.Hide },
            };
            List<string> old = row.Item != null ? row.Item.Fields.Skip(1).ToList() : new List<string>();
            var output = new List<string> { "PARAM" };
            for (int index = 0; index < cols.Count; index++)
            {
                string col = cols[index];
                if (values.ContainsKey(col)) output.Add(Clean(values[col]));
                else output.Add(index < old.Count ? old[index] : "");
            }
            output.AddRange(old.Skip(cols.Count));
            return string.Join("\t", output);
        }

        /// <summary>Older files lack the last two columns. They are added only if a row needs them.</summary>
        private static List<string> NeededCols(SpFile sp)
        {
            var cols = new List<string>(sp.Cols);
            if (!cols.Contains("USERMODIFIABLE") && sp.LiveRows().Any(r => r.User != Yes)) cols.Add("USERMODIFIABLE");
            if (!cols.Contains("HIDEWHENNOVALUE") && sp.LiveRows().Any(r => r.Hide != No)) cols.Add("HIDEWHENNOVALUE");
            return cols;
        }

        /// <summary>The whole file as it came in, with the edits applied.</summary>
        public static string Render(SpFile sp)
        {
            List<string> cols = NeededCols(sp);
            bool widened = !cols.SequenceEqual(sp.Cols);
            var liveGroups = new Dictionary<SpItem, SpGroup>();
            foreach (SpGroup g in sp.Groups)
                if (g.Item != null) liveGroups[g.Item] = g;
            var byItem = new Dictionary<SpItem, SpRow>();
            foreach (SpRow r in sp.Rows)
                if (r.Item != null) byItem[r.Item] = r;
            var output = new List<string>();
            int? lastGroup = null, lastParam = null;
            foreach (SpItem item in sp.Items)
            {
                if (item.Kind == "group_head")
                {
                    output.Add(item.Text);
                    lastGroup = output.Count;
                }
                else if (item.Kind == "group")
                {
                    SpGroup group;
                    if (!liveGroups.TryGetValue(item, out group)) continue;
                    if (group.Name == group.Orig) output.Add(item.Text);
                    else
                    {
                        string[] fields = (string[])item.Fields.Clone();
                        fields[2] = Clean(group.Name);
                        output.Add(string.Join("\t", fields));
                    }
                    lastGroup = output.Count;
                }
                else if (item.Kind == "param_head")
                {
                    output.Add(widened ? string.Join("\t", new[] { "*PARAM" }.Concat(cols)) : item.Text);
                    lastParam = output.Count;
                }
                else if (item.Kind == "param")
                {
                    SpRow row = byItem[item];
                    if (!row.Deleted) output.Add(row.State() == "ok" && !widened ? item.Text : RowLine(cols, row));
                    lastParam = output.Count;
                }
                else
                {
                    output.Add(item.Text);
                }
            }
            var newRows = sp.Rows.Where(r => r.Item == null && !r.Deleted).Select(r => RowLine(cols, r)).ToList();
            if (lastParam == null)
            {
                output.Add(string.Join("\t", new[] { "*PARAM" }.Concat(TemplateCols)));
                lastParam = output.Count;
            }
            output.InsertRange(lastParam.Value, newRows);
            var newGroups = sp.Groups.Where(g => g.Item == null).Select(g => "GROUP\t" + g.Gid + "\t" + Clean(g.Name)).ToList();
            if (newGroups.Count > 0)
            {
                if (lastGroup == null)
                {
                    int first = output.FindIndex(line => line.StartsWith("*PARAM", StringComparison.Ordinal));
                    var block = new List<string> { "*GROUP\tID\tNAME" };
                    block.AddRange(newGroups);
                    output.InsertRange(first, block);
                }
                else
                {
                    output.InsertRange(lastGroup.Value, newGroups);
                }
            }
            return string.Join(sp.Newline, output) + (sp.FinalNewline ? sp.Newline : "");
        }

        public static byte[] ToBytes(SpFile sp)
        {
            return Encode(Render(sp), sp.Encoding, sp.Bom);
        }

        private static readonly Regex GuidShape = new Regex("^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$");

        /// <summary>(errors that stop the save, warnings to confirm).</summary>
        public static void Validate(SpFile sp, Func<string, string> nameProblem, out List<string> errors, out List<string> warnings)
        {
            errors = new List<string>();
            warnings = new List<string>();
            List<SpRow> rows = sp.LiveRows();
            var guids = new Dictionary<string, int>();
            var names = new Dictionary<string, int>();
            var ids = new HashSet<string>(sp.Groups.Select(g => g.Gid));
            foreach (SpRow row in rows)
            {
                string g = row.Guid.ToLowerInvariant(), n = row.Name.Trim().ToLowerInvariant();
                int c;
                guids.TryGetValue(g, out c);
                guids[g] = c + 1;
                names.TryGetValue(n, out c);
                names[n] = c + 1;
            }
            foreach (SpRow row in rows)
            {
                if (row.State() == "ok") continue;
                string label = string.IsNullOrEmpty(row.Name) ? "(no name)" : row.Name;
                string bad = nameProblem(row.Name);
                if (!string.IsNullOrEmpty(bad)) errors.Add(label + ": " + bad);
                if (guids[row.Guid.ToLowerInvariant()] > 1) errors.Add(label + ": another parameter has the same GUID");
                if (!GuidShape.IsMatch(row.Guid)) errors.Add(label + ": the GUID is not valid");
                if (!ids.Contains(row.GroupId)) errors.Add(label + ": its group is missing");
                if (row.Dtype == "FAMILYTYPE" && string.IsNullOrEmpty(row.Dcat))
                    errors.Add(label + ": a Family Type needs its category from Revit, create it in Revit's own editor");
                if (names[row.Name.Trim().ToLowerInvariant()] > 1) warnings.Add(label + ": the name is used more than once");
            }
            int moved = rows.Count(r => r.Item != null && r.Guid != r.Orig[0]);
            if (moved > 0)
                warnings.Add(moved + " parameter(s) have a new GUID. Families and projects already using the old GUID will not match them.");
            int gone = sp.Rows.Count(r => r.Deleted && r.Item != null);
            if (gone > 0) warnings.Add(gone + " parameter(s) will be removed from the file.");
        }

        public static int GroupUse(SpFile sp, string gid)
        {
            return sp.LiveRows().Count(r => r.GroupId == gid);
        }

        public static string DuplicateName(SpFile sp, string name)
        {
            var taken = new HashSet<string>(sp.LiveRows().Select(r => r.Name.ToLowerInvariant()));
            string candidate = name + " Copy";
            int number = 2;
            while (taken.Contains(candidate.ToLowerInvariant()))
            {
                candidate = name + " Copy " + number;
                number++;
            }
            return candidate;
        }

        public static SpRow Duplicate(SpFile sp, SpRow row)
        {
            var copy = new SpRow(NewGuid(), DuplicateName(sp, row.Name), row.Dtype, row.Dcat, row.GroupId, row.Visible, row.Desc, row.User, row.Hide);
            copy.Tick = false;
            sp.Rows.Add(copy);
            return copy;
        }

        public static SpRow AddRow(SpFile sp, string name, string groupId)
        {
            var row = new SpRow(NewGuid(), name, "TEXT", "", groupId, Yes, "", Yes, No);
            row.Tick = false;
            sp.Rows.Add(row);
            return row;
        }
    }

    public sealed class SpRow
    {
        public string Guid, Name, Dtype, Dcat, GroupId, Visible, Desc, User, Hide;
        /// <summary>The original line, null for a new row.</summary>
        public SpItem Item;
        public bool Deleted;
        public bool Tick = true;
        public readonly string[] Orig;

        public SpRow(string guid, string name, string dtype, string dcat, string groupId, string visible, string desc, string user, string hide,
                     SpItem item = null)
        {
            Guid = guid;
            Name = name;
            Dtype = dtype;
            Dcat = dcat;
            GroupId = groupId;
            Visible = visible;
            Desc = desc;
            User = user;
            Hide = hide;
            Item = item;
            Orig = Values();
        }

        public string[] Values()
        {
            return new[] { Guid, Name, Dtype, Dcat, GroupId, Visible, Desc, User, Hide };
        }

        public string State()
        {
            if (Deleted) return "del";
            if (Item == null) return "new";
            return Values().SequenceEqual(Orig) ? "ok" : "mod";
        }
    }

    public sealed class SpGroup
    {
        public string Gid, Name;
        public SpItem Item;
        public readonly string Orig;

        public SpGroup(string gid, string name, SpItem item = null)
        {
            Gid = gid;
            Name = name;
            Item = item;
            Orig = name;
        }
    }

    /// <summary>One line. kind: raw, group, param, group_head, param_head.</summary>
    public sealed class SpItem
    {
        public readonly string Kind, Text;
        public readonly string[] Fields;

        public SpItem(string kind, string text, string[] fields)
        {
            Kind = kind;
            Text = text;
            Fields = fields;
        }
    }

    public sealed class SpFile
    {
        public readonly List<SpItem> Items = new List<SpItem>();
        public List<string> Cols = new List<string>();
        public readonly List<SpRow> Rows = new List<SpRow>();
        public readonly List<SpGroup> Groups = new List<SpGroup>();
        public Encoding Encoding = new UnicodeEncoding(false, false);
        public byte[] Bom = { 0xFF, 0xFE };
        public string Newline = "\r\n";
        public bool FinalNewline = true;
        public string Path = "";

        public string GroupName(string gid)
        {
            foreach (SpGroup g in Groups)
                if (g.Gid == gid) return g.Name;
            return gid;
        }

        public string GroupId(string name)
        {
            foreach (SpGroup g in Groups)
                if (g.Name == name) return g.Gid;
            return null;
        }

        public SpGroup AddGroup(string name)
        {
            int highest = 0;
            foreach (SpGroup g in Groups)
            {
                int n;
                if (int.TryParse(g.Gid, out n)) highest = Math.Max(highest, n);
            }
            var group = new SpGroup((highest + 1).ToString(), name);
            Groups.Add(group);
            return group;
        }

        public List<SpRow> LiveRows()
        {
            return Rows.Where(r => !r.Deleted).ToList();
        }

        public bool IsDirty()
        {
            if (Rows.Any(r => r.State() != "ok")) return true;
            return Groups.Any(g => g.Item == null || g.Name != g.Orig) || Groups.Count != Items.Count(i => i.Kind == "group");
        }
    }
}
