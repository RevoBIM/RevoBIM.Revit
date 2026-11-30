using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using RevoBIM.Tools.LevelManager;

namespace RevoBIM.UI.LevelManager
{
    public static class LvmDialogs
    {
        public static T FindDescendant<T>(DependencyObject start) where T : DependencyObject
        {
            if (start == null) return null;
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                DependencyObject node = queue.Dequeue();
                var hit = node as T;
                if (hit != null) return hit;
                int count;
                try
                {
                    count = VisualTreeHelper.GetChildrenCount(node);
                }
                catch (Exception)
                {
                    continue;
                }
                for (int i = 0; i < count; i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
            }
            return null;
        }

        /// <summary>A level row for a level list: name, elevation and an optional third column.</summary>
        public static ListBoxItem LevelItem(LvmLevel lv, string third, out TextBlock thirdBlock)
        {
            var item = new ListBoxItem();
            var grid = new Grid();
            double[] weights = third == null ? new[] { 3.0, 1.2 } : new[] { 3.0, 1.2, 1.4 };
            foreach (double w in weights) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            TextBlock name = LvmUi.TextBlock(lv.Name, false, true);
            TextBlock elev = LvmUi.TextBlock(LvmCore.FmtMm(lv.Disp) + " mm", true);
            elev.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(elev, 1);
            grid.Children.Add(name);
            grid.Children.Add(elev);
            thirdBlock = null;
            if (third != null)
            {
                thirdBlock = LvmUi.TextBlock(third, true);
                thirdBlock.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(thirdBlock, 2);
                grid.Children.Add(thirdBlock);
            }
            item.Content = grid;
            item.Tag = lv.Id;
            return item;
        }
    }

    /// <summary>The Excel style value list for one column (port of lvm_window.ValuePopup).</summary>
    public sealed class LvmValuePopup
    {
        private readonly Action<HashSet<string>> onApply;
        private readonly Popup popup;
        private readonly TextBox find;
        private readonly List<CheckBox> boxes = new List<CheckBox>();

        public LvmValuePopup(LvmWindow owner, FrameworkElement anchor, string title, List<string> values, HashSet<string> allowed, Action<HashSet<string>> onApply)
        {
            this.onApply = onApply;
            var root = (FrameworkElement)LvmUi.LoadXaml("ValueFilter.xaml");
            LvmUi.Themed(root, owner.Palette());
            ((TextBlock)root.FindName("ColTxt")).Text = title ?? "";
            var list = (ListBox)root.FindName("ValueList");
            find = (TextBox)root.FindName("FindBox");
            foreach (string value in values)
            {
                var cb = new CheckBox { Content = value, IsChecked = allowed == null || allowed.Contains(value), Margin = new Thickness(0, 1, 0, 1) };
                boxes.Add(cb);
                list.Items.Add(cb);
            }
            ((TextBlock)root.FindName("NoteTxt")).Text = values.Count >= 3000
                ? "Showing the first 3000 values - type in the column's filter box to narrow."
                : values.Count + " values";
            find.TextChanged += (s, a) =>
            {
                foreach (CheckBox cb in boxes)
                    cb.Visibility = LvmCore.AllWords(Convert.ToString(cb.Content), find.Text) ? Visibility.Visible : Visibility.Collapsed;
            };
            ((Button)root.FindName("AllBtn")).Click += (s, a) => SetAll(true);
            ((Button)root.FindName("NoneBtn")).Click += (s, a) => SetAll(false);
            ((Button)root.FindName("OkBtn")).Click += (s, a) => OnOk();
            ((Button)root.FindName("CancelBtn")).Click += (s, a) => popup.IsOpen = false;
            popup = new Popup
            {
                Child = root, PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true,
            };
            popup.IsOpen = true;
            try
            {
                find.Focus();
            }
            catch (Exception)
            {
            }
        }

        private void SetAll(bool value)
        {
            foreach (CheckBox cb in boxes)
                if (cb.Visibility == Visibility.Visible) cb.IsChecked = value;
        }

        private void OnOk()
        {
            var ticked = new HashSet<string>(boxes.Where(cb => cb.IsChecked == true).Select(cb => Convert.ToString(cb.Content)));
            popup.IsOpen = false;
            onApply(ticked.Count == boxes.Count ? null : ticked);   // everything ticked: no filter; nothing ticked shows nothing
        }
    }

