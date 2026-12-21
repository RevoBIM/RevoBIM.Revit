using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using RevoBIM.Tools.QuickFilter;

namespace RevoBIM.UI.QuickFilter
{
    /// <summary>
    /// The override editor (port of qf_editor.py): opens under the Lines or Patterns cell clicked. Every change lands at
    /// once on every filter the cell stands for and the table redraws, so the table is the preview. A Popup, not a
    /// window: it closes on a click outside.
    /// </summary>
    internal sealed partial class QfWindow
    {
        private static readonly QfRgb[] Swatches =
        {
            new QfRgb(0, 0, 0), new QfRgb(128, 128, 128), new QfRgb(192, 192, 192), new QfRgb(255, 255, 255),
            new QfRgb(255, 0, 0), new QfRgb(255, 128, 0), new QfRgb(255, 255, 0), new QfRgb(0, 160, 0),
            new QfRgb(0, 200, 200), new QfRgb(0, 0, 255), new QfRgb(160, 0, 200), new QfRgb(255, 0, 255),
            new QfRgb(128, 64, 0), new QfRgb(0, 96, 128), new QfRgb(255, 192, 203), new QfRgb(180, 220, 120),
        };

        /// <summary>Makes a change to every filter the open editor stands for. Each editor has its own, so one that is closing cannot write to the next one's filters.</summary>
        private delegate void Change(Action<QfGraphics> change);

        private void OpenEditor(QfCell cell, Row owner, UIElement anchor)
        {
            editorPopup.IsOpen = false;
            List<QfGraphics> targets = TargetsFor(owner);
            Change apply = change =>
            {
                foreach (QfGraphics graphics in targets) change(graphics);
                AfterEdit();
            };
            QfGraphics shown = GraphicsOf(owner);
            string who = owner == null ? (Each ? "all ticked rows" : "the filter")
                       : targets.Count > 1 ? targets.Count + " selected rows"
                       : owner.Category + " : " + owner.ValueBox.Text;
            string title = cell == QfCell.ProjLine ? "Projection lines"
                         : cell == QfCell.CutLine ? "Cut lines"
                         : cell == QfCell.ProjPattern ? "Projection / surface patterns"
                         : "Cut patterns";

            editorPanel.Children.Clear();
            editorPanel.Children.Add(EditorText(title, "Orange", bold: true, size: 13));
            editorPanel.Children.Add(EditorText("Applies to " + who, "Muted"));
            QfLine line = shown.Line(cell);
            editorPanel.Children.Add(line != null ? LineEditor(cell, line, apply) : PatternEditor(cell, shown, apply));
            editorPanel.Children.Add(EditorFooter(cell, targets));
            editorPopup.PlacementTarget = anchor;
            editorPopup.IsOpen = true;
        }

        private void CloseEditor()
        {
            editorPopup.IsOpen = false;
        }

        // ---------------------------------------------------------- pieces

        private static TextBlock EditorText(string text, string colour = "Text", bool bold = false, double size = 11)
        {
            var block = new TextBlock { Text = text, FontSize = size, Margin = new Thickness(0, 0, 0, 4) };
            if (bold) block.FontWeight = FontWeights.SemiBold;
            block.SetResourceReference(TextBlock.ForegroundProperty, colour + "Brush");
            return block;
        }

        private static TextBlock EditorLabel(string text)
        {
            TextBlock label = EditorText(text, "Text", bold: true);
            label.Margin = new Thickness(0, 8, 0, 4);
            return label;
        }

        private static ToggleButton Segment(string text, bool on)
        {
            var button = new ToggleButton { Content = text, FontSize = 11, Padding = new Thickness(7, 3, 7, 3), Margin = new Thickness(0, 0, 4, 4), IsChecked = on };
            button.SetResourceReference(FrameworkElement.StyleProperty, "Seg");
            return button;
        }

