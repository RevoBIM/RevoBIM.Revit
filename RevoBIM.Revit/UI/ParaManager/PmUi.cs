using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using RevoBIM.Helpers;
using RevoBIM.Tools.ParaManager;

namespace RevoBIM.UI.ParaManager
{
    /// <summary>
    /// A ParaManager window (port of pm_chrome.ThemedWindow + pm_theme): layout with the header injected at @@HEADER@@,
    /// Theme.xaml merged, the palette, eight grips, full screen, the theme chip and the shrink-to-taskbar drawer (the shared
    /// <see cref="WindowDrawer"/>, which does what pm_drawer did).
    /// </summary>
    public class PmThemed
    {
        public const string Prefix = "RevoBIM.UI.ParaManager.Layouts.";
        public static readonly ChromeConfig Chrome = new ChromeConfig();

        private const string Header = @"
<Border x:Name=""Header"" Grid.Row=""0"" Background=""{DynamicResource TitleBg}"" CornerRadius=""6,6,0,0"" Height=""44"">
  <DockPanel Margin=""10,0,8,0"">
    <Image x:Name=""Logo"" Width=""26"" Height=""26"" Margin=""0,0,8,0""/>
    <TextBlock Text=""RevoBIM"" Foreground=""{DynamicResource Blue}"" FontSize=""20"" FontWeight=""Bold"" VerticalAlignment=""Center""/>
    <TextBlock Text=""@@TITLE@@"" Foreground=""{DynamicResource Orange}"" FontSize=""15"" Margin=""8,3,0,0"" VerticalAlignment=""Center""/>
    <StackPanel Orientation=""Horizontal"" DockPanel.Dock=""Right"" HorizontalAlignment=""Right"">
      <Button x:Name=""ThemeBtn"" Style=""{DynamicResource ChipBtn}"" ToolTip=""Theme: Auto follows Revit's canvas""/>
      <TextBlock x:Name=""VersionText"" Foreground=""{DynamicResource Muted}"" FontSize=""11"" Margin=""10,0,10,0"" VerticalAlignment=""Center""/>
      <Button x:Name=""ShrinkBtn"" Style=""{DynamicResource ShrinkBtn}"" ToolTip=""Shrink to taskbar (Ctrl+Shift+H)""/>
      <Button x:Name=""FullBtn"" Style=""{DynamicResource WinBtn}"" ToolTip=""Full screen (F11)"">
        <Border Width=""11"" Height=""11"" BorderThickness=""1.4"" BorderBrush=""{Binding Foreground, RelativeSource={RelativeSource AncestorType=Button}}""/>
      </Button>
      <Button x:Name=""CloseBtn"" Style=""{DynamicResource CloseBtn}"" ToolTip=""Close"">
        <Path Data=""M0,0 L10,10 M10,0 L0,10"" StrokeThickness=""1.5"" Stroke=""{Binding Foreground, RelativeSource={RelativeSource AncestorType=Button}}""/>
      </Button>
    </StackPanel>
  </DockPanel>
</Border>
";

        public readonly Window Win;
        public readonly Dictionary<string, string> Settings;
        public readonly PmThemed Owner;
        public readonly WindowDrawer Drawer;
        public readonly ResourceDictionary ThemeDict;
        public Dictionary<string, Brush> Palette = new Dictionary<string, Brush>();
        public string ThemeName = "dark";
        public double[] FullSaved;

