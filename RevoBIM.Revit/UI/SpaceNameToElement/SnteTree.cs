using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.Tools.SpaceNameToElement;

using CheckBox = System.Windows.Controls.CheckBox;
using Grid = System.Windows.Controls.Grid;
using TreeView = System.Windows.Controls.TreeView;

namespace RevoBIM.UI.SpaceNameToElement
{
    /// <summary>
    /// The category / family / type tree (port of snte_tree.py). Items are real WPF elements built in code, which keeps
    /// lazy expansion and tri-state ticking simple. Colours are resource references so a theme swap reaches them.
    /// </summary>
    internal sealed class SnteTree
    {
        private const string Dummy = "__dummy__";

        private enum Kind { Cat, Fam, Type }

        private sealed class Info
        {
            public TreeNode Node;
            public Kind Kind;
            public CheckBox Check;
        }

        private readonly TreeView tree;
        private readonly UIElement emptyLabel;
        private readonly Action onChange;
        private readonly Dictionary<TreeViewItem, Info> map = new Dictionary<TreeViewItem, Info>();
        private List<CategoryNode> catNodes = new List<CategoryNode>();
        private bool updating;

        public SnteTree(TreeView tree, UIElement emptyLabel, Action onChange)
        {
            this.tree = tree;
            this.emptyLabel = emptyLabel;
            this.onChange = onChange;
        }

        public void SetNodes(List<CategoryNode> nodes)
        {
            catNodes = nodes;
            Rebuild("");
        }