        /// <summary>A set of segments of which one is on: a click turns it on, the others off, and hands its value over.</summary>
        private WrapPanel Choice<T>(IEnumerable<KeyValuePair<string, T>> options, T current, Action<T> chosen)
        {
            var panel = new WrapPanel();
            var buttons = new List<ToggleButton>();
            foreach (KeyValuePair<string, T> option in options)
            {
                T value = option.Value;
                ToggleButton button = Segment(option.Key, EqualityComparer<T>.Default.Equals(value, current));
                button.Click += (s, a) => Guard("choice", () =>
                {
                    foreach (ToggleButton other in buttons) other.IsChecked = ReferenceEquals(other, button);
                    chosen(value);
                });
                buttons.Add(button);
                panel.Children.Add(button);
            }
            return panel;
        }

        /// <summary>Swatches, a #RRGGBB box (Enter or leaving the box applies it) and No override.</summary>
        private StackPanel ColourSection(QfRgb? current, Change apply, Action<QfGraphics, QfRgb?> set)
        {
            var section = new StackPanel();
            section.Children.Add(EditorLabel("Colour"));
            var hex = new TextBox
            {
                Width = 90, Tag = "#RRGGBB", FontSize = 11, MinHeight = 26, Padding = new Thickness(1),
                Text = current == null ? "" : current.Value.Hex(), ToolTip = "Type a colour as #RRGGBB, Enter to apply",
            };
            ToggleButton none = Segment("No override", current == null);
            none.Margin = new Thickness(6, 0, 0, 0);
            Action<QfRgb?> choose = colour =>
            {
                current = colour;
                hex.Text = colour == null ? "" : colour.Value.Hex();
                hex.SetResourceReference(Control.BorderBrushProperty, "EdgeBrush");
                none.IsChecked = colour == null;
                apply(g => set(g, colour));
            };

            var swatches = new WrapPanel { MaxWidth = 260 };
            foreach (QfRgb swatch in Swatches)
            {
                QfRgb colour = swatch;
                var button = new Button { Background = Brush(colour), ToolTip = colour.Hex() };
                button.SetResourceReference(FrameworkElement.StyleProperty, "Swatch");
                button.Click += (s, a) => Guard("swatch", () => choose(colour));
                swatches.Children.Add(button);
            }
            section.Children.Add(swatches);

            // Enter always applies; leaving the box applies only a colour that is new, so a box that loses the focus as
            // the editor closes does not write its old colour back over a Clear overrides
            Action<bool> typed = always =>
            {
                QfRgb? colour = QfRgb.Parse(hex.Text);
                if (hex.Text.Trim().Length > 0 && colour == null) hex.SetResourceReference(Control.BorderBrushProperty, "RedBrush");
                else if (always || !Nullable.Equals(colour, current)) choose(colour);
            };
            hex.KeyDown += (s, a) => Guard("colour", () =>
            {
                if (a.Key != Key.Return) return;
                typed(true);
                a.Handled = true;
            });
            hex.LostFocus += (s, a) => Guard("colour", () => typed(false));
            none.Click += (s, a) => Guard("colour", () => choose(null));

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(hex);
            row.Children.Add(none);
            section.Children.Add(row);
            return section;
        }

        /// <summary>A search box over the list of patterns, No override first.</summary>
        private StackPanel PatternList(IList<QfPattern> items, long? current, Action<long?> chosen, double height = 150)
        {
            var section = new StackPanel { MinWidth = 260 };
            section.Children.Add(EditorLabel("Pattern"));
            var search = new TextBox { Tag = "search patterns", FontSize = 11, MinHeight = 26, Padding = new Thickness(1), Margin = new Thickness(0, 0, 0, 4) };
            var list = new ListBox { Height = height };
            list.SetResourceReference(FrameworkElement.StyleProperty, "PickList");
            bool filling = false;
            Action fill = () =>
            {
                filling = true;
                try
                {
                    list.Items.Clear();
                    string term = search.Text.Trim().ToLowerInvariant();
                    var none = new ListBoxItem { Content = "No override" };
                    list.Items.Add(none);
                    if (current == null) list.SelectedItem = none;
                    foreach (QfPattern pattern in items.Where(p => term.Length == 0 || p.Name.ToLowerInvariant().Contains(term)))
                    {
                        var item = new ListBoxItem { Content = pattern.Name + (pattern.Target.Length > 0 ? "   (" + pattern.Target + ")" : ""), Tag = pattern.Id };
                        list.Items.Add(item);
                        if (pattern.Id == current) list.SelectedItem = item;
                    }
                }
                finally
                {
                    filling = false;
                }
            };
            search.TextChanged += (s, a) => Guard("pattern search", fill);
            list.SelectionChanged += (s, a) => Guard("pattern", () =>
            {
                var item = list.SelectedItem as ListBoxItem;
                if (filling || item == null) return;
                current = item.Tag as long?;
                chosen(current);
            });
            fill();
            var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = list };
            frame.SetResourceReference(Border.BackgroundProperty, "FieldBrush");
            frame.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
            section.Children.Add(search);
            section.Children.Add(frame);
            return section;
        }

