using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using RevoBIM.Tools.FabConvert;
using Binding = System.Windows.Data.Binding;
using ComboBox = System.Windows.Controls.ComboBox;
using ListView = System.Windows.Controls.ListView;
using MessageBox = System.Windows.MessageBox;
using TextBox = System.Windows.Controls.TextBox;
using TreeView = System.Windows.Controls.TreeView;

namespace RevoBIM.UI.FabConvert
{
    /// <summary>What the window asks of Revit. FcvController answers in the add-in; a stand-in does in tests.</summary>
    public interface IFcvHost
    {
        string RulesPath { get; }
        string MatchesPath { get; }
        void Read(string scope, bool ducts, bool pipes, bool perSystem);
        void Preflight(FcvGraph g, FcvRules rules, double nearMm);
        void Run(FcvGraph g, FcvRules rules, bool trial, double nearMm);
        void Find(FcvGraph g, double nearMm);
        void Connect(List<FcvDisconnect> rows, bool test);
        void Show(List<long> ids);
        void ShowAt(FcvDisconnect d);
        void Images(List<FcvButton> buttons);
    }

    /// <summary>
    /// FAB Convert's window: the fabrication services and parts on the left, the node graph in the middle, and below it the
    /// preflight, results, disconnects and DW/144 tabs. No Revit API in this file: everything goes through IFcvHost.
    /// </summary>
    public sealed class FcvWindow : Window
    {
        private readonly FcvSkin _k;
        private readonly IFcvHost _host;
        private readonly FcvCanvas _canvas;
        private readonly FcvRules _rules = new FcvRules();
        private readonly ComboBox _scope, _group;
        private readonly CheckBox _ducts, _pipes;
        private readonly TextBox _search, _near;
        private readonly TreeView _tree;
        private readonly TextBlock _status, _where, _summary;
        private readonly ListView _check, _results, _gaps, _dw;
        private readonly List<RadioButton> _tabs = new List<RadioButton>();
        private readonly List<FrameworkElement> _pages = new List<FrameworkElement>();
        private readonly List<Button> _actions = new List<Button>();
        private readonly DispatcherTimer _typing;
        private List<FcvDisconnect> _found = new List<FcvDisconnect>();
        private string _trialFor;      // the matches the last trial run was made with
        private FcvRunResult _last;

        public readonly Border LogoHost;
        public static readonly string[] Scopes = { "Current view", "Whole project", "Selection" };

