using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using RevoBIM.Tools.MepSystemManager;

namespace RevoBIM.UI.MepSystemManager
{
    /// <summary>What a GroupSection needs from the main window.</summary>
    public interface IMsmHost
    {
        Window Window { get; }
        bool Busy { get; }
        ScrollViewer BodyScroll { get; }
        bool ChecksOnNow();
        Dictionary<string, string> FieldTitlesNow();
        bool IssuesOnly();
        Dictionary<string, int> TypeColoursNow();
        string GlobalSearch();
        string NounFor(int count);
        void KeepOnly(MsmSection section);
        void OnSelectionChanged();
        void OnExpandChanged();
        void UpdateSticky(bool force);
        void ReportError(string where);
        void Isolate();
        Panel PopupLayer();
    }

    /// <summary>
    /// One Expander per service type, each holding its own grid with its own sort and column filters (GroupSection in msm_grid).
    /// The grid is bound to a DataTable; the rows are rebuilt from the filtered, sorted list every time something changes.
    /// </summary>
    public sealed class MsmSection
    {
        private static readonly Dictionary<string, double> ColumnMin = new Dictionary<string, double>
        {
            { "system", 140 }, { "ptype", 160 }, { "size", 90 }, { "count", 76 }, { "length", 90 }, { "fittings", 84 }, { "check", 190 },
            { "workset", 220 }, { "elements", 84 }, { "new_workset", 160 }, { "system_type", 170 },
        };

        private static readonly Dictionary<string, double> ColumnStar = new Dictionary<string, double>
        {
            { "system", 2.0 }, { "ptype", 2.4 }, { "size", 1.0 }, { "count", 0.8 }, { "length", 1.0 }, { "fittings", 0.8 }, { "check", 3.0 },
            { "workset", 3.0 }, { "elements", 0.8 }, { "new_workset", 2.0 }, { "system_type", 2.0 },
        };

        public static readonly string[] SortColours = { "Orange", "Blue", "Green" };

        public readonly IMsmHost Host;
        public readonly string Name;
        public readonly string Title;
        public readonly string Accent;
        public readonly string[] Fields;
        public readonly string Note;
        public readonly string NoteColour;
        public readonly List<KeyValuePair<string, int>> NoteParts;
        public Expander Outer;
        public List<MsmRow> Rows;
        public List<KeyValuePair<string, bool>> SortStack;
        public Dictionary<string, string> ColKeywords = new Dictionary<string, string>();
        public Dictionary<string, HashSet<string>> ColTicks = new Dictionary<string, HashSet<string>>();
        public List<MsmRow> VisibleRows = new List<MsmRow>();
        private readonly Dictionary<string, TextBlock> headerLabels = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, Border> headerFrames = new Dictionary<string, Border>();
        private readonly Dictionary<string, Path> caretGlyphs = new Dictionary<string, Path>();
        private readonly Dictionary<string, TextBox> filterBoxes = new Dictionary<string, TextBox>();
        private DispatcherTimer timer;
        private bool suspend;
        private TextBlock countText, flagText;
        public readonly DataTable Table;
        public readonly DataGrid Grid;
        public readonly Expander Expander;

        public MsmSection(IMsmHost host, string name, List<MsmRow> rows, bool expanded, string[] fields = null, string note = "",
                          List<KeyValuePair<string, bool>> sort = null, string noteColour = "Blue", List<KeyValuePair<string, int>> noteParts = null,
                          string title = null, string accent = null)
        {
            Host = host;
            Name = name;
            Title = title ?? name;
            Accent = accent;
            Fields = fields ?? MsmCore.Fields;
            Note = note ?? "";
            NoteColour = noteColour;
            NoteParts = noteParts ?? new List<KeyValuePair<string, int>>();
            Rows = rows;
            SortStack = sort != null ? sort.ToList() : MsmCore.DefaultSort(null);

            Table = new DataTable("rows");
            foreach (string field in Fields.Concat(new[] { "key", "flag", "pend", "mixed", "tcol" })) Table.Columns.Add(field);

            Grid = new DataGrid
            {
                Margin = new Thickness(0, 2, 6, 4),
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                ItemsSource = Table.DefaultView,
            };
            Grid.Sorting += OnSorting;
            Grid.SelectionChanged += OnSelection;
            Grid.PreviewMouseWheel += OnWheel;
            Grid.MouseDoubleClick += OnDouble;
            foreach (string field in Fields) Grid.Columns.Add(MakeColumn(field));

            Expander = new Expander { Header = MakeHeader(), Content = Grid, IsExpanded = expanded };
            Expander.Expanded += (s, a) => Host.OnExpandChanged();
            Expander.Collapsed += (s, a) => Host.OnExpandChanged();
            Refresh();
        }