        // ---------------------------------------------------------- lines: colour, pattern, weight

        private StackPanel LineEditor(QfCell cell, QfLine line, Change apply)
        {
            var editor = new StackPanel();
            editor.Children.Add(ColourSection(line.Color, apply, (g, colour) => g.Line(cell).Color = colour));
            editor.Children.Add(PatternList(patterns.Lines, line.Pattern, id => apply(g => g.Line(cell).Pattern = id)));
            editor.Children.Add(EditorLabel("Weight"));
            var weights = new List<KeyValuePair<string, int?>> { new KeyValuePair<string, int?>("No override", null) };
            weights.AddRange(Enumerable.Range(1, 16).Select(w => new KeyValuePair<string, int?>(w.ToString(), w)));
            WrapPanel choice = Choice(weights, line.Weight, weight => apply(g => g.Line(cell).Weight = weight));
            choice.MaxWidth = 280;
            editor.Children.Add(choice);
            return editor;
        }

        // ---------------------------------------------------------- patterns: foreground and background, side by side

        private Grid PatternEditor(QfCell cell, QfGraphics shown, Change apply)
        {
            var grid = new Grid();
            var visibility = new[]
            {
                new KeyValuePair<string, bool?>("No override", null), new KeyValuePair<string, bool?>("Visible", true),
                new KeyValuePair<string, bool?>("Hidden", false),
            };
            for (int i = 0; i < 2; i++)
            {
                int index = i;   // 0 foreground, 1 background
                QfFill fill = shown.Fills(cell)[index];
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var side = new StackPanel { Margin = new Thickness(0, 0, index == 0 ? 14 : 0, 0) };
                TextBlock heading = EditorText(index == 0 ? "Foreground" : "Background", "Blue", bold: true, size: 12);
                heading.Margin = new Thickness(0, 6, 0, 0);
                side.Children.Add(heading);
                WrapPanel visible = Choice(visibility, fill.Visible, value => apply(g => g.Fills(cell)[index].Visible = value));
                visible.Margin = new Thickness(0, 4, 0, 0);
                side.Children.Add(visible);
                side.Children.Add(ColourSection(fill.Color, apply, (g, colour) => g.Fills(cell)[index].Color = colour));
                side.Children.Add(PatternList(patterns.Fills, fill.Pattern, id => apply(g => g.Fills(cell)[index].Pattern = id), 130));
                Grid.SetColumn(side, index);
                grid.Children.Add(side);
            }
            return grid;
        }

        // ---------------------------------------------------------- footer

        private StackPanel EditorFooter(QfCell cell, List<QfGraphics> targets)
        {
            var clear = new Button { Content = "Clear overrides" };
            clear.SetResourceReference(FrameworkElement.StyleProperty, "BtnGhost");
            clear.Click += (s, a) => Guard("clear", () =>
            {
                CloseEditor();
                foreach (QfGraphics graphics in targets) graphics.Clear(cell);
                AfterEdit();
            });
            var done = new Button { Content = "Done", Margin = new Thickness(8, 0, 0, 0) };
            done.SetResourceReference(FrameworkElement.StyleProperty, "BtnGreen");
            done.Click += (s, a) => Guard("done", CloseEditor);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            row.Children.Add(clear);
            row.Children.Add(done);
            return row;
        }
    }
}