        public PmThemed(string layout, string title, Dictionary<string, string> settings, PmThemed owner = null)
        {
            Settings = settings;
            Owner = owner;
            string text = PmCore.ComposeLayout(XamlLoader.ReadResource(Prefix + layout), Header, title);
            Win = (Window)XamlReader.Parse(text);
            ThemeDict = (ResourceDictionary)XamlReader.Parse(XamlLoader.ReadResource(Prefix + "Theme.xaml"));
            Win.Resources.MergedDictionaries.Add(ThemeDict);
            ApplyTheme();
            E<TextBlock>("VersionText").Text = "v" + PmCore.Version;
            E<Button>("CloseBtn").Click += (s, a) => Win.Close();
            E<Button>("FullBtn").Click += (s, a) => OnFull();
            E<Button>("ThemeBtn").Click += (s, a) => OnTheme();
            var header = E<FrameworkElement>("Header");
            header.MouseLeftButtonDown += OnHeaderDown;
            Win.PreviewKeyDown += OnKey;
            Win.Activated += (s, a) =>
            {
                if (PmCore.Get(Settings, "theme", "follow") == "follow") ApplyTheme();
            };
            var grips = E<Grid>("Grips");
            AddGrips(grips);
            var body = header.Parent as Panel;
            Drawer = new WindowDrawer(Chrome, Win, header, E<FrameworkElement>("Root"), E<Button>("ShrinkBtn"), null, null, grips,
                                      WindowDrawer.ChildrenOf(body, header, grips));
            if (owner != null) Drawer.SetOwner(owner.Drawer);
            try
            {
                E<Image>("Logo").Source = LoadIcon();
            }
            catch (Exception)
            {
            }
            if (owner != null)
            {
                Win.Owner = owner.Win;
                Win.WindowStartupLocation = owner.Drawer.Parked ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            }
        }

        public FrameworkElement E(string name)
        {
            return Win.FindName(name) as FrameworkElement;
        }

        public T E<T>(string name) where T : class
        {
            return Win.FindName(name) as T;
        }

        public static BitmapImage LoadIcon()
        {
            using (Stream stream = typeof(PmThemed).Assembly.GetManifestResourceStream("RevoBIM.Resources.ParaManager.icon.png"))
            {
                if (stream == null) return null;
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        // ---- theme

        public static bool CanvasIsDark()
        {
            bool? dark = ChromeConfig.CanvasIsDark();
            return dark.HasValue && dark.Value;
        }

        public static Dictionary<string, Brush> Brushes(string name)
        {
            Dictionary<string, string> palette = name == "dark" ? PmCore.Dark : PmCore.Light;
            var output = new Dictionary<string, Brush>();
            foreach (var pair in palette)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair.Value));
                brush.Freeze();
                output[pair.Key] = brush;
            }
            return output;
        }

        public void ApplyTheme()
        {
            string setting = PmCore.Get(Settings, "theme", "follow");
            string name = PmCore.ResolveTheme(setting, CanvasIsDark());
            Palette = Brushes(name);
            foreach (var pair in Palette) Win.Resources[pair.Key] = pair.Value;
            var chip = E<Button>("ThemeBtn");
            if (chip != null) chip.Content = PmCore.ThemeLabel(setting);
            ThemeName = name;
        }

        private void OnTheme()
        {
            Settings["theme"] = PmCore.NextTheme(PmCore.Get(Settings, "theme", "follow"));
            PmCore.SaveSettings(PmCore.SettingsPath(), Settings);
            ApplyTheme();
        }

        // ---- window behaviour

        private void AddGrips(Grid grips)
        {
            const double strip = 5;
            var spec = new[]
            {
                Tuple.Create("l", HorizontalAlignment.Left, VerticalAlignment.Stretch, strip, double.NaN, Cursors.SizeWE),
                Tuple.Create("r", HorizontalAlignment.Right, VerticalAlignment.Stretch, strip, double.NaN, Cursors.SizeWE),
                Tuple.Create("t", HorizontalAlignment.Stretch, VerticalAlignment.Top, double.NaN, strip, Cursors.SizeNS),
                Tuple.Create("b", HorizontalAlignment.Stretch, VerticalAlignment.Bottom, double.NaN, strip, Cursors.SizeNS),
                Tuple.Create("tl", HorizontalAlignment.Left, VerticalAlignment.Top, 9.0, 9.0, Cursors.SizeNWSE),
                Tuple.Create("br", HorizontalAlignment.Right, VerticalAlignment.Bottom, 9.0, 9.0, Cursors.SizeNWSE),
                Tuple.Create("tr", HorizontalAlignment.Right, VerticalAlignment.Top, 9.0, 9.0, Cursors.SizeNESW),
                Tuple.Create("bl", HorizontalAlignment.Left, VerticalAlignment.Bottom, 9.0, 9.0, Cursors.SizeNESW),
            };
            foreach (var s in spec)
            {
                var thumb = new Thumb
                {
                    Opacity = 0.0,
                    HorizontalAlignment = s.Item2,
                    VerticalAlignment = s.Item3,
                    Cursor = s.Item6,
                };
                if (!double.IsNaN(s.Item4)) thumb.Width = s.Item4;
                if (!double.IsNaN(s.Item5)) thumb.Height = s.Item5;
                string code = s.Item1;
                thumb.DragDelta += (sender, args) => OnGrip(code, args);
                grips.Children.Add(thumb);
            }
        }