        /// <summary>
        /// Filter on all three levels, and open each branch only as far as the level the keyword matched: a hit on the
        /// category shows it collapsed, a hit further down opens the branch until the match is on screen.
        /// </summary>
        public void Rebuild(string keyword)
        {
            keyword = (keyword ?? "").Trim().ToLowerInvariant();
            updating = true;
            int shown = 0;
            try
            {
                tree.Items.Clear();
                map.Clear();
                foreach (CategoryNode c in catNodes)
                {
                    if (keyword.Length > 0 && !c.Match(keyword)) continue;
                    bool own = keyword.Length == 0 || c.Name.ToLowerInvariant().Contains(keyword);
                    TreeViewItem item = MakeItem(c, Kind.Cat, own);
                    if (!own)
                    {
                        AddChildren(item, c, Kind.Cat, keyword, false);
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
            if (emptyLabel != null) emptyLabel.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AddChildren(TreeViewItem item, TreeNode node, Kind kind, string keyword, bool ancestorMatched)
        {
            if (kind == Kind.Cat)
            {
                foreach (FamilyNode f in ((CategoryNode)node).FamilyList)
                {
                    bool own = ancestorMatched || f.Name.ToLowerInvariant().Contains(keyword);
                    if (!own && !f.Match(keyword)) continue;
                    TreeViewItem sub = MakeItem(f, Kind.Fam, own);
                    if (!own)
                    {
                        AddChildren(sub, f, Kind.Fam, keyword, false);
                        sub.IsExpanded = true;
                    }
                    item.Items.Add(sub);
                }
            }
            else if (kind == Kind.Fam)
            {
                foreach (TypeNode t in ((FamilyNode)node).TypeList)
                {
                    if (!ancestorMatched && !t.Match(keyword)) continue;
                    item.Items.Add(MakeItem(t, Kind.Type, false));
                }
            }
        }

        private TreeViewItem MakeItem(TreeNode node, Kind kind, bool lazy)
        {
            var item = new TreeViewItem { IsExpanded = false };
            item.Header = MakeHeader(node, kind, item);
            if (kind != Kind.Type && lazy)
            {
                item.Items.Add(Dummy); // realised on first expand
                item.Expanded += OnExpanded;
            }
            return item;
        }

        private FrameworkElement MakeHeader(TreeNode node, Kind kind, TreeViewItem item)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var check = new CheckBox
            {
                Content = node.Name,
                IsThreeState = kind != Kind.Type,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                IsChecked = node.State(),
                Tag = item,
            };
            if (kind == Kind.Cat) check.FontWeight = FontWeights.SemiBold;
            check.Checked += OnToggled;
            check.Unchecked += OnToggled;
            check.Indeterminate += OnToggled;
            Grid.SetColumn(check, 0);
            grid.Children.Add(check);

            var count = new TextBlock
            {
                Text = node.Count.ToString(),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
            };
            count.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            Grid.SetColumn(count, 1);
            grid.Children.Add(count);

            map[item] = new Info { Node = node, Kind = kind, Check = check };
            return grid;
        }

        private void OnExpanded(object sender, RoutedEventArgs args)
        {
            var item = sender as TreeViewItem;
            if (item == null || !ReferenceEquals(args.OriginalSource, item)) return;
            if (item.Items.Count != 1 || !(item.Items[0] is string) || (string)item.Items[0] != Dummy) return;
            Info info;
            if (!map.TryGetValue(item, out info)) return;
            updating = true;
            try
            {
                item.Items.Clear();
                if (info.Kind == Kind.Cat)
                    foreach (FamilyNode f in ((CategoryNode)info.Node).FamilyList) item.Items.Add(MakeItem(f, Kind.Fam, true));
                else if (info.Kind == Kind.Fam)
                    foreach (TypeNode t in ((FamilyNode)info.Node).TypeList) item.Items.Add(MakeItem(t, Kind.Type, false));
            }
            finally
            {
                updating = false;
            }
            args.Handled = true;
        }

        private void OnToggled(object sender, RoutedEventArgs args)
        {
            if (updating) return;
            var check = sender as CheckBox;
            var item = check == null ? null : check.Tag as TreeViewItem;
            Info info;
            if (item == null || !map.TryGetValue(item, out info)) return;

            bool? value = check.IsChecked;
            if (value == null)
            {
                // a click never lands on mixed: that state is only set from code, so a click through it ticks all
                value = true;
                updating = true;
                try
                {
                    check.IsChecked = true;
                }
                finally
                {
                    updating = false;
                }
            }
            info.Node.SetState(value.Value);
            RefreshStates();
            if (onChange != null) onChange();
        }

        /// <summary>Push the nodes' state back onto whichever checkboxes exist.</summary>
        public void RefreshStates()
        {
            updating = true;
            try
            {
                foreach (Info info in map.Values)
                {
                    try
                    {
                        info.Check.IsChecked = info.Node.State();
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

        /// <summary>All / None act on exactly what the search is showing, by the rule the tree was built with.</summary>
        public void SetVisible(bool value, string keyword)
        {
            keyword = (keyword ?? "").Trim().ToLowerInvariant();
            foreach (CategoryNode c in catNodes)
            {
                if (keyword.Length == 0)
                {
                    c.SetState(value);
                    continue;
                }
                if (!c.Match(keyword)) continue;
                if (c.Name.ToLowerInvariant().Contains(keyword))
                {
                    c.SetState(value);
                    continue;
                }
                foreach (FamilyNode f in c.Families.Values)
                {
                    if (f.Name.ToLowerInvariant().Contains(keyword))
                    {
                        f.SetState(value);
                        continue;
                    }
                    foreach (TypeNode t in f.Types.Values)
                        if (t.Match(keyword)) t.SetState(value);
                }
            }
            RefreshStates();
            if (onChange != null) onChange();
        }

        /// <summary>Re-tick categories by name after a refresh.</summary>
        public void RestoreSelection(IEnumerable<string> names)
        {
            var wanted = new HashSet<string>((names ?? Enumerable.Empty<string>()).Select(n => n.ToLowerInvariant()));
            if (wanted.Count == 0) return;
            foreach (CategoryNode c in catNodes)
                if (wanted.Contains(c.Name.ToLowerInvariant())) c.SetState(true);
            RefreshStates();
        }
    }
}
