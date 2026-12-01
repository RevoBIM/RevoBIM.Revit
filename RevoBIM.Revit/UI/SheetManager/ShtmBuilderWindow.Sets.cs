using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.Tools.SheetManager;

using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Control = System.Windows.Controls.Control;
using Grid = System.Windows.Controls.Grid;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.SheetManager
{
    public sealed partial class ShtmBuilderWindow
    {
        // ============ column three: the table of sets ============
        //
        // Every editable cell sits in a shell that lights up when picked. Cells are named (row uid, key) so a name survives rows being
        // added or taken out above it; the rules work on (row index, key).
        //   click - pick that cell; ctrl-click - add or take out; shift-click - the rectangle from the last pick; click a heading - the
        //   whole column; Ctrl+Enter - this cell's value into every picked cell; Enter / Shift+Enter - down / up; Esc - just this cell.

        private List<double> Widths()
        {
            if (colWidths != null && colWidths.Count == 6 + parameters.Count) return new List<double>(colWidths);
            return DefaultWidths();
        }

        private List<double> DefaultWidths()
        {
            var widths = new List<double> { WStripe, WTemplate, WNumber, WName, WView };
            widths.AddRange(parameters.Select(p => WParam));
            widths.Add(WActions);
            return widths;
        }

        /// <summary>Each column as wide as its heading and the longest thing in it. True when the widths changed.</summary>
        private bool MeasureColumns()
        {
            ShtmFinds finds = Finds();
            var wanted = new List<double?> { null };
            var templateTexts = new List<Tuple<string, double, bool>> { Tuple.Create("View template", 11.5, true), Tuple.Create("and its set", 10.5, false) };
            for (int position = 0; position < rows.Count; position++)
            {
                templateTexts.Add(Tuple.Create(rows[position].TemplateName, 12.5, false));
                templateTexts.Add(Tuple.Create(rows[position].Type + "  \u00B7  set " + (position + 1) + "  \u00B7  from preset", 11.0, false));
            }
            wanted.Add(Widest(templateTexts) + 14);
            foreach (string key in keys)
            {
                List<Tuple<string, double, bool>> texts;
                double pad;
                if (ShtmBatchRules.IsFixed(key))
                {
                    texts = new List<Tuple<string, double, bool>>
                    {
                        Tuple.Create(ShtmBatchRules.CellLabel(key), 11.5, true), Tuple.Create("replaces \u201C" + finds.Get(key) + "\u201D", 10.5, false),
                        Tuple.Create("no find text - kept as is", 10.5, false),
                    };
                    pad = 26;
                }
                else
                {
                    texts = new List<Tuple<string, double, bool>> { Tuple.Create(key, 11.5, true), Tuple.Create("keeps each sheet's if blank", 10.5, false) };
                    pad = 26 + 34;
                }
                foreach (ShtmSetRow row in rows) texts.Add(Tuple.Create(ShtmBatchRules.CellValue(row, key), 12.5, false));
                wanted.Add(Widest(texts) + pad);
            }
            wanted.Add(null);
            List<double> widths = ShtmBatchRules.FitWidths(DefaultWidths(), wanted);
            bool changed = colWidths == null || !widths.SequenceEqual(colWidths);
            colWidths = widths;
            return changed;
        }

        private int KeyColumn(string key)
        {
            return 2 + keys.IndexOf(key);
        }

        private void BuildConfirmHeader()
        {
            var header = F<Grid>("ConfirmHeader");
            header.ColumnDefinitions.Clear();
            header.Children.Clear();
            headerHints.Clear();
            headerCells.Clear();
            foreach (double width in Widths()) header.ColumnDefinitions.Add(ShtmUi.Column(width));
            // the rows always show a vertical scroll bar; the heading carries the same width so both scroll as far sideways
            header.ColumnDefinitions.Add(ShtmUi.Column(SystemParameters.VerticalScrollBarWidth));
            Border title = Heading("View template", "and its set", null);
            Grid.SetColumn(title, 1);
            header.Children.Add(title);
            foreach (string key in keys)
            {
                Border cell;
                if (ShtmBatchRules.IsFixed(key))
                {
                    cell = Heading(ShtmBatchRules.CellLabel(key), "", key);
                    ((TextBlock)((StackPanel)cell.Child).Children[0]).SetResourceReference(TextBlock.ForegroundProperty, FindColours[key][0]);
                }
                else
                {
                    cell = Heading(key, "keeps each sheet's if blank", key);
                    cell.ToolTip = key + "\nClick to pick the whole column";
                }
                Grid.SetColumn(cell, KeyColumn(key));
                header.Children.Add(cell);
            }
        }

        /// <summary>A two-line heading; for the replacements the second line says what text it replaces.</summary>
        private Border Heading(string text, string hint, string key)
        {
            var shell = new Border { Background = Brushes.Transparent, Padding = new Thickness(4, 0, 6, 4), CornerRadius = new CornerRadius(3) };
            var panel = new StackPanel();
            TextBlock caption = ShtmUi.TextBlockOf(text, "Lbl.Section");
            caption.FontSize = 11.5;
            caption.TextTrimming = TextTrimming.CharacterEllipsis;
            panel.Children.Add(caption);
            TextBlock line = ShtmUi.TextBlockOf(hint, "Lbl.Muted");
            line.FontSize = 10.5;
            line.TextTrimming = TextTrimming.CharacterEllipsis;
            panel.Children.Add(line);
            shell.Child = panel;
            if (key != null)
            {
                shell.Cursor = Cursors.Hand;
                if (shell.ToolTip == null) shell.ToolTip = "Click to pick the whole column";
                shell.MouseLeftButtonUp += (s, e) => ShtmUi.Safe(() => HeadingClicked(key));
                headerHints[key] = line;
                headerCells[key] = shell;
            }
            return shell;
        }

        private void PaintHeadings(ShtmFinds finds)
        {
            foreach (string key in ShtmBatchRules.FixedKeys)
            {
                TextBlock line;
                if (!headerHints.TryGetValue(key, out line)) continue;
                string find = finds.Get(key).Trim();
                if (find.Length > 0)
                {
                    line.Text = "replaces \u201C" + find + "\u201D";
                    line.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                }
                else if (key == "number")
                {
                    line.Text = "set the find text first";
                    line.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
                }
                else
                {
                    line.Text = "no find text - kept as is";
                    line.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                }
            }
        }

        private void BuildConfirmRows()
        {
            if (MeasureColumns())
            {
                BuildConfirmHeader();
                PaintHeadings(Finds());
            }
            var host = F<Panel>("ConfirmHost");
            host.Children.Clear();
            cellShells.Clear();
            cellBoxes.Clear();
            rowParts.Clear();
            for (int position = 0; position < rows.Count; position++) host.Children.Add(ConfirmLine(position, rows[position]));
            bool empty = rows.Count == 0;
            F<UIElement>("ConfirmEmpty").Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            F<Button>("ClearSetsBtn").IsEnabled = !empty && !running;
            var uids = new HashSet<int>(rows.Select(r => r.Uid));
            picked = picked.Where(c => uids.Contains(c.Uid)).ToList();
            if (anchor != null && !uids.Contains(anchor.Value.Uid)) anchor = null;
            PaintPicked();
            PaintRowStates();
        }

        private FrameworkElement ConfirmLine(int position, ShtmSetRow row)
        {
            int uid = row.Uid;
            var outer = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 5, 0, 5) };
            outer.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
            var line = new Grid();
            List<double> widths = Widths();
            foreach (double width in widths) line.ColumnDefinitions.Add(ShtmUi.Column(width));
            line.RowDefinitions.Add(ShtmUi.AutoRow());
            line.RowDefinitions.Add(ShtmUi.AutoRow());
            line.RowDefinitions.Add(ShtmUi.AutoRow());

            var stripe = new Border { Width = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
            Grid.SetRowSpan(stripe, 3);
            line.Children.Add(stripe);

            var label = new StackPanel { Margin = new Thickness(2, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            TextBlock name = ShtmUi.TextBlockOf(row.TemplateName, "Lbl.Body");
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.ToolTip = row.TemplateName;
            label.Children.Add(name);
            TextBlock kind = ShtmUi.TextBlockOf(row.Type + "  \u00B7  set " + (position + 1) + (row.FromPreset ? "  \u00B7  from preset" : ""), "Lbl.Muted");
            kind.FontSize = 11;
            kind.TextTrimming = TextTrimming.CharacterEllipsis;
            label.Children.Add(kind);
            Grid.SetColumn(label, 1);
            line.Children.Add(label);

            var hints = new Dictionary<string, string> { { "number", "required" }, { "name", "blank keeps it" }, { "view", "blank keeps it" } };
            foreach (string key in keys)
            {
                FrameworkElement control;
                TextBox focusable;
                if (ShtmBatchRules.IsFixed(key))
                {
                    // in the colour of the find it replaces
                    TextBox box = ShtmUi.TextBoxOf(hints[key], null, "Txt.Tinted");
                    box.Text = ShtmBatchRules.CellValue(row, key);
                    box.SetResourceReference(Control.BackgroundProperty, FindColours[key][1]);
                    box.SetResourceReference(Control.BorderBrushProperty, FindColours[key][0]);
                    control = box;
                    focusable = box;
                }
                else
                {
                    List<string> values;
                    if (!projectValues.TryGetValue(key, out values)) values = new List<string>();
                    var picker = new ShtmValuePicker(values, ShtmBatchRules.CellValue(row, key), null, "keep each sheet's");
                    picker.Box.Height = CellHeight;
                    picker.Caret.Height = CellHeight;
                    picker.Caret.MinHeight = 0;
                    control = picker.Root;
                    focusable = picker.Box;
                }
                focusable.Height = CellHeight;
                focusable.MinHeight = 0;
                focusable.VerticalAlignment = VerticalAlignment.Center;
                string cellKey = key;
                focusable.TextChanged += (s, e) => ShtmUi.Safe(() =>
                {
                    ShtmBatchRules.SetCell(row, cellKey, focusable.Text ?? "");
                    Later();
                });
                var shell = new Border
                {
                    BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 4, 0), BorderBrush = Brushes.Transparent,
                    VerticalAlignment = VerticalAlignment.Center, Child = control,
                };
                shell.PreviewMouseLeftButtonDown += (s, e) => ShtmUi.Safe(() => CellPressed(uid, cellKey, e));
                shell.PreviewKeyDown += (s, e) => ShtmUi.Safe(() => CellKey(uid, cellKey, e));
                shell.IsKeyboardFocusWithinChanged += (s, e) => ShtmUi.Safe(() => CellFocused(uid, cellKey, e));
                Grid.SetColumn(shell, KeyColumn(key));
                line.Children.Add(shell);
                cellShells[(uid, key)] = shell;
                cellBoxes[(uid, key)] = focusable;
            }

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            var glyphs = new[]
            {
                Tuple.Create(GlyphCopy, "Add another set from the same template, with these values", (Action)(() => CopySet(row))),
                Tuple.Create(GlyphStar, "Keep these values as the preset for " + row.TemplateName + " - it will fill in by itself next time",
                             (Action)(() => SavePreset(row))),
                Tuple.Create(GlyphRemove, "Take this set out", (Action)(() => RemoveRow(row))),
            };
            foreach (var glyph in glyphs)
            {
                Button action = ShtmUi.ButtonOf(glyph.Item1, "Btn.Glyph");
                action.FontFamily = new FontFamily("Segoe MDL2 Assets, Segoe UI Symbol");
                action.FontSize = 12;
                action.ToolTip = glyph.Item2;
                action.Click += ShtmUi.Click(glyph.Item3);
                actions.Children.Add(action);
            }
            Grid.SetColumn(actions, widths.Count - 1);
            line.Children.Add(actions);

            TextBlock status = ShtmUi.TextBlockOf("", "Lbl.Muted");
            status.FontSize = 11;
            status.Margin = new Thickness(2, 3, 0, 0);
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetRow(status, 1);
            Grid.SetColumn(status, 1);
            Grid.SetColumnSpan(status, widths.Count - 2);
            line.Children.Add(status);

            TextBlock viewsLine = ShtmUi.TextBlockOf("", "Lbl.Muted");
            viewsLine.FontSize = 11;
            viewsLine.Margin = new Thickness(2, 1, 0, 0);
            viewsLine.TextTrimming = TextTrimming.CharacterEllipsis;
            Grid.SetRow(viewsLine, 2);
            Grid.SetColumn(viewsLine, 1);
            Grid.SetColumnSpan(viewsLine, widths.Count - 2);
            line.Children.Add(viewsLine);

            rowParts[uid] = Tuple.Create(stripe, status, (Button)actions.Children[1], viewsLine);
            outer.Child = line;
            return outer;
        }

        /// <summary>The stripe and the line under each set: green and its first sheet when ready, orange what is missing, red why it clashes.</summary>
        private void PaintRowStates()
        {
            Dictionary<string, ShtmPreset> presets = Presets();
            for (int index = 0; index < rows.Count; index++)
            {
                ShtmSetRow row = rows[index];
                Tuple<Border, TextBlock, Button, TextBlock> parts;
                if (!rowParts.TryGetValue(row.Uid, out parts)) continue;
                string state = index < rowStateList.Count ? rowStateList[index].Key : "todo";
                string text = index < rowStateList.Count ? rowStateList[index].Value : "";
                string example = index < viewExampleList.Count ? viewExampleList[index] : "";
                parts.Item4.Text = state == "ok" ? example : "";
                parts.Item4.ToolTip = string.IsNullOrEmpty(example) ? null : example;
                string brush = state == "ok" ? "GreenBrush" : state == "bad" ? "RedBrush" : "OrangeBrush";
                parts.Item1.SetResourceReference(Border.BackgroundProperty, brush);
                parts.Item2.Text = text;
                parts.Item2.ToolTip = text;
                parts.Item2.SetResourceReference(TextBlock.ForegroundProperty, state == "ok" ? "MutedBrush" : brush);
                bool has = presets.ContainsKey(row.TemplateName);
                parts.Item3.Content = has ? GlyphStarFull : GlyphStar;
                parts.Item3.SetResourceReference(Control.ForegroundProperty, has ? "OrangeBrush" : "MutedBrush");
            }
        }

        // ---- picking cells ----

        private List<KeyValuePair<int, string>> Indexed(IEnumerable<(int Uid, string Key)> cells)
        {
            var where = new Dictionary<int, int>();
            for (int i = 0; i < rows.Count; i++) where[rows[i].Uid] = i;
            return cells.Where(c => where.ContainsKey(c.Uid)).Select(c => new KeyValuePair<int, string>(where[c.Uid], c.Key)).ToList();
        }

        private List<(int Uid, string Key)> Uided(IEnumerable<KeyValuePair<int, string>> cells)
        {
            return cells.Where(c => c.Key >= 0 && c.Key < rows.Count).Select(c => (rows[c.Key].Uid, c.Value)).ToList();
        }

        private void Pick(List<(int Uid, string Key)> cells, (int Uid, string Key)? newAnchor = null)
        {
            picked = cells.ToList();
            if (newAnchor != null) anchor = newAnchor;
            PaintPicked();
        }

        private void CellPressed(int uid, string key, MouseButtonEventArgs e)
        {
            var cell = (uid, key);
            ModifierKeys modifiers = Keyboard.Modifiers;
            if ((modifiers & ModifierKeys.Shift) != 0 && anchor != null)
            {
                var from = Indexed(new[] { anchor.Value });
                var to = Indexed(new[] { cell });
                if (from.Count > 0 && to.Count > 0) Pick(Uided(ShtmBatchRules.CellRange(from[0], to[0], keys)));
                e.Handled = true;
                KeepKeyboard(cell);
            }
            else if ((modifiers & ModifierKeys.Control) != 0)
            {
                var list = picked.ToList();
                if (list.Contains(cell)) list.Remove(cell);
                else list.Add(cell);
                Pick(list, cell);
                e.Handled = true;
                KeepKeyboard(cell);
            }
            else
            {
                Pick(new List<(int, string)> { cell }, cell);
            }
        }

        /// <summary>A ctrl- or shift-click is handled before the box sees it; outside the table the clicked cell takes the keyboard.</summary>
        private void KeepKeyboard((int, string) cell)
        {
            if (F<UIElement>("ConfirmHost").IsKeyboardFocusWithin) return;
            TextBox box;
            if (cellBoxes.TryGetValue(cell, out box)) box.Focus();
        }

        /// <summary>Tabbing into a cell picks it (only Tab: focus also comes back when the window is switched back to).</summary>
        private void CellFocused(int uid, string key, DependencyPropertyChangedEventArgs e)
        {
            if (!(e.NewValue is bool) || !(bool)e.NewValue) return;
            if (Mouse.LeftButton == MouseButtonState.Pressed) return;
            if (!Keyboard.IsKeyDown(Key.Tab)) return;
            if (!picked.Contains((uid, key))) Pick(new List<(int, string)> { (uid, key) }, (uid, key));
        }

        private void HeadingClicked(string key)
        {
            var column = Uided(Enumerable.Range(0, rows.Count).Select(i => new KeyValuePair<int, string>(i, key)));
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                var merged = picked.ToList();
                foreach (var cell in column)
                    if (!merged.Contains(cell)) merged.Add(cell);
                Pick(merged);
            }
            else
            {
                Pick(column, column.Count > 0 ? column[0] : ((int, string)?)null);
            }
        }

        private void PaintPicked()
        {
            var set = new HashSet<(int, string)>(picked);
            foreach (var pair in cellShells)
            {
                if (set.Contains(pair.Key)) pair.Value.SetResourceReference(Border.BorderBrushProperty, "TextBrush");
                else pair.Value.BorderBrush = Brushes.Transparent;
            }
            foreach (var pair in headerCells)
            {
                bool whole = rows.Count > 0 && rows.All(r => set.Contains((r.Uid, pair.Key)));
                if (whole) pair.Value.SetResourceReference(Border.BackgroundProperty, "SelectionBrush");
                else pair.Value.Background = Brushes.Transparent;
            }
            PaintFillBar();
        }

        private void PaintFillBar()
        {
            var columnKeys = picked.Select(c => c.Key).Distinct().ToList();
            var label = F<TextBlock>("FillLabel");
            if (picked.Count > 0)
            {
                label.Text = ShtmBatchRules.SelectionLabel(Indexed(picked)) + " picked. Type a value and Apply, or Ctrl+Enter in a cell to copy its value to the rest.";
                label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            }
            else
            {
                label.Text = "Pick cells to give them one value: click a cell, Ctrl-click or Shift-click to add more, or click a heading for the whole column.";
                label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            }
            var offered = new List<string>();
            foreach (string key in columnKeys)
            {
                List<string> values;
                if (ShtmBatchRules.IsFixed(key) || !projectValues.TryGetValue(key, out values)) values = new List<string>();
                foreach (string value in values.Concat(rows.Select(r => ShtmBatchRules.CellValue(r, key))))
                    if (!string.IsNullOrEmpty(value) && !offered.Contains(value)) offered.Add(value);
            }
            offered = offered.OrderBy(v => v, ShtmCore.Natural).ToList();
            if (fillPicker != null) fillPicker.SetValues(offered);
            bool has = picked.Count > 0 && !running;
            F<Button>("FillApplyBtn").IsEnabled = has;
            F<Button>("FillClearBtn").IsEnabled = has;
            F<Button>("FillSeriesBtn").IsEnabled = has && picked.Count > 1;
            F<Button>("FillUndoBtn").IsEnabled = fillUndo.Count > 0 && !running;
        }

        // ---- putting values into picked cells ----

        private void ApplyCells(string value)
        {
            var cells = Indexed(picked);
            if (cells.Count == 0) return;
            List<ShtmBatchRules.Undo> undo = ShtmBatchRules.ApplyValue(rows, cells, value);
            AfterFill(undo, value.Length > 0 ? ShtmCore.Plural(undo.Count, "cell") + " set to \u201C" + value + "\u201D"
                                             : ShtmCore.Plural(undo.Count, "cell") + " cleared");
        }

        private void AfterFill(List<ShtmBatchRules.Undo> undo, string said)
        {
            if (undo.Count > 0)
            {
                fillUndo.Add(undo.Select(u => Tuple.Create(rows[u.Row].Uid, u.Key, u.Old)).ToList());
                while (fillUndo.Count > 20) fillUndo.RemoveAt(0);
            }
            ShowValues(undo.Select(u => new KeyValuePair<int, string>(u.Row, u.Key)));
            Status.Text = undo.Count > 0 ? said : "nothing needed changing";
            PaintFillBar();
            Later();
        }

        /// <summary>The rows already hold the new values; this makes the boxes show them.</summary>
        private void ShowValues(IEnumerable<KeyValuePair<int, string>> changes)
        {
            foreach (var change in changes)
            {
                if (change.Key < 0 || change.Key >= rows.Count) continue;
                ShtmSetRow row = rows[change.Key];
                TextBox box;
                if (cellBoxes.TryGetValue((row.Uid, change.Value), out box)) box.Text = ShtmBatchRules.CellValue(row, change.Value);
            }
        }

        private void FillSeries()
        {
            List<ShtmBatchRules.Undo> undo = ShtmBatchRules.FillSeriesCells(rows, Indexed(picked));
            AfterFill(undo, ShtmCore.Plural(undo.Count, "cell") + " filled as a series");
        }

        private void FillUndoLast()
        {
            if (fillUndo.Count == 0) return;
            var last = fillUndo[fillUndo.Count - 1];
            fillUndo.RemoveAt(fillUndo.Count - 1);
            var where = new Dictionary<int, int>();
            for (int i = 0; i < rows.Count; i++) where[rows[i].Uid] = i;
            var undone = last.Where(u => where.ContainsKey(u.Item1)).Select(u => Tuple.Create(where[u.Item1], u.Item2, u.Item3)).ToList();
            for (int i = undone.Count - 1; i >= 0; i--) ShtmBatchRules.SetCell(rows[undone[i].Item1], undone[i].Item2, undone[i].Item3);
            ShowValues(undone.Select(u => new KeyValuePair<int, string>(u.Item1, u.Item2)));
            Status.Text = ShtmCore.Plural(undone.Count, "cell") + " put back";
            PaintFillBar();
            Later();
        }

        private void CellKey(int uid, string key, KeyEventArgs e)
        {
            // a grouping cell's dropdown has a search box of its own; its keys route through this shell too
            TextBox box;
            if (!cellBoxes.TryGetValue((uid, key), out box) || !ReferenceEquals(box, e.OriginalSource)) return;
            bool enter = e.Key == Key.Enter || e.Key == Key.Return;
            bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (enter && control)
            {
                if (!picked.Contains((uid, key)))
                {
                    picked.Add((uid, key));
                    PaintPicked();
                }
                ApplyCells(box.Text ?? "");
                e.Handled = true;
            }
            else if (enter)
            {
                Move(uid, key, shift ? -1 : 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && picked.Count > 1)
            {
                Pick(new List<(int, string)> { (uid, key) }, (uid, key));
                e.Handled = true;
            }
        }

        private void Move(int uid, string key, int step)
        {
            int index = rows.FindIndex(r => r.Uid == uid);
            if (index < 0) return;
            int target = index + step;
            if (target < 0 || target >= rows.Count) return;
            var cell = (rows[target].Uid, key);
            TextBox box;
            if (!cellBoxes.TryGetValue(cell, out box)) return;
            Pick(new List<(int, string)> { cell }, cell);
            box.Focus();
            box.SelectAll();
        }

        // ---- rows ----

        private void CopySet(ShtmSetRow row)
        {
            if (running) return;
            int index = rows.IndexOf(row);
            if (index < 0) return;
            rows.Insert(index + 1, ShtmBatchRules.CopyRow(row));
            fillUndo.Clear();
            BuildConfirmRows();
            Refresh();
            Status.Text = "another set from " + row.TemplateName + " added below - change what differs";
        }

        private void SavePreset(ShtmSetRow row)
        {
            Dictionary<string, string> settings = Settings();
            Dictionary<string, ShtmPreset> presets = ShtmBatchRules.PresetsFromText(ShtmCore.Get(settings, "template_presets"));
            ShtmPreset preset = ShtmBatchRules.PresetFromRow(row, parameters);
            string name = row.TemplateName;
            if (ShtmBatchRules.PresetIsEmpty(preset))
            {
                Status.Text = "nothing on this row to keep - type a value first";
                return;
            }
            bool replacing = presets.ContainsKey(name);
            ShtmPreset old;
            presets.TryGetValue(name, out old);
            presets[name] = ShtmBatchRules.MergePreset(old, preset, parameters);
            settings["template_presets"] = ShtmBatchRules.PresetsToText(presets);
            try
            {
                ShtmCore.SaveSettings(settings);
            }
            catch (Exception error)
            {
                Status.Text = "could not save the preset: " + error.Message;
                return;
            }
            Status.Text = (replacing ? "Updated the" : "Saved a") + " preset for " + name + ": " + ShtmBatchRules.PresetSummary(presets[name], parameters);
            PaintRowStates();
            PaintTemplatePresets();
        }

        private void RemoveRow(ShtmSetRow row)
        {
            if (running) return;
            rows.Remove(row);
            fillUndo.Clear();
            BuildConfirmRows();
            Refresh();
        }

        private void ClearSets()
        {
            if (running || rows.Count == 0) return;
            if (!ShtmUi.Confirm(mode, Window, "Remove all sets", "Take all " + ShtmCore.Plural(rows.Count, "set") + " out of the table?", "Remove them", "Keep them"))
                return;
            rows = new List<ShtmSetRow>();
            fillUndo.Clear();
            BuildConfirmRows();
            Refresh();
        }

        // ============ working it out ============

        /// <summary>Every keystroke and tick lands here; the work happens 250 ms after the last one.</summary>
        private void Later()
        {
            if (timer != null) ShtmUi.Restart(timer);
        }

        public void Refresh()
        {
            if (running || finished) return;
            List<ShtmSheet> sources = Sources();
            ShtmFinds finds = Finds();
            UpdateApplies(sources);
            batches = ShtmBatchRules.Build(sources, rows, finds, placements, views, Options(), parameters, allNumbers, viewNames, PushedParams(), out records);
            reasons = ShtmBatchRules.Readiness(sources, rows, finds, records);
            F<TextBlock>("FindExample").Text = ShtmBatchRules.Example(sources, rows, finds);
            F<TextBlock>("ConfirmCount").Text = ShtmCore.Plural(rows.Count, "set") + "  \u00D7  " + ShtmCore.Plural(sources.Count, "source sheet") + "  =  " +
                                                ShtmCore.Plural(records.Count, "new sheet");
            F<TextBlock>("SetsSummary").Text = rows.Count > 0 ? F<TextBlock>("ConfirmCount").Text : "none yet - add view templates";
            PaintFinds(finds, false);
            byKey = new Dictionary<string, ShtmSheet>(StringComparer.Ordinal);
            foreach (ShtmSheet record in records) byKey[record.Key] = record;
            rowStateList = ShtmBatchRules.RowStates(rows, records, finds);
            viewExampleList = ShtmBatchRules.ViewExamples(rows, batches);
            PaintHeadings(finds);
            string measured = finds.Number + "\u001F" + finds.Name + "\u001F" + finds.View;
            if (rows.Count > 0 && measured != measuredFinds)
            {
                measuredFinds = measured;
                if (MeasureColumns())
                {
                    BuildConfirmHeader();
                    PaintHeadings(finds);
                    BuildConfirmRows();
                }
            }
            PaintRowStates();
            PaintPushNames();
            PaintNamePush();
            PaintFooter();
            if (currentTab == "preview") FillPreview(false);
        }

        private void PaintFooter()
        {
            bool ready = reasons.Count == 0;
            var next = F<Button>("NextBtn");
            var prev = F<Button>("PrevBtn");
            var run = F<Button>("RunBtn");
            if (finished)
            {
                next.Visibility = Visibility.Collapsed;
                prev.Visibility = Visibility.Collapsed;
                F<UIElement>("CancelBtn").Visibility = Visibility.Collapsed;
                ShtmUi.Styled(run, "Btn.Green");
                run.Content = "Close";
                run.IsEnabled = true;
                return;
            }
            bool onBuild = currentTab == "build";
            prev.IsEnabled = !onBuild && !running;
            next.Visibility = onBuild ? Visibility.Visible : Visibility.Collapsed;
            next.IsEnabled = onBuild && ready && !running;
            ShtmUi.Styled(next, ready ? "Btn.Green" : "Btn.Flat");
            next.ToolTip = ready ? "See every sheet that will be made" : reasons[0];
            run.Visibility = onBuild ? Visibility.Collapsed : Visibility.Visible;
            bool canRun = !onBuild && ready && !running;
            run.IsEnabled = canRun;
            ShtmUi.Styled(run, canRun ? "Btn.Green" : "Btn.Flat");
            run.Content = "Create " + ShtmCore.Plural(records.Count, "sheet");
            if (running) return;
            if (ready)
            {
                Status.Text = ShtmCore.Plural(records.Count, "new sheet") + " from " + ShtmCore.Plural(rows.Count, "set") + " - ready";
                Status.SetResourceReference(TextBlock.ForegroundProperty, "GreenBrush");
            }
            else
            {
                Status.Text = "To go on: " + string.Join("; ", reasons);
                Status.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            }
        }

        // ============ tabs ============

        private void Tab(string which)
        {
            if (running) return;
            if (which == "preview" && reasons.Count > 0)
            {
                PaintFooter();
                return;
            }
            currentTab = which;
            F<UIElement>("BuildPane").Visibility = which == "build" ? Visibility.Visible : Visibility.Collapsed;
            F<UIElement>("PreviewPane").Visibility = which == "preview" ? Visibility.Visible : Visibility.Collapsed;
            foreach (string[] pair in new[] { new[] { "build", "TabBuild" }, new[] { "preview", "TabPreview" } })
                F<Control>(pair[1]).SetResourceReference(Control.ForegroundProperty, pair[0] == which ? "OrangeBrush" : "MutedBrush");
            if (which == "preview") StartPreview();
            PaintFooter();
        }

        // ============ preview ============

        /// <summary>Sorted and grouped by the series parameter first, then by sheet number - the way the drawing register reads.</summary>
        private void StartPreview()
        {
            string series = ShtmBatchRules.SeriesParameter(parameters);
            var state = new ShtmGridState { Columns = PreviewColumns() };
            state.Sorts = new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(series, true), new KeyValuePair<string, bool>(ShtmBatchRules.ColNumber, true) };
            var remembered = ShtmCore.SortsFromText(ShtmCore.Get(Settings(), "preview_sorts"), state.Columns);
            if (remembered.Count > 0) state.Sorts = remembered;
            state.GroupBySort = false;
            previewState = state;
            GroupPreview();
            FillPreview(true);
        }

        /// <summary>Grouped by the first sort - unless that column is unique to each sheet.</summary>
        private void GroupPreview()
        {
            ShtmGridState state = previewState;
            string primary = state.Sorts.Count > 0 ? state.Sorts[0].Key : null;
            var unique = new[] { ShtmBatchRules.ColNumber, ShtmBatchRules.ColName, ShtmBatchRules.ColViews, ShtmBatchRules.ColStatus };
            state.GroupBy = primary != null && !unique.Contains(primary) ? new List<string> { primary } : new List<string>();
        }

        private void PreviewChanged(bool rebuildColumns)
        {
            if (previewState == null) return;
            GroupPreview();
            Dictionary<string, string> settings = Settings();
            string text = ShtmCore.SortsToText(previewState.Sorts);
            if (text != ShtmCore.Get(settings, "preview_sorts"))
            {
                settings["preview_sorts"] = text;
                ShtmCore.TrySave(settings);
            }
            FillPreview(rebuildColumns);
        }

        private void FillPreview(bool rebuildColumns)
        {
            ShtmGridState state = previewState;
            if (state == null) return;
            var grid = F<DataGrid>("PreviewGrid");
            if (rebuildColumns || grid.Columns.Count == 0)
                ShtmGrid.BuildColumns(grid, state, PreviewChanged, key => ShtmRows.ValuesAllowed(records, previewState, key), store);
            int shown;
            previewRows = ShtmRows.ComputeRows(records, state, out shown);
            grid.ItemsSource = null;
            grid.ItemsSource = previewRows;
            int groups = previewRows.Where(r => r.Band != null).Select(r => r.Band.Value).Distinct().Count();
            string lead = state.GroupBy.Count > 0 ? state.GroupBy[0] : null;
            F<TextBlock>("PreviewNote").Text = ShtmCore.Plural(records.Count, "sheet") + " will be created" +
                                               (lead != null ? ", in " + ShtmCore.Plural(groups, "group") + " by " + ShtmCore.ShortName(lead) : "") +
                                               ". Click any heading to sort by it - shift-click for a second level; click a group heading to open or close it.";
        }

        private void PreviewClick(MouseButtonEventArgs e)
        {
            DataGridRow row = ShtmUi.HitRow(e.OriginalSource);
            if (row == null) return;
            var item = row.Item as ShtmRow;
            if (item == null || item.Kind != "group") return;
            if (!previewState.Collapsed.Remove(item.Key)) previewState.Collapsed.Add(item.Key);
            e.Handled = true;
            FillPreview(false);
        }

        private void ExpandPreview(bool collapse)
        {
            if (previewState == null) return;
            previewState.Collapsed = collapse ? ShtmRows.AllGroupKeys(records, previewState) : new HashSet<string>(StringComparer.Ordinal);
            FillPreview(false);
        }

        // ============ create ============

        private void Run()
        {
            if (finished)
            {
                Window.Close();
                return;
            }
            if (running || reasons.Count > 0 || launch == null) return;
            Refresh();
            if (reasons.Count > 0) return;
            Remember();
            total = records.Count(r => r.Status != "bad");
            landed = 0;
            store.States.Clear();
            var job = new ShtmDupJob
            {
                Batches = batches, NameParams = ShtmCore.SplitSlots(ShtmCore.Get(Settings(), "name_parameters")), Progress = Progress, OnSheet = Landed,
                Done = Finished,
            };
            running = true;
            Lock(true);
            ShowProgress(0, "starting...");
            if (!launch(job))
            {
                running = false;
                Lock(false);
                F<UIElement>("ProgressBand").Visibility = Visibility.Collapsed;
                PaintFooter();
            }
        }

        private void Lock(bool locked)
        {
            F<UIElement>("BuildPane").IsEnabled = !locked;
            F<UIElement>("TabBuild").IsEnabled = !locked;
            F<UIElement>("TabPreview").IsEnabled = !locked;
            F<UIElement>("CancelBtn").IsEnabled = !locked;
            F<UIElement>("PrevBtn").IsEnabled = !locked;
            F<UIElement>("PushNamesBox").IsEnabled = !locked;
            if (!locked) return;
            F<UIElement>("RunBtn").IsEnabled = false;
            Status.Text = "creating - Revit is busy until it finishes";
        }

        private void ShowProgress(int percent, string text)
        {
            var band = F<FrameworkElement>("ProgressBand");
            band.Visibility = Visibility.Visible;
            double share = Math.Max(0, Math.Min(100, percent)) / 100.0;
            try
            {
                F<FrameworkElement>("ProgressFill").Width = Math.Max(0.0, band.ActualWidth) * share;
            }
            catch (Exception)
            {
            }
            F<TextBlock>("ProgressText").Text = text;
        }

        /// <summary>Views are made before any sheet, so until the first sheet lands the bar says what Revit is doing.</summary>
        private void Progress(int percent, int done, int count, string label)
        {
            try
            {
                int whole = Math.Max(1, total);
                int share = landed * 100 / whole;
                ShowProgress(share, share + "%  -  " + landed + " of " + ShtmCore.Plural(whole, "sheet") + " done  -  now " + label + " " + done + " of " + count);
                ShtmUi.Pump(Window.Dispatcher);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>One sheet has been made, or refused: paint its row and move the bar. Called between transactions.</summary>
        private void Landed(ShtmCore.SheetPreview row, long? newId, string reason)
        {
            try
            {
                string key = row.Key;
                ShtmSheet record;
                byKey.TryGetValue(key, out record);
                // a rollback reports a sheet again, as not made: repainted, but counted once
                if (!store.States.ContainsKey(key)) landed++;
                if (record != null)
                {
                    if (newId != null)
                    {
                        store.States[key] = "created";
                        record.Values[ShtmBatchRules.ColStatus] = "created";
                    }
                    else
                    {
                        store.States[key] = "failed";
                        record.Values[ShtmBatchRules.ColStatus] = string.IsNullOrEmpty(reason) ? "not made" : "not made - " + reason;
                    }
                }
                int whole = Math.Max(1, total);
                int left = Math.Max(0, whole - landed);
                int percent = landed * 100 / whole;
                ShowProgress(percent, percent + "%  -  " + landed + " of " + ShtmCore.Plural(whole, "sheet") + " done, " + left + " to go");
                var grid = F<DataGrid>("PreviewGrid");
                grid.Items.Refresh();
                ShtmRow target = previewRows.FirstOrDefault(r => r.Kind == "sheet" && ReferenceEquals(r.Sheet, record));
                if (target != null) grid.ScrollIntoView(target);
                ShtmUi.Pump(Window.Dispatcher);
            }
            catch (Exception error)
            {
                ShtmCore.Log("painting a created sheet failed: " + error.Message);
            }
        }

        private void Finished(ShtmDupReport report)
        {
            running = false;
            finished = true;
            int made = 0;
            foreach (ShtmSheet record in records)
            {
                string state = store.StateOf(record.Key, null);
                if (state == "created") made++;
                else if (state == null && record.Status != "bad")
                {
                    // a set rolled back as a whole never reported its sheets
                    store.States[record.Key] = "failed";
                    record.Values[ShtmBatchRules.ColStatus] = "not made - see the results";
                }
            }
            int count = records.Count;
            ShowProgress(made == count ? 100 : made * 100 / Math.Max(1, count), made + " of " + ShtmCore.Plural(count, "sheet") + " created");
            if (made == count)
            {
                Status.Text = made != 1 ? "All " + ShtmCore.Plural(made, "sheet") + " created." : "The sheet was created.";
                Status.SetResourceReference(TextBlock.ForegroundProperty, "GreenBrush");
            }
            else
            {
                Status.Text = made + " of " + ShtmCore.Plural(count, "sheet") + " created - the red rows were not made; their Status says why";
                Status.SetResourceReference(TextBlock.ForegroundProperty, "OrangeBrush");
            }
            var cleaned = (report == null ? new List<string>() : report.Debug).Where(l => l.StartsWith("cleaned: ", StringComparison.Ordinal))
                                                                               .Select(l => l.Substring("cleaned: ".Length)).ToList();
            if (cleaned.Count > 0) Status.Text += "   Taken off the new views: " + cleaned[cleaned.Count - 1] + ".";
            try
            {
                F<DataGrid>("PreviewGrid").Items.Refresh();
            }
            catch (Exception)
            {
            }
            F<UIElement>("TabPreview").IsEnabled = true;
            PaintFooter();
        }

        // ============ wiring ============

        private void Wire()
        {
            timer = ShtmUi.Debounce(250, Refresh);
            var pairs = new Dictionary<string, Action>
            {
                { "CancelBtn", () => Window.Close() }, { "TabBuild", () => Tab("build") }, { "TabPreview", () => Tab("preview") },
                { "NextBtn", () => Tab("preview") }, { "PrevBtn", () => Tab("build") }, { "RunBtn", Run }, { "PushBtn", Push }, { "ClearSetsBtn", ClearSets },
                { "TickShownBtn", () => TickShown(true) }, { "UntickBtn", () => TickShown(false) }, { "OptionsToggle", ToggleOptions },
                { "ThemeChip", CycleTheme }, { "PreviewExpandBtn", () => ExpandPreview(false) }, { "PreviewCollapseBtn", () => ExpandPreview(true) },
                { "FillApplyBtn", () => ApplyCells(fillPicker != null ? fillPicker.Text : "") }, { "FillSeriesBtn", FillSeries },
                { "FillClearBtn", () => ApplyCells("") }, { "FillUndoBtn", FillUndoLast }, { "TplDuplicateBtn", DuplicateTemplate },
                { "TplRenameBtn", RenameTemplate }, { "TplEditBtn", EditTemplate }, { "FindSaveBtn", SaveFindPreset }, { "FindDeleteBtn", DeleteFindPreset },
            };
            foreach (var pair in pairs)
            {
                try
                {
                    F<Button>(pair.Key).Click += ShtmUi.Click(pair.Value);
                }
                catch (Exception)
                {
                    ShtmCore.Log("could not wire " + pair.Key);
                }
            }
            foreach (string[] pair in new[] { new[] { "sources", "SourcesHead" }, new[] { "templates", "TemplatesHead" }, new[] { "sets", "SetsHead" } })
            {
                string key = pair[0];
                F<Button>(pair[1]).Click += ShtmUi.Click(() => OpenSection(key, !sections[key]));
            }
            F<CheckBox>("PickedOnlyBox").Checked += (s, e) => ShtmUi.Safe(PickedOnlyChanged);
            F<CheckBox>("PickedOnlyBox").Unchecked += (s, e) => ShtmUi.Safe(PickedOnlyChanged);
            F<ListBox>("TemplateList").SelectionChanged += (s, e) => ShtmUi.Safe(PaintTemplateButtons);
            F<ComboBox>("FindPresetBox").SelectionChanged += (s, e) => ShtmUi.Safe(FindPresetPicked);
            F<TextBox>("SourceSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, e) => ShtmUi.Safe(FilterSources));
            F<TextBox>("TemplateSearch").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, e) => ShtmUi.Safe(FilterTemplates));
            F<ComboBox>("FamilyFilter").SelectionChanged += (s, e) => ShtmUi.Safe(() =>
            {
                FillTypeFilter();
                FilterTemplates();
            });
            F<ComboBox>("TypeFilter").SelectionChanged += (s, e) => ShtmUi.Safe(FilterTemplates);
            foreach (string name in new[] { "NumFind", "NameFind", "ViewFind" }) F<TextBox>(name).TextChanged += (s, e) => ShtmUi.Safe(Later);
            foreach (string name in new[] { "MatchCase", "IncludeLegends", "DupAllDependents", "PlaceNewParent", "DupWithDetailing", "DupPlain" })
            {
                var toggle = F<ToggleButton>(name);
                toggle.Checked += (s, e) => ShtmUi.Safe(Later);
                toggle.Unchecked += (s, e) => ShtmUi.Safe(Later);
            }
            foreach (string name in new[] { "LegendMode", "ScheduleMode", "DraftingMode" }) F<ComboBox>(name).SelectionChanged += (s, e) => ShtmUi.Safe(Later);
            F<CheckBox>("IncludeLegends").Checked += (s, e) => ShtmUi.Safe(PaintLegendMode);
            F<CheckBox>("IncludeLegends").Unchecked += (s, e) => ShtmUi.Safe(PaintLegendMode);
            var grid = F<DataGrid>("PreviewGrid");
            grid.PreviewMouseLeftButtonDown += (s, e) => ShtmUi.Safe(() => PreviewClick(e));
            grid.LoadingRow += (s, e) => ShtmUi.Safe(() => ShtmGrid.PaintRow(e.Row, e.Row.Item as ShtmRow));
            ShtmGrid.WireSorting(grid, () => previewState, PreviewChanged);
            foreach (string name in new[] { "PushNamesBox", "WriteNamesBox" })
            {
                var box = F<CheckBox>(name);
                box.Checked += (s, e) => ShtmUi.Safe(() => WriteNamesToggled(box));
                box.Unchecked += (s, e) => ShtmUi.Safe(() => WriteNamesToggled(box));
            }
            F<TextBox>("NameDelimiterBox").TextChanged += (s, e) => ShtmUi.Safe(NamePushChanged);
            var scroll = F<ScrollViewer>("ConfirmScroll");
            // the heading follows the rows sideways; only the table's own scroll moves it, not a text box's
            scroll.ScrollChanged += (s, e) => ShtmUi.Safe(() =>
            {
                if (ReferenceEquals(scroll, e.OriginalSource)) F<ScrollViewer>("ConfirmHeaderScroll").ScrollToHorizontalOffset(e.HorizontalOffset);
            });
            Window.Closing += Closing;
        }

        private void PickedOnlyChanged()
        {
            FilterSources();
            CountSources();
        }

        private void BuildFillBar()
        {
            var host = F<Panel>("FillHost");
            host.Children.Clear();
            var picker = new ShtmValuePicker(new List<string>(), "", null, "value for the picked cells");
            picker.Box.Height = CellHeight;
            picker.Box.MinHeight = 0;
            picker.Caret.Height = CellHeight;
            picker.Caret.MinHeight = 0;
            picker.Box.KeyDown += (s, e) => ShtmUi.Safe(() =>
            {
                if ((e.Key == Key.Enter || e.Key == Key.Return) && picked.Count > 0)
                {
                    ApplyCells(picker.Box.Text ?? "");
                    e.Handled = true;
                }
            });
            host.Children.Add(picker.Root);
            fillPicker = picker;
            PaintFillBar();
        }

        private void ToggleOptions()
        {
            var panel = F<UIElement>("OptionsPanel");
            bool opening = panel.Visibility != Visibility.Visible;
            panel.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            F<Button>("OptionsToggle").Content = opening ? "Options  \u25BE" : "Options  \u25B8";
        }

        private void CycleTheme()
        {
            string next = ShtmUi.NextMode(mode);
            if (themeChanged != null) themeChanged(next);
            else ApplyTheme(next);
        }

        public void ApplyTheme(string next)
        {
            mode = next;
            ShtmUi.Apply(Window, mode);
            F<Button>("ThemeChip").Content = ShtmUi.Label(mode);
            if (currentTab == "preview") FillPreview(true);
        }

        /// <summary>Nothing closes this window while Revit is part way through it.</summary>
        private void Closing(object sender, CancelEventArgs e)
        {
            if (running)
            {
                e.Cancel = true;
                return;
            }
            try
            {
                timer.Stop();
            }
            catch (Exception)
            {
            }
        }

        public void Show()
        {
            ShtmUi.OwnTo(Window, owner);
            Window.Show();
        }
    }
}
