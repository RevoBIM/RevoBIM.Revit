using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RevoBIM.Helpers;
using RevoBIM.Tools.ViewTemplateManager;

using Clipboard = System.Windows.Clipboard;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.ViewTemplateManager
{
    /// <summary>The window's events: keyboard, modes, editing, copy and paste, include, view range, columns, settings, Apply and Delete.</summary>
    public sealed partial class VtmWindow
    {
        // ---------------------------------------------------------------- clipboard

        /// <summary>The clipboard is shared with every other program and sometimes held open by one: try a few times.</summary>
        private static bool SetClipboard(string text)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    Clipboard.SetText(text);
                    return true;
                }
                catch (Exception)
                {
                    Thread.Sleep(40);
                }
            }
            return false;
        }

        private static string GetClipboard()
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    if (!Clipboard.ContainsText()) return null;
                    return Clipboard.GetText();
                }
                catch (Exception)
                {
                    Thread.Sleep(40);
                }
            }
            return null;
        }

        // ---------------------------------------------------------------- close

        private void OnClose()
        {
            CloseEditor(false);
            int pending = PendingCount();
            if (pending > 0)
            {
                bool leave = Report("Close without applying", pending + " edit(s) have not been applied.",
                                    "Closing now leaves the model exactly as it is.", "Close anyway", "Go back");
                if (!leave) return;
            }
            Win.Close();
        }

        private void OnClosed()
        {
            if (Closed) return;
            Closed = true;
            try
            {
                SaveSettings();
            }
            finally
            {
                runner.Shut();
                keywordTimer.Stop();
                grid.ItemsSource = null;
                rowsShown = new List<TemplateRow>();
                if (ReferenceEquals(Current, this)) Current = null;
                VtmSettings.Log("window: closed");
            }
        }

        private List<Popup> PopupsOpen()
        {
            var outList = new List<Popup>();
            foreach (Popup popup in new[] { filterPopup, columnsPopup, cellMenu })
                if (popup != null && popup.IsOpen) outList.Add(popup);
            return outList;
        }

        // ---------------------------------------------------------------- keyboard

        /// <summary>The keyboard belongs to whatever has focus: in a text box, Ctrl+C and Ctrl+V are the box's.</summary>
        private void OnKey(KeyEventArgs args)
        {
            Key key = args.Key == Key.System ? args.SystemKey : args.Key;
            bool ctrl = RevoChrome.CtrlDown(), shift = RevoChrome.ShiftDown();

            // while parked Escape / Enter / F11 open the window again; nothing else acts on the hidden table
            if (ctrl && shift && key == Key.H && !Drawer.Parked && !Drawer.Sliding) BeforeShrink();
            if (Drawer.OnKey(key, ctrl, shift))
            {
                args.Handled = true;
                return;
            }

            object focus = Keyboard.FocusedElement;
            bool inText = focus is TextBox || editing != null;

            if (key == Key.Escape)
            {
                args.Handled = true;
                List<Popup> popups = PopupsOpen();
                if (popups.Count > 0)
                {
                    foreach (Popup popup in popups) popup.IsOpen = false;
                    return;
                }
                if (editing != null)
                {
                    CloseEditor(false);
                    return;
                }
                if (CopyMarks.Count > 0)
                {
                    ClearCopyMarks();
                    return;
                }
                var focusBox = focus as TextBox;
                if (focusBox != null && !string.IsNullOrEmpty(focusBox.Text))
                {
                    focusBox.Text = "";
                    return;
                }
                if (chrome.Full)
                {
                    chrome.Leave();
                    return;
                }
                OnClose();
                return;
            }

            if (key == Key.F11)
            {
                chrome.Toggle();
                args.Handled = true;
                return;
            }

            if (key == Key.F5)
            {
                if (refreshButton.IsEnabled) OnRefresh();
                args.Handled = true;
                return;
            }

            // a single-line heading box does nothing with these keys, so they would move the grid's selection
            var headerBox = focus as TextBox;
            if (headerBox != null && VtmUi.FindAncestor<DataGridColumnHeader>(headerBox) != null)
            {
                if (key == Key.Enter || key == Key.Return)
                {
                    keywordTimer.Stop();
                    ApplyFilter();
                    args.Handled = true;
                    return;
                }
                if (key == Key.Up || key == Key.Down || key == Key.PageUp || key == Key.PageDown)
                {
                    args.Handled = true;
                    return;
                }
            }

            if (inText) return;
            // the body is greyed while Revit works; the keyboard must not stage edits behind it
            if (runner.Busy) return;

            if (key == Key.F2)
            {
                EditCurrent();
                args.Handled = true;
            }
            else if (ctrl && key == Key.C)
            {
                CopySelection();
                args.Handled = true;
            }
            else if (ctrl && key == Key.V)
            {
                PasteSelection();
                args.Handled = true;
            }
        }

        // ---------------------------------------------------------------- tool bar

        private void OnFilterChanged()
        {
            if (suspend || Model == null) return;
            CloseEditor(true);
            ApplyFilter();
        }

        /// <summary>Every filter off: column filters in both modes, the search box, the view type and Unused only. The sort stays.</summary>
        private void OnResetFilters()
        {
            CloseEditor(true);
            filters = NewModeStore<HashSet<string>>();
            Keywords = NewModeStore<string>();
            keywordTimer.Stop();
            suspend = true;
            try
            {
                foreach (TextBox box in HeaderBoxes()) box.Text = "";
                search.Text = "";
                typeCombo.SelectedIndex = 0;
                unusedToggle.IsChecked = false;
            }
            finally
            {
                suspend = false;
            }
            ApplyFilter();
        }

        /// <summary>The two toggles behave as a pair; one of them is always down.</summary>
        private void OnModeGuard(ToggleButton sender)
        {
            if (valuesToggle.IsChecked != true && controlledToggle.IsChecked != true)
            {
                suspend = true;
                try
                {
                    sender.IsChecked = true;
                }
                finally
                {
                    suspend = false;
                }
            }
        }

        private void OnModeToggle(ToggleButton on, ToggleButton other, string mode)
        {
            if (suspend) return;
            suspend = true;
            try
            {
                other.IsChecked = false;
            }
            finally
            {
                suspend = false;
            }
            SetMode(mode);
        }

        private void SetMode(string mode)
        {
            CloseEditor(true);
            CopyMarks = new HashSet<string>();
            Mode = mode;
            BuildColumns();
            BuildColumnList();
            ApplyFilter();
        }

        private void OnRefresh()
        {
            int pending = PendingCount();
            if (pending > 0)
            {
                bool go = Report("Re-read the model", pending + " edit(s) have not been applied.", "Re-reading throws them away.", "Re-read", "Go back");
                if (!go) return;
            }
            RequestRead("Read again from the model.");
        }

        private bool IsInEditor(DependencyObject source)
        {
            DependencyObject node = source;
            while (node != null)
            {
                if (ReferenceEquals(node, editor)) return true;
                try
                {
                    node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
                }
                catch (Exception)
                {
                    return false;
                }
            }
            return false;
        }

        // ---------------------------------------------------------- row highlight

        private void OnSelectionChanged()
        {
            List<TemplateRow> rows = SelectedRows();
            deleteSelected.IsEnabled = rows.Count > 0;
            highlight = new HashSet<long>(rows.Select(r => r.IdValue));
            PaintRows();
            UpdateIncludeButtons();
        }

        /// <summary>(row, include key) for every selected cell a template can include or exclude, once each.</summary>
        private List<KeyValuePair<TemplateRow, string>> IncludeTargets()
        {
            List<string> keys = ShownKeys();
            var outList = new List<KeyValuePair<TemplateRow, string>>();
            var seen = new HashSet<string>();
            foreach (Pos p in SelectedPositions().OrderBy(p => p.Row).ThenBy(p => p.Col))
            {
                if (p.Row >= rowsShown.Count || p.Col >= keys.Count) continue;
                TemplateRow row = rowsShown[p.Row];
                string flag = VtmCore.IncludeKey(Model, keys[p.Col]);
                if (VtmCore.IncludeState(row, flag) == null) continue;
                if (seen.Add(MarkKey(row.IdValue, flag))) outList.Add(new KeyValuePair<TemplateRow, string>(row, flag));
            }
            return outList;
        }

        private void UpdateIncludeButtons()
        {
            if (Model == null) return;
            List<KeyValuePair<TemplateRow, string>> targets = IncludeTargets();
            bool writable = !gone;
            foreach (Button control in new[] { includeButton, excludeButton, menuInclude, menuExclude })
                control.IsEnabled = writable && targets.Count > 0;
            if (targets.Count > 0)
            {
                int included = targets.Count(t => VtmCore.IncludeState(t.Key, t.Value) == true);
                includeHint.Text = targets.Count + " setting(s) selected - " + included + " included, " + (targets.Count - included) + " not";
            }
            else includeHint.Text = "Select cells to include or exclude them";
            menuViewRange.IsEnabled = writable && ViewRangeRows(null).Count > 0;
        }

        // ------------------------------------------------------ include / exclude

        private void StageIncludes(bool include)
        {
            List<KeyValuePair<TemplateRow, string>> targets = IncludeTargets();
            if (targets.Count == 0)
            {
                status.Text = "Select the settings to include or exclude first.";
                return;
            }
            int staged = 0, same = 0;
            foreach (KeyValuePair<TemplateRow, string> target in targets)
            {
                string reason;
                string result = VtmCore.StageInclude(target.Key, target.Value, include, out reason);
                if (result == VtmCore.Staged) staged++;
                else if (result == VtmCore.Same) same++;
            }
            VtmSettings.Log("include: " + (include ? "include" : "exclude") + " on " + targets.Count + " setting(s), " + staged + " staged, " + same + " already so");
            RefreshRealised();
            UpdateStatus();
            UpdateIncludeButtons();
            string message = (include ? "Included " : "Excluded ") + staged + " setting(s) - staged for Apply";
            if (same > 0) message += "; " + same + " already " + (include ? "included" : "excluded");
            status.Text = message + ".";
        }

        private void OnInclude(bool include)
        {
            cellMenu.IsOpen = false;
            CloseEditor(true);
            StageIncludes(include);
        }

        private void OnIncludeColours()
        {
            ShowInclude = includeToggle.IsChecked == true;
            RefreshRealised();
            SaveSettings();
        }

        // ------------------------------------------------------------ view range

        /// <summary>The plan templates a view range edit applies to: every selected plan row, or just the clicked one when it is not selected.</summary>
        private List<TemplateRow> ViewRangeRows(TemplateRow clicked)
        {
            List<TemplateRow> selected = SelectedRows().Where(r => r.ViewRange != null).ToList();
            if (clicked != null && !selected.Contains(clicked))
                return clicked.ViewRange != null ? new List<TemplateRow> { clicked } : new List<TemplateRow>();
            return selected;
        }

        private void OpenViewRange(TemplateRow clicked = null, List<TemplateRow> rows = null)
        {
            CloseEditor(true);
            if (rows == null) rows = ViewRangeRows(clicked);
            if (rows.Count == 0)
            {
                status.Text = "Select a plan template - only plans have a view range.";
                return;
            }
            if (Drawer.Parked) Drawer.Expand(true);
            ViewRangeData changes = new VtmViewRangeWindow(Win, Drawer, rows, Model).Show();
            if (changes == null || changes.Count == 0) return;
            int staged = 0, same = 0;
            var reasons = new Dictionary<string, int>();
            foreach (TemplateRow row in rows)
            {
                string reason;
                string result = VtmCore.StageViewRange(row, changes, Model.LevelLabels, Model.LevelSpecial, out reason);
                if (result == VtmCore.Staged) staged++;
                else if (result == VtmCore.Same) same++;
                else
                {
                    int n;
                    reasons.TryGetValue(reason, out n);
                    reasons[reason] = n + 1;
                }
            }
            VtmSettings.Log("view range: " + string.Join(", ", changes.Keys) + " on " + rows.Count + " template(s): " + staged + " staged, " + same +
                            " same, " + reasons.Values.Sum() + " skipped");
            RefreshRealised();
            UpdateStatus();
            string message = "View range staged on " + staged + " template(s)";
            if (same > 0) message += ", " + same + " already so";
            int skipped = reasons.Values.Sum();
            if (skipped > 0)
            {
                message += ", " + skipped + " skipped - hover here for why";
                status.ToolTip = string.Join("\n", reasons.Select(e => e.Value + " x  " + e.Key));
            }
            status.Text = message + ".";
        }

        private void OnMenuViewRange()
        {
            cellMenu.IsOpen = false;
            TemplateRow row = menuCell != null ? menuCell.DataContext as TemplateRow : null;
            OpenViewRange(row);
        }

        /// <summary>Light every row holding a selected cell. Off-screen rows are tagged by LoadingRow when they scroll in.</summary>
        private void PaintRows()
        {
            ItemContainerGenerator generator = grid.ItemContainerGenerator;
            foreach (TemplateRow item in rowsShown)
            {
                DataGridRow container = null;
                try
                {
                    container = generator.ContainerFromItem(item) as DataGridRow;
                }
                catch (Exception)
                {
                }
                if (container != null) TagRow(container, item);
            }
        }

        /// <summary>Recycling hands an old container to a new row - the tag follows the row, not the container.</summary>
        private void TagRow(DataGridRow container, object item)
        {
            try
            {
                var row = item as TemplateRow;
                string wanted = row != null && highlight.Contains(row.IdValue) ? "hl" : null;
                if (!Equals(container.Tag, wanted)) container.Tag = wanted;
            }
            catch (Exception)
            {
            }
        }

        // ---------------------------------------------------------- column order

        private double HorizontalOffset()
        {
            var viewer = VtmUi.FindDescendant<ScrollViewer>(grid);
            try
            {
                return viewer != null ? viewer.HorizontalOffset : 0.0;
            }
            catch (Exception)
            {
                return 0.0;
            }
        }

        /// <summary>
        /// A frozen column can only be dropped among the frozen ones, so the freeze is lifted while a heading is dragged -
        /// when scrolled to the left edge, where nothing moves as a result. It is put back after the drag (dispatcher),
        /// since WPF checks the drop after DragCompleted.
        /// </summary>
        private void OnHeaderDragStarted()
        {
            CloseEditor(true);
            if (HorizontalOffset() < 1.0)
            {
                try
                {
                    grid.FrozenColumnCount = 0;
                }
                catch (Exception)
                {
                }
            }
        }

        private void OnColumnReordered()
        {
            order = VtmSettings.ReorderFull(order, ShownKeys());
            Refreeze();
            SaveSettings();
        }

        private void OnColumnsResetOrder()
        {
            order = new List<string>(Model.Order);
            widths = new Dictionary<string, double>();
            var known = new HashSet<string>(VtmSettings.TokenMap(ColumnLabels()).Keys);
            settings["column_widths"] = VtmSettings.ForgetWidths(Setting("column_widths"), known);
            columnsPopup.IsOpen = false;
            grid.Columns.Clear();
            BuildColumns();
            ApplyFilter();
            SaveSettings();
            status.Text = "Column order and widths put back to the default.";
        }

        // ---------------------------------------------------------------- editing

        private void OnDoubleClick(MouseButtonEventArgs args)
        {
            if (VtmUi.FindAncestor<TextBox>(args.OriginalSource) != null) return;
            var header = VtmUi.FindAncestor<DataGridColumnHeader>(args.OriginalSource);
            if (header != null)
            {
                string key;
                if (header.Column != null && columnKeys.TryGetValue(header.Column, out key)) SortBy(key);
                return;
            }
            var cell = VtmUi.FindAncestor<DataGridCell>(args.OriginalSource);
            if (cell == null) return;
            BeginEdit(cell);
        }

        /// <summary>Double click a column header to sort on it, again to reverse.</summary>
        private void SortBy(string key)
        {
            if (sortKey == key) SetSort(key, !sortDescending);
            else SetSort(key, false);
        }

        private void EditCurrent()
        {
            DataGridCell cell = null;
            try
            {
                if (grid.CurrentCell.Column != null) cell = CellFromInfo(grid.CurrentCell);
            }
            catch (Exception)
            {
                cell = null;
            }
            if (cell == null)
            {
                foreach (DataGridCellInfo info in grid.SelectedCells)
                {
                    cell = CellFromInfo(info);
                    if (cell != null) break;
                }
            }
            if (cell != null) BeginEdit(cell);
        }

        /// <summary>The DataGridCell behind a cell info, or null when it is scrolled out of view.</summary>
        private DataGridCell CellFromInfo(DataGridCellInfo info)
        {
            try
            {
                var container = grid.ItemContainerGenerator.ContainerFromItem(info.Item) as DependencyObject;
                if (container == null) return null;
                var presenter = VtmUi.FindDescendant<DataGridCellsPresenter>(container);
                if (presenter == null) return null;
                int index = grid.Columns.IndexOf(info.Column);
                if (index < 0) return null;
                return presenter.ItemContainerGenerator.ContainerFromIndex(index) as DataGridCell;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void BeginEdit(DataGridCell cell)
        {
            CloseEditor(true);
            string key;
            if (cell.Column == null || !columnKeys.TryGetValue(cell.Column, out key)) return;
            var row = cell.DataContext as TemplateRow;
            if (row == null) return;

            if (Mode == VtmCore.ModeControlled)
            {
                if (VtmCore.IsFixed(key) || !row.Controllable.Contains(key)) return;
                bool state;
                if (!row.FlagEdits.TryGetValue(key, out state)) state = row.Controlled.Contains(key);
                ColumnDef def;
                Model.Columns.TryGetValue(key, out def);
                string reason;
                VtmCore.StageText(row, def, key, state ? VtmCore.Dash : VtmCore.Tick, Mode, out reason);
                RefreshCell(cell);
                UpdateStatus();
                return;
            }

            if (key == VtmCore.KeyType || key == VtmCore.KeyUsed || key == VtmCore.KeyDefault) return;
            if (key == VtmCore.KeyViewRange)
            {
                OpenViewRange(row);
                return;
            }

            ColumnDef definition;
            Model.Columns.TryGetValue(key, out definition);
            string kind;
            if (key == VtmCore.KeyName) kind = VtmCore.KindText;
            else
            {
                Cell info;
                if (!row.Cells.TryGetValue(key, out info) || !info.Editable)
                {
                    status.Text = "That cell is read only.";
                    return;
                }
                kind = definition != null ? definition.Kind : info.Kind;
            }
            string current = row.Display(key, Mode);

            FrameworkElement made = MakeEditor(kind, definition, current);
            if (made == null) return;

            Rect bounds;
            try
            {
                GeneralTransform transform = cell.TransformToVisual(editorLayer);
                bounds = transform.TransformBounds(new Rect(0, 0, cell.RenderSize.Width, cell.RenderSize.Height));
            }
            catch (Exception)
            {
                return;
            }
            made.Width = Math.Max(bounds.Width, 120);
            made.Height = Math.Max(bounds.Height, 22);
            Canvas.SetLeft(made, bounds.X);
            Canvas.SetTop(made, bounds.Y);
            editorLayer.Children.Clear();
            editorLayer.Children.Add(made);
            editorLayer.Visibility = Visibility.Visible;
            editor = made;
            editing = new EditState { Row = row, Key = key, Cell = cell };

            Win.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                try
                {
                    made.Focus();
                    var box = made as TextBox;
                    if (box != null) box.SelectAll();
                    var combo = made as ComboBox;
                    if (combo != null) combo.IsDropDownOpen = true;
                }
                catch (Exception)
                {
                }
            }));
        }

        private FrameworkElement MakeEditor(string kind, ColumnDef definition, string current)
        {
            if (kind == VtmCore.KindText || kind == VtmCore.KindInt || kind == VtmCore.KindDouble)
            {
                var box = new TextBox();
                Style style = TryResource("FieldText");
                if (style != null) box.Style = style;
                box.Text = current == VtmCore.Em || current == null ? "" : current;
                box.ContextMenu = null;   // a local null: no white system menu
                box.Padding = new Thickness(5, 0, 5, 0);
                box.KeyDown += (s, a) => Safe(() => OnEditorKey(a));
                box.LostKeyboardFocus += (s, a) => Safe(() =>
                {
                    if (editing != null && ReferenceEquals(s, editor)) CloseEditor(true);
                });
                return box;
            }
            if (kind == VtmCore.KindYesNo || kind == VtmCore.KindChoice || kind == VtmCore.KindElement)
            {
                var combo = new ComboBox();
                Style style = TryResource("FieldCombo");
                if (style != null) combo.Style = style;
                List<Option> options = definition != null ? definition.Options : new List<Option>();
                foreach (Option o in options) combo.Items.Add(o.Label);
                combo.SelectedIndex = options.FindIndex(o => o.Label == current);
                combo.KeyDown += (s, a) => Safe(() => OnEditorKey(a));
                combo.SelectionChanged += (s, a) => Safe(() =>
                {
                    if (editing == null || !ReferenceEquals(s, editor)) return;
                    if (((ComboBox)s).SelectedIndex < 0) return;
                    CloseEditor(true);
                });
                return combo;
            }
            return null;
        }

        private void OnEditorKey(KeyEventArgs args)
        {
            if (args.Key == Key.Enter)
            {
                CloseEditor(true);
                args.Handled = true;
            }
            else if (args.Key == Key.Escape)
            {
                CloseEditor(false);
                args.Handled = true;
            }
        }

        private void CloseEditor(bool commit)
        {
            if (editing == null)
            {
                editorLayer.Children.Clear();
                editorLayer.Visibility = Visibility.Collapsed;
                editor = null;
                return;
            }
            EditState state = editing;
            FrameworkElement made = editor;
            editing = null;
            editor = null;
            try
            {
                if (commit && made != null) StageFromEditor(state.Row, state.Key, made);
            }
            finally
            {
                editorLayer.Children.Clear();
                editorLayer.Visibility = Visibility.Collapsed;
            }
            try
            {
                RefreshCell(state.Cell);
            }
            catch (Exception)
            {
            }
            UpdateStatus();
        }

        private void StageFromEditor(TemplateRow row, string key, FrameworkElement made)
        {
            string text;
            var box = made as TextBox;
            var combo = made as ComboBox;
            if (box != null) text = box.Text;
            else if (combo != null)
            {
                if (combo.SelectedIndex < 0) return;
                text = Convert.ToString(combo.SelectedItem);
            }
            else return;
            ColumnDef definition;
            Model.Columns.TryGetValue(key, out definition);
            string reason;
            string result = VtmCore.StageText(row, definition, key, text, Mode, out reason);
            if (key == VtmCore.KeyName) FitNameColumn();
            if (result == VtmCore.Skipped)
            {
                UpdateStatus();
                status.Text = "Not changed: " + reason + ".";
            }
        }

        // ---------------------------------------------------------- copy / paste

        /// <summary>What a copy of one cell carries. A dash standing for 'not on this template' copies as blank.</summary>
        private string CopyValue(TemplateRow row, string key)
        {
            if (Mode != VtmCore.ModeControlled && !VtmCore.IsFixed(key) && !row.Cells.ContainsKey(key)) return "";
            if (Mode == VtmCore.ModeControlled && !VtmCore.IsFixed(key) && !row.Controllable.Contains(key)) return "";
            return row.Display(key, Mode);
        }

        private void CopySelection()
        {
            HashSet<Pos> positions = SelectedPositions();
            if (positions.Count == 0)
            {
                status.Text = "Select the cells to copy first.";
                return;
            }
            List<string> keys = ShownKeys();
            List<TemplateRow> rows = rowsShown;
            string text = VtmCore.CopyText(positions, (r, c) => CopyValue(rows[r], keys[c]));
            if (!SetClipboard(text))
            {
                status.Text = "The clipboard is in use by another program - try again.";
                return;
            }
            CopyMarks = new HashSet<string>(positions.Select(p => MarkKey(rows[p.Row].IdValue, keys[p.Col])));
            RefreshRealised();
            status.Text = "Copied " + positions.Count + " cell(s). Select where it goes and press Ctrl+V.";
        }

        private void PasteSelection()
        {
            HashSet<Pos> positions = SelectedPositions();
            if (positions.Count == 0)
            {
                status.Text = "Select the cells to paste into first.";
                return;
            }
            string text = GetClipboard();
            if (text == null)
            {
                status.Text = "There is no text on the clipboard to paste.";
                return;
            }
            List<List<string>> block = VtmCore.ParseClipboard(text);
            List<string> keys = ShownKeys();
            List<TemplateRow> rows = rowsShown;
            List<PasteCell> plan = VtmCore.PastePlan(block, positions, rows.Count, keys.Count);

            int staged = 0, same = 0;
            var reasons = new Dictionary<string, int>();
            foreach (PasteCell p in plan)
            {
                string key = keys[p.Col];
                ColumnDef definition;
                Model.Columns.TryGetValue(key, out definition);
                string reason;
                string result = VtmCore.StageText(rows[p.Row], definition, key, p.Text, Mode, out reason);
                if (result == VtmCore.Staged) staged++;
                else if (result == VtmCore.Same) same++;
                else
                {
                    int n;
                    reasons.TryGetValue(reason, out n);
                    reasons[reason] = n + 1;
                }
            }
            int skipped = reasons.Values.Sum();
            VtmSettings.Log("paste: " + block.Count + " line(s) into " + positions.Count + " selected cell(s): " + staged + " staged, " + same +
                            " same, " + skipped + " skipped");

            CopyMarks = new HashSet<string>();
            if (plan.Any(p => keys[p.Col] == VtmCore.KeyName)) FitNameColumn();
            RefreshRealised();
            UpdateStatus();

            string message = "Pasted into " + staged + " cell(s)";
            if (same > 0) message += ", " + same + " already had that value";
            if (skipped > 0)
            {
                message += ", " + skipped + " skipped";
                status.ToolTip = string.Join("\n", reasons.OrderByDescending(e => e.Value).Select(e => e.Value + " x  " + e.Key));
                message += " - hover here for why";
            }
            status.Text = message + ".";
        }

        private void ClearCopyMarks()
        {
            if (CopyMarks.Count == 0) return;
            CopyMarks = new HashSet<string>();
            RefreshRealised();
            UpdateStatus();
        }

        private void RevertSelection()
        {
            List<string> keys = ShownKeys();
            int count = 0;
            foreach (Pos p in SelectedPositions())
            {
                if (p.Row >= rowsShown.Count || p.Col >= keys.Count) continue;
                TemplateRow row = rowsShown[p.Row];
                string key = keys[p.Col];
                if (Mode == VtmCore.ModeControlled)
                {
                    if (row.FlagEdits.Remove(key)) count++;
                }
                else if (row.Edits.ContainsKey(key))
                {
                    row.Edits.Remove(key);
                    row.EditText.Remove(key);
                    count++;
                }
            }
            RefreshRealised();
            UpdateStatus();
            status.Text = count + " edit(s) in the selection reverted.";
        }

        private void OnRightClick(MouseButtonEventArgs args)
        {
            var header = VtmUi.FindAncestor<DataGridColumnHeader>(args.OriginalSource);
            if (header != null)
            {
                string key;
                if (header.Column != null && columnKeys.TryGetValue(header.Column, out key))
                {
                    args.Handled = true;
                    OpenColumnMenu(key, header);
                }
                return;
            }
            var cell = VtmUi.FindAncestor<DataGridCell>(args.OriginalSource);
            if (cell == null) return;
            CloseEditor(true);
            if (!cell.IsSelected)
            {
                grid.UnselectAllCells();
                cell.IsSelected = true;
            }
            menuCell = cell;
            cellMenu.IsOpen = true;
            args.Handled = true;
        }

        // ------------------------------------------------ column sort and filter

        /// <summary>
        /// A press on a View Range Edit button. The grid's own cell handler would cut the selection down to that one cell
        /// before Click arrives, so the press is taken here, with the selection whole, and the window opens afterwards.
        /// </summary>
        private void OnGridPress(MouseButtonEventArgs args)
        {
            var button = VtmUi.FindAncestor<Button>(args.OriginalSource);
            if (button == null || !Equals(button.Tag, "viewrange")) return;
            var row = button.DataContext as TemplateRow;
            if (row == null) return;
            args.Handled = true;
            List<TemplateRow> rows = ViewRangeRows(row);
            Win.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Safe(() => OpenViewRange(null, rows))));
        }

        /// <summary>Buttons inside the grid: a View Range cell's Edit button, and the chevron in a heading.</summary>
        private void OnGridClick(RoutedEventArgs args)
        {
            var source = args.OriginalSource as Button;
            if (source != null && Equals(source.Tag, "viewrange"))
            {
                args.Handled = true;
                var row = source.DataContext as TemplateRow;
                if (row != null) OpenViewRange(row);
                return;
            }
            // a column heading is itself a ButtonBase, so a click anywhere on it raises Click too; only the chevron opens the menu
            var element = args.OriginalSource as FrameworkElement;
            if (element == null || element.Name != "PART_HeaderMenu") return;
            var header = VtmUi.FindAncestor<DataGridColumnHeader>(element);
            if (header == null || header.Column == null) return;
            string key;
            if (!columnKeys.TryGetValue(header.Column, out key)) return;
            args.Handled = true;
            OpenColumnMenu(key, element);
        }

        private void OpenColumnMenu(string key, UIElement target)
        {
            CloseEditor(true);
            filterKey = key;
            ColumnDef definition;
            filterColumnName.Text = Model.Columns.TryGetValue(key, out definition) ? definition.Label : key;

            // the values offered are the ones still standing after every other filter, as Excel's autofilter does
            var values = new HashSet<string>();
            foreach (TemplateRow row in Model.Rows)
                if (Passes(row, key)) values.Add(row.Display(key, Mode) ?? "");
            filterValues = values.OrderBy(v => v.ToLowerInvariant(), StringComparer.Ordinal).ToList();

            HashSet<string> allowed;
            bool has = filters[Mode].TryGetValue(key, out allowed);
            filterState = new Dictionary<string, bool>();
            foreach (string value in filterValues) filterState[value] = !has || allowed.Contains(value);

            suspend = true;
            try
            {
                filterSearch.Text = "";
            }
            finally
            {
                suspend = false;
            }
            BuildFilterList();
            try
            {
                filterPopup.PlacementTarget = target;
            }
            catch (Exception)
            {
            }
            filterPopup.IsOpen = true;
        }

        private static string FilterLabel(string value)
        {
            return string.IsNullOrEmpty(value) ? "(blank)" : value;
        }

        private void BuildFilterList()
        {
            filterList.Children.Clear();
            string needle = (filterSearch.Text ?? "").Trim().ToLowerInvariant();
            int shown = 0;
            foreach (string value in filterValues)
            {
                string label = FilterLabel(value);
                if (needle.Length > 0 && label.ToLowerInvariant().IndexOf(needle, StringComparison.Ordinal) < 0) continue;
                if (shown >= 400) break;
                bool ticked;
                if (!filterState.TryGetValue(value, out ticked)) ticked = true;
                var box = new CheckBox { Content = label, Margin = new Thickness(2, 3, 2, 3), IsChecked = ticked, Tag = value };
                box.Checked += (s, a) => OnFilterTicked((CheckBox)s);
                box.Unchecked += (s, a) => OnFilterTicked((CheckBox)s);
                filterList.Children.Add(box);
                shown++;
            }
            ShowFilterCount();
            if (shown >= 400) filterCount.Text += "   (first 400 shown - search to narrow)";
        }

        private void ShowFilterCount()
        {
            int ticked = filterValues.Count(v =>
            {
                bool t;
                return filterState.TryGetValue(v, out t) && t;
            });
            filterCount.Text = ticked + " of " + filterValues.Count + " ticked";
        }

        private void OnFilterTicked(CheckBox box)
        {
            filterState[(string)box.Tag] = box.IsChecked == true;
            ShowFilterCount();
        }

        /// <summary>All / None act on what the search box is showing, so a search plus None drops a handful of values.</summary>
        private void SetAllTicks(bool state)
        {
            string needle = (filterSearch.Text ?? "").Trim().ToLowerInvariant();
            foreach (string value in filterValues)
            {
                if (needle.Length > 0 && FilterLabel(value).ToLowerInvariant().IndexOf(needle, StringComparison.Ordinal) < 0) continue;
                filterState[value] = state;
            }
            BuildFilterList();
        }

        private void OnFilterClear()
        {
            if (filterKey != null) filters[Mode].Remove(filterKey);
            filterPopup.IsOpen = false;
            ApplyFilter();
        }

        private void OnFilterApply()
        {
            if (filterKey == null) return;
            var allowed = new HashSet<string>(filterValues.Where(v =>
            {
                bool t;
                return filterState.TryGetValue(v, out t) && t;
            }));
            if (allowed.Count == filterValues.Count) filters[Mode].Remove(filterKey);
            else filters[Mode][filterKey] = allowed;
            filterPopup.IsOpen = false;
            ApplyFilter();
        }

        private void SetSort(string key, bool descending)
        {
            sortKey = key;
            sortDescending = descending;
            filterPopup.IsOpen = false;
            CloseEditor(true);
            ApplyFilter();
        }

        // ---------------------------------------------------------------- columns

        private void OnColumns()
        {
            CloseEditor(true);
            columnsPopup.PlacementTarget = columnsButton;
            columnsPopup.IsOpen = true;
        }

        private void OnColumnsClosed()
        {
            BuildColumns();
            ApplyFilter();
            SaveSettings();
        }

        private void BuildColumnList()
        {
            if (Model == null) return;
            columnList.Children.Clear();
            string needle = (columnSearch.Text ?? "").Trim().ToLowerInvariant();
            List<string> shown = visible[Mode];
            foreach (string key in order)
            {
                ColumnDef definition;
                if (!Model.Columns.TryGetValue(key, out definition)) continue;
                if (VtmCore.IsFixed(key)) continue;
                if (Mode == VtmCore.ModeControlled && definition.Controllable == 0) continue;
                if (Mode == VtmCore.ModeValues && definition.Kind == VtmCore.KindFlagOnly) continue;
                string label = string.IsNullOrEmpty(definition.Label) ? key : definition.Label;
                if (needle.Length > 0 && label.ToLowerInvariant().IndexOf(needle, StringComparison.Ordinal) < 0) continue;
                var box = new CheckBox { Content = label, Margin = new Thickness(2, 3, 2, 3), IsChecked = shown.Contains(key), Tag = key };
                box.Checked += (s, a) => OnColumnTicked((CheckBox)s);
                box.Unchecked += (s, a) => OnColumnTicked((CheckBox)s);
                columnList.Children.Add(box);
            }
        }

        private void OnColumnTicked(CheckBox box)
        {
            var key = (string)box.Tag;
            List<string> shown = visible[Mode];
            if (box.IsChecked == true)
            {
                if (!shown.Contains(key)) shown.Add(key);
            }
            else shown.Remove(key);
        }

        private void SetColumns(List<string> keys)
        {
            visible[Mode] = VtmCore.FixedKeys.Concat(keys.Where(k => !VtmCore.IsFixed(k))).ToList();
            BuildColumnList();
        }

        private void OnColumnsAll()
        {
            var keys = new List<string>();
            foreach (string key in Model.Order)
            {
                ColumnDef definition = Model.Columns[key];
                if (Mode == VtmCore.ModeControlled && definition.Controllable == 0) continue;
                if (Mode == VtmCore.ModeValues && definition.Kind == VtmCore.KindFlagOnly) continue;
                keys.Add(key);
            }
            SetColumns(keys);
        }

        /// <summary>Only the columns something on screen actually carries a value in.</summary>
        private void OnColumnsUsed()
        {
            var keys = new List<string>();
            foreach (string key in Model.Order)
            {
                if (VtmCore.IsFixed(key)) continue;
                ColumnDef definition = Model.Columns[key];
                if (Mode == VtmCore.ModeControlled)
                {
                    if (definition.Controllable > 0) keys.Add(key);
                    continue;
                }
                foreach (TemplateRow row in rowsShown)
                {
                    Cell cell;
                    if (row.Cells.TryGetValue(key, out cell) && cell.Text != "" && cell.Text != VtmCore.Em)
                    {
                        keys.Add(key);
                        break;
                    }
                }
            }
            SetColumns(keys);
        }

        // ---------------------------------------------------------------- settings

        /// <summary>
        /// Theme, column order, shown columns, widths and window size. Columns this model does not have keep their place
        /// from the last save, so a project without a shared parameter does not forget where its column went.
        /// </summary>
        private void SaveSettings()
        {
            if (Model == null) return;
            try
            {
                RememberWidths();
            }
            catch (Exception)
            {
            }
            Dictionary<string, string> labels = ColumnLabels();
            var known = new HashSet<string>(VtmSettings.TokenMap(labels).Keys);
            settings["theme"] = themeMode;
            settings["include_colours"] = ShowInclude ? "1" : "0";
            List<string> orderTokens = VtmSettings.KeysToTokens(order, labels);
            settings["column_order"] = VtmSettings.EncodeList(VtmSettings.CarryUnknown(orderTokens, VtmSettings.DecodeList(Setting("column_order")), known));
            foreach (KeyValuePair<string, string> pair in new[]
                     {
                         new KeyValuePair<string, string>(VtmCore.ModeValues, "visible_values"),
                         new KeyValuePair<string, string>(VtmCore.ModeControlled, "visible_controlled"),
                     })
            {
                List<string> shown = VtmSettings.KeysToTokens(visible[pair.Key], labels);
                settings[pair.Value] = VtmSettings.EncodeList(VtmSettings.CarryUnknown(shown, VtmSettings.DecodeList(Setting(pair.Value)), known));
            }
            settings["column_widths"] = VtmSettings.MergeWidths(Setting("column_widths"), widths, labels);
            try
            {
                double width, height;
                if (chrome.Full)
                {
                    width = chrome.Restore[2];
                    height = chrome.Restore[3];
                }
                else if (normalSize != null)
                {
                    width = normalSize[0];
                    height = normalSize[1];
                }
                else
                {
                    width = Win.ActualWidth;
                    height = Win.ActualHeight;
                }
                if (width > 0 && height > 0)
                {
                    settings["width"] = ((int)width).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    settings["height"] = ((int)height).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }
            catch (Exception)
            {
            }
            VtmSettings.Save(settings);
        }

        // ---------------------------------------------------------------- write

        private void OnRevert()
        {
            CloseEditor(false);
            foreach (TemplateRow row in Model.Rows) row.ClearEdits();
            ApplyFilter();
            status.Text = "Edits thrown away.";
        }

        private void OnApply()
        {
            CloseEditor(true);
            VtmModel model = Model;
            VtmSettings.Log("apply: " + PendingCount() + " staged change(s) on " + model.Rows.Count(r => r.Edits.Count > 0 || r.FlagEdits.Count > 0) + " template(s)");
            Submit(new VtmRunner.Job("apply", app =>
            {
                if (!doc.IsValidObject) return null;
                var problems = new List<string>();
                int changed = VtmRevit.ApplyEdits(doc, model, problems, VtmSettings.Log);
                foreach (string p in problems) VtmSettings.Log("apply: note - " + p);
                DateTime t0 = DateTime.Now;
                VtmModel fresh = VtmRevit.ReadModel(doc);
                LogRead(fresh, t0);
                return new object[] { changed, problems, fresh };
            }, (result, error) =>
            {
                if (error != null)
                {
                    JobFailed("Apply", error);
                    return;
                }
                var parts = result as object[];
                if (parts == null)
                {
                    ProjectClosed();
                    return;
                }
                var changed = (int)parts[0];
                var problems = (List<string>)parts[1];
                TakeModel((VtmModel)parts[2]);
                status.Text = changed + " change(s) written to the model.";
                if (problems.Count > 0)
                    RevoChrome.Later(Win, () => Report("Applied with notes", changed + " change(s) written, " + problems.Count + " need a look.",
                                                       string.Join("\n", problems)));
            }));
        }

        private void ConfirmDelete(List<TemplateRow> rows, string what)
        {
            if (rows.Count == 0)
            {
                status.Text = "Nothing to delete.";
                return;
            }
            var lines = new List<string>();
            int inUse = 0;
            foreach (TemplateRow row in rows)
            {
                string note = "";
                if (row.UsedViews > 0)
                {
                    note = "   applied to " + row.UsedViews + " view(s)";
                    inUse++;
                }
                if (row.UsedDefaults > 0)
                {
                    note += "   default on " + row.UsedDefaults + " view type(s)";
                    if (row.UsedViews == 0) inUse++;
                }
                lines.Add(row.Name + note);
            }
            string message = "Delete " + rows.Count + " " + what + " view template(s)?";
            if (inUse > 0) message += "  " + inUse + " of them is in use.";
            string detail = string.Join("\n", lines);
            if (inUse > 0) detail += "\n\nViews using a deleted template keep the settings they have now; they simply stop being controlled by a template.";
            if (!Report("Delete view templates", message, detail, "Delete", "Cancel")) return;

            VtmSettings.Log("delete: " + rows.Count + " " + what + " template(s), " + inUse + " in use");
            Submit(new VtmRunner.Job("delete", app =>
            {
                if (!doc.IsValidObject) return null;
                var problems = new List<string>();
                int deleted = VtmRevit.DeleteTemplates(doc, rows, problems, VtmSettings.Log);
                foreach (string p in problems) VtmSettings.Log("delete: note - " + p);
                DateTime t0 = DateTime.Now;
                VtmModel fresh = VtmRevit.ReadModel(doc);
                LogRead(fresh, t0);
                return new object[] { deleted, problems, fresh };
            }, (result, error) =>
            {
                if (error != null)
                {
                    JobFailed("Delete", error);
                    return;
                }
                var parts = result as object[];
                if (parts == null)
                {
                    ProjectClosed();
                    return;
                }
                var deleted = (int)parts[0];
                var problems = (List<string>)parts[1];
                TakeModel((VtmModel)parts[2]);
                status.Text = deleted + " view template(s) deleted.";
                if (problems.Count > 0)
                    RevoChrome.Later(Win, () => Report("Deleted with notes", deleted + " deleted, " + problems.Count + " refused.", string.Join("\n", problems)));
            }));
        }
    }
}
