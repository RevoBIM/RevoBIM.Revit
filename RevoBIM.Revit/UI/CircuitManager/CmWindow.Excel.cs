using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.Tools.CircuitManager;
using RevoBIM.Tools.ExcelForRevit;
using RevoBIM.UI.ExcelForRevit;

namespace RevoBIM.UI.CircuitManager
{
    /// <summary>
    /// Circuit Manager's Excel round trip (Push to Excel / Pull from Excel), on Excel for Revit's own workbook writer and
    /// reader (Tools\ExcelForRevit\EfrBridge.cs): the same key column, colours and legend sheet, so a circuit workbook
    /// looks and comes back exactly as a schedule's does. Editable cells are blue, read-only red, the key grey. Pulling
    /// stages each changed editable cell as if it had been typed (same checks); nothing is written until Apply.
    /// </summary>
    internal sealed partial class CmWindow
    {
        private const string SheetName = "Circuits";

        /// <summary>The visible columns in display order: (key, heading).</summary>
        private List<KeyValuePair<string, string>> VisibleColumns()
        {
            var defs = ColumnDefs().ToDictionary(d => d.Key, d => d.Value);
            var output = new List<KeyValuePair<string, string>>();
            foreach (DataGridColumn col in dg.Columns.OrderBy(c => c.DisplayIndex))
            {
                string key, heading;
                if (col.Visibility != Visibility.Visible || !keyOfName.TryGetValue(col.SortMemberPath ?? "", out key)) continue;
                if (defs.TryGetValue(key, out heading)) output.Add(new KeyValuePair<string, string>(key, heading));
            }
            return output;
        }

        private static List<ExportField> ExportFields(List<KeyValuePair<string, string>> columns, Func<string, bool> editable)
        {
            return columns.Select(c => new ExportField(c.Value, "", false, editable(c.Key),
                                                       editable(c.Key) ? "" : "read only")).ToList();
        }

        private ExportRow ExportRowOf(int i, List<KeyValuePair<string, string>> columns)
        {
            var er = new ExportRow { Eid = rows[i].Eid.ToString(CultureInfo.InvariantCulture) };
            foreach (var c in columns)
            {
                er.Values.Add(Display(i, c.Key));
                er.Editable.Add(rows[i].CanEdit(c.Key));
                er.IsType.Add(false);
            }
            return er;
        }

        private void ExportToExcel()
        {
            List<KeyValuePair<string, string>> columns = VisibleColumns();
            var visibleRows = new List<int>();
            foreach (DataRowView item in view) visibleRows.Add(int.Parse((string)item.Row["ridx"], CultureInfo.InvariantCulture));
            if (visibleRows.Count == 0 || columns.Count == 0)
            {
                SetStatus("No circuits shown to push to Excel. Reset filters first.");
                return;
            }
            string model = "";
            try { model = doc.Title; } catch (Exception) { }
            string path = EfrUi.AskSavePath((model.Length > 0 ? model + " - " : "") + "Circuits (editable)");
            if (string.IsNullOrEmpty(path)) return;
            if (!path.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) path += ".xlsx";

            List<ExportField> fields = ExportFields(columns, ColEditable);
            List<ExportRow> data = visibleRows.Select(i => ExportRowOf(i, columns)).ToList();
            int count;
            try
            {
                count = ExcelBridge.ExportRoundTrip(path, SheetName, fields, data, model);
            }
            catch (Exception ex)
            {
                CmSettings.Log("excel push failed: " + ex);
                CmDialogs.Tell(this, "Push to Excel", "The workbook could not be written (is it open in Excel?):\n\n" + ex.Message);
                return;
            }
            EfrUi.RememberFolder(path);
            int editableCells = data.Sum(r => r.Editable.Count(e => e));
            CmSettings.Log("excel push: " + count + " rows, " + columns.Count + " columns (" +
                           string.Join(", ", columns.Select(c => c.Key + (ColEditable(c.Key) ? "*" : ""))) + "), " +
                           editableCells + " editable cells -> " + path);
            SetStatus("Pushed " + count + " circuits to " + System.IO.Path.GetFileName(path) + ".");
            string pick = CmDialogs.Ask(this, "Push to Excel",
                count + " circuit" + (count == 1 ? "" : "s") + " written to\n" + path + "\n\n" +
                "Blue cells can be edited (" + editableCells + " of them); red cells are read only and are ignored on the way back; " +
                "the grey Revit ID column matches the rows, so sorting and filtering in Excel is safe. Save the workbook, then press Pull from Excel.",
                new[] { "Close", null }, new[] { "Show in folder", null }, new[] { "Open in Excel", "GreenBtn" });
            if (pick == "Open in Excel")
            {
                try
                {
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    SetStatus("Could not open the workbook: " + ex.Message);
                }
            }
            else if (pick == "Show in folder")
            {
                EfrUi.RevealInExplorer(path);
            }
        }