    /// <summary>Pick the level to associate the chosen elements with (port of lvm_window.AssignDialog).</summary>
    public sealed class LvmAssignDialog
    {
        private readonly LvmCore.Model model;
        private readonly List<long> ids;
        private readonly Window win;
        private readonly ListBox list;
        private readonly TextBlock preview;
        private readonly Button ok;
        private readonly List<KeyValuePair<ListBoxItem, LvmLevel>> items = new List<KeyValuePair<ListBoxItem, LvmLevel>>();
        private long? target;

        public LvmAssignDialog(LvmWindow owner, List<long> ids)
        {
            model = owner.Model;
            this.ids = ids;
            win = (Window)LvmUi.LoadXaml("AssignLevel.xaml");
            LvmUi.DialogChrome(win, owner.Palette(), owner.Chrome);
            list = (ListBox)win.FindName("LevelList");
            preview = (TextBlock)win.FindName("PreviewTxt");
            ok = (Button)win.FindName("OkBtn");
            LvmUi.LineIcon(ok, "assign", "Assign");
            var counts = new Dictionary<long, int>();
            foreach (long i in ids)
            {
                LvmElement info;
                if (!model.Elements.TryGetValue(i, out info)) continue;
                int c;
                counts.TryGetValue(info.Level, out c);
                counts[info.Level] = c + 1;
            }
            var on = new List<string>();
            foreach (LvmLevel lv in model.Levels)
            {
                int c;
                if (counts.TryGetValue(lv.Id, out c) && c > 0) on.Add(lv.Name + " (" + c + ")");
            }
            ((TextBlock)win.FindName("SelectionTxt")).Text = LvmCore.Thousands(ids.Count) + " element" + LvmCore.Plural(ids.Count) + " chosen, on " +
                                                             (on.Count > 0 ? string.Join(", ", on) : "-") + ".";
            foreach (LvmLevel lv in model.Levels)
            {
                int c;
                counts.TryGetValue(lv.Id, out c);
                TextBlock ignored;
                ListBoxItem item = LvmDialogs.LevelItem(lv, c > 0 ? c + " chosen here" : "", out ignored);
                items.Add(new KeyValuePair<ListBoxItem, LvmLevel>(item, lv));
                list.Items.Add(item);
            }
            ((TextBox)win.FindName("FilterBox")).TextChanged += (s, a) =>
            {
                string text = ((TextBox)s).Text;
                foreach (var kv in items) kv.Key.Visibility = LvmCore.AllWords(kv.Value.Name, text) ? Visibility.Visible : Visibility.Collapsed;
            };
            list.SelectionChanged += (s, a) => OnPick();
            list.MouseDoubleClick += (s, a) =>
            {
                if (ok.IsEnabled) Finish(Picked());
            };
            ok.Click += (s, a) => Finish(Picked());
            ((Button)win.FindName("CancelBtn")).Click += (s, a) => Finish(null);
        }

        private long? Picked()
        {
            var item = list.SelectedItem as ListBoxItem;
            return item != null ? (long?)(long)item.Tag : null;
        }

        private void OnPick()
        {
            long? t = Picked();
            if (t == null)
            {
                ok.IsEnabled = false;
                preview.Text = "Pick a level.";
                return;
            }
            LvmCore.Plan plan = LvmCore.PlanAssign(model, ids, t.Value);
            preview.Text = LvmCore.PlanSummary(model, plan, t.Value);
            ok.IsEnabled = plan.Do.Count > 0;
            LvmUi.SetLabel(ok, "Assign to " + model.LevelName(t.Value));
        }

        private void Finish(long? value)
        {
            target = value;
            win.Close();
        }

        public long? Show()
        {
            win.ShowDialog();
            return target;
        }
    }

    /// <summary>
    /// Pick the level the elements go to and see Revit's own list of what goes with the level (port of
    /// lvm_window.DeleteLevelDialog). Show returns the target level (null when there is nothing to move), cancelled on cancel.
    /// </summary>
    public sealed class LvmDeleteLevelDialog
    {
        private readonly LvmCore.Model model;
        private readonly long source;
        private readonly LvmCore.Impact impact;
        private readonly Window win;
        private readonly ListBox list;
        private readonly StackPanel panel;
        private readonly Button ok;
        private readonly List<KeyValuePair<ListBoxItem, LvmLevel>> items = new List<KeyValuePair<ListBoxItem, LvmLevel>>();
        private bool cancelled = true;
        private long? result;

