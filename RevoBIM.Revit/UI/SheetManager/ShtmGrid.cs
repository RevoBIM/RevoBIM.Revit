using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.Tools.SheetManager;

using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Grid = System.Windows.Controls.Grid;

namespace RevoBIM.UI.SheetManager
{
    /// <summary>
    /// The sheet table: columns, cell converters, header search boxes, Excel style tick filters, sorting and the group rows (port of
    /// shtm_grid.py). Every column binds the row itself with a converter keyed by the column, so columns that only exist once the model
    /// is read are possible.
    /// </summary>
    public static class ShtmGrid
    {
        public static readonly string[] SortBrushes = { "OrangeBrush", "BlueBrush", "GreenBrush", "VioletBrush", "TealBrush", "AmberBrush" };
        public static readonly string[] DupBrushes = { "DupBg1", "DupBg2", "DupBg3", "DupBg4", "DupBg5", "DupBg6" };
        public static readonly string[] GroupBrushes = { "GroupL1Bg", "GroupL2Bg", "GroupL3Bg", "GroupL4Bg", "GroupL5Bg", "GroupL6Bg" };
        public static readonly string[] BandBrushes = { "BandL1Bg", "BandL2Bg", "BandL3Bg", "BandL4Bg", "BandL5Bg", "BandL6Bg" };

        public static readonly Dictionary<string, string> StateBrushes = new Dictionary<string, string>
        {
            { "created", "CreatedBg" }, { "failed", "RefusedBg" }, { "refused", "RefusedBg" }, { "edited", "StagedBg" },
            { "imported", "ImportBg" }, { "copied", "CopiedBg" }, { "readonly", "ReadOnlyBg" },
        };

        public const double WidthFloor = 110.0;
        public const double WidthCeiling = 420.0;

        /// <summary>Reads the value out: a heading's label and its open/close affordance, else the pending or the sheet's own value.</summary>
        private sealed class CellConverter : IValueConverter
        {
            private readonly string key;
            private readonly int index;
            private readonly IShtmCellStore store;

            public CellConverter(string key, int index, IShtmCellStore store)
            {
                this.key = key;
                this.index = index;
                this.store = store;
            }

            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            {
                var row = value as ShtmRow;
                if (row == null) return "";
                try
                {
                    if (row.Kind == "group")
                    {
                        if (index == 0)
                            return string.Concat(Enumerable.Repeat("      ", row.Level)) + (row.Expanded ? "\u25BE" : "\u25B8") + "  " + row.Label;
                        if (index == 1) return (row.Expanded ? "[ \u2212 ]  Collapse" : "[ + ]  Expand") + "   (" + row.Count + ")";
                        return "";
                    }
                    if (store != null && row.Sheet != null)
                    {
                        string held = store.Get(row.Sheet.Key, key);
                        if (held != null) return held;
                    }
                    string text;
                    return row.Values != null && row.Values.TryGetValue(key, out text) ? text ?? "" : "";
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
        }

        /// <summary>The cell's background from its state: refused, staged, imported, copied, a duplicate highlight, not editable.</summary>
        private sealed class PendingConverter : IValueConverter
        {
            private readonly string key;
            private readonly IShtmCellStore store;
            private readonly Dictionary<string, Dictionary<string, int>> highlights;

            public PendingConverter(string key, IShtmCellStore store, Dictionary<string, Dictionary<string, int>> highlights)
            {
                this.key = key;
                this.store = store;
                this.highlights = highlights ?? new Dictionary<string, Dictionary<string, int>>();
            }

            public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            {
                try
                {
                    var row = value as ShtmRow;
                    if (row == null || row.Kind != "sheet" || row.Sheet == null) return Brushes.Transparent;
                    ShtmSheet sheet = row.Sheet;
                    string state = store.StateOf(sheet.Key, key);
                    string brush;
                    if (state != null && StateBrushes.TryGetValue(state, out brush)) return ShtmUi.PaletteBrush(brush);
                    Dictionary<string, int> groups;
                    int group;
                    if (highlights.TryGetValue(key, out groups) && groups.TryGetValue((store.ValueOf(sheet, key) ?? "").Trim().ToLowerInvariant(), out group))
                        return ShtmUi.PaletteBrush(DupBrushes[group % DupBrushes.Length]);
                    if (sheet.ReadOnly.Contains(key)) return ShtmUi.PaletteBrush(StateBrushes["readonly"]);
                }
                catch (Exception)
                {
                }
                return Brushes.Transparent;
            }

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            {
                return null;
            }
        }

        /// <summary>A Border round a TextBlock: the Border carries the sorted column's colour bar and the pending tint.</summary>
        private static DataTemplate CellTemplate(string key, ShtmGridState state, IShtmCellStore store,
                                                 Dictionary<string, Dictionary<string, int>> highlights, int columnIndex)
        {
            var shell = new FrameworkElementFactory(typeof(Border));
            int index = state != null ? state.SortIndex(key) : -1;
            if (index >= 0 && index < SortBrushes.Length)
            {
                shell.SetResourceReference(Border.BorderBrushProperty, SortBrushes[index]);
                shell.SetValue(Border.BorderThicknessProperty, new Thickness(2, 0, 2, 0));
            }
            else
            {
                shell.SetValue(Border.BorderThicknessProperty, new Thickness(0));
            }
            if (store != null)
                shell.SetBinding(Border.BackgroundProperty, new Binding(".") { Converter = new PendingConverter(key, store, highlights) });
            shell.SetValue(Border.PaddingProperty, new Thickness(2, 0, 2, 0));
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new Binding(".") { Converter = new CellConverter(key, columnIndex, store) });
            text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            shell.AppendChild(text);
            return new DataTemplate { VisualTree = shell };
        }

