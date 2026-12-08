using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RevoBIM.Tools.FamilyHarvester;
using RevoBIM.Tools.TransferSingle;

using CheckBox = System.Windows.Controls.CheckBox;
using Grid = System.Windows.Controls.Grid;
using TreeView = System.Windows.Controls.TreeView;

namespace RevoBIM.UI.FamilyHarvester
{
    /// <summary>
    /// The tick tree on Family Harvester's first page, laid out like Transfer Single's families tab: discipline headings with
    /// their symbols, family categories under them, the families under those. Each discipline also has a "System Families"
    /// folder (FhvGroups) whose families are not ticked by All or by the discipline's own box: only by the folder, a category
    /// in it, or the family itself. Families are realised when a category is first opened. Colours are resource references.
    /// </summary>
    internal sealed class FhvTree
    {
        private const string Dummy = "__dummy__";

        /// <summary>Transfer Single's discipline symbols (filled, 16 x 16) and the palette brush each is drawn in.</summary>
        private static readonly Dictionary<string, KeyValuePair<string, string>> DisciplineIcons = new Dictionary<string, KeyValuePair<string, string>>
        {
            { TsCore.DiscTags, Pair("M 1,4 L 10,4 L 15,8 L 10,12 L 1,12 Z M 10.5,7 A 1,1 0 1 0 10.5,9 A 1,1 0 1 0 10.5,7 Z", "bText") },
            { TsCore.DiscMechanical, Pair("M 8,0.5 C 8,0.5 2.5,7 2.5,10.2 A 5.5,5.5 0 0 0 13.5,10.2 C 13.5,7 8,0.5 8,0.5 Z", "bBlue") },
            { TsCore.DiscElectrical, Pair("M 9.5,0.5 L 2.5,9 L 7,9 L 5.5,15.5 L 13.5,6.5 L 9,6.5 Z", "bOrange") },
            { TsCore.DiscHangers, Pair("M 2,0.5 L 14,0.5 L 14,2.2 L 8.8,2.2 L 8.8,6.6 A 4.5,4.5 0 1 1 7.2,6.6 L 7.2,2.2 L 2,2.2 Z M 8,8.4 A 2.6,2.6 0 1 0 8,13.6 A 2.6,2.6 0 1 0 8,8.4 Z", "bOrange") },
            { TsCore.DiscArchitecture, Pair("M 8,0.5 L 15.5,7 L 13,7 L 13,15 L 9.5,15 L 9.5,10.5 L 6.5,10.5 L 6.5,15 L 3,15 L 3,7 L 0.5,7 Z", "bPurple") },
            { TsCore.DiscStructure, Pair("M 1.5,1.5 L 14.5,1.5 L 14.5,4.5 L 9.5,4.5 L 9.5,11.5 L 14.5,11.5 L 14.5,14.5 L 1.5,14.5 L 1.5,11.5 L 6.5,11.5 L 6.5,4.5 L 1.5,4.5 Z", "bRed") },
            { TsCore.DiscCivil, Pair("M 0.5,14 L 5,6 L 8,10.5 L 11,4 L 15.5,14 Z", "bGreen") },
            { TsCore.DiscDetail, Pair("M 7,2 A 6,6 0 1 0 7,14 A 6,6 0 1 0 7,2 Z M 7,4.5 A 3.5,3.5 0 1 1 7,11.5 A 3.5,3.5 0 1 1 7,4.5 Z M 12,4 L 16,8 L 12,12 Z", "bTeal") },
            { TsCore.DiscMisc, Pair("M 1.5,1.5 L 7,1.5 L 7,7 L 1.5,7 Z M 9,1.5 L 14.5,1.5 L 14.5,7 L 9,7 Z M 1.5,9 L 7,9 L 7,14.5 L 1.5,14.5 Z M 9,9 L 14.5,9 L 14.5,14.5 L 9,14.5 Z", "bMuted") },
        };

        /// <summary>A folder, for the System Families heading.</summary>
        private const string FolderIcon = "M 1,3 L 6,3 L 7.5,5 L 15,5 L 15,13.5 L 1,13.5 Z";

        private static KeyValuePair<string, string> Pair(string a, string b)
        {
            return new KeyValuePair<string, string>(a, b);
        }

