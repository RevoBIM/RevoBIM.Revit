using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RevoBIM.Helpers;
using RevoBIM.Tools.QuickFilter;

namespace RevoBIM.UI.QuickFilter
{
    /// <summary>
    /// The table (port of qf_table.py). Its columns follow Revit's Visibility/Graphics, Filters tab: Enable Filter,
    /// Visibility, Projection/Surface Lines / Patterns / Transparency, Cut Lines / Patterns, Halftone. The line above the
    /// rows holds the one filter's graphics, or with a filter per row pushes an edit to every ticked row; a row's cell
    /// edits that row, or every selected row when it is one of several selected (Ctrl / Shift click the row).
    /// </summary>
    internal sealed partial class QfWindow
    {
        private enum C
        {
            Tick, Category, Value, Name, Enabled, Visible, ProjLine, ProjPattern, Transparency, CutLine, CutPattern, Halftone, Count,
        }

        /// <summary>Column widths in the order of <see cref="C"/>; 0 shares what is left.</summary>
        private static readonly double[] Widths = { 30, 118, 0, 0, 54, 58, 92, 92, 70, 92, 92, 58, 36 };
        private const double SharedMin = 120;

        private static readonly Dictionary<QfCell, C> CellColumns = new Dictionary<QfCell, C>
        {
            { QfCell.ProjLine, C.ProjLine }, { QfCell.ProjPattern, C.ProjPattern }, { QfCell.CutLine, C.CutLine }, { QfCell.CutPattern, C.CutPattern },
        };

        /// <summary>A Lines or Patterns cell: a button showing a colour swatch and a word or two.</summary>
        private sealed class CellButton
        {
            public Button Button;
            public Border Swatch;
            public TextBlock Text;
        }

        /// <summary>The graphics controls of one line of the table.</summary>
        private sealed class CellSet
        {
            public CheckBox Enabled, Visible, Halftone;
            public TextBox Transparency;
            public readonly Dictionary<QfCell, CellButton> Buttons = new Dictionary<QfCell, CellButton>();
        }

        /// <summary>One value row: a category and a family or type name in it, with the graphics of its own filter.</summary>
        private sealed class Row
        {
            public string Key, Category;
            public long CategoryId;
            public int Count;
            public QfGraphics Graphics;
            public Border Frame;
            public CheckBox Tick;
            public TextBox ValueBox, NameBox;
            public CellSet Cells;
        }

        private readonly List<Row> rows = new List<Row>();
        private List<string> selected = new List<string>();
        private string selectionAnchor;
        /// <summary>The cells of the line above the rows (Filter settings / All rows).</summary>
        private CellSet allCells;
        /// <summary>The code is setting the controls: their change handlers stand down.</summary>
        private bool painting;

        // ---------------------------------------------------------- scaffolding

        private void SetColumns(Grid grid)
        {
            grid.ColumnDefinitions.Clear();
            for (int i = 0; i < Widths.Length; i++)
            {
                var column = new ColumnDefinition();
                if (i == (int)C.Name && !Each) column.Width = new GridLength(0);
                else if (Widths[i] > 0) column.Width = new GridLength(Widths[i]);
                else
                {
                    column.Width = new GridLength(1, GridUnitType.Star);
                    column.MinWidth = SharedMin;
                }
                grid.ColumnDefinitions.Add(column);
            }
        }

