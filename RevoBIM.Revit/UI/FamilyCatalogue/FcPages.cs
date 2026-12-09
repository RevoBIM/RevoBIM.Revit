using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using RevoBIM.Tools.FamilyCatalogue;
using RevoBIM.Tools.FamilyHarvester;
using Shape = System.Windows.Shapes.Path;

// Shared with the RevoBIM Family Catalogue app (RevoBIM.Catalogue\ compiles this file too): no Revit references.
namespace RevoBIM.UI.FamilyCatalogue
{
    /// <summary>What the middle of the window is showing.</summary>
    public enum FcPage
    {
        /// <summary>The start page: every discipline as one large button.</summary>
        Home,
        /// <summary>A discipline: All Families, then its categories, as tiles or lines.</summary>
        Tiles,
        /// <summary>Families, as cards or rows.</summary>
        Families,
    }

    /// <summary>One tile of a discipline's page: All Families, a category, or its System Families folder.</summary>
    public sealed class FcTile
    {
        public string Label { get; set; }
        public string CountLabel { get; set; }
        public Geometry Icon { get; set; }
        public Brush IconBrush { get; set; }
        public double IconSize { get; set; }
        /// <summary>The tile's width in grid view.</summary>
        public double Size { get; set; }
        public FcScope Scope { get; set; }
        /// <summary>All Families: every family of the discipline, not its page of categories again.</summary>
        public bool Whole { get; set; }
    }

    // The pages of the catalogue window and what moves: the start page, a discipline's page, the library bar that folds
    // to a rail of symbols, the drawer of the selected family, and the size of the pictures.
    public sealed partial class FcBrowser
    {
        private const double RailWidth = 52;
        private const double DrawerWidth = 328;

        private bool home = true;
        /// <summary>A discipline opened through its All Families tile: its families, not its categories.</summary>
        private bool wholeDiscipline;
        private bool syncing;
        private bool sizing;
        private bool drawerOpen;
        private double leftWidth = 280;
        private FcPage shown = FcPage.Home;
        private readonly Dictionary<FrameworkElement, double> slideTo = new Dictionary<FrameworkElement, double>();

        public FcPage Page { get { return shown; } }