        public string CountTextNow
        {
            get { return countText != null ? countText.Text : ""; }
        }

        public string FlagTextNow
        {
            get { return flagText != null ? flagText.Text : ""; }
        }

        public static bool CtrlHeld()
        {
            return (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
        }

        public static void Res(DependencyObject element, DependencyProperty prop, string key)
        {
            try
            {
                var fe = element as FrameworkElement;
                if (fe != null)
                {
                    fe.SetResourceReference(prop, key);
                    return;
                }
                var fce = element as FrameworkContentElement;
                if (fce != null) fce.SetResourceReference(prop, key);
            }
            catch (Exception)
            {
            }
        }

        public static TextBlock TextBlockOf(string text, string key = "Text", double size = 0, bool bold = false)
        {
            var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            Res(block, TextBlock.ForegroundProperty, key);
            if (size > 0) block.FontSize = size;
            if (bold) block.FontWeight = FontWeights.SemiBold;
            return block;
        }

        // ---------------- building

        private FrameworkElement MakeHeader()
        {
            var panel = new DockPanel { LastChildFill = true, MinWidth = 600 };
            var selectNone = new Button
            {
                Content = "Select none", Padding = new Thickness(10, 1, 10, 1), MinHeight = 24, FontSize = 11.5, Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Clear the selection in this group - the other groups keep theirs",
            };
            selectNone.Click += (s, a) => SelectNone();
            DockPanel.SetDock(selectNone, Dock.Right);
            panel.Children.Add(selectNone);

            var selectAll = new Button
            {
                Content = "Select all", Padding = new Thickness(10, 1, 10, 1), MinHeight = 24, FontSize = 11.5,
                ToolTip = "Select every row shown in this group - the other groups are cleared; hold Ctrl to add this group to them",
            };
            selectAll.Click += (s, a) => SelectAll();
            DockPanel.SetDock(selectAll, Dock.Right);
            panel.Children.Add(selectAll);

            countText = TextBlockOf("", "Muted", 11.5);
            countText.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(countText, Dock.Right);
            panel.Children.Add(countText);

            if (NoteParts.Count > 0)
            {
                var note = new TextBlock
                {
                    FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
                    MaxWidth = 560, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = Note,
                };
                foreach (var part in NoteParts)
                {
                    var run = new Run(part.Key);
                    Res(run, TextElement.ForegroundProperty, part.Value >= 0 ? "Type" + part.Value : "Muted");
                    note.Inlines.Add(run);
                }
                DockPanel.SetDock(note, Dock.Right);
                panel.Children.Add(note);
            }
            else if (Note.Length > 0)
            {
                TextBlock note = TextBlockOf(Note, NoteColour, 11.5, true);
                note.Margin = new Thickness(0, 0, 12, 0);
                note.MaxWidth = 560;
                note.TextTrimming = TextTrimming.CharacterEllipsis;
                note.ToolTip = Note;
                DockPanel.SetDock(note, Dock.Right);
                panel.Children.Add(note);
            }

            flagText = TextBlockOf("", "Red", 11.5, true);
            flagText.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(flagText, Dock.Right);
            panel.Children.Add(flagText);

            var tick = new Border { Width = 4, Height = 16, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 8, 0) };
            Res(tick, Border.BackgroundProperty, "Orange");
            DockPanel.SetDock(tick, Dock.Left);
            panel.Children.Add(tick);

            if (!string.IsNullOrEmpty(Accent))
            {
                var bar = new Border
                {
                    Width = 5, Height = 18, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
                };
                Res(bar, Border.BackgroundProperty, Accent);
                panel.Children.Add(bar);
            }
            panel.Children.Add(TextBlockOf(Title, string.IsNullOrEmpty(Accent) ? "Text" : Accent, 13.5, true));
            return panel;
        }

