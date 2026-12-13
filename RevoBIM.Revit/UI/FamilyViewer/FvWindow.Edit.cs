using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI.Events;
using Microsoft.Win32;
using RevoBIM.Helpers;
using RevoBIM.Tools.FamilyViewer;

using ComboBox = System.Windows.Controls.ComboBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using TextBox = System.Windows.Controls.TextBox;
using Path = System.Windows.Shapes.Path;

namespace RevoBIM.UI.FamilyViewer
{
    /// <summary>The second half of the window: editing and staging, Apply, renaming, selecting, Excel, theme, docking and closing.</summary>
    public sealed partial class FvWindow
    {
        private sealed class Editor
        {
            public DataGridCell Cell;
        }

        /// <summary>The global search and every column's search and ticks, set aside while the list is isolated to an import.</summary>
        private sealed class FilterState
        {
            public string Search = "";
            public readonly Dictionary<string, Tuple<string, HashSet<string>>> Columns = new Dictionary<string, Tuple<string, HashSet<string>>>();
        }

        private HashSet<string> typeParams;

        private static readonly Dictionary<string, string> StagedColours = new Dictionary<string, string>
        {
            { "hand", "AccentOrange" }, { "batch", "AccentGreen" }, { "import", "AccentTeal" },
        };

        private const string FoldOpen = "M 0 1 L 14 1 L 14 3 L 0 3 Z M 4 6 L 14 6 L 14 8 L 4 8 Z M 4 11 L 14 11 L 14 13 L 4 13 Z";
        private const string FoldShut = "M 0 1 L 14 1 L 14 3 L 0 3 Z M 0 6 L 14 6 L 14 8 L 0 8 Z M 0 11 L 14 11 L 14 13 L 0 13 Z";

        // ---------------- edit keys: kind, element id and column key in one string

        private static string MakeKey(string kind, long id, string column)
        {
            return kind + "\u0001" + id.ToString(CultureInfo.InvariantCulture) + "\u0001" + column;
        }

        private static string[] SplitKey(string key)
        {
            return key.Split(new[] { '\u0001' }, 3);
        }