        private static TextBlock Label(string text, string colour = "Text", bool bold = false, bool centre = false, bool wrap = false)
        {
            var label = new TextBlock { Text = text, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            if (bold) label.FontWeight = FontWeights.SemiBold;
            if (centre)
            {
                label.TextAlignment = TextAlignment.Center;
                label.HorizontalAlignment = HorizontalAlignment.Center;
            }
            if (wrap) label.TextWrapping = TextWrapping.Wrap;
            else label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.SetResourceReference(TextBlock.ForegroundProperty, colour + "Brush");
            return label;
        }

        private static void Place(Grid grid, UIElement element, C column, int row = 0, int columnSpan = 1, int rowSpan = 1)
        {
            Grid.SetColumn(element, (int)column);
            Grid.SetRow(element, row);
            Grid.SetColumnSpan(element, columnSpan);
            Grid.SetRowSpan(element, rowSpan);
            grid.Children.Add(element);
        }

        private void BuildHead()
        {
            headGrid.Children.Clear();
            headGrid.RowDefinitions.Clear();
            SetColumns(headGrid);
            headGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            headGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var tall = new[]
            {
                new KeyValuePair<C, string>(C.Category, "Category"), new KeyValuePair<C, string>(C.Value, "Value (contains)"),
                new KeyValuePair<C, string>(C.Name, "Filter name"), new KeyValuePair<C, string>(C.Enabled, "Enable Filter"),
                new KeyValuePair<C, string>(C.Visible, "Visibility"), new KeyValuePair<C, string>(C.Halftone, "Halftone"),
                new KeyValuePair<C, string>(C.Count, "#"),
            };
            foreach (KeyValuePair<C, string> heading in tall)
            {
                if (heading.Key == C.Name && !Each) continue;
                bool text = heading.Key == C.Category || heading.Key == C.Value || heading.Key == C.Name;
                TextBlock label = Label(heading.Value, "Text", bold: true, centre: !text, wrap: true);
                label.Margin = new Thickness(4);
                Place(headGrid, label, heading.Key, 0, rowSpan: 2);
            }
            Group("Projection/Surface", C.ProjLine, 3);
            Group("Cut", C.CutLine, 2);
            var under = new[]
            {
                new KeyValuePair<C, string>(C.ProjLine, "Lines"), new KeyValuePair<C, string>(C.ProjPattern, "Patterns"),
                new KeyValuePair<C, string>(C.Transparency, "Transparency"), new KeyValuePair<C, string>(C.CutLine, "Lines"),
                new KeyValuePair<C, string>(C.CutPattern, "Patterns"),
            };
            foreach (KeyValuePair<C, string> heading in under)
            {
                TextBlock label = Label(heading.Value, "Muted", centre: true);
                label.Margin = new Thickness(2, 2, 2, 4);
                Place(headGrid, label, heading.Key, 1);
            }
        }

        private void Group(string text, C first, int span)
        {
            var frame = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Margin = new Thickness(4, 3, 4, 0), Child = Label(text, "Text", bold: true, centre: true) };
            frame.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
            Place(headGrid, frame, first, 0, columnSpan: span);
        }

        // ---------------------------------------------------------- the graphics cells of a line

        private QfGraphics GraphicsOf(Row owner)
        {
            return owner == null ? allGraphics : owner.Graphics;
        }

        /// <summary>
        /// The graphics one edit lands on. The line above the rows (owner null): itself, kept as the starting point for
        /// new rows, and with a filter per row every ticked row. A row: itself, or every selected row when it is one of
        /// several selected.
        /// </summary>
        private List<QfGraphics> TargetsFor(Row owner)
        {
            if (owner == null)
            {
                var targets = new List<QfGraphics> { allGraphics };
                if (Each) targets.AddRange(rows.Where(r => r.Tick.IsChecked == true).Select(r => r.Graphics));
                return targets;
            }
            if (selected.Count > 1 && selected.Contains(owner.Key)) return rows.Where(r => selected.Contains(r.Key)).Select(r => r.Graphics).ToList();
            return new List<QfGraphics> { owner.Graphics };
        }

        /// <param name="owner">The row the controls belong to; null for the line above the rows.</param>
        private CellSet BuildCells(Grid grid, Row owner)
        {
            var cells = new CellSet
            {
                Enabled = Flag(grid, owner, C.Enabled, (g, on) => g.Enabled = on),
                Visible = Flag(grid, owner, C.Visible, (g, on) => g.Visible = on),
                Halftone = Flag(grid, owner, C.Halftone, (g, on) => g.Halftone = on),
            };
            foreach (KeyValuePair<QfCell, C> pair in CellColumns)
            {
                QfCell cell = pair.Key;
                var swatch = new Border
                {
                    Width = 10, Height = 10, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 5, 0),
                    VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
                };
                TextBlock text = Label(QfCore.NoOverride, "Muted");
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(swatch);
                content.Children.Add(text);
                var button = new Button { Content = content };
                button.SetResourceReference(FrameworkElement.StyleProperty, "Cell");
                button.Click += (s, a) => Guard("editor", () => OpenEditor(cell, owner, button));
                Place(grid, button, pair.Value);
                cells.Buttons[cell] = new CellButton { Button = button, Swatch = swatch, Text = text };
            }
            var box = new TextBox
            {
                Tag = "0-100", FontSize = 11, MinHeight = 24, Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(1),
                ToolTip = "Surface transparency 0-100 %. Blank = no override",
            };
            box.TextChanged += (s, a) => Guard("transparency", () =>
            {
                if (painting) return;
                int? value;
                bool ok = QfCore.ParseTransparency(box.Text, out value);
                box.SetResourceReference(Control.BorderBrushProperty, ok ? "EdgeBrush" : "RedBrush");
                // the box being typed in is left alone: repainting it would move the caret
                if (ok) Edit(owner, g => g.Transparency = value, typingIn: box);
            });
            Place(grid, box, C.Transparency);
            cells.Transparency = box;
            // with one filter for every row its graphics are on the line above; a row's own would change nothing
            if (owner != null && !Each)
            {
                foreach (Control control in new Control[] { cells.Enabled, cells.Visible, cells.Halftone, box }.Concat(cells.Buttons.Values.Select(b => (Control)b.Button)))
                {
                    control.IsEnabled = false;
                    control.ToolTip = null;
                }
            }
            return cells;
        }

