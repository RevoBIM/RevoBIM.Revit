using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using RevoBIM.Helpers;
using RevoBIM.Tools.TableGen;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using DataGrid = System.Windows.Controls.DataGrid;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.TableGen
{
    /// <summary>One row of the worksheet preview (public, with properties, for WPF binding).</summary>
    public sealed class TgPreviewRow
    {
        public string Number { get; set; }
        public string[] Cells { get; set; }
        /// <summary>Position in the preview, for turning a dragged selection back into cells.</summary>
        public int Index { get; set; }
    }

    /// <summary>
    /// Add Table / Edit Link: the workbook, the worksheet, the range (used range, print area, Excel table, named range,
    /// or a custom range typed or dragged in the preview), and the Revit view it is drawn in. Reads the workbook itself;
    /// touches nothing in Revit. Returns the link to create or save. Secondary dialog: no logo easter egg.
    /// </summary>
    internal sealed class TgAddWindow : ThemedWindow
    {
        private const int MaxPreviewRows = 500, MaxPreviewCols = 80, MaxHighlight = 4000;
        private static readonly string[] ViewTypes = { TgLink.Drafting, TgLink.Legend, TgLink.Schedule };

        private sealed class RangeItem
        {
            public string Kind = TgRange.Used;
            public string Name = "";
            public string Label = "";

            public override string ToString()
            {
                return Label;
            }
        }

        private readonly TgLink link;
        private readonly bool editing, hasLegend;
        private readonly string initialPath;

        private readonly TextBox fileTb, rangeTb, nameTb, sizeTb;
        private readonly ComboBox sheetCb, rangeCb, typeCb;
        private readonly DataGrid preview;
        private readonly TextBlock previewInfo, previewEmpty, rangeInfo, hintTxt;
        private readonly CheckBox autoCb;
        private readonly Button okBtn;
        private readonly TypingDelay rangeLater;

        private TgBook book;
        private TgSheet sheet;
        private TgTable table;
        private string loadedPath = "";
        private List<TgPreviewRow> rows = new List<TgPreviewRow>();
        private readonly List<int> prevRows = new List<int>(), prevCols = new List<int>();
        private bool suppress, nameTouched;
        private TgLink result;

        /// <param name="edit">The link to change, or null for a new table.</param>
        /// <param name="path">The workbook to open with: the link's file as found on this PC when editing.</param>
        public TgAddWindow(ThemedWindow owner, TgLink edit, string path, bool hasLegend)
            : base(TgUi.Config, "AddTable.xaml", owner)
        {
            editing = edit != null;
            this.hasLegend = hasLegend;
            initialPath = path ?? "";
            if (editing) link = edit.Copy();
            else
            {
                link = new TgLink { AutoSync = true };
                string type = TgSettings.Get("view_type");
                link.ViewType = type == TgLink.Legend || type == TgLink.Schedule ? type : TgLink.Drafting;
                int size;
                link.SizePct = int.TryParse(TgSettings.Get("size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out size) ? TgCore.ClampSize(size) : 100;
            }

            LoadIcon(Find<Image>("msg_icon"), TgUi.IconResource);
            fileTb = Find<TextBox>("file_tb");
            rangeTb = Find<TextBox>("range_tb");
            nameTb = Find<TextBox>("name_tb");
            sizeTb = Find<TextBox>("size_tb");
            sheetCb = Find<ComboBox>("sheet_cb");
            rangeCb = Find<ComboBox>("range_cb");
            typeCb = Find<ComboBox>("type_cb");
            preview = Find<DataGrid>("preview_grid");
            previewInfo = Find<TextBlock>("preview_info");
            previewEmpty = Find<TextBlock>("preview_empty");
            rangeInfo = Find<TextBlock>("range_info");
            hintTxt = Find<TextBlock>("hint_txt");
            autoCb = Find<CheckBox>("auto_cb");
            okBtn = Find<Button>("ok_btn");

            if (editing)
            {
                SetText("tool_text", "Table Gen - Edit Link");
                SetText("ok_text", "Save and Update");
                Win.Title = "RevoBIM - Table Gen - Edit Link";
            }

            typeCb.Items.Add("Drafting view");
            typeCb.Items.Add("Legend");
            typeCb.Items.Add("Schedule");
            typeCb.SelectedIndex = Math.Max(0, Array.IndexOf(ViewTypes, link.ViewType));
            typeCb.IsEnabled = !editing;
            nameTb.Text = link.ViewName;
            nameTouched = editing;
            sizeTb.Text = link.SizePct.ToString(CultureInfo.InvariantCulture);
            autoCb.IsChecked = link.AutoSync;
            rangeTb.Text = link.RangeKind == TgRange.Custom ? link.RangeRef : "";
            rangeTb.IsEnabled = false;

            rangeLater = new TypingDelay(() => RangeChanged(true), 300);

            Find<Button>("browse_btn").Click += (s, a) => Browse();
            Find<Button>("cancel_btn").Click += (s, a) => Win.Close();
            okBtn.Click += (s, a) => Accept();
            fileTb.LostKeyboardFocus += (s, a) => FileTyped();
            fileTb.KeyDown += (s, a) =>
            {
                if (a.Key != Key.Enter) return;
                FileTyped();
                a.Handled = true;
            };
            sheetCb.SelectionChanged += (s, a) =>
            {
                if (suppress) return;
                LoadSheet(sheetCb.SelectedItem as string);
            };
            rangeCb.SelectionChanged += (s, a) =>
            {
                if (suppress) return;
                RangeChanged(true);
            };
            rangeTb.TextChanged += (s, a) =>
            {
                if (suppress) return;
                rangeLater.Poke();
            };
            typeCb.SelectionChanged += (s, a) => Validate();
            sizeTb.TextChanged += (s, a) =>
            {
                ShowRangeInfo();
                Validate();
            };
            nameTb.TextChanged += (s, a) =>
            {
                if (!suppress) nameTouched = true;
                Validate();
            };
            preview.PreviewMouseLeftButtonUp += (s, a) => RevoChrome.Later(Win, TakeSelection);
            preview.KeyUp += (s, a) => RevoChrome.Later(Win, TakeSelection);

            if (initialPath.Length > 0) LoadBook(initialPath);
            else Validate();
        }

        /// <summary>The link to create or save, or null when the dialog was cancelled.</summary>
        public TgLink Ask()
        {
            Win.ShowDialog();
            return result;
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key != Key.Escape) return;
            Win.Close();
            args.Handled = true;
        }

        // ------------------------------------------------------------------ the workbook

        private void Browse()
        {
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "Choose the Excel workbook",
                    Filter = "Excel workbooks (*.xlsx;*.xlsm)|*.xlsx;*.xlsm|All files (*.*)|*.*",
                    CheckFileExists = true,
                };
                string start = "";
                try
                {
                    if (loadedPath.Length > 0) start = Path.GetDirectoryName(loadedPath) ?? "";
                    if (start.Length == 0 || !Directory.Exists(start)) start = TgSettings.Get("last_folder");
                    if (start.Length > 0 && Directory.Exists(start)) dlg.InitialDirectory = start;
                }
                catch (Exception)
                {
                }
                if (dlg.ShowDialog(Win) != true) return;
                LoadBook(dlg.FileName);
            }
            catch (Exception err)
            {
                Hint("The file dialog could not be opened: " + err.Message, true);
            }
        }

        private void FileTyped()
        {
            string typed = (fileTb.Text ?? "").Trim().Trim('"');
            if (typed.Length == 0 || string.Equals(typed, loadedPath, StringComparison.OrdinalIgnoreCase)) return;
            LoadBook(typed);
        }

        private void LoadBook(string path)
        {
            path = (path ?? "").Trim().Trim('"');
            book = null;
            sheet = null;
            table = null;
            loadedPath = "";
            suppress = true;
            sheetCb.Items.Clear();
            rangeCb.Items.Clear();
            fileTb.Text = path;
            suppress = false;
            string problem = null;
            try
            {
                book = TgBook.Open(path);
            }
            catch (TgException err)
            {
                problem = err.Message;
            }
            catch (Exception err)
            {
                problem = "The workbook could not be read: " + err.Message;
                TgLog.Write("add: open '" + path + "' failed: " + err);
            }
            if (book == null)
            {
                ClearPreview("The workbook could not be read.");
                rangeInfo.Text = "";
                Validate();
                Hint(problem, true);
                return;
            }
            loadedPath = path;
            try
            {
                TgSettings.Set("last_folder", Path.GetDirectoryName(path) ?? "");
            }
            catch (Exception)
            {
            }
            TgLog.Write("add: opened '" + path + "': " + book.Sheets.Count + " sheets, " + book.Ranges.Count + " ranges");

            suppress = true;
            foreach (TgSheetInfo info in book.Sheets)
                if (!info.Hidden || string.Equals(info.Name, link.Sheet, StringComparison.OrdinalIgnoreCase)) sheetCb.Items.Add(info.Name);
            if (sheetCb.Items.Count == 0)
                foreach (TgSheetInfo info in book.Sheets) sheetCb.Items.Add(info.Name);
            string want = sheetCb.Items.Cast<string>().FirstOrDefault(n => string.Equals(n, link.Sheet, StringComparison.OrdinalIgnoreCase));
            sheetCb.SelectedItem = want ?? (sheetCb.Items.Count > 0 ? sheetCb.Items[0] : null);
            suppress = false;
            LoadSheet(sheetCb.SelectedItem as string);
        }

        private void LoadSheet(string name)
        {
            sheet = null;
            table = null;
            suppress = true;
            rangeCb.Items.Clear();
            suppress = false;
            if (book == null || string.IsNullOrEmpty(name))
            {
                ClearPreview("This workbook has no worksheets.");
                Validate();
                return;
            }
            try
            {
                sheet = book.ReadSheet(name);
            }
            catch (Exception err)
            {
                ClearPreview("The worksheet could not be read.");
                rangeInfo.Text = "";
                Validate();
                Hint(err is TgException ? err.Message : "The worksheet could not be read: " + err.Message, true);
                return;
            }

            var items = new List<RangeItem>();
            if (sheet.Used != null) items.Add(new RangeItem { Kind = TgRange.Used, Label = "Used range   (" + sheet.Used.Value + ")" });
            List<TgRange> ranges = book.RangesOn(name);
            foreach (TgRange r in ranges.Where(r => r.Kind == TgRange.Print))
                items.Add(new RangeItem { Kind = TgRange.Print, Label = "Print area   (" + r.Ref + ")" });
            foreach (TgRange r in ranges.Where(r => r.Kind == TgRange.Table))
                items.Add(new RangeItem { Kind = TgRange.Table, Name = r.Title, Label = "Table: " + r.Title + "   (" + r.Ref + ")" });
            foreach (TgRange r in ranges.Where(r => r.Kind == TgRange.Name))
                items.Add(new RangeItem { Kind = TgRange.Name, Name = r.Title, Label = "Name: " + r.Title + "   (" + r.Ref + ")" });
            items.Add(new RangeItem { Kind = TgRange.Custom, Label = "Custom range   (typed, or dragged in the preview)" });

            // the link's own range when this is its worksheet, else the used range
            RangeItem pick = null;
            if (string.Equals(name, link.Sheet, StringComparison.OrdinalIgnoreCase))
                pick = items.FirstOrDefault(i => i.Kind == link.RangeKind &&
                                                 (i.Kind == TgRange.Used || i.Kind == TgRange.Print || i.Kind == TgRange.Custom ||
                                                  string.Equals(i.Name, link.RangeName, StringComparison.OrdinalIgnoreCase)));
            if (pick == null) pick = items[0];

            suppress = true;
            foreach (RangeItem i in items) rangeCb.Items.Add(i);
            rangeCb.SelectedItem = pick;
            if (pick.Kind != TgRange.Custom || !string.Equals(name, link.Sheet, StringComparison.OrdinalIgnoreCase)) rangeTb.Text = "";
            if (!nameTouched)
            {
                string file = "";
                try
                {
                    file = Path.GetFileNameWithoutExtension(loadedPath) ?? "";
                }
                catch (Exception)
                {
                }
                nameTb.Text = file.Length > 0 ? file + " - " + name : name;
            }
            suppress = false;

            BuildPreview();
            RangeChanged(true);
        }

        // ------------------------------------------------------------------ the preview

        private void ClearPreview(string note)
        {
            preview.ItemsSource = null;
            preview.Columns.Clear();
            rows = new List<TgPreviewRow>();
            prevRows.Clear();
            prevCols.Clear();
            previewInfo.Text = "";
            previewEmpty.Text = note;
            previewEmpty.Visibility = Visibility.Visible;
        }

        private void BuildPreview()
        {
            ClearPreview("This worksheet is empty.");
            if (sheet == null || sheet.Used == null) return;
            TgRef used = sheet.Used.Value;
            // from A1 so the cells read as they do in Excel, unless the content starts far from it
            int r0 = used.R1 > 30 ? used.R1 : 0;
            int c0 = used.C1 > 12 ? used.C1 : 0;
            int visibleRows = 0, visibleCols = 0;
            for (int c = c0; c <= used.C2; c++)
            {
                TgColSpec spec = sheet.Col(c);
                if (spec != null && spec.Hidden) continue;
                visibleCols++;
                if (prevCols.Count < MaxPreviewCols) prevCols.Add(c);
            }
            for (int r = r0; r <= used.R2; r++)
            {
                if (sheet.HiddenRows.Contains(r)) continue;
                visibleRows++;
                if (prevRows.Count < MaxPreviewRows) prevRows.Add(r);
            }
            if (prevRows.Count == 0 || prevCols.Count == 0)
            {
                previewEmpty.Text = "Every row or column of this worksheet is hidden.";
                return;
            }

            var numberStyle = Win.TryFindResource("PreviewNumber") as Style;
            var textStyle = Win.TryFindResource("PreviewText") as Style;
            preview.Columns.Add(new DataGridTextColumn
            {
                Header = "", Binding = new Binding("Number"), Width = new DataGridLength(46), CanUserResize = false, ElementStyle = numberStyle,
            });
            var indexOf = new Dictionary<int, int>();
            for (int j = 0; j < prevCols.Count; j++)
            {
                indexOf[prevCols[j]] = j;
                TgColSpec spec = sheet.Col(prevCols[j]);
                double px = spec == null ? sheet.DefaultColPx : spec.Px;
                preview.Columns.Add(new DataGridTextColumn
                {
                    Header = TgRef.ColName(prevCols[j]), Binding = new Binding("Cells[" + j.ToString(CultureInfo.InvariantCulture) + "]"),
                    Width = new DataGridLength(Math.Max(48, Math.Min(260, px))), ElementStyle = textStyle,
                });
            }
            preview.FrozenColumnCount = 1;

            rows = new List<TgPreviewRow>(prevRows.Count);
            for (int i = 0; i < prevRows.Count; i++)
            {
                var cells = new string[prevCols.Count];
                List<TgRawCell> list;
                if (sheet.Rows.TryGetValue(prevRows[i], out list))
                    foreach (TgRawCell c in list)
                    {
                        int j;
                        if (indexOf.TryGetValue(c.Col, out j)) cells[j] = (c.Text ?? "").Replace('\n', ' ').Replace('\r', ' ');
                    }
                rows.Add(new TgPreviewRow { Number = (prevRows[i] + 1).ToString(CultureInfo.InvariantCulture), Cells = cells, Index = i });
            }
            preview.ItemsSource = rows;
            previewEmpty.Visibility = Visibility.Collapsed;
            previewInfo.Text = prevRows.Count < visibleRows || prevCols.Count < visibleCols
                ? "Showing " + prevRows.Count + " of " + visibleRows + " rows, " + prevCols.Count + " of " + visibleCols + " columns - type the range for cells beyond"
                : visibleRows + TgCore.Plural(visibleRows, " row, ", " rows, ") + visibleCols + TgCore.Plural(visibleCols, " column", " columns");
        }

        /// <summary>Shows a range in the preview by selecting its cells (the selection colour is the range colour).</summary>
        private void Highlight(TgRef range)
        {
            if (rows.Count == 0) return;
            bool was = suppress;
            suppress = true;
            try
            {
                preview.SelectedCells.Clear();
                var ri = new List<int>();
                var ci = new List<int>();
                for (int i = 0; i < prevRows.Count; i++)
                    if (prevRows[i] >= range.R1 && prevRows[i] <= range.R2) ri.Add(i);
                for (int j = 0; j < prevCols.Count; j++)
                    if (prevCols[j] >= range.C1 && prevCols[j] <= range.C2) ci.Add(j);
                if (ri.Count == 0 || ci.Count == 0) return;
                if ((long)ri.Count * ci.Count <= MaxHighlight)
                    foreach (int i in ri)
                        foreach (int j in ci)
                            preview.SelectedCells.Add(new DataGridCellInfo(rows[i], preview.Columns[j + 1]));
                TgPreviewRow first = rows[ri[0]];
                DataGridColumn col = preview.Columns[ci[0] + 1];
                RevoChrome.Later(Win, () =>
                {
                    try
                    {
                        preview.ScrollIntoView(first, col);
                    }
                    catch (Exception)
                    {
                    }
                });
            }
            catch (Exception err)
            {
                TgLog.Write("add: highlight failed: " + err.Message);
            }
            finally
            {
                suppress = was;
            }
        }

        /// <summary>Cells dragged in the preview become the custom range. One cell on its own is a click, not a pick.</summary>
        private void TakeSelection()
        {
            if (suppress || sheet == null || rows.Count == 0) return;
            try
            {
                IList<DataGridCellInfo> cells = preview.SelectedCells;
                if (cells == null || cells.Count < 2) return;
                int r1 = int.MaxValue, c1 = int.MaxValue, r2 = -1, c2 = -1;
                foreach (DataGridCellInfo cell in cells)
                {
                    var row = cell.Item as TgPreviewRow;
                    if (row == null || cell.Column == null) continue;
                    int j = cell.Column.DisplayIndex - 1;
                    if (j < 0 || j >= prevCols.Count) continue;
                    r1 = Math.Min(r1, row.Index);
                    r2 = Math.Max(r2, row.Index);
                    c1 = Math.Min(c1, j);
                    c2 = Math.Max(c2, j);
                }
                if (r2 < 0 || c2 < 0 || (r1 == r2 && c1 == c2)) return;
                var picked = new TgRef(prevRows[r1], prevCols[c1], prevRows[r2], prevCols[c2]);
                if (table != null && SelectedKind() == TgRange.Custom && table.Ref.ToString() == picked.ToString()) return;

                suppress = true;
                rangeCb.SelectedItem = rangeCb.Items.Cast<RangeItem>().FirstOrDefault(i => i.Kind == TgRange.Custom);
                rangeTb.Text = picked.ToString();
                suppress = false;
                rangeLater.Stop();
                RangeChanged(false);
            }
            catch (Exception err)
            {
                suppress = false;
                TgLog.Write("add: selection failed: " + err.Message);
            }
        }

        // ------------------------------------------------------------------ the range

        private string SelectedKind()
        {
            var item = rangeCb.SelectedItem as RangeItem;
            return item == null ? "" : item.Kind;
        }

        private void RangeChanged(bool highlight)
        {
            table = null;
            var item = rangeCb.SelectedItem as RangeItem;
            rangeTb.IsEnabled = item != null && item.Kind == TgRange.Custom;
            if (book == null || sheet == null || item == null)
            {
                rangeInfo.Text = "";
                Validate();
                return;
            }
            string problem = null;
            try
            {
                string typed = (rangeTb.Text ?? "").Trim();
                if (item.Kind == TgRange.Custom && typed.Length == 0)
                    problem = "Type the cells, for example B2:F20, or drag across them in the preview.";
                else
                {
                    TgRef range = book.Resolve(sheet.Name, item.Kind, item.Name, typed, sheet);
                    table = TgBook.Extract(sheet, range);
                    if (item.Kind != TgRange.Custom)
                    {
                        bool was = suppress;
                        suppress = true;
                        rangeTb.Text = table.Ref.ToString();
                        suppress = was;
                    }
                    if (highlight) Highlight(table.Ref);
                }
            }
            catch (TgException err)
            {
                problem = err.Message;
            }
            catch (Exception err)
            {
                problem = "The range could not be read: " + err.Message;
            }
            if (problem != null)
            {
                rangeInfo.Text = problem;
                rangeInfo.SetResourceReference(TextBlock.ForegroundProperty, "Orange");
            }
            else ShowRangeInfo();
            Validate();
        }

        private bool Size(out int pct)
        {
            return int.TryParse((sizeTb.Text ?? "").Trim().TrimEnd('%').Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out pct) && pct >= 25 && pct <= 400;
        }

        private void ShowRangeInfo()
        {
            if (table == null) return;
            int pct;
            if (!Size(out pct)) pct = 100;
            string follows;
            switch (SelectedKind())
            {
                case TgRange.Used: follows = "Follows the worksheet as rows and columns are added.";
                    break;
                case TgRange.Print: follows = "Follows the worksheet's print area.";
                    break;
                case TgRange.Table: follows = "Follows the Excel table as it grows.";
                    break;
                case TgRange.Name: follows = "Follows the named range.";
                    break;
                default: follows = "Fixed cells.";
                    break;
            }
            rangeInfo.Text = table.Ref + ":  " + table.Rows + TgCore.Plural(table.Rows, " row", " rows") + " by " + table.Cols +
                             TgCore.Plural(table.Cols, " column", " columns") + ", drawn " +
                             Math.Round(table.WidthMm * pct / 100.0).ToString("0", CultureInfo.InvariantCulture) + " x " +
                             Math.Round(table.HeightMm * pct / 100.0).ToString("0", CultureInfo.InvariantCulture) + " mm at " + pct + "%.  " + follows;
            rangeInfo.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        }

        // ------------------------------------------------------------------ OK

        private void Hint(string text, bool problem)
        {
            hintTxt.Text = text ?? "";
            hintTxt.SetResourceReference(TextBlock.ForegroundProperty, problem ? "Orange" : "Muted");
        }

        private void Validate()
        {
            if (okBtn == null) return;
            string type = ViewTypes[Math.Max(0, typeCb.SelectedIndex)];
            int pct;
            string stop = null;
            if (book == null) stop = "Choose an Excel workbook (.xlsx or .xlsm).";
            else if (table == null) stop = "Pick the range to link.";
            else if ((nameTb.Text ?? "").Trim().Length == 0) stop = "Give the view a name.";
            else if (!Size(out pct)) stop = "Size is a whole number from 25 to 400.";
            else if (!editing && type == TgLink.Legend && !hasLegend)
                stop = "This project has no legend yet, and Revit cannot make the first one through an add-in. Create an empty legend (View > Legends > Legend), then add the table again - or use a drafting view.";
            okBtn.IsEnabled = stop == null;
            if (stop != null)
            {
                Hint(stop, book != null);
                return;
            }
            if (editing) Hint("Saving draws the view again from the workbook. Changes made by hand to the drawn table are replaced.", false);
            else if (type == TgLink.Schedule)
                Hint("Schedule: the cells are written into the title area of a new schedule, with their fonts, colours, borders and merged cells.", false);
            else Hint("The link is stored in the project, so anyone with RevoBIM Tools can update it. The table is drawn with text, lines and filled regions.", false);
        }

        private void Accept()
        {
            var item = rangeCb.SelectedItem as RangeItem;
            int pct;
            if (book == null || sheet == null || table == null || item == null || !Size(out pct)) return;
            // an edit that kept the workbook keeps the path as it was linked (it may be another user's copy of the same library)
            if (!editing || !string.Equals(loadedPath, initialPath, StringComparison.OrdinalIgnoreCase) || link.Path.Length == 0) link.Path = loadedPath;
            link.Sheet = sheet.Name;
            link.RangeKind = item.Kind;
            link.RangeName = item.Name ?? "";
            link.RangeRef = table.Ref.ToString();
            if (item.Kind == TgRange.Custom)
            {
                // as typed, so A:C stays a whole-column range
                TgRef typed;
                if (TgRef.TryParse((rangeTb.Text ?? "").Trim(), out typed)) link.RangeRef = typed.ToString();
            }
            link.ViewType = ViewTypes[Math.Max(0, typeCb.SelectedIndex)];
            link.ViewName = nameTb.Text.Trim();
            link.SizePct = TgCore.ClampSize(pct);
            link.AutoSync = autoCb.IsChecked == true;
            if (!editing)
            {
                TgSettings.Set("view_type", link.ViewType);
                TgSettings.Set("size", link.SizePct.ToString(CultureInfo.InvariantCulture));
            }
            result = link;
            Win.Close();
        }
    }
}
