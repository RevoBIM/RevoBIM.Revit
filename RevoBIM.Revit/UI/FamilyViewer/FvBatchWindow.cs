using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.Helpers;
using RevoBIM.Tools.FamilyViewer;

using Border = System.Windows.Controls.Border;
using CheckBox = System.Windows.Controls.CheckBox;
using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.FamilyViewer
{
    /// <summary>
    /// One picked row of the batch rename: what each column holds now and what it would become (Line in fv_batch_window.py). A family
    /// line is there for grouping and only its name can be edited; anything that lives on the instance is shown and locked.
    /// </summary>
    public sealed class FvBatchLine
    {
        public readonly string Kind;
        public readonly long ElementId;
        public readonly string Family;
        public readonly Dictionary<string, string> Values;
        public Dictionary<string, string> New;
        public Dictionary<string, string> State = new Dictionary<string, string>();
        public Dictionary<string, string> Note = new Dictionary<string, string>();
        /// <summary>A value typed straight into the cell: it wins over the tools and survives them being retyped.</summary>
        public Dictionary<string, string> Typed = new Dictionary<string, string>();
        private readonly HashSet<string> editable;

        public FvBatchLine(string kind, long elementId, string family, Dictionary<string, string> values, IEnumerable<string> editable = null)
        {
            Kind = kind;
            ElementId = elementId;
            Family = family;
            Values = new Dictionary<string, string>(values);
            New = new Dictionary<string, string>(values);
            this.editable = new HashSet<string>(editable ?? values.Keys);
        }

        public bool CanEdit(string key)
        {
            return editable.Contains(key);
        }

        public string OldOf(string key)
        {
            string value;
            return Values.TryGetValue(key, out value) ? value ?? "" : "";
        }

        public string NewOf(string key)
        {
            string value;
            return New.TryGetValue(key, out value) ? value ?? "" : "";
        }

        public string StateOf(string key)
        {
            string value;
            return State.TryGetValue(key, out value) ? value : FvBatch.Unchanged;
        }

        public string NoteOf(string key)
        {
            string value;
            return Note.TryGetValue(key, out value) ? value : "";
        }

        /// <summary>The cells that would actually be staged; a locked cell never is.</summary>
        public List<string> Changes()
        {
            return New.Keys.Where(k => StateOf(k) == FvBatch.Ok && CanEdit(k)).ToList();
        }
    }

    /// <summary>What the toolbar's quick rename would do to the picked names (QuickPlan).</summary>
    public sealed class FvQuickPlan
    {
        public readonly List<KeyValuePair<FvBatchLine, string>> Changes = new List<KeyValuePair<FvBatchLine, string>>();
        public readonly List<KeyValuePair<FvBatchLine, string>> Refused = new List<KeyValuePair<FvBatchLine, string>>();
        public int Unchanged;

        public string Summary()
        {
            if (Changes.Count == 0 && Refused.Count == 0)
            {
                if (Unchanged > 0) return "Nothing to change yet - " + Unchanged + " name" + (Unchanged == 1 ? "" : "s") + " picked.";
                return "Pick families or types in the list first.";
            }
            var parts = new List<string> { Changes.Count + " name" + (Changes.Count == 1 ? "" : "s") + " will change" };
            if (Unchanged > 0) parts.Add(Unchanged + " unchanged");
            if (Refused.Count > 0) parts.Add(Refused.Count + " refused (" + Refused[0].Value + ")");
            return string.Join(", ", parts) + ".";
        }
    }

    /// <summary>The rename rules shared by the batch window and the toolbar's quick rename, so the two can never disagree.</summary>
    public static class FvBatch
    {
        public const string NameKey = "__name__";
        public const string Ok = "ok";
        public const string Unchanged = "unchanged";
        public const string Clash = "clash";
        public const string Blank = "blank";
        public const string Locked = "locked";

        /// <summary>A target cell: element id, kind and column key.</summary>
        public static string Target(long id, string kind, string key)
        {
            return id.ToString(CultureInfo.InvariantCulture) + "\u0001" + kind + "\u0001" + key;
        }

        /// <summary>Find and replace first, then the prefix, then the suffix: one order, stated on the window.</summary>
        public static string ApplyTools(string old, string find, string replace, string prefix, string suffix, bool matchCase)
        {
            string text = old ?? "";
            if (!string.IsNullOrEmpty(find)) text = matchCase ? text.Replace(find, replace ?? "") : ReplaceBlind(text, find, replace ?? "");
            if (!string.IsNullOrEmpty(prefix)) text = prefix + text;
            if (!string.IsNullOrEmpty(suffix)) text = text + suffix;
            return text;
        }

        /// <summary>Case-blind replace that keeps everything it is not replacing exactly as it was.</summary>
        public static string ReplaceBlind(string text, string find, string replace)
        {
            if (string.IsNullOrEmpty(find)) return text;
            var output = new StringBuilder();
            string lowerText = text.ToLowerInvariant(), lowerFind = find.ToLowerInvariant();
            int index = 0;
            while (true)
            {
                int found = lowerText.IndexOf(lowerFind, index, StringComparison.Ordinal);
                if (found < 0)
                {
                    output.Append(text.Substring(index));
                    break;
                }
                output.Append(text, index, found - index);
                output.Append(replace);
                index = found + lowerFind.Length;
            }
            return output.ToString();
        }

        /// <summary>What a fill downwards puts in the cells under one: a trailing number counts on, keeping its width; anything else repeats.</summary>
        public static List<string> FillValues(string start, int count)
        {
            start = start ?? "";
            Match match = Regex.Match(start, @"(\d+)\s*$");
            var made = new List<string>();
            for (int step = 1; step <= count; step++)
            {
                if (!match.Success)
                {
                    made.Add(start);
                    continue;
                }
                string digits = match.Groups[1].Value;
                System.Numerics.BigInteger number = System.Numerics.BigInteger.Parse(digits, CultureInfo.InvariantCulture) + step;
                made.Add(start.Substring(0, match.Groups[1].Index) + number.ToString(CultureInfo.InvariantCulture).PadLeft(digits.Length, '0'));
            }
            return made;
        }

        /// <summary>
        /// Every new value, with the ones that will not do flagged. targets empty means every name cell; taken maps (kind, group) to the
        /// names already used there.
        /// </summary>
        public static void Evaluate(List<FvBatchLine> lines, IList<string> keys, HashSet<string> targets, string find, string replace, string prefix,
                                    string suffix, bool matchCase, Dictionary<string, HashSet<string>> taken)
        {
            foreach (FvBatchLine line in lines)
            {
                line.New = new Dictionary<string, string>(line.Values);
                line.State = new Dictionary<string, string>();
                line.Note = new Dictionary<string, string>();
            }
            if (targets == null || targets.Count == 0)
                targets = new HashSet<string>(lines.Where(l => l.CanEdit(NameKey)).Select(l => Target(l.ElementId, l.Kind, NameKey)));
            foreach (FvBatchLine line in lines)
            {
                foreach (string key in keys)
                {
                    if (!line.CanEdit(key))
                    {
                        line.State[key] = Locked;
                        continue;
                    }
                    string typed;
                    if (line.Typed.TryGetValue(key, out typed) && typed != null)
                    {
                        line.New[key] = typed;
                        if (key == NameKey && typed.Trim().Length == 0)
                        {
                            line.State[key] = Blank;
                            line.Note[key] = "a name cannot be blank";
                        }
                        else line.State[key] = typed == line.OldOf(key) ? Unchanged : Ok;
                        continue;
                    }
                    if (!targets.Contains(Target(line.ElementId, line.Kind, key)))
                    {
                        line.State[key] = Unchanged;
                        continue;
                    }
                    string made = ApplyTools(line.OldOf(key), find, replace, prefix, suffix, matchCase);
                    line.New[key] = made;
                    if (key == NameKey && made.Trim().Length == 0)
                    {
                        line.State[key] = Blank;
                        line.Note[key] = "a name cannot be blank";
                        continue;
                    }
                    line.State[key] = made == line.OldOf(key) ? Unchanged : Ok;
                }
            }
            CheckNameClashes(lines, taken);
        }

        public static string TakenKey(string kind, string group)
        {
            return kind + "\u0001" + group;
        }

        /// <summary>Only names can clash; a parameter value is free to repeat.</summary>
        private static void CheckNameClashes(List<FvBatchLine> lines, Dictionary<string, HashSet<string>> taken)
        {
            var seen = new Dictionary<string, HashSet<string>>();
            foreach (FvBatchLine line in lines)
            {
                if (line.StateOf(NameKey) != Ok) continue;
                string key = TakenKey(line.Kind, line.Family);
                HashSet<string> already;
                var existing = taken != null && taken.TryGetValue(key, out already) ? new HashSet<string>(already) : new HashSet<string>();
                foreach (FvBatchLine other in lines)
                {
                    if (ReferenceEquals(other, line) || TakenKey(other.Kind, other.Family) != key) continue;
                    if (other.StateOf(NameKey) == Ok) existing.Remove(other.OldOf(NameKey));
                    else existing.Add(other.OldOf(NameKey));
                }
                string wanted = line.NewOf(NameKey);
                if (existing.Contains(wanted))
                {
                    line.State[NameKey] = Clash;
                    line.Note[NameKey] = "that name is already used here";
                    continue;
                }
                HashSet<string> made;
                if (!seen.TryGetValue(key, out made)) seen[key] = made = new HashSet<string>();
                if (made.Contains(wanted))
                {
                    line.State[NameKey] = Clash;
                    line.Note[NameKey] = "two rows would end up with this name";
                    continue;
                }
                made.Add(wanted);
            }
        }

        /// <summary>The toolbar's rename: the same tools and clash rules as the window, over the name of every picked line.</summary>
        public static FvQuickPlan QuickRename(List<FvBatchLine> lines, string find, string replace, string prefix, string suffix, bool matchCase,
                                              Dictionary<string, HashSet<string>> taken)
        {
            var plan = new FvQuickPlan();
            Evaluate(lines, new[] { NameKey }, new HashSet<string>(), find, replace, prefix, suffix, matchCase, taken);
            foreach (FvBatchLine line in lines)
            {
                string state = line.StateOf(NameKey);
                if (state == Ok) plan.Changes.Add(new KeyValuePair<FvBatchLine, string>(line, line.NewOf(NameKey)));
                else if (state == Clash || state == Blank)
                {
                    string note = line.NoteOf(NameKey);
                    plan.Refused.Add(new KeyValuePair<FvBatchLine, string>(line, note.Length > 0 ? note : state));
                }
                else plan.Unchanged++;
            }
            return plan;
        }
    }

    /// <summary>One staged result of the batch window: the line, the column key and the new value.</summary>
    public sealed class FvBatchResult
    {
        public FvBatchLine Line;
        public string Key, Value;
    }

    /// <summary>
    /// The batch rename window (BatchRenameWindow): the picked rows with the main window's columns; find and replace, prefix and suffix
    /// over the picked cells, typing into a cell, a fill handle and copy and paste. Apply hands the values back to be staged, never written.
    /// </summary>
    public sealed class FvBatchWindow : IValueConverter
    {
        private readonly string palette;
        private readonly List<FvBatchLine> lines;
        private readonly List<string> keys;
        private readonly Dictionary<string, string> headings;
        private readonly Dictionary<string, HashSet<string>> taken;
        private List<FvBatchResult> result;
        private readonly List<string> columnKeys = new List<string>();
        private HashSet<string> picked = new HashSet<string>();
        private bool suspend;
        private string fillAnchor;
        private string filling;
        private readonly Window window;
        private readonly TextBox findBox, replaceBox, prefixBox, suffixBox;
        private readonly CheckBox caseBox;
        private readonly DataGrid grid;
        private readonly TextBlock status;
        private readonly Button applyButton;
        private readonly ToggleButton findToggle;
        private readonly Popup findPopup;
        private readonly FvChrome chrome;

        private FvBatchWindow(Window owner, IntPtr handle, Dictionary<string, string> settings, string palette, List<FvBatchLine> lines, List<string> keys,
                              Dictionary<string, string> headings, Dictionary<string, HashSet<string>> taken)
        {
            this.palette = palette;
            this.lines = lines;
            this.keys = keys;
            this.headings = headings;
            this.taken = taken;
            window = FvUi.LoadWindow("FamilyViewerBatch.xaml", palette);
            Func<string, object> find = window.FindName;
            findBox = (TextBox)find("BatchFind");
            replaceBox = (TextBox)find("BatchReplace");
            prefixBox = (TextBox)find("BatchPrefix");
            suffixBox = (TextBox)find("BatchSuffix");
            caseBox = (CheckBox)find("BatchCase");
            grid = (DataGrid)find("BatchGrid");
            status = (TextBlock)find("BatchStatus");
            applyButton = (Button)find("BatchApply");
            ((TextBlock)find("BatchVersion")).Text = "v" + FvCore.Version;
            BuildColumns();
            foreach (TextBox box in new[] { findBox, replaceBox, prefixBox, suffixBox }) box.TextChanged += (s, a) => OnChanged();
            caseBox.Checked += (s, a) => OnChanged();
            caseBox.Unchecked += (s, a) => OnChanged();
            findToggle = (ToggleButton)find("FindToggle");
            findPopup = (Popup)find("FindPopup");
            findToggle.Click += (s, a) => findPopup.IsOpen = findToggle.IsChecked == true;
            findPopup.Closed += (s, a) => findToggle.IsChecked = false;
            ((ButtonBase)find("BatchReset")).Click += (s, a) => OnReset();
            ((ButtonBase)find("BatchClear")).Click += (s, a) => OnClearCells();
            applyButton.Click += (s, a) => OnApply();
            ((ButtonBase)find("BatchCancel")).Click += (s, a) => OnCancel();
            ((ButtonBase)find("BatchClose")).Click += (s, a) => OnCancel();
            grid.SelectedCellsChanged += (s, a) => OnCellsChanged();
            grid.MouseDoubleClick += OnCellDoubleClick;
            grid.PreviewMouseLeftButtonDown += OnGridMouseDown;
            grid.PreviewMouseLeftButtonUp += OnGridMouseUp;
            window.KeyDown += OnKey;
            // the items are set once: reassigning ItemsSource rebuilds every row and empties the selection with it
            grid.ItemsSource = new List<object>(lines);

            chrome = new FvChrome(window, handle, settings);
            chrome.WireHeader((FrameworkElement)find("BatchHeader"));
            chrome.AddGrips((Panel)find("BatchResizeLayer"));
            ((ButtonBase)find("BatchFull")).Click += (s, a) => chrome.ToggleFull();
            FvUi.OwnDialog(window, owner);
            FvUi.Drawer(window, (FrameworkElement)find("BatchHeader"), (FrameworkElement)find("BatchRoot"), find("BatchShrink") as Button,
                        find("BatchResizeLayer") as UIElement);
            Refresh();
        }

        /// <summary>Returns what to stage, or null when cancelled.</summary>
        public static List<FvBatchResult> Open(Window owner, IntPtr handle, Dictionary<string, string> settings, string palette, List<FvBatchLine> lines,
                                               List<string> keys, Dictionary<string, string> headings, Dictionary<string, HashSet<string>> taken)
        {
            var batch = new FvBatchWindow(owner, handle, settings, palette, lines, keys, headings, taken);
            try
            {
                batch.window.ShowDialog();
            }
            catch (Exception error)
            {
                FvCore.Log("batch rename window failed:\n" + error);
                return null;
            }
            finally
            {
                batch.chrome.Close();
            }
            return batch.result;
        }

        private Brush BrushOf(string key)
        {
            try
            {
                return window.Resources[key] as Brush;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void OnKey(object sender, KeyEventArgs args)
        {
            bool ctrl = RevoChrome.CtrlDown();
            if (ctrl && args.Key == Key.C)
            {
                OnCopy();
                args.Handled = true;
                return;
            }
            if (ctrl && args.Key == Key.V)
            {
                OnPaste();
                args.Handled = true;
                return;
            }
            if (args.Key == Key.F11)
            {
                chrome.ToggleFull();
                args.Handled = true;
            }
            else if (args.Key == Key.Escape && chrome.Full)
            {
                chrome.ToggleFull(false);
                args.Handled = true;
            }
        }

        // ---------------- the converter (LineConverter)

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            try
            {
                var line = value as FvBatchLine;
                string text = parameter == null ? "" : parameter.ToString();
                if (line == null) return "";
                if (text == "family") return line.Family;
                int bar = text.IndexOf('|');
                string role = text.Substring(0, bar), key = text.Substring(bar + 1);
                string state = line.StateOf(key);
                switch (role)
                {
                    case "text": return state == FvBatch.Ok ? line.NewOf(key) : line.OldOf(key);
                    case "note": return state == FvBatch.Locked ? "" : line.NoteOf(key);
                    case "fg": return BrushOf(Colour(state));
                    case "weight": return state == FvBatch.Ok ? FontWeights.SemiBold : FontWeights.Normal;
                    case "handle":
                        if (!line.CanEdit(key)) return Visibility.Collapsed;
                        return fillAnchor == FvBatch.Target(line.ElementId, line.Kind, key) ? Visibility.Visible : Visibility.Collapsed;
                }
                return "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return null;
        }

        private static string Colour(string state)
        {
            if (state == FvBatch.Ok) return "AccentGreen";
            if (state == FvBatch.Clash || state == FvBatch.Blank) return "WarnRed";
            if (state == FvBatch.Locked) return "DisabledFg";
            return "FgBody";
        }

        // ---------------- columns

        private Binding Bind(string parameter)
        {
            return new Binding(".") { Converter = this, ConverterParameter = parameter };
        }

        private FrameworkElementFactory TextFactory(string parameter, string fg, string weight)
        {
            var factory = new FrameworkElementFactory(typeof(TextBlock));
            factory.SetBinding(TextBlock.TextProperty, Bind(parameter));
            factory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            factory.SetValue(FrameworkElement.MarginProperty, new Thickness(6.0, 2.0, 6.0, 2.0));
            factory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            if (fg != null) factory.SetBinding(TextBlock.ForegroundProperty, Bind(fg));
            if (weight != null) factory.SetBinding(TextBlock.FontWeightProperty, Bind(weight));
            return factory;
        }

        /// <summary>One column; with handleKey the cell also carries the small square at its bottom right that fills downwards.</summary>
        private DataGridTemplateColumn Column(string heading, string parameter, double width, string fg = null, string weight = null, string handleKey = null)
        {
            FrameworkElementFactory tree = TextFactory(parameter, fg, weight);
            if (handleKey != null)
            {
                var root = new FrameworkElementFactory(typeof(Grid));
                root.AppendChild(tree);
                var handle = new FrameworkElementFactory(typeof(Border));
                handle.SetValue(FrameworkElement.WidthProperty, 7.0);
                handle.SetValue(FrameworkElement.HeightProperty, 7.0);
                handle.SetValue(FrameworkElement.TagProperty, "fill|" + handleKey);
                handle.SetValue(FrameworkElement.CursorProperty, Cursors.Cross);
                handle.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
                handle.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom);
                handle.SetValue(FrameworkElement.MarginProperty, new Thickness(0.0, 0.0, 1.0, 1.0));
                handle.SetValue(FrameworkElement.ToolTipProperty, "Drag down to fill");
                handle.SetResourceReference(Border.BackgroundProperty, "AccentBlue");
                handle.SetBinding(UIElement.VisibilityProperty, Bind("handle|" + handleKey));
                root.AppendChild(handle);
                tree = root;
            }
            // pixels, not stars, so the columns can be dragged wider and the grid scrolls sideways
            return new DataGridTemplateColumn
            {
                Header = heading, CellTemplate = new DataTemplate { VisualTree = tree }, Width = new DataGridLength(width, DataGridLengthUnitType.Pixel),
                MinWidth = 80.0, CanUserSort = false,
            };
        }

        private void BuildColumns()
        {
            grid.Columns.Clear();
            columnKeys.Clear();
            grid.Columns.Add(Column("Family", "family", 190.0));
            columnKeys.Add(null);
            foreach (string key in keys)
            {
                string heading;
                if (!headings.TryGetValue(key, out heading)) heading = key;
                grid.Columns.Add(Column(heading, "text|" + key, 180.0, "fg|" + key, "weight|" + key, key));
                columnKeys.Add(key);
            }
            grid.Columns.Add(Column("Note", "note|" + FvBatch.NameKey, 190.0, "fg|" + FvBatch.NameKey));
            columnKeys.Add(null);
        }

        // ---------------- the picked cells, kept in our own record: Items.Refresh empties the grid's

        private static string[] Split(string target)
        {
            return target.Split('\u0001');
        }

        private HashSet<string> ReadSelection()
        {
            var found = new HashSet<string>();
            List<DataGridCellInfo> cells;
            try
            {
                cells = grid.SelectedCells.ToList();
            }
            catch (Exception)
            {
                cells = new List<DataGridCellInfo>();
            }
            foreach (DataGridCellInfo cell in cells)
            {
                var line = cell.Item as FvBatchLine;
                if (line == null || cell.Column == null) continue;
                int index = cell.Column.DisplayIndex;
                if (index < 0 || index >= columnKeys.Count) continue;
                string key = columnKeys[index];
                if (key == null || !line.CanEdit(key)) continue;
                found.Add(FvBatch.Target(line.ElementId, line.Kind, key));
            }
            return found;
        }

        private void RestoreSelection()
        {
            if (picked.Count == 0) return;
            var columns = new Dictionary<string, int>();
            for (int i = 0; i < columnKeys.Count; i++)
                if (columnKeys[i] != null) columns[columnKeys[i]] = i;
            try
            {
                grid.SelectedCells.Clear();
            }
            catch (Exception)
            {
                return;
            }
            foreach (FvBatchLine line in lines)
            {
                foreach (string key in keys)
                {
                    if (!picked.Contains(FvBatch.Target(line.ElementId, line.Kind, key))) continue;
                    int index;
                    if (!columns.TryGetValue(key, out index) || index >= grid.Columns.Count) continue;
                    try
                    {
                        grid.SelectedCells.Add(new DataGridCellInfo(line, grid.Columns.First(c => c.DisplayIndex == index)));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        private void OnCellsChanged()
        {
            if (suspend) return;
            picked = ReadSelection();
            fillAnchor = Anchor();
            Refresh();
        }

        /// <summary>The cell the fill handle hangs off: the lowest picked cell, when the picks are all in one column.</summary>
        private string Anchor()
        {
            if (picked.Count == 0) return null;
            var columns = new HashSet<string>(picked.Select(p => Split(p)[2]));
            if (columns.Count != 1) return null;
            var order = new Dictionary<string, int>();
            for (int i = 0; i < lines.Count; i++) order[lines[i].ElementId + "\u0001" + lines[i].Kind] = i;
            string best = null;
            int bestAt = -1;
            foreach (string entry in picked)
            {
                string[] parts = Split(entry);
                int at;
                if (!order.TryGetValue(parts[0] + "\u0001" + parts[1], out at)) at = -1;
                if (at > bestAt)
                {
                    bestAt = at;
                    best = entry;
                }
            }
            return best;
        }

        private int IndexOf(string target)
        {
            string[] parts = Split(target);
            for (int i = 0; i < lines.Count; i++)
                if (lines[i].ElementId.ToString(CultureInfo.InvariantCulture) == parts[0] && lines[i].Kind == parts[1]) return i;
            return -1;
        }

        // ---------------- fill down

        private void OnGridMouseDown(object sender, MouseButtonEventArgs args)
        {
            if (FvUi.Ancestor(args.OriginalSource as DependencyObject, null, null, "fill|", 48) == null) return;
            if (fillAnchor == null) return;
            filling = fillAnchor;
            try
            {
                grid.CaptureMouse();
            }
            catch (Exception)
            {
            }
            args.Handled = true;
        }

        private void OnGridMouseUp(object sender, MouseButtonEventArgs args)
        {
            if (filling == null) return;
            string anchor = filling;
            filling = null;
            try
            {
                grid.ReleaseMouseCapture();
            }
            catch (Exception)
            {
            }
            // with the mouse captured the source is the grid itself, so the row is found from the pointer
            FvBatchLine target = null;
            try
            {
                var hit = grid.InputHitTest(args.GetPosition(grid)) as DependencyObject;
                var row = FvUi.Ancestor(hit, typeof(DataGridRow), null, null, 48) as DataGridRow;
                if (row != null) target = row.Item as FvBatchLine;
            }
            catch (Exception)
            {
            }
            if (target == null) return;
            string key = Split(anchor)[2];
            int startAt = IndexOf(anchor), endAt = lines.IndexOf(target);
            if (startAt < 0 || endAt <= startAt) return;
            List<FvBatchLine> run = lines.GetRange(startAt + 1, endAt - startAt);
            List<string> made = FvBatch.FillValues(lines[startAt].NewOf(key), run.Count);
            int filled = 0;
            for (int i = 0; i < run.Count; i++)
            {
                if (!run[i].CanEdit(key)) continue;
                run[i].Typed[key] = made[i];
                filled++;
            }
            Refresh();
            status.Text = filled + " cell" + (filled == 1 ? "" : "s") + " filled down. Nothing is written until Apply.";
            args.Handled = true;
        }

        // ---------------- copy and paste, tab and newline separated the way Excel reads it

        private void OnCopy()
        {
            if (picked.Count == 0) return;
            var pickedKeys = new HashSet<string>(picked.Select(p => Split(p)[2]));
            List<string> wantedKeys = keys.Where(pickedKeys.Contains).ToList();
            var rows = new List<string>();
            foreach (FvBatchLine line in lines)
            {
                var row = new List<string>();
                bool wanted = false;
                foreach (string key in wantedKeys)
                {
                    if (picked.Contains(FvBatch.Target(line.ElementId, line.Kind, key)))
                    {
                        row.Add(line.NewOf(key));
                        wanted = true;
                    }
                    else row.Add("");
                }
                if (wanted) rows.Add(string.Join("\t", row));
            }
            if (rows.Count == 0) return;
            try
            {
                Clipboard.SetText(string.Join("\r\n", rows));
            }
            catch (Exception error)
            {
                FvCore.Log("clipboard refused:\n" + error);
                return;
            }
            status.Text = rows.Count + " row" + (rows.Count == 1 ? "" : "s") + " copied.";
        }

        /// <summary>From the clipboard into the cells from the picked one; a locked cell is stepped over and counted.</summary>
        private void OnPaste()
        {
            string anchor = Anchor() ?? fillAnchor;
            if (anchor == null)
            {
                status.Text = "Pick the cell to paste into first.";
                return;
            }
            string text;
            try
            {
                text = Clipboard.GetText();
            }
            catch (Exception)
            {
                text = "";
            }
            if (string.IsNullOrEmpty(text)) return;
            List<string[]> rows = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n').Where(r => r.Length > 0).Select(r => r.Split('\t')).ToList();
            int startAt = IndexOf(anchor);
            if (startAt < 0) return;
            int startKey = Math.Max(0, keys.IndexOf(Split(anchor)[2]));
            int pasted = 0, skipped = 0;
            for (int down = 0; down < rows.Count; down++)
            {
                int at = startAt + down;
                if (at >= lines.Count) break;
                FvBatchLine line = lines[at];
                for (int across = 0; across < rows[down].Length; across++)
                {
                    int keyAt = startKey + across;
                    if (keyAt >= keys.Count) break;
                    string key = keys[keyAt];
                    if (!line.CanEdit(key))
                    {
                        skipped++;
                        continue;
                    }
                    line.Typed[key] = rows[down][across];
                    pasted++;
                }
            }
            Refresh();
            var parts = new List<string> { pasted + " cell" + (pasted == 1 ? "" : "s") + " pasted" };
            if (skipped > 0) parts.Add(skipped + " read only and stepped over");
            status.Text = string.Join(". ", parts) + ".";
        }

        private void OnClearCells()
        {
            picked = new HashSet<string>();
            fillAnchor = null;
            suspend = true;
            try
            {
                grid.SelectedCells.Clear();
            }
            catch (Exception)
            {
            }
            suspend = false;
            Refresh();
        }

        // ---------------- typing into a cell

        private void OnCellDoubleClick(object sender, MouseButtonEventArgs args)
        {
            var cell = FvUi.Ancestor(args.OriginalSource as DependencyObject, typeof(DataGridCell), null, null, 48) as DataGridCell;
            if (cell == null || cell.Column == null) return;
            var line = cell.DataContext as FvBatchLine;
            int index = cell.Column.DisplayIndex;
            if (line == null || index < 0 || index >= columnKeys.Count) return;
            string key = columnKeys[index];
            if (key == null) return;
            if (!line.CanEdit(key))
            {
                status.Text = "That cell is read only here - it lives on the instance, not the type, so it is shown but not written.";
                return;
            }
            var box = FvGrid.Styled(new TextBox(), "CellEditBox");
            box.Text = line.NewOf(key);
            box.Margin = new Thickness(2.0, 1.0, 2.0, 1.0);
            bool done = false;
            Action<bool> finish = keep =>
            {
                if (done) return;
                done = true;
                if (keep)
                {
                    string typed = box.Text ?? "";
                    if (typed == line.OldOf(key)) line.Typed.Remove(key);
                    else line.Typed[key] = typed;
                }
                try
                {
                    cell.Content = null;
                }
                catch (Exception)
                {
                }
                Refresh();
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
            cell.Content = box;
            args.Handled = true;
            try
            {
                box.Focus();
                box.SelectAll();
            }
            catch (Exception)
            {
            }
        }

        // ---------------- the tools

        private void LabelFind()
        {
            string text = findBox.Text ?? "";
            findToggle.Content = text.Length > 0 ? "Find \"" + text + "\"" : "Find and replace";
        }

        private void OnChanged()
        {
            LabelFind();
            Refresh();
        }

        private void OnReset()
        {
            foreach (TextBox box in new[] { findBox, replaceBox, prefixBox, suffixBox }) box.Text = "";
            caseBox.IsChecked = false;
            foreach (FvBatchLine line in lines) line.Typed = new Dictionary<string, string>();
            Refresh();
        }

        private void Refresh()
        {
            var targets = new HashSet<string>(picked);
            FvBatch.Evaluate(lines, keys, targets, findBox.Text ?? "", replaceBox.Text ?? "", prefixBox.Text ?? "", suffixBox.Text ?? "",
                             caseBox.IsChecked == true, taken);
            suspend = true;
            try
            {
                grid.Items.Refresh();
            }
            catch (Exception)
            {
            }
            RestoreSelection();
            suspend = false;
            int ready = 0, bad = 0, locked = 0, typed = 0;
            foreach (FvBatchLine line in lines)
            {
                typed += line.Typed.Count;
                foreach (string key in keys)
                {
                    string state = line.StateOf(key);
                    if (state == FvBatch.Ok) ready++;
                    else if (state == FvBatch.Clash || state == FvBatch.Blank) bad++;
                    else if (state == FvBatch.Locked) locked++;
                }
            }
            string where = targets.Count > 0 ? targets.Count + " picked cell" + (targets.Count == 1 ? "" : "s") : "every name";
            var parts = new List<string> { "Applying to " + where, ready + " would change" };
            if (typed > 0) parts.Add(typed + " typed in by hand");
            if (bad > 0) parts.Add(bad + " cannot and are left alone");
            if (locked > 0) parts.Add(locked + " read only");
            status.Text = string.Join(". ", parts) + ".";
            applyButton.IsEnabled = ready > 0;
        }

        // ---------------- leaving

        private void OnApply()
        {
            var staged = new List<FvBatchResult>();
            foreach (FvBatchLine line in lines)
                foreach (string key in line.Changes())
                    staged.Add(new FvBatchResult { Line = line, Key = key, Value = line.NewOf(key) });
            result = staged;
            try
            {
                window.DialogResult = true;
            }
            catch (Exception)
            {
                window.Close();
            }
        }

        private void OnCancel()
        {
            result = null;
            try
            {
                window.DialogResult = false;
            }
            catch (Exception)
            {
                window.Close();
            }
        }
    }
}
