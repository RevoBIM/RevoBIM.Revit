using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RevoBIM.Tools.ExcelForRevit;

namespace RevoBIM.Tools.DataLink
{
    /// <summary>
    /// Data Link's workbook, on Excel for Revit's writer and reader (no Excel needed). One sheet per table, laid
    /// out and coloured as Excel for Revit's round trip: # and Revit ID (grey key), then one column per field: blue an
    /// instance value that can be edited, orange a type value that can be edited (it changes every element of the type),
    /// red read only, grey where the element has no such parameter. Calculated columns carry the value Revit works out.
    /// A row above the headings says what each column is (Instance, Type, read only, Calculated, Info).
    /// A "RevoBIM" sheet holds the legend; a hidden map sheet says which parameter each column is, so renamed headings
    /// still come back. No Revit in this file.
    /// </summary>
    public static class DlExcel
    {
        private static readonly Dictionary<string, string> XL = ExcelBridge.XL;
        private const string NaBg = "E4E4E7", NaFg = "8A8A92";

        /// <summary>Writes the workbook; returns the sheet name used for each table, in order.</summary>
        public static List<string> Write(string path, List<DlTable> tables, string model)
        {
            var wb = new Workbook();
            Styles st = wb.Styles;
            int headKey = st.Cell(XL["head_fg"], XL["head_bg"], 11, true, align: "center", wrap: true);
            int headInst = st.Cell("FFFFFF", XL["inst_head"], 11, true, align: "center", wrap: true);
            int headType = st.Cell("FFFFFF", XL["type_head"], 11, true, align: "center", wrap: true);
            int headRo = st.Cell("FFFFFF", XL["ro_head"], 11, true, align: "center", wrap: true);
            int key = st.Cell(XL["key_fg"], XL["key_bg"], 11, false, align: "center");
            int inst = st.Cell(XL["inst_fg"], XL["inst_bg"], 11, wrap: true, align: "left");
            int type = st.Cell(XL["type_fg"], XL["type_bg"], 11, wrap: true, align: "left");
            int ro = st.Cell(XL["ro_fg"], XL["ro_bg"], 11, italic: true, wrap: true, align: "left");
            int na = st.Cell(NaFg, NaBg, 11, italic: true, align: "left");
            // the row above the headings: what each column is (Instance, Type, read only, calculated, information)
            int tagKey = st.Cell(XL["head_fg"], XL["head_bg"], 9, false, align: "center");
            int tagInst = st.Cell("FFFFFF", XL["inst_head"], 9, false, align: "center");
            int tagType = st.Cell("FFFFFF", XL["type_head"], 9, false, align: "center");
            int tagRo = st.Cell("FFFFFF", XL["ro_head"], 9, false, align: "center");

            var names = new List<string>();
            foreach (DlTable t in tables)
            {
                Sheet sheet = wb.Sheet(SheetName(t));
                names.Add(sheet.Name);
                var tags = new List<SheetCell> { new SheetCell(t.ByType ? "per type" : "per element", tagKey), new SheetCell(t.ByType ? "Type ID" : "Element ID", tagKey) };
                var header = new List<SheetCell> { new SheetCell(DlCore.RowHeader, headKey), new SheetCell(DlCore.KeyHeader, headKey) };
                foreach (DlColumn c in t.Columns)
                {
                    tags.Add(new SheetCell(c.Tag, !c.Editable ? tagRo : c.IsType ? tagType : tagInst));
                    header.Add(new SheetCell(c.Heading, !c.Editable ? headRo : c.IsType ? headType : headInst));
                }
                sheet.AddRow(tags, 15);
                sheet.AddRow(header, 34);
                for (int n = 0; n < t.Rows.Count; n++)
                {
                    DlRow r = t.Rows[n];
                    var cells = new List<SheetCell>
                    {
                        new SheetCell((n + 1).ToString(CultureInfo.InvariantCulture), key, true),
                        new SheetCell(r.Id.ToString(CultureInfo.InvariantCulture), key, true),
                    };
                    for (int i = 0; i < t.Columns.Count; i++)
                    {
                        string v = i < r.Values.Count ? r.Values[i] : "";
                        bool present = i >= r.Present.Count || r.Present[i];
                        bool editable = i < r.Editable.Count && r.Editable[i];
                        int style = !present ? na : !editable ? ro : r.CellOnType(i, t.Columns[i].IsType) ? type : inst;
                        cells.Add(new SheetCell(v, style, false));
                    }
                    sheet.AddRow(cells);
                }
                sheet.Width(0, 5.5);
                sheet.Width(1, 12.0);
                for (int i = 0; i < t.Columns.Count; i++)
                {
                    int col = i;
                    sheet.Width(i + 2, ExcelBridge.Measure(t.Columns[i].Heading,
                        t.Rows.Select(r => col < r.Values.Count ? r.Values[col] : "")));
                }
                sheet.Freeze = (2, 2);
                sheet.Autofilter = (1, 0, Math.Max(1, t.Rows.Count + 1), t.Columns.Count + 1);
            }

            Legend(wb, st, tables, names, model);

            Sheet map = wb.Sheet(DlCore.MapSheet);
            map.Hidden = true;
            map.AddRow(new List<SheetCell> { new SheetCell("Sheet", 0), new SheetCell("Column", 0), new SheetCell("Heading", 0),
                                             new SheetCell("Key", 0), new SheetCell("Source", 0), new SheetCell("Kind", 0), new SheetCell("Editable", 0) });
            for (int ti = 0; ti < tables.Count; ti++)
                for (int i = 0; i < tables[ti].Columns.Count; i++)
                    map.AddRow(new List<SheetCell>
                    {
                        new SheetCell(names[ti], 0), new SheetCell((i + 2).ToString(CultureInfo.InvariantCulture), 0, true),
                        new SheetCell(tables[ti].Columns[i].Heading, 0), new SheetCell(tables[ti].Columns[i].Key, 0),
                        new SheetCell(tables[ti].Source, 0),
                        // "-" rather than an empty cell, so the cells after it keep their place when read back
                        new SheetCell(string.IsNullOrEmpty(tables[ti].Kind) ? "-" : tables[ti].Kind, 0),
                        new SheetCell(tables[ti].Columns[i].Editable ? "1" : "0", 0),
                    });
            wb.Save(path);
            return names;
        }

