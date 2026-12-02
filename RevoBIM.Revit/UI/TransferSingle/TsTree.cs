using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.Tools.TransferSingle;

using CheckBox = System.Windows.Controls.CheckBox;
using Grid = System.Windows.Controls.Grid;
using TreeView = System.Windows.Controls.TreeView;

namespace RevoBIM.UI.TransferSingle
{
    /// <summary>
    /// The two-level tick tree of a tab: groups (kinds of setting, or family categories) holding items. Items are realised
    /// when a group is first opened, which keeps a model with thousands of styles quick. Colours are resource references,
    /// so a theme swap reaches them.
    /// </summary>
    internal sealed class TsTree
    {
        private const string Dummy = "__dummy__";

        private sealed class Row
        {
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
        }

        public List<TsGroup> Groups { get { return groups; } }

        public void SetGroups(List<TsGroup> value, string search)
        {
            groups = value ?? new List<TsGroup>();
            Rebuild(search);
        }

        /// <summary>A group whose own name matches shows all its items (closed); otherwise it opens on just the items that match.</summary>
        public void Rebuild(string search)
        {
            term = (search ?? "").Trim();
            updating = true;
            int shown = 0;
            try
            {
                tree.Items.Clear();
                rows.Clear();
                foreach (TsGroup g in groups)
                {
                    if (term.Length > 0 && !g.Match(term)) continue;
                    bool own = term.Length == 0 || g.OwnMatch(term);
                    TreeViewItem item = MakeGroup(g, own);
                    if (!own)
                    {
                        foreach (TsItem i in g.Items)
                            if (i.Match(term)) item.Items.Add(MakeItem(i));
                        item.IsExpanded = true;
                    }
                    tree.Items.Add(item);
                    shown++;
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

        private TreeViewItem MakeGroup(TsGroup g, bool lazy)
        {
            var item = new TreeViewItem { IsExpanded = false };
            item.Header = MakeHeader(item, new Row { Group = g }, g.Name, g.Items.Count.ToString(), g.State(), true);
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
            item.Header = MakeHeader(item, new Row { Item = i }, i.Name, i.Extra, i.Checked, false);
            return item;
        }

        private FrameworkElement MakeHeader(TreeViewItem item, Row row, string name, string extra, bool? state, bool isGroup)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis };
            var check = new CheckBox
            {
                Content = label,
                IsThreeState = false, // mixed is only ever set from code
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                IsChecked = state,
                Tag = item,
                ToolTip = name,
            };
            if (isGroup) check.FontWeight = FontWeights.SemiBold;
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
            // turning that mixed back into "ticked" made a ticked group impossible to untick.
            if (row.Group != null)
            {
                // a group ticks what it is showing: everything, or under a search only the items that matched
                List<TsItem> shown = Shown(row.Group);
                bool value = !(shown.Count > 0 && shown.TrueForAll(i => i.Checked));
                foreach (TsItem i in shown) i.Checked = value;
            }
            else
            {
                row.Item.Checked = !row.Item.Checked;
            }
            RefreshStates();
            if (onChange != null) onChange();
        }

        private List<TsItem> Shown(TsGroup g)
        {
            if (term.Length == 0 || g.OwnMatch(term)) return g.Items;
            return g.Items.FindAll(i => i.Match(term));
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
                        r.Check.IsChecked = r.Group != null ? r.Group.State() : r.Item.Checked;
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
            {
                if (term.Length == 0 || g.OwnMatch(term))
                {
                    g.SetState(value);
                    continue;
                }
                foreach (TsItem i in g.Items)
                    if (i.Match(term)) i.Checked = value;
            }
            RefreshStates();
            if (onChange != null) onChange();
        }

        public void ExpandAll(bool expand)
        {
            foreach (object o in tree.Items)
            {
                var item = o as TreeViewItem;
                if (item == null) continue;
                if (expand) Realise(item);
                item.IsExpanded = expand;
            }
            RefreshStates();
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