        public static void BuildColumns(DataGrid grid, ShtmGridState state, Action<bool> onChange, Func<string, Dictionary<string, int>> distinctFor,
                                        IShtmCellStore store = null, Dictionary<string, Dictionary<string, int>> highlights = null,
                                        Func<string, ContextMenu> menuFor = null, Dictionary<string, double> widths = null)
        {
            grid.Columns.Clear();
            for (int index = 0; index < state.Columns.Count; index++)
            {
                string key = state.Columns[index];
                var column = new DataGridTemplateColumn
                {
                    Header = HeaderElement(key, state, onChange, distinctFor, menuFor),
                    CellTemplate = CellTemplate(key, state, store, highlights, index),
                    CanUserSort = true,
                    SortMemberPath = key,
                    MinWidth = index == 0 ? 240 : 110,
                };
                double width;
                if (widths != null && widths.TryGetValue(key, out width)) column.Width = new DataGridLength(width);
                else column.Width = new DataGridLength(index == 0 ? 2.0 : 1.6, DataGridLengthUnitType.Star);
                grid.Columns.Add(column);
            }
        }

        /// <summary>Measure once and freeze the result in pixels, between a floor and a ceiling.</summary>
        public static Dictionary<string, double> Autofit(DataGrid grid)
        {
            var widths = new Dictionary<string, double>(StringComparer.Ordinal);
            try
            {
                foreach (DataGridColumn column in grid.Columns)
                    if (!string.IsNullOrEmpty(column.SortMemberPath)) column.Width = new DataGridLength(1.0, DataGridLengthUnitType.Auto);
                grid.UpdateLayout();
                foreach (DataGridColumn column in grid.Columns)
                {
                    string key = column.SortMemberPath ?? "";
                    if (key.Length == 0) continue;
                    double measured = column.ActualWidth + 12.0;
                    widths[key] = Math.Max(WidthFloor, Math.Min(WidthCeiling, measured));
                    column.Width = new DataGridLength(widths[key]);
                }
            }
            catch (Exception)
            {
            }
            return widths;
        }