        /// <summary>The sheet's name: the table's, ending in its " (instance)" / " (type)" suffix even when the name has
        /// to be cut to Excel's 31 characters.</summary>
        private static string SheetName(DlTable t)
        {
            string name = string.IsNullOrEmpty(t.Name) ? "Sheet" : t.Name;
            string suffix = t.Suffix ?? "";
            if (suffix.Length == 0) return name;
            string safe = XlsxIo.SheetNameSafe(name);
            int room = 31 - suffix.Length;
            return (safe.Length > room ? safe.Substring(0, room).TrimEnd() : safe) + suffix;
        }

        private static void Legend(Workbook wb, Styles st, List<DlTable> tables, List<string> names, string model)
        {
            Sheet sheet = wb.Sheet(DlCore.InfoSheet);
            int title = st.Cell(XL["title_fg"], XL["title_bg"], 14, true, border: false);
            int bold = st.Cell("1F1F23", null, 11, true, border: false);
            int val = st.Cell(XL["note_fg"], null, 11, false, border: false, wrap: true);
            sheet.AddRow(new List<SheetCell> { new SheetCell("RevoBIM Data Link " + DlCore.Version, title), new SheetCell(null, title) }, 26);
            sheet.Merges.Add((0, 0, 0, 1));
            sheet.AddRow(new List<SheetCell>());
            sheet.AddRow(new List<SheetCell> { new SheetCell("Model", bold), new SheetCell(model ?? "", val) });
            sheet.AddRow(new List<SheetCell> { new SheetCell("Exported", bold), new SheetCell(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), val) });
            sheet.AddRow(new List<SheetCell>());
            sheet.AddRow(new List<SheetCell> { new SheetCell("Sheets", bold) });
            for (int i = 0; i < tables.Count; i++)
                sheet.AddRow(new List<SheetCell> { new SheetCell(names[i], val),
                    new SheetCell(tables[i].Rows.Count + " rows, " + tables[i].Columns.Count + " columns (" + tables[i].Source +
                                  (tables[i].ByType ? ", one row per type" : tables[i].Source == "project" ? "" : ", one row per element") + ")", val) });
            sheet.AddRow(new List<SheetCell>());
            sheet.AddRow(new List<SheetCell> { new SheetCell("Cell colours", bold) });
            var swatches = new[]
            {
                new[] { "Instance value", XL["inst_bg"], XL["inst_fg"], "Editable. Changes this element only." },
                new[] { "Type value", XL["type_bg"], XL["type_fg"], "Editable. Changes every element of that type: give every row of a type the same value." },
                new[] { "Read only", XL["ro_bg"], XL["ro_fg"], "Read only in Revit (calculated columns hold the value Revit works out). Edits are ignored on import." },
                new[] { "Not on this element", NaBg, NaFg, "The element has no such parameter. Ignored on import." },
                new[] { "Key columns", XL["key_bg"], XL["key_fg"], "# and Revit ID match the rows on the way back. Do not edit or delete them." },
                new[] { "Row above the headings", XL["head_bg"], XL["head_fg"], "Says what each column is: Instance, Type, read only, Calculated or Info. Leave it in place." },
            };
            foreach (var s in swatches)
                sheet.AddRow(new List<SheetCell> { new SheetCell(s[0], st.Cell(s[2], s[1], 11, true, border: true, align: "center")), new SheetCell(s[3], val) });
            sheet.AddRow(new List<SheetCell>());
            sheet.AddRow(new List<SheetCell> { new SheetCell("Edit the blue and orange cells, save, then Import from Excel in Data Link (or Excel for Revit for one schedule). " +
                "A sheet with one row per type holds type parameters only; on a sheet with one row per element the type parameters are kept and marked Type. " +
                "Rows are matched on Revit ID, so sorting and filtering is safe; adding rows or renaming sheets is not.", val), new SheetCell(null, val) }, 62);
            sheet.Merges.Add((sheet.Rows.Count - 1, 0, sheet.Rows.Count - 1, 1));
            if (tables.Any(t => t.Kind.Length > 0))
            {
                sheet.AddRow(new List<SheetCell>());
                sheet.AddRow(new List<SheetCell> { new SheetCell("New elements: on " + string.Join(", ", names.Where((n, i) => tables[i].Kind.Length > 0)) +
                    ", add a row, type NEW in its Revit ID cell and fill in the blue cells (copying an existing row and changing its Revit ID to NEW works too). " +
                    "Import creates a sheet (with the title block named in the Title block column, or the one most sheets use), or an unplaced room or space " +
                    "(in the phase named in a Phase column, or the last phase), then writes the row's values to it.", val), new SheetCell(null, val) }, 62);
                sheet.Merges.Add((sheet.Rows.Count - 1, 0, sheet.Rows.Count - 1, 1));
            }
            sheet.Width(0, 24.0);
            sheet.Width(1, 80.0);
        }