        private void WirePages()
        {
            if (settings.RowSize < FcSettings.RowMin || settings.RowSize > FcSettings.RowMax) settings.RowSize = 38;
            if (settings.CardSize < FcSettings.CardMin || settings.CardSize > FcSettings.CardMax) settings.CardSize = 170;

            var slider = Get<Slider>("slSize");
            slider.ValueChanged += (a, b) =>
            {
                if (sizing) return;
                if (settings.ListView) settings.RowSize = Math.Round(slider.Value);
                else settings.CardSize = Math.Round(slider.Value);
                ApplySize();
            };
            var tiles = Get<ListBox>("lstTiles");
            list.PreviewMouseWheel += OnWheel;
            tiles.PreviewMouseWheel += OnWheel;
            tiles.PreviewMouseLeftButtonUp += (a, e) =>
            {
                FcTile tile = null;
                for (var d = e.OriginalSource as DependencyObject; d != null && tile == null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
                    tile = (d as ListBoxItem)?.DataContext as FcTile;
                if (tile != null) Go(tile.Scope, false, tile.Whole);
            };

            Get<Button>("btnNavBack").Click += (a, b) => Back();
            Get<Button>("btnNavForward").Click += (a, b) => Forward();
            // the back and forward buttons on the side of a mouse, as in a browser
            Win.PreviewMouseDown += (a, e) =>
            {
                if (e.ChangedButton == MouseButton.XButton1) { Back(); e.Handled = true; }
                else if (e.ChangedButton == MouseButton.XButton2) { Forward(); e.Handled = true; }
            };
            Get<Button>("btnHomeAll").Click += (a, b) =>
            {
                if (library == null) OpenSettings();
                else Go(new FcScope(), false, false);
            };
            Get<Shape>("icoHomeAll").Data = FcIcons.Shape(FcIcons.All);

            Get<Button>("btnCollapse").Click += (a, b) => SetLeftCollapsed(true, true);
            var grip = Get<Thumb>("leftGrip");
            grip.DragDelta += (a, e) =>
            {
                if (settings.LeftCollapsed) return;
                var bar = Get<FrameworkElement>("leftBar");
                leftWidth = Math.Max(190, Math.Min(520, bar.ActualWidth + e.HorizontalChange));
                slideTo.Remove(bar);
                bar.BeginAnimation(FrameworkElement.WidthProperty, null);
                bar.Width = leftWidth;
            };
            // the library bar starts shut, every time: the pages have the room, and its rail of symbols opens it
            SetLeftCollapsed(true, false);
        }

        // ---- where the window is ----------------------------------------------------------------------

        private FcPage PageNow()
        {
            if (home) return FcPage.Home;
            return scope.Discipline != null && scope.Category == null && scope.System == null && !wholeDiscipline ? FcPage.Tiles : FcPage.Families;
        }

        private bool IsDefault(FcLibrary lib) { return ReferenceEquals(lib, settings.Default()); }

        /// <summary>
        /// The tree line that stands for where the window is, when there is one. A start page is the Home line for the
        /// default library and the library's own heading for any other.
        /// </summary>
        private bool IsHere(FcNode n)
        {
            if (home) return n.IsHome && (n.IsTop ? IsDefault(library) : ReferenceEquals(n.Library, library) && !IsDefault(library));
            return !n.IsHome && n.Branch.Scope.Id() == scope.Id();
        }

        private void Go(FcScope to, bool toHome, bool whole)
        {
            Travel(() =>
            {
                home = toHome;
                wholeDiscipline = whole && !toHome;
                scope = toHome || to == null ? new FcScope() : to;
                list.UnselectAll();
                SyncTree();
                ApplyFilter();
            });
        }

        /// <summary>Home: the start page of the default library, from wherever the window is.</summary>
        private void GoHome()
        {
            FcLibrary first = settings.Default();
            if (first != null && !ReferenceEquals(first, library)) Travel(() => OpenLibrary(first));
            else Go(null, true, false);
        }

        // ---- back and forward, as in a browser ----------------------------------------------------------

        /// <summary>A page the window was on: which library, where in it, and what was being searched for.</summary>
        private sealed class FcPlace
        {
            public FcLibrary Library;
            public bool Home;
            public bool Whole;
            public FcScope Scope;
            public string Search;

            public bool Same(FcPlace o)
            {
                return ReferenceEquals(Library, o.Library) && Home == o.Home && Whole == o.Whole && Scope.Id() == o.Scope.Id() && Search == o.Search;
            }
        }

        private readonly List<FcPlace> past = new List<FcPlace>();
        private readonly List<FcPlace> ahead = new List<FcPlace>();
        private bool restoring;
        private bool searching;

        private FcPlace Here(string search = null)
        {
            return new FcPlace
            {
                Library = library, Home = home, Whole = wholeDiscipline, Search = search ?? tbSearch.Text,
                Scope = new FcScope { Group = scope.Group, Discipline = scope.Discipline, System = scope.System, Category = scope.Category },
            };
        }

        /// <summary>A move to another page: where the window was is kept for Back, and what was ahead is dropped.</summary>
        private void Travel(Action move)
        {
            FcPlace from = Here();
            move();
            if (!restoring && !Here().Same(from))
            {
                past.Add(from);
                if (past.Count > 200) past.RemoveAt(0);
                ahead.Clear();
            }
            UpdateNav();
        }

        /// <summary>A search is a page too: Back from its results returns to the page it was typed on.</summary>
        private void SearchChanged(bool any)
        {
            if (!restoring && any && !searching)
            {
                past.Add(Here(""));
                ahead.Clear();
                UpdateNav();
            }
            searching = any;
        }

        private void UpdateNav()
        {
            FcPlace now = Here();
            past.RemoveAll(p => !settings.Libraries.Contains(p.Library) && p.Library != null);
            ahead.RemoveAll(p => !settings.Libraries.Contains(p.Library) && p.Library != null);
            Get<Button>("btnNavBack").IsEnabled = past.Any(p => !p.Same(now));
            Get<Button>("btnNavForward").IsEnabled = ahead.Any(p => !p.Same(now));
        }

        /// <summary>The page before this one, as a browser's back button.</summary>
        private void Back() { Step(past, ahead); }

        private void Forward() { Step(ahead, past); }

        private void Step(List<FcPlace> from, List<FcPlace> onto)
        {
            FcPlace now = Here();
            FcPlace to = null;
            while (from.Count > 0 && to == null)
            {
                FcPlace last = from[from.Count - 1];
                from.RemoveAt(from.Count - 1);
                // a page that is where the window already is (a search typed and cleared again) is no step back
                if (!last.Same(now) && (last.Library == null || settings.Libraries.Contains(last.Library))) to = last;
            }
            if (to != null)
            {
                onto.Add(now);
                restoring = true;
                try
                {
                    if (!ReferenceEquals(to.Library, library)) OpenLibrary(to.Library);
                    home = to.Home;
                    wholeDiscipline = to.Whole;
                    scope = to.Scope;
                    if (tbSearch.Text != to.Search) tbSearch.Text = to.Search;
                    searchTimer.Stop();
                    list.UnselectAll();
                    SyncTree();
                    ApplyFilter();
                }
                finally
                {
                    restoring = false;
                }
            }
            UpdateNav();
        }
        private void SyncTree()
        {
            syncing = true;
            try
            {
                FcNode pick = null;
                Walk(nodes, n => { if (pick == null && IsHere(n)) pick = n; });
                Walk(nodes, n => { if (!ReferenceEquals(n, pick) && n.IsSelected) n.IsSelected = false; });
                if (pick != null)
                {
                    for (FcNode up = pick.Parent; up != null; up = up.Parent) up.IsExpanded = true;
                    pick.IsSelected = true;
                }
            }
            finally
            {
                syncing = false;
            }
        }

        /// <summary>The one group every family shown is in, so a discipline opened from the start page lands on its tree line; null when there are several.</summary>
        private string OnlyGroup()
        {
            List<string> groups = Visible().Select(FcCore.GroupOf).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
            return groups.Count == 1 ? groups[0] : null;
        }

        private List<KeyValuePair<string, int>> DisciplinesShown()
        {
            return Visible().GroupBy(f => FcCore.DisciplineOf(f), StringComparer.OrdinalIgnoreCase)
                            .OrderBy(g => FcTree.DisciplineRank(g.Key)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                            .Select(g => new KeyValuePair<string, int>(g.Key, g.Count())).ToList();
        }

        private static string Families(int n) { return n + (n == 1 ? " family" : " families"); }

        // ---- the pages --------------------------------------------------------------------------------

        private void ShowPage(FcPage page, FcScope look, List<FamilyRecord> inScope)
        {
            shown = page;
            Get<FrameworkElement>("pnlHome").Visibility = page == FcPage.Home ? Visibility.Visible : Visibility.Collapsed;
            Get<FrameworkElement>("pnlCrumb").Visibility = page == FcPage.Home ? Visibility.Collapsed : Visibility.Visible;
            Get<FrameworkElement>("lstTiles").Visibility = page == FcPage.Tiles ? Visibility.Visible : Visibility.Collapsed;
            list.Visibility = page == FcPage.Families ? Visibility.Visible : Visibility.Collapsed;
            // sort and size belong to a page of families; the other pages stay clean
            Get<FrameworkElement>("pnlSortSize").Visibility = page == FcPage.Families ? Visibility.Visible : Visibility.Collapsed;

            if (page == FcPage.Home) BuildHome();
            else
            {
                string data = FcIcons.All;
                string brush = "bBlue";
                if (look.Discipline != null)
                {
                    KeyValuePair<string, string> icon = FcIcons.Discipline(look.Discipline);
                    brush = icon.Value;
                    data = look.Category != null ? FcIcons.Category(look.Category) : look.System == true ? FcIcons.Folder : icon.Key;
                }
                else if (look.Group != null)
                {
                    data = FcIcons.Group;
                    brush = "bMuted";
                }
                var ico = Get<Shape>("icoPath");
                ico.Data = FcIcons.Shape(data);
                ico.Fill = FcTheme.Brush(Win, brush);
                // families in no group have no heading in the tree, so "Ungrouped" does not lead their path either
                string path = look.Path();
                string lead = FcCore.Ungrouped + "  /  ";
                if (path.StartsWith(lead, StringComparison.Ordinal)) path = path.Substring(lead.Length);
                Get<TextBlock>("tbPath").Text = path + (wholeDiscipline && page == FcPage.Families ? "  /  All Families" : "");
                if (page == FcPage.Tiles) BuildTiles(inScope);
            }
            BuildRail();
        }

        private void BuildHome()
        {
            List<KeyValuePair<string, int>> disciplines = DisciplinesShown();
            int total = disciplines.Sum(d => d.Value);
            string when = "";
            DateTime harvested;
            if (DateTime.TryParse(manifest.HarvestedOn, null, System.Globalization.DateTimeStyles.RoundtripKind, out harvested))
                when = "   ·   updated " + harvested.ToLocalTime().ToString("d MMM yyyy");
            // the library's own name and logo head its start page
            Get<TextBlock>("tbHomeTitle").Text = library?.Name ?? "Family Library";
            var desc = Get<TextBlock>("tbHomeDesc");
            desc.Text = library?.Description ?? "";
            desc.Visibility = desc.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            var logo = Get<Image>("imgHomeLogo");
            logo.Source = LogoOf(library);
            logo.Visibility = logo.Source == null ? Visibility.Collapsed : Visibility.Visible;
            Get<TextBlock>("tbHomeSub").Text = problem ?? (total == 0 ? "Nothing has been published into this library yet."
                : Families(total) + "   ·   " + disciplines.Count + (disciplines.Count == 1 ? " discipline" : " disciplines") + when
                  + (host.Manage ? "" : "\nPick a discipline, or search for a family by name, category or tag."));
            var all = Get<Button>("btnHomeAll");
            all.Visibility = total > 0 || library == null ? Visibility.Visible : Visibility.Collapsed;
            Get<TextBlock>("tbHomeAll").Text = library == null ? "Add a library..." : "Browse all " + Families(total);

            var panel = Get<UniformGrid>("homeTiles");
            panel.Children.Clear();
            Color plate = (FcTheme.Brush(Win, "bTile") as SolidColorBrush)?.Color ?? Colors.Gray;
            string group = OnlyGroup();
            foreach (KeyValuePair<string, int> d in disciplines)
            {
                KeyValuePair<string, string> icon = FcIcons.Discipline(d.Key);
                Brush colour = FcTheme.Brush(Win, icon.Value);
                Color c = (colour as SolidColorBrush)?.Color ?? Colors.Gray;

                // the plate takes a little of the discipline's colour towards the bottom
                var back = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
                back.GradientStops.Add(new GradientStop(FcIcons.Mix(plate, Colors.White, 0.05), 0));
                back.GradientStops.Add(new GradientStop(plate, 0.45));
                back.GradientStops.Add(new GradientStop(FcIcons.Mix(plate, c, 0.22), 1));
                back.Freeze();

                var body = new Grid();
                body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                FrameworkElement symbol = FcIcons.Shiny(icon.Key, colour, 150);
                symbol.Margin = new Thickness(0, 20, 0, 6);
                body.Children.Add(symbol);
                var name = new TextBlock
                {
                    Text = d.Key, FontSize = 20, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(14, 4, 14, 0), VerticalAlignment = VerticalAlignment.Center, Height = 56,
                };
                Grid.SetRow(name, 1);
                body.Children.Add(name);
                var count = new Border
                {
                    CornerRadius = new CornerRadius(11), Padding = new Thickness(13, 3, 13, 4), HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 22), Background = new SolidColorBrush(Color.FromArgb(46, c.R, c.G, c.B)),
                    Child = new TextBlock { Text = Families(d.Value), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = colour },
                };
                Grid.SetRow(count, 2);
                body.Children.Add(count);

                string disc = d.Key;
                var button = new Button
                {
                    Style = (Style)Win.FindResource("HomeTile"), Width = 236, Height = 312, Margin = new Thickness(16, 16, 16, 30),
                    Background = back, BorderBrush = colour, RenderTransform = new TranslateTransform(), Content = body,
                    ToolTip = disc + ": " + Families(d.Value),
                };
                button.Click += (a, b) => Go(new FcScope { Group = group, Discipline = disc }, false, false);
                // the buttons stay in one row: each shrinks, whole, to the share of the width it is given
                panel.Children.Add(new Viewbox { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Child = button });
            }
        }

        private void BuildTiles(List<FamilyRecord> inScope)
        {
            bool rows = settings.ListView;
            double size = rows ? 0 : Math.Max(120, settings.CardSize);
            double iconSize = rows ? Math.Max(16, Math.Min(56, settings.RowSize * 0.7)) : Math.Round(size * 0.34);
            Brush colour = FcTheme.Brush(Win, FcIcons.Discipline(scope.Discipline).Value);
            StringComparer cmp = StringComparer.OrdinalIgnoreCase;
            Func<string, string, int, FcScope, bool, Brush, FcTile> tile = (label, data, n, where, whole, brush) => new FcTile
            {
                Label = label, CountLabel = Families(n), Icon = FcIcons.Shape(data), IconBrush = brush, IconSize = iconSize,
                Size = rows ? double.NaN : size, Scope = where, Whole = whole,
            };

            var tiles = new List<FcTile>
            {
                tile("All Families", FcIcons.All, inScope.Count, new FcScope { Group = scope.Group, Discipline = scope.Discipline }, true, FcTheme.Brush(Win, "bBlue")),
            };
            foreach (IGrouping<string, FamilyRecord> c in inScope.Where(f => !f.SystemFamily).GroupBy(f => FcCore.CategoryOf(f), cmp).OrderBy(g => g.Key, cmp))
                tiles.Add(tile(c.Key, FcIcons.Category(c.Key), c.Count(),
                               new FcScope { Group = scope.Group, Discipline = scope.Discipline, System = false, Category = c.Key }, false, colour));
            int system = inScope.Count(f => f.SystemFamily);
            if (system > 0)
                tiles.Add(tile(PathRules.SystemFolder, FcIcons.Folder, system,
                               new FcScope { Group = scope.Group, Discipline = scope.Discipline, System = true }, false, FcTheme.Brush(Win, "bMuted")));

            Get<ListBox>("lstTiles").ItemsSource = tiles;
            int categories = tiles.Count - 1 - (system > 0 ? 1 : 0);
            Get<TextBlock>("tbCount").Text = categories + (categories == 1 ? " category" : " categories") + "   ·   " + Families(inScope.Count);
        }

        /// <summary>The folded library bar: unfold, Home, All families, then each discipline as a square symbol.</summary>
        private void BuildRail()
        {
            var rail = Get<StackPanel>("railItems");
            rail.Children.Clear();
            if (!settings.LeftCollapsed) return;
            Brush none = Brushes.Transparent;
            Brush on = FcTheme.Brush(Win, "bBlue");

            var open = new Button
            {
                Style = (Style)Win.FindResource("RailBtn"), BorderBrush = none, ToolTip = "Unfold the library bar",
                Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12 },
            };
            open.Click += (a, b) => SetLeftCollapsed(false, true);
            rail.Children.Add(open);
            rail.Children.Add(new Border { Height = 1, Margin = new Thickness(4, 5, 4, 5), Background = FcTheme.Brush(Win, "bEdge") });

            Action<string, string, string, bool, Action> add = (data, brush, tip, current, run) =>
            {
                var b = new Button
                {
                    Style = (Style)Win.FindResource("RailBtn"), BorderBrush = current ? on : none, ToolTip = tip,
                    Content = FcIcons.Flat(data, FcTheme.Brush(Win, brush), 19),
                };
                b.Click += (x, y) => run();
                rail.Children.Add(b);
            };
            bool everything = !home && scope.Group == null && scope.Discipline == null;
            add(FcIcons.Home, "bOrange", "Home", home && IsDefault(library), GoHome);
            add(FcIcons.All, "bBlue", "All families", everything, () => Go(new FcScope(), false, false));
            string group = OnlyGroup();
            foreach (KeyValuePair<string, int> d in DisciplinesShown())
            {
                string disc = d.Key;
                KeyValuePair<string, string> icon = FcIcons.Discipline(disc);
                bool current = !home && string.Equals(scope.Discipline, disc, StringComparison.OrdinalIgnoreCase);
                add(icon.Key, icon.Value, disc + ": " + Families(d.Value), current, () => Go(new FcScope { Group = group, Discipline = disc }, false, false));
            }

            // the other libraries, each by its logo
            List<FcLibrary> others = settings.Libraries.Where(l => !ReferenceEquals(l, library)).ToList();
            if (others.Count > 0) rail.Children.Add(new Border { Height = 1, Margin = new Thickness(4, 5, 4, 5), Background = FcTheme.Brush(Win, "bEdge") });
            foreach (FcLibrary lib in others)
            {
                FcLibrary other = lib;
                ImageSource picture = LogoOf(other);
                var b = new Button
                {
                    Style = (Style)Win.FindResource("RailBtn"), BorderBrush = none, ToolTip = "Open the library " + other.Name,
                    Content = picture != null ? (object)new Image { Source = picture, Width = 24, Height = 24, Stretch = Stretch.Uniform }
                                              : FcIcons.Flat(FcIcons.Library, FcTheme.Brush(Win, "bMuted"), 19),
                };
                b.Click += (x, y) => Travel(() => OpenLibrary(other));
                rail.Children.Add(b);
            }
        }