        private void OnGrip(string code, DragDeltaEventArgs args)
        {
            FullSaved = null;
            Window win = Win;
            if (code.Contains("r")) win.Width = Math.Max(win.MinWidth, win.ActualWidth + args.HorizontalChange);
            if (code.Contains("b")) win.Height = Math.Max(win.MinHeight, win.ActualHeight + args.VerticalChange);
            if (code.Contains("l"))
            {
                double width = Math.Max(win.MinWidth, win.ActualWidth - args.HorizontalChange);
                win.Left += win.ActualWidth - width;
                win.Width = width;
            }
            if (code.Contains("t"))
            {
                double height = Math.Max(win.MinHeight, win.ActualHeight - args.VerticalChange);
                win.Top += win.ActualHeight - height;
                win.Height = height;
            }
        }

        private void OnHeaderDown(object sender, MouseButtonEventArgs args)
        {
            if (args.ClickCount == 2)
            {
                if (!Drawer.OnHeaderDoubleClick()) OnFull();
                return;
            }
            if (!Drawer.CanDrag()) return;
            try
            {
                FullSaved = null;
                Win.DragMove();
            }
            catch (Exception)
            {
            }
        }

        public void OnFull()
        {
            if (Drawer.Parked)
            {
                Drawer.Toggle();
                return;
            }
            Window win = Win;
            if (FullSaved != null)
            {
                win.Left = FullSaved[0];
                win.Top = FullSaved[1];
                win.Width = FullSaved[2];
                win.Height = FullSaved[3];
                FullSaved = null;
                return;
            }
            FullSaved = new[] { win.Left, win.Top, win.ActualWidth, win.ActualHeight };
            double left, top, right, bottom;
            RevoChrome.WorkArea(win, out left, out top, out right, out bottom);
            win.Left = left;
            win.Top = top;
            win.Width = right - left;
            win.Height = bottom - top;
        }

        private void OnKey(object sender, KeyEventArgs args)
        {
            Key key = args.Key == Key.System ? args.SystemKey : args.Key;
            bool ctrlShift = Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
            if (ctrlShift && key == Key.H)
            {
                Drawer.Toggle();
                args.Handled = true;
            }
            else if (Drawer.Parked && (key == Key.Escape || key == Key.Enter || key == Key.F11))
            {
                Drawer.Toggle();
                args.Handled = true;
            }
            else if (key == Key.F11)
            {
                OnFull();
                args.Handled = true;
            }
            else if (key == Key.Escape && EscapeCloses())
            {
                Win.Close();
                args.Handled = true;
            }
        }

        protected virtual bool EscapeCloses()
        {
            return true;
        }

        // ---- menus: a popup has no window above it, so it carries the theme itself

        public ContextMenu NewMenu()
        {
            var menu = new ContextMenu();
            menu.Resources.MergedDictionaries.Add(ThemeDict);
            foreach (var pair in Palette) menu.Resources[pair.Key] = pair.Value;
            menu.SetResourceReference(FrameworkElement.StyleProperty, "ThemedMenu");
            return menu;
        }

        public MenuItem AddMenuItem(ContextMenu menu, string text, Action handler, object icon = null, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.SetResourceReference(FrameworkElement.StyleProperty, "ThemedMenuItem");
            if (icon != null) item.Icon = icon;
            item.Click += (s, a) => handler();
            menu.Items.Add(item);
            return item;
        }