        private sealed class Row
        {
            public SourceFamily Family;       // a family row
            public List<SourceFamily> Items;  // what a heading ticks (a discipline: its non-system families)
            public List<SourceFamily> All;    // everything under the heading: one tick anywhere in it shows as a grey tick
            public bool Lazy;                 // a category whose family rows are made when it is opened
            public CheckBox Check;
        }

        private readonly TreeView tree;
        private readonly TextBlock emptyLabel;
        private readonly Action onChange;
        private readonly Dictionary<TreeViewItem, Row> rows = new Dictionary<TreeViewItem, Row>();
        private List<SourceFamily> families = new List<SourceFamily>();
        private string term = "";
        private bool updating;

        public FhvTree(TreeView tree, TextBlock emptyLabel, Action onChange)
        {
            this.tree = tree;
            this.emptyLabel = emptyLabel;
            this.onChange = onChange;
        }

        public void SetFamilies(List<SourceFamily> value, string search)
        {
            families = value ?? new List<SourceFamily>();
            Rebuild(search);
        }

        public int Total { get { return families.Count; } }
        public int Ticked { get { return families.Count(f => f.Checked); } }

        /// <summary>Show only the ticked families, in their groups. Taken when it is switched on: a row unticked after that stays until the next rebuild.</summary>
        public bool OnlyTicked { get; private set; }
        private HashSet<SourceFamily> tickedShown = new HashSet<SourceFamily>();

        public void SetOnlyTicked(bool value, string search)
        {
            OnlyTicked = value;
            tickedShown = new HashSet<SourceFamily>(families.Where(f => f.Checked));
            Rebuild(search);
            if (value) ExpandAll(true);
        }

        /// <summary>The Review heading's text, e.g. "Review - no BGL_ prefix".</summary>
        public string ReviewLabel { get; set; } = "Review";
        /// <summary>Hide the Review group (families without the company prefix).</summary>
        public bool HideReview { get; private set; }

        public void SetHideReview(bool value, string search)
        {
            HideReview = value;
            Rebuild(search);
        }

        public int ReviewCount { get { return families.Count(f => f.OffPrefix); } }

        private bool Match(SourceFamily f)
        {
            if (OnlyTicked && !tickedShown.Contains(f)) return false;
            return term.Length == 0 || Has(f.Name) || Has(f.Category);
        }