        public FcvWindow(IFcvHost host, bool dark, string version, ImageSource icon)
        {
            _host = host;
            _k = new FcvSkin(dark);
            _rules.Load(host.RulesPath);
            Title = "RevoBIM FAB Convert";
            Width = Math.Min(1420, SystemParameters.WorkArea.Width - 40);
            Height = Math.Min(900, SystemParameters.WorkArea.Height - 40);
            MinWidth = 900;
            MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12.5;
            Background = _k.Bg;
            Foreground = _k.Text;
            ShowInTaskbar = false;
            Resources = Styles();

            var root = new DockPanel();
            Content = root;

            // header
            LogoHost = new Border { Background = Brushes.Transparent, Margin = new Thickness(0, 0, 10, 0), Cursor = Cursors.Hand, Child = new Image { Width = 34, Height = 34, Source = icon } };
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(Text("FAB Convert", 16, true));
            titles.Children.Add(Text("Match design systems and fittings to fabrication parts, check them, try it, then convert.", 12, false, _k.Sub));
            root.Children.Add(Dock_(Bar(Line(LogoHost, titles, Text("v" + version, 12, false, _k.Sub))), Dock.Top));

            // toolbar
            var tools = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            _scope = Combo(130, Scopes);
            _group = Combo(196, "One node per system type", "One node per system");
            _ducts = new CheckBox { Content = "Ducts", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            _pipes = new CheckBox { Content = "Pipes", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            Label(tools, "Look in");
            tools.Children.Add(_scope);
            tools.Children.Add(_ducts);
            tools.Children.Add(_pipes);
            tools.Children.Add(_group);
            tools.Children.Add(Act("Read", true, () => Read()));
            tools.Children.Add(Gap());
            tools.Children.Add(Act("Auto match", false, AutoMatch, "Fill in the matches that are clear from the names, shapes and DW/144 class. Yours are left alone."));
            tools.Children.Add(Act("Arrange", false, () => { _canvas.Arrange(); _canvas.Fit(); }));
            tools.Children.Add(Act("Fit", false, () => _canvas.Fit()));
            tools.Children.Add(Act("Clear", false, ClearMatches, "Remove every match"));
            tools.Children.Add(Gap());
            tools.Children.Add(Act("Load matches...", false, LoadFile, "Matches are kept by name, so a file works in any project with the same fabrication configuration"));
            tools.Children.Add(Act("Save matches...", false, SaveFile));
            root.Children.Add(Dock_(new Border { Child = tools, Padding = new Thickness(12, 8, 12, 4) }, Dock.Top));

            // footer
            var run = new StackPanel { Orientation = Orientation.Horizontal };
            run.Children.Add(Act("1  Preflight", false, Preflight, "Check every system before converting. Changes nothing."));
            run.Children.Add(Act("2  Trial run", false, () => Run(true), "Convert for real, note what happened, then undo it all"));
            run.Children.Add(Act("3  Convert", true, () => Run(false), "Convert the matched systems. One undo step in Revit."));
            _status = Text("", 12, false, _k.Sub);
            _status.TextWrapping = TextWrapping.Wrap;
            _status.Margin = new Thickness(0, 0, 16, 0);
            root.Children.Add(Dock_(Bar(Line(null, _status, run)), Dock.Bottom));

            // middle
            var grid = new Grid { Margin = new Thickness(12, 4, 12, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270), MinWidth = 160 });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 300 });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 160 });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(6) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 120 });
            root.Children.Add(grid);

            _search = new TextBox { Margin = new Thickness(8, 4, 8, 6), ToolTip = "Search services and parts" };
            _typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _typing.Tick += (s, e) => { _typing.Stop(); FillTree(); };
            _search.TextChanged += (s, e) => { _typing.Stop(); _typing.Start(); };
            _tree = new TreeView { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = _k.Text };
            _tree.MouseDoubleClick += (s, e) => { object o = Picked(); if (o != null) { _canvas.Add(o, null); e.Handled = true; } };
            Point down = new Point();
            _tree.PreviewMouseLeftButtonDown += (s, e) => down = e.GetPosition(_tree);
            _tree.PreviewMouseMove += (s, e) =>
            {
                if (e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(_tree) - down).Length < 6 || !(e.OriginalSource is TextBlock)) return;
                object o = Picked();
                if (o != null) DragDrop.DoDragDrop(_tree, new DataObject("RevoBIM.FabConvert", o), DragDropEffects.Copy);
            };
            var lib = new DockPanel();
            TextBlock head = Text("Fabrication services and parts", 12.5, true);
            head.Margin = new Thickness(8, 8, 8, 2);
            lib.Children.Add(Dock_(head, Dock.Top));
            lib.Children.Add(Dock_(_search, Dock.Top));
            TextBlock tip = Text("Drag one on to the canvas, or double-click it.", 11, false, _k.Sub);
            tip.Margin = new Thickness(8, 4, 8, 6);
            tip.TextWrapping = TextWrapping.Wrap;
            lib.Children.Add(Dock_(tip, Dock.Bottom));
            lib.Children.Add(_tree);
            Put(grid, Frame(lib), 0, 0);

            _canvas = new FcvCanvas(_k);
            _canvas.ClassText = s => { string c = _rules.ClassFor(s.PressurePa, s.MaxVelocity); return c == "" ? "" : ": " + c; };
            _canvas.SayEmpty("Choose where to look and press Read. Each design system becomes a node here, with a dot for every fitting type to join to a fabrication part.");
            _canvas.Message += Say;
            _canvas.Changed += Save;
            _canvas.NeedImages += b => _host.Images(b);
            _canvas.ShowIds += ids => _host.Show(ids);
            Put(grid, Frame(_canvas), 0, 2);
            Put(grid, new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent }, 0, 1);
            var across = new GridSplitter { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, Background = Brushes.Transparent };
            Grid.SetColumnSpan(across, 3);
            Put(grid, across, 1, 0);

            // tabs
            var strip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 6, 8, 0) };
            var pages = new Grid();
            _check = List(ShowIssue, Col("", "Level", 78, "LevelCell"), Col("Check", "Check", 160), Col("System", "System", 150), Col("Items", "CountText", 50), Col("What was found", "Detail", 520), Col("What to do", "Fix", 380));
            _results = List(ShowResult, Col("System", "System", 170), Col("Service", "Service", 200), Col("Outcome", "Outcome", 130), Col("Asked", "Asked", 60), Col("Converted", "Converted", 76), Col("Left", "Left", 50), Col("Parts made", "Parts", 80), Col("Detail", "Detail", 560));
            _gaps = List(ShowGap, Col("Side", "Side", 82), Col("Level", "Where", 110), Col("From", "From", 220), Col("To", "To", 220), Col("Gap", "Gap", 74), Col("Why", "Why", 200), Col("Connect by", "Way", 210, "WayCell"), Col("Result", "Status", 330));
            _dw = List(null, Col("Use", "On", 44, "OnCell"), Col("DW/144 limit", "Title", 330), Col("Value", "ValueText", 90, "ValueCell"), Col("", "Unit", 50), Col("What it does", "Use", 330));
            _summary = Text("Press Preflight to check the systems.", 12, false, _k.Sub);
            Page(strip, pages, "Preflight", Stack(_summary, _check));
            _where = Text("Nothing has been run yet.", 12, false, _k.Sub);
            Page(strip, pages, "Results", Stack(_where, _results));
            _near = new TextBox { Text = "500", Width = 56 };
            var gapTools = new WrapPanel();
            gapTools.Children.Add(Act("Find disconnects", false, () => { Say("Looking for open ends..."); _host.Find(_canvas.Graph, Near()); }, "Design and fabrication, in the same place the model was read from"));
            Label(gapTools, "Search within (mm)");
            gapTools.Children.Add(_near);
            gapTools.Children.Add(Gap());
            gapTools.Children.Add(Act("Test ways", false, () => Connect(true), "Try the chosen way on the selected rows (or all), then undo it"));
            gapTools.Children.Add(Act("Connect", true, () => Connect(false), "Join the selected rows (or all that can be) the chosen way. One undo step."));
            Page(strip, pages, "Disconnects", Stack(gapTools, _gaps));
            TextBlock source = Text(FcvRules.Source, 12, false, _k.Warn);
            source.TextWrapping = TextWrapping.Wrap;
            Page(strip, pages, "DW/144", Stack(source, _dw));
            _dw.ItemsSource = _rules.All;
            var bottom = new DockPanel();
            bottom.Children.Add(Dock_(strip, Dock.Top));
            bottom.Children.Add(pages);
            Border lower = Frame(bottom);
            Grid.SetColumnSpan(lower, 3);
            Put(grid, lower, 2, 0);
            Tab(0);

            Closing += (s, e) => { Save(); _rules.Save(_host.RulesPath); };
            SizeChanged += (s, e) => { if (!_fitted && _canvas.ActualWidth > 50) { _fitted = true; _canvas.Fit(); } };
            Say("Choose where to look and press Read.");
        }

        private bool _fitted;

        // ------------------------------------------------------------------ building blocks

        private TextBlock Text(string t, double size, bool bold, Brush b = null)
        {
            return new TextBlock { Text = t, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = b ?? _k.Text, VerticalAlignment = VerticalAlignment.Center };
        }

        private static T Dock_<T>(T e, Dock d) where T : UIElement { DockPanel.SetDock(e, d); return e; }

        private static DockPanel Line(UIElement left, UIElement middle, UIElement right)
        {
            var d = new DockPanel();
            if (left != null) d.Children.Add(Dock_(left, Dock.Left));
            if (right != null) d.Children.Add(Dock_(right, Dock.Right));
            d.Children.Add(middle);
            return d;
        }

        private static UIElement Stack(UIElement top, UIElement body)
        {
            var d = new DockPanel { Margin = new Thickness(8, 6, 8, 8) };
            ((FrameworkElement)top).Margin = new Thickness(0, 0, 0, 6);
            d.Children.Add(Dock_(top, Dock.Top));
            d.Children.Add(body);
            return d;
        }

        private Border Bar(UIElement child) { return new Border { Background = _k.Bar, Padding = new Thickness(12, 8, 12, 8), Child = child }; }
        private Border Frame(UIElement child) { return new Border { Background = _k.Card, BorderBrush = _k.Line, BorderThickness = new Thickness(1), Child = child }; }
        private static void Put(Grid g, UIElement e, int row, int col) { Grid.SetRow(e, row); Grid.SetColumn(e, col); g.Children.Add(e); }
        private static UIElement Gap() { return new Border { Width = 16 }; }

        private void Label(Panel into, string text)
        {
            TextBlock t = Text(text, 12.5, false, _k.Sub);
            t.Margin = new Thickness(0, 0, 8, 0);
            into.Children.Add(t);
        }

        private static ComboBox Combo(double width, params string[] items)
        {
            var c = new ComboBox { Width = width, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            foreach (string i in items) c.Items.Add(i);
            c.SelectedIndex = 0;
            return c;
        }

        private Button Act(string text, bool primary, Action go, string tip = null)
        {
            var b = new Button { Content = text, Margin = new Thickness(0, 2, 8, 2), ToolTip = tip };
            if (primary) { b.Background = _k.Accent; b.Foreground = Brushes.White; b.BorderBrush = _k.Accent; }
            b.Click += (s, e) => go();
            _actions.Add(b);
            return b;
        }

        private void Page(Panel strip, Grid pages, string title, UIElement page)
        {
            int n = _pages.Count;
            var t = new RadioButton { Content = title, GroupName = "fcv", Style = (Style)Resources["Tab"] };
            t.Checked += (s, e) => Tab(n);
            strip.Children.Add(t);
            _tabs.Add(t);
            var f = (FrameworkElement)page;
            _pages.Add(f);
            pages.Children.Add(f);
        }

        public void Tab(int n)
        {
            for (int i = 0; i < _pages.Count; i++) _pages[i].Visibility = i == n ? Visibility.Visible : Visibility.Collapsed;
            if (_tabs[n].IsChecked != true) _tabs[n].IsChecked = true;
        }

        private GridViewColumn Col(string head, string path, double width, string template = null)
        {
            var c = new GridViewColumn { Header = head, Width = width };
            if (template != null) { c.CellTemplate = (DataTemplate)Resources[template]; return c; }
            var f = new FrameworkElementFactory(typeof(TextBlock));
            f.SetBinding(TextBlock.TextProperty, new Binding(path) { Mode = BindingMode.OneWay });
            f.SetBinding(ToolTipProperty, new Binding(path) { Mode = BindingMode.OneWay });
            f.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            c.CellTemplate = new DataTemplate { VisualTree = f };
            return c;
        }

        private static ListView List(Action<object> open, params GridViewColumn[] cols)
        {
            var g = new GridView();
            foreach (GridViewColumn c in cols) g.Columns.Add(c);
            var l = new ListView { View = g, SelectionMode = SelectionMode.Extended };
            if (open != null) l.MouseDoubleClick += (s, e) => { if (l.SelectedItem != null) open(l.SelectedItem); };
            return l;
        }

        // ------------------------------------------------------------------ the list of parts

        private object Picked()
        {
            var i = _tree.SelectedItem as TreeViewItem;
            return i == null || !(i.Tag is FcvService || i.Tag is FcvButton) ? null : i.Tag;
        }

        private void FillTree()
        {
            string[] want = _search.Text.Trim().ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            _tree.Items.Clear();
            foreach (FcvService v in _canvas.Graph.Model.Services)
            {
                List<FcvButton> hit = v.Buttons.Where(b => want.All(w => (v.Name + " " + b.PaletteName + " " + b.Name + " " + FcvText.Kind(b.Kind)).ToLowerInvariant().Contains(w))).ToList();
                if (hit.Count == 0) continue;
                var top = new TreeViewItem { Header = v.Name + "  (" + hit.Count + ")", Tag = v, FontWeight = FontWeights.SemiBold, IsExpanded = want.Length > 0 && hit.Count < 60 };
                foreach (var p in hit.GroupBy(b => b.PaletteName))
                {
                    var pal = new TreeViewItem { Header = p.Key, FontWeight = FontWeights.Normal, IsExpanded = want.Length > 0 && hit.Count < 60 };
                    foreach (FcvButton b in p)
                        pal.Items.Add(new TreeViewItem
                        {
                            Header = b.Name + (b.Excluded ? "  (excluded)" : ""), Tag = b, FontWeight = FontWeights.Normal, Foreground = b.Excluded ? _k.Sub : _k.Text,
                            ToolTip = FcvText.Kind(b.Kind) + ", " + FcvText.Shape(b.Shape) + (b.Excluded ? "\nExcluded from Design to Fabrication in the configuration; matching it switches it on while converting." : ""),
                        });
                    top.Items.Add(pal);
                }
                _tree.Items.Add(top);
            }
        }

        // ------------------------------------------------------------------ actions

        public void Say(string text) { _status.Text = text; _status.Foreground = _k.Sub; }
        public void Fail(string text) { _status.Text = text; _status.Foreground = _k.Bad; }

        public void SetBusy(bool busy)
        {
            foreach (Button b in _actions) b.IsEnabled = !busy;
            _canvas.IsEnabled = !busy;
            Cursor = busy ? Cursors.Wait : null;
        }

        private double Near()
        {
            double v;
            return double.TryParse(_near.Text.Trim(), out v) && v > 0 ? Math.Min(v, 5000) : 500;
        }

        private void Read()
        {
            Save();
            Say("Reading the model. The first time also looks at every fabrication part, which can take up to half a minute...");
            _host.Read((string)_scope.SelectedItem, _ducts.IsChecked == true, _pipes.IsChecked == true, _group.SelectedIndex == 1);
        }

        private void AutoMatch()
        {
            if (!Ready()) return;
            int n = FcvMatch.Suggest(_canvas.Graph, _rules);
            Redraw();
            Save();
            int open = _canvas.Graph.Model.Systems.Count(s => _canvas.Graph.ServiceOf(s) == null);
            Say(n + " match(es) added." + (open > 0 ? " " + open + " system(s) still need a service: join them by hand." : "") + " Check them before converting.");
        }

        private bool Ready()
        {
            if (_canvas.Graph.Model.Systems.Count > 0) return true;
            Say("Press Read first.");
            return false;
        }

        private void ClearMatches()
        {
            FcvGraph g = _canvas.Graph;
            if (g.SystemService.Count + g.RowButtons.Count == 0) return;
            if (MessageBox.Show(this, "Remove every match on the canvas?", Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            g.SystemService.Clear(); g.RowButtons.Clear(); g.ShownButtons.Clear(); g.ShownServices.Clear(); g.Positions.Clear();
            Redraw();
            Save();
        }

        private void Redraw()
        {
            _canvas.Checked = false;
            _canvas.Build();
            _canvas.Arrange();
            _canvas.Fit();
        }

        private void LoadFile()
        {
            if (!Ready()) return;
            var d = new Microsoft.Win32.OpenFileDialog { Filter = "FAB Convert matches (*.txt)|*.txt", Title = "Load matches" };
            if (d.ShowDialog(this) != true) return;
            int missing, n;
            try { n = FcvMatch.Load(_canvas.Graph, d.FileName, out missing); }
            catch (Exception err) { Fail("Could not read that file: " + err.Message); return; }
            _canvas.Checked = false;
            _canvas.Build();
            _canvas.Fit();
            Save();
            Say(n + " match(es) loaded." + (missing > 0 ? " " + missing + " name a service or part this project does not have." : ""));
        }

        private void SaveFile()
        {
            if (!Ready()) return;
            var d = new Microsoft.Win32.SaveFileDialog { Filter = "FAB Convert matches (*.txt)|*.txt", Title = "Save matches", FileName = "FAB matches.txt" };
            if (d.ShowDialog(this) != true) return;
            try { FcvMatch.Save(_canvas.Graph, d.FileName, false); Say("Matches saved to " + d.FileName); }
            catch (Exception err) { Fail("Could not save: " + err.Message); }
        }

        private void Save()
        {
            if (_canvas.Graph.Model.Systems.Count == 0) return;
            try { FcvMatch.Save(_canvas.Graph, _host.MatchesPath, true); } catch (Exception) { }
        }

        private void Preflight()
        {
            if (!Ready()) return;
            _rules.Save(_host.RulesPath);
            Say("Checking...");
            _host.Preflight(_canvas.Graph, _rules, Near());
        }

        private void Run(bool trial)
        {
            if (!Ready()) return;
            FcvGraph g = _canvas.Graph;
            List<FcvSystem> go = g.Model.Systems.Where(s => g.ServiceOf(s) != null && !g.SystemOff.Contains(s.Key)).ToList();
            if (go.Count == 0) { Say("Join at least one system to a fabrication service first."); return; }
            _rules.Save(_host.RulesPath);
            if (!trial)
            {
                string tried = _trialFor != g.Signature() ? "These matches have not had a trial run yet."
                    : "The trial run converted " + _last.Systems.Sum(s => s.Converted) + " of " + _last.Systems.Sum(s => s.Asked) + " elements and left " + _last.Disconnects.Count + " open or disconnected end(s).";
                string ask = "Convert " + go.Count + " system(s), " + go.Sum(s => s.Elements.Count) + " elements, in " + g.Model.Scope + "?\n\n" + tried +
                             "\n\nThe design elements are replaced by fabrication parts. Revit's Undo brings them back, until the model is closed.";
                if (MessageBox.Show(this, ask, Title, MessageBoxButton.OKCancel, _trialFor != g.Signature() ? MessageBoxImage.Warning : MessageBoxImage.Question) != MessageBoxResult.OK) return;
            }
            Say(trial ? "Trial run: converting, then undoing it. Revit is busy until it is done..." : "Converting. Revit is busy until it is done...");
            _host.Run(g, _rules, trial, Near());
        }

        private void Connect(bool test)
        {
            List<FcvDisconnect> rows = _gaps.SelectedItems.Cast<FcvDisconnect>().ToList();
            if (rows.Count == 0) rows = _found;
            if (rows.Count > 0 && rows.All(r => r.Stale)) { Say("These were found in a trial run, which has been undone. Convert first, then connect them; or press Find disconnects for the model as it is now."); return; }
            rows = rows.Where(r => r.CanFix && !(r.Status ?? "").StartsWith("Joined")).ToList();
            if (rows.Count == 0) { Say("Nothing in the list can be joined automatically."); return; }
            Say(test ? "Trying " + rows.Count + "..." : "Joining " + rows.Count + "...");
            _host.Connect(rows, test);
        }

        private void ShowIssue(object o) { var i = (FcvIssue)o; if (i.Ids.Count > 0) _host.Show(i.Ids); }
        private void ShowResult(object o) { var r = (FcvSystemResult)o; List<long> ids = r.LeftIds.Count > 0 ? r.LeftIds : r.PartIds; if (ids.Count > 0) _host.Show(ids); }
        private void ShowGap(object o) { _host.ShowAt((FcvDisconnect)o); }

        // ------------------------------------------------------------------ answers from Revit

        public void SetModel(FcvSnapshot m, bool keepResults)
        {
            var g = new FcvGraph { Model = m };
            bool before = File.Exists(_host.MatchesPath);
            int missing = 0, n = 0;
            try { n = FcvMatch.Load(g, _host.MatchesPath, out missing); } catch (Exception) { }
            _canvas.Graph = g;
            _canvas.Checked = false;
            _canvas.Flags.Clear();
            int made = before && n > 0 ? 0 : FcvMatch.Suggest(g, _rules);
            _canvas.SayEmpty("No design ducts or pipes were found in " + m.Scope + ".");
            _canvas.Build();
            _canvas.Fit();
            FillTree();
            _check.ItemsSource = null;
            _summary.Text = "Press Preflight to check the systems.";
            if (!keepResults) { SetGaps(new List<FcvDisconnect>()); _results.ItemsSource = null; _where.Text = "Nothing has been run yet."; }
            if (m.Services.Count == 0) { Fail("No fabrication services are loaded. In Revit: Systems > Fabrication Settings, choose a configuration and load its services, then Read again."); return; }
            if (keepResults) return;
            Say(m.Systems.Count + " system(s), " + m.Systems.Sum(s => s.Elements.Count) + " elements in " + m.Scope + "; " + m.Services.Count + " fabrication service(s). " +
                (n > 0 ? n + " saved match(es) put back." : made > 0 ? made + " match(es) suggested: check them." : "Join each system to a service.") + (missing > 0 ? " " + missing + " saved match(es) no longer exist." : ""));
        }

        public void SetImages() { _canvas.Build(); }

        public void SetPreflight(List<FcvIssue> l)
        {
            _check.ItemsSource = l;
            _canvas.Flags.Clear();
            foreach (var k in l.Where(i => i.SystemKey.Length > 0).GroupBy(i => i.SystemKey)) _canvas.Flags[k.Key] = k.Min(i => i.Level);
            _canvas.Checked = true;
            _canvas.Build();
            int b = l.Count(i => i.Level == FcvLevel.Blocker), w = l.Count(i => i.Level == FcvLevel.Warning);
            _summary.Text = (b == 0 ? "Nothing stops the conversion. " : b + " blocker(s): those systems will be skipped. ") + w + " warning(s), " + l.Count(i => i.Level == FcvLevel.Info) + " note(s). Double-click a row to show its elements in Revit.";
            Tab(0);
            Say(b + w == 0 ? "Preflight passed. Next: Trial run." : "Preflight done: " + b + " blocker(s), " + w + " warning(s).");
        }

        public void SetRun(FcvRunResult r)
        {
            if (r.Trial) { _trialFor = _canvas.Graph.Signature(); _last = r; } else _trialFor = null;
            SetPreflight(r.Preflight);
            _results.ItemsSource = r.Systems;
            SetGaps(r.Disconnects);
            int asked = r.Systems.Sum(s => s.Asked), done = r.Systems.Sum(s => s.Converted);
            _where.Text = (r.Trial ? "TRIAL RUN, undone: the model is as it was. " : "CONVERTED. ") + done + " of " + asked + " elements became " + r.Systems.Sum(s => s.Parts) + " parts in " + FcvText.F(r.Seconds) + " s; " +
                          r.Disconnects.Count + " open or disconnected end(s). Double-click a row to show what was left.";
            _where.Foreground = done == asked ? _k.Good : _k.Warn;
            Tab(1);
            Say(r.Trial ? "Trial run done and undone. Next: change a match and try again, or Convert." : "Converted. Next: the Disconnects tab.");
        }

        public void SetGaps(List<FcvDisconnect> l)
        {
            _found = l;
            _gaps.ItemsSource = null;
            _gaps.ItemsSource = l;
            _tabs[2].Content = l.Count == 0 ? "Disconnects" : "Disconnects (" + l.Count + ")";
        }

        public void SetFound(List<FcvDisconnect> l)
        {
            SetGaps(l);
            Tab(2);
            Say(l.Count == 0 ? "No open ends found." : l.Count(d => d.CanFix) + " of " + l.Count + " can be joined automatically. Test ways shows which would work without changing anything.");
        }

        public void SetConnected(int ok, int of, bool test)
        {
            _gaps.Items.Refresh();
            Say(test ? ok + " of " + of + " would join. Nothing has been changed." : ok + " of " + of + " joined.");
        }

        // ------------------------------------------------------------------ styles

        private ResourceDictionary Styles()
        {
            Func<Brush, string> c = b => ((SolidColorBrush)b).Color.ToString();
            string x = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
 <SolidColorBrush x:Key='{x:Static SystemColors.HighlightBrushKey}' Color='@accent'/>
 <SolidColorBrush x:Key='{x:Static SystemColors.HighlightTextBrushKey}' Color='#FFFFFFFF'/>
 <SolidColorBrush x:Key='{x:Static SystemColors.InactiveSelectionHighlightBrushKey}' Color='@accent'/>
 <SolidColorBrush x:Key='{x:Static SystemColors.InactiveSelectionHighlightTextBrushKey}' Color='#FFFFFFFF'/>
 <Style TargetType='ToolTip'><Setter Property='Background' Value='@bar'/><Setter Property='Foreground' Value='@text'/><Setter Property='BorderBrush' Value='@line'/></Style>
 <Style TargetType='Button'>
  <Setter Property='Background' Value='@card'/><Setter Property='Foreground' Value='@text'/><Setter Property='BorderBrush' Value='@line'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
   <Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' CornerRadius='3' Padding='12,5'>
    <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>
   <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='@sub'/></Trigger>
    <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='@text'/></Trigger>
    <Trigger Property='IsPressed' Value='True'><Setter TargetName='b' Property='Opacity' Value='0.8'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter TargetName='b' Property='Opacity' Value='0.45'/></Trigger>
   </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType='CheckBox'><Setter Property='Foreground' Value='@text'/></Style>
 <Style TargetType='TextBox'><Setter Property='Background' Value='@field'/><Setter Property='Foreground' Value='@text'/><Setter Property='CaretBrush' Value='@text'/><Setter Property='BorderBrush' Value='@line'/><Setter Property='Padding' Value='4,3'/><Setter Property='VerticalAlignment' Value='Center'/></Style>
 <Style x:Key='Tab' TargetType='RadioButton'>
  <Setter Property='Foreground' Value='@sub'/><Setter Property='Cursor' Value='Hand'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RadioButton'>
   <Border x:Name='b' Background='Transparent' BorderBrush='Transparent' BorderThickness='0,0,0,2' Padding='12,4,12,5'><ContentPresenter/></Border>
   <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter Property='Foreground' Value='@text'/></Trigger>
    <Trigger Property='IsChecked' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='@accent'/><Setter Property='Foreground' Value='@text'/></Trigger></ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType='ComboBoxItem'><Setter Property='Foreground' Value='@text'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBoxItem'><Border x:Name='b' Background='Transparent' Padding='8,4'><ContentPresenter/></Border>
   <ControlTemplate.Triggers><Trigger Property='IsHighlighted' Value='True'><Setter TargetName='b' Property='Background' Value='@accent'/><Setter Property='Foreground' Value='White'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType='ComboBox'><Setter Property='Foreground' Value='@text'/><Setter Property='Background' Value='@field'/><Setter Property='BorderBrush' Value='@line'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ComboBox'><Grid>
   <ToggleButton Focusable='False' ClickMode='Press' IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
    <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'><Border Background='@field' BorderBrush='@line' BorderThickness='1' CornerRadius='3'>
     <Path Data='M0,0 L4,4 L8,0' Stroke='@sub' StrokeThickness='1.5' HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,8,0'/></Border></ControlTemplate></ToggleButton.Template></ToggleButton>
   <ContentPresenter IsHitTestVisible='False' Content='{TemplateBinding SelectionBoxItem}' Margin='8,4,22,4' VerticalAlignment='Center'/>
   <Popup IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True' Placement='Bottom' Focusable='False'>
    <Border Background='@field' BorderBrush='@line' BorderThickness='1' MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}' MaxHeight='320'><ScrollViewer><ItemsPresenter/></ScrollViewer></Border></Popup>
  </Grid></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType='GridViewColumnHeader'><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='GridViewColumnHeader'>
   <Grid Background='@bar'><ContentPresenter Margin='6,4' HorizontalAlignment='Left'/><Thumb x:Name='PART_HeaderGripper' HorizontalAlignment='Right' Width='6' Cursor='SizeWE'>
    <Thumb.Template><ControlTemplate TargetType='Thumb'><Border Background='Transparent'><Border Width='1' Background='@line' HorizontalAlignment='Right'/></Border></ControlTemplate></Thumb.Template></Thumb></Grid>
  </ControlTemplate></Setter.Value></Setter><Setter Property='Foreground' Value='@sub'/></Style>
 <Style TargetType='ListView'><Setter Property='Background' Value='@field'/><Setter Property='Foreground' Value='@text'/><Setter Property='BorderBrush' Value='@line'/></Style>
 <Style TargetType='ListViewItem'><Setter Property='Foreground' Value='@text'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListViewItem'><Border x:Name='b' Background='Transparent' BorderBrush='@line' BorderThickness='0,0,0,1' Padding='0,3'><GridViewRowPresenter VerticalAlignment='Center'/></Border>
   <ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='Background' Value='@bar'/></Trigger>
    <Trigger Property='IsSelected' Value='True'><Setter TargetName='b' Property='Background' Value='@accent'/><Setter Property='Foreground' Value='White'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>
 <Style TargetType='TreeViewItem'><Setter Property='Foreground' Value='@text'/><Setter Property='Padding' Value='2'/></Style>
 <Style TargetType='ScrollBar'><Setter Property='Background' Value='Transparent'/><Setter Property='Width' Value='10'/><Setter Property='MinWidth' Value='10'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'><Track x:Name='PART_Track' IsDirectionReversed='True'>
    <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'><Border Background='@sub' Opacity='0.55' CornerRadius='4' Margin='2'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter>
  <Style.Triggers><Trigger Property='Orientation' Value='Horizontal'><Setter Property='Width' Value='Auto'/><Setter Property='Height' Value='10'/><Setter Property='MinHeight' Value='10'/>
   <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'><Track x:Name='PART_Track'>
    <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'><Border Background='@sub' Opacity='0.55' CornerRadius='4' Margin='2'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb></Track></ControlTemplate></Setter.Value></Setter></Trigger></Style.Triggers></Style>
 <DataTemplate x:Key='LevelCell'><TextBlock Text='{Binding Level}' FontWeight='SemiBold'><TextBlock.Style><Style TargetType='TextBlock'><Setter Property='Foreground' Value='@sub'/>
   <Style.Triggers><DataTrigger Binding='{Binding Level}' Value='Blocker'><Setter Property='Foreground' Value='@bad'/></DataTrigger><DataTrigger Binding='{Binding Level}' Value='Warning'><Setter Property='Foreground' Value='@warn'/></DataTrigger>
    <DataTrigger Binding='{Binding IsSelected, RelativeSource={RelativeSource AncestorType=ListViewItem}}' Value='True'><Setter Property='Foreground' Value='White'/></DataTrigger></Style.Triggers></Style></TextBlock.Style></TextBlock></DataTemplate>
 <DataTemplate x:Key='WayCell'><Grid><ComboBox ItemsSource='{Binding Ways}' SelectedItem='{Binding Way, Mode=TwoWay}' Width='196' HorizontalAlignment='Left'><ComboBox.Style><Style TargetType='ComboBox' BasedOn='{StaticResource {x:Type ComboBox}}'>
   <Style.Triggers><DataTrigger Binding='{Binding Ways.Count}' Value='0'><Setter Property='Visibility' Value='Collapsed'/></DataTrigger></Style.Triggers></Style></ComboBox.Style></ComboBox></Grid></DataTemplate>
 <DataTemplate x:Key='OnCell'><CheckBox IsChecked='{Binding On}'/></DataTemplate>
 <DataTemplate x:Key='ValueCell'><TextBox Text='{Binding ValueText, UpdateSourceTrigger=LostFocus}' Width='72' HorizontalAlignment='Left'/></DataTemplate>
</ResourceDictionary>";
            foreach (var p in new Dictionary<string, Brush> { { "@accent", _k.Accent }, { "@bar", _k.Bar }, { "@text", _k.Text }, { "@line", _k.Line }, { "@card", _k.Card }, { "@field", _k.Field }, { "@sub", _k.Sub }, { "@bad", _k.Bad }, { "@warn", _k.Warn } })
                x = x.Replace(p.Key, c(p.Value));
            return (ResourceDictionary)XamlReader.Parse(x);
        }
    }
}
