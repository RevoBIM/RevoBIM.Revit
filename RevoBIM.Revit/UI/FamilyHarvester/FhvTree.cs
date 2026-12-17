using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RevoBIM.Tools.FamilyHarvester;
using RevoBIM.Tools.TransferSingle;
using RevoBIM.UI.FamilyCatalogue;

using CheckBox = System.Windows.Controls.CheckBox;
using Grid = System.Windows.Controls.Grid;
using TreeView = System.Windows.Controls.TreeView;

namespace RevoBIM.UI.FamilyHarvester
{
    /// <summary>
    /// The tick tree on Family Harvester's first page, laid out like Transfer Single's families tab: discipline headings with
    /// their symbols, family categories under them (each with the Family Catalogue's symbol for it, FcIcons), the families under those. Each discipline also has a "System Families"
    /// folder (FhvGroups) whose families are not ticked by All or by the discipline's own box: only by the folder, a category
    /// in it, or the family itself. Families are realised when a category is first opened. Colours are resource references.
    /// </summary>
    internal sealed class FhvTree
    {
        private const string Dummy = "__dummy__";

        private sealed class Row
        {
            public SourceFamily Family;       // a family row
            public List<SourceFamily> Items;  // what a heading ticks (a discipline: its non-system families)
            public List<SourceFamily> All;    // everything under the heading: one tick anywhere in it shows as a grey tick
            public bool Lazy;                 // a category whose family rows are made when it is opened
            public CheckBox Check;
            public CheckBox Image;            // the 2D box: a 2D image of each type of the family (a heading: of all its families)
        }

        private readonly TreeView tree;
        private readonly TextBlock emptyLabel;
        private readonly Action onChange;
        private readonly Action onImages;
        private SourceFamily lastTick, lastImage;   // where a Shift + click range starts
        private readonly Dictionary<TreeViewItem, Row> rows = new Dictionary<TreeViewItem, Row>();
        private List<SourceFamily> families = new List<SourceFamily>();
        private string term = "";
        private bool updating;

        public FhvTree(TreeView tree, TextBlock emptyLabel, Action onChange, Action onImages = null)
        {
            this.onImages = onImages;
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
                // the category's symbol, the one the Family Catalogue draws for it
                var panel = new StackPanel { Orientation = Orientation.Horizontal };
                panel.Children.Add(Symbol(FcIcons.Category(group.Key), "bMuted", 13));
                panel.Children.Add(new TextBlock { Text = group.Key, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                item.Header = MakeHeader(item, row, panel, items.Count.ToString(), State(row), true, group.Key);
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
            KeyValuePair<string, string> icon = FcIcons.Discipline(disc); // the same symbol and colour as the Family Catalogue
            panel.Children.Add(Symbol(icon.Key, icon.Value, 16));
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
            panel.Children.Add(Symbol(FcIcons.Folder, "bMuted", 14));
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
            if (f.Excluded) row.Check.IsEnabled = row.Image.IsEnabled = false;
            return item;
        }

        private static Path Symbol(string data, string brushKey, double size)
        {
            var path = new Path
            {
                Data = FcIcons.Shape(data),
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
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // the 2D box: off to start with, remembered once ticked
            var image = new CheckBox
            {
                Content = "2D", FontSize = 11, IsThreeState = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
                IsChecked = ImageState(row), Tag = item,
                ToolTip = row.Family != null
                    ? "Export a 2D image of each type of this family and set it as the type's Type Image.\nShift + click ticks every family from the last one clicked to this one."
                    : "Tick or untick the 2D image for every family under this heading",
            };
            image.SetResourceReference(Control.ForegroundProperty, "bMuted");
            image.Click += OnImageClick;
            Grid.SetColumn(image, 1);
            grid.Children.Add(image);
            row.Image = image;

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
            Grid.SetColumn(count, 2);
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
            if (row.Family != null)
            {
                bool value = !row.Family.Excluded && !row.Family.Checked;
                foreach (SourceFamily f in Range(item, lastTick, row.Family)) if (!f.Excluded) f.Checked = value;
                row.Family.Checked = value;
                lastTick = row.Family;
            }
            else
            {
                List<SourceFamily> tickable = row.Items.Where(f => !f.Excluded).ToList();
                bool value = !(tickable.Count > 0 && tickable.TrueForAll(f => f.Checked));
                foreach (SourceFamily f in tickable) f.Checked = value;
            }
            RefreshStates();
            if (onChange != null) onChange();
        }

        // ---- the 2D boxes ------------------------------------------------------------------------------

        private static bool? ImageState(Row row)
        {
            if (row.Family != null) return row.Family.TypeImages;
            List<SourceFamily> all = row.All.Where(f => !f.Excluded).ToList();
            if (!all.Any(f => f.TypeImages)) return false;
            return all.TrueForAll(f => f.TypeImages) ? (bool?)true : null;
        }

        /// <summary>
        /// With Shift held: the families of the same category from the one clicked before to this one, so a run of them
        /// is ticked in one go. Otherwise nothing.
        /// </summary>
        private IEnumerable<SourceFamily> Range(TreeViewItem item, SourceFamily from, SourceFamily to)
        {
            if (from == null || ReferenceEquals(from, to) || (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) == 0) return Array.Empty<SourceFamily>();
            var parent = ItemsControl.ItemsControlFromItemContainer(item) as TreeViewItem;
            Row above;
            if (parent == null || !rows.TryGetValue(parent, out above) || above.Items == null) return Array.Empty<SourceFamily>();
            int a = above.Items.IndexOf(from), b = above.Items.IndexOf(to);
            if (a < 0 || b < 0) return Array.Empty<SourceFamily>();
            return above.Items.GetRange(Math.Min(a, b), Math.Abs(a - b) + 1);
        }

        private void OnImageClick(object sender, RoutedEventArgs args)
        {
            var box = sender as CheckBox;
            var item = box == null ? null : box.Tag as TreeViewItem;
            Row row;
            if (item == null || !rows.TryGetValue(item, out row)) return;
            if (row.Family != null)
            {
                bool value = !row.Family.Excluded && !row.Family.TypeImages;
                foreach (SourceFamily f in Range(item, lastImage, row.Family)) if (!f.Excluded) f.TypeImages = value;
                row.Family.TypeImages = value;
                lastImage = row.Family;
            }
            else
            {
                List<SourceFamily> all = row.All.Where(f => !f.Excluded).ToList();
                bool value = !(all.Count > 0 && all.TrueForAll(f => f.TypeImages));
                foreach (SourceFamily f in all) f.TypeImages = value;
            }
            RefreshStates();
            if (onImages != null) onImages();
        }

        /// <summary>How many families have the 2D box ticked.</summary>
        public int ImagesTicked { get { return families.Count(f => f.TypeImages); } }

        /// <summary>Push the model's ticks back onto whichever checkboxes exist (a family under two disciplines has two).</summary>
        public void RefreshStates()
        {
            updating = true;
            try
            {
                foreach (Row r in rows.Values)
                {
                    r.Check.IsChecked = r.Family != null ? r.Family.Checked : State(r);
                    if (r.Image != null) r.Image.IsChecked = ImageState(r);
                }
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
