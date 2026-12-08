using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RevoBIM.Tools.TransferSingle;

using CheckBox = System.Windows.Controls.CheckBox;
using Grid = System.Windows.Controls.Grid;
using TreeView = System.Windows.Controls.TreeView;

namespace RevoBIM.UI.TransferSingle
{
    /// <summary>
    /// The tick tree of a tab: groups (kinds of setting, or family categories) holding items, and on the families tab a
    /// discipline level above the categories. Items are realised when a group is first opened, which keeps a model with
    /// thousands of styles quick. Typing a letter in the tree jumps to the next row starting with it. Colours are
    /// resource references, so a theme swap reaches them.
    /// </summary>
    internal sealed class TsTree
    {
        private const string Dummy = "__dummy__";

        /// <summary>Discipline headings: icon geometry (filled, 16 x 16) and the palette brush it is drawn in.</summary>
        private static readonly Dictionary<string, KeyValuePair<string, string>> DisciplineIcons = new Dictionary<string, KeyValuePair<string, string>>
        {
            // a luggage tag with its hole
            { TsCore.DiscTags, Pair("M 1,4 L 10,4 L 15,8 L 10,12 L 1,12 Z M 10.5,7 A 1,1 0 1 0 10.5,9 A 1,1 0 1 0 10.5,7 Z", "Text") },
            // a drop
            { TsCore.DiscMechanical, Pair("M 8,0.5 C 8,0.5 2.5,7 2.5,10.2 A 5.5,5.5 0 0 0 13.5,10.2 C 13.5,7 8,0.5 8,0.5 Z", "Blue") },
            // a lightning bolt
            { TsCore.DiscElectrical, Pair("M 9.5,0.5 L 2.5,9 L 7,9 L 5.5,15.5 L 13.5,6.5 L 9,6.5 Z", "Orange") },
            // a drop rod from the soffit with a pipe ring
            { TsCore.DiscHangers, Pair("M 2,0.5 L 14,0.5 L 14,2.2 L 8.8,2.2 L 8.8,6.6 A 4.5,4.5 0 1 1 7.2,6.6 L 7.2,2.2 L 2,2.2 Z M 8,8.4 A 2.6,2.6 0 1 0 8,13.6 A 2.6,2.6 0 1 0 8,8.4 Z", "Orange") },
            // a house
            { TsCore.DiscArchitecture, Pair("M 8,0.5 L 15.5,7 L 13,7 L 13,15 L 9.5,15 L 9.5,10.5 L 6.5,10.5 L 6.5,15 L 3,15 L 3,7 L 0.5,7 Z", "Purple") },
            // an I-beam
            { TsCore.DiscStructure, Pair("M 1.5,1.5 L 14.5,1.5 L 14.5,4.5 L 9.5,4.5 L 9.5,11.5 L 14.5,11.5 L 14.5,14.5 L 1.5,14.5 L 1.5,11.5 L 6.5,11.5 L 6.5,4.5 L 1.5,4.5 Z", "Red") },
            // hills
            { TsCore.DiscCivil, Pair("M 0.5,14 L 5,6 L 8,10.5 L 11,4 L 15.5,14 Z", "Green") },
            // a section head: circle with a pointer
            { TsCore.DiscDetail, Pair("M 7,2 A 6,6 0 1 0 7,14 A 6,6 0 1 0 7,2 Z M 7,4.5 A 3.5,3.5 0 1 1 7,11.5 A 3.5,3.5 0 1 1 7,4.5 Z M 12,4 L 16,8 L 12,12 Z", "Teal") },
            // four squares
            { TsCore.DiscMisc, Pair("M 1.5,1.5 L 7,1.5 L 7,7 L 1.5,7 Z M 9,1.5 L 14.5,1.5 L 14.5,7 L 9,7 Z M 1.5,9 L 7,9 L 7,14.5 L 1.5,14.5 Z M 9,9 L 14.5,9 L 14.5,14.5 L 9,14.5 Z", "Muted") },
        };

        private static KeyValuePair<string, string> Pair(string a, string b)
        {
            return new KeyValuePair<string, string>(a, b);
        }

        private sealed class Row
        {
            public string Name;
            public string Discipline;
            public List<TsGroup> DisciplineGroups;
            public TsGroup Group;
            public TsItem Item;
            public CheckBox Check;
        }

        private readonly TreeView tree;
        private readonly UIElement emptyLabel;
        private readonly Action onChange;
        private readonly Dictionary<TreeViewItem, Row> rows = new Dictionary<TreeViewItem, Row>();
        private List<TsGroup> groups = new List<TsGroup>();
        private string term = "";
        private bool updating;