        public LvmDeleteLevelDialog(LvmWindow owner, long source, LvmCore.Impact impact)
        {
            model = owner.Model;
            this.source = source;
            this.impact = impact;
            win = (Window)LvmUi.LoadXaml("DeleteLevel.xaml");
            LvmUi.DialogChrome(win, owner.Palette(), owner.Chrome);
            LvmLevel src = model.LevelById[source];
            ((TextBlock)win.FindName("QuestionTxt")).Text = "Delete " + src.Name + " (" + LvmCore.FmtMm(src.Disp) + " mm)?";
            list = (ListBox)win.FindName("LevelList");
            panel = (StackPanel)win.FindName("ImpactPanel");
            ok = (Button)win.FindName("OkBtn");
            LvmUi.LineIcon(ok, "delete", "Delete " + src.Name);
            foreach (LvmLevel lv in model.Levels)
            {
                if (lv.Id == source) continue;
                TextBlock ignored;
                ListBoxItem item = LvmDialogs.LevelItem(lv, null, out ignored);
                items.Add(new KeyValuePair<ListBoxItem, LvmLevel>(item, lv));
                list.Items.Add(item);
            }
            if (impact.Blocked)
            {
                var block = (TextBlock)win.FindName("BlockTxt");
                block.Text = "The active view, " + impact.ActiveName + ", is on this level and Revit cannot delete the view you are in. " +
                             "Open another view, then try again.";
                block.Visibility = Visibility.Visible;
            }
            ((TextBox)win.FindName("FilterBox")).TextChanged += (s, a) =>
            {
                string text = ((TextBox)s).Text;
                foreach (var kv in items) kv.Key.Visibility = LvmCore.AllWords(kv.Value.Name, text) ? Visibility.Visible : Visibility.Collapsed;
            };
            list.SelectionChanged += (s, a) => ShowImpact();
            ok.Click += (s, a) =>
            {
                result = Picked();
                cancelled = false;
                win.Close();
            };
            ((Button)win.FindName("CancelBtn")).Click += (s, a) => win.Close();
            ShowImpact();
        }

        private long? Picked()
        {
            var item = list.SelectedItem as ListBoxItem;
            return item != null ? (long?)(long)item.Tag : null;
        }

        private void ShowImpact()
        {
            long? target = Picked();
            panel.Children.Clear();
            foreach (string line in LvmCore.ImpactLines(model, source, target, impact))
            {
                var tb = new TextBlock { Text = "•  " + line, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) };
                tb.SetResourceReference(TextBlock.ForegroundProperty, line.Contains("DELETED") ? "Red" : "Text");
                panel.Children.Add(tb);
            }
            bool needsTarget = impact.Moving.Count > 0;
            ok.IsEnabled = !impact.Blocked && (target != null || !needsTarget);
        }

