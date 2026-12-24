using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using RevoBIM.IfcConverter;
using RevoBIM.MarkupToRvt.Core;
using RevoBIM.Tools.MarkupToRvt;
using RevoBIM.UI.FamilyCatalogue;
using Path = System.IO.Path;
using Shape = System.Windows.Shapes.Path;

namespace RevoBIM.MarkupToRvt
{
    /// <summary>The window: the plans on the left, the one chosen in the middle, and on the right its layers and what the project has to model with.</summary>
    internal sealed partial class MainWindow : Window
    {
        internal Work Work;
        internal string Plan = "";

        internal readonly PlanCanvas Canvas = new PlanCanvas();
        private readonly ComboBox jobs = new ComboBox();
        internal readonly ListBox Plans = new ListBox { BorderThickness = new Thickness(0) };
        private readonly TextBlock title = Text("", 14, true), place = Text("", 11.5, false, "MutedBrush"), link = Text(""), said = Text("", 12, false, "MutedBrush"), warning = Text("", 12, false, "RedBrush");
        private readonly Ellipse lamp = new Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        internal readonly TabControl Tabs = new TabControl { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
        internal readonly StackPanel Layers = new StackPanel(), Systems = new StackPanel(), Types = new StackPanel();
        internal readonly TextBox SystemSearch = new TextBox(), TypeSearch = new TextBox(), FamilySearch = new TextBox();
        internal readonly ComboBox Category = new ComboBox { MaxDropDownHeight = 460 };
        private readonly CheckBox liked = new CheckBox { Content = "Favourites" }, used = new CheckBox { Content = "In the model" };
        internal readonly ListBox Families = new ListBox { BorderThickness = new Thickness(0) };
        private readonly TextBlock familyCount = Text("", 11.5, false, "MutedBrush"), stockAge = Text("", 11.5, false, "MutedBrush");
        internal readonly Button Refresh, Again;
        private readonly Grid page = new Grid();
        private readonly FrameworkElement welcome;
        private readonly DispatcherTimer beat = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        private readonly HashSet<long> wanted = new HashSet<long>(), asked = new HashSet<long>();
        private bool filling;

        internal MainWindow(string job)
        {
            Title = "RevoBIM Markup to RVT";
            Width = 1440; Height = 860; MinWidth = 1100; MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 12.5;
            Icon = BitmapFrame.Create(new Uri("pack://application:,,,/RevoBIM.MarkupToRvt;component/shared/icon.png"));

            Refresh = Press("Refresh families and systems", AskCatalogue, "Reads the project's systems, types and families from Revit again: for one loaded since.");
            Again = Press("Send this plan again", AskPlan, "Has Revit send the plan as it looks now.");
            SetUpDrawings();
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            page.ColumnDefinitions.Add(new ColumnDefinition());
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(460), MinWidth = 300 });
            page.RowDefinitions.Add(new RowDefinition());
            page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Put(PlanList(), 0, 0); Put(Middle(), 0, 1);
            var split = new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
            Put(split, 0, 2); Put(Stock(), 0, 3);
            FrameworkElement foot = Foot();
            Put(foot, 1, 0);
            Grid.SetColumnSpan(foot, 4);
            welcome = Welcome();
            var all = new Grid();
            all.Children.Add(page);
            all.Children.Add(welcome);
            Content = all;
            Shell.Dress(this, "Markup to RVT", true);

            Shell.Painted += Painted;
            Closed += (s, e) => { reading?.Cancel(); KeepRules(); if (Remarks.Count > 0) KeepRemarks(); Shell.Painted -= Painted; beat.Stop(); };
            beat.Tick += (s, e) => Beat();
            Loaded += (s, e) => beat.Start();
            List<SavedJob> saved = SavedJob.All();
            Open(job.Length > 0 ? job : saved.FirstOrDefault(one => one.Folder == Settings.Get("job"))?.Folder ?? saved.FirstOrDefault()?.Folder ?? "");
        }

        private void Painted() { Canvas.Stale(); if (Work != null) FillLayers(); }
        private void Put(UIElement part, int row, int column) { Grid.SetRow(part, row); Grid.SetColumn(part, column); page.Children.Add(part); }

        // ============================================================ small parts

        private static TextBlock Text(string text, double size = 12.5, bool bold = false, string colour = null)
        {
            var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            if (bold) block.FontWeight = FontWeights.SemiBold;
            if (colour != null) block.SetResourceReference(TextBlock.ForegroundProperty, colour);
            return block;
        }