        public TsTree(TreeView tree, UIElement emptyLabel, Action onChange)
        {
            this.tree = tree;
            this.emptyLabel = emptyLabel;
            this.onChange = onChange;
            tree.PreviewTextInput += OnTextInput;
        }

        public List<TsGroup> Groups { get { return groups; } }

        private bool HasDisciplines
        {
            get { return groups.Any(g => g.Disciplines != null && g.Disciplines.Count > 0); }
        }

        public void SetGroups(List<TsGroup> value, string search)
        {
            groups = value ?? new List<TsGroup>();
            Rebuild(search);
        }

        /// <summary>
        /// A group whose own name matches shows all its items (closed); otherwise it opens on just the items that match.
        /// Disciplines stay open, so the categories under them are in view.
        /// </summary>
        public void Rebuild(string search)
        {
            term = (search ?? "").Trim();
            updating = true;
            int shown = 0;
            try
            {
                tree.Items.Clear();
                rows.Clear();
                if (HasDisciplines)
                {
                    foreach (string disc in TsCore.Disciplines)
                    {
                        List<TsGroup> mine = groups.Where(g => g.Disciplines.Contains(disc)).ToList();
                        List<TsGroup> visible = mine.Where(g => term.Length == 0 || g.Match(term)).ToList();
                        if (visible.Count == 0) continue;
                        TreeViewItem d = MakeDiscipline(disc, mine);
                        foreach (TsGroup g in visible) d.Items.Add(MakeGroupWithItems(g));
                        // closed to start with; a search opens them so the matches are in view
                        d.IsExpanded = term.Length > 0;
                        tree.Items.Add(d);
                        shown++;
                    }
                }
                else
                {
                    // groups with a Path sit under nested headings (Views / Floor Plan / <view type>), built as first met
                    var headings = new Dictionary<string, TreeViewItem>(StringComparer.OrdinalIgnoreCase);
                    foreach (TsGroup g in groups)
                    {
                        if (term.Length > 0 && !g.Match(term)) continue;
                        if (g.Path == null || g.Path.Count == 0)
                        {
                            tree.Items.Add(MakeGroupWithItems(g));
                            shown++;
                            continue;
                        }
                        ItemCollection parent = tree.Items;
                        string key = "";
                        for (int depth = 0; depth < g.Path.Count; depth++)
                        {
                            key += "\u0001" + g.Path[depth];
                            TreeViewItem h;
                            if (!headings.TryGetValue(key, out h))
                            {
                                int d = depth;
                                List<TsGroup> under = groups.Where(x => x.Path != null && x.Path.Count > d &&
                                                                        x.Path.Take(d + 1).SequenceEqual(g.Path.Take(d + 1), StringComparer.OrdinalIgnoreCase)).ToList();
                                h = MakeHeading(g.Path[depth], under, depth == 0);
                                h.IsExpanded = term.Length > 0;
                                headings[key] = h;
                                parent.Add(h);
                                if (depth == 0) shown++;
                            }
                            parent = h.Items;
                        }
                        parent.Add(MakeGroupWithItems(g));
                    }
                }
            }
            finally
            {
                updating = false;
            }
            if (emptyLabel != null)
            {
                var label = emptyLabel as TextBlock;
                if (label != null)
                {
                    label.Text = groups.Count == 0 ? "Nothing to transfer in this model." : "Nothing matches that search.";
                    label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                }
                emptyLabel.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private TreeViewItem MakeGroupWithItems(TsGroup g)
        {
            bool own = term.Length == 0 || g.OwnMatch(term);
            TreeViewItem item = MakeGroup(g, own);
            if (!own)
            {
                foreach (TsItem i in g.Items)
                    if (i.Match(term)) item.Items.Add(MakeItem(i));
                item.IsExpanded = true;
            }
            return item;
        }

        private TreeViewItem MakeDiscipline(string disc, List<TsGroup> mine)
        {
            var item = new TreeViewItem { IsExpanded = false };
            var row = new Row { Name = disc, Discipline = disc, DisciplineGroups = mine };
            int families = mine.Sum(g => g.Items.Count);

            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            KeyValuePair<string, string> icon;
            if (DisciplineIcons.TryGetValue(disc, out icon))
            {
                var path = new Path
                {
                    Data = Geometry.Parse(icon.Key),
                    Width = 16,
                    Height = 16,
                    Stretch = Stretch.Uniform,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                path.SetResourceReference(Shape.FillProperty, icon.Value);
                panel.Children.Add(path);
            }
            panel.Children.Add(new TextBlock { Text = disc, FontSize = 14.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            item.Header = MakeHeader(item, row, panel, families + " " + TsCore.Plural(families, "family", "families"), DisciplineState(row), true);
            item.Margin = new Thickness(0, 4, 0, 2);
            return item;
        }

        /// <summary>A heading over groups on the settings tab (Views, a view type): ticks everything under it, shows the item count.</summary>
        private TreeViewItem MakeHeading(string name, List<TsGroup> under, bool top)
        {
            var item = new TreeViewItem { IsExpanded = false };
            var row = new Row { Name = name, Discipline = name, DisciplineGroups = under };
            int count = under.Sum(g => g.Items.Count);
            var text = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center };
            if (top) text.FontWeight = FontWeights.Bold;
            item.Header = MakeHeader(item, row, text, count.ToString(), DisciplineState(row), true);
            return item;
        }

        private TreeViewItem MakeGroup(TsGroup g, bool lazy)
        {
            var item = new TreeViewItem { IsExpanded = false };
            item.Header = MakeHeader(item, new Row { Name = g.Name, Group = g }, Label(g.Name), string.IsNullOrEmpty(g.Extra) ? g.Items.Count.ToString() : g.Extra, g.State(), true);
            if (lazy)
            {
                item.Items.Add(Dummy);
                item.Expanded += OnExpanded;
            }
            return item;
        }

        private TreeViewItem MakeItem(TsItem i)
        {
            var item = new TreeViewItem { IsExpanded = false };
            item.Header = MakeHeader(item, new Row { Name = i.Name, Item = i }, Label(i.Name), i.Extra, i.Checked, false);
            return item;
        }

        private static TextBlock Label(string text)
        {
            return new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        }

        private FrameworkElement MakeHeader(TreeViewItem item, Row row, FrameworkElement content, string extra, bool? state, bool bold)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var check = new CheckBox
            {
                Content = content,
                IsThreeState = false, // mixed is only ever set from code
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                IsChecked = state,
                Tag = item,
                ToolTip = row.Name,
            };
            if (bold) check.FontWeight = FontWeights.SemiBold;
            check.Checked += OnToggled;
            check.Unchecked += OnToggled;
            check.Indeterminate += OnToggled;
            Grid.SetColumn(check, 0);
            grid.Children.Add(check);

            var count = new TextBlock
            {
                Text = extra ?? "",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            };
            count.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Grid.SetColumn(count, 1);
            grid.Children.Add(count);

            row.Check = check;
            rows[item] = row;
            return grid;
        }

        private void OnExpanded(object sender, RoutedEventArgs args)
        {
            var item = sender as TreeViewItem;
            if (item == null || !ReferenceEquals(args.OriginalSource, item)) return;
            Realise(item);
            args.Handled = true;
        }

        private void Realise(TreeViewItem item)
        {
            if (item.Items.Count != 1 || !(item.Items[0] is string) || (string)item.Items[0] != Dummy) return;
            Row row;
            if (!rows.TryGetValue(item, out row) || row.Group == null) return;
            bool was = updating;
            updating = true;
            try
            {
                item.Items.Clear();
                foreach (TsItem i in row.Group.Items) item.Items.Add(MakeItem(i));
            }
            finally
            {
                updating = was;
            }
        }

        private void OnToggled(object sender, RoutedEventArgs args)
        {
            if (updating) return;
            var check = sender as CheckBox;
            var item = check == null ? null : check.Tag as TreeViewItem;
            Row row;
            if (item == null || !rows.TryGetValue(item, out row)) return;

            // The new state comes from the model, not from the checkbox: a three-state box cycles ticked -> mixed, and
            // turning that mixed back into "ticked" made a ticked group impossible to untick. All ticked -> none, else all.
            if (row.Item != null)
            {
                row.Item.Checked = !row.Item.Checked;
            }
            else
            {
                // a group or discipline ticks what it is showing: everything, or under a search only what matched
                List<TsItem> shown = row.Group != null ? Shown(row.Group) : row.DisciplineGroups.SelectMany(Shown).ToList();
                bool value = !(shown.Count > 0 && shown.TrueForAll(i => i.Checked));
                foreach (TsItem i in shown) i.Checked = value;
            }
            RefreshStates();
            if (onChange != null) onChange();
        }

        private List<TsItem> Shown(TsGroup g)
        {
            if (term.Length == 0 || g.OwnMatch(term)) return g.Items;
            if (!g.Match(term)) return new List<TsItem>();
            return g.Items.FindAll(i => i.Match(term));
        }

        private static bool? DisciplineState(Row row)
        {
            int all = 0, ticked = 0;
            foreach (TsGroup g in row.DisciplineGroups)
                foreach (TsItem i in g.Items)
                {
                    all++;
                    if (i.Checked) ticked++;
                }
            if (ticked == 0) return false;
            if (ticked == all) return true;
            return null;
        }

        /// <summary>No source chosen yet (green) or none to choose (red): an empty tree with a message in it.</summary>
        public void Prompt(string text, string brushKey)
        {
            groups = new List<TsGroup>();
            tree.Items.Clear();
            rows.Clear();
            var label = emptyLabel as TextBlock;
            if (label != null)
            {
                label.Text = text;
                label.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
                label.Visibility = Visibility.Visible;
            }
        }

        /// <summary>Push the model's ticks back onto whichever checkboxes exist.</summary>
        public void RefreshStates()
        {
            updating = true;
            try
            {
                foreach (Row r in rows.Values)
                {
                    try
                    {
                        if (r.Item != null) r.Check.IsChecked = r.Item.Checked;
                        else if (r.Group != null) r.Check.IsChecked = r.Group.State();
                        else r.Check.IsChecked = DisciplineState(r);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            finally
            {
                updating = false;
            }
        }

        /// <summary>All / None act on exactly what the search is showing.</summary>
        public void SetVisible(bool value)
        {
            foreach (TsGroup g in groups)
                foreach (TsItem i in Shown(g)) i.Checked = value;
            RefreshStates();
            if (onChange != null) onChange();
        }

        /// <summary>Everything unticked, after a transfer.</summary>
        public void ClearAll()
        {
            foreach (TsGroup g in groups) g.SetState(false);
            RefreshStates();
        }

        /// <summary>Expand opens every discipline and category; collapse closes them all.</summary>
        public void ExpandAll(bool expand)
        {
            foreach (TreeViewItem item in Walk(tree.Items, false).ToList())
            {
                Row row;
                if (!rows.TryGetValue(item, out row) || row.Item != null) continue;
                if (expand) Realise(item);
                item.IsExpanded = expand;
            }
            RefreshStates();
        }

        /// <summary>The tree's rows in display order; with onlyVisible, the children of closed rows are left out.</summary>
        private static IEnumerable<TreeViewItem> Walk(ItemCollection items, bool onlyVisible)
        {
            foreach (object o in items)
            {
                var item = o as TreeViewItem;
                if (item == null) continue;
                yield return item;
                if (onlyVisible && !item.IsExpanded) continue;
                foreach (TreeViewItem child in Walk(item.Items, onlyVisible)) yield return child;
            }
        }

        /// <summary>A letter typed in the tree goes to the next row on screen starting with it (round to the top again).</summary>
        private void OnTextInput(object sender, TextCompositionEventArgs args)
        {
            string text = args.Text;
            if (string.IsNullOrEmpty(text) || !char.IsLetterOrDigit(text[0])) return;
            char wanted = char.ToLowerInvariant(text[0]);
            List<TreeViewItem> visible = Walk(tree.Items, true).ToList();
            if (visible.Count == 0) return;

            // from the selected row; else from the deepest row holding the focus (a ticked checkbox); else from the top
            int start = visible.FindIndex(i => i.IsSelected);
            if (start < 0) start = visible.FindLastIndex(i => i.IsKeyboardFocusWithin);
            for (int step = 1; step <= visible.Count; step++)
            {
                TreeViewItem candidate = visible[(start + step + visible.Count) % visible.Count];
                Row row;
                if (!rows.TryGetValue(candidate, out row)) continue;
                string name = (row.Name ?? "").TrimStart('<', '(', '[', '"', '\'', ' ', '_');
                if (name.Length == 0 || char.ToLowerInvariant(name[0]) != wanted) continue;
                candidate.IsSelected = true;
                candidate.BringIntoView();
                candidate.Focus();
                args.Handled = true;
                return;
            }
            args.Handled = true;
        }

        /// <summary>Tick again, by group and name, what was ticked before the source was read again.</summary>
        public void Restore(HashSet<string> keys)
        {
            if (keys == null || keys.Count == 0) return;
            foreach (TsGroup g in groups)
                foreach (TsItem i in g.Items)
                    if (keys.Contains(g.Name + "|" + i.Key)) i.Checked = true;
            RefreshStates();
        }

        public HashSet<string> TickedKeys()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (TsGroup g in groups)
                foreach (TsItem i in g.Items)
                    if (i.Checked) set.Add(g.Name + "|" + i.Key);
            return set;
        }
    }
}