        public long? Show(out bool wasCancelled)
        {
            win.ShowDialog();
            wasCancelled = cancelled;
            return result;
        }
    }

    /// <summary>Pick the project parameters to show as columns (port of lvm_window.ParamDialog). Null on cancel.</summary>
    public sealed class LvmParamDialog
    {
        private readonly Window win;
        private readonly List<string> current;
        private readonly List<CheckBox> boxes = new List<CheckBox>();
        private readonly TextBlock count;
        private List<string> result;

        public LvmParamDialog(LvmWindow owner, List<KeyValuePair<string, string>> names, List<string> current)
        {
            this.current = new List<string>(current);
            win = (Window)LvmUi.LoadXaml("AddParameter.xaml");
            LvmUi.DialogChrome(win, owner.Palette(), owner.Chrome);
            var list = (ListBox)win.FindName("ParamList");
            count = (TextBlock)win.FindName("CountTxt");
            var known = new HashSet<string>(names.Select(n => n.Key));
            var rows = new List<KeyValuePair<string, string>>(names);
            foreach (string n in current)
                if (!known.Contains(n)) rows.Add(new KeyValuePair<string, string>(n, "not found in the sample"));
            foreach (var row in rows)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(LvmUi.TextBlock(row.Key));
                content.Children.Add(LvmUi.TextBlock("   " + row.Value, true));
                var cb = new CheckBox { Content = content, Tag = row.Key, IsChecked = current.Contains(row.Key), Margin = new Thickness(0, 2, 0, 2) };
                cb.Click += (s, a) => Count();
                boxes.Add(cb);
                list.Items.Add(cb);
            }
            ((TextBox)win.FindName("FilterBox")).TextChanged += (s, a) =>
            {
                string text = ((TextBox)s).Text;
                foreach (CheckBox cb in boxes) cb.Visibility = LvmCore.AllWords((string)cb.Tag, text) ? Visibility.Visible : Visibility.Collapsed;
            };
            ((Button)win.FindName("OkBtn")).Click += (s, a) =>
            {
                List<string> ticked = Ticked();
                List<string> keep = this.current.Where(ticked.Contains).ToList();
                List<string> add = ticked.Where(p => !keep.Contains(p)).OrderBy(p => p, LvmCore.Natural).ToList();
                result = keep.Concat(add).ToList();
                win.Close();
            };
            ((Button)win.FindName("CancelBtn")).Click += (s, a) =>
            {
                result = null;
                win.Close();
            };
            Count();
        }

        private List<string> Ticked()
        {
            return boxes.Where(cb => cb.IsChecked == true).Select(cb => (string)cb.Tag).ToList();
        }

        private void Count()
        {
            count.Text = Ticked().Count + " ticked";
        }

        public List<string> Show()
        {
            win.ShowDialog();
            return result;
        }
    }

    /// <summary>What did not change and why (port of lvm_window.ResultsDialog). Modeless: Revit stays usable, Select in Revit works.</summary>
    public sealed class LvmResultsDialog
    {
        private static readonly string[] Headings = { "Element ID", "Category", "Element", "Level", "Outcome", "Reason" };

        private readonly LvmWindow owner;
        private readonly List<string[]> rows;
        private readonly Window win;
        private readonly DataGrid grid;

        public LvmResultsDialog(LvmWindow owner, string title, string summary, List<string[]> rows)
        {
            this.owner = owner;
            this.rows = rows;
            win = (Window)LvmUi.LoadXaml("Results.xaml");
            LvmUi.DialogChrome(win, owner.Palette(), owner.Chrome);
            ((TextBlock)win.FindName("TitleTxt")).Text = title ?? "";
            ((TextBlock)win.FindName("SummaryTxt")).Text = summary ?? "";
            grid = (DataGrid)win.FindName("Table");
            var table = new DataTable("results");
            for (int i = 0; i < Headings.Length; i++) table.Columns.Add("c" + i, typeof(string));
            foreach (string[] row in rows)
            {
                DataRow dr = table.NewRow();
                for (int i = 0; i < row.Length && i < Headings.Length; i++) dr["c" + i] = row[i] ?? "";
                table.Rows.Add(dr);
            }
            double[] widths = { 0.7, 1.0, 2.0, 1.0, 0.9, 3.0 };
            var style = win.TryFindResource("CellText") as Style;
            for (int i = 0; i < Headings.Length; i++)
            {
                var col = new DataGridTextColumn
                {
                    Header = Headings[i], Binding = new Binding("c" + i), Width = new DataGridLength(widths[i], DataGridLengthUnitType.Star),
                };
                if (style != null) col.ElementStyle = style;
                grid.Columns.Add(col);
            }
            grid.SetResourceReference(DataGrid.RowStyleProperty, "LvmRow");
            grid.ItemsSource = table.DefaultView;
            ((Button)win.FindName("OkBtn")).Click += (s, a) => win.Close();
            ((Button)win.FindName("SelectBtn")).Click += (s, a) => owner.SelectIds(PickedIds(), false);
            ((Button)win.FindName("CopyBtn")).Click += (s, a) => Copy();
        }

        private List<long> PickedIds()
        {
            var output = new List<long>();
            System.Collections.IList items = grid.SelectedItems.Count > 0 ? grid.SelectedItems : (System.Collections.IList)grid.Items;
            foreach (object item in items)
            {
                var view = item as DataRowView;
                long id;
                if (view != null && long.TryParse(Convert.ToString(view["c0"]), System.Globalization.NumberStyles.Integer, LvmCore.Inv, out id))
                    output.Add(id);
            }
            return output;
        }

        private void Copy()
        {
            var lines = new List<string> { string.Join("\t", Headings) };
            foreach (string[] row in rows) lines.Add(string.Join("\t", row));
            try
            {
                Clipboard.SetText(string.Join("\r\n", lines));
            }
            catch (Exception)
            {
            }
        }

        public void Show()
        {
            // modeless, so the window can stay open (or shrunk) while you look
            win.Show();
        }
    }
}
