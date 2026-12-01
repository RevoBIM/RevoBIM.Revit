using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using RevoBIM.Tools.TagAll;

using Border = System.Windows.Controls.Border;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Grid = System.Windows.Controls.Grid;
using TextBox = System.Windows.Controls.TextBox;
using Control = System.Windows.Controls.Control;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.TagAll
{
    /// <summary>Small builders shared by the tree and the tables (top of tagall_window.py).</summary>
    internal static class TaBuild
    {
        public static GridLength Star(double v) { return new GridLength(v, GridUnitType.Star); }
        public static GridLength Px(double v) { return new GridLength(v, GridUnitType.Pixel); }

        public static TextBlock Text(string text, string key = "TextBrush", double size = 0, bool bold = false)
        {
            var block = new TextBlock { Text = text ?? "", VerticalAlignment = VerticalAlignment.Center };
            block.SetResourceReference(TextBlock.ForegroundProperty, key);
            if (size > 0) block.FontSize = size;
            if (bold) block.FontWeight = FontWeights.SemiBold;
            return block;
        }

        public static void Place(Grid grid, UIElement element, int column)
        {
            Grid.SetColumn(element, column);
            grid.Children.Add(element);
        }

        public static Grid Columns(params string[] widths)
        {
            var grid = new Grid();
            foreach (string w in widths)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w == "auto" ? GridLength.Auto : Star(1) });
            return grid;
        }

        public static Grid Rows(params string[] heights)
        {
            var grid = new Grid();
            foreach (string h in heights)
                grid.RowDefinitions.Add(new RowDefinition { Height = h == "auto" ? GridLength.Auto : Star(1) });
            return grid;
        }

        public static Button Toggle(string content, string tip = null)
        {
            var b = new Button { Content = content };
            b.SetResourceReference(FrameworkElement.StyleProperty, "TreeToggle");
            if (tip != null) b.ToolTip = tip;
            return b;
        }

        public static Button Small(string icon, string text, string tip)
        {
            Button b = TaUi.IconButton(icon, text, tooltip: tip);
            b.Padding = new Thickness(7, 1, 7, 1);
            b.MinHeight = 22;
            b.FontSize = 11;
            b.Margin = new Thickness(0, 0, 4, 4);
            return b;
        }

        public static Border RowBorder()
        {
            return new Border { Padding = new Thickness(2), CornerRadius = new CornerRadius(3), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        }

        public static void Paint(Border border, bool selected)
        {
            if (selected) border.SetResourceReference(Border.BackgroundProperty, "SelectBrush");
            else border.Background = Brushes.Transparent;
        }

        public static DispatcherTimer Debounce(Action tick)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            timer.Tick += (s, a) =>
            {
                timer.Stop();
                tick();
            };
            return timer;
        }
    }

    // ====================== the tree ======================

    /// <summary>
    /// category, family, type: nested rows built in code. Ticks live in dictionaries so a rebuild keeps them. Each category row
    /// carries a Default tag dropdown, each family row its own.
    /// </summary>
    internal sealed class TaTree
    {
        private const double DefaultTagWidth = 168;
        private readonly TaWindow owner;
        private readonly StackPanel host;
        private readonly TextBox search;
        private readonly TextBlock countBlock;
        private readonly DispatcherTimer timer;
        public List<TaTypeNode> Nodes = new List<TaTypeNode>();
        private Dictionary<string, Dictionary<string, List<TaTypeNode>>> data = new Dictionary<string, Dictionary<string, List<TaTypeNode>>>();
        private HashSet<string> collapsedCategories = new HashSet<string>();
        private HashSet<string> collapsedFamilies = new HashSet<string>();
        private Dictionary<string, bool> catTicks = new Dictionary<string, bool>();
        private Dictionary<string, bool> famTicks = new Dictionary<string, bool>();
        private Dictionary<string, bool> typeTicks = new Dictionary<string, bool>();

        public TaTree(TaWindow owner, StackPanel host, TextBox search, TextBlock countBlock, Border header)
        {
            this.owner = owner;
            this.host = host;
            this.search = search;
            this.countBlock = countBlock;
            timer = TaBuild.Debounce(() => TaUi.Safe(owner, "tree search", Rebuild));
            search.TextChanged += (s, a) =>
            {
                timer.Stop();
                timer.Start();
            };
            if (header != null) header.Child = Header();
        }

        private static string FamKey(string category, string family) { return category + "\u0001" + family; }

        private Grid Header()
        {
            var grid = new Grid();
            foreach (double w in new[] { 42, 0, DefaultTagWidth, 46 })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? TaBuild.Star(1) : TaBuild.Px(w) });
            foreach (var item in new[] { Tuple.Create(1, "Category / family / type"), Tuple.Create(2, "Default tag"), Tuple.Create(3, "#") })
            {
                TextBlock block = TaBuild.Text(item.Item2, "MutedBrush", 11.5, true);
                block.Margin = new Thickness(item.Item1 == 2 ? 4 : 0, 0, 6, 0);
                if (item.Item1 == 3) block.HorizontalAlignment = HorizontalAlignment.Right;
                TaBuild.Place(grid, block, item.Item1);
            }
            return grid;
        }

        public void Load(List<TaTypeNode> nodes)
        {
            Nodes = nodes;
            var d = new Dictionary<string, Dictionary<string, List<TaTypeNode>>>();
            foreach (TaTypeNode n in nodes)
            {
                Dictionary<string, List<TaTypeNode>> fams;
                if (!d.TryGetValue(n.Category, out fams)) d[n.Category] = fams = new Dictionary<string, List<TaTypeNode>>();
                List<TaTypeNode> list;
                if (!fams.TryGetValue(n.Family, out list)) fams[n.Family] = list = new List<TaTypeNode>();
                list.Add(n);
            }
            foreach (var fams in d.Values)
                foreach (string f in fams.Keys.ToList())
                    fams[f] = fams[f].OrderBy(n => n.Source.IsLink ? 1 : 0).ThenBy(n => n.TypeName, TaCore.Natural).ToList();
            data = d;
            Rebuild();
        }

        public void ExpandAll(bool on)
        {
            if (on)
            {
                collapsedCategories = new HashSet<string>();
                collapsedFamilies = new HashSet<string>();
            }
            else
            {
                collapsedCategories = new HashSet<string>(data.Keys);
                collapsedFamilies = new HashSet<string>(data.SelectMany(c => c.Value.Keys.Select(f => FamKey(c.Key, f))));
            }
            Rebuild();
        }

        public void ClearTicks()
        {
            catTicks.Clear();
            famTicks.Clear();
            typeTicks.Clear();
            Rebuild();
        }

        private List<KeyValuePair<string, List<TaTypeNode>>> VisibleFamilies(string category, string query)
        {
            var output = new List<KeyValuePair<string, List<TaTypeNode>>>();
            foreach (string family in data[category].Keys.OrderBy(f => f, TaCore.Natural))
            {
                List<TaTypeNode> all = data[category][family];
                if (string.IsNullOrEmpty(query) || TaCore.MatchesKeywords(category, query) || TaCore.MatchesKeywords(family, query))
                {
                    output.Add(new KeyValuePair<string, List<TaTypeNode>>(family, all));
                    continue;
                }
                var nodes = all.Where(n => TaCore.MatchesKeywords(n.Display, query)).ToList();
                if (nodes.Count > 0) output.Add(new KeyValuePair<string, List<TaTypeNode>>(family, nodes));
            }
            return output;
        }

        private static bool Get(Dictionary<string, bool> d, string key)
        {
            bool v;
            return d.TryGetValue(key, out v) && v;
        }

        public void Rebuild()
        {
            string query = search.Text ?? "";
            host.Children.Clear();
            foreach (string category in data.Keys.OrderBy(c => c, TaCore.Natural))
            {
                var families = VisibleFamilies(category, query);
                if (families.Count == 0) continue;
                bool open = TaCore.FamilyOpen(category, collapsedCategories, query);
                int count = families.Sum(f => f.Value.Sum(n => n.Count));
                var panel = new StackPanel();
                string cat = category;
                panel.Children.Add(Row(0, open, Get(catTicks, category), category, count, () => ToggleFold(cat, null), on => CatTick(cat, on),
                                       families.Any(f => f.Value.Any(n => n.Source.IsLink)), true, DefaultCombo(category, null)));
                if (open)
                {
                    foreach (var fam in families)
                    {
                        string family = fam.Key;
                        string famKey = FamKey(category, family);
                        bool famOpen = TaCore.FamilyOpen(famKey, collapsedFamilies, query);
                        panel.Children.Add(Row(1, famOpen, Get(famTicks, famKey), family, fam.Value.Sum(n => n.Count), () => ToggleFold(cat, family),
                                               on => FamTick(cat, family, on), fam.Value.Any(n => n.Source.IsLink), false, DefaultCombo(category, family)));
                        if (!famOpen) continue;
                        foreach (TaTypeNode node in fam.Value)
                        {
                            string label = node.Source.IsLink ? node.TypeName + "   [" + node.Source.Name + "]" : node.TypeName;
                            string key = node.Key;
                            panel.Children.Add(Row(2, null, Get(typeTicks, key), label, node.Count, null, on => typeTicks[key] = on, node.Source.IsLink, false, null));
                        }
                    }
                }
                host.Children.Add(panel);
            }
            int links = Nodes.Count(n => n.Source.IsLink);
            countBlock.Text = data.Count + " categories, " + Nodes.Count + " types" + (links > 0 ? " (" + links + " from links)" : "");
            if (data.Count == 0) host.Children.Add(TaBuild.Text("Nothing taggable in the views ticked. Tick more views, or a linked model.", "MutedBrush"));
        }

        /// <summary>One line: indent, twisty, tick, label, default tag, count. The label alone is star-sized.</summary>
        private Grid Row(int depth, bool? expanded, bool ticked, string label, int count, Action toggle, Action<bool> tick, bool anyLink, bool bold, UIElement extra)
        {
            var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            foreach (double w in new double[] { 18 + depth * 16, 24, 0, -1, 46 })
            {
                var c = new ColumnDefinition();
                if (w == 0) c.Width = TaBuild.Star(1);
                else if (w < 0) c.Width = GridLength.Auto;
                else
                {
                    c.Width = TaBuild.Px(w);
                    c.MinWidth = w;
                }
                grid.ColumnDefinitions.Add(c);
            }
            if (toggle != null)
            {
                Button t = TaBuild.Toggle(expanded == true ? "▾" : "▸");
                t.HorizontalAlignment = HorizontalAlignment.Right;
                t.Click += (s, a) => TaUi.Safe(owner, "tree toggle", toggle);
                TaBuild.Place(grid, t, 0);
            }
            var box = new CheckBox { IsChecked = ticked, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            box.Checked += (s, a) => TaUi.Safe(owner, "tick", () => tick(true));
            box.Unchecked += (s, a) => TaUi.Safe(owner, "tick", () => tick(false));
            TaBuild.Place(grid, box, 1);
            TextBlock block = TaBuild.Text(label, anyLink ? "LinkBrush" : "TextBrush", 0, bold);
            block.TextTrimming = TextTrimming.CharacterEllipsis;
            block.ToolTip = label;
            TaBuild.Place(grid, block, 2);
            if (extra != null) TaBuild.Place(grid, extra, 3);
            TextBlock countText = TaBuild.Text(count.ToString(), "MutedBrush", 11);
            countText.HorizontalAlignment = HorizontalAlignment.Right;
            countText.Margin = new Thickness(0, 0, 6, 0);
            TaBuild.Place(grid, countText, 4);
            return grid;
        }

        /// <summary>A Default tag dropdown: the category's on a category row, a family's own on a family row.</summary>
        private ComboBox DefaultCombo(string category, string family)
        {
            List<string> offered = TaModel.TagsForCategory(owner.TagSymbols, category).Select(c => c.Display).ToList();
            var combo = new ComboBox
            {
                Width = DefaultTagWidth - 8, Margin = new Thickness(4, 0, 4, 0), MinHeight = family == null ? 24 : 22, Padding = new Thickness(6, 1, 6, 1),
                FontSize = family == null ? 11.5 : 11, VerticalAlignment = VerticalAlignment.Center,
            };
            if (offered.Count == 0)
            {
                combo.Items.Add("(no tag loaded)");
                combo.SelectedIndex = 0;
                combo.IsEnabled = false;
                combo.ToolTip = "No tag family is loaded for " + category;
                return combo;
            }
            combo.Items.Add(TaCore.NoneTag);
            foreach (string name in offered) combo.Items.Add(name);
            Dictionary<string, string> settings = owner.Settings;
            if (family == null)
            {
                string chosen = TaCore.DefaultTagFor(TaCore.RememberedTag(settings, category), offered);
                combo.ToolTip = DefaultTip(category, chosen);
                combo.SelectedItem = chosen;
                combo.SelectionChanged += (s, a) => TaUi.Safe(owner, "default tag", () => CategoryDefaultPicked(combo, category));
            }
            else
            {
                string chosen = TaCore.DefaultTagFor(TaCore.RememberedFamilyTag(settings, category, family), offered);
                bool follows = TaCore.FamilyFollowsCategory(settings, category, family);
                combo.SetResourceReference(Control.ForegroundProperty, follows ? "MutedBrush" : "TextBrush");
                combo.ToolTip = FamilyTip(category, family, chosen, follows);
                combo.SelectedItem = chosen;
                combo.SelectionChanged += (s, a) => TaUi.Safe(owner, "family default tag", () => FamilyDefaultPicked(combo, category, family));
            }
            return combo;
        }

        private static string DefaultTip(string category, string chosen)
        {
            if (chosen == TaCore.NoneTag) return category + " rows start on <None> in the table. Pick a tag to make it the default for every family.";
            return category + " rows start on " + chosen + " in the table. Each family can be given its own below.";
        }

        private static string FamilyTip(string category, string family, string chosen, bool follows)
        {
            if (follows) return family + " follows " + category + ": its rows start on " + chosen + ". Pick a tag to give it its own.";
            return family + "'s own default: its rows start on " + chosen + ". Setting " + category + "'s default puts it back.";
        }

        private void CategoryDefaultPicked(ComboBox combo, string category)
        {
            string chosen = combo.SelectedItem as string;
            if (string.IsNullOrEmpty(chosen)) chosen = TaCore.NoneTag;
            TaCore.RememberTag(owner.Settings, category, chosen);
            owner.Save();
            combo.ToolTip = DefaultTip(category, chosen);
            if (chosen == TaCore.NoneTag) owner.SetStatus(category + " has no default tag - its families start on <None>");
            else owner.SetStatus("Every " + category + " family now starts on " + chosen + " - change any family below; remembered for next time");
            // the family dropdowns follow; redrawn once this pick has finished
            TaUi.Later(owner.Window, () => TaUi.Safe(owner, "default tag", Rebuild));
        }

        private void FamilyDefaultPicked(ComboBox combo, string category, string family)
        {
            string chosen = combo.SelectedItem as string;
            if (string.IsNullOrEmpty(chosen)) chosen = TaCore.NoneTag;
            Dictionary<string, string> settings = owner.Settings;
            TaCore.RememberFamilyTag(settings, category, family, chosen);
            owner.Save();
            bool follows = TaCore.FamilyFollowsCategory(settings, category, family);
            combo.SetResourceReference(Control.ForegroundProperty, follows ? "MutedBrush" : "TextBrush");
            combo.ToolTip = FamilyTip(category, family, chosen, follows);
            if (follows) owner.SetStatus(family + " follows " + category + " again - its rows start on " + chosen);
            else owner.SetStatus(family + " rows now start on " + chosen + " - remembered for next time");
        }

        private void ToggleFold(string category, string family)
        {
            if (family == null)
            {
                if (!collapsedCategories.Remove(category)) collapsedCategories.Add(category);
            }
            else
            {
                string key = FamKey(category, family);
                if (!collapsedFamilies.Remove(key)) collapsedFamilies.Add(key);
            }
            Rebuild();
        }

        private void CatTick(string category, bool on)
        {
            catTicks[category] = on;
            Dictionary<string, List<TaTypeNode>> fams;
            if (data.TryGetValue(category, out fams))
                foreach (var fam in fams)
                {
                    famTicks[FamKey(category, fam.Key)] = on;
                    foreach (TaTypeNode n in fam.Value) typeTicks[n.Key] = on;
                }
            Rebuild();
        }

        private void FamTick(string category, string family, bool on)
        {
            famTicks[FamKey(category, family)] = on;
            Dictionary<string, List<TaTypeNode>> fams;
            List<TaTypeNode> nodes;
            if (data.TryGetValue(category, out fams) && fams.TryGetValue(family, out nodes))
                foreach (TaTypeNode n in nodes) typeTicks[n.Key] = on;
            if (!on) catTicks[category] = false;
            Rebuild();
        }

        public List<TaTypeNode> TickedNodes()
        {
            return Nodes.Where(n => Get(typeTicks, n.Key) || Get(famTicks, FamKey(n.Category, n.Family)) || Get(catTicks, n.Category)).ToList();
        }
    }

    // ====================== the table ======================

    internal sealed class TaTagRow
    {
        public TaTypeNode Node;
        public List<TaTagChoice> Choices;
        public ComboBox Combo;
        public Border Border;

        public string Key { get { return Node.Key; } }
        public List<string> Names { get { return Choices.Select(c => c.Display).ToList(); } }

        public string TagDisplay
        {
            get
            {
                string value = Combo.SelectedItem as string ?? "";
                return value == TaCore.NoneTag ? "" : value;
            }
        }

        public ElementId TagTypeId
        {
            get
            {
                string display = TagDisplay;
                TaTagChoice c = Choices.FirstOrDefault(x => x.Display == display);
                return c == null ? null : c.TypeId;
            }
        }
    }

    /// <summary>
    /// The families to tag, one row per type. Rows highlight like every list in the tool; a tag picked on a highlighted row, or from
    /// the dropdown above, goes on every highlighted row that can take it.
    /// </summary>
    internal sealed class TaTagTable
    {
        private static readonly Tuple<string, double, double>[] Columns =
        {
            Tuple.Create("Category", 1.0, 70.0), Tuple.Create("Family", 1.3, 80.0), Tuple.Create("Type", 1.2, 80.0), Tuple.Create("#", 0.0, 44.0),
            Tuple.Create("Model", 0.8, 60.0), Tuple.Create("Tag family : type", 2.0, 140.0), Tuple.Create("", 0.0, 26.0),
        };

        private readonly TaWindow owner;
        private readonly StackPanel host;
        private readonly TextBlock countBlock;
        private readonly ComboBox highlightCombo;
        private readonly Dictionary<string, List<KeyValuePair<string, ElementId>>> symbols;
        public readonly List<TaTagRow> Rows = new List<TaTagRow>();
        private readonly HashSet<string> selected = new HashSet<string>();
        private string anchor;
        private bool applying;

        public TaTagTable(TaWindow owner, StackPanel host, Border header, TextBlock countBlock, Dictionary<string, List<KeyValuePair<string, ElementId>>> symbols, ComboBox highlightCombo)
        {
            this.owner = owner;
            this.host = host;
            this.countBlock = countBlock;
            this.symbols = symbols;
            this.highlightCombo = highlightCombo;
            host.Children.Clear();
            header.Child = Header();
            highlightCombo.SelectionChanged += (s, a) => TaUi.Safe(owner, "tag for highlighted", HighlightPick);
            FillHighlightCombo();
            Count();
        }

        private static Grid RowGrid()
        {
            var grid = new Grid();
            foreach (var c in Columns)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = c.Item2 > 0 ? TaBuild.Star(c.Item2) : TaBuild.Px(c.Item3), MinWidth = c.Item3 });
            return grid;
        }

        private Grid Header()
        {
            Grid grid = RowGrid();
            for (int i = 0; i < Columns.Length; i++)
            {
                TextBlock block = TaBuild.Text(Columns[i].Item1, "MutedBrush", 11.5, true);
                block.Margin = new Thickness(4, 0, 4, 0);
                TaBuild.Place(grid, block, i);
            }
            return grid;
        }

        private List<KeyValuePair<string, List<string>>> ChoicesMap()
        {
            return Rows.Select(r => new KeyValuePair<string, List<string>>(r.Key, r.Names)).ToList();
        }

        private List<string> Order() { return Rows.Select(r => r.Key).ToList(); }

        public int Add(IEnumerable<TaTypeNode> nodes)
        {
            int added = 0;
            foreach (TaTypeNode node in nodes)
            {
                if (Rows.Any(r => r.Key == node.Key)) continue;
                AddRow(node);
                added++;
            }
            Count();
            return added;
        }

        private TextBlock Cell(string text, string key = "TextBrush")
        {
            TextBlock block = TaBuild.Text(text, key);
            block.Margin = new Thickness(4, 0, 4, 0);
            block.TextTrimming = TextTrimming.CharacterEllipsis;
            block.ToolTip = text;
            return block;
        }

        private void AddRow(TaTypeNode node)
        {
            List<TaTagChoice> choices = TaModel.TagsForCategory(symbols, node.Category);
            Grid grid = RowGrid();
            TaBuild.Place(grid, Cell(node.Category), 0);
            TaBuild.Place(grid, Cell(node.Family), 1);
            TaBuild.Place(grid, Cell(node.TypeName), 2);
            TextBlock count = Cell(node.Count.ToString(), "MutedBrush");
            count.HorizontalAlignment = HorizontalAlignment.Right;
            TaBuild.Place(grid, count, 3);
            TaBuild.Place(grid, Cell(node.Source.Name, node.Source.IsLink ? "LinkBrush" : "MutedBrush"), 4);
            var combo = new ComboBox { Margin = new Thickness(2, 1, 2, 1), MinHeight = 26, Padding = new Thickness(6, 1, 6, 1) };
            combo.Items.Add(TaCore.NoneTag);
            foreach (TaTagChoice c in choices) combo.Items.Add(c.Display);
            // the default is set before the pick handler is attached, so it is not read as a pick by hand
            combo.SelectedItem = TaCore.DefaultTagFor(TaCore.RememberedFamilyTag(owner.Settings, node.Category, node.Family), choices.Select(c => c.Display));
            if (choices.Count == 0) combo.ToolTip = "No tag family is loaded for " + node.Category;
            TaBuild.Place(grid, combo, 5);
            Button remove = TaBuild.Toggle("✕", "Remove this row");
            TaBuild.Place(grid, remove, 6);
            var border = new Border
            {
                Padding = new Thickness(4, 1, 4, 1), CornerRadius = new CornerRadius(3), Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = grid,
            };
            var row = new TaTagRow { Node = node, Choices = choices, Combo = combo, Border = border };
            border.MouseLeftButtonDown += (s, a) => TaUi.Safe(owner, "highlight row", () => Click(row));
            combo.SelectionChanged += (s, a) => TaUi.Safe(owner, "tag pick", () => Pick(row));
            remove.Click += (s, a) => TaUi.Safe(owner, "remove row", () => Remove(new[] { row.Key }));
            Rows.Add(row);
            host.Children.Add(border);
        }

        private void Click(TaTagRow row)
        {
            bool set;
            anchor = TaCore.PickRows(selected, anchor, anchor != null, row.Key, Order(), TaUi.ControlHeld(), TaUi.ShiftHeld(), out set);
            Paint();
        }

        private void Paint()
        {
            foreach (TaTagRow row in Rows) TaBuild.Paint(row.Border, selected.Contains(row.Key));
            FillHighlightCombo();
            Count();
        }

        private void FillHighlightCombo()
        {
            List<string> keys = Rows.Where(r => selected.Contains(r.Key)).Select(r => r.Key).ToList();
            applying = true;
            try
            {
                highlightCombo.Items.Clear();
                if (keys.Count == 0)
                {
                    highlightCombo.Items.Add("Highlight rows to set their tag together");
                    highlightCombo.SelectedIndex = 0;
                    highlightCombo.IsEnabled = false;
                    return;
                }
                highlightCombo.Items.Add("Choose a tag for the " + keys.Count + " highlighted row" + TaCore.Plural(keys.Count));
                highlightCombo.Items.Add(TaCore.NoneTag);
                foreach (string tag in TaCore.AnyTagChoices(ChoicesMap(), keys)) highlightCombo.Items.Add(tag);
                highlightCombo.SelectedIndex = 0;
                highlightCombo.IsEnabled = true;
            }
            finally
            {
                applying = false;
            }
        }

        private void SetTags(List<string> applied, string tag)
        {
            applying = true;
            try
            {
                foreach (TaTagRow row in Rows)
                    if (applied.Contains(row.Key)) row.Combo.SelectedItem = tag;
            }
            finally
            {
                applying = false;
            }
        }

        private void Report(List<string> applied, List<string> refused, string tag)
        {
            if (refused.Count == 0)
            {
                if (applied.Count > 1) owner.SetStatus(tag + " set on " + applied.Count + " rows");
                return;
            }
            var names = Rows.Where(r => refused.Contains(r.Key)).Select(r => r.Node.Category).Distinct().OrderBy(n => n, StringComparer.Ordinal);
            owner.SetStatus(tag + " set on " + applied.Count + " row" + TaCore.Plural(applied.Count) + "; " + refused.Count + " " +
                            (refused.Count == 1 ? "row" : "rows") + " cannot take it (" + string.Join(", ", names) + ")", true);
        }

        private void Pick(TaTagRow row)
        {
            if (applying) return;
            string tag = row.Combo.SelectedItem as string;
            if (string.IsNullOrEmpty(tag)) tag = TaCore.NoneTag;
            List<string> applied, refused;
            TaCore.ApplyTagToRows(ChoicesMap(), selected, row.Key, true, tag, out applied, out refused);
            SetTags(applied, tag);
            Report(applied, refused, tag);
            owner.UpdateButton();
        }

        private void HighlightPick()
        {
            if (applying || highlightCombo.SelectedIndex < 1) return;
            string tag = highlightCombo.SelectedItem as string ?? "";
            List<string> applied, refused;
            TaCore.ApplyTagToRows(ChoicesMap(), selected, null, false, tag, out applied, out refused);
            SetTags(applied, tag);
            Report(applied, refused, tag);
            FillHighlightCombo();
            owner.UpdateButton();
        }

        public void RemoveHighlighted()
        {
            if (selected.Count == 0)
            {
                owner.SetStatus("Highlight the rows to remove first");
                return;
            }
            Remove(selected.ToList());
        }

        private void Remove(IEnumerable<string> keysIn)
        {
            var keys = new HashSet<string>(keysIn);
            foreach (TaTagRow row in Rows.Where(r => keys.Contains(r.Key)).ToList())
            {
                Rows.Remove(row);
                host.Children.Remove(row.Border);
            }
            selected.ExceptWith(keys);
            if (anchor != null && keys.Contains(anchor)) anchor = null;
            Paint();
            owner.UpdateButton();
        }

        public void Clear()
        {
            Rows.Clear();
            selected.Clear();
            anchor = null;
            host.Children.Clear();
            Paint();
        }

        public void Count()
        {
            if (Rows.Count == 0)
            {
                countBlock.Text = "tick families in Categories and add them";
                return;
            }
            int unset = UnsetCount();
            string text = Rows.Count + " row" + TaCore.Plural(Rows.Count);
            int links = Rows.Count(r => r.Node.Source.IsLink);
            if (links > 0) text += ", " + links + " from links";
            if (unset > 0) text += ", " + unset + " without a tag";
            if (selected.Count > 0) text += ", " + selected.Count + " highlighted";
            countBlock.Text = text;
        }

        public List<TaSpecRow> Specs()
        {
            return Rows.Where(r => r.TagDisplay.Length > 0).Select(r => new TaSpecRow { Node = r.Node, TagTypeId = r.TagTypeId, TagDisplay = r.TagDisplay }).ToList();
        }

        public int UnsetCount() { return Rows.Count(r => r.TagDisplay.Length == 0); }
    }

    // ====================== the column value popup ======================

    /// <summary>What the value popup needs of a view or sheet table.</summary>
    internal interface ITaFilterTable
    {
        TaWindow Owner { get; }
        Popup Popup { get; }
        Dictionary<string, string> Keywords { get; }
        Dictionary<string, HashSet<string>> Ticks { get; }
        List<TaRow> BaseRows();
        void Rebuild();
    }

    internal static class TaValuePopup
    {
        /// <summary>Excel's value list for one column: everything ticked is no filter, its own filter left out of its own list.</summary>
        public static void Open(ITaFilterTable table, string column, UIElement caret)
        {
            TaWindow owner = table.Owner;
            List<KeyValuePair<string, int>> choices = TaCore.ColumnChoices(table.BaseRows(), column, table.Keywords, table.Ticks);
            List<string> listed = choices.Select(c => c.Key).ToList();
            HashSet<string> allowed;
            table.Ticks.TryGetValue(column, out allowed);

            var frame = new Border { MinWidth = 240, MaxWidth = 380 };
            frame.SetResourceReference(FrameworkElement.StyleProperty, "Card");
            var panel = new StackPanel();
            var search = new TextBox { Tag = "Search values", Margin = new Thickness(0, 0, 0, 6) };
            panel.Children.Add(search);
            var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            Button everything = TaUi.IconButton("tick", "All");
            Button nothing = TaUi.IconButton("cross", "None");
            foreach (Button b in new[] { everything, nothing })
            {
                b.Padding = new Thickness(7, 1, 7, 1);
                b.MinHeight = 22;
                b.FontSize = 11;
                b.Margin = new Thickness(0, 0, 4, 0);
                tools.Children.Add(b);
            }
            panel.Children.Add(tools);
            var values = new StackPanel();
            panel.Children.Add(new ScrollViewer { MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = values });
            frame.Child = panel;

            var boxes = new List<KeyValuePair<CheckBox, string>>();
            foreach (KeyValuePair<string, int> choice in choices)
            {
                string value = choice.Key;
                var box = new CheckBox
                {
                    Content = (value.Length > 0 ? value : TaCore.BlankLabel) + "   (" + choice.Value + ")", Margin = new Thickness(0, 2, 0, 2),
                    IsChecked = allowed == null || allowed.Contains(value),
                };
                box.Click += (s, a) => TaUi.Safe(owner, "tick value", () =>
                {
                    HashSet<string> currentAllowed;
                    table.Ticks.TryGetValue(column, out currentAllowed);
                    table.Ticks[column] = TaCore.TickFilterAfter(currentAllowed, listed, value, box.IsChecked == true);
                    table.Rebuild();
                });
                boxes.Add(new KeyValuePair<CheckBox, string>(box, value));
                values.Children.Add(box);
            }
            if (choices.Count == 0) values.Children.Add(TaBuild.Text("Nothing left to filter here.", "MutedBrush"));

            search.TextChanged += (s, a) => TaUi.Safe(owner, "search values", () =>
            {
                foreach (var b in boxes)
                    b.Key.Visibility = TaCore.MatchesKeywords(b.Value.Length > 0 ? b.Value : TaCore.BlankLabel, search.Text) ? Visibility.Visible : Visibility.Collapsed;
            });
            everything.Click += (s, a) => TaUi.Safe(owner, "all values", () =>
            {
                table.Ticks[column] = null;
                foreach (var b in boxes) b.Key.IsChecked = true;
                table.Rebuild();
            });
            nothing.Click += (s, a) => TaUi.Safe(owner, "no values", () =>
            {
                table.Ticks[column] = new HashSet<string>();
                foreach (var b in boxes) b.Key.IsChecked = false;
                table.Rebuild();
            });
            table.Popup.Child = frame;
            table.Popup.PlacementTarget = caret;
            table.Popup.IsOpen = true;
            search.Focus();
        }
    }

    // ====================== the sheet table ======================

    /// <summary>
    /// Every sheet, ticked to tag in the views placed on it: Number, Sheet name, two group columns, Views. Each heading carries a
    /// keyword box and the value list; click a heading to sort, Shift+click to add a level; column edges drag.
    /// </summary>
    internal sealed class TaSheetTable : ITaFilterTable
    {
        private static readonly Dictionary<string, string> Headings = new Dictionary<string, string>
        {
            { "number", "Number" }, { "name", "Sheet name" }, { "g1", "View group" }, { "g2", "View group 2" }, { "views", "Views" },
        };

        private static readonly string[] AllColumns = { "twisty", "tick", "number", "name", "g1", "g2", "views" };
        private static readonly double[] FixedWidths = { 20, 24 };
        private static readonly string[] Data = { "number", "name", "g1", "g2", "views" };
        public static readonly double[] DefaultWidths = { 70.0, 175.0, 88.0, 88.0, 52.0 };
        public static readonly double[] MinWidths = { 56.0, 90.0, 60.0, 60.0, 44.0 };

        private readonly TaWindow owner;
        private readonly Action onChange;
        public List<TaSheetRecord> Records = new List<TaSheetRecord>();
        private Dictionary<long, TaSheetRecord> byKey = new Dictionary<long, TaSheetRecord>();
        public HashSet<long> Ticked = new HashSet<long>();
        private readonly HashSet<long> selected = new HashSet<long>();
        private long anchor;
        private bool hasAnchor;
        private Dictionary<string, string> keywords = new Dictionary<string, string>();
        private Dictionary<string, HashSet<string>> ticks = new Dictionary<string, HashSet<string>>();
        private List<KeyValuePair<string, bool>> sort = new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>("number", false) };
        private HashSet<long> expanded = new HashSet<long>();
        public string Group1 = "", Group2 = "";
        private List<long> order = new List<long>();
        private readonly Dictionary<long, Tuple<Border, CheckBox>> rowUi = new Dictionary<long, Tuple<Border, CheckBox>>();
        private bool loading;
        private readonly DispatcherTimer timer;
        public double[] Weights = (double[])DefaultWidths.Clone();
        private readonly List<Grid> rowGrids = new List<Grid>();
        private TextBlock countBlock;
        private ComboBox group1Combo, group2Combo;
        private Border header;
        private Grid headerGrid;
        private StackPanel listHost;
        private Popup popup;
        private readonly Dictionary<string, TextBox> keywordBoxes = new Dictionary<string, TextBox>();
        private readonly Dictionary<string, Button> carets = new Dictionary<string, Button>();
        private readonly Dictionary<string, TextBlock> headerLabels = new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, TextBlock> badges = new Dictionary<string, TextBlock>();

        public TaWindow Owner { get { return owner; } }
        public Popup Popup { get { return popup; } }
        public Dictionary<string, string> Keywords { get { return keywords; } }
        public Dictionary<string, HashSet<string>> Ticks { get { return ticks; } }

        public TaSheetTable(TaWindow owner, Border host, string title, Action onChange)
        {
            this.owner = owner;
            this.onChange = onChange;
            timer = TaBuild.Debounce(() => TaUi.Safe(owner, "sheet filter", Rebuild));
            Build(host, title);
        }

        private void Build(Border host, string title)
        {
            Grid root = TaBuild.Rows("auto", "auto", "auto", "star", "auto");
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            var tick = new Border();
            tick.SetResourceReference(FrameworkElement.StyleProperty, "OrangeTick");
            head.Children.Add(tick);
            TextBlock heading = TaBuild.Text(title);
            heading.SetResourceReference(FrameworkElement.StyleProperty, "Heading");
            head.Children.Add(heading);
            countBlock = TaBuild.Text("", "MutedBrush", 11.5);
            countBlock.Margin = new Thickness(8, 0, 0, 0);
            head.Children.Add(countBlock);
            root.Children.Add(head);

            Grid columns = TaBuild.Columns("auto", "star", "auto", "star");
            TextBlock label = TaBuild.Text("View group", "MutedBrush");
            label.Margin = new Thickness(0, 0, 8, 0);
            TaBuild.Place(columns, label, 0);
            group1Combo = new ComboBox { ToolTip = "The sheet parameter the View group column reads" };
            TaBuild.Place(columns, group1Combo, 1);
            label = TaBuild.Text("View group 2", "MutedBrush");
            label.Margin = new Thickness(10, 0, 8, 0);
            TaBuild.Place(columns, label, 2);
            group2Combo = new ComboBox { ToolTip = "The sheet parameter the View group 2 column reads" };
            TaBuild.Place(columns, group2Combo, 3);
            group1Combo.SelectionChanged += (s, a) => TaUi.Safe(owner, "sheet group", GroupChanged);
            group2Combo.SelectionChanged += (s, a) => TaUi.Safe(owner, "sheet group 2", GroupChanged);
            columns.Margin = new Thickness(0, 0, 0, 8);
            Grid.SetRow(columns, 1);
            root.Children.Add(columns);

            var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var t in new[]
            {
                Tuple.Create("expand", "Expand all", (Action)ExpandAll, "Show the views on every sheet listed"),
                Tuple.Create("collapse", "Collapse all", (Action)CollapseAll, (string)null),
                Tuple.Create("tick", "Tick all", (Action)TickAll, "Tick every sheet the filters leave showing"),
                Tuple.Create("box", "Untick all", (Action)UntickAll, "Untick every sheet the filters leave showing"),
                Tuple.Create("cross", "Clear filters", (Action)ClearFilters, (string)null),
            })
            {
                Button b = TaBuild.Small(t.Item1, t.Item2, t.Item4);
                Action act = t.Item3;
                string name = t.Item2.ToLowerInvariant();
                b.Click += (s, a) => TaUi.Safe(owner, name, act);
                tools.Children.Add(b);
            }
            Grid.SetRow(tools, 2);
            root.Children.Add(tools);

            var frame = new Border();
            frame.SetResourceReference(FrameworkElement.StyleProperty, "Field");
            Grid.SetRow(frame, 3);
            root.Children.Add(frame);
            Grid inner = TaBuild.Rows("auto", "star");
            frame.Child = inner;
            header = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 4, 14, 5) };
            header.SetResourceReference(Border.BackgroundProperty, "HeaderRowBrush");
            header.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
            inner.Children.Add(header);
            listHost = new StackPanel { Margin = new Thickness(2) };
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = listHost };
            Grid.SetRow(scroll, 1);
            inner.Children.Add(scroll);

            TextBlock hint = TaBuild.Text("Tick a sheet to tag in every view on it. Click a heading to sort, Shift+click to add a level. Click to highlight, " +
                                          "Shift+click for a run, then tick one to tick them all.", "MutedBrush", 11);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 6, 0, 0);
            Grid.SetRow(hint, 4);
            root.Children.Add(hint);

            popup = new Popup { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom };
            root.Children.Add(popup);
            BuildHeader();
            host.Child = root;
        }

        private Grid RowGrid()
        {
            var grid = new Grid();
            for (int i = 0; i < AllColumns.Length; i++)
            {
                int d = Array.IndexOf(Data, AllColumns[i]);
                if (d >= 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = TaBuild.Star(Weights[d]), MinWidth = MinWidths[d] });
                else grid.ColumnDefinitions.Add(new ColumnDefinition { Width = TaBuild.Px(FixedWidths[i]) });
            }
            return grid;
        }

        private void ApplyWidths()
        {
            int offset = AllColumns.Length - Data.Length;
            foreach (Grid grid in new[] { headerGrid }.Concat(rowGrids))
                for (int i = 0; i < Weights.Length; i++) grid.ColumnDefinitions[offset + i].Width = TaBuild.Star(Weights[i]);
        }

        private double[] CurrentWidths()
        {
            int offset = AllColumns.Length - Data.Length;
            double[] actual = Enumerable.Range(0, Data.Length).Select(i => headerGrid.ColumnDefinitions[offset + i].ActualWidth).ToArray();
            if (actual.Any(a => a <= 0)) return (double[])Weights.Clone();
            return actual;
        }

        private void BuildHeader()
        {
            Grid grid = RowGrid();
            for (int index = 0; index < AllColumns.Length; index++)
            {
                string column = AllColumns[index];
                if (column == "twisty" || column == "tick") continue;
                var cell = new StackPanel { Margin = new Thickness(3, 0, 3, 0) };
                Grid line = TaBuild.Columns("star", "auto", "auto");
                var sorter = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Sort by this column. Click again to flip it, Shift+click to add a level." };
                TextBlock label = TaBuild.Text(Headings[column], "MutedBrush", 11.5, true);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                sorter.Child = label;
                string col = column;
                sorter.MouseLeftButtonDown += (s, a) => TaUi.Safe(owner, "sort sheets", () =>
                {
                    sort = TaCore.NextSortStack(sort, col, TaUi.ShiftHeld());
                    Rebuild();
                });
                TaBuild.Place(line, sorter, 0);
                TextBlock badge = TaBuild.Text("", "OrangeBrush", 11, true);
                badge.Margin = new Thickness(3, 0, 2, 0);
                TaBuild.Place(line, badge, 1);
                Button caret = TaBuild.Toggle("▾", "Tick which values to show");
                caret.Click += (s, a) => TaUi.Safe(owner, "column values", () => TaValuePopup.Open(this, col, caret));
                TaBuild.Place(line, caret, 2);
                cell.Children.Add(line);
                var box = new TextBox { Tag = "Filter", MinHeight = 24, Padding = new Thickness(4, 0, 4, 0), FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0) };
                box.TextChanged += (s, a) => TaUi.Safe(owner, "sheet filter", () =>
                {
                    if (loading) return;
                    keywords[col] = (box.Text ?? "").Trim();
                    timer.Stop();
                    timer.Start();
                });
                cell.Children.Add(box);
                keywordBoxes[column] = box;
                carets[column] = caret;
                headerLabels[column] = label;
                badges[column] = badge;
                TaBuild.Place(grid, cell, index);
                int dataIndex = Array.IndexOf(Data, column);
                if (dataIndex < Data.Length - 1)
                {
                    var edge = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 2), IsHitTestVisible = false };
                    edge.SetResourceReference(Border.BackgroundProperty, "EdgeBrush");
                    var grip = new Thumb
                    {
                        Width = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, -4, 0), Cursor = Cursors.SizeWE,
                        ToolTip = "Drag to resize. Double-click to put every column back.",
                    };
                    grip.SetResourceReference(FrameworkElement.StyleProperty, "Grip");
                    grip.DragDelta += (s, a) => TaUi.Safe(owner, "resize column", () =>
                    {
                        Weights = TaCore.ResizeColumns(CurrentWidths(), dataIndex, a.HorizontalChange, MinWidths);
                        ApplyWidths();
                    });
                    grip.DragCompleted += (s, a) => TaUi.Safe(owner, "resize column", owner.Save);
                    grip.MouseDoubleClick += (s, a) => TaUi.Safe(owner, "reset columns", () =>
                    {
                        Weights = (double[])DefaultWidths.Clone();
                        ApplyWidths();
                        owner.Save();
                    });
                    TaBuild.Place(grid, edge, index);
                    TaBuild.Place(grid, grip, index);
                }
            }
            headerGrid = grid;
            header.Child = grid;
        }

        public void Load(List<TaSheetRecord> records, List<string> names, string group1, string group2, IEnumerable<long> ticked, string widths)
        {
            Weights = TaCore.ParseWidths(widths ?? "", DefaultWidths, MinWidths);
            ApplyWidths();
            loading = true;
            try
            {
                Records = records.ToList();
                byKey = Records.ToDictionary(r => r.Key);
                if (ticked != null) Ticked = new HashSet<long>(ticked.Where(byKey.ContainsKey));
                expanded = new HashSet<long>();
                foreach (var pair in new[] { Tuple.Create(group1Combo, group1), Tuple.Create(group2Combo, group2) })
                {
                    pair.Item1.Items.Clear();
                    pair.Item1.Items.Add(TaCore.NoneTag);
                    foreach (string n in names) pair.Item1.Items.Add(n);
                    pair.Item1.SelectedItem = names.Contains(pair.Item2) ? pair.Item2 : TaCore.NoneTag;
                }
                Group1 = ComboValue(group1Combo);
                Group2 = ComboValue(group2Combo);
            }
            finally
            {
                loading = false;
            }
            Relabel();
            Rebuild();
        }

        private static string ComboValue(ComboBox combo)
        {
            string value = combo.SelectedItem as string ?? "";
            return value == TaCore.NoneTag ? "" : value;
        }

        private void Relabel()
        {
            headerLabels["g1"].Text = Group1.Length > 0 ? Group1 : Headings["g1"];
            headerLabels["g2"].Text = Group2.Length > 0 ? Group2 : Headings["g2"];
        }

        public List<TaRow> BaseRows()
        {
            return Records.Select(r => new TaRow(r.Key, r.Cells(Group1, Group2))).ToList();
        }

        private List<TaRow> ShownRows()
        {
            return TaCore.SortRows(TaCore.FilterRows(BaseRows(), keywords, ticks), sort);
        }

        public void Rebuild()
        {
            List<TaRow> rows = ShownRows();
            order = rows.Select(r => r.Key).ToList();
            listHost.Children.Clear();
            rowUi.Clear();
            rowGrids.Clear();
            foreach (TaRow row in rows)
            {
                listHost.Children.Add(Row(row));
                if (expanded.Contains(row.Key))
                    foreach (UIElement child in Children(byKey[row.Key])) listHost.Children.Add(child);
            }
            if (Records.Count == 0) listHost.Children.Add(TaBuild.Text("No sheets in this model.", "MutedBrush"));
            else if (rows.Count == 0) listHost.Children.Add(TaBuild.Text("No sheets match the filters.", "MutedBrush"));
            Paint();
            PaintHeader();
            Count();
        }

        private Border Row(TaRow row)
        {
            long key = row.Key;
            Border border = TaBuild.RowBorder();
            Grid grid = RowGrid();
            rowGrids.Add(grid);
            TaSheetRecord record = byKey[key];
            if (record.Placed.Count > 0)
            {
                Button toggle = TaBuild.Toggle(expanded.Contains(key) ? "▾" : "▸", "Show the views on this sheet");
                toggle.Click += (s, a) => TaUi.Safe(owner, "show views on sheet", () =>
                {
                    if (!expanded.Remove(key)) expanded.Add(key);
                    Rebuild();
                });
                TaBuild.Place(grid, toggle, 0);
            }
            var box = new CheckBox { Margin = new Thickness(2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Focusable = false };
            box.Click += (s, a) => TaUi.Safe(owner, "tick sheet", () =>
            {
                TaCore.ApplyTick(Ticked, selected, key, box.IsChecked == true);
                Paint();
                Count();
                Changed();
            });
            TaBuild.Place(grid, box, 1);
            for (int i = 0; i < Data.Length; i++)
            {
                string column = Data[i];
                string value = row.Cell(column);
                string tone = column == "number" ? "BlueBrush" : column == "name" ? "TextBrush" : column == "views" && value == "0" ? "DisabledBrush" : "MutedBrush";
                TextBlock block = TaBuild.Text(value, tone, 0, column == "number");
                block.TextTrimming = TextTrimming.CharacterEllipsis;
                block.Margin = new Thickness(4, 0, 4, 0);
                block.ToolTip = value.Length > 0 ? value : null;
                if (column == "views")
                {
                    block.HorizontalAlignment = HorizontalAlignment.Right;
                    block.ToolTip = "Views on this sheet this tab can tag";
                }
                TaBuild.Place(grid, block, i + 2);
            }
            border.Child = grid;
            border.MouseLeftButtonDown += (s, a) => TaUi.Safe(owner, "highlight sheet", () =>
            {
                anchor = TaCore.PickRows(selected, anchor, hasAnchor, key, order, TaUi.ControlHeld(), TaUi.ShiftHeld(), out hasAnchor);
                Paint();
            });
            rowUi[key] = Tuple.Create(border, box);
            return border;
        }

        /// <summary>The views on a sheet, under it; one this tab cannot tag is greyed and says why.</summary>
        private IEnumerable<UIElement> Children(TaSheetRecord record)
        {
            foreach (TaPlaced placed in record.Placed)
            {
                var line = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = TaBuild.Px(50) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = TaBuild.Star(1) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = TaBuild.Star(1) });
                TextBlock mark = TaBuild.Text("└", "EdgeBrush");
                mark.HorizontalAlignment = HorizontalAlignment.Right;
                mark.Margin = new Thickness(0, 0, 6, 0);
                TaBuild.Place(line, mark, 0);
                TextBlock label = TaBuild.Text(placed.Name, placed.Taggable ? "TextBrush" : "DisabledBrush", 11.5);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                label.ToolTip = placed.Name;
                TaBuild.Place(line, label, 1);
                TextBlock kind = TaBuild.Text(placed.Taggable ? placed.FamilyType : placed.FamilyType + " - cannot tag here", placed.Taggable ? "MutedBrush" : "DisabledBrush", 11);
                kind.TextTrimming = TextTrimming.CharacterEllipsis;
                kind.Margin = new Thickness(8, 0, 4, 0);
                TaBuild.Place(line, kind, 2);
                yield return line;
            }
        }

        private void Paint()
        {
            foreach (var entry in rowUi)
            {
                entry.Value.Item2.IsChecked = Ticked.Contains(entry.Key);
                TaBuild.Paint(entry.Value.Item1, selected.Contains(entry.Key));
            }
        }

        private void PaintHeader()
        {
            foreach (var entry in carets)
            {
                bool filtered = TaCore.IsFiltered(entry.Key, keywords, ticks);
                entry.Value.Content = filtered ? "▼" : "▾";
                entry.Value.SetResourceReference(Control.ForegroundProperty, filtered ? "OrangeBrush" : "MutedBrush");
            }
            foreach (var entry in badges)
            {
                entry.Value.Text = TaCore.SortBadge(sort, entry.Key);
                headerLabels[entry.Key].SetResourceReference(TextBlock.ForegroundProperty, entry.Value.Text.Length > 0 ? "OrangeBrush" : "MutedBrush");
            }
        }

        private void Count()
        {
            int shown = order.Count, total = Records.Count;
            string text = shown == total ? total + " sheets" : shown + " of " + total + " sheets";
            int ticked = TickedRecords().Count;
            if (ticked > 0)
            {
                int views = ViewKeys().Count;
                text += ", " + ticked + " ticked - " + views + " view" + TaCore.Plural(views) + " to tag";
            }
            countBlock.Text = text;
        }

        private void ExpandAll()
        {
            expanded = new HashSet<long>(order.Where(k => byKey[k].Placed.Count > 0));
            Rebuild();
        }

        private void CollapseAll()
        {
            expanded = new HashSet<long>();
            Rebuild();
        }

        private void TickAll()
        {
            Ticked.UnionWith(order);
            Paint();
            Count();
            Changed();
        }

        private void UntickAll()
        {
            Ticked.ExceptWith(order);
            Paint();
            Count();
            Changed();
        }

        private void ClearFilters()
        {
            keywords = new Dictionary<string, string>();
            ticks = new Dictionary<string, HashSet<string>>();
            loading = true;
            try
            {
                foreach (TextBox box in keywordBoxes.Values) box.Text = "";
            }
            finally
            {
                loading = false;
            }
            Rebuild();
        }

        private void GroupChanged()
        {
            if (loading) return;
            Group1 = ComboValue(group1Combo);
            Group2 = ComboValue(group2Combo);
            // the group columns now read different parameters: their filters and any sort on them mean nothing now
            foreach (string c in new[] { "g1", "g2" })
            {
                ticks.Remove(c);
                keywords.Remove(c);
            }
            sort = sort.Where(l => l.Key != "g1" && l.Key != "g2").ToList();
            if (sort.Count == 0) sort.Add(new KeyValuePair<string, bool>("number", false));
            loading = true;
            try
            {
                keywordBoxes["g1"].Text = "";
                keywordBoxes["g2"].Text = "";
            }
            finally
            {
                loading = false;
            }
            Relabel();
            Rebuild();
            owner.Save();
        }

        private void Changed()
        {
            if (onChange != null) onChange();
        }

        public bool UseActive() { return false; }

        public List<TaSheetRecord> TickedRecords() { return Records.Where(r => Ticked.Contains(r.Key)).ToList(); }

        public int TickedCount() { return TickedRecords().Count; }

        /// <summary>The taggable views on the ticked sheets, each once, in sheet order.</summary>
        public List<long> ViewKeys()
        {
            List<long> empty;
            return TaCore.ViewsFromSheets(Records.Select(r => new KeyValuePair<long, List<long>>(r.Key, r.ViewIds)), Ticked, out empty);
        }

        public List<TaSheetRecord> EmptyTicked()
        {
            List<long> empty;
            TaCore.ViewsFromSheets(Records.Select(r => new KeyValuePair<long, List<long>>(r.Key, r.ViewIds)), Ticked, out empty);
            return empty.Where(byKey.ContainsKey).Select(k => byKey[k]).ToList();
        }
    }

    // ====================== the view table ======================

    /// <summary>
    /// The view list both tabs use: View name, Family and type, two View group columns. Headings carry keyword boxes and value
    /// lists; rows group under both group columns. Views picked before opening narrow the list until Show All Views.
    /// </summary>
    internal sealed class TaViewTable : ITaFilterTable
    {
        private static readonly Dictionary<string, string> Headings = new Dictionary<string, string>
        {
            { "name", "View name" }, { "type", "Family and type" }, { "g1", "View group" }, { "g2", "View group 2" },
        };

        private static readonly string[] Data = { "name", "type", "g1", "g2" };
        private static readonly double[] Weights = { 2.0, 1.4, 1.0, 1.0 };
        private static readonly double[] Minimums = { 120, 90, 70, 70 };

        private readonly TaWindow owner;
        private readonly bool modesOutside;
        private readonly string key;
        private readonly Action onChange;
        public List<TaViewRecord> Records = new List<TaViewRecord>();
        private Dictionary<long, TaViewRecord> byKey = new Dictionary<long, TaViewRecord>();
        public HashSet<long> Ticked = new HashSet<long>();
        private readonly HashSet<long> selected = new HashSet<long>();
        private long anchor;
        private bool hasAnchor;
        private Dictionary<string, string> keywords = new Dictionary<string, string>();
        private Dictionary<string, HashSet<string>> ticks = new Dictionary<string, HashSet<string>>();
        private HashSet<string> collapsed = new HashSet<string>();
        public string Group1 = "", Group2 = "";
        private HashSet<long> preselected = new HashSet<long>();
        private bool showAll;
        private List<long> order = new List<long>();
        private readonly Dictionary<long, Tuple<Border, CheckBox>> rowUi = new Dictionary<long, Tuple<Border, CheckBox>>();
        private readonly List<Tuple<CheckBox, List<long>>> groupBoxes = new List<Tuple<CheckBox, List<long>>>();
        private bool loading;
        private string reason = TaCore.OpenView;
        private double tickWidth = 28;
        private readonly DispatcherTimer timer;
        private TextBlock countBlock;
        private Button showAllButton;
        private RadioButton currentRadio, tickedRadio;
        private Grid body;
        private ComboBox group1Combo, group2Combo;
        private Border header;
        private Grid headerGrid;
        private StackPanel listHost;
        private Popup popup;
        private readonly Dictionary<string, TextBox> keywordBoxes = new Dictionary<string, TextBox>();
        private readonly Dictionary<string, Button> carets = new Dictionary<string, Button>();
        private readonly Dictionary<string, TextBlock> headerLabels = new Dictionary<string, TextBlock>();

        public TaWindow Owner { get { return owner; } }
        public Popup Popup { get { return popup; } }
        public Dictionary<string, string> Keywords { get { return keywords; } }
        public Dictionary<string, HashSet<string>> Ticks { get { return ticks; } }

        public TaViewTable(TaWindow owner, Border host, string title, string key, Action onChange, bool modesOutside = false)
        {
            this.owner = owner;
            this.key = key;
            this.onChange = onChange;
            this.modesOutside = modesOutside;
            timer = TaBuild.Debounce(() => TaUi.Safe(owner, "view filter", Rebuild));
            Build(host, title);
        }

        private void Build(Border host, string title)
        {
            Grid root = TaBuild.Rows("auto", "auto", "auto", "auto", "star");
            Grid head = TaBuild.Columns("auto", "auto", "star", "auto");
            var tick = new Border();
            tick.SetResourceReference(FrameworkElement.StyleProperty, "OrangeTick");
            TaBuild.Place(head, tick, 0);
            TextBlock heading = TaBuild.Text(title);
            heading.SetResourceReference(FrameworkElement.StyleProperty, "Heading");
            TaBuild.Place(head, heading, 1);
            countBlock = TaBuild.Text("", "MutedBrush", 11.5);
            countBlock.Margin = new Thickness(8, 0, 0, 0);
            TaBuild.Place(head, countBlock, 2);
            showAllButton = TaUi.IconButton("eye", "Show All Views", tooltip: "Views selected in Revit narrowed this list. Show the rest; their ticks stay as they are.");
            showAllButton.Padding = new Thickness(8, 2, 8, 2);
            showAllButton.MinHeight = 24;
            showAllButton.Visibility = Visibility.Collapsed;
            showAllButton.Click += (s, a) => TaUi.Safe(owner, "show all views", () =>
            {
                showAll = !showAll;
                TaUi.SetLabel(showAllButton, showAll ? TaCore.OpeningBackLabel(reason) : "Show All Views");
                Rebuild();
            });
            TaBuild.Place(head, showAllButton, 3);
            head.Margin = new Thickness(0, 0, 0, 8);
            root.Children.Add(head);

            var modes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
            currentRadio = new RadioButton { Content = "Current view only", GroupName = "ViewMode_" + key, Margin = new Thickness(0, 0, 18, 0) };
            tickedRadio = new RadioButton { Content = "Ticked views", GroupName = "ViewMode_" + key };
            currentRadio.Checked += (s, a) => TaUi.Safe(owner, "current view only", ModeChanged);
            tickedRadio.Checked += (s, a) => TaUi.Safe(owner, "ticked views", ModeChanged);
            modes.Children.Add(currentRadio);
            modes.Children.Add(tickedRadio);
            Grid.SetRow(modes, 1);
            root.Children.Add(modes);
            if (modesOutside) modes.Visibility = Visibility.Collapsed;

            body = TaBuild.Rows("auto", "auto", "auto", "star", "auto");
            Grid.SetRow(body, 2);
            Grid.SetRowSpan(body, 3);
            root.Children.Add(body);

            Grid groups = TaBuild.Columns("auto", "star", "auto", "star");
            TextBlock label = TaBuild.Text("Group by", "MutedBrush");
            label.Margin = new Thickness(0, 0, 8, 0);
            TaBuild.Place(groups, label, 0);
            group1Combo = new ComboBox { ToolTip = "The parameter the View group column reads, and the first level of grouping" };
            TaBuild.Place(groups, group1Combo, 1);
            label = TaBuild.Text("then", "MutedBrush");
            label.Margin = new Thickness(10, 0, 8, 0);
            TaBuild.Place(groups, label, 2);
            group2Combo = new ComboBox { ToolTip = "The parameter the View group 2 column reads, and the second level" };
            TaBuild.Place(groups, group2Combo, 3);
            group1Combo.SelectionChanged += (s, a) => TaUi.Safe(owner, "view group", GroupChanged);
            group2Combo.SelectionChanged += (s, a) => TaUi.Safe(owner, "view group 2", GroupChanged);
            groups.Margin = new Thickness(0, 0, 0, 8);
            body.Children.Add(groups);

            var tools = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var t in new[]
            {
                Tuple.Create("expand", "Expand all", (Action)ExpandAll, (string)null),
                Tuple.Create("collapse", "Collapse all", (Action)CollapseAll, (string)null),
                Tuple.Create("tick", "Tick all", (Action)TickAll, "Tick every view the filters leave showing"),
                Tuple.Create("box", "Untick all", (Action)UntickAll, "Untick every view the filters leave showing"),
                Tuple.Create("cross", "Clear filters", (Action)ClearFilters, (string)null),
            })
            {
                Button b = TaBuild.Small(t.Item1, t.Item2, t.Item4);
                Action act = t.Item3;
                string name = t.Item2.ToLowerInvariant();
                b.Click += (s, a) => TaUi.Safe(owner, name, act);
                tools.Children.Add(b);
            }
            Grid.SetRow(tools, 1);
            body.Children.Add(tools);

            var frame = new Border();
            frame.SetResourceReference(FrameworkElement.StyleProperty, "Field");
            Grid.SetRow(frame, 2);
            Grid.SetRowSpan(frame, 2);
            body.Children.Add(frame);
            Grid inner = TaBuild.Rows("auto", "star");
            frame.Child = inner;
            header = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(4, 4, 14, 5) };
            header.SetResourceReference(Border.BackgroundProperty, "HeaderRowBrush");
            header.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
            inner.Children.Add(header);
            listHost = new StackPanel { Margin = new Thickness(2) };
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = listHost };
            Grid.SetRow(scroll, 1);
            inner.Children.Add(scroll);

            TextBlock hint = TaBuild.Text("Click to highlight, Shift+click for a run, Ctrl+click to add one - then tick any highlighted view to tick them all. " +
                                          "A heading's box ticks its whole group.", "MutedBrush", 11);
            hint.TextWrapping = TextWrapping.Wrap;
            hint.Margin = new Thickness(0, 6, 0, 0);
            Grid.SetRow(hint, 4);
            body.Children.Add(hint);

            popup = new Popup { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom };
            root.Children.Add(popup);
            BuildHeader();
            host.Child = root;
        }

        private Grid RowGrid()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = TaBuild.Px(tickWidth) });
            for (int i = 0; i < Data.Length; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = TaBuild.Star(Weights[i]), MinWidth = Minimums[i] });
            return grid;
        }

        private void BuildHeader()
        {
            Grid grid = RowGrid();
            for (int i = 0; i < Data.Length; i++)
            {
                string column = Data[i];
                var cell = new StackPanel { Margin = new Thickness(3, 0, 3, 0) };
                Grid line = TaBuild.Columns("star", "auto");
                TextBlock label = TaBuild.Text(Headings[column], "MutedBrush", 11.5, true);
                label.TextTrimming = TextTrimming.CharacterEllipsis;
                TaBuild.Place(line, label, 0);
                Button caret = TaBuild.Toggle("▾", "Tick which values to show");
                string col = column;
                caret.Click += (s, a) => TaUi.Safe(owner, "column values", () => TaValuePopup.Open(this, col, caret));
                TaBuild.Place(line, caret, 1);
                cell.Children.Add(line);
                var box = new TextBox { Tag = "Filter", MinHeight = 24, Padding = new Thickness(4, 0, 4, 0), FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0) };
                box.TextChanged += (s, a) => TaUi.Safe(owner, "view filter", () =>
                {
                    if (loading) return;
                    keywords[col] = (box.Text ?? "").Trim();
                    timer.Stop();
                    timer.Start();
                });
                cell.Children.Add(box);
                keywordBoxes[column] = box;
                carets[column] = caret;
                headerLabels[column] = label;
                TaBuild.Place(grid, cell, i + 1);
            }
            headerGrid = grid;
            header.Child = grid;
        }

        /// <summary>Fill the table; the opening scope decides the mode it starts in and the views it starts narrowed to, ticked.</summary>
        public void Load(List<TaViewRecord> records, List<string> names, string group1, string group2, bool currentOnly, HashSet<long> narrowed, string why)
        {
            loading = true;
            try
            {
                Records = records.ToList();
                byKey = Records.ToDictionary(r => r.Key);
                preselected = new HashSet<long>(narrowed.Where(byKey.ContainsKey));
                reason = why;
                showAll = false;
                if (preselected.Count > 0)
                {
                    Ticked.UnionWith(preselected);
                    currentOnly = false;
                }
                showAllButton.Visibility = preselected.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                TaUi.SetLabel(showAllButton, "Show All Views");
                showAllButton.ToolTip = why == TaCore.OpenSheet
                    ? "This list starts on the views on the open sheet. Show the rest; their ticks stay as they are."
                    : "This list starts on the views picked in Revit. Show the rest; their ticks stay as they are.";
                foreach (var pair in new[] { Tuple.Create(group1Combo, group1), Tuple.Create(group2Combo, group2) })
                {
                    pair.Item1.Items.Clear();
                    pair.Item1.Items.Add(TaCore.NoneTag);
                    foreach (string n in names) pair.Item1.Items.Add(n);
                    pair.Item1.SelectedItem = names.Contains(pair.Item2) ? pair.Item2 : TaCore.NoneTag;
                }
                Group1 = ComboValue(group1Combo);
                Group2 = ComboValue(group2Combo);
                if (currentOnly) currentRadio.IsChecked = true;
                else tickedRadio.IsChecked = true;
            }
            finally
            {
                loading = false;
            }
            Relabel();
            ApplyMode();
            Rebuild();
        }

        private static string ComboValue(ComboBox combo)
        {
            string value = combo.SelectedItem as string ?? "";
            return value == TaCore.NoneTag ? "" : value;
        }

        public List<TaRow> BaseRows()
        {
            return TaCore.RestrictToPreselection(Records.Select(r => new TaRow(r.Key, r.Cells(Group1, Group2))), preselected, showAll);
        }

        private List<TaRow> ShownRows() { return TaCore.FilterRows(BaseRows(), keywords, ticks); }

        public void Rebuild()
        {
            List<TaRow> rows = ShownRows();
            bool use1 = Group1.Length > 0, use2 = Group2.Length > 0;
            List<TaCore.Group1> groups = TaCore.GroupRows(rows, use1, use2);
            order = TaCore.FlattenVisible(groups, collapsed, use1, use2);
            tickWidth = 28 + 16 * ((use1 ? 1 : 0) + (use2 ? 1 : 0));
            headerGrid.ColumnDefinitions[0].Width = TaBuild.Px(tickWidth);
            listHost.Children.Clear();
            rowUi.Clear();
            groupBoxes.Clear();
            foreach (TaCore.Group1 g in groups)
            {
                bool open1 = true;
                if (use1)
                {
                    string gid = TaCore.GroupId(g.Label);
                    open1 = !collapsed.Contains(gid);
                    listHost.Children.Add(Heading(0, g.Label, gid, g.Inner.SelectMany(s => s.Members.Select(r => r.Key)).ToList(), open1));
                }
                if (!open1) continue;
                foreach (TaCore.Group2 s in g.Inner)
                {
                    bool open2 = true;
                    if (use2)
                    {
                        string gid = TaCore.GroupId(g.Label, s.Label);
                        open2 = !collapsed.Contains(gid);
                        listHost.Children.Add(Heading(use1 ? 1 : 0, s.Label, gid, s.Members.Select(r => r.Key).ToList(), open2));
                    }
                    if (!open2) continue;
                    foreach (TaRow row in s.Members) listHost.Children.Add(Row(row, (use1 ? 1 : 0) + (use2 ? 1 : 0)));
                }
            }
            if (Records.Count == 0) listHost.Children.Add(TaBuild.Text("No views of a kind this tab can tag in.", "MutedBrush"));
            else if (rows.Count == 0) listHost.Children.Add(TaBuild.Text("No views match the filters.", "MutedBrush"));
            Paint();
            PaintCarets();
            Count();
        }

        private Border Heading(int depth, string label, string gid, List<long> keys, bool isOpen)
        {
            var border = new Border { Padding = new Thickness(2 + depth * 16, 3, 4, 3), Margin = new Thickness(0, depth == 0 ? 2 : 0, 0, 0) };
            if (depth == 0) border.SetResourceReference(Border.BackgroundProperty, "HeaderRowBrush");
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            Button toggle = TaBuild.Toggle(isOpen ? "▾" : "▸");
            toggle.Click += (s, a) => TaUi.Safe(owner, "fold group", () =>
            {
                if (!collapsed.Remove(gid)) collapsed.Add(gid);
                Rebuild();
            });
            line.Children.Add(toggle);
            var box = new CheckBox { Margin = new Thickness(4, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            box.Click += (s, a) => TaUi.Safe(owner, "tick group", () =>
            {
                TaCore.ToggleGroup(Ticked, keys);
                Paint();
                Count();
                Changed();
            });
            line.Children.Add(box);
            groupBoxes.Add(Tuple.Create(box, keys));
            line.Children.Add(TaBuild.Text(label.Length > 0 ? label : TaCore.BlankLabel, depth == 0 ? "BlueBrush" : "OrangeBrush", 0, depth == 0));
            line.Children.Add(TaBuild.Text("  " + keys.Count, "MutedBrush", 11));
            border.Child = line;
            return border;
        }

        private Border Row(TaRow row, int depth)
        {
            long rowKey = row.Key;
            Border border = TaBuild.RowBorder();
            Grid grid = RowGrid();
            var box = new CheckBox { Margin = new Thickness(4 + depth * 16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Focusable = false };
            box.Click += (s, a) => TaUi.Safe(owner, "tick view", () =>
            {
                TaCore.ApplyTick(Ticked, selected, rowKey, box.IsChecked == true);
                Paint();
                Count();
                Changed();
            });
            TaBuild.Place(grid, box, 0);
            for (int i = 0; i < Data.Length; i++)
            {
                string value = row.Cell(Data[i]);
                TextBlock block = TaBuild.Text(value, Data[i] == "name" ? "TextBrush" : "MutedBrush");
                block.TextTrimming = TextTrimming.CharacterEllipsis;
                block.Margin = new Thickness(4, 0, 4, 0);
                block.ToolTip = value.Length > 0 ? value : null;
                TaBuild.Place(grid, block, i + 1);
            }
            border.Child = grid;
            border.MouseLeftButtonDown += (s, a) => TaUi.Safe(owner, "highlight view", () =>
            {
                anchor = TaCore.PickRows(selected, anchor, hasAnchor, rowKey, order, TaUi.ControlHeld(), TaUi.ShiftHeld(), out hasAnchor);
                Paint();
            });
            rowUi[rowKey] = Tuple.Create(border, box);
            return border;
        }

        private void Paint()
        {
            foreach (var entry in rowUi)
            {
                entry.Value.Item2.IsChecked = Ticked.Contains(entry.Key);
                TaBuild.Paint(entry.Value.Item1, selected.Contains(entry.Key));
            }
            foreach (var g in groupBoxes) g.Item1.IsChecked = g.Item2.Count > 0 && g.Item2.All(Ticked.Contains);
        }

        private void PaintCarets()
        {
            foreach (var entry in carets)
            {
                bool filtered = TaCore.IsFiltered(entry.Key, keywords, ticks);
                entry.Value.Content = filtered ? "▼" : "▾";
                entry.Value.SetResourceReference(Control.ForegroundProperty, filtered ? "OrangeBrush" : "MutedBrush");
            }
        }

        private void Count()
        {
            int shown = ShownRows().Count, total = BaseRows().Count;
            string text = shown == total ? total + " views" : shown + " of " + total + " views";
            if (Ticked.Count > 0) text += ", " + Ticked.Count + " ticked";
            countBlock.Text = text;
        }

        private void Relabel()
        {
            headerLabels["g1"].Text = Group1.Length > 0 ? Group1 : Headings["g1"];
            headerLabels["g2"].Text = Group2.Length > 0 ? Group2 : Headings["g2"];
        }

        private void ExpandAll()
        {
            collapsed = new HashSet<string>();
            Rebuild();
        }

        private void CollapseAll()
        {
            bool use1 = Group1.Length > 0, use2 = Group2.Length > 0;
            collapsed = TaCore.AllGroupIds(TaCore.GroupRows(ShownRows(), use1, use2), use1, use2);
            Rebuild();
        }

        private void TickAll()
        {
            Ticked.UnionWith(ShownRows().Select(r => r.Key));
            Paint();
            Count();
            Changed();
        }

        private void UntickAll()
        {
            Ticked.ExceptWith(ShownRows().Select(r => r.Key));
            Paint();
            Count();
            Changed();
        }

        private void ClearFilters()
        {
            keywords = new Dictionary<string, string>();
            ticks = new Dictionary<string, HashSet<string>>();
            loading = true;
            try
            {
                foreach (TextBox box in keywordBoxes.Values) box.Text = "";
            }
            finally
            {
                loading = false;
            }
            Rebuild();
        }

        /// <summary>Current view only, or the ticked views - from outside the table.</summary>
        public void SetMode(bool currentOnly)
        {
            if (currentOnly) currentRadio.IsChecked = true;
            else tickedRadio.IsChecked = true;
        }

        private void ModeChanged()
        {
            if (loading) return;
            ApplyMode();
            Changed();
        }

        private void ApplyMode()
        {
            bool greyed = UseActive();
            body.IsEnabled = !greyed;
            body.Opacity = greyed ? 0.45 : 1.0;
        }

        private void GroupChanged()
        {
            if (loading) return;
            Group1 = ComboValue(group1Combo);
            Group2 = ComboValue(group2Combo);
            ticks.Remove("g1");
            ticks.Remove("g2");
            collapsed = new HashSet<string>();
            Relabel();
            Rebuild();
            owner.Save();
        }

        private void Changed()
        {
            if (onChange != null) onChange();
        }

        public bool UseActive() { return currentRadio.IsChecked == true; }

        public List<TaViewRecord> TickedRecords() { return Records.Where(r => Ticked.Contains(r.Key)).ToList(); }

        public int TickedCount() { return Ticked.Count(byKey.ContainsKey); }
    }
}