        private static string Target(string kind, long id)
        {
            return kind + "\u0001" + id.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// A type row is edited on its own type; a family row's name on the family element (its parameter cells have no single element
        /// behind them); an element's parameters on the element; a group heading holds nothing to write.
        /// </summary>
        private string EditKey(FvRow row, string columnKey)
        {
            if (row == null) return null;
            if (row.Kind == FvModel.FamilyRow)
            {
                if (columnKey != FvModel.KeyName || row.FamilyId == 0) return null;
                return MakeKey("family", row.FamilyId, FvModel.KeyName);
            }
            if (row.Kind == FvModel.GroupRow) return null;
            if (row.Kind == FvModel.InstanceRow)
            {
                if (columnKey == FvModel.KeyName || columnKey == FvModel.KeyCategory || columnKey == FvModel.KeyCount) return null;
                if (row.ElementId == 0) return null;
                return MakeKey("instance", row.ElementId, columnKey);
            }
            if (row.TypeId == 0) return null;
            return MakeKey("type", row.TypeId, columnKey);
        }

        /// <summary>Category and Count are read out of the model, not typed into it; a system family has no family element to rename.</summary>
        private bool CanEdit(FvRow row, FvColumn column)
        {
            if (column == null || row == null) return false;
            if (column.Key == FvModel.KeyCategory || column.Key == FvModel.KeyCount || string.IsNullOrEmpty(column.Key)) return false;
            if (row.Kind == FvModel.FamilyRow && row.IsSystem) return false;
            return EditKey(row, column.Key) != null;
        }

        public string Staged(FvRow row, string columnKey)
        {
            if (pending.Count == 0) return null;
            string key = EditKey(row, columnKey);
            string value;
            return key != null && pending.TryGetValue(key, out value) ? value : null;
        }

        /// <summary>Orange typed by hand, green from the batch rename, teal from a workbook.</summary>
        public Brush StagedBrush(FvRow row, string columnKey)
        {
            if (pending.Count == 0) return null;
            string key = EditKey(row, columnKey);
            if (key == null || !pending.ContainsKey(key)) return null;
            string source;
            if (!stagedFrom.TryGetValue(key, out source)) source = "hand";
            string colour;
            return BrushOf(StagedColours.TryGetValue(source, out colour) ? colour : "AccentOrange");
        }

        private HashSet<string> ImportedTargets()
        {
            if (importIds == null)
            {
                importIds = new HashSet<string>();
                foreach (var pair in stagedFrom)
                {
                    if (pair.Value != "import" || !pending.ContainsKey(pair.Key)) continue;
                    string[] parts = SplitKey(pair.Key);
                    importIds.Add(parts[0] + "\u0001" + parts[1]);
                }
            }
            return importIds;
        }

        /// <summary>A family holding a staged change from a workbook, at any level.</summary>
        private bool FamilyHasImport(FvRow row)
        {
            HashSet<string> found = ImportedTargets();
            if (found.Count == 0) return false;
            if (found.Contains(Target("family", row.FamilyId))) return true;
            foreach (FvRow child in row.Children)
            {
                if (found.Contains(Target("type", child.TypeId))) return true;
                List<FvRow> under;
                if (instanceRows.TryGetValue(child.TypeId, out under) && under.Any(u => found.Contains(Target("instance", u.ElementId)))) return true;
            }
            return false;
        }

        private string CurrentText(FvRow row, FvColumn column)
        {
            string staged = Staged(row, column.Key);
            if (staged != null) return staged;
            if (column.Key == FvModel.KeyName) return row.Label;
            string text = row.Cell(column.Key);
            return text == FvCore.Varies ? "" : text ?? "";
        }

        private List<FvRow> SelectedRows()
        {
            var found = new List<FvRow>();
            try
            {
                foreach (object one in TheGrid.SelectedItems)
                {
                    var row = one as FvRow;
                    if (row != null && !row.IsHeading) found.Add(row);   // a heading holds nothing to act on
                }
            }
            catch (Exception)
            {
            }
            return found;
        }

        /// <summary>The Workset cell is a dropdown of the project's worksets; with several rows picked, choosing one moves all of them.</summary>
        private void BeginWorksetEdit(FvRow row, FvColumn column, DependencyObject near)
        {
            var cell = FvUi.Ancestor(near, typeof(DataGridCell), null) as DataGridCell;
            if (cell == null) return;
            if (worksets.Count == 0)
            {
                SetStatus("This model is not workshared, so there are no worksets.");
                return;
            }
            CloseEditor();
            List<FvRow> picked = SelectedRows().Where(one => EditKey(one, column.Key) != null).ToList();
            if (!picked.Contains(row)) picked = new List<FvRow> { row };
            var box = FvGrid.Styled(new ComboBox(), "MiniCombo");
            string current = CurrentText(row, column);
            int chosen = -1;
            for (int i = 0; i < worksets.Count; i++)
            {
                box.Items.Add(new ComboBoxItem { Content = worksets[i].Name, Tag = worksets[i].Name });
                if (worksets[i].Name == current) chosen = i;
            }
            box.SelectedIndex = chosen;
            box.Margin = new Thickness(2.0, 1.0, 2.0, 1.0);
            bool done = false;
            box.SelectionChanged += (s, a) =>
            {
                if (done) return;
                var item = box.SelectedItem as ComboBoxItem;
                if (item == null) return;
                done = true;
                EndEditor(cell);
                string wanted = Convert.ToString(item.Tag);
                foreach (FvRow one in picked) StageEdit(one, column, wanted, true);
                RefreshCells();
                UpdateEditBar();
                if (picked.Count > 1)
                    SetStatus(picked.Count + " types staged onto workset \"" + wanted + "\". Nothing is written until Apply.");
            };
            box.DropDownClosed += (s, a) =>
            {
                if (box.IsDropDownOpen || done) return;
                done = true;
                EndEditor(cell);
                RefreshCells();
            };
            editing = new Editor { Cell = cell };
            cell.Content = box;
            try
            {
                box.IsDropDownOpen = true;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Edit in the cell itself, the value selected ready to type over; Enter or clicking away keeps it, Escape drops it.</summary>
        private void BeginEdit(FvRow row, FvColumn column, DependencyObject near)
        {
            CloseEditor();
            var cell = FvUi.Ancestor(near, typeof(DataGridCell), null) as DataGridCell;
            if (cell == null) return;
            var box = FvGrid.Styled(new TextBox(), "CellEditBox");
            box.Text = CurrentText(row, column);
            box.Margin = new Thickness(2.0, 1.0, 2.0, 1.0);
            box.MinWidth = 60.0;
            bool done = false;
            Action<bool> finish = keep =>
            {
                if (done) return;
                done = true;
                EndEditor(cell);
                if (keep) StageEdit(row, column, box.Text);
                else RefreshCells();
            };
            box.KeyDown += (s, a) =>
            {
                if (a.Key == Key.Enter)
                {
                    a.Handled = true;
                    finish(true);
                }
                else if (a.Key == Key.Escape)
                {
                    a.Handled = true;
                    finish(false);
                }
            };
            box.LostKeyboardFocus += (s, a) => finish(true);
            editing = new Editor { Cell = cell };
            cell.Content = box;
            try
            {
                box.Focus();
                box.SelectAll();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The editor is done with the cell: hand it back to its template.</summary>
        private void EndEditor(DataGridCell cell)
        {
            if (editing != null && ReferenceEquals(editing.Cell, cell)) editing = null;
            try
            {
                cell.Content = null;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Put a cell that is being edited back to its normal content.</summary>
        private void CloseEditor()
        {
            if (editing == null) return;
            DataGridCell cell = editing.Cell;
            editing = null;
            try
            {
                cell.Content = null;
            }
            catch (Exception)
            {
            }
            RefreshCells();
        }

        private void StageEdit(FvRow row, FvColumn column, string text, bool quiet = false)
        {
            string key = EditKey(row, column.Key);
            if (key == null) return;
            string wanted = (text ?? "").Trim();
            string original = column.Key == FvModel.KeyName ? row.Label : row.Cell(column.Key) ?? "";
            if (wanted == original)
            {
                // typed back to what it already is: a cancel, not an edit
                pending.Remove(key);
                stagedFrom.Remove(key);
            }
            else if (column.Key == FvModel.KeyName && wanted.Length == 0)
            {
                SetStatus("A name cannot be blank, so nothing was staged.");
                return;
            }
            else
            {
                pending[key] = wanted;
                stagedFrom[key] = "hand";
            }
            if (quiet) return;
            RefreshCells();
            UpdateEditBar();
        }

        private void ClearEdit(FvRow row, FvColumn column)
        {
            string key = EditKey(row, column.Key);
            if (key == null || !pending.ContainsKey(key)) return;
            pending.Remove(key);
            stagedFrom.Remove(key);
            RefreshCells();
            UpdateEditBar();
        }

        private void RefreshCells()
        {
            HashSet<long> selected = SelectedTypeIds();
            try
            {
                TheGrid.Items.Refresh();
            }
            catch (Exception)
            {
            }
            RestoreSelection(selected);
        }

        // ---------------- elements under their types

        /// <summary>Every element row read, flat: what the tick filters are built from.</summary>
        private List<FvRow> AllInstanceRows()
        {
            return instanceRows.Values.SelectMany(r => r).ToList();
        }

        /// <summary>Hang the elements already read onto the types on screen, sorted and grouped by the sorted column.</summary>
        private void AttachInstances(List<FvRow> list)
        {
            string key = sortKey;
            if (key == FvModel.KeyCategory || key == FvModel.KeyCount) key = "";
            string groupKey = grouping && key != "" && key != FvModel.KeyName ? key : "";
            foreach (FvRow parent in list)
            {
                foreach (FvRow child in parent.Children)
                {
                    if (child.Kind != FvModel.TypeRow) continue;
                    List<FvRow> found;
                    if (!instanceRows.TryGetValue(child.TypeId, out found))
                    {
                        child.Instances = new List<FvRow>();
                        child.Loaded = false;
                        continue;
                    }
                    child.Loaded = true;
                    foreach (FvRow row in found)
                    {
                        row.FamilyName = child.FamilyName;
                        row.TypeName = child.TypeName;
                    }
                    List<FvRow> kept = FilterInstances(found);
                    kept = FvModel.SortInstances(kept, key, sortDir);
                    child.Instances = FvModel.GroupInstances(kept, groupKey);
                }
            }
        }

        /// <summary>The column filters apply to the elements too: offering a value and not filtering by it would look filtered and not be.</summary>
        private List<FvRow> FilterInstances(List<FvRow> list)
        {
            List<FvColumn> active = columns.Where(c => !string.IsNullOrEmpty(c.Key) && (!string.IsNullOrEmpty(c.Search) || c.Allowed != null)).ToList();
            if (active.Count == 0) return list;
            string needle = GlobalSearchBox.Text ?? "";
            return list.Where(r => FvGrid.RowPasses(r, active, needle)).ToList();
        }

        private void OnInstances()
        {
            if (showingInstances)
            {
                showingInstances = false;
                instanceRows.Clear();
                foreach (FvRow parent in families)
                {
                    foreach (FvRow child in parent.Children)
                    {
                        child.Instances = new List<FvRow>();
                        child.Loaded = false;
                    }
                }
                PaintInstanceButtons();
                Rebuild();
                SetStatus("Back to families and types.");
                return;
            }
            if (busy) return;
            List<long> typeIds = shown.SelectMany(p => p.Children).Where(c => c.TypeId != 0).Select(c => c.TypeId).ToList();
            if (typeIds.Count == 0) return;
            busy = true;
            SetBusy(true);
            SetStatus("Reading the elements under " + typeIds.Count + " types...");
            Raise(new FvJob
            {
                Kind = "instances", TypeIds = typeIds, Columns = ParamColumnNames(), Scope = scope, IgnoreNested = FvCore.AsBool(Settings, "ignore_nested"),
                PhaseId = phaseId, PhaseMode = FvCore.Get(Settings, "phase_mode"), Cap = FvCore.AsInt(Settings, "max_instances", 500, 200000),
                Done = o => OnInstancesDone((FvHandler.InstancesResult)o),
            });
        }

        private void OnInstancesDone(FvHandler.InstancesResult data)
        {
            busy = false;
            SetBusy(false);
            instanceRows.Clear();
            int total = 0;
            foreach (var pair in data.Rows)
            {
                instanceRows[pair.Key] = pair.Value;
                total += pair.Value.Count;
            }
            showingInstances = true;
            foreach (FvRow parent in families)
            {
                parent.Open = true;
                foreach (FvRow child in parent.Children) child.Open = true;
            }
            PaintInstanceButtons();
            Rebuild();
            string note = total + " element" + (total == 1 ? "" : "s") + " listed under their types.";
            if (data.Seen >= data.Cap) note += " That is the cap - raise \"Most elements to list\" in Settings to see the rest.";
            SetStatus(note);
        }

        private void OnGroup()
        {
            if (!CanGroup()) return;
            grouping = !grouping;
            tints.Clear();
            tintOrder.Clear();
            PaintInstanceButtons();
            Rebuild();
            SetStatus(grouping ? "Elements grouped by " + SortColumnTitle() + ". Press it again to ungroup." : "Elements ungrouped.");
        }

        /// <summary>Grouping is by the sorted column, so it needs elements on screen and a parameter column to sort on.</summary>
        private bool CanGroup()
        {
            if (!showingInstances) return false;
            return sortKey != FvModel.KeyName && sortKey != FvModel.KeyCategory && sortKey != FvModel.KeyCount && !string.IsNullOrEmpty(sortKey);
        }

        private string SortColumnTitle()
        {
            FvColumn column = columns.FirstOrDefault(c => c.Key == sortKey);
            if (column == null) return sortKey;
            return string.IsNullOrEmpty(column.Title) ? column.Key : column.Title;
        }

        private void PaintInstanceButtons()
        {
            try
            {
                E<Path>("InstancesGlyph").SetResourceReference(System.Windows.Shapes.Shape.FillProperty, showingInstances ? "AccentBlue" : "FgMuted");
                E<FrameworkElement>("InstancesBtn").ToolTip = showingInstances ? "Fold the elements away" : "Show every placed element under its type";
            }
            catch (Exception)
            {
            }
            bool can = CanGroup();
            try
            {
                var button = E<UIElement>("GroupBtn");
                button.IsEnabled = can;
                // only there once the elements are shown: a button that can never be pressed is not shown at all
                button.Visibility = showingInstances ? Visibility.Visible : Visibility.Collapsed;
                E<Path>("GroupGlyph").SetResourceReference(System.Windows.Shapes.Shape.FillProperty, can && grouping ? "AccentBlue" : "FgMuted");
                string tip;
                if (!showingInstances) tip = "Show the elements first, then group them";
                else if (!can) tip = "Sort by a parameter column first - grouping by the name or the count would put one element under each heading";
                else if (grouping) tip = "Ungroup the elements";
                else tip = "Group the elements by " + SortColumnTitle();
                ((FrameworkElement)button).ToolTip = tip;
            }
            catch (Exception)
            {
            }
        }

        // ---------------- isolating the list to what an import changed

        /// <summary>Only the rows carrying a staged change, whatever the filters say.</summary>
        private List<FvRow> IsolatedFamilies()
        {
            var kept = new List<FvRow>();
            foreach (FvRow parent in families)
            {
                List<FvRow> children = parent.Children.Where(RowIsStaged).ToList();
                if (children.Count == 0 && !RowIsStaged(parent)) continue;
                var copy = new FvRow(FvModel.FamilyRow)
                {
                    FamilyName = parent.FamilyName, FamilyId = parent.FamilyId, Category = parent.Category, CategoryId = parent.CategoryId,
                    IsSystem = parent.IsSystem, Discipline = parent.Discipline, PreviewId = children.Count > 0 ? children[0].TypeId : parent.PreviewId, Count = children.Sum(c => c.Count),
                    Values = new Dictionary<string, string>(parent.Values), Children = children, Open = true, Note = parent.Note,
                };
                foreach (FvRow child in children) child.Parent = copy;
                kept.Add(copy);
            }
            return kept;
        }

        private bool RowIsStaged(FvRow row)
        {
            foreach (FvColumn column in columns)
                if (!string.IsNullOrEmpty(column.Key) && Staged(row, column.Key) != null) return true;
            return Staged(row, FvModel.KeyName) != null;
        }

        /// <summary>Show only what changed, and remember what the filters were; Apply or Show everything puts them back.</summary>
        private void IsolateChanges()
        {
            if (!isolated) beforeIsolate = CurrentFilterState();
            isolated = true;
            E<UIElement>("IsolateBtn").Visibility = Visibility.Visible;
            Rebuild();
        }

        private void OnShowEverything()
        {
            RestoreFilters(true);
        }

        /// <summary>Put back the filters isolation set aside. Never touches the staged changes.</summary>
        private void RestoreFilters(bool say = false)
        {
            if (!isolated) return;
            isolated = false;
            E<UIElement>("IsolateBtn").Visibility = Visibility.Collapsed;
            FilterState state = beforeIsolate;
            beforeIsolate = null;
            if (state != null) ApplyFilterState(state);
            Rebuild();
            if (say) SetStatus("Filters put back. The staged changes are still there, still in orange, and still waiting for Apply.");
        }

        private FilterState CurrentFilterState()
        {
            var state = new FilterState { Search = GlobalSearchBox.Text ?? "" };
            foreach (FvColumn column in columns)
                state.Columns[column.Key ?? ""] = Tuple.Create(column.Search, column.Allowed == null ? null : new HashSet<string>(column.Allowed));
            return state;
        }

        private void ApplyFilterState(FilterState state)
        {
            foreach (FvColumn column in columns)
            {
                Tuple<string, HashSet<string>> saved;
                if (!state.Columns.TryGetValue(column.Key ?? "", out saved)) continue;
                column.Search = saved.Item1;
                column.Allowed = saved.Item2;
                try
                {
                    if (column.SearchBox != null) column.SearchBox.Text = column.Search ?? "";
                }
                catch (Exception)
                {
                }
            }
            try
            {
                GlobalSearchBox.Text = state.Search;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Every column search and tick filter cleared: a filter is about the list on screen, and a re-read replaces that list.
        /// </summary>
        private void ResetFilters()
        {
            foreach (FvColumn column in columns)
            {
                column.Search = "";
                column.Allowed = null;
                try
                {
                    if (column.SearchBox != null) column.SearchBox.Text = "";
                }
                catch (Exception)
                {
                }
                try
                {
                    if (column.Caret != null) column.Caret.IsChecked = false;
                    if (column.Popup != null) column.Popup.IsOpen = false;
                }
                catch (Exception)
                {
                }
            }
            try
            {
                if (!string.IsNullOrEmpty(GlobalSearchBox.Text)) GlobalSearchBox.Text = "";
            }
            catch (Exception)
            {
            }
        }

        // ---------------- the edit bar and Apply

        private void UpdateEditBar()
        {
            importIds = null;
            int count = pending.Count;
            var bar = E<UIElement>("EditBar");
            var apply = E<Button>("ApplyBtn");
            if (count == 0)
            {
                bar.Visibility = Visibility.Collapsed;
                try
                {
                    apply.IsEnabled = false;
                    apply.SetResourceReference(FrameworkElement.StyleProperty, "BtnGhost");
                }
                catch (Exception)
                {
                }
                return;
            }
            bar.Visibility = Visibility.Visible;
            var tally = new Dictionary<string, int> { { "hand", 0 }, { "batch", 0 }, { "import", 0 } };
            foreach (string key in pending.Keys)
            {
                string source;
                if (!stagedFrom.TryGetValue(key, out source)) source = "hand";
                int n;
                tally.TryGetValue(source, out n);
                tally[source] = n + 1;
            }
            var parts = new List<string>();
            foreach (var pair in new[]
                     {
                         Tuple.Create("hand", " by hand (orange)"), Tuple.Create("batch", " from batch rename (green)"),
                         Tuple.Create("import", " from a workbook (teal)"),
                     })
                if (tally[pair.Item1] > 0) parts.Add(tally[pair.Item1] + pair.Item2);
            E<TextBlock>("EditNote").Text = count + (count == 1 ? " change" : " changes") + " staged - " + string.Join(", ", parts) +
                                             ". Nothing is written until Apply.";
            try
            {
                apply.IsEnabled = true;
                apply.SetResourceReference(FrameworkElement.StyleProperty, "BtnGreen");
            }
            catch (Exception)
            {
            }
        }

        private void OnDiscard()
        {
            if (pending.Count == 0) return;
            pending = new Dictionary<string, string>();
            stagedFrom = new Dictionary<string, string>();
            RestoreFilters();
            RefreshCells();
            UpdateEditBar();
            SetStatus("Staged changes discarded. The model was not touched.");
        }

        /// <summary>Apply lists exactly what it is about to do first.</summary>
        private void OnApply()
        {
            if (pending.Count == 0 || busy) return;
            List<FvEdit> edits = EditPayload();
            var lines = edits.Take(25).Select(e => "  " + e.Label + "   ->   " + (string.IsNullOrEmpty(e.Value) ? "(blank)" : e.Value)).ToList();
            if (edits.Count > 25) lines.Add("  ...and " + (edits.Count - 25) + " more");
            if (!FvUi.Prompt(Window, palette, "Apply these changes?",
                             edits.Count + " change" + (edits.Count == 1 ? "" : "s") + " will be written to the model:\n\n" + string.Join("\n", lines), "Apply",
                             "Cancel", "orange"))
                return;
            busy = true;
            SetBusy(true);
            SetStatus("Writing " + edits.Count + " change" + (edits.Count == 1 ? "" : "s") + "...");
            ShowApplyProgress(true, edits.Count);
            Raise(new FvJob { Kind = "apply", Edits = edits, ApplyProgress = OnApplyProgress, Done = o => OnApplyDone((FvApplyResult)o) });
        }

        private void ShowApplyProgress(bool showing, int total = 0)
        {
            try
            {
                if (showing)
                {
                    E<UIElement>("EditBar").Visibility = Visibility.Collapsed;
                    E<ProgressBar>("ApplyProgressBar").Value = 0;
                    E<TextBlock>("ApplyProgressPercent").Text = "0%";
                    E<TextBlock>("ApplyProgressText").Text = "Getting ready to write " + total.ToString("N0", CultureInfo.InvariantCulture) + " change" +
                                                             (total == 1 ? "" : "s");
                    E<UIElement>("ApplyProgress").Visibility = Visibility.Visible;
                }
                else E<UIElement>("ApplyProgress").Visibility = Visibility.Collapsed;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// Called from inside the write, on Revit's busy UI thread: the dispatcher is pumped at Render priority, which repaints but lets no
        /// input (queued below it) land in the middle of the transaction.
        /// </summary>
        private void OnApplyProgress(int percent, string text)
        {
            try
            {
                E<ProgressBar>("ApplyProgressBar").Value = percent;
                E<TextBlock>("ApplyProgressPercent").Text = percent + "%";
                E<TextBlock>("ApplyProgressText").Text = text;
                body.Dispatcher.Invoke(DispatcherPriority.Render, new Action(() => { }));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The staged edits as plain data, labelled from the whole read so a change a filter hides is still named.</summary>
        private List<FvEdit> EditPayload()
        {
            var labels = new Dictionary<string, string>();
            foreach (FvRow parent in families)
            {
                labels[Target("family", parent.FamilyId)] = parent.FamilyName;
                foreach (FvRow child in parent.Children) labels[Target("type", child.TypeId)] = child.FamilyName + " : " + child.TypeName;
            }
            foreach (FvRow row in AllInstanceRows()) labels[Target("instance", row.ElementId)] = row.FamilyName + " : " + row.TypeName + " : " + row.Label;
            var payload = new List<FvEdit>();
            foreach (var pair in pending)
            {
                string[] parts = SplitKey(pair.Key);
                long id = long.Parse(parts[1], CultureInfo.InvariantCulture);
                string name;
                if (!labels.TryGetValue(parts[0] + "\u0001" + parts[1], out name)) name = parts[1];
                string what = parts[2] == FvModel.KeyName ? "name" : parts[2];
                payload.Add(new FvEdit { Id = id, Kind = parts[0], Key = parts[2], Value = pair.Value, Label = name + "  [" + what + "]" });
            }
            return payload.OrderBy(e => e.Label, FvCore.Natural).ToList();
        }

        private void OnApplyDone(FvApplyResult data)
        {
            busy = false;
            SetBusy(false);
            ShowApplyProgress(false);
            FvCore.Log("apply: " + data.Written + " written, " + data.Problems.Count + " refused, " + data.Locked.Count + " owned by somebody else" +
                       string.Concat(data.Problems.Take(40).Select(p => "\n  refused: " + p.Key + " - " + p.Value)));
            pending = new Dictionary<string, string>();
            stagedFrom = new Dictionary<string, string>();
            // Apply re-reads the model and a read clears the filters, so the filters from before an import go back after the read
            isolated = false;
            E<UIElement>("IsolateBtn").Visibility = Visibility.Collapsed;
            restoreAfterRead = beforeIsolate;
            beforeIsolate = null;
            UpdateEditBar();
            var parts = new List<string> { data.Written + " change" + (data.Written == 1 ? "" : "s") + " written" };
            if (data.Locked.Count > 0) parts.Add(data.Locked.Count + " skipped, owned by somebody else");
            if (data.Problems.Count > 0) parts.Add(data.Problems.Count + " would not take");
            SetStatus(string.Join(". ", parts) + ".");
            if (data.Problems.Count > 0 || data.Locked.Count > 0)
            {
                var lines = data.Problems.Take(30).Select(p => "  " + p.Key + "  -  " + p.Value).ToList();
                if (data.Locked.Count > 0)
                {
                    lines.Add("");
                    lines.Add("Owned by another user, so left alone:");
                    lines.AddRange(data.Locked.Take(30).Select(id => "  element " + id));
                }
                FvUi.Prompt(Window, palette, "Some changes were not written", data.Written + " went in. These did not:\n\n" + string.Join("\n", lines), "Close",
                            null, "orange");
            }
            // read the model back, so the list shows what is actually there rather than what was asked for
            RequestRead();
        }

        // ---------------- batch rename

        /// <summary>The picked rows that can be renamed: a family row renames the family, a type row the type.</summary>
        private List<FvRow> RenameTargets()
        {
            var found = new List<FvRow>();
            var seen = new HashSet<string>();
            foreach (FvRow row in SelectedRows())
            {
                string key = EditKey(row, FvModel.KeyName);
                if (key == null || !seen.Add(key)) continue;
                found.Add(row);
            }
            return found;
        }

        /// <summary>The names already taken, so a clash is caught in the preview rather than by Revit halfway through writing.</summary>
        private Dictionary<string, HashSet<string>> NamesInUse()
        {
            var taken = new Dictionary<string, HashSet<string>>();
            Func<string, HashSet<string>> slot = key =>
            {
                HashSet<string> set;
                if (!taken.TryGetValue(key, out set)) taken[key] = set = new HashSet<string>();
                return set;
            };
            foreach (FvRow parent in families)
            {
                slot(FvBatch.TakenKey("family", parent.Category)).Add(parent.FamilyName);
                HashSet<string> types = slot(FvBatch.TakenKey("type", parent.FamilyName));
                foreach (FvRow child in parent.Children) types.Add(child.TypeName);
            }
            return taken;
        }

        private HashSet<string> TypeParameters()
        {
            if (typeParams != null) return typeParams;
            typeParams = result != null ? new HashSet<string>(result.TypeLevel) : new HashSet<string>();
            return typeParams;
        }

        /// <summary>A family line only offers its name; a type line its name and its type parameters, the instance ones shown and locked.</summary>
        private bool BatchCanEdit(FvRow row, string columnKey, bool familyOnly)
        {
            if (row.Kind == FvModel.FamilyRow) return columnKey == FvBatch.NameKey;
            if (familyOnly) return false;
            if (columnKey == FvBatch.NameKey) return true;
            return TypeParameters().Contains(columnKey);
        }

        /// <summary>
        /// What is picked decides what the window is for: families only renames families; any type makes it about types, their names and
        /// parameters, with their families alongside for grouping.
        /// </summary>
        private void OpenBatchRename()
        {
            List<FvRow> picked = RenameTargets();
            if (picked.Count == 0)
            {
                SetStatus("Pick one or more families or types to rename.");
                return;
            }
            List<FvRow> types = picked.Where(r => r.Kind != FvModel.FamilyRow).ToList();
            bool familyOnly = types.Count == 0;
            var keys = new List<string> { FvBatch.NameKey };
            var headings = new Dictionary<string, string> { { FvBatch.NameKey, "Name" } };
            if (!familyOnly)
            {
                foreach (FvColumn column in columns)
                {
                    if (column.Kind != "param" || string.IsNullOrEmpty(column.Key)) continue;
                    keys.Add(column.Key);
                    headings[column.Key] = string.IsNullOrEmpty(column.Title) ? column.Key : column.Title;
                }
            }
            var wanted = new List<FvRow>(picked);
            if (!familyOnly)
            {
                var seen = new HashSet<long>();
                foreach (FvRow row in types)
                {
                    FvRow parent = row.Parent;
                    if (parent == null || parent.FamilyId == 0 || !seen.Add(parent.FamilyId)) continue;
                    if (!wanted.Contains(parent)) wanted.Add(parent);
                }
            }
            var lines = new List<FvBatchLine>();
            var byKey = new Dictionary<string, FvRow>();
            foreach (FvRow row in wanted)
            {
                string key = EditKey(row, FvModel.KeyName);
                if (key == null) continue;
                string[] parts = SplitKey(key);
                string kind = parts[0];
                long id = long.Parse(parts[1], CultureInfo.InvariantCulture);
                string group = kind == "family" ? row.Category : row.FamilyName;
                var values = new Dictionary<string, string>();
                var editable = new List<string>();
                foreach (string columnKey in keys)
                {
                    string real = columnKey == FvBatch.NameKey ? FvModel.KeyName : columnKey;
                    string staged = Staged(row, real);
                    if (staged != null) values[columnKey] = staged;
                    else if (columnKey == FvBatch.NameKey) values[columnKey] = row.Label;
                    else
                    {
                        string text = row.Cell(columnKey) ?? "";
                        values[columnKey] = text == FvCore.Varies ? "" : text;
                    }
                    if (BatchCanEdit(row, columnKey, familyOnly)) editable.Add(columnKey);
                }
                lines.Add(new FvBatchLine(kind, id, group, values, editable));
                byKey[Target(kind, id)] = row;
            }
            List<FvBatchResult> chosen = FvBatchWindow.Open(Window, uiapp.MainWindowHandle, Settings, palette, lines, keys, headings, NamesInUse());
            if (chosen == null)
            {
                SetStatus("Batch rename cancelled. Nothing was staged.");
                return;
            }
            int count = 0;
            foreach (FvBatchResult one in chosen)
            {
                FvRow row;
                if (!byKey.TryGetValue(Target(one.Line.Kind, one.Line.ElementId), out row)) continue;
                string realKey = one.Key == FvBatch.NameKey ? FvModel.KeyName : one.Key;
                string key = EditKey(row, realKey);
                if (key == null) continue;
                string original = realKey == FvModel.KeyName ? row.Label : row.Cell(realKey) ?? "";
                if (one.Value == original)
                {
                    pending.Remove(key);
                    stagedFrom.Remove(key);
                    continue;
                }
                pending[key] = one.Value;
                stagedFrom[key] = "batch";
                count++;
            }
            RefreshCells();
            UpdateEditBar();
            SetStatus(count + " change" + (count == 1 ? "" : "s") + " staged from the batch rename, shown in green. Nothing is written until Apply.");
        }

        // ---------------- the right click menu on a row

        private void OnGridRightClick(object sender, MouseButtonEventArgs args)
        {
            try
            {
                var source = args.OriginalSource as DependencyObject;
                FvRow row = RowUnder(source);
                FvColumn column = ColumnUnder(source);
                if (row != null && row.IsHeading)
                {
                    HeadingMenu(row);
                    args.Handled = true;
                    return;
                }
                if (row == null || column == null) return;
                var menu = FvGrid.Styled(new ContextMenu(), "ThemedContextMenu");
                Action<string, bool, Action> item = (text, enabled, handler) =>
                {
                    var entry = FvGrid.Styled(new MenuItem(), "ThemedMenuItem");
                    entry.Header = text;
                    entry.IsEnabled = enabled;
                    if (enabled && handler != null) entry.Click += (s, a) => Guard(handler, text);
                    menu.Items.Add(entry);
                };
                bool editable = CanEdit(row, column);
                Action editIt = () =>
                {
                    if (column.Key == FvModel.WorksetKey) BeginWorksetEdit(row, column, source);
                    else BeginEdit(row, column, source);
                };
                item(column.Key == FvModel.KeyName ? "Rename..." : "Edit value...", editable, editIt);
                if (!editable)
                {
                    string reason = "read from the model, not typed into it";
                    if (row.Kind == FvModel.FamilyRow && column.Key != FvModel.KeyName) reason = "a family line has no single element behind it";
                    else if (row.Kind == FvModel.FamilyRow && row.IsSystem) reason = "a system family has no family element to rename";
                    item("(" + reason + ")", false, null);
                }
                item("Clear staged change", Staged(row, column.Key) != null, () => ClearEdit(row, column));
                item("Place instance in the active view", CanPlace(row), () => PlaceRow(row));
                List<FvRow> picked = RenameTargets();
                string text0 = picked.Count > 0 ? "Batch rename " + picked.Count + " item" + (picked.Count == 1 ? "" : "s") : "Batch rename";
                item(text0, picked.Count > 0, OpenQuickRename);
                item("Batch rename editor (cells and parameters)...", picked.Count > 0, OpenBatchRename);
                menu.PlacementTarget = TheGrid;
                menu.IsOpen = true;
                args.Handled = true;
            }
            catch (Exception error)
            {
                FvCore.Log("right click failed:\n" + error);
            }
        }

        private FvRow RowUnder(DependencyObject source)
        {
            var container = FvUi.Ancestor(source, typeof(DataGridRow), null) as DataGridRow;
            return container != null ? container.Item as FvRow : null;
        }

        // ---------------- fold

        /// <summary>Expand all: every category, every family and its types.</summary>
        private void OnFold()
        {
            SetAllCategories(true);
            foreach (FvRow parent in families) parent.Open = true;
            Rebuild();
            SetStatus("Everything is open. Collapse folds the types away; press it again to close the categories.");
        }

        /// <summary>Collapse in two steps: the types under the families first, then the categories.</summary>
        private void OnCollapse()
        {
            if (shown.Any(p => p.Open) || families.Any(p => p.Open))
            {
                foreach (FvRow parent in families) parent.Open = false;
                foreach (FvRow parent in shown) parent.Open = false;
                // an Expand all is taken back to the categories each opened by hand
                Rebuild();
                SetStatus("Types folded away. Press Collapse again to close the categories.");
                return;
            }
            SetAllCategories(false);
            Rebuild();
            SetStatus("Categories closed.");
        }

        private void PaintFold()
        {
        }

        // ---------------- quick batch rename on the toolbar

        /// <summary>The button greys out with nothing to rename and lights green the moment names are picked.</summary>
        private void ArmRename()
        {
            int count;
            try
            {
                count = RenameTargets().Count;
            }
            catch (Exception)
            {
                count = 0;
            }
            var toggle = E<ToggleButton>("RenameToggle");
            var popup = E<Popup>("RenamePopup");
            try
            {
                toggle.IsEnabled = count > 0;
                toggle.Tag = count > 0 ? "armed" : null;
                toggle.ToolTip = count > 0
                    ? "Batch rename the " + count + " picked name" + (count == 1 ? "" : "s")
                    : "Batch rename - pick families or types in the list first";
            }
            catch (Exception)
            {
            }
            if (count == 0 && popup != null) popup.IsOpen = false;
            else if (popup != null && popup.IsOpen) QuickPreview();
        }

        /// <summary>From the right click menu, which is still closing: the popup opens on the next pass of the dispatcher.</summary>
        private void OpenQuickRename()
        {
            if (RenameTargets().Count == 0)
            {
                SetStatus("Pick one or more families or types to rename.");
                return;
            }
            Action show = () =>
            {
                try
                {
                    E<ToggleButton>("RenameToggle").IsChecked = true;
                    E<Popup>("RenamePopup").IsOpen = true;
                    QuickPreview();
                    E<TextBox>("QuickFind").Focus();
                }
                catch (Exception error)
                {
                    FvCore.Log("quick rename: " + error);
                }
            };
            try
            {
                body.Dispatcher.BeginInvoke(DispatcherPriority.Background, show);
            }
            catch (Exception)
            {
                show();
            }
        }

        private void OnRenameToggle()
        {
            if (Reopened("RenameToggle", "RenamePopup")) return;
            bool opening = E<ToggleButton>("RenameToggle").IsChecked == true;
            if (opening) PlaceAway(E<Popup>("RenamePopup"), E<FrameworkElement>("RenameToggle"));
            E<Popup>("RenamePopup").IsOpen = opening;
            if (!opening) return;
            QuickPreview();
            try
            {
                E<TextBox>("QuickFind").Focus();
            }
            catch (Exception)
            {
            }
        }

        private void OnQuickChanged()
        {
            QuickPreview();
        }

        private FvQuickPlan QuickPlan(out Dictionary<FvBatchLine, FvRow> byLine)
        {
            var lines = new List<FvBatchLine>();
            byLine = new Dictionary<FvBatchLine, FvRow>();
            foreach (FvRow row in RenameTargets())
            {
                string key = EditKey(row, FvModel.KeyName);
                if (key == null) continue;
                string[] parts = SplitKey(key);
                string group = parts[0] == "family" ? row.Category : row.FamilyName;
                string current = Staged(row, FvModel.KeyName) ?? row.Label;
                var line = new FvBatchLine(parts[0], long.Parse(parts[1], CultureInfo.InvariantCulture), group,
                                           new Dictionary<string, string> { { FvBatch.NameKey, current } }, new[] { FvBatch.NameKey });
                lines.Add(line);
                byLine[line] = row;
            }
            return FvBatch.QuickRename(lines, E<TextBox>("QuickFind").Text ?? "", E<TextBox>("QuickReplace").Text ?? "", E<TextBox>("QuickPrefix").Text ?? "",
                                       E<TextBox>("QuickSuffix").Text ?? "", E<ToggleButton>("QuickCase").IsChecked == true, NamesInUse());
        }

        private void QuickPreview()
        {
            FvQuickPlan plan;
            try
            {
                Dictionary<FvBatchLine, FvRow> unused;
                plan = QuickPlan(out unused);
            }
            catch (Exception error)
            {
                FvCore.Log("quick rename preview: " + error);
                return;
            }
            int picked = plan.Changes.Count + plan.Refused.Count + plan.Unchanged;
            E<TextBlock>("QuickTitle").Text = "Batch rename " + picked + " picked name" + (picked == 1 ? "" : "s");
            E<TextBlock>("QuickPreview").Text = plan.Summary();
            E<TextBlock>("QuickSample").Text = plan.Changes.Count > 0 ? plan.Changes[0].Key.OldOf(FvBatch.NameKey) + "  ->  " + plan.Changes[0].Value : "";
            E<UIElement>("QuickApply").IsEnabled = plan.Changes.Count > 0;
        }

        /// <summary>Stage, never write: the new names go in green and the edit bar's Apply is still the only thing that touches the model.</summary>
        private void OnQuickApply()
        {
            FvQuickPlan plan;
            Dictionary<FvBatchLine, FvRow> byLine;
            try
            {
                plan = QuickPlan(out byLine);
            }
            catch (Exception error)
            {
                FvCore.Log("quick rename apply: " + error);
                SetStatus("Could not work out the new names - see the log.");
                return;
            }
            int staged = 0;
            foreach (var change in plan.Changes)
            {
                FvRow row;
                if (!byLine.TryGetValue(change.Key, out row)) continue;
                string key = EditKey(row, FvModel.KeyName);
                if (key == null) continue;
                if (change.Value == row.Label)
                {
                    pending.Remove(key);
                    stagedFrom.Remove(key);
                    continue;
                }
                pending[key] = change.Value;
                stagedFrom[key] = "batch";
                staged++;
            }
            FvCore.Log("quick rename staged " + staged + ", refused " + plan.Refused.Count + ", unchanged " + plan.Unchanged);
            E<Popup>("RenamePopup").IsOpen = false;
            foreach (string name in new[] { "QuickFind", "QuickReplace", "QuickPrefix", "QuickSuffix" }) E<TextBox>(name).Text = "";
            RefreshCells();
            UpdateEditBar();
            string note = staged + " new name" + (staged == 1 ? "" : "s") + " staged in green. Nothing is written until Apply.";
            if (plan.Refused.Count > 0) note += " " + plan.Refused.Count + " left alone: " + plan.Refused[0].Value + ".";
            SetStatus(note);
        }

        private void OnQuickMore()
        {
            E<Popup>("RenamePopup").IsOpen = false;
            OpenBatchRename();
        }

        // ---------------- selection, placing, selecting and isolating in Revit

        private void OnSelectionChanged()
        {
            ArmRename();
            HashSet<long> ids = SelectedTypeIds();
            List<long> elements = SelectedElementIds();
            bool has = ids.Count > 0 || elements.Count > 0;
            E<UIElement>("SelectProjectBtn").IsEnabled = has;
            E<UIElement>("SelectViewBtn").IsEnabled = has;
            // Restore View stays live with nothing picked: getting the view back must not depend on keeping a selection
            E<UIElement>("IsolateViewBtn").IsEnabled = has || viewIsolated;
            var info = E<TextBlock>("SelInfo");
            if (!has)
            {
                info.Text = "Pick a family, a type or an element to light up the buttons below.";
                return;
            }
            if (elements.Count > 0)
            {
                info.Text = elements.Count + " element" + (elements.Count == 1 ? "" : "s") + " picked. The buttons act on those, not on every instance of their types.";
                return;
            }
            int total = rows.Where(r => r.Kind != FvModel.FamilyRow && r.Kind != FvModel.GroupRow && r.Kind != FvModel.InstanceRow && ids.Contains(r.TypeId))
                            .Sum(r => r.Count);
            info.Text = ids.Count + " types picked, " + total + " elements between them.";
        }

        /// <summary>A type row from a loadable family carries a place button; a system type has nothing to place, a family line is not one type.</summary>
        public bool CanPlace(FvRow row)
        {
            if (row == null || row.Kind == FvModel.FamilyRow || row.IsSystem) return false;
            return row.TypeId != 0;
        }

        private void PlaceRow(FvRow row)
        {
            if (!CanPlace(row)) return;
            if (pending.Count > 0 &&
                !FvUi.Prompt(Window, palette, "There are staged changes",
                             "Placing hands you over to Revit's placement command. The changes staged here are not written and will still be waiting when you " +
                             "come back.\n\nCarry on?", "Place anyway", "Cancel", "orange"))
                return;
            SetStatus("Starting Revit's placement command...");
            Raise(new FvJob { Kind = "place", TypeId = row.TypeId, Done = o => OnPlaceDone((Dictionary<string, object>)o) });
        }

        private void OnPlaceDone(Dictionary<string, object> data)
        {
            string name = (Convert.ToString(data["family"]) + " : " + Convert.ToString(data["name"])).Trim(' ', ':');
            SetStatus("Placing " + name + ". Revit has the mouse now - click in the view to place it, and Escape when you are done.");
        }

        /// <summary>The types behind whatever is picked: a family gives its types, a heading the types under it, an element its type.</summary>
        private HashSet<long> SelectedTypeIds()
        {
            var ids = new HashSet<long>();
            foreach (FvRow row in SelectedRows())
            {
                if (row.Kind == FvModel.FamilyRow)
                    foreach (FvRow child in row.Children) ids.Add(child.TypeId);
                else if (row.Kind == FvModel.GroupRow)
                {
                    foreach (FvRow child in row.Children)
                        if (child.TypeId != 0) ids.Add(child.TypeId);
                }
                else if (row.TypeId != 0) ids.Add(row.TypeId);
            }
            return ids;
        }

        /// <summary>The elements picked in their own right; a group heading counts as every element under it.</summary>
        private List<long> SelectedElementIds()
        {
            var found = new List<long>();
            var seen = new HashSet<long>();
            foreach (FvRow row in SelectedRows())
            {
                IEnumerable<FvRow> list;
                if (row.Kind == FvModel.InstanceRow) list = new[] { row };
                else if (row.Kind == FvModel.GroupRow) list = row.Children.Where(c => c.Kind == FvModel.InstanceRow);
                else continue;
                foreach (FvRow one in list)
                    if (one.ElementId != 0 && seen.Add(one.ElementId)) found.Add(one.ElementId);
            }
            return found;
        }

        private void OnIsolateView()
        {
            if (viewIsolated)
            {
                SetStatus("Putting the view back...");
                Raise(new FvJob { Kind = "restore_view", Done = o => OnRestoreViewDone((Dictionary<string, object>)o) });
                return;
            }
            List<long> elements = SelectedElementIds();
            HashSet<long> ids = SelectedTypeIds();
            if (ids.Count == 0 && elements.Count == 0) return;
            SetStatus("Zooming to them and isolating the view...");
            Raise(new FvJob
            {
                Kind = "isolate", ElementIds = elements, TypeIds = ids.ToList(), IgnoreNested = FvCore.AsBool(Settings, "ignore_nested"), PhaseId = phaseId,
                PhaseMode = FvCore.Get(Settings, "phase_mode"), Done = o => OnIsolateDone((Dictionary<string, object>)o),
            });
        }

        private static string ViewNameOf(Dictionary<string, object> data)
        {
            object value;
            string name = data.TryGetValue("view_name", out value) ? Convert.ToString(value) : "";
            return string.IsNullOrEmpty(name) ? "the active view" : name;
        }

        private void OnIsolateDone(Dictionary<string, object> data)
        {
            int count = Convert.ToInt32(data["count"]);
            if (count == 0)
            {
                SetStatus("None of the picked types have anything in " + ViewNameOf(data) + ", so there was nothing to isolate.");
                return;
            }
            viewIsolated = true;
            PaintIsolateButton();
            SetStatus(count + " element" + (count == 1 ? "" : "s") + " isolated in " + ViewNameOf(data) + ". Restore View puts everything back.");
        }

        private void OnRestoreViewDone(Dictionary<string, object> data)
        {
            viewIsolated = false;
            PaintIsolateButton();
            OnSelectionChanged();
            SetStatus("Temporary Hide/Isolate reset on " + ViewNameOf(data) + ".");
        }

        /// <summary>One button, two jobs, and it says which one it is on.</summary>
        private void PaintIsolateButton()
        {
            try
            {
                var button = E<Button>("IsolateViewBtn");
                if (viewIsolated)
                {
                    button.Content = "Restore View";
                    button.ToolTip = "Reset Temporary Hide/Isolate on the active view";
                    button.SetResourceReference(FrameworkElement.StyleProperty, "BtnDanger");
                }
                else
                {
                    button.Content = body.ActualWidth > 0 && body.ActualWidth < 560 ? "Isolate" : "Isolate in View";
                    button.ToolTip = "Zoom to these elements in the active view, then isolate them";
                    button.SetResourceReference(FrameworkElement.StyleProperty, "BtnGhost");
                }
            }
            catch (Exception)
            {
            }
        }

        private void OnSelect(string where)
        {
            List<long> elements = SelectedElementIds();
            HashSet<long> ids = SelectedTypeIds();
            if (ids.Count == 0 && elements.Count == 0) return;
            SetStatus("Selecting...");
            Raise(new FvJob
            {
                Kind = "select", ElementIds = elements, TypeIds = ids.ToList(), Scope = where, IgnoreNested = FvCore.AsBool(Settings, "ignore_nested"),
                PhaseId = phaseId, PhaseMode = FvCore.Get(Settings, "phase_mode"), Zoom = FvCore.AsBool(Settings, "zoom_after_select"),
                Done = o => OnSelectDone((Dictionary<string, object>)o),
            });
        }

        private void OnSelectDone(Dictionary<string, object> data)
        {
            int count = Convert.ToInt32(data["count"]);
            string where = "the whole project";
            if (Convert.ToString(data["scope"]) == "view")
            {
                where = "the active view";
                string view = Convert.ToString(data["view_name"]);
                if (!string.IsNullOrEmpty(view)) where += " (" + view + ")";
            }
            // elements picked in their own right: the scope did not decide what was selected
            if (Convert.ToBoolean(data["picked"])) where = "the model";
            string message = count > 0
                ? count + " elements selected in " + where + "."
                : "Nothing to select: no instances of those types in " + where + " under the current phase filter.";
            SetStatus(message);
            string mode = FvCore.Get(Settings, "show_results");
            if (mode == "always" || (mode == "auto" && count == 0))
                FvUi.Prompt(Window, palette, "Select all instances", message, "Close", null, count == 0 ? "orange" : "blue");
        }

        // ---------------- Excel

        /// <summary>Out as a real .xlsx, so it can be edited and read back in (a CSV loses a type mark of "007" the moment Excel opens it).</summary>
        private void OnExport()
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Excel workbook|*.xlsx", FileName = (string.IsNullOrEmpty(docTitle) ? "Family Viewer" : docTitle) + " - families.xlsx",
            };
            bool answer;
            try
            {
                answer = dialog.ShowDialog() == true;
            }
            catch (Exception)
            {
                answer = false;
            }
            if (!answer) return;
            int count;
            try
            {
                count = WriteWorkbook(dialog.FileName);
            }
            catch (Exception error)
            {
                FvUi.Prompt(Window, palette, "The list was not written", error.ToString(), "Close", null, "orange");
                return;
            }
            SetStatus(count + " rows written to " + dialog.FileName + ". Edit the orange cells, then Import to bring them back.");
            if (FvUi.Prompt(Window, palette, "Workbook written",
                            count + " rows written to\n" + dialog.FileName + "\n\nOrange cells can be edited and brought back in with Import. Open the folder?",
                            "Open folder", "Not now", "green"))
                FvUi.OpenFolder(dialog.FileName);
        }

        /// <summary>Every row, including any past the ones the table draws: the run is never silently truncated.</summary>
        private int WriteWorkbook(string path)
        {
            var headings = new List<string>
            {
                FvExcel.IdHead, FvExcel.KindHead, FvExcel.FamilyHead, FvExcel.TypeHead, FvExcel.CategoryHead, FvExcel.CountHead,
            };
            List<string> names = columns.Where(c => c.Kind == "param" && !string.IsNullOrEmpty(c.Key)).Select(c => c.Key).ToList();
            headings.AddRange(names);
            var list = new List<IList<string>>();
            foreach (FvRow parent in shown)
            {
                var row = new List<string>
                {
                    parent.FamilyId.ToString(CultureInfo.InvariantCulture), "family", parent.FamilyName, "", parent.Category,
                    parent.Count.ToString(CultureInfo.InvariantCulture),
                };
                row.AddRange(names.Select(parent.Cell));
                list.Add(row);
                foreach (FvRow child in parent.Children)
                {
                    var line = new List<string>
                    {
                        child.TypeId.ToString(CultureInfo.InvariantCulture), "type", child.FamilyName, child.TypeName, child.Category,
                        child.Count.ToString(CultureInfo.InvariantCulture),
                    };
                    line.AddRange(names.Select(child.Cell));
                    list.Add(line);
                }
            }
            var notes = new List<string> { "Exported from " + (string.IsNullOrEmpty(docTitle) ? "the model" : docTitle) + "." };
            if (scope == FvModel.ScopeView) notes.Add("Scope: the active view" + (viewName.Length > 0 ? " (" + viewName + ")" : "") + ".");
            else if (scope == FvModel.ScopeAll) notes.Add("Scope: every family, placed or not.");
            FvExcel.Write(path, headings, list, "RevoBIM Family Viewer - families and types", notes);
            return list.Count;
        }

        /// <summary>Read an export back and stage what changed. Nothing is written here: Apply is still the only thing that touches the model.</summary>
        private void OnImport()
        {
            if (result == null) return;
            var dialog = new OpenFileDialog { Filter = "Excel workbook|*.xlsx" };
            bool answer;
            try
            {
                answer = dialog.ShowDialog() == true;
            }
            catch (Exception)
            {
                answer = false;
            }
            if (!answer) return;
            List<string> headings;
            List<List<string>> sheet;
            try
            {
                FvExcel.Read(dialog.FileName, out headings, out sheet);
            }
            catch (Exception error)
            {
                FvUi.Prompt(Window, palette, "That workbook could not be read", error.ToString(), "Close", null, "orange");
                return;
            }
            StageFromWorkbook(headings, sheet, dialog.FileName);
        }

        /// <summary>Stage what a workbook changes, in teal, and isolate the list to it. Nothing is written here.</summary>
        private void StageFromWorkbook(List<string> headings, List<List<string>> sheet, string path)
        {
            if (headings == null || headings.Count == 0 || !headings.Contains(FvExcel.IdHead))
            {
                FvUi.Prompt(Window, palette, "That is not a Family Viewer export",
                            "The first sheet has no \"" + FvExcel.IdHead + "\" column, so there is no way to tell which element each row belongs to.\n\n" +
                            "Export the list again, edit that file, and import it back.", "Close", null, "orange");
                return;
            }
            FvExcel.ImportPlan plan = FvExcel.PlanImport(headings, sheet, KnownRows(), EditKey);
            foreach (FvExcel.Change change in plan.Changes)
            {
                pending[change.Key] = change.Value;
                stagedFrom[change.Key] = "import";
            }
            UpdateEditBar();
            if (plan.Changes.Count > 0) IsolateChanges();
            else RefreshCells();
            SetStatus(plan.Changes.Count + " change" + (plan.Changes.Count == 1 ? "" : "s") + " staged from the workbook across " + plan.Families.Count + " famil" +
                      (plan.Families.Count == 1 ? "y" : "ies") + ", " + plan.Unchanged + " rows unchanged, " + plan.Failed +
                      " not imported. Nothing is written until Apply.");
            lastImport = FvExcel.Summary(plan, path);
            FvCore.Log("import: " + plan.RowsRead + " rows, " + plan.Changes.Count + " changes staged, " + plan.Unchanged + " unchanged, " + plan.Failed +
                       " not imported, from " + path + "\n  headings: " + string.Join(", ", headings));
            FvUi.Prompt(Window, palette, "Workbook imported", lastImport, "Close", null, plan.Failed > 0 ? "orange" : "green");
        }

        /// <summary>Every row an export could have come from, from the whole read: a row a filter hides is still importable.</summary>
        private Dictionary<string, FvRow> KnownRows()
        {
            var known = new Dictionary<string, FvRow>();
            foreach (FvRow parent in families)
            {
                known[Target("family", parent.FamilyId)] = parent;
                foreach (FvRow child in parent.Children) known[Target("type", child.TypeId)] = child;
            }
            foreach (FvRow row in AllInstanceRows()) known[Target("instance", row.ElementId)] = row;
            return known;
        }

        // ---------------- theme and settings

        private void OnThemeClick()
        {
            palette = FvUi.Other(palette);
            Settings["theme"] = palette;
            FvCore.SaveSettings(Settings);
            RepaintTheme();
            RefreshCells();
        }

        private void OnSettingsClick()
        {
            if (!FvSettingsWindow.Open(Window, Settings, phases, palette)) return;
            palette = FvUi.Resolve(FvCore.Get(Settings, "theme"), FvUi.RevitCanvas());
            RepaintTheme();
            ApplyScale();
            PaintImagesToggle();
            try
            {
                settle.Interval = TimeSpan.FromMilliseconds(FvCore.AsInt(Settings, "settle_ms", 200, 10000));
            }
            catch (Exception)
            {
            }
            previews.Clear();
            RequestLists();
        }

        private void RepaintTheme()
        {
            FvUi.SetTheme(themeHost, palette);
            // the washes differ between the palettes, so they are worked out again
            tints.Clear();
            shadeCache.Clear();
            BuildDisciplineBar();
            PaintScope();
            PaintDebug();
            string label = FvUi.Other(palette);
            label = char.ToUpperInvariant(label[0]) + label.Substring(1);
            foreach (string name in new[] { "ThemeChip", "DockThemeChip" })
            {
                var chip = E<ContentControl>(name);
                if (chip != null) chip.Content = label;
            }
        }

        // ---------------- docking

        private void SetDockChips(string side)
        {
            var left = E<ToggleButton>("DockLeftChip");
            if (left == null) return;
            left.IsChecked = side == "left";
            E<ToggleButton>("DockRightChip").IsChecked = side == "right";
            E<ToggleButton>("DockFloatChip").IsChecked = side != "left" && side != "right";
        }

        private void DockStateChanged(string side, bool full)
        {
            SetDockChips(side);
            Settings["dock_side"] = side;
            FvCore.SaveSettings(Settings);
        }

        private void OnDock(string side)
        {
            if (chrome == null) return;
            if (side == "left" || side == "right") chrome.Dock(side);
            else
            {
                chrome.Undock();
                SetDockChips("float");
            }
        }

        /// <summary>Move into Revit's own dockable pane, or say plainly why there is none to move into.</summary>
        private void OnDockPane()
        {
            if (OnMoveToPane == null)
            {
                FvUi.Prompt(Window, palette, "The Revit pane is not registered yet",
                            "Revit only lets an add-in create a dockable pane while it is starting up, so the pane is there from the next time Revit " +
                            "starts.\n\nRestart Revit and press Revit pane again.\n\nUntil then the Left and Right chips snap the window to the edge of Revit, " +
                            "which is close but is not a real pane.", "Close", null, "orange");
                return;
            }
            OnMoveToPane();
        }

        // ---------------- busy, refresh and the model watch

        /// <summary>
        /// While a job runs the body and the header's other controls go deaf: a click landing mid-run has torn a callback away from an open
        /// job before. The shrink button stays live.
        /// </summary>
        private void SetBusy(bool on)
        {
            try
            {
                var progress = E<ProgressBar>("Progress");
                progress.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                progress.IsIndeterminate = on;
            }
            catch (Exception)
            {
            }
            var targets = new List<UIElement> { body };
            foreach (string name in new[] { "ThemeChip", "SettingsChip", "DockChips", "DockPaneBtn", "DockThemeChip", "DockSettingsChip" })
                targets.Add(E<UIElement>(name));
            foreach (UIElement target in targets)
            {
                if (target == null) continue;
                try
                {
                    target.IsHitTestVisible = !on;
                }
                catch (Exception)
                {
                }
            }
            if (drawer != null) drawer.Busy = on;
        }

        /// <summary>The refresh icon grows an orange dot the moment the model moves on.</summary>
        private void MarkRefresh(bool isDirty)
        {
            try
            {
                E<UIElement>("RefreshDot").Visibility = isDirty ? Visibility.Visible : Visibility.Collapsed;
                E<Path>("RefreshGlyph").SetResourceReference(System.Windows.Shapes.Shape.FillProperty, isDirty ? "AccentOrange" : "FgMuted");
                E<FrameworkElement>("RefreshBtn").ToolTip = isDirty ? "The model has changed - re-read it  (F5)" : "Re-read the model  (F5)";
            }
            catch (Exception)
            {
            }
        }

        private void OnRefresh()
        {
            RequestLists();
        }

#if !REVIT2023
        /// <summary>Only matters where Windows will not say light or dark: then Revit's canvas is followed (Revit 2024 and later raise ThemeChanged).</summary>
        private void OnRevitThemeChanged(object sender, ThemeChangedEventArgs args)
        {
            FollowTheme();
        }
#endif

        /// <summary>Stops watching the Windows light / dark setting; null when not watching.</summary>
        private IDisposable systemThemeWatch;

        /// <summary>Follow the Windows light / dark setting while open, when following is the setting.</summary>
        private void FollowTheme()
        {
            if (Closed) return;
            if (FvCore.Get(Settings, "theme") != FvUi.Follow) return;
            string wanted = FvUi.Resolve(FvUi.Follow, FvUi.RevitCanvas());
            if (wanted == palette) return;
            palette = wanted;
            RepaintTheme();
            RefreshCells();
        }

        /// <summary>Sets a flag only: DocumentChanged must not read the document.</summary>
        private void OnDocumentChanged(object sender, DocumentChangedEventArgs args)
        {
            if (Closed) return;
            dirty = true;
            if (FvCore.AsBool(Settings, "watch_model"))
            {
                try
                {
                    settle.Stop();
                    settle.Start();
                }
                catch (Exception)
                {
                }
            }
            else MarkRefresh(true);
        }

        private void SettleTick()
        {
            try
            {
                settle.Stop();
            }
            catch (Exception)
            {
            }
            if (Closed || busy) return;
            if (FvCore.AsBool(Settings, "watch_model") && dirty) RequestRead();
        }

        // ---------------- keys and closing

        private void OnKey(object sender, KeyEventArgs args)
        {
            if (args.Key == Key.F5)
            {
                Guard(OnRefresh, "refresh");
                args.Handled = true;
            }
            else if (args.Key == Key.F11 && chrome != null)
            {
                chrome.ToggleFull();
                args.Handled = true;
            }
            else if (args.Key == Key.Escape && chrome != null && chrome.Full)
            {
                chrome.ToggleFull(false);
                args.Handled = true;
            }
        }

        private void OnClosed()
        {
            Closed = true;
            try
            {
                uiapp.ViewActivated -= OnViewActivated;
            }
            catch (Exception)
            {
            }
            try
            {
                if (detailsWindow != null) detailsWindow.Close();
            }
            catch (Exception)
            {
            }
            foreach (DispatcherTimer timer in new[] { previewTimer, debounce, settle, saveTimer })
            {
                try
                {
                    if (timer != null) timer.Stop();
                }
                catch (Exception)
                {
                }
            }
            try
            {
                if (chrome != null) chrome.Close();
            }
            catch (Exception)
            {
            }
            try
            {
                uiapp.Application.DocumentChanged -= OnDocumentChanged;
            }
            catch (Exception)
            {
            }
#if !REVIT2023
            try
            {
                uiapp.ThemeChanged -= OnRevitThemeChanged;
            }
            catch (Exception)
            {
            }
#endif
            try
            {
                if (systemThemeWatch != null) systemThemeWatch.Dispose();
                systemThemeWatch = null;
            }
            catch (Exception)
            {
            }
            FvCore.SaveSettings(Settings);
            if (ReferenceEquals(Current, this)) Current = null;
        }
    }
}