        // ---- what slides ------------------------------------------------------------------------------

        /// <summary>A width eased to its new value; set outright where nothing should move (the app's own snapshot).</summary>
        private void Slide(FrameworkElement element, double to, bool animate, Action done)
        {
            slideTo[element] = to;
            if (!animate || settings.Transient || !element.IsLoaded)
            {
                element.BeginAnimation(FrameworkElement.WidthProperty, null);
                element.Width = to;
                done?.Invoke();
                return;
            }
            double from = element.ActualWidth;
            var move = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(230)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            move.Completed += (a, b) =>
            {
                double target;
                if (!slideTo.TryGetValue(element, out target) || target != to) return; // overtaken by a later move
                element.BeginAnimation(FrameworkElement.WidthProperty, null);
                element.Width = to;
                done?.Invoke();
            };
            element.BeginAnimation(FrameworkElement.WidthProperty, move);
        }

        private void SetDrawer(bool open)
        {
            if (open == drawerOpen) return;
            drawerOpen = open;
            Slide(Get<FrameworkElement>("drawer"), open ? DrawerWidth : 0, true, null);
        }

        private void SetLeftCollapsed(bool collapsed, bool animate)
        {
            settings.LeftCollapsed = collapsed;
            var bar = Get<FrameworkElement>("leftBar");
            var full = Get<FrameworkElement>("pnlLeftFull");
            var rail = Get<FrameworkElement>("pnlRail");
            Get<FrameworkElement>("leftGrip").IsEnabled = !collapsed;
            if (collapsed)
            {
                // the tree stays while the bar closes over it; the rail is there when it has
                Slide(bar, RailWidth, animate, () =>
                {
                    if (!settings.LeftCollapsed) return;
                    full.Visibility = Visibility.Collapsed;
                    rail.Visibility = Visibility.Visible;
                });
                BuildRail();
            }
            else
            {
                rail.Visibility = Visibility.Collapsed;
                full.Visibility = Visibility.Visible;
                Slide(bar, leftWidth, animate, null);
            }
        }