        /// <summary>
        /// Sort through the DataGrid's own Sorting event, and cancel its sort: a header is a ButtonBase that captures the mouse, so this
        /// is the one route that fires for a click anywhere in it - and a CollectionView sort knows nothing about group rows.
        /// </summary>
        public static void WireSorting(DataGrid grid, Func<ShtmGridState> state, Action<bool> onChange)
        {
            grid.Sorting += (s, e) => ShtmUi.Safe(() =>
            {
                e.Handled = true;
                string key = e.Column == null ? "" : e.Column.SortMemberPath ?? "";
                ShtmGridState current = state();
                if (key.Length == 0 || current == null) return;
                current.ToggleSort(key, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                current.Collapsed = new HashSet<string>(StringComparer.Ordinal);
                onChange(true);
            });
        }

        public static string HeaderText(string key, ShtmGridState state)
        {
            int index = state.SortIndex(key);
            if (index < 0) return key;
            return key + "  " + (index + 1) + (state.SortUp(key) ? "\u25B2" : "\u25BC");
        }

        private static FrameworkElement HeaderElement(string key, ShtmGridState state, Action<bool> onChange, Func<string, Dictionary<string, int>> distinctFor,
                                                      Func<string, ContextMenu> menuFor)
        {
            var outer = new Border
            {
                Background = Brushes.Transparent, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(3), Padding = new Thickness(3, 1, 1, 1),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ToolTip = "Click to sort by " + key + " and group by it. Shift-click another heading for a second level.",
            };
            int index = state.SortIndex(key);
            if (index >= 0 && index < SortBrushes.Length) outer.SetResourceReference(Border.BorderBrushProperty, SortBrushes[index]);
            else outer.BorderBrush = Brushes.Transparent;
            if (menuFor != null)
            {
                try
                {
                    outer.ContextMenu = menuFor(key);
                }
                catch (Exception)
                {
                }
            }
            var shell = new StackPanel { Orientation = Orientation.Vertical };
            outer.Child = shell;
            var line = new Grid();
            line.ColumnDefinitions.Add(ShtmUi.Column("*"));
            line.ColumnDefinitions.Add(ShtmUi.Column("auto"));
            var title = new TextBlock { Text = HeaderText(key, state), Margin = new Thickness(2, 0, 2, 3), Cursor = Cursors.Hand };
            ShtmUi.Styled(title, "Lbl.Body");
            if (index >= 0) title.SetResourceReference(TextBlock.ForegroundProperty, SortBrushes[Math.Min(index, SortBrushes.Length - 1)]);
            Grid.SetColumn(title, 0);
            line.Children.Add(title);
            Button caret = ShtmUi.ButtonOf("\u25BE", "Btn.Flat", new Thickness(0, 0, 0, 3), 22);
            caret.MinHeight = 18;
            caret.Height = 18;
            caret.ToolTip = "Filter";
            Grid.SetColumn(caret, 1);
            line.Children.Add(caret);
            Popup popup = FilterPopup(key, state, onChange, distinctFor, caret);
            line.Children.Add(popup);
            caret.Click += ShtmUi.Click(() => popup.IsOpen = !popup.IsOpen);
            shell.Children.Add(line);

            var search = ShtmUi.TextBoxOf("search", null, "Txt.Small");
            string held;
            search.Text = state.Searches.TryGetValue(key, out held) ? held : "";
            var timer = ShtmUi.Debounce(250, () => onChange(false));
            search.TextChanged += (s, e) => ShtmUi.Safe(() =>
            {
                state.Searches[key] = search.Text ?? "";
                ShtmUi.Restart(timer);
            });
            shell.Children.Add(search);
            return outer;
        }

        private static Popup FilterPopup(string key, ShtmGridState state, Action<bool> onChange, Func<string, Dictionary<string, int>> distinctFor, Button target)
        {
            var popup = new Popup { Placement = PlacementMode.Bottom, PlacementTarget = target, StaysOpen = false, AllowsTransparency = true };
            var shell = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), MinWidth = 240, Padding = new Thickness(8) };
            shell.SetResourceReference(Border.BackgroundProperty, "CardBg");
            shell.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
            var body = new StackPanel();
            var search = ShtmUi.TextBoxOf("search these values", null, "Txt.Small");
            body.Children.Add(search);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
            Button allButton = ShtmUi.ButtonOf("All", "Btn.Flat", new Thickness(0, 0, 6, 0), 60);
            Button noneButton = ShtmUi.ButtonOf("None", "Btn.Flat", new Thickness(0), 60);
            allButton.MinHeight = 24;
            noneButton.MinHeight = 24;
            buttons.Children.Add(allButton);
            buttons.Children.Add(noneButton);
            body.Children.Add(buttons);
            var listing = new ListBox { MaxHeight = 260 };
            ShtmUi.Styled(listing, "Lst.Flat");
            body.Children.Add(listing);
            shell.Child = body;
            popup.Child = shell;

            var boxes = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
            bool filling = false;