        public static void OpenMenu(ContextMenu menu, UIElement button)
        {
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    /// <summary>Shared helpers of pm_dialogs: lists and tables.</summary>
    public static class PmLists
    {
        public static List<string> StringList(IEnumerable<string> items)
        {
            return new List<string>(items);
        }

        public static DataTable MakeTable(params Tuple<string, Type>[] columns)
        {
            var table = new DataTable();
            foreach (var c in columns) table.Columns.Add(c.Item1, c.Item2);
            return table;
        }

        public static Tuple<string, Type> Col(string name, Type type)
        {
            return Tuple.Create(name, type);
        }
    }

    /// <summary>Every smaller window is a Dialog, so each has the drawer (port of pm_dialogs.Dialog).</summary>
    public class PmDialog : PmThemed
    {
        public object Result;

        public PmDialog(string layout, string title, PmThemed owner)
            : base(layout, title, owner.Settings, owner)
        {
            var yes = E<Button>("YesBtn");
            if (yes != null) yes.Click += (s, a) => OnYes();
            var no = E<Button>("NoBtn");
            if (no != null) no.Click += (s, a) => OnNo();
        }

        protected virtual void OnYes()
        {
            Result = true;
            Win.Close();
        }

        protected virtual void OnNo()
        {
            Result = null;
            Win.Close();
        }

        public object Show()
        {
            Win.ShowDialog();
            return Result;
        }

        public static bool Ask(PmThemed owner, string title, string text, string yes = "OK", string no = "Cancel")
        {
            var box = new PmDialog("Prompt.xaml", title, owner);
            box.E<TextBox>("Message").Text = text;
            box.E<Button>("YesBtn").Content = yes;
            if (no != null) box.E<Button>("NoBtn").Content = no;
            else box.E<Button>("NoBtn").Visibility = Visibility.Collapsed;
            return box.Show() is bool;
        }

        public static void Tell(PmThemed owner, string title, string text)
        {
            Ask(owner, title, text, "OK", null);
        }

        public static string AskText(PmThemed owner, string title, string label, string value = "")
        {
            return new PmInputDialog(owner, title, label, value, null).Show() as string;
        }

        public static string AskChoice(PmThemed owner, string title, string label, IList<string> choices, string value = null)
        {
            return new PmInputDialog(owner, title, label, value, choices).Show() as string;
        }
    }

    public sealed class PmInputDialog : PmDialog
    {
        private readonly IList<string> choices;

        public PmInputDialog(PmThemed owner, string title, string label, string value, IList<string> choices)
            : base("Input.xaml", title, owner)
        {
            E<TextBlock>("Label").Text = label;
            this.choices = choices;
            if (choices != null)
            {
                E<TextBox>("Box").Visibility = Visibility.Collapsed;
                var pick = E<ComboBox>("Pick");
                pick.Visibility = Visibility.Visible;
                pick.ItemsSource = PmLists.StringList(choices);
                pick.SelectedItem = value != null && choices.Contains(value) ? value : (choices.Count > 0 ? choices[0] : null);
            }
            else
            {
                E<TextBox>("Box").Text = value ?? "";
            }
        }

        protected override void OnYes()
        {
            Result = choices != null ? PmCore.ToText(E<ComboBox>("Pick").SelectedItem) : E<TextBox>("Box").Text.Trim();
            Win.Close();
        }
    }

    /// <summary>
    /// Ticks what the parameter has. Across several parameters an orange mark means "some of them": left alone, those stay as
    /// they are on each parameter.
    /// </summary>
    public sealed class PmCategoriesWindow : PmDialog
    {
        private readonly Dictionary<string, List<string>> groups;
        private readonly string groupsFile;
        private bool busy;
        private readonly List<DataRow> rows = new List<DataRow>();
        private readonly DataTable table;
        private readonly DispatcherTimer timer;

        public List<string> Ticked, Cleared;

        public PmCategoriesWindow(PmThemed owner, IEnumerable<string> labels, IList<HashSet<string>> sets, Dictionary<string, List<string>> groups,
                                  string groupsFile)
            : base("Categories.xaml", "Categories", owner)
        {
            this.groups = groups;
            this.groupsFile = groupsFile;
            busy = true;
            HashSet<string> every, some;
            PmCore.SharedState(sets, out every, out some);
            table = PmLists.MakeTable(PmLists.Col("tick", typeof(bool)), PmLists.Col("mixed", typeof(bool)), PmLists.Col("name", typeof(string)),
                                      PmLists.Col("disc", typeof(string)), PmLists.Col("sub", typeof(bool)), PmLists.Col("vis", typeof(string)));
            foreach (string label in labels.OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal))
            {
                DataRow row = table.NewRow();
                row["tick"] = every.Contains(label);
                row["mixed"] = some.Contains(label);
                row["name"] = label;
                row["disc"] = PmCore.CategoryDiscipline(label);
                row["sub"] = label.Contains(" | ");
                row["vis"] = "1";
                table.Rows.Add(row);
                rows.Add(row);
            }
            DataView view = table.DefaultView;
            view.RowFilter = "vis = '1'";
            E<DataGrid>("CatGrid").ItemsSource = view;
            var disciplines = new List<string> { "<All Disciplines>" };
            disciplines.AddRange(rows.Select(r => PmCore.ToText(r["disc"])).Distinct().OrderBy(d => d, StringComparer.Ordinal));
            var combo = E<ComboBox>("DisciplineCombo");
            combo.ItemsSource = disciplines;
            combo.SelectedIndex = 0;
            combo.SelectionChanged += (s, a) => Refilter();
            FillGroups();
            E<ComboBox>("GroupCombo").SelectionChanged += (s, a) => OnGroup();
            E<Button>("SaveGroupBtn").Click += (s, a) => OnSaveGroup();
            E<Button>("DeleteGroupBtn").Click += (s, a) => OnDeleteGroup();
            E<CheckBox>("TickAll").Click += (s, a) => OnTickAll();
            E<CheckBox>("HideUnchecked").Click += (s, a) => Refilter();
            E<CheckBox>("ShowSub").Click += (s, a) => Refilter();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            timer.Tick += (s, a) =>
            {
                timer.Stop();
                Refilter();
            };
            E<TextBox>("SearchBox").TextChanged += (s, a) =>
            {
                timer.Stop();
                timer.Start();
            };
            table.ColumnChanged += OnCell;
            busy = false;
            Count();
        }

        private void FillGroups()
        {
            var names = new List<string> { "Choose Group" };
            names.AddRange(groups.Keys.OrderBy(k => k, StringComparer.Ordinal));
            var combo = E<ComboBox>("GroupCombo");
            combo.ItemsSource = names;
            combo.SelectedIndex = 0;
        }

        private void Count()
        {
            int total = rows.Count(r => (bool)r["tick"]);
            E<TextBlock>("CountText").Text = "Total number of selected categories " + total;
        }

        private void OnCell(object sender, DataColumnChangeEventArgs args)
        {
            if (busy || args.Column.ColumnName != "tick") return;
            busy = true;
            args.Row["mixed"] = false;
            busy = false;
            Count();
        }

        private void Refilter()
        {
            string search = E<TextBox>("SearchBox").Text;
            string discipline = PmCore.ToText(E<ComboBox>("DisciplineCombo").SelectedItem);
            bool hide = E<CheckBox>("HideUnchecked").IsChecked == true;
            bool subs = E<CheckBox>("ShowSub").IsChecked == true;
            busy = true;
            foreach (DataRow row in rows)
            {
                bool show = PmCore.WordsMatch(search, new object[] { row["name"] });
                if (show && !discipline.StartsWith("<", StringComparison.Ordinal) && PmCore.ToText(row["disc"]) != discipline) show = false;
                if (show && hide && !((bool)row["tick"] || (bool)row["mixed"])) show = false;
                if (show && !subs && (bool)row["sub"]) show = false;
                string flag = show ? "1" : "0";
                if (PmCore.ToText(row["vis"]) != flag) row["vis"] = flag;
            }
            busy = false;
        }

        private void OnTickAll()
        {
            bool value = E<CheckBox>("TickAll").IsChecked == true;
            busy = true;
            foreach (DataRow row in rows)
            {
                if (PmCore.ToText(row["vis"]) != "1") continue;
                row["tick"] = value;
                row["mixed"] = false;
            }
            busy = false;
            Count();
        }

        private void OnGroup()
        {
            var combo = E<ComboBox>("GroupCombo");
            bool chosen = combo.SelectedIndex > 0;
            E<Button>("DeleteGroupBtn").IsEnabled = chosen;
            if (!chosen) return;
            List<string> list;
            var members = new HashSet<string>(groups.TryGetValue(PmCore.ToText(combo.SelectedItem), out list) ? list : new List<string>());
            busy = true;
            foreach (DataRow row in rows)
            {
                row["tick"] = members.Contains(PmCore.ToText(row["name"]));
                row["mixed"] = false;
            }
            busy = false;
            Count();
        }

        private void OnSaveGroup()
        {
            var combo = E<ComboBox>("GroupCombo");
            string current = combo.SelectedIndex > 0 ? PmCore.ToText(combo.SelectedItem) : "";
            string name = AskText(this, "Save Group", "Name this group of categories", current);
            if (string.IsNullOrEmpty(name)) return;
            groups[name] = rows.Where(r => (bool)r["tick"]).Select(r => PmCore.ToText(r["name"])).ToList();
            PmCore.SaveCategoryGroups(groupsFile, groups);
            FillGroups();
            combo.SelectedItem = name;
        }

        private void OnDeleteGroup()
        {
            string name = PmCore.ToText(E<ComboBox>("GroupCombo").SelectedItem);
            if (!Ask(this, "Delete Group", "Delete the group \"" + name + "\"?", "Delete")) return;
            groups.Remove(name);
            PmCore.SaveCategoryGroups(groupsFile, groups);
            FillGroups();
        }

        protected override void OnYes()
        {
            Ticked = rows.Where(r => (bool)r["tick"]).Select(r => PmCore.ToText(r["name"])).ToList();
            Cleared = rows.Where(r => !(bool)r["tick"] && !(bool)r["mixed"]).Select(r => PmCore.ToText(r["name"])).ToList();
            Result = true;
            Win.Close();
        }
    }