        /// <summary>One sheet read back: its name, the header row, the data rows, and the column keys from the map (column index -> key).</summary>
        public sealed class SheetIn
        {
            public string Name = "";
            public List<string> Header = new List<string>();
            public int KeyCol = -1;
            public List<List<string>> Rows = new List<List<string>>();
            public Dictionary<int, string> Keys = new Dictionary<int, string>();
            /// <summary>The columns that were editable when exported (from the map).</summary>
            public HashSet<int> EditableCols = new HashSet<int>();
            /// <summary>"sheets", "rooms" or "spaces" when a NEW row of this sheet can create one (from the map); else empty.</summary>
            public string Kind = "";
        }

        /// <summary>One column of a sheet as the map recorded it.</summary>
        private sealed class MapCol
        {
            public string Heading = "", Key = "";
            public bool Editable;
        }

        /// <summary>Every data sheet of the workbook that has a Revit ID column.</summary>
        public static List<SheetIn> Read(string path, List<string> notes)
        {
            var output = new List<SheetIn>();
            var parts = XlsxIo.SheetParts(path);
            // sheet -> its columns as exported (heading, key, editable), and the kind of data it holds
            var maps = new Dictionary<string, List<MapCol>>(StringComparer.OrdinalIgnoreCase);
            var kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (parts.Any(p => string.Equals(p.Key, DlCore.MapSheet, StringComparison.OrdinalIgnoreCase)))
            {
                foreach (List<string> r in XlsxIo.ReadSheet(path, DlCore.MapSheet).Skip(1))
                {
                    if (r.Count < 4) continue;
                    List<MapCol> m;
                    if (!maps.TryGetValue(r[0], out m)) maps[r[0]] = m = new List<MapCol>();
                    m.Add(new MapCol { Heading = ExcelBridge.NormHeader(r[2]), Key = r[3], Editable = r.Count > 6 && r[6] == "1" });
                    if (r.Count > 5 && r[5].Length > 0 && r[5] != "-") kinds[r[0]] = r[5];
                }
            }
            else
            {
                notes.Add("No column map in this workbook: columns are matched to parameters by their heading.");
            }
            string keyNorm = ExcelBridge.NormHeader(DlCore.KeyHeader);
            foreach (var part in parts)
            {
                if (string.Equals(part.Key, DlCore.MapSheet, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(part.Key, DlCore.InfoSheet, StringComparison.OrdinalIgnoreCase)) continue;
                List<List<string>> table = XlsxIo.ReadSheet(path, part.Key);
                int headerAt = -1, keyCol = -1;
                for (int i = 0; i < table.Count && i < 10 && headerAt < 0; i++)
                    for (int c = 0; c < table[i].Count; c++)
                        if (ExcelBridge.NormHeader(table[i][c]) == keyNorm)
                        {
                            headerAt = i;
                            keyCol = c;
                            break;
                        }
                if (headerAt < 0)
                {
                    notes.Add("Sheet \"" + part.Key + "\" has no Revit ID column and was skipped.");
                    continue;
                }
                var s = new SheetIn { Name = part.Key, Header = table[headerAt], KeyCol = keyCol, Rows = table.Skip(headerAt + 1).ToList() };
                List<MapCol> map;
                if (maps.TryGetValue(part.Key, out map))
                {
                    // columns are matched on their heading, so one moved in Excel is still found
                    for (int c = 0; c < s.Header.Count; c++)
                    {
                        string norm = ExcelBridge.NormHeader(s.Header[c]);
                        MapCol mc = map.FirstOrDefault(x => x.Heading == norm);
                        if (mc == null) continue;
                        s.Keys[c] = mc.Key;
                        if (mc.Editable) s.EditableCols.Add(c);
                    }
                }
                string kind;
                if (kinds.TryGetValue(part.Key, out kind)) s.Kind = kind;
                output.Add(s);
            }
            return output;
        }

    }
}