        private static Button Press(string text, Action click, string tip)
        {
            var button = new Button { Content = text, ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
            button.SetResourceReference(StyleProperty, "BaseButton");
            button.Click += (s, e) => click();
            return button;
        }

        private static T At<T>(T part, double left, double top, double right, double bottom) where T : FrameworkElement { part.Margin = new Thickness(left, top, right, bottom); return part; }

        private static Border Panel(UIElement child, string brush = "CardBrush")
        {
            var border = new Border { Child = child };
            border.SetResourceReference(Border.BackgroundProperty, brush);
            return border;
        }

        private static DockPanel Docked(UIElement rest, params UIElement[] top)
        {
            var panel = new DockPanel();
            foreach (UIElement one in top) { DockPanel.SetDock(one, Dock.Top); panel.Children.Add(one); }
            panel.Children.Add(rest);
            return panel;
        }

        private static ScrollViewer Scroll(UIElement content) { return new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false }; }

        private static Border Swatch(int colour)
        {
            var box = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(3), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            box.SetResourceReference(Border.BorderBrushProperty, "EdgeBrush");
            if (colour >= 0) box.Background = new SolidColorBrush(Color.FromRgb((byte)(colour >> 16), (byte)(colour >> 8), (byte)colour));
            else box.ToolTip = "No colour of its own";
            return box;
        }

        // ============================================================ the parts of the window

        private FrameworkElement PlanList()
        {
            jobs.SelectionChanged += (s, e) => { if (!filling && jobs.SelectedItem is ComboBoxItem item) Open((string)item.Tag); };
            Plans.SelectionChanged += (s, e) => { if (!filling && Plans.SelectedItem is ListBoxItem item) Show((string)item.Tag, false); };
            return Panel(At(Docked(Plans, At(Text("Project", 11.5, false, "MutedBrush"), 0, 0, 0, 4), jobs, At(Text("Plans", 11.5, false, "MutedBrush"), 0, 14, 0, 4)), 12, 12, 12, 8));
        }

        private FrameworkElement Middle()
        {
            Canvas.Pointed += (x, y) => place.Text = "X " + Number(x) + "   Y " + Number(y) + " mm";
            var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            tools.Children.Add(At(LinkButton, 0, 0, 8, 0));
            tools.Children.Add(At(Again, 0, 0, 8, 0));
            tools.Children.Add(Press("Fit", Canvas.Fit, "The whole plan. The middle button pressed twice does the same."));
            DockPanel.SetDock(tools, Dock.Right);
            var top = new DockPanel { Margin = new Thickness(12, 8, 12, 8) };
            top.Children.Add(tools);
            title.TextWrapping = TextWrapping.NoWrap;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            top.Children.Add(title);
            return Docked(Canvas, top, At(warning, 12, 0, 12, 8));
        }

        private static string Number(double mm) { return Math.Round(mm).ToString("#,##0", CultureInfo.InvariantCulture).Replace(',', ' '); }