        private CheckBox Flag(Grid grid, Row owner, C column, Action<QfGraphics, bool> set)
        {
            var box = new CheckBox { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            box.Click += (s, a) => Guard("flag", () =>
            {
                if (painting) return;
                bool on = box.IsChecked == true;
                Edit(owner, g => set(g, on));
            });
            Place(grid, box, column);
            return box;
        }

        /// <summary>Makes one change to every filter the owner's edit lands on, then redraws the table and what follows from it.</summary>
        private void Edit(Row owner, Action<QfGraphics> change, TextBox typingIn = null)
        {
            foreach (QfGraphics graphics in TargetsFor(owner)) change(graphics);
            AfterEdit(typingIn);
        }

        private void AfterEdit(TextBox typingIn = null)
        {
            PaintCells(allCells, allGraphics, typingIn);
            foreach (Row row in rows) PaintCells(row.Cells, row.Graphics, typingIn);
            Refresh();
        }

        private void PaintCells(CellSet cells, QfGraphics graphics, TextBox typingIn = null)
        {
            painting = true;
            try
            {
                cells.Enabled.IsChecked = graphics.Enabled;
                cells.Visible.IsChecked = graphics.Visible;
                cells.Halftone.IsChecked = graphics.Halftone;
                foreach (KeyValuePair<QfCell, CellButton> pair in cells.Buttons)
                {
                    QfRgb? colour;
                    bool overridden;
                    string text = QfCore.CellSummary(graphics, pair.Key, patternNames, out colour, out overridden);
                    CellButton cell = pair.Value;
                    cell.Text.Text = text;
                    cell.Text.SetResourceReference(TextBlock.ForegroundProperty, overridden ? "TextBrush" : "MutedBrush");
                    cell.Swatch.Visibility = colour == null ? Visibility.Collapsed : Visibility.Visible;
                    if (colour != null) cell.Swatch.Background = Brush(colour.Value);
                    if (cell.Button.IsEnabled) cell.Button.ToolTip = overridden ? text + " - click to change" : "No override - click to set";
                }
                if (!ReferenceEquals(cells.Transparency, typingIn))
                {
                    cells.Transparency.Text = graphics.Transparency == null ? "" : graphics.Transparency.ToString();
                    cells.Transparency.SetResourceReference(Control.BorderBrushProperty, "EdgeBrush");
                }
            }
            finally
            {
                painting = false;
            }
        }

        private static SolidColorBrush Brush(QfRgb rgb)
        {
            var brush = new SolidColorBrush(Color.FromRgb(rgb.R, rgb.G, rgb.B));
            brush.Freeze();
            return brush;
        }

        // ---------------------------------------------------------- the line above the rows

        private void BuildAllRow()
        {
            allGrid.Children.Clear();
            SetColumns(allGrid);
            TextBlock label = Label(Each ? "All rows" : "Filter settings", "Blue", bold: true);
            label.Margin = new Thickness(4, 0, 4, 0);
            label.ToolTip = Each ? "Changes here go to every ticked row" : "Graphics for the one filter";
            Place(allGrid, label, C.Category, columnSpan: 2);
            if (Each)
            {
                TextBlock hint = Label("edits here apply to every ticked row", "Muted");
                hint.Margin = new Thickness(4, 0, 4, 0);
                Place(allGrid, hint, C.Name);
            }
            allCells = BuildCells(allGrid, null);
            PaintCells(allCells, allGraphics);
        }

        // ---------------------------------------------------------- value rows

        /// <summary>The rows for the selection and the rule. A row that was there before keeps its tick, its edited value, its name and its graphics.</summary>
        private void BuildRows()
        {
            Dictionary<string, Row> old = rows.ToDictionary(r => r.Key);
            rowsPanel.Children.Clear();
            rows.Clear();
            foreach (QfGroup group in QfCore.GroupRows(data.Items, ruleMode))
            {
                Row before;
                old.TryGetValue(group.Key, out before);
                var row = new Row
                {
                    Key = group.Key, Category = group.Category, CategoryId = group.CategoryId, Count = group.Count,
                    Graphics = before != null ? before.Graphics : allGraphics.Clone(),
                };
                BuildRow(row, before, group.Value);
                rows.Add(row);
            }
            selected = selected.Where(key => rows.Any(r => r.Key == key)).ToList();
            emptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PaintSelection();
        }

        private void BuildRow(Row row, Row before, string value)
        {
            var grid = new Grid();
            SetColumns(grid);
            // transparent, not null, so a click on the bare row is seen
            row.Frame = new Border
            {
                CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 1, 0, 1), Padding = new Thickness(0, 2, 0, 2),
                BorderThickness = new Thickness(3, 0, 0, 0), BorderBrush = Brushes.Transparent, Background = Brushes.Transparent, Child = grid,
            };
            row.Frame.MouseLeftButtonDown += (s, a) => Guard("row", () => OnRowClick(row));

            row.Tick = new CheckBox
            {
                IsChecked = before == null || before.Tick.IsChecked == true,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            row.Tick.Click += (s, a) => Guard("tick", Refresh);
            Place(grid, row.Tick, C.Tick);

            TextBlock category = Label(row.Category, "Muted");
            category.Margin = new Thickness(4, 0, 4, 0);
            category.ToolTip = row.Category;
            Place(grid, category, C.Category);

            row.ValueBox = new TextBox
            {
                Text = before != null ? before.ValueBox.Text : value, Tag = "text to match", FontSize = 11, MinHeight = 24,
                Margin = new Thickness(2, 0, 2, 0), Padding = new Thickness(1), ToolTip = "Edit to widen or narrow the match (contains)",
            };
            row.ValueBox.TextChanged += (s, a) => Guard("value", Refresh);
            Place(grid, row.ValueBox, C.Value);

            row.NameBox = new TextBox
            {
                Text = before != null ? before.NameBox.Text : "", FontSize = 11, MinHeight = 24, Margin = new Thickness(2, 0, 2, 0),
                Padding = new Thickness(1), ToolTip = "Leave blank to use the name shown in grey",
                Visibility = Each ? Visibility.Visible : Visibility.Collapsed,
            };
            row.NameBox.TextChanged += (s, a) => Guard("row name", Refresh);
            Place(grid, row.NameBox, C.Name);

            Place(grid, Label("x" + row.Count, "Muted", centre: true), C.Count);
            row.Cells = BuildCells(grid, row);
            PaintCells(row.Cells, row.Graphics);
            rowsPanel.Children.Add(row.Frame);
        }

        private List<QfRowInput> SpecRows()
        {
            return rows.Select(r => new QfRowInput
            {
                Key = r.Key, Category = r.Category, CategoryId = r.CategoryId, Value = r.ValueBox.Text ?? "",
                Ticked = r.Tick.IsChecked == true, Name = r.NameBox.Text, Graphics = r.Graphics,
            }).ToList();
        }

        /// <summary>In grey in each row's name box, the name the row will get; a red edge and a reason on a row that needs attention.</summary>
        private void PaintRowNames(List<QfSpec> specs, Dictionary<string, string> rowErrors)
        {
            Dictionary<string, string> made = specs.ToDictionary(s => s.Key, s => s.Name);
            foreach (Row row in rows)
            {
                string name, why;
                row.NameBox.Tag = made.TryGetValue(row.Key, out name) ? name : "";
                if (rowErrors.TryGetValue(row.Key, out why))
                {
                    row.Frame.SetResourceReference(Border.BorderBrushProperty, "RedBrush");
                    row.Frame.ToolTip = why;
                }
                else
                {
                    row.Frame.BorderBrush = Brushes.Transparent;
                    row.Frame.ToolTip = null;
                }
            }
        }

        // ---------------------------------------------------------- row selection (click the row; Ctrl and Shift as in Revit's tables)

        private void OnRowClick(Row row)
        {
            bool shift = RevoChrome.ShiftDown();
            selected = QfCore.SelectRows(rows.Select(r => r.Key).ToList(), selected, row.Key, selectionAnchor, RevoChrome.CtrlDown(), shift);
            if (!shift) selectionAnchor = row.Key;
            PaintSelection();
            Refresh();
        }

        private void PaintSelection()
        {
            foreach (Row row in rows)
            {
                if (selected.Contains(row.Key)) row.Frame.SetResourceReference(Border.BackgroundProperty, "SelectBrush");
                else row.Frame.Background = Brushes.Transparent;
            }
        }
    }
}