        private void ImportFromExcel()
        {
            string path = EfrUi.AskOpenPath();
            if (string.IsNullOrEmpty(path)) return;
            List<List<string>> table;
            try
            {
                table = XlsxIo.ReadSheet(path, 0);
            }
            catch (Exception ex)
            {
                CmSettings.Log("excel pull read failed: " + ex);
                CmDialogs.Tell(this, "Pull from Excel", "That workbook could not be read:\n\n" + ex.Message);
                return;
            }
            EfrUi.RememberFolder(path);

            // every column and every circuit, shown or not: a filter in the window must not hide a row from the match
            List<KeyValuePair<string, string>> columns = ColumnDefs();
            List<ExportField> fields = ExportFields(columns, ColEditable);
            var byId = new Dictionary<string, ExportRow>(StringComparer.Ordinal);
            for (int i = 0; i < rows.Count; i++) byId[rows[i].Eid.ToString(CultureInfo.InvariantCulture)] = ExportRowOf(i, columns);

            ImportResult res = ExcelBridge.ParseImport(table, fields, byId);
            if (!res.Ok)
            {
                CmSettings.Log("excel pull: " + string.Join(" | ", res.Errors));
                CmDialogs.Tell(this, "Pull from Excel", string.Join("\n\n", res.Errors));
                return;
            }

            var changes = new List<Tuple<int, string, string>>();
            var refused = new List<string>();
            foreach (var ch in res.Changes)
            {
                long eid;
                int i;
                if (!long.TryParse(ch.Eid, NumberStyles.Integer, CultureInfo.InvariantCulture, out eid) || !byEid.TryGetValue(eid, out i)) continue;
                string key = columns[ch.FieldIndex].Key;
                string err;
                string value = Validate(i, key, ch.New, out err);
                if (err != null)
                    refused.Add(rows[i].V("panel") + " " + rows[i].V("num") + ", " + columns[ch.FieldIndex].Value + ": " + err + " (\"" + ch.New + "\")");
                else
                    changes.Add(Tuple.Create(i, key, value));
            }
            int n = StageChanges(changes);
            CmSettings.Log("excel pull: " + path + " | rows " + res.RowsSeen + ", unmatched rows " + res.UnmatchedRows.Count +
                           ", columns matched " + res.MatchedCols.Count + ", unmatched columns [" + string.Join(", ", res.UnmatchedCols) +
                           "], changes " + res.Changes.Count + ", staged " + n + ", refused " + refused.Count +
                           ", read-only edits ignored " + res.SkippedReadonly.Count);
            foreach (string r in refused.Take(50)) CmSettings.Log("excel pull refused: " + r);

            var lines = new List<string>
            {
                n + " cell" + (n == 1 ? "" : "s") + " staged - press Apply to write " + (n == 1 ? "it" : "them") + " to the model.",
                res.RowsSeen + " row" + (res.RowsSeen == 1 ? "" : "s") + " read, " + (res.RowsSeen - res.UnmatchedRows.Count) + " matched a circuit; " +
                res.Unchanged + " value" + (res.Unchanged == 1 ? "" : "s") + " unchanged.",
            };
            if (refused.Count > 0)
                lines.Add(refused.Count + " not staged, as typing them would not be:\n  " + string.Join("\n  ", refused.Take(12)) +
                          (refused.Count > 12 ? "\n  ... and " + (refused.Count - 12) + " more (in the debug log)" : ""));
            if (res.SkippedReadonly.Count > 0)
                lines.Add(res.SkippedReadonly.Count + " edit" + (res.SkippedReadonly.Count == 1 ? "" : "s") + " to read-only (red) cells ignored.");
            if (res.UnmatchedRows.Count > 0)
                lines.Add(res.UnmatchedRows.Count + " row" + (res.UnmatchedRows.Count == 1 ? "" : "s") + " matched no circuit in this model: " +
                          string.Join(", ", res.UnmatchedRows.Take(8)) + (res.UnmatchedRows.Count > 8 ? " ..." : ""));
            if (res.UnmatchedCols.Count > 0)
                lines.Add("Columns not in this window (add them as parameter columns to bring them in): " + string.Join(", ", res.UnmatchedCols));
            SetStatus("Pulled from " + System.IO.Path.GetFileName(path) + ": " + n + " cell" + (n == 1 ? "" : "s") + " staged.");
            CmDialogs.Tell(this, "Pull from Excel", string.Join("\n\n", lines));
        }
    }
}
