using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using RevoBIM.Tools.CalloutTo3D;

using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.CalloutTo3D
{
    /// <summary>One table column: key, header, width (pixels for the tick, stars otherwise), its text and whether it filters.</summary>
    internal sealed class C3dColumn
    {
        public string Key;
        public string Header;
        public double Width;
        public double Min = 60;
        public string Kind = "";
        public Func<C3dRow, string> Get;
        public bool Filter;
    }

    /// <summary>
    /// Callout to 3D - the callout table. Port of c3d_grid.py: every column binds the row itself through a converter,
    /// with the column key as the parameter.
    /// </summary>
    internal sealed class C3dGrid
    {
        private static string SizeText(C3dRow row)
        {
            double[] size = row.SizeMm ?? new[] { 0.0, 0.0 };
            return C3dCore.F0(size[0]) + " x " + C3dCore.F0(size[1]);
        }

        /// <summary>Which of this row's sections face the other way: X or Y for a whole axis, a label for one section.</summary>
        private static string FlipText(C3dRow row)
        {
            var parts = new List<string>();
            if (row.FlipX) parts.Add("X");
            if (row.FlipY) parts.Add("Y");
            parts.AddRange((row.Flips ?? new Dictionary<string, bool>()).Keys.OrderBy(k => k, StringComparer.Ordinal));
            return string.Join(" ", parts);
        }

        public static readonly C3dColumn[] Columns =
        {
            new C3dColumn { Key = "tick", Header = "", Width = 34, Kind = "tick" },
            new C3dColumn { Key = "name", Header = "Callout", Width = 2.4, Min = 170, Get = r => r.Name ?? "", Filter = false },
            new C3dColumn { Key = "level_name", Header = "Level", Width = 1.1, Min = 90, Get = r => r.LevelName ?? "", Filter = true },
            new C3dColumn { Key = "parent_name", Header = "Cut in", Width = 1.6, Min = 110, Get = r => r.ParentName ?? "", Filter = true },
            new C3dColumn { Key = "scale", Header = "Scale", Width = 0.7, Min = 58, Get = r => r.Scale != 0 ? "1:" + r.Scale : "", Filter = true },
            new C3dColumn { Key = "extent", Header = "Extent mm", Width = 1.0, Min = 92, Get = SizeText, Filter = false },
            new C3dColumn { Key = "x_count", Header = "X", Width = 0.45, Min = 34, Get = r => r.XCount.ToString(CultureInfo.InvariantCulture), Filter = true },
            new C3dColumn { Key = "y_count", Header = "Y", Width = 0.45, Min = 34, Get = r => r.YCount.ToString(CultureInfo.InvariantCulture), Filter = true },
            new C3dColumn { Key = "flip", Header = "Flip", Width = 0.55, Min = 44, Get = FlipText, Filter = true },
            new C3dColumn { Key = "depth_mm", Header = "Depth", Width = 0.7, Min = 58, Get = r => C3dCore.F0(r.DepthMm), Filter = true },
            new C3dColumn { Key = "size", Header = "Sheet", Width = 0.6, Min = 52, Get = r => r.Size ?? "", Filter = true },
            new C3dColumn { Key = "sheet_text", Header = "Already on", Width = 1.2, Min = 92, Get = r => ((r.SheetNumber ?? "") + " " + (r.SheetText ?? "")).Trim(), Filter = true },
            new C3dColumn { Key = "status", Header = "Note", Width = 1.6, Min = 110, Get = r => r.Status ?? "", Filter = true },
        };

        public static string CellText(C3dRow row, string key)
        {
            if (row == null) return "";
            foreach (C3dColumn column in Columns)
            {
                if (column.Key != key || column.Get == null) continue;
                try
                {
                    return column.Get(row) ?? "";
                }
                catch (Exception)
                {
                    return "";
                }
            }
            return "";
        }

        public static string RowHaystack(C3dRow row)
        {
            return string.Join(" ", Columns.Where(c => c.Get != null).Select(c => CellText(row, c.Key))).ToLowerInvariant();
        }

        private sealed class CellConverter : IValueConverter
        {
            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            {
                try
                {
                    return CellText(value as C3dRow, System.Convert.ToString(parameter));
                }
                catch (Exception)
                {
                    return "";
                }
            }

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { return null; }
        }

        /// <summary>Orange for a row that will be changed, red for one that needs a look, green for one already done.</summary>
        private sealed class InkConverter : IValueConverter
        {
            private readonly Window _window;

            public InkConverter(Window window) { _window = window; }

            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            {
                try
                {
                    var row = value as C3dRow;
                    if (row == null) return null;
                    string state = (row.State ?? "").ToLowerInvariant();
                    if (state == "problem") return _window.TryFindResource("RedBrush");
                    if (state == "done") return _window.TryFindResource("GreenBrush");
                    if (row.Checked) return _window.TryFindResource("OrangeBrush");
                    return _window.TryFindResource("TextBrush");
                }
                catch (Exception)
                {
                    return null;
                }
            }

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { return null; }
        }

        private readonly Window _window;
        public readonly DataGrid Grid;
        public List<C3dRow> Rows = new List<C3dRow>();
        public List<C3dRow> Visible = new List<C3dRow>();
        public Action OnChange;
        public Action<C3dRow> OnSelect;
        private readonly Dictionary<string, TextBox> _searches = new Dictionary<string, TextBox>();
        public Dictionary<string, HashSet<string>> Filters = new Dictionary<string, HashSet<string>>();
        public string Keyword = "";
        /// <summary>An extra test the window owns, applied before the column filters.</summary>
        public Func<C3dRow, bool> Prefilter;
        public string SortKey;
        public bool SortDown;
        private readonly CellConverter _cellConverter = new CellConverter();
        private readonly InkConverter _inkConverter;
        private Popup _popup;

        public C3dGrid(Window window, DataGrid grid, Action onChange = null, Action<C3dRow> onSelect = null)
        {
            _window = window;
            Grid = grid;
            OnChange = onChange;
            OnSelect = onSelect;
            _inkConverter = new InkConverter(window);
            BuildColumns();
            try
            {
                Grid.Sorting += OnSorting;
                Grid.SelectionChanged += (s, e) =>
                {
                    if (OnSelect == null) return;
                    try
                    {
                        OnSelect(SelectedRow());
                    }
                    catch (Exception)
                    {
                    }
                };
            }
            catch (Exception)
            {
            }
        }

        private T Resource<T>(string key) where T : class { return _window.TryFindResource(key) as T; }

        private object Header(C3dColumn column)
        {
            var panel = new StackPanel { Orientation = Orientation.Vertical };
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock { Text = column.Header, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold };
            System.Windows.Controls.Grid.SetColumn(label, 0);
            top.Children.Add(label);

            if (column.Filter)
            {
                var caret = new Button { Content = "▾", Width = 18, Height = 18, Tag = column.Key };
                var style = Resource<Style>("IconButton");
                if (style != null) caret.Style = style;
                caret.Click += OnCaret;
                System.Windows.Controls.Grid.SetColumn(caret, 1);
                top.Children.Add(caret);
            }
            panel.Children.Add(top);

            if (column.Get != null)
            {
                var box = new TextBox { Height = 22, MinHeight = 22, Margin = new Thickness(0, 3, 0, 0), FontSize = 11, Tag = "search" };
                var style = Resource<Style>("ThemedTextBox");
                if (style != null) box.Style = style;
                box.TextChanged += (s, e) => Refresh();
                box.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    // a click inside a header search box would otherwise sort the column
                    try
                    {
                        if (!box.IsKeyboardFocusWithin)
                        {
                            box.Focus();
                            e.Handled = true;
                        }
                    }
                    catch (Exception)
                    {
                    }
                };
                panel.Children.Add(box);
                _searches[column.Key] = box;
            }
            return panel;
        }

        private void BuildColumns()
        {
            try
            {
                Grid.Columns.Clear();
            }
            catch (Exception)
            {
                return;
            }
            foreach (C3dColumn column in Columns)
            {
                var gridColumn = new DataGridTemplateColumn { Header = Header(column), CanUserSort = column.Get != null };
                if (column.Get != null) gridColumn.SortMemberPath = column.Key;
                if (column.Kind == "tick")
                {
                    gridColumn.Width = new DataGridLength(column.Width, DataGridLengthUnitType.Pixel);
                    gridColumn.CellTemplate = TickTemplate();
                }
                else
                {
                    gridColumn.Width = new DataGridLength(column.Width, DataGridLengthUnitType.Star);
                    gridColumn.MinWidth = column.Min;
                    gridColumn.CellTemplate = TextTemplate(column.Key);
                }
                Grid.Columns.Add(gridColumn);
            }
        }

        private DataTemplate TextTemplate(string key)
        {
            var factory = new FrameworkElementFactory(typeof(TextBlock));
            factory.SetBinding(TextBlock.TextProperty, new Binding(".") { Converter = _cellConverter, ConverterParameter = key });
            factory.SetBinding(TextBlock.ForegroundProperty, new Binding(".") { Converter = _inkConverter });
            factory.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 6, 0));
            factory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            factory.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            return new DataTemplate { VisualTree = factory };
        }

        private DataTemplate TickTemplate()
        {
            var factory = new FrameworkElementFactory(typeof(CheckBox));
            factory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            factory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            var style = Resource<Style>("ThemedCheckBox");
            if (style != null) factory.SetValue(FrameworkElement.StyleProperty, style);
            // Loaded is a Direct routed event, so the handler goes on the factory
            factory.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler(OnTickLoaded));
            return new DataTemplate { VisualTree = factory };
        }

        private void OnTickLoaded(object sender, RoutedEventArgs args)
        {
            try
            {
                var box = (CheckBox)sender;
                var row = box.DataContext as C3dRow;
                if (row == null) return;
                box.IsChecked = row.Checked;
                if (Convert.ToString(box.Tag) != "wired")
                {
                    box.Tag = "wired";
                    box.Click += OnTickClick;
                }
            }
            catch (Exception)
            {
            }
        }

        private void OnTickClick(object sender, RoutedEventArgs args)
        {
            try
            {
                var box = (CheckBox)sender;
                var row = box.DataContext as C3dRow;
                if (row == null) return;
                row.Checked = box.IsChecked == true;
                if (OnChange != null) OnChange();
            }
            catch (Exception)
            {
            }
        }

        public C3dRow SelectedRow()
        {
            try
            {
                return Grid.SelectedItem as C3dRow;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public List<C3dRow> SelectedRows()
        {
            try
            {
                return Grid.SelectedItems.OfType<C3dRow>().ToList();
            }
            catch (Exception)
            {
                return new List<C3dRow>();
            }
        }

        /// <summary>Only the ticked rows that are actually on show: what is agreed to is what can be seen.</summary>
        public List<C3dRow> Ticked()
        {
            List<C3dRow> shown = Visible ?? Rows;
            return shown.Where(row => row.Checked).ToList();
        }

        /// <summary>Rows ticked but filtered away, so the window can say so rather than silently dropping them.</summary>
        public List<C3dRow> TickedOutOfSight()
        {
            var shown = new HashSet<C3dRow>(Visible ?? new List<C3dRow>());
            return Rows.Where(row => row.Checked && !shown.Contains(row)).ToList();
        }

        private void OnSorting(object sender, DataGridSortingEventArgs args)
        {
            try
            {
                args.Handled = true;
                string key = args.Column.SortMemberPath;
                if (string.IsNullOrEmpty(key)) return;
                if (SortKey == key) SortDown = !SortDown;
                else
                {
                    SortKey = key;
                    SortDown = false;
                }
                Refresh();
            }
            catch (Exception)
            {
            }
        }

        private List<C3dRow> Sorted(List<C3dRow> rows)
        {
            string key = SortKey;
            if (string.IsNullOrEmpty(key))
                return rows.OrderBy(r => r.LevelMm).ThenBy(r => (r.Name ?? "").ToLowerInvariant(), StringComparer.Ordinal).ToList();
            bool numeric = key == "x_count" || key == "y_count" || key == "depth_mm" || key == "scale";
            if (numeric)
            {
                Func<C3dRow, double> value = r => key == "x_count" ? r.XCount : key == "y_count" ? r.YCount : key == "depth_mm" ? r.DepthMm : r.Scale;
                return (SortDown ? rows.OrderByDescending(value) : rows.OrderBy(value)).ToList();
            }
            Func<C3dRow, string> text = r => CellText(r, key).ToLowerInvariant();
            return (SortDown ? rows.OrderByDescending(text, StringComparer.Ordinal) : rows.OrderBy(text, StringComparer.Ordinal)).ToList();
        }

        public void SetRows(List<C3dRow> rows)
        {
            Rows = rows;
            Filters = new Dictionary<string, HashSet<string>>();
            Refresh();
        }

        public void Refresh()
        {
            List<C3dRow> rows = new List<C3dRow>(Rows);
            if (Prefilter != null)
            {
                try
                {
                    rows = rows.Where(Prefilter).ToList();
                }
                catch (Exception)
                {
                }
            }
            string keyword = (Keyword ?? "").Trim().ToLowerInvariant();
            if (keyword.Length > 0) rows = rows.Where(row => RowHaystack(row).Contains(keyword)).ToList();
            foreach (var search in _searches)
            {
                string text;
                try
                {
                    text = (search.Value.Text ?? "").Trim().ToLowerInvariant();
                }
                catch (Exception)
                {
                    text = "";
                }
                if (text.Length > 0) rows = rows.Where(row => CellText(row, search.Key).ToLowerInvariant().Contains(text)).ToList();
            }
            foreach (var filter in Filters)
            {
                if (filter.Value == null) continue;
                rows = rows.Where(row => filter.Value.Contains(CellText(row, filter.Key))).ToList();
            }
            rows = Sorted(rows);
            Visible = rows;
            try
            {
                Grid.ItemsSource = new List<object>(rows);
            }
            catch (Exception)
            {
            }
            if (OnChange != null)
            {
                try
                {
                    OnChange();
                }
                catch (Exception)
                {
                }
            }
        }

        private void OnCaret(object sender, RoutedEventArgs args)
        {
            var anchor = (FrameworkElement)sender;
            string key = Convert.ToString(anchor.Tag);
            var values = new List<string>();
            var seen = new HashSet<string>();
            foreach (C3dRow row in Rows)
            {
                string text = CellText(row, key);
                if (seen.Add(text)) values.Add(text);
            }
            values = values.OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal).ToList();
            HashSet<string> allowed;
            Filters.TryGetValue(key, out allowed);
            ShowFilter(anchor, key, values, allowed);
        }

        private void ShowFilter(FrameworkElement anchor, string key, List<string> values, HashSet<string> allowed)
        {
            try
            {
                if (_popup != null) _popup.IsOpen = false;
            }
            catch (Exception)
            {
            }
            var popup = new Popup { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, PlacementTarget = anchor };
            var border = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Background = Resource<System.Windows.Media.Brush>("CardBrush"),
                BorderBrush = Resource<System.Windows.Media.Brush>("FrameBrush"),
                Padding = new Thickness(8),
            };
            var panel = new StackPanel { Width = 230 };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var boxes = new List<CheckBox>();
            Style ghost = Resource<Style>("GhostButton");

            var allButton = new Button { Content = "All", Margin = new Thickness(0, 0, 6, 0) };
            if (ghost != null) allButton.Style = ghost;
            allButton.Click += (s, a) => boxes.ForEach(b => b.IsChecked = true);
            buttons.Children.Add(allButton);
            var noneButton = new Button { Content = "None" };
            if (ghost != null) noneButton.Style = ghost;
            noneButton.Click += (s, a) => boxes.ForEach(b => b.IsChecked = false);
            buttons.Children.Add(noneButton);
            panel.Children.Add(buttons);

            var scroller = new ScrollViewer { MaxHeight = 260 };
            var inner = new StackPanel();
            Style tick = Resource<Style>("ThemedCheckBox");
            foreach (string value in values)
            {
                var box = new CheckBox
                {
                    Content = value.Length > 0 ? value : "(blank)",
                    Margin = new Thickness(0, 3, 0, 3),
                    IsChecked = allowed == null || allowed.Contains(value),
                    Tag = value,
                };
                if (tick != null) box.Style = tick;
                inner.Children.Add(box);
                boxes.Add(box);
            }
            scroller.Content = inner;
            panel.Children.Add(scroller);

            var applyButton = new Button { Content = "Apply", Margin = new Thickness(0, 8, 0, 0) };
            Style primary = Resource<Style>("PrimaryButton");
            if (primary != null) applyButton.Style = primary;
            applyButton.Click += (s, a) =>
            {
                var chosen = new HashSet<string>(boxes.Where(b => b.IsChecked == true).Select(b => Convert.ToString(b.Tag)));
                if (chosen.Count == values.Count) Filters.Remove(key);
                else Filters[key] = chosen;
                popup.IsOpen = false;
                Refresh();
            };
            panel.Children.Add(applyButton);

            border.Child = panel;
            popup.Child = border;
            popup.IsOpen = true;
            _popup = popup;
        }
    }
}