        private FrameworkElement Stock()
        {
            void Tab(string name, UIElement content) { Tabs.Items.Add(new TabItem { Header = name, Content = content }); }
            UIElement Find(TextBox box, string tip) { box.ToolTip = tip; return At(Docked(box, At(Text("Search", 11.5, false, "MutedBrush"), 0, 0, 0, 3)), 0, 8, 0, 8); }
            Tab("Drawing", At(Scroll(DrawingPanel), 0, 10, 0, 0));
            Tab("Comments", At((FrameworkElement)RemarksPart(), 0, 10, 0, 0));
            var ticksOver = new StackPanel { Orientation = Orientation.Horizontal };
            var grids = At(new CheckBox { Content = "Grids", IsChecked = true }, 0, 0, 16, 0);
            var rooms = new CheckBox { Content = "Room names", IsChecked = true };
            grids.Click += (s, e) => { Canvas.Grids = grids.IsChecked == true; Canvas.InvalidateVisual(); };
            rooms.Click += (s, e) => { Canvas.Rooms = rooms.IsChecked == true; Canvas.InvalidateVisual(); };
            ticksOver.Children.Add(grids);
            ticksOver.Children.Add(rooms);
            Tab("Layers", Docked(Scroll(Layers), At(ticksOver, 0, 10, 0, 10)));
            Tab("Systems", Docked(Scroll(Systems), Find(SystemSearch, "Name, classification or abbreviation")));
            Tab("Types", Docked(Scroll(Types), Find(TypeSearch, "Name or kind")));

            VirtualizingPanel.SetIsVirtualizing(Families, true);
            VirtualizingPanel.SetVirtualizationMode(Families, VirtualizationMode.Recycling);
            ScrollViewer.SetHorizontalScrollBarVisibility(Families, ScrollBarVisibility.Disabled);
            Families.ItemTemplate = (DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
                <DockPanel Margin='0,3' ToolTip='{Binding Tip}'>
                  <CheckBox DockPanel.Dock='Right' IsChecked='{Binding Liked}' VerticalAlignment='Center' ToolTip='Favourite'/>
                  <Border Width='44' Height='44' CornerRadius='4' Background='{DynamicResource FieldBrush}' Margin='0,0,10,0'>
                    <Grid>
                      <Path Data='{Binding Symbol}' Fill='{DynamicResource MutedBrush}' Width='20' Height='20' Stretch='Uniform' Visibility='{Binding SymbolShown}'/>
                      <Image Source='{Binding Picture}' RenderOptions.BitmapScalingMode='HighQuality' Margin='2'/>
                    </Grid>
                  </Border>
                  <StackPanel VerticalAlignment='Center'>
                    <TextBlock Text='{Binding Family}' TextTrimming='CharacterEllipsis'/>
                    <TextBlock Text='{Binding Name}' FontWeight='SemiBold' TextTrimming='CharacterEllipsis'/>
                    <TextBlock Text='{Binding Note}' FontSize='11' Foreground='{DynamicResource MutedBrush}' TextTrimming='CharacterEllipsis'/>
                  </StackPanel>
                </DockPanel></DataTemplate>");
            Category.ItemTemplate = (DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
                <StackPanel Orientation='Horizontal' HorizontalAlignment='Left'>
                  <Path Data='{Binding Symbol}' Fill='{DynamicResource BlueBrush}' Width='15' Height='15' Stretch='Uniform' Margin='0,0,9,0' VerticalAlignment='Center'/>
                  <TextBlock Text='{Binding Text}' VerticalAlignment='Center'/>
                </StackPanel></DataTemplate>");
            var ticks = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 6) };
            ticks.Children.Add(At(liked, 0, 0, 16, 0));
            ticks.Children.Add(used);
            Tab("Families", Docked(Families, Find(FamilySearch, "Family, type or category"), Category, ticks, At(familyCount, 0, 0, 0, 6)));

            SystemSearch.TextChanged += (s, e) => FillSystems();
            TypeSearch.TextChanged += (s, e) => FillTypes();
            FamilySearch.TextChanged += (s, e) => FillFamilies();
            Category.SelectionChanged += (s, e) => { if (!filling) FillFamilies(); };
            liked.Click += (s, e) => FillFamilies();
            used.Click += (s, e) => FillFamilies();
            DockPanel.SetDock(stockAge, Dock.Bottom);
            var body = new DockPanel { Margin = new Thickness(12, 8, 12, 8) };
            body.Children.Add(At(stockAge, 0, 6, 0, 0));
            body.Children.Add(Tabs);
            return Panel(body);
        }