        // ---- the size of the pictures -----------------------------------------------------------------

        /// <summary>Grid view and list view each keep their own size; the slider shows the one in use.</summary>
        private void ApplySize()
        {
            bool rows = settings.ListView;
            list.Tag = rows ? settings.RowSize : settings.CardSize;
            var slider = Get<Slider>("slSize");
            sizing = true;
            try
            {
                slider.Minimum = rows ? FcSettings.RowMin : FcSettings.CardMin;
                slider.Maximum = rows ? FcSettings.RowMax : FcSettings.CardMax;
                slider.Value = rows ? settings.RowSize : settings.CardSize;
            }
            finally
            {
                sizing = false;
            }
            if (shown == FcPage.Tiles && manifest != null) BuildTiles(Visible().Where(scope.Holds).ToList());
        }

        /// <summary>
        /// Ctrl + wheel: one step larger or smaller. Smaller than the smallest card goes into the list at its largest row,
        /// and the rows shrink from there; larger than the largest row comes back to the smallest card.
        /// </summary>
        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            e.Handled = true;
            Resize(e.Delta > 0 ? 1 : -1);
        }

        private void Resize(int by)
        {
            if (!settings.ListView)
            {
                double next = settings.CardSize + by * FcSettings.CardStep;
                if (next < FcSettings.CardMin && settings.CardSize <= FcSettings.CardMin)
                {
                    settings.ListView = true;
                    settings.RowSize = FcSettings.RowMax;
                    ApplyView();
                    return;
                }
                settings.CardSize = Math.Max(FcSettings.CardMin, Math.Min(FcSettings.CardMax, next));
            }
            else
            {
                double next = settings.RowSize + by * FcSettings.RowStep;
                if (next > FcSettings.RowMax && settings.RowSize >= FcSettings.RowMax)
                {
                    settings.ListView = false;
                    settings.CardSize = FcSettings.CardMin;
                    ApplyView();
                    return;
                }
                settings.RowSize = Math.Max(FcSettings.RowMin, Math.Min(FcSettings.RowMax, next));
            }
            ApplySize();
        }

        // ---- for the app's snapshot check ---------------------------------------------------------------

        public void ShowHome() { Go(null, true, false); }
        public void ShowAllFamilies() { Go(new FcScope(), false, false); }
        public void ShowDiscipline(string discipline) { Go(new FcScope { Group = OnlyGroup(), Discipline = discipline }, false, false); }
        public void FoldLibraryBar(bool folded) { SetLeftCollapsed(folded, false); }
        public void WheelSteps(int by) { for (int i = 0; i < Math.Abs(by); i++) Resize(Math.Sign(by)); }
    }
}