        private bool Has(string text)
        {
            return (text ?? "").IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>The families the search is showing.</summary>
        private List<SourceFamily> Shown() { return families.Where(Match).ToList(); }

        // ---- building ----------------------------------------------------------------------------------

        public void Rebuild(string search)
        {
            term = (search ?? "").Trim();
            updating = true;
            int shown = 0;
            try
            {
                tree.Items.Clear();
                rows.Clear();
                // Families without the company prefix: their own group, first and in red, never ticked by All.
                List<SourceFamily> review = HideReview ? new List<SourceFamily>() : families.Where(f => f.OffPrefix && Match(f)).ToList();
                if (review.Count > 0)
                {
                    TreeViewItem r = MakeReview(review);
                    foreach (TreeViewItem category in Categories(review)) r.Items.Add(category);
                    r.IsExpanded = term.Length > 0;
                    tree.Items.Add(r);
                    shown++;
                }
                foreach (string disc in TsCore.Disciplines)
                {
                    List<SourceFamily> mine = families.Where(f => !f.OffPrefix && f.Disciplines.Contains(disc) && Match(f)).ToList();
                    if (mine.Count == 0) continue;
                    List<SourceFamily> normal = mine.Where(f => !f.IsSystem).ToList();
                    List<SourceFamily> system = mine.Where(f => f.IsSystem).ToList();

                    TreeViewItem d = MakeDiscipline(disc, mine, normal);
                    foreach (TreeViewItem category in Categories(normal)) d.Items.Add(category);
                    if (system.Count > 0)
                    {
                        TreeViewItem folder = MakeSystemFolder(system);
                        foreach (TreeViewItem category in Categories(system)) folder.Items.Add(category);
                        folder.IsExpanded = term.Length > 0;
                        d.Items.Add(folder);
                    }
                    d.IsExpanded = term.Length > 0; // closed to start with; a search opens what it found
                    tree.Items.Add(d);
                    shown++;
                }
            }
            finally
            {
                updating = false;
            }
            emptyLabel.Text = families.Count == 0 ? "This model has no editable loadable families."
                : OnlyTicked && tickedShown.Count == 0 ? "Nothing is ticked."
                : "Nothing matches that search.";
            emptyLabel.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private IEnumerable<TreeViewItem> Categories(List<SourceFamily> list)
        {
            foreach (IGrouping<string, SourceFamily> group in list.GroupBy(f => f.Category ?? "", StringComparer.OrdinalIgnoreCase)
                         .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                List<SourceFamily> items = group.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
                var item = new TreeViewItem();
                var row = new Row { Items = items, All = items };
                item.Header = MakeHeader(item, row, new TextBlock { Text = group.Key, TextTrimming = TextTrimming.CharacterEllipsis },
                    items.Count.ToString(), State(row), true, group.Key);
                // a search that hit family names (not the category) opens the category on its matches
                if (term.Length > 0 && !Has(group.Key))
                {
                    foreach (SourceFamily f in items) item.Items.Add(MakeFamily(f));
                    item.IsExpanded = true;
                }
                else
                {
                    row.Lazy = true;
                    item.Items.Add(Dummy);
                    item.Expanded += OnExpanded;
                }
                yield return item;
            }
        }

        private TreeViewItem MakeDiscipline(string disc, List<SourceFamily> all, List<SourceFamily> ticks)
        {
            var item = new TreeViewItem { Margin = new Thickness(0, 4, 0, 2) };
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            KeyValuePair<string, string> icon;
            if (DisciplineIcons.TryGetValue(disc, out icon)) panel.Children.Add(Symbol(icon.Key, icon.Value, 16));
            panel.Children.Add(new TextBlock { Text = disc, FontSize = 14.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            var row = new Row { Items = ticks, All = all };
            item.Header = MakeHeader(item, row, panel, all.Count + (all.Count == 1 ? " family" : " families"), State(row), true,
                disc + ": ticks its families, not the ones in its System Families folder");
            return item;
        }

        private TreeViewItem MakeReview(List<SourceFamily> review)
        {
            var item = new TreeViewItem { Margin = new Thickness(0, 4, 0, 2) };
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(Symbol("M 8,1 L 15.5,14.5 L 0.5,14.5 Z M 7.2,6 L 8.8,6 L 8.5,10.5 L 7.5,10.5 Z M 7.3,11.5 L 8.7,11.5 L 8.7,13 L 7.3,13 Z", "bRed", 16));
            var text = new TextBlock { Text = ReviewLabel, FontSize = 14.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(TextBlock.ForegroundProperty, "bRed");
            panel.Children.Add(text);
            var row = new Row { Items = review, All = review };
            item.Header = MakeHeader(item, row, panel, review.Count + (review.Count == 1 ? " family" : " families") + " - not ticked by All", State(row), true,
                "Families whose name does not start with the company family prefix (the gear, General Settings). Not harvested unless you tick them.",
                "bRed");
            return item;
        }

        private TreeViewItem MakeSystemFolder(List<SourceFamily> system)
        {
            var item = new TreeViewItem { Margin = new Thickness(0, 2, 0, 0) };
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(Symbol(FolderIcon, "bMuted", 14));
            panel.Children.Add(new TextBlock { Text = FhvGroups.SystemFolder, FontStyle = FontStyles.Italic, VerticalAlignment = VerticalAlignment.Center });
            var row = new Row { Items = system, All = system };
            item.Header = MakeHeader(item, row, panel, system.Count + " - not ticked by All", State(row), true,
                "Families that belong to Revit's system families (fittings and the like). Not harvested unless you tick them here.");
            return item;
        }

        private TreeViewItem MakeFamily(SourceFamily f)
        {
            var item = new TreeViewItem();
            int types = f.Types == null ? 0 : f.Types.Count;
            string extra = types + (types == 1 ? " type" : " types");
            string tip = f.RelativePath;
            var name = new TextBlock { Text = f.Name, TextTrimming = TextTrimming.CharacterEllipsis };
            var row = new Row { Family = f };
            if (f.Excluded)
            {
                extra = "excluded - never harvested";
                tip = "Its name starts with the never-harvest prefix (Setup). Listed, but it cannot be ticked.";
                name.Opacity = 0.55;
            }
            else if (f.OffPrefix)
            {
                tip = "Its name does not start with the company family prefix. Review it; it is only exported if you tick it.\n" + f.RelativePath;
                name.SetResourceReference(TextBlock.ForegroundProperty, "bRed");
            }
            item.Header = MakeHeader(item, row, name, extra, f.Checked, false, tip, f.OffPrefix ? "bRed" : "bMuted");
            if (f.Excluded) row.Check.IsEnabled = false;
            return item;
        }

        private static Path Symbol(string data, string brushKey, double size)
        {
            var path = new Path
            {
                Data = Geometry.Parse(data),
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            path.SetResourceReference(Shape.FillProperty, brushKey);
            return path;
        }

        private FrameworkElement MakeHeader(TreeViewItem item, Row row, FrameworkElement content, string extra, bool? state, bool bold, string tip,
            string extraBrush = "bMuted")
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
                ToolTip = tip,
            };
            if (bold) check.FontWeight = FontWeights.SemiBold;
            check.Checked += OnToggled;
            check.Unchecked += OnToggled;
            check.Indeterminate += OnToggled;
            Grid.SetColumn(check, 0);
            grid.Children.Add(check);

            var count = new TextBlock { Text = extra ?? "", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            count.SetResourceReference(TextBlock.ForegroundProperty, extraBrush);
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
            Row row;
            if (!rows.TryGetValue(item, out row) || !row.Lazy) return;
            row.Lazy = false;
            bool was = updating;
            updating = true;
            try
            {
                item.Items.Clear();
                foreach (SourceFamily f in row.Items) item.Items.Add(MakeFamily(f));
            }
            finally
            {
                updating = was;
            }
        }

        // ---- ticking -----------------------------------------------------------------------------------

        /// <summary>
        /// A heading's box: empty with nothing ticked under it, a full tick when everything it ticks is ticked, otherwise the
        /// grey tick, so a closed group still shows there is something ticked inside (a system family too).
        /// </summary>
        private static bool? State(Row row)
        {
            if (!row.All.Any(f => f.Checked)) return false;
            List<SourceFamily> tickable = row.Items.Where(f => !f.Excluded).ToList();
            return tickable.Count > 0 && tickable.TrueForAll(f => f.Checked) ? (bool?)true : null;
        }

        private void OnToggled(object sender, RoutedEventArgs args)
        {
            if (updating) return;
            var check = sender as CheckBox;
            var item = check == null ? null : check.Tag as TreeViewItem;
            Row row;
            if (item == null || !rows.TryGetValue(item, out row)) return;

            // The new state comes from the model, not the checkbox: all ticked -> none, anything else -> all.
            // An excluded family (never-harvest prefix) is never ticked, by its own box or a heading's.
            if (row.Family != null) row.Family.Checked = !row.Family.Excluded && !row.Family.Checked;
            else
            {
                List<SourceFamily> tickable = row.Items.Where(f => !f.Excluded).ToList();
                bool value = !(tickable.Count > 0 && tickable.TrueForAll(f => f.Checked));
                foreach (SourceFamily f in tickable) f.Checked = value;
            }
            RefreshStates();
            if (onChange != null) onChange();
        }

        /// <summary>Push the model's ticks back onto whichever checkboxes exist (a family under two disciplines has two).</summary>
        public void RefreshStates()
        {
            updating = true;
            try
            {
                foreach (Row r in rows.Values)
                    r.Check.IsChecked = r.Family != null ? r.Family.Checked : State(r);
            }
            finally
            {
                updating = false;
            }
        }

        /// <summary>All ticks what the search is showing except system families; None unticks everything it is showing.</summary>
        public void SetVisible(bool value)
        {
            foreach (SourceFamily f in Shown())
            {
                if (value && (f.IsSystem || f.Excluded || f.OffPrefix)) continue;
                f.Checked = value;
            }
            RefreshStates();
            if (onChange != null) onChange();
        }

        /// <summary>Expand opens every heading and category; collapse closes them all, back to the discipline headings.</summary>
        public void ExpandAll(bool expand)
        {
            foreach (TreeViewItem item in Walk(tree.Items).ToList())
            {
                Row row;
                if (!rows.TryGetValue(item, out row) || row.Family != null) continue;
                if (expand) Realise(item);
                item.IsExpanded = expand;
            }
            RefreshStates();
        }

        private static IEnumerable<TreeViewItem> Walk(ItemCollection items)
        {
            foreach (object o in items)
            {
                var item = o as TreeViewItem;
                if (item == null) continue;
                yield return item;
                foreach (TreeViewItem child in Walk(item.Items)) yield return child;
            }
        }
    }
}
