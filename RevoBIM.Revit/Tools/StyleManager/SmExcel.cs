using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RevoBIM.Tools.ExcelForRevit;

using static RevoBIM.Tools.StyleManager.SmCore;

namespace RevoBIM.Tools.StyleManager
{
    /// <summary>One table column of a panel: what the grid shows and how Excel writes it.</summary>
    public sealed class SmCol
    {
        public string Header;
        public string Name;
        public double Width = 100;
        public bool Edit;
        public double XlWidth;
        public bool Wrap;
        /// <summary>"int" for a numeric column, otherwise text.</summary>
        public string Type;
        public bool Choices;

        public SmCol(string header, string name, double width)
        {
            Header = header;
            Name = name;
            Width = width;
        }

        public bool IsInt { get { return Type == "int"; } }
    }

    /// <summary>
    /// The Excel round trip, driven by a panel's column spec: orange editable columns, grey read-only ones, frozen
    /// header, filterable range and an info sheet. Written as a plain .xlsx file (the shared Excel for Revit writer),
    /// so Excel does not have to be installed or started; the pyRevit tool drove Excel through COM.
    /// </summary>
    public static class SmExcel
    {
        const string HdrEdit = "F07C10";
        const string HdrLock = "7F7F7F";
        const string BodyEdit = "FBE0C6";
        const string BodyLock = "E3E3E3";
        public const string InfoSheet = "RevoBIM";

        public static void Export(IList<SmCol> columns, IList<Dictionary<string, string>> rows, string path, string projectName,
                                  string sheetName, IList<Tuple<string, string>> notes)
        {
            var wb = new Workbook();
            var st = wb.Styles;
            Sheet ws = wb.Sheet(sheetName);
            int hdrEdit = st.Xf(st.Font("FFFFFF", 11, true), st.Fill(HdrEdit), st.Border(true), false, null, "top");
            int hdrLock = st.Xf(st.Font("FFFFFF", 11, true), st.Fill(HdrLock), st.Border(true), false, null, "top");

            var header = new List<SheetCell>();
            foreach (SmCol c in columns) header.Add(new SheetCell(c.Header, c.Edit ? hdrEdit : hdrLock));
            ws.AddRow(header, 22);

            var bodyStyles = columns.Select(c => st.Xf(st.Font("1E1E1E"), st.Fill(c.Edit ? BodyEdit : BodyLock), st.Border(true),
                                                       c.Wrap && c.XlWidth > 0, null, "top")).ToList();
            foreach (var values in rows)
            {
                var cells = new List<SheetCell>();
                for (int c = 0; c < columns.Count; c++)
                {
                    string v;
                    values.TryGetValue(columns[c].Name, out v);
                    cells.Add(new SheetCell(v ?? "", bodyStyles[c], columns[c].IsInt));
                }
                ws.AddRow(cells);
            }
            for (int c = 0; c < columns.Count; c++)
            {
                double width = columns[c].XlWidth;
                if (width <= 0)
                {
                    // AutoFit: the longest text in the column, within Excel's limits
                    int longest = columns[c].Header.Length;
                    foreach (var values in rows)
                    {
                        string v;
                        if (values.TryGetValue(columns[c].Name, out v) && v != null) longest = Math.Max(longest, v.Length);
                    }
                    width = Math.Min(80, Math.Max(8, longest * 1.1 + 2));
                }
                ws.Width(c, width);
            }
            ws.Freeze = (1, 0);
            ws.Autofilter = (0, 0, rows.Count, columns.Count - 1);

            Sheet info = wb.Sheet(InfoSheet);
            info.Selected = false;
            var meta = new List<Tuple<string, string>>
            {
                Tuple.Create(Brand + " - " + ToolName, ""),
                Tuple.Create("Version", ToolVersion),
                Tuple.Create("Tab", sheetName),
                Tuple.Create("Exported", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv)),
                Tuple.Create("Project", projectName ?? ""),
                Tuple.Create("Rows exported", rows.Count.ToString(Inv)),
                Tuple.Create("", ""),
                Tuple.Create("How to use", "Edit the ORANGE cells only, save, then use Import from Excel. Edits are staged in the window - " +
                                           "nothing reaches the model until you press APPLY CHANGES."),
                Tuple.Create("Grey columns", "Read only - changes are ignored on import."),
            };
            meta.AddRange(notes ?? new List<Tuple<string, string>>());
            int title = st.Xf(st.Font("3D9BE9", 14, true), 0, 0);
            int plain = st.Xf(st.Font("000000"), 0, 0, false, null, "top");
            int wrap = st.Xf(st.Font("000000"), 0, 0, true, null, "top");
            int bold = st.Xf(st.Font("000000", 11, true), 0, 0);
            for (int i = 0; i < meta.Count; i++)
                info.AddRow(new List<SheetCell> { new SheetCell(meta[i].Item1, i == 0 ? title : plain), new SheetCell(meta[i].Item2, wrap) });
            info.AddRow(new List<SheetCell>());
            info.AddRow(new List<SheetCell> { new SheetCell("Legend", bold) });
            info.AddRow(new List<SheetCell> { new SheetCell("Editable", plain), new SheetCell("", st.Xf(0, st.Fill(BodyEdit), 0)) });
            info.AddRow(new List<SheetCell> { new SheetCell("Read only", plain), new SheetCell("", st.Xf(0, st.Fill(BodyLock), 0)) });
            info.Width(0, 20);
            info.Width(1, 95);

            if (File.Exists(path))
            {
                try { File.Delete(path); } catch (Exception) { }
            }
            wb.Save(path);
        }

        /// <summary>Read a sheet back into records keyed by lower-case header, each with "_excel_row". Returns the sheet read.</summary>
        public static List<Dictionary<string, string>> Import(string path, string sheetName, out string sheetRead)
        {
            var sheets = XlsxIo.SheetParts(path);
            string wanted = S(sheetName).Trim().ToLowerInvariant();
            string chosen = null;
            foreach (var one in sheets)
            {
                string name = S(one.Key).Trim().ToLowerInvariant();
                if (name == "revobim" || name == "revobim py") continue;
                if (wanted.Length == 0 || name == wanted)
                {
                    chosen = one.Key;
                    break;
                }
            }
            List<List<string>> table;
            if (chosen != null)
            {
                table = XlsxIo.ReadSheet(path, chosen);
            }
            else
            {
                table = XlsxIo.ReadSheet(path, 0);
                chosen = sheets.Count > 0 ? sheets[0].Key : "";
            }
            sheetRead = chosen;

            var records = new List<Dictionary<string, string>>();
            if (table.Count == 0) return records;
            var headers = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int c = 0; c < table[0].Count; c++)
            {
                string h = S(table[0][c]).Trim().ToLowerInvariant();
                if (h.Length > 0) headers[h] = c;
            }
            for (int r = 1; r < table.Count; r++)
            {
                var rec = new Dictionary<string, string>(StringComparer.Ordinal);
                bool empty = true;
                foreach (var kv in headers)
                {
                    string text = kv.Value < table[r].Count ? S(table[r][kv.Value]).Trim() : "";
                    if (text.Length > 0) empty = false;
                    rec[kv.Key] = text;
                }
                if (empty) continue;
                rec["_excel_row"] = (r + 1).ToString(Inv);
                records.Add(rec);
            }
            return records;
        }
    }
}