        private DataGridTextColumn MakeColumn(string field)
        {
            var column = new DataGridTextColumn
            {
                Binding = new Binding(field),
                SortMemberPath = field,
                Width = new DataGridLength(ColumnStar[field], DataGridLengthUnitType.Star),
                MinWidth = ColumnMin[field],
                CanUserSort = true,
                Header = MakeColumnHeader(field),
            };
            if (field == "check")
            {
                var style = Host.Window.TryFindResource("CellTextRed") as Style;
                if (style != null) column.ElementStyle = style;
                if (!Host.ChecksOnNow()) column.Visibility = Visibility.Collapsed;
            }
            if (field == "workset")
            {
                var style = Host.Window.TryFindResource("CellMixed") as Style;
                if (style != null) column.CellStyle = style;
            }
            if (field == "ptype")
            {
                var style = Host.Window.TryFindResource("CellTypeColour") as Style;
                if (style != null) column.CellStyle = style;
            }
            return column;
        }

        private FrameworkElement MakeColumnHeader(string field)
        {
            var outer = new StackPanel { Orientation = Orientation.Vertical };
            var frame = new Border { BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(3), Padding = new Thickness(4, 2, 4, 3), Child = outer };
            headerFrames[field] = frame;

            var top = new DockPanel();
            var caret = new Button { Style = Host.Window.TryFindResource("BtnCaret") as Style, ToolTip = "Tick the values to show" };
            var glyph = new Path { Data = Geometry.Parse("M0,0 L4,4 L8,0"), StrokeThickness = 1.5 };
            Res(glyph, Shape.StrokeProperty, "Muted");
            caret.Content = glyph;
            string f = field;
            caret.Click += (s, a) => OpenTicks(f, (UIElement)s);
            DockPanel.SetDock(caret, Dock.Right);
            top.Children.Add(caret);
            caretGlyphs[field] = glyph;

            TextBlock label = TextBlockOf(Host.FieldTitlesNow()[field], "Muted", 12, true);
            top.Children.Add(label);
            headerLabels[field] = label;
            outer.Children.Add(top);

            var box = new TextBox { Tag = "filter", MinHeight = 26, Height = 26, FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0) };
            box.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => OnKeyword(f, (TextBox)s));
            outer.Children.Add(box);
            filterBoxes[field] = box;
            return frame;
        }

        // ---------------- filtering and sorting

        public void Refresh()
        {
            var keep = new HashSet<string>(SelectedKeys());
            suspend = true;
            try
            {
                List<MsmRow> passing = MsmCore.FilterRows(Rows, ColKeywords, ColTicks, Host.GlobalSearch());
                if (Host.IssuesOnly()) passing = passing.Where(r => r.Flag).ToList();
                VisibleRows = MsmCore.SortRows(passing, SortStack);
                Dictionary<string, int> colours = Host.TypeColoursNow();
                // one change notification for the whole refill instead of one per row cleared and one per row added
                Table.BeginLoadData();
                try
                {
                    Table.Rows.Clear();
                    foreach (MsmRow row in VisibleRows)
                    {
                        DataRow data = Table.NewRow();
                        foreach (string field in Fields) data[field] = MsmCore.CellText(row, field);
                        data["key"] = row.Key;
                        data["pend"] = row.Pend ? "1" : "";
                        data["mixed"] = row.Mixed ? "1" : "";
                        int colour;
                        data["tcol"] = row.Ptype != null && colours.TryGetValue(row.Ptype, out colour) ? colour.ToString() : "";
                        data["flag"] = row.Flag ? "1" : "";
                        Table.Rows.Add(data);
                    }
                }
                finally
                {
                    Table.EndLoadData();
                }
                Grid.SelectedItems.Clear();
                if (keep.Count > 0)
                    foreach (object item in Grid.Items)
                    {
                        var view = item as DataRowView;
                        if (view != null && keep.Contains(Convert.ToString(view["key"]))) Grid.SelectedItems.Add(item);
                    }
            }
            finally
            {
                suspend = false;
            }
            PaintHeaders();
            UpdateCounts();
            UpdateFlags();
            bool hasRows = VisibleRows.Count > 0;
            bool hiddenBySearch = (!string.IsNullOrEmpty(Host.GlobalSearch()) || Host.IssuesOnly()) && !hasRows;
            Expander.Visibility = hiddenBySearch ? Visibility.Collapsed : Visibility.Visible;
        }

        private void UpdateCounts()
        {
            int pipes = VisibleRows.Sum(r => r.Count);
            int total = Rows.Sum(r => r.Count);
            countText.Text = VisibleRows.Count == Rows.Count
                ? Rows.Count + " rows · " + total + " " + Host.NounFor(total)
                : VisibleRows.Count + " of " + Rows.Count + " rows · " + pipes + " of " + total + " " + Host.NounFor(total);
        }

        private void UpdateFlags()
        {
            int flagged = Rows.Count(r => r.Flag);
            flagText.Text = flagged == 0 ? "" : flagged + " row" + (flagged == 1 ? "" : "s") + " need" + (flagged == 1 ? "s" : "") + " a look";
        }

        /// <summary>(the heading's text, its colour key or null) - shared with the frozen headings.</summary>
        public string HeaderText(string field, out string colour)
        {
            colour = null;
            bool descending;
            int place = MsmCore.SortPlace(SortStack, field, out descending);
            string title = Host.FieldTitlesNow()[field];
            if (place < 0) return title;
            string arrow = descending ? "▼" : "▲";
            colour = SortColours[Math.Min(place, SortColours.Length - 1)];
            if (SortStack.Count > 1) return title + " " + (place + 1) + arrow;
            return title + " " + arrow;
        }

        public void SortBy(string field, bool addLevel)
        {
            SortStack = MsmCore.ToggleSort(SortStack, field, addLevel);
            Refresh();
        }

        private void PaintHeaders()
        {
            foreach (var pair in headerLabels)
            {
                string field = pair.Key;
                string colour;
                string text = HeaderText(field, out colour);
                Border frame;
                if (headerFrames.TryGetValue(field, out frame))
                {
                    if (colour == null) frame.ClearValue(Border.BorderBrushProperty);
                    else Res(frame, Border.BorderBrushProperty, colour);
                }
                pair.Value.Text = text;
                Res(pair.Value, TextBlock.ForegroundProperty, colour ?? "Muted");
                Path glyph = caretGlyphs[field];
                HashSet<string> ticks;
                bool filtered = ColTicks.TryGetValue(field, out ticks) && ticks != null;
                Res(glyph, Shape.StrokeProperty, filtered ? "Orange" : "Muted");
                glyph.StrokeThickness = filtered ? 2.2 : 1.5;
            }
        }

        private void OnSorting(object sender, DataGridSortingEventArgs args)
        {
            args.Handled = true;
            try
            {
                bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;
                SortBy(args.Column.SortMemberPath, shift);
                Host.UpdateSticky(true);
            }
            catch (Exception)
            {
                Host.ReportError("Sorting");
            }
        }

        private void OnKeyword(string field, TextBox box)
        {
            ColKeywords[field] = box.Text;
            if (timer == null)
            {
                timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
                timer.Tick += (s, a) =>
                {
                    timer.Stop();
                    try
                    {
                        Refresh();
                        Host.OnSelectionChanged();
                    }
                    catch (Exception)
                    {
                        Host.ReportError("Filtering");
                    }
                };
            }
            timer.Stop();
            timer.Start();
        }

        // ---------------- tick list

        public void OpenTicks(string field, UIElement anchor)
        {
            try
            {
                List<string> values = MsmCore.TickValues(Rows, field, ColKeywords, ColTicks, Host.GlobalSearch());
                HashSet<string> allowed;
                ColTicks.TryGetValue(field, out allowed);
                new MsmTickPopup(this, field, values, allowed, anchor);
            }
            catch (Exception)
            {
                Host.ReportError("Opening the filter list");
            }
        }

        public void ApplyTicks(string field, List<string> values, List<string> ticked)
        {
            ColTicks[field] = MsmCore.TicksToFilter(values, ticked);
            Refresh();
            Host.OnSelectionChanged();
        }

        // ---------------- selection

        public List<string> SelectedKeys()
        {
            var output = new List<string>();
            try
            {
                foreach (object item in Grid.SelectedItems)
                {
                    var view = item as DataRowView;
                    if (view != null) output.Add(Convert.ToString(view["key"]));
                }
            }
            catch (Exception)
            {
            }
            return output;
        }

        public List<MsmRow> SelectedRows()
        {
            var keys = new HashSet<string>(SelectedKeys());
            return VisibleRows.Where(r => keys.Contains(r.Key)).ToList();
        }

        public void SelectAll()
        {
            if (!CtrlHeld()) Host.KeepOnly(this);
            try
            {
                Expander.IsExpanded = true;
                suspend = true;
                Grid.SelectAll();
            }
            catch (Exception)
            {
            }
            finally
            {
                suspend = false;
            }
            Host.OnSelectionChanged();
        }

        public void SelectNone()
        {
            ClearSelection();
            Host.OnSelectionChanged();
        }

        public sealed class State
        {
            public List<KeyValuePair<string, bool>> Sort;
            public Dictionary<string, string> Keywords;
            public Dictionary<string, HashSet<string>> Ticks;
        }

        public State GetState()
        {
            var ticks = new Dictionary<string, HashSet<string>>();
            foreach (var pair in ColTicks) ticks[pair.Key] = pair.Value == null ? null : new HashSet<string>(pair.Value);
            return new State { Sort = SortStack.ToList(), Keywords = new Dictionary<string, string>(ColKeywords), Ticks = ticks };
        }

        public void ApplyState(List<KeyValuePair<string, bool>> sortStack, Dictionary<string, string> keywords, Dictionary<string, HashSet<string>> ticks)
        {
            if (sortStack != null && sortStack.Count > 0) SortStack = sortStack.ToList();
            ColKeywords = new Dictionary<string, string>(keywords ?? new Dictionary<string, string>());
            ColTicks = new Dictionary<string, HashSet<string>>(ticks ?? new Dictionary<string, HashSet<string>>());
            foreach (var pair in filterBoxes)
            {
                string text;
                if (!ColKeywords.TryGetValue(pair.Key, out text) || text == null) text = "";
                if (pair.Value.Text != text) pair.Value.Text = text;
            }
            Refresh();
        }

        public int SelectKeys(IEnumerable<string> keys)
        {
            var set = new HashSet<string>(keys);
            int found = 0;
            suspend = true;
            try
            {
                Grid.SelectedItems.Clear();
                foreach (object item in Grid.Items)
                {
                    var view = item as DataRowView;
                    if (view == null || !set.Contains(Convert.ToString(view["key"]))) continue;
                    Grid.SelectedItems.Add(item);
                    found++;
                }
            }
            finally
            {
                suspend = false;
            }
            return found;
        }

        public void ClearSelection()
        {
            try
            {
                suspend = true;
                Grid.UnselectAll();
            }
            finally
            {
                suspend = false;
            }
        }

        private void OnSelection(object sender, SelectionChangedEventArgs args)
        {
            if (suspend) return;
            bool added = args.AddedItems != null && args.AddedItems.Count > 0;
            if (added && !CtrlHeld()) Host.KeepOnly(this);
            Host.OnSelectionChanged();
        }

        private void OnDouble(object sender, MouseButtonEventArgs args)
        {
            if (Host.Busy) return;
            try
            {
                if (ItemsControl.ContainerFromElement(Grid, args.OriginalSource as DependencyObject) == null) return;
                Host.Isolate();
            }
            catch (Exception)
            {
                Host.ReportError("Isolate");
            }
        }

        private void OnWheel(object sender, MouseWheelEventArgs args)
        {
            try
            {
                args.Handled = true;
                var forwarded = new MouseWheelEventArgs(args.MouseDevice, args.Timestamp, args.Delta)
                {
                    RoutedEvent = UIElement.MouseWheelEvent,
                    Source = sender,
                };
                Host.BodyScroll.RaiseEvent(forwarded);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>Excel-style tick list: search, All / None, the values, OK (TickPopup in msm_grid).</summary>
    public sealed class MsmTickPopup
    {
        private readonly MsmSection section;
        private readonly string field;
        private readonly List<string> values;
        private readonly List<CheckBox> boxes = new List<CheckBox>();
        private readonly Popup popup;
        private readonly Panel layer;

        public MsmTickPopup(MsmSection section, string field, List<string> values, HashSet<string> allowed, UIElement anchor)
        {
            this.section = section;
            this.field = field;
            this.values = values;
            popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
            var border = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(8), MinWidth = 230 };
            MsmSection.Res(border, Border.BackgroundProperty, "Card");
            MsmSection.Res(border, Border.BorderBrushProperty, "Edge");
            var panel = new StackPanel();
            var search = new TextBox { Tag = "Search values...", Margin = new Thickness(0, 0, 0, 6) };
            search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => OnSearch(((TextBox)s).Text));
            panel.Children.Add(search);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            foreach (var pair in new[] { Tuple.Create("All", true), Tuple.Create("None", false) })
            {
                var b = new Button { Content = pair.Item1, MinHeight = 24, Padding = new Thickness(10, 1, 10, 1), Margin = new Thickness(0, 0, 6, 0) };
                bool state = pair.Item2;
                b.Click += (s, a) => SetAll(state);
                buttons.Children.Add(b);
            }
            panel.Children.Add(buttons);
            var scroll = new ScrollViewer { MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var items = new StackPanel();
            foreach (string value in values)
            {
                var box = new CheckBox
                {
                    Content = string.IsNullOrEmpty(value) ? "(blank)" : value, Tag = value, Margin = new Thickness(0, 2, 0, 2),
                    IsChecked = allowed == null || allowed.Contains(value),
                };
                items.Children.Add(box);
                boxes.Add(box);
            }
            scroll.Content = items;
            panel.Children.Add(scroll);
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var ok = new Button { Content = "OK", Style = section.Host.Window.TryFindResource("BtnGreen") as Style };
            ok.Click += (s, a) => OnOk();
            footer.Children.Add(ok);
            panel.Children.Add(footer);
            border.Child = panel;
            popup.Child = border;
            layer = section.Host.PopupLayer();
            if (layer != null) layer.Children.Add(popup);
            popup.Closed += (s, a) =>
            {
                try
                {
                    if (layer != null) layer.Children.Remove(popup);
                }
                catch (Exception)
                {
                }
            };
            popup.IsOpen = true;
            search.Focus();
        }

        private void OnSearch(string text)
        {
            foreach (CheckBox box in boxes)
                box.Visibility = MsmCore.KeywordMatch(Convert.ToString(box.Tag) ?? "", text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SetAll(bool state)
        {
            foreach (CheckBox box in boxes)
                if (box.Visibility == Visibility.Visible) box.IsChecked = state;
        }

        private void OnOk()
        {
            List<string> ticked = boxes.Where(b => b.IsChecked == true).Select(b => Convert.ToString(b.Tag) ?? "").ToList();
            popup.IsOpen = false;
            section.ApplyTicks(field, values, ticked);
        }
    }
}