            Action paintCaret = () =>
            {
                try
                {
                    bool on = state.Filters.ContainsKey(key);
                    target.Content = on ? "\u25BC\u2022" : "\u25BC";
                    target.SetResourceReference(Control.ForegroundProperty, on ? "OrangeBrush" : "MutedBrush");
                }
                catch (Exception)
                {
                }
            };
            Func<List<string>> every = () => distinctFor(key).Keys.OrderBy(v => v, ShtmCore.Natural).ToList();
            Action collect = () =>
            {
                var chosen = new HashSet<string>(boxes.Where(p => p.Value.IsChecked == true).Select(p => p.Key), StringComparer.Ordinal);
                HashSet<string> allowed;
                if (state.Filters.TryGetValue(key, out allowed) && allowed != null)
                    foreach (string value in allowed)
                        if (!boxes.ContainsKey(value)) chosen.Add(value);
                var all = new HashSet<string>(every(), StringComparer.Ordinal);
                if (chosen.SetEquals(all)) state.Filters.Remove(key);
                else state.Filters[key] = chosen;
                // rows only: rebuilding the columns would tear down the header this popup lives in
                onChange(false);
                paintCaret();
            };
            Action<string> fill = needle =>
            {
                filling = true;
                try
                {
                    listing.Items.Clear();
                    boxes.Clear();
                    Dictionary<string, int> counts = distinctFor(key);
                    HashSet<string> allowed;
                    state.Filters.TryGetValue(key, out allowed);
                    foreach (string value in counts.Keys.OrderBy(v => v, ShtmCore.Natural))
                    {
                        string label = value.Length > 0 ? value : ShtmGridState.BlankLabel;
                        if (!string.IsNullOrEmpty(needle) && label.ToLowerInvariant().IndexOf(needle.ToLowerInvariant(), StringComparison.Ordinal) < 0) continue;
                        var item = new ListBoxItem();
                        ShtmUi.Styled(item, "Lst.Item");
                        CheckBox box = ShtmUi.CheckBoxOf(label + "   (" + counts[value] + ")", allowed == null || allowed.Contains(value));
                        box.Checked += (s, e) => ShtmUi.Safe(() =>
                        {
                            if (!filling) collect();
                        });
                        box.Unchecked += (s, e) => ShtmUi.Safe(() =>
                        {
                            if (!filling) collect();
                        });
                        boxes[value] = box;
                        item.Content = box;
                        listing.Items.Add(item);
                    }
                }
                finally
                {
                    filling = false;
                }
            };
            popup.Opened += (s, e) => ShtmUi.Safe(() =>
            {
                if (popup.IsOpen) fill(search.Text ?? "");
            });
            search.TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, e) => ShtmUi.Safe(() => fill(search.Text ?? "")));
            allButton.Click += ShtmUi.Click(() =>
            {
                state.Filters.Remove(key);
                fill(search.Text ?? "");
                onChange(false);
                paintCaret();
            });
            noneButton.Click += ShtmUi.Click(() =>
            {
                state.Filters[key] = new HashSet<string>(StringComparer.Ordinal);
                fill(search.Text ?? "");
                onChange(false);
                paintCaret();
            });
            popup.Closed += (s, e) => ShtmUi.Safe(collect);
            if (state.Filters.ContainsKey(key)) Dispatch(paintCaret, target);
            return popup;
        }

        private static void Dispatch(Action action, FrameworkElement element)
        {
            try
            {
                element.Dispatcher.BeginInvoke(action);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Group rows banded per top-level group and bold; the rows under a heading carry a soft tint of the same colour.</summary>
        public static void PaintRow(DataGridRow element, ShtmRow item)
        {
            try
            {
                int? band = item == null ? null : item.Band;
                if (item != null && item.Kind == "group")
                {
                    int index = band ?? item.Level;
                    element.SetResourceReference(Control.BackgroundProperty, GroupBrushes[index % GroupBrushes.Length]);
                    element.FontWeight = FontWeights.Bold;
                }
                else if (band != null)
                {
                    element.SetResourceReference(Control.BackgroundProperty, BandBrushes[band.Value % BandBrushes.Length]);
                    element.FontWeight = FontWeights.Normal;
                }
                else
                {
                    element.ClearValue(Control.BackgroundProperty);
                    element.FontWeight = FontWeights.Normal;
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
