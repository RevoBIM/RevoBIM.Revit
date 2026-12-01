using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;

namespace RevoBIM.Tools.FamilyViewer
{
    /// <summary>
    /// The Excel round trip (port of fv_excel.py): the list goes out as a real .xlsx (orange cells editable, grey read only, a legend
    /// sheet), and comes back in as staged changes matched on the element id. Nothing is written to the model by the import.
    /// </summary>
    public static class FvExcel
    {
        public const string IdHead = "Element id";
        public const string KindHead = "Row";
        public const string FamilyHead = "Family";
        public const string TypeHead = "Type";
        public const string CategoryHead = "Category";
        public const string CountHead = "Count";
        public static readonly string[] ReadOnly = { IdHead, KindHead, CategoryHead, CountHead };
        private const int SPlain = 0, SHead = 1, SLocked = 2, SEdit = 3, STitle = 4, SNote = 5;

        private static string Esc(string text)
        {
            string output = (text ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
            var cleaned = new StringBuilder();
            foreach (char ch in output)
            {
                if (ch < 32 && ch != '\t' && ch != '\n') continue;
                cleaned.Append(ch);
            }
            return cleaned.ToString();
        }

        private static string ColumnLetter(int index)
        {
            string letters = "";
            while (index > 0)
            {
                int remainder = (index - 1) % 26;
                index = (index - 1) / 26;
                letters = (char)(65 + remainder) + letters;
            }
            return letters;
        }

        private static string CellRef(int column, int row)
        {
            return ColumnLetter(column) + row.ToString(CultureInfo.InvariantCulture);
        }

        private static string TextCell(string reference, string value, int style)
        {
            return "<c r=\"" + reference + "\" s=\"" + style + "\" t=\"inlineStr\"><is><t xml:space=\"preserve\">" + Esc(value) + "</t></is></c>";
        }

        public static string Write(string path, IList<string> headings, IList<IList<string>> rows, string title, IList<string> notes = null)
        {
            var parts = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                { "[Content_Types].xml", ContentTypes() }, { "_rels/.rels", RootRels() }, { "xl/workbook.xml", Workbook() },
                { "xl/_rels/workbook.xml.rels", WorkbookRels() }, { "xl/styles.xml", Styles() }, { "xl/worksheets/sheet1.xml", SheetXml(headings, rows) },
                { "xl/worksheets/sheet2.xml", LegendXml(title, headings, notes ?? new List<string>()) },
            };
            string folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder)) Directory.CreateDirectory(folder);
            var encoding = new UTF8Encoding(false);
            using (var stream = new MemoryStream())
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    foreach (var part in parts)
                    {
                        ZipArchiveEntry entry = archive.CreateEntry(part.Key, CompressionLevel.Optimal);
                        using (Stream handle = entry.Open())
                        {
                            byte[] data = encoding.GetBytes(part.Value);
                            handle.Write(data, 0, data.Length);
                        }
                    }
                }
                File.WriteAllBytes(path, stream.ToArray());
            }
            return path;
        }

        private static string SheetXml(IList<string> headings, IList<IList<string>> rows)
        {
            string last = ColumnLetter(headings.Count);
            var body = new StringBuilder();
            body.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            body.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            body.Append("<sheetViews><sheetView workbookViewId=\"0\" tabSelected=\"1\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" " +
                        "state=\"frozen\"/></sheetView></sheetViews>");
            body.Append("<cols>");
            for (int i = 0; i < headings.Count; i++)
            {
                string head = headings[i];
                int width = 16;
                if (head == FamilyHead) width = 34;
                else if (head == TypeHead) width = 28;
                else if (head == CategoryHead) width = 20;
                else if (head == IdHead || head == KindHead || head == CountHead) width = 11;
                body.Append("<col min=\"" + (i + 1) + "\" max=\"" + (i + 1) + "\" width=\"" + width + "\" customWidth=\"1\"/>");
            }
            body.Append("</cols><sheetData><row r=\"1\" ht=\"20\" customHeight=\"1\">");
            for (int i = 0; i < headings.Count; i++) body.Append(TextCell(CellRef(i + 1, 1), headings[i], SHead));
            body.Append("</row>");
            for (int n = 0; n < rows.Count; n++)
            {
                int excelRow = n + 2;
                body.Append("<row r=\"" + excelRow + "\">");
                for (int i = 0; i < headings.Count; i++)
                {
                    string value = i < rows[n].Count ? rows[n][i] : "";
                    body.Append(TextCell(CellRef(i + 1, excelRow), value, ReadOnly.Contains(headings[i]) ? SLocked : SEdit));
                }
                body.Append("</row>");
            }
            body.Append("</sheetData><autoFilter ref=\"A1:" + last + Math.Max(1, rows.Count + 1) + "\"/></worksheet>");
            return body.ToString();
        }

        private static string LegendXml(string title, IList<string> headings, IList<string> notes)
        {
            var lines = new List<KeyValuePair<string, int>>
            {
                new KeyValuePair<string, int>(title, STitle), new KeyValuePair<string, int>("", SNote),
                new KeyValuePair<string, int>("Orange cells can be edited and read back in. Grey cells are read only.", SNote),
                new KeyValuePair<string, int>("Element id is what the import matches on, so do not change it, sort it away or delete the column.", SNote),
                new KeyValuePair<string, int>("Adding rows does nothing: the import only looks at rows whose id it already knows.", SNote),
                new KeyValuePair<string, int>("Family renames the family. It can be changed on the family row, on its type rows, or all of them - but if the rows give " +
                                              "one family two different new names, the import leaves it alone and says so. System families (walls, pipes, ducts) " +
                                              "cannot be renamed.", SNote),
                new KeyValuePair<string, int>("Nothing is written to the model by the import. It stages the changes, and Apply in Family Viewer is still the only thing " +
                                              "that writes.", SNote),
                new KeyValuePair<string, int>("", SNote), new KeyValuePair<string, int>("Columns in this export:", SNote),
            };
            foreach (string head in headings)
                lines.Add(new KeyValuePair<string, int>("    " + head + (ReadOnly.Contains(head) ? " (read only)" : " (editable)"), SNote));
            foreach (string note in notes)
            {
                lines.Add(new KeyValuePair<string, int>("", SNote));
                lines.Add(new KeyValuePair<string, int>(note, SNote));
            }
            var body = new StringBuilder();
            body.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            body.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            body.Append("<cols><col min=\"1\" max=\"1\" width=\"110\" customWidth=\"1\"/></cols><sheetData>");
            for (int i = 0; i < lines.Count; i++)
                body.Append("<row r=\"" + (i + 1) + "\">" + TextCell("A" + (i + 1), lines[i].Key, lines[i].Value) + "</row>");
            body.Append("</sheetData></worksheet>");
            return body.ToString();
        }

        private static string ContentTypes()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                   "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                   "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                   "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                   "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                   "<Override PartName=\"/xl/worksheets/sheet2.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                   "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                   "</Types>";
        }

        private static string RootRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                   "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" " +
                   "Target=\"xl/workbook.xml\"/></Relationships>";
        }

        private static string Workbook()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>" +
                   "<sheet name=\"Families\" sheetId=\"1\" r:id=\"rId1\"/><sheet name=\"How this works\" sheetId=\"2\" r:id=\"rId2\"/></sheets></workbook>";
        }

        private static string WorkbookRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                   "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                   "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet2.xml\"/>" +
                   "<Relationship Id=\"rId3\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                   "</Relationships>";
        }

        private static string Styles()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                   "<fonts count=\"4\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
                   "<font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font>" +
                   "<font><b/><sz val=\"14\"/><name val=\"Calibri\"/></font>" +
                   "<font><sz val=\"11\"/><color rgb=\"FF595959\"/><name val=\"Calibri\"/></font></fonts>" +
                   "<fills count=\"5\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill>" +
                   "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF44546A\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                   "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFEDEDED\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
                   "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFCE4C8\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
                   "<borders count=\"2\"><border/><border><left style=\"thin\"><color rgb=\"FFBFBFBF\"/></left><right style=\"thin\"><color rgb=\"FFBFBFBF\"/></right>" +
                   "<top style=\"thin\"><color rgb=\"FFBFBFBF\"/></top><bottom style=\"thin\"><color rgb=\"FFBFBFBF\"/></bottom></border></borders>" +
                   "<cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"6\"><xf xfId=\"0\"/>" +
                   "<xf xfId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment vertical=\"center\"/></xf>" +
                   "<xf xfId=\"0\" fillId=\"3\" borderId=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
                   "<xf xfId=\"0\" fillId=\"4\" borderId=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
                   "<xf xfId=\"0\" fontId=\"2\" applyFont=\"1\"/><xf xfId=\"0\" fontId=\"3\" applyFont=\"1\"/></cellXfs></styleSheet>";
        }

        // ---------------- reading it back

        public static void Read(string path, out List<string> headings, out List<List<string>> rows)
        {
            headings = new List<string>();
            rows = new List<List<string>>();
            List<string> shared;
            string text;
            using (var stream = new MemoryStream(File.ReadAllBytes(path)))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                shared = SharedStrings(archive);
                text = EntryText(archive, "xl/worksheets/sheet1.xml");
            }
            if (string.IsNullOrEmpty(text)) throw new InvalidDataException("That file does not look like a Family Viewer export - there is no first worksheet in it.");
            var document = new XmlDocument();
            document.LoadXml(text);
            var table = new SortedDictionary<int, Dictionary<int, string>>();
            int widest = 0;
            foreach (XmlNode rowNode in document.GetElementsByTagName("row"))
            {
                var cells = new Dictionary<int, string>();
                foreach (XmlNode cell in rowNode.ChildNodes)
                {
                    if (cell.Name != "c") continue;
                    int column = ColumnIndex(Attribute(cell, "r"));
                    if (column <= 0) continue;
                    cells[column] = CellText(cell, shared);
                    widest = Math.Max(widest, column);
                }
                int number;
                if (int.TryParse(Attribute(rowNode, "r"), out number) && number != 0) table[number] = cells;
            }
            if (table.Count == 0) return;
            List<int> order = table.Keys.ToList();
            Dictionary<int, string> headCells = table[order[0]];
            for (int c = 1; c <= widest; c++)
            {
                string v;
                headings.Add(headCells.TryGetValue(c, out v) ? v : "");
            }
            while (headings.Count > 0 && headings[headings.Count - 1].Length == 0) headings.RemoveAt(headings.Count - 1);
            foreach (int number in order.Skip(1))
            {
                var row = new List<string>();
                for (int c = 1; c <= headings.Count; c++)
                {
                    string v;
                    row.Add(table[number].TryGetValue(c, out v) ? v : "");
                }
                if (row.Any(v => v.Length > 0)) rows.Add(row);
            }
        }

        private static string EntryText(ZipArchive archive, string name)
        {
            ZipArchiveEntry entry = archive.GetEntry(name);
            if (entry == null) return "";
            using (Stream handle = entry.Open())
            using (var buffer = new MemoryStream())
            {
                handle.CopyTo(buffer);
                return Encoding.UTF8.GetString(buffer.ToArray());
            }
        }

        private static List<string> SharedStrings(ZipArchive archive)
        {
            string text = EntryText(archive, "xl/sharedStrings.xml");
            var found = new List<string>();
            if (string.IsNullOrEmpty(text)) return found;
            var document = new XmlDocument();
            document.LoadXml(text);
            foreach (XmlNode node in document.GetElementsByTagName("si")) found.Add(GatherText(node));
            return found;
        }

        private static string GatherText(XmlNode node)
        {
            var element = node as XmlElement;
            var parts = new List<string>();
            if (element != null)
                foreach (XmlNode child in element.GetElementsByTagName("t")) parts.Add(child.InnerText);
            if (parts.Count == 0) return node.InnerText ?? "";
            return string.Concat(parts);
        }

        private static string Attribute(XmlNode node, string name)
        {
            try
            {
                XmlNode item = node.Attributes.GetNamedItem(name);
                return item == null ? "" : item.Value;
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static int ColumnIndex(string reference)
        {
            string letters = "";
            foreach (char ch in reference ?? "")
            {
                if (char.IsLetter(ch)) letters += char.ToUpperInvariant(ch);
                else break;
            }
            int index = 0;
            foreach (char ch in letters) index = index * 26 + (ch - 64);
            return index;
        }

        private static string CellText(XmlNode cell, List<string> shared)
        {
            string kind = Attribute(cell, "t");
            if (kind == "inlineStr") return GatherText(cell);
            if (kind == "s")
            {
                int i;
                return int.TryParse(cell.InnerText, out i) && i >= 0 && i < shared.Count ? shared[i] : "";
            }
            string value = "";
            foreach (XmlNode child in cell.ChildNodes)
                if (child.Name == "v")
                {
                    value = child.InnerText;
                    break;
                }
            if (kind == "str") return value;
            if (value.EndsWith(".0", StringComparison.Ordinal))
            {
                string trimmed = value.Substring(0, value.Length - 2);
                long n;
                if (long.TryParse(trimmed, out n)) return trimmed;
            }
            return value;
        }

        // ---------------- what an import changes

        public sealed class Change
        {
            public string Key, Value, Head;
            public FvRow Target;
        }

        public sealed class ImportPlan
        {
            public int RowsRead, ChangedRows, Unchanged, Unknown, NoId;
            public readonly List<Change> Changes = new List<Change>();
            public readonly List<string> Refused = new List<string>();
            public readonly HashSet<string> Families = new HashSet<string>();
            public int Failed { get { return Refused.Count + Unknown + NoId; } }
        }

        /// <summary>
        /// Compare a workbook with the list. known: (kind, element id) to the row it was exported from, from the whole read. editKey: the
        /// window's rule for whether a cell can be staged (null when it cannot). The Family column renames the family by vote.
        /// </summary>
        public static ImportPlan PlanImport(IList<string> headings, IList<List<string>> rows, Dictionary<string, FvRow> known, Func<FvRow, string, string> editKey)
        {
            var plan = new ImportPlan();
            var index = new Dictionary<string, int>();
            for (int i = 0; i < headings.Count; i++) index[headings[i]] = i;
            var editable = headings.Where(h => h.Length > 0 && !ReadOnly.Contains(h) && h != FamilyHead).ToList();
            bool hasFamily = index.ContainsKey(FamilyHead);
            var renames = new Dictionary<string, Dictionary<string, List<int>>>();
            var renameKeys = new Dictionary<string, Tuple<long, string>>();
            var families = new Dictionary<string, FvRow>();
            var matched = new List<Tuple<int, bool, string>>();
            for (int number = 0; number < rows.Count; number++)
            {
                List<string> row = rows[number];
                plan.RowsRead++;
                Func<string, string> cell = head =>
                {
                    int position;
                    if (!index.TryGetValue(head, out position) || position >= row.Count) return "";
                    return (row[position] ?? "").Trim();
                };
                string kind = cell(KindHead);
                if (kind.Length == 0) kind = "type";
                double idValue;
                if (!double.TryParse(cell(IdHead), NumberStyles.Float, CultureInfo.InvariantCulture, out idValue))
                {
                    plan.NoId++;
                    continue;
                }
                long elementId = (long)idValue;
                FvRow target;
                if (!known.TryGetValue(kind + "\u0001" + elementId, out target))
                {
                    plan.Unknown++;
                    continue;
                }
                bool changedHere = false;
                foreach (string head in editable)
                {
                    string wanted = cell(head);
                    string columnKey, now;
                    if (head == TypeHead)
                    {
                        if (kind != "type") continue;
                        columnKey = FvModel.KeyName;
                        now = target.TypeName ?? "";
                    }
                    else
                    {
                        columnKey = head;
                        now = target.Cell(head) ?? "";
                    }
                    if (wanted == now) continue;
                    string label = (target.FamilyName + " : " + (target.TypeName ?? "")).Trim(' ', ':');
                    if (columnKey == FvModel.KeyName && wanted.Length == 0)
                    {
                        plan.Refused.Add(label + " - a name cannot be blank");
                        continue;
                    }
                    string key = editKey(target, columnKey);
                    if (key == null)
                    {
                        plan.Refused.Add(label + " - " + head + " cannot be written from here");
                        continue;
                    }
                    plan.Changes.Add(new Change { Key = key, Value = wanted, Target = target, Head = head });
                    plan.Families.Add(target.FamilyName);
                    changedHere = true;
                }
                string voted = null;
                if (hasFamily)
                {
                    string wanted = cell(FamilyHead);
                    string now = target.FamilyName ?? "";
                    if (wanted != now)
                    {
                        long familyId = target.FamilyId;
                        FvRow owner = kind == "family" ? target : null;
                        if (owner == null) known.TryGetValue("family\u0001" + familyId, out owner);
                        if (owner == null) owner = target;
                        string familyKey = familyId + "\u0001" + now;
                        families[familyKey] = owner;
                        if (wanted.Length == 0) plan.Refused.Add(now + " - a family name cannot be blank");
                        else
                        {
                            Dictionary<string, List<int>> votes;
                            if (!renames.TryGetValue(familyKey, out votes))
                            {
                                renames[familyKey] = votes = new Dictionary<string, List<int>>();
                                renameKeys[familyKey] = Tuple.Create(familyId, now);
                            }
                            List<int> list;
                            if (!votes.TryGetValue(wanted, out list)) votes[wanted] = list = new List<int>();
                            list.Add(number);
                            voted = familyKey;
                        }
                    }
                }
                matched.Add(Tuple.Create(number, changedHere, voted));
            }
            var staged = new HashSet<string>();
            foreach (var pair in renames.OrderBy(p => renameKeys[p.Key].Item2, StringComparer.Ordinal))
            {
                long familyId = renameKeys[pair.Key].Item1;
                string oldName = renameKeys[pair.Key].Item2;
                if (pair.Value.Count > 1)
                {
                    plan.Refused.Add(oldName + " - the rows disagree on its new name (" + string.Join(" / ", pair.Value.Keys.OrderBy(k => k, StringComparer.Ordinal)) +
                                     "), so it was left alone");
                    continue;
                }
                string newName = pair.Value.Keys.First();
                FvRow owner = families[pair.Key];
                if (familyId == 0)
                {
                    plan.Refused.Add(oldName + " - a system family cannot be renamed");
                    continue;
                }
                string key = editKey(owner, FvModel.KeyName);
                if (key == null)
                {
                    plan.Refused.Add(oldName + " - the family name cannot be written from here");
                    continue;
                }
                plan.Changes.Add(new Change { Key = key, Value = newName, Target = owner, Head = FamilyHead });
                plan.Families.Add(oldName);
                staged.Add(pair.Key);
            }
            foreach (var m in matched)
            {
                if (m.Item2 || (m.Item3 != null && staged.Contains(m.Item3))) plan.ChangedRows++;
                else plan.Unchanged++;
            }
            return plan;
        }

        public static string Summary(ImportPlan plan, string path = "")
        {
            var lines = new List<string>();
            string where = string.IsNullOrEmpty(path) ? "" : " from " + Path.GetFileName(path);
            lines.Add(plan.RowsRead + " rows read" + where + ".");
            lines.Add("");
            lines.Add("Changed:      " + plan.Changes.Count + " value" + (plan.Changes.Count == 1 ? "" : "s") + " on " + plan.ChangedRows + " row" +
                      (plan.ChangedRows == 1 ? "" : "s") + ", across " + plan.Families.Count + " famil" + (plan.Families.Count == 1 ? "y" : "ies"));
            lines.Add("Unchanged:    " + plan.Unchanged + " row" + (plan.Unchanged == 1 ? "" : "s"));
            lines.Add("Not imported: " + plan.Failed);
            if (plan.Refused.Count > 0) lines.Add("    " + plan.Refused.Count + " value(s) could not be staged");
            if (plan.Unknown > 0) lines.Add("    " + plan.Unknown + " row(s) are not in this model, or not in the families read");
            if (plan.NoId > 0) lines.Add("    " + plan.NoId + " row(s) have no readable element id");
            lines.Add("");
            lines.Add(plan.Changes.Count > 0
                ? "Nothing has been written to the model. The changes are staged in teal and their families highlighted; press Apply to write them, or Discard to drop them."
                : "Nothing in the workbook differs from the model, so nothing was staged.");
            if (plan.Refused.Count > 0)
            {
                lines.Add("");
                lines.Add("Could not be staged:");
                lines.AddRange(plan.Refused.Take(15).Select(l => "  " + l));
                if (plan.Refused.Count > 15) lines.Add("  ...and " + (plan.Refused.Count - 15) + " more");
            }
            return string.Join("\n", lines);
        }
    }
}