        private FrameworkElement Foot()
        {
            var row = new DockPanel { Margin = new Thickness(12, 7, 12, 7), LastChildFill = true };
            DockPanel.SetDock(Refresh, Dock.Right);
            row.Children.Add(Refresh);
            place.Margin = new Thickness(0, 0, 16, 0);
            place.TextWrapping = TextWrapping.NoWrap;
            DockPanel.SetDock(place, Dock.Right);
            row.Children.Add(place);
            var state = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 0) };
            state.Children.Add(lamp);
            state.Children.Add(link);
            DockPanel.SetDock(state, Dock.Left);
            row.Children.Add(state);
            said.TextTrimming = TextTrimming.CharacterEllipsis;
            said.TextWrapping = TextWrapping.NoWrap;
            row.Children.Add(said);
            return Panel(row, "BarBrush");
        }

        private static FrameworkElement Welcome()
        {
            var steps = new StackPanel { Width = 460, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            steps.Children.Add(At(Text("No plans yet", 20, true), 0, 0, 0, 10));
            steps.Children.Add(At(Text("Plans come from Revit:"), 0, 0, 0, 8));
            foreach (string step in new[] { "1.  Open the project in Revit.", "2.  Select floor plans in the Project Browser, or open one.", "3.  Press Markup to RVT on the RevoBIM tab, Coordination panel.", "4.  Check the ticks and press Send. The plans appear here." })
                steps.Children.Add(At(Text(step), 0, 0, 0, 6));
            return Panel(steps, "BgBrush");
        }

        // ============================================================ the job

        internal void Open(string folder)
        {
            wanted.Clear(); asked.Clear();
            Work work = folder.Length > 0 && Directory.Exists(folder) ? new Work(folder) : null;
            if (work?.Job == null) work = null;
            // A job that cannot be opened leaves the one that is.
            KeepRules();
            if (work == null && Work != null) { said.Text = "That project's plans could not be read."; FillJobs(); return; }
            Work = work;
            Plan = "";
            LoadRules();
            said.Text = "";
            welcome.Visibility = work == null ? Visibility.Visible : Visibility.Collapsed;
            page.Visibility = work == null ? Visibility.Collapsed : Visibility.Visible;
            if (work == null) return;
            Settings.Set("job", folder);
            FillJobs();
            FillPlans();
            Show(work.Job.Plans.FirstOrDefault(key => work.Plans.ContainsKey(key)) ?? "", false);
            FillStock();
            FillLink();
        }

        /// <summary>A few times a second: what Revit wrote since, and what a second start of the app left.</summary>
        internal void Beat()
        {
            if (File.Exists(Program.OpenPath))
            {
                string folder = "";
                try { folder = File.ReadAllText(Program.OpenPath).Trim(); } catch (IOException) { return; }
                MrFile.Delete(Program.OpenPath);
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                if (folder.Length > 0 && folder != Work?.Folder) { Open(folder); return; }
            }
            if (Work == null) return;
            Work.News news = Work.Look();
            if (news.Job || news.Plans.Count > 0)
            {
                FillJobs();
                FillPlans();
                if (!Work.Plans.ContainsKey(Plan)) Show(Work.Job.Plans.FirstOrDefault(key => Work.Plans.ContainsKey(key)) ?? "", false);
                else if (news.Plans.Contains(Plan)) Show(Plan, true);
            }
            foreach (MrAnswer answer in news.Answers)
            {
                if (answer.Verb == MrAsk.Pictures) { foreach (FamilyRow row in Families.Items.OfType<FamilyRow>()) row.Look(); if (answer.Ok) continue; }
                said.Text = (answer.Ok ? "" : "Revit could not do it: ") + answer.Text;
            }
            if (news.Stock) { wanted.Clear(); asked.Clear(); FillStock(); }
            if (news.Link) { asked.Clear(); if (!Work.Linked) said.Text = ""; }
            if (news.Any) FillLink();
            AskPictures();
        }

        private void FillJobs()
        {
            filling = true;
            jobs.Items.Clear();
            foreach (SavedJob one in SavedJob.All())
            {
                var item = new ComboBoxItem { Content = one.Job.Project, Tag = one.Folder, ToolTip = one.Job.Model + "\n" + one.Job.Revit + "\nLast sent " + one.Job.Sent };
                jobs.Items.Add(item);
                if (one.Folder == Work?.Folder) jobs.SelectedItem = item;
            }
            filling = false;
        }

        private void FillPlans()
        {
            filling = true;
            Plans.Items.Clear();
            foreach (var one in Work.Job.Plans.Where(key => Work.Plans.ContainsKey(key)).Select(key => new { Key = key, Plan = Work.Plans[key] }).OrderBy(one => one.Plan.LevelMm).ThenBy(one => one.Plan.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var words = new StackPanel { Margin = new Thickness(0, 5, 0, 5) };
                words.Children.Add(Text(one.Plan.Name, 12.5, true));
                words.Children.Add(Text(one.Plan.Level + "  ·  " + one.Plan.Kind + "  ·  1:" + one.Plan.Scale, 11, false, "MutedBrush"));
                words.Children.Add(Text("Sent " + one.Plan.Sent, 11, false, "MutedBrush"));
                if (one.Plan.Notes.Count > 0) words.Children.Add(Text(one.Plan.Notes.Count + (one.Plan.Notes.Count == 1 ? " thing to look at" : " things to look at"), 11, false, "OrangeBrush"));
                var item = new ListBoxItem { Content = words, Tag = one.Key };
                Plans.Items.Add(item);
                if (one.Key == Plan) Plans.SelectedItem = item;
            }
            filling = false;
        }

        /// <param name="keep">The same plan sent again: the view of it stays.</param>
        internal void Show(string key, bool keep)
        {
            Plan = key;
            MrPlan plan = Work.Plans.TryGetValue(key, out MrPlan found) ? found : null;
            MrLines lines = plan == null ? null : Work.Lines(key);
            Canvas.Show(plan, lines, keep);
            title.Text = plan == null ? "" : plan.Name;
            warning.Text = plan == null ? "" : string.Join("\n", plan.Notes) + (lines == null ? "\nThis plan's lines are missing. Send it again from Revit." : "");
            warning.Text = warning.Text.Trim();
            warning.Visibility = warning.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            filling = true;
            Plans.SelectedItem = Plans.Items.OfType<ListBoxItem>().FirstOrDefault(item => (string)item.Tag == key);
            filling = false;
            LoadElements();
            if (keep) ShowSheets(); else LoadSheets();
        }

        private void FillLink()
        {
            lamp.SetResourceReference(Shape.FillProperty, Work.Linked ? "GreenBrush" : "MutedBrush");
            bool reading = Work.Waiting(MrAsk.Catalogue), sending = Work.Waiting(MrAsk.Plan);
            link.Text = Work.Linked ? "Linked to " + Work.Job.Revit : "Not linked. To link, open the project in Revit and press Markup to RVT.";
            Refresh.IsEnabled = Work.Linked && !reading;
            Again.IsEnabled = Work.Linked && !sending && Plan.Length > 0;
        }

        // ============================================================ asking Revit

        private void AskCatalogue()
        {
            if (Work.Ask(new MrAsk { Verb = MrAsk.Catalogue })) said.Text = "Asked Revit. It answers when it is not busy and no window is open in it.";
            FillLink();
        }

        private void AskPlan()
        {
            if (Work.Plans.TryGetValue(Plan, out MrPlan plan) && Work.Ask(new MrAsk { Verb = MrAsk.Plan, View = plan.Id })) said.Text = "Asked Revit for " + plan.Name + ".";
            FillLink();
        }

        /// <summary>A family's picture was looked for and is not there yet.</summary>
        internal void Want(long id) { if (!asked.Contains(id)) wanted.Add(id); }

        private void AskPictures()
        {
            if (wanted.Count == 0 || !Work.Linked || Work.Waiting(MrAsk.Pictures)) return;
            // What was scrolled past last is most likely what is on the screen.
            List<long> now = wanted.Reverse().Take(40).ToList();
            foreach (long id in now) { wanted.Remove(id); asked.Add(id); }
            Work.Ask(new MrAsk { Verb = MrAsk.Pictures, Ids = now });
        }

        // ============================================================ the lists on the right

        private void FillLayers()
        {
            Layers.Children.Clear();
            if (Canvas.Groups.Count == 0 && Canvas.Sheets.Count == 0) { Layers.Children.Add(Text("This plan has no lines.", 12, false, "MutedBrush")); return; }
            int paper = PlanCanvas.Hex(TryFindResource("FieldBrush") as Brush), ink = PlanCanvas.Hex(TryFindResource("TextBrush") as Brush);
            var sources = Canvas.Groups.GroupBy(one => one.From).Select(group => new { Name = group.Key.Length == 0 ? "This model" : group.Key, Mine = group.Select(one => new { Group = one, one.Key }).ToList() }).ToList();
            foreach (Linked sheet in Canvas.Sheets.AsEnumerable().Reverse())
                foreach (var part in sheet.Groups.GroupBy(one => one.From).OrderByDescending(group => group.Key))
                    sources.Insert(0, new { Name = sheet.Name + (part.Key.Length == 0 ? "" : ": comments"), Mine = part.Select(one => new { Group = one, Key = PlanCanvas.KeyOf(sheet, one) }).ToList() });
            foreach (var source in sources)
            {
                var mine = source.Mine;
                var ticks = new List<CheckBox>();
                var all = new CheckBox { Content = Text(source.Name, 12.5, true), IsChecked = mine.Any(one => !Canvas.Off.Contains(one.Key)), Margin = new Thickness(0, Layers.Children.Count == 0 ? 0 : 14, 0, 4) };
                all.Click += (s, e) =>
                {
                    bool on = all.IsChecked == true;
                    foreach (var one in mine) if (on) Canvas.Off.Remove(one.Key); else Canvas.Off.Add(one.Key);
                    foreach (CheckBox tick in ticks) tick.IsChecked = on;
                    Canvas.Stale();
                };
                Layers.Children.Add(all);
                foreach (var one in mine)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal };
                    row.Children.Add(Swatch(Ink.Of(one.Group.Colour, paper, ink)));
                    row.Children.Add(Text(one.Group.Name));
                    row.Children.Add(At(Text(Number(one.Group.Count) + (one.Group.Count == 1 ? " line" : " lines"), 11, false, "MutedBrush"), 8, 0, 0, 0));
                    var tick = new CheckBox { Content = row, IsChecked = !Canvas.Off.Contains(one.Key), Margin = new Thickness(16, 3, 0, 3), Tag = one.Key };
                    tick.Click += (s, e) => { if (tick.IsChecked == true) Canvas.Off.Remove(one.Key); else Canvas.Off.Add(one.Key); Canvas.Stale(); };
                    ticks.Add(tick);
                    Layers.Children.Add(tick);
                }
            }
        }

        private void FillStock()
        {
            MrStock stock = Work.Stock;
            stockAge.Text = stock == null ? "The project's systems and families have not come yet." : "Read from the project " + stock.Read + string.Concat(stock.Notes.Select(note => "\n" + note));
            string before = (Category.SelectedItem as CategoryRow)?.Key ?? "";
            filling = true;
            Category.Items.Clear();
            void Choice(string key, string text, string symbol)
            {
                var item = new CategoryRow { Key = key, Text = text, Symbol = FcIcons.Shape(symbol) };
                Category.Items.Add(item);
                if (key == before) Category.SelectedItem = item;
            }
            Choice("", "All categories (" + (stock?.Families.Count ?? 0) + ")", FcIcons.All);
            foreach (var group in (stock?.Families ?? new List<MrFamily>()).GroupBy(one => one.Category).OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)) Choice(group.Key, group.Key + " (" + group.Count() + ")", FcIcons.Category(group.Key));
            if (Category.SelectedItem == null) Category.SelectedIndex = 0;
            filling = false;
            FillSystems();
            FillTypes();
            FillFamilies();
        }

        private static void Heading(StackPanel into, string text) { into.Children.Add(At(Text(text, 12.5, true, "BlueBrush"), 0, into.Children.Count == 0 ? 0 : 12, 0, 4)); }

        private void FillSystems()
        {
            Systems.Children.Clear();
            foreach (var kind in (Work?.Stock?.Systems ?? new List<MrSystem>()).Where(one => Work.Matches(one.Name + " " + one.Classification + " " + one.Abbreviation, SystemSearch.Text)).GroupBy(one => one.For))
            {
                Heading(Systems, kind.Key + " systems (" + kind.Count() + ")");
                foreach (MrSystem one in kind)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                    row.Children.Add(Swatch(one.Colour));
                    var words = new StackPanel();
                    words.Children.Add(Text(one.Name + (one.Abbreviation.Length > 0 ? "  (" + one.Abbreviation + ")" : "")));
                    words.Children.Add(Text(one.Classification + (one.Used > 0 ? "  ·  " + one.Used + " in the model" : ""), 11, false, "MutedBrush"));
                    row.Children.Add(words);
                    Systems.Children.Add(row);
                }
            }
            if (Systems.Children.Count == 0) Systems.Children.Add(Text(SystemSearch.Text.Length > 0 ? "No system matches." : "This project has no system types.", 12, false, "MutedBrush"));
        }

        private void FillTypes()
        {
            Types.Children.Clear();
            foreach (var kind in (Work?.Stock?.Types ?? new List<MrType>()).Where(one => Work.Matches(one.Kind + " " + one.Family + " " + one.Name, TypeSearch.Text)).GroupBy(one => one.Kind))
            {
                Heading(Types, kind.Key + " (" + kind.Count() + ")");
                foreach (MrType one in kind)
                {
                    var words = new StackPanel { Margin = new Thickness(0, 3, 0, 5) };
                    words.Children.Add(Text((one.Family.Length > 0 && one.Family != one.Name ? one.Family + " : " : "") + one.Name));
                    foreach (MrRoute route in one.Routes ?? new List<MrRoute>()) words.Children.Add(At(Text(route.Group + ": " + string.Join("; ", route.Parts), 11, false, "MutedBrush"), 10, 1, 0, 0));
                    if (one.Junction != null) words.Children.Add(At(Text("Preferred junction: " + one.Junction, 11, false, "MutedBrush"), 10, 1, 0, 0));
                    if (one.Note != null) words.Children.Add(At(Text(one.Note, 11, false, "RedBrush"), 10, 1, 0, 0));
                    Types.Children.Add(words);
                }
            }
            List<MrSizes> sizes = (Work?.Stock?.Sizes ?? new List<MrSizes>()).Where(one => one.Mm.Count > 0 && Work.Matches(one.Of + " size", TypeSearch.Text)).ToList();
            if (sizes.Count > 0)
            {
                Heading(Types, "Sizes the project allows (mm)");
                foreach (MrSizes one in sizes)
                {
                    Types.Children.Add(At(Text(one.Of), 0, 3, 0, 0));
                    Types.Children.Add(At(Text(string.Join(", ", one.Mm.Select(mm => mm.ToString("0.#", CultureInfo.InvariantCulture))), 11, false, "MutedBrush"), 10, 1, 0, 4));
                }
            }
            if (Types.Children.Count == 0) Types.Children.Add(Text("No type matches.", 12, false, "MutedBrush"));
        }

        private void FillFamilies()
        {
            if (Work == null) return;
            List<MrFamily> found = Work.Families((Category.SelectedItem as CategoryRow)?.Key, FamilySearch.Text, liked.IsChecked == true, used.IsChecked == true);
            Families.ItemsSource = found.Select(one => new FamilyRow(this, one)).ToList();
            int all = Work.Stock?.Families.Count ?? 0;
            familyCount.Text = found.Count == all ? all + " types can be placed" : found.Count + " of " + all + " types";
            familyCount.ToolTip = Work.Stock == null || Work.Stock.Left.Count == 0 ? null : "Also in the project, and not listed:\n" + string.Join("\n", Work.Stock.Left);
        }
    }

    /// <summary>A category in the box above the families, with the Family Catalogue's symbol.</summary>
    public sealed class CategoryRow
    {
        public string Key { get; set; }
        public string Text { get; set; }
        public Geometry Symbol { get; set; }
        public override string ToString() { return Text; }
    }

    /// <summary>A family type in the list. Its picture is looked for when the row comes on the screen, and asked of Revit when there is none.</summary>
    public sealed class FamilyRow : INotifyPropertyChanged
    {
        private readonly MainWindow window;
        internal readonly MrFamily Of;
        private ImageSource picture;
        private bool looked;

        internal FamilyRow(MainWindow window, MrFamily of) { this.window = window; Of = of; }

        public event PropertyChangedEventHandler PropertyChanged;
        public string Family { get { return Of.Family; } }
        public string Name { get { return Of.Name; } }
        public string Note { get { return Of.Category + "  ·  " + Of.Places + (Of.Used > 0 ? "  ·  " + Of.Used + " in the model" : ""); } }
        public string Tip
        {
            get
            {
                return Of.Family + " : " + Of.Name + "\n" + Note + (Of.Size != null && Of.Size.Length == 3 ? "\nSize " + string.Join(" x ", Of.Size) + " mm" : "") +
                       (Of.Connectors != null ? "\nConnectors: " + Of.Connectors : Of.Used == 0 ? "\nSize and connectors are known once one is in the model." : "");
            }
        }
        public Geometry Symbol { get { return FcIcons.Shape(FcIcons.Category(Of.Category)); } }
        public Visibility SymbolShown { get { return Picture == null ? Visibility.Visible : Visibility.Hidden; } }
        public bool Liked { get { return window.Work.Liked.Has(Of); } set { window.Work.Liked.Set(Of, value); } }

        public ImageSource Picture
        {
            get
            {
                if (looked) return picture;
                looked = true;
                picture = Read();
                if (picture == null) window.Want(Of.Id);
                return picture;
            }
        }

        /// <summary>Pictures have come: looks again, if it was on the screen and has none.</summary>
        internal void Look()
        {
            if (!looked || picture != null) return;
            picture = Read();
            if (picture == null) return;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Picture)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SymbolShown)));
        }

        private ImageSource Read()
        {
            try
            {
                string path = MrJob.PictureOf(window.Work.Folder, Of.Id);
                if (!File.Exists(path)) return null;
                var image = new BitmapImage();
                using (var stream = new MemoryStream(File.ReadAllBytes(path))) { image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit(); }
                image.Freeze();
                return image;
            }
            catch (IOException) { return null; }
            catch (NotSupportedException) { return null; } // not a picture
        }
    }
}