    /// <summary>Staged on the file in memory, like every other shared parameter edit.</summary>
    public sealed class PmGroupsWindow : PmDialog
    {
        private readonly SpFile sp;

        public PmGroupsWindow(PmThemed owner, SpFile sp)
            : base("Groups.xaml", "Groups", owner)
        {
            this.sp = sp;
            E<Button>("AddBtn").Click += (s, a) => OnAdd();
            E<Button>("RenameBtn").Click += (s, a) => OnRename();
            E<Button>("DeleteBtn").Click += (s, a) => OnDelete();
            Fill();
        }

        private void Fill()
        {
            E<ListBox>("GroupList").ItemsSource = sp.Groups.Select(g => g.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        }

        private SpGroup Chosen()
        {
            string name = PmCore.ToText(E<ListBox>("GroupList").SelectedItem);
            return sp.Groups.FirstOrDefault(g => g.Name == name);
        }

        private bool Clashes(string name)
        {
            return sp.Groups.Any(g => g.Name.ToLowerInvariant() == name.ToLowerInvariant());
        }

        private void OnAdd()
        {
            string name = AskText(this, "Add Group", "New group name");
            if (!string.IsNullOrEmpty(name) && !Clashes(name))
            {
                sp.AddGroup(name);
                Fill();
            }
        }

        private void OnRename()
        {
            SpGroup group = Chosen();
            if (group == null) return;
            string name = AskText(this, "Rename Group", "New name for " + group.Name, group.Name);
            if (!string.IsNullOrEmpty(name) && !Clashes(name))
            {
                group.Name = name;
                Fill();
            }
        }

        private void OnDelete()
        {
            SpGroup group = Chosen();
            if (group == null) return;
            int used = PmSpFile.GroupUse(sp, group.Gid);
            string target = null;
            if (used > 0)
            {
                List<string> others = sp.Groups.Where(g => g != group).Select(g => g.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                if (others.Count == 0)
                {
                    Tell(this, "Delete Group", "Add another group for its parameters to go to first.");
                    return;
                }
                target = AskChoice(this, "Delete Group", used + " parameter(s) use this group. Move them to:", others);
                if (string.IsNullOrEmpty(target)) return;
            }
            if (!string.IsNullOrEmpty(target))
            {
                string gid = sp.GroupId(target);
                foreach (SpRow row in sp.LiveRows())
                    if (row.GroupId == group.Gid) row.GroupId = gid;
            }
            sp.Groups.Remove(group);
            Fill();
        }
    }

    public sealed class PmRenameWindow : PmDialog
    {
        private readonly IList<string> names;
        public string Find, Replace, PrefixText, SuffixText;

        public PmRenameWindow(PmThemed owner, IList<string> names)
            : base("Rename.xaml", "Rename", owner)
        {
            this.names = names;
            foreach (string box in new[] { "FindBox", "ReplaceBox", "PrefixBox", "SuffixBox" })
                E<TextBox>(box).TextChanged += (s, a) => OnChange();
            OnChange();
        }

        private void ReadValues()
        {
            Find = E<TextBox>("FindBox").Text;
            Replace = E<TextBox>("ReplaceBox").Text;
            PrefixText = E<TextBox>("PrefixBox").Text;
            SuffixText = E<TextBox>("SuffixBox").Text;
        }

        private void OnChange()
        {
            ReadValues();
            E<ListBox>("Preview").ItemsSource = names.Select(n => PmCore.RenamePreview(n, Find, Replace, PrefixText, SuffixText)).ToList();
        }

        protected override void OnYes()
        {
            ReadValues();
            Result = true;
            Win.Close();
        }
    }

    /// <summary>Add existing definitions from a shared parameter file to the project.</summary>
    public sealed class PmPickParamsWindow : PmDialog
    {
        private readonly HashSet<string> takenGuids, takenNames;
        private readonly List<DataRow> rows = new List<DataRow>();
        private readonly Dictionary<int, SpRow> spRows = new Dictionary<int, SpRow>();
        private readonly DataTable table;
        public string PathChosen = "";
        public List<SpRow> Chosen;

        public PmPickParamsWindow(PmThemed owner, string path, HashSet<string> takenGuids, HashSet<string> takenNames)
            : base("PickParams.xaml", "Add from Shared Parameter File", owner)
        {
            this.takenGuids = takenGuids;
            this.takenNames = takenNames;
            table = PmLists.MakeTable(PmLists.Col("rid", typeof(int)), PmLists.Col("tick", typeof(bool)), PmLists.Col("name", typeof(string)),
                                      PmLists.Col("ptype", typeof(string)), PmLists.Col("grp", typeof(string)), PmLists.Col("vis", typeof(string)));
            DataView view = table.DefaultView;
            view.RowFilter = "vis = '1'";
            E<DataGrid>("PickGrid").ItemsSource = view;
            E<Button>("BrowseBtn").Click += (s, a) => OnBrowse();
            E<TextBox>("SearchBox").TextChanged += RevoBIM.Helpers.TypingDelay.Wrap((s, a) => OnSearch());
            if (!string.IsNullOrEmpty(path) && File.Exists(path)) Load(path);
        }

        private void Load(string path)
        {
            SpFile sp = PmSpFile.ParseBytes(File.ReadAllBytes(path));
            PathChosen = path;
            E<TextBox>("PathBox").Text = path;
            table.Rows.Clear();
            rows.Clear();
            spRows.Clear();
            int skipped = 0;
            for (int index = 0; index < sp.Rows.Count; index++)
            {
                SpRow row = sp.Rows[index];
                if (takenGuids.Contains(row.Guid.ToLowerInvariant()) || takenNames.Contains(row.Name.ToLowerInvariant()))
                {
                    skipped++;
                    continue;
                }
                DataRow item = table.NewRow();
                item["rid"] = index;
                item["tick"] = false;
                item["name"] = row.Name;
                item["ptype"] = PmSpFile.TypeLabel(row.Dtype);
                item["grp"] = sp.GroupName(row.GroupId);
                item["vis"] = "1";
                table.Rows.Add(item);
                rows.Add(item);
                spRows[index] = row;
            }
            E<TextBlock>("CountText").Text = rows.Count + " available, " + skipped + " already in the project";
        }

        private void OnBrowse()
        {
            var dialog = new OpenFileDialog { Filter = "Shared parameter files (*.txt)|*.txt|All files (*.*)|*.*" };
            if (dialog.ShowDialog() == true)
            {
                try
                {
                    Load(dialog.FileName);
                }
                catch (Exception error)
                {
                    Tell(this, "Add from Shared Parameter File", "Could not read the file.\n\n" + error.Message);
                }
            }
        }

        private void OnSearch()
        {
            string search = E<TextBox>("SearchBox").Text;
            foreach (DataRow row in rows)
            {
                string flag = PmCore.WordsMatch(search, new object[] { row["name"], row["ptype"], row["grp"] }) ? "1" : "0";
                if (PmCore.ToText(row["vis"]) != flag) row["vis"] = flag;
            }
        }

        protected override void OnYes()
        {
            Chosen = rows.Where(r => (bool)r["tick"]).Select(r => spRows[(int)r["rid"]]).ToList();
            Result = true;
            Win.Close();
        }
    }
}
