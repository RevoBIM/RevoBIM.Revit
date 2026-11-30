using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using RevoBIM.Helpers;
using RevoBIM.Tools.SpaceCreator;

namespace RevoBIM.UI.SpaceCreator
{
    /// <summary>
    /// Palettes and the Auto / Dark / Light setting (port of sc_theme.py). Every brush is written onto the window's own
    /// resources, in front of Theme.xaml, so a palette swaps on an open window in place.
    /// </summary>
    public static class ScTheme
    {
        public static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "WinBg", "#3C4454" }, { "Bar", "#222933" }, { "Card", "#323C48" }, { "Head", "#323C48" }, { "Field", "#2D3441" },
            { "Edge", "#4D5666" }, { "EdgeStrong", "#515C6B" }, { "Hover", "#444E5E" }, { "HoverOverlay", "#FFFFFF" },
            { "Sel", "#3A7392" }, { "SelText", "#FFFFFF" }, { "Text", "#EEF0F4" }, { "Muted", "#B4BBC6" }, { "Disabled", "#7A8494" },
            { "Blue", "#7CC0F2" }, { "Orange", "#F5AC5E" }, { "Green", "#7AD394" }, { "Red", "#F99D98" }, { "OnAccent", "#1B1F24" },
            { "Thumb", "#5A6575" }, { "ThumbHover", "#6E7A8C" }, { "WashOrange", "#665341" }, { "WashGreen", "#365942" }, { "WashRed", "#61424B" },
        };

        public static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "WinBg", "#F3F4F6" }, { "Bar", "#E3E6EB" }, { "Card", "#FFFFFF" }, { "Head", "#E9ECF0" }, { "Field", "#FFFFFF" },
            { "Edge", "#CBD0D8" }, { "EdgeStrong", "#A9B1BC" }, { "Hover", "#E6EAF0" }, { "HoverOverlay", "#000000" },
            { "Sel", "#CFE2F6" }, { "SelText", "#13171C" }, { "Text", "#1E2228" }, { "Muted", "#525B67" }, { "Disabled", "#A0A7B1" },
            { "Blue", "#165FA0" }, { "Orange", "#8A4E08" }, { "Green", "#216A34" }, { "Red", "#A82219" }, { "OnAccent", "#FFFFFF" },
            { "Thumb", "#B7BEC8" }, { "ThumbHover", "#98A1AD" }, { "WashOrange", "#FBE6CC" }, { "WashGreen", "#D5EEDC" }, { "WashRed", "#F7D7D5" },
        };

        private static readonly Dictionary<string, SolidColorBrush> Cache = new Dictionary<string, SolidColorBrush>();

        public static SolidColorBrush Brush(string hex)
        {
            SolidColorBrush got;
            if (Cache.TryGetValue(hex, out got)) return got;
            try
            {
                got = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            }
            catch (Exception)
            {
                got = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));
            }
            got.Freeze();
            Cache[hex] = got;
            return got;
        }

        /// <summary>Writes a palette onto a window, the scroll-corner and selection system brushes included.</summary>
        public static void Apply(FrameworkElement element, string resolved)
        {
            Dictionary<string, string> palette = resolved == "light" ? Light : Dark;
            foreach (KeyValuePair<string, string> entry in palette) element.Resources[entry.Key] = Brush(entry.Value);
            try
            {
                element.Resources[SystemColors.ControlBrushKey] = Brush(palette["WinBg"]);
                element.Resources[SystemColors.WindowBrushKey] = Brush(palette["Field"]);
                element.Resources[SystemColors.HighlightBrushKey] = Brush(palette["Sel"]);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>
    /// Window chrome shared by every Space Creator window (port of sc_chrome.py): the layout's &lt;!--HEADER--&gt; and
    /// &lt;!--GRIPS--&gt; markers are replaced with one header (tool icon, RevoBIM in blue, the title in orange, the theme
    /// chip, the version, shrink, full screen, close) and eight resize grips, Theme.xaml is merged and the palette laid
    /// on top. Shrink to taskbar is the shared <see cref="WindowDrawer"/>.
    /// </summary>
    public sealed class ScChrome
    {
        public const string LayoutPrefix = "RevoBIM.UI.SpaceCreator.Layouts.";
        public const string IconResource = "RevoBIM.Resources.SpaceCreator.icon.png";

        private const string HeaderXaml = @"
    <Border Name=""HeaderBar"" Grid.Row=""0"" Background=""{DynamicResource Bar}""
            CornerRadius=""6,6,0,0"" Height=""58"">
      <Grid Margin=""12,0,8,0"">
        <Grid.ColumnDefinitions>
          <ColumnDefinition Width=""Auto""/>
          <ColumnDefinition Width=""*""/>
          <ColumnDefinition Width=""Auto""/>
          <ColumnDefinition Width=""Auto""/>
          <ColumnDefinition Width=""Auto""/>
          <ColumnDefinition Width=""Auto""/>
          <ColumnDefinition Width=""Auto""/>
        </Grid.ColumnDefinitions>
        <Image Name=""HeaderIcon"" Grid.Column=""0"" Width=""32"" Height=""32"" Margin=""0,0,10,0""
               VerticalAlignment=""Center""/>
        <StackPanel Grid.Column=""1"" VerticalAlignment=""Center"">
          <TextBlock Name=""HeaderBrand"" Text=""RevoBIM"" FontSize=""20"" FontWeight=""Bold""
                     Foreground=""{DynamicResource Blue}"" HorizontalAlignment=""Left""/>
          <TextBlock Name=""HeaderTitle"" Text=""__TITLE__"" FontSize=""14.5"" Margin=""0,-3,0,0""
                     Foreground=""{DynamicResource Orange}""/>
        </StackPanel>
        <Button Name=""ThemeChip"" Grid.Column=""2"" Style=""{DynamicResource ChipButton}""
                Content=""Auto"" Margin=""0,0,12,0"" VerticalAlignment=""Center""
                ToolTip=""Theme: Auto follows Revit's canvas. Click for Dark, then Light.""/>
        <TextBlock Name=""VersionText"" Grid.Column=""3"" Text=""v__VERSION__"" FontSize=""12""
                   Foreground=""{DynamicResource Muted}"" VerticalAlignment=""Center""
                   Margin=""0,0,10,0""/>
        <Button Name=""ShrinkBtn"" Grid.Column=""4"" Style=""{DynamicResource ShrinkButton}""
                ToolTip=""Shrink to taskbar (Ctrl+Shift+H)""/>
        <Button Name=""FullBtn"" Grid.Column=""5"" Style=""{DynamicResource FullButton}""
                ToolTip=""Full screen (F11, or double click the header)""/>
        <Button Name=""CloseBtn"" Grid.Column=""6"" Style=""{DynamicResource CloseButton}""
                ToolTip=""Close""/>
      </Grid>
    </Border>
";

        private const string GripsXaml = @"
  <Grid Name=""Grips"">
    <Thumb Name=""GripLeft"" Width=""6"" HorizontalAlignment=""Left"" Cursor=""SizeWE"" Opacity=""0"" Margin=""0,8,0,8""/>
    <Thumb Name=""GripRight"" Width=""6"" HorizontalAlignment=""Right"" Cursor=""SizeWE"" Opacity=""0"" Margin=""0,8,0,8""/>
    <Thumb Name=""GripTop"" Height=""5"" VerticalAlignment=""Top"" Cursor=""SizeNS"" Opacity=""0"" Margin=""8,0,8,0""/>
    <Thumb Name=""GripBottom"" Height=""6"" VerticalAlignment=""Bottom"" Cursor=""SizeNS"" Opacity=""0"" Margin=""8,0,8,0""/>
    <Thumb Name=""GripTopLeft"" Width=""8"" Height=""8"" HorizontalAlignment=""Left"" VerticalAlignment=""Top"" Cursor=""SizeNWSE"" Opacity=""0""/>
    <Thumb Name=""GripTopRight"" Width=""8"" Height=""8"" HorizontalAlignment=""Right"" VerticalAlignment=""Top"" Cursor=""SizeNESW"" Opacity=""0""/>
    <Thumb Name=""GripBottomLeft"" Width=""10"" Height=""10"" HorizontalAlignment=""Left"" VerticalAlignment=""Bottom"" Cursor=""SizeNESW"" Opacity=""0""/>
    <Thumb Name=""GripBottomRight"" Width=""10"" Height=""10"" HorizontalAlignment=""Right"" VerticalAlignment=""Bottom"" Cursor=""SizeNWSE"" Opacity=""0""/>
  </Grid>
";

        private static readonly string[][] Grips =
        {
            new[] { "GripLeft", "-1", "0" }, new[] { "GripRight", "1", "0" }, new[] { "GripTop", "0", "-1" }, new[] { "GripBottom", "0", "1" },
            new[] { "GripTopLeft", "-1", "-1" }, new[] { "GripTopRight", "1", "-1" }, new[] { "GripBottomLeft", "-1", "1" }, new[] { "GripBottomRight", "1", "1" },
        };

        /// <summary>Parked-bar bookkeeping for the shared drawer.</summary>
        public static readonly ChromeConfig DrawerConfig = new ChromeConfig { LayoutPrefix = LayoutPrefix, Version = ScSettings.Version };

        /// <summary>Every open Space Creator window, so the chip on any of them repaints all.</summary>
        private static readonly List<ScChrome> Open = new List<ScChrome>();

        /// <summary>The stored theme setting: follow, dark or light.</summary>
        public static string Setting = "follow";

        public readonly Window Win;
        public readonly ScChrome Owner;
        public readonly WindowDrawer Drawer;
        public string Resolved;
        public bool Busy;
        private bool full;
        private double[] savedBounds;
        private readonly Button chip;
        private readonly FrameworkElement body;

        public static void LoadSetting()
        {
            string s = ScSettings.Get("theme");
            Setting = s == "dark" || s == "light" || s == "follow" ? s : "follow";
        }

        public static string ResolveNow()
        {
            return RevoChrome.ResolveTheme(Setting, ChromeConfig.CanvasIsDark());
        }

        public static string ReadLayout(string name)
        {
            return ThemedWindow.ReadResource(LayoutPrefix + name);
        }

        /// <summary>A layout's text with the shared header and grips injected.</summary>
        public static string Expand(string text, string title)
        {
            text = text.Replace("<!--HEADER-->", HeaderXaml.Replace("__TITLE__", title));
            text = text.Replace("<!--GRIPS-->", GripsXaml);
            return text.Replace("__VERSION__", ScSettings.Version);
        }

        public ScChrome(string layout, string title, ScChrome owner, IntPtr revitHandle)
        {
            Win = (Window)XamlReader.Parse(Expand(ReadLayout(layout), title));
            Owner = owner;
            try
            {
                Win.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(ReadLayout("Theme.xaml")));
            }
            catch (Exception ex)
            {
                ScLog.Write("theme: Theme.xaml did not load: " + ex.Message);
            }
            Paint(ResolveNow());
            Open.Add(this);

            var header = (Border)Win.FindName("HeaderBar");
            body = Win.FindName("Body") as FrameworkElement;
            var grips = Win.FindName("Grips") as UIElement;
            chip = Win.FindName("ThemeChip") as Button;
            var shrink = Win.FindName("ShrinkBtn") as Button;
            var siblings = new List<UIElement>();
            var panel = header.Parent as Panel;
            if (panel != null)
                foreach (UIElement child in panel.Children)
                    if (!ReferenceEquals(child, header)) siblings.Add(child);
            Drawer = new WindowDrawer(DrawerConfig, Win, header, panel, shrink, null, null, grips, siblings);

            if (owner != null)
            {
                try
                {
                    Win.Owner = owner.Win;
                    Drawer.SetOwner(owner.Drawer);
                    Win.WindowStartupLocation = owner.Drawer.Parked ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
                }
                catch (Exception)
                {
                }
            }
            else if (revitHandle != IntPtr.Zero)
            {
                try
                {
                    new WindowInteropHelper(Win).Owner = revitHandle;
                }
                catch (Exception)
                {
                }
            }

            var icon = Win.FindName("HeaderIcon") as Image;
            ThemedWindow.LoadIcon(icon, IconResource);
            // Three slow clicks on the RevoBIM logo open the RevoBIM Arcade - main window only.
            if (owner == null) EggHook.Attach(Win, () => Resolved, icon);

            header.MouseLeftButtonDown += OnHeaderDown;
            if (chip != null) chip.Click += (s, a) => CycleTheme();
            var fullBtn = Win.FindName("FullBtn") as Button;
            if (fullBtn != null) fullBtn.Click += (s, a) => ToggleFull();
            var close = Win.FindName("CloseBtn") as Button;
            if (close != null) close.Click += (s, a) => Win.Close();
            foreach (string[] g in Grips)
            {
                var thumb = Win.FindName(g[0]) as Thumb;
                if (thumb == null) continue;
                int h = int.Parse(g[1]), v = int.Parse(g[2]);
                thumb.DragDelta += (s, a) => Resize(h, v, a);
            }
            Win.PreviewKeyDown += OnKey;
            Win.Activated += (s, a) =>
            {
                if (Setting == "follow" && ResolveNow() != Resolved) RepaintAll();
            };
            Win.Closed += (s, a) => Open.Remove(this);
        }

        public FrameworkElement Find(string name)
        {
            return Win.FindName(name) as FrameworkElement;
        }

        public void Paint(string resolved)
        {
            Resolved = resolved;
            ScTheme.Apply(Win, resolved);
            try
            {
                if (chip != null) chip.Content = RevoChrome.ThemeChipText(Setting);
            }
            catch (Exception)
            {
            }
        }

        public static void RepaintAll()
        {
            string resolved = ResolveNow();
            foreach (ScChrome c in new List<ScChrome>(Open))
            {
                try
                {
                    c.Paint(resolved);
                }
                catch (Exception)
                {
                }
            }
        }

        private void CycleTheme()
        {
            Setting = RevoChrome.NextTheme(Setting);
            ScSettings.Set("theme", Setting);
            ScLog.Write("theme -> " + Setting);
            RepaintAll();
        }

        private void OnHeaderDown(object sender, MouseButtonEventArgs args)
        {
            try
            {
                if (args.ClickCount == 2)
                {
                    if (!Drawer.OnHeaderDoubleClick()) ToggleFull();
                    args.Handled = true;
                    return;
                }
                // DragMove is a modal message loop; never start one while a run holds Revit
                if (Busy || !Drawer.CanDrag()) return;
                if (full)
                {
                    full = false;
                    savedBounds = null;
                }
                Win.DragMove();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>By bounds, never Maximized: maximising a borderless window covers the taskbar.</summary>
        public void ToggleFull()
        {
            if (Drawer.Parked)
            {
                Drawer.Expand();
                return;
            }
            if (!full)
            {
                savedBounds = new[] { Win.Left, Win.Top, Win.Width, Win.Height };
                double l, t, r, b;
                RevoChrome.WorkArea(Win, out l, out t, out r, out b);
                Win.Left = l;
                Win.Top = t;
                Win.Width = r - l;
                Win.Height = b - t;
                full = true;
            }
            else
            {
                if (savedBounds != null)
                {
                    Win.Width = savedBounds[2];
                    Win.Height = savedBounds[3];
                    Win.Left = savedBounds[0];
                    Win.Top = savedBounds[1];
                }
                full = false;
            }
        }

        private void Resize(int horizontal, int vertical, DragDeltaEventArgs args)
        {
            try
            {
                if (Drawer.Parked || Drawer.Sliding) return;
                full = false;
                double dx = args.HorizontalChange, dy = args.VerticalChange;
                double width = double.IsNaN(Win.Width) ? Win.ActualWidth : Win.Width;
                double height = double.IsNaN(Win.Height) ? Win.ActualHeight : Win.Height;
                if (horizontal < 0 && width - dx >= Win.MinWidth)
                {
                    Win.Left += dx;
                    Win.Width = width - dx;
                }
                else if (horizontal > 0 && width + dx >= Win.MinWidth) Win.Width = width + dx;
                if (vertical < 0 && height - dy >= Win.MinHeight)
                {
                    Win.Top += dy;
                    Win.Height = height - dy;
                }
                else if (vertical > 0 && height + dy >= Win.MinHeight) Win.Height = height + dy;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Ctrl+Shift+H shrinks / reopens; while parked Escape, Enter and F11 reopen; F11 is full screen. Escape never closes.</summary>
        private void OnKey(object sender, KeyEventArgs args)
        {
            try
            {
                Key key = args.Key == Key.System ? args.SystemKey : args.Key;
                if (Drawer.OnKey(key, RevoChrome.CtrlDown(), RevoChrome.ShiftDown()))
                {
                    args.Handled = true;
                    return;
                }
                if (key == Key.F11)
                {
                    ToggleFull();
                    args.Handled = true;
                }
            }
            catch (Exception)
            {
            }
        }

        /// <summary>During a run the body and the other header buttons go deaf; the shrink button stays live.</summary>
        public void SetBusy(bool busy)
        {
            Busy = busy;
            Drawer.Busy = busy;
            try
            {
                if (body != null) body.IsHitTestVisible = !busy;
                foreach (string name in new[] { "ThemeChip", "FullBtn", "CloseBtn" })
                {
                    var el = Win.FindName(name) as UIElement;
                    if (el != null) el.IsHitTestVisible = !busy;
                }
            }
            catch (Exception)
            {
            }
        }

        public void Show()
        {
            Win.Show();
        }

        public bool? ShowModal()
        {
            return Win.ShowDialog();
        }
    }

    /// <summary>A table column: key, heading, star width and minimum (sc_ui.Column).</summary>
    public sealed class ScColumn
    {
        public string Key;
        public string Label;
        public double Star;
        public double MinWidth;
        public bool Sortable;

        public ScColumn(string key, string label, double star = 1.0, double minWidth = 80, bool sortable = true)
        {
            Key = key;
            Label = label;
            Star = star;
            MinWidth = minWidth;
            Sortable = sortable;
        }
    }

    /// <summary>
    /// Table building shared by the Manage grid and the dialogs (port of sc_ui.py). Rows are WPF elements built in code;
    /// headings and rows come from the same column table. Colours are resource references, never local brushes, so a
    /// palette swap reaches them.
    /// </summary>
    public static class ScTable
    {
        public static void Paint(FrameworkElement element, DependencyProperty property, string key)
        {
            element.SetResourceReference(property, key);
        }

        public static void DefineColumns(Grid grid, IList<ScColumn> columns)
        {
            grid.ColumnDefinitions.Clear();
            foreach (ScColumn c in columns)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(c.Star, GridUnitType.Star), MinWidth = c.MinWidth });
        }

        public static Grid RowGrid(IList<ScColumn> columns)
        {
            var grid = new Grid();
            DefineColumns(grid, columns);
            return grid;
        }

        public static TextBlock TextCell(Grid grid, int index, string text, string key = "Text", bool bold = false)
        {
            var block = new TextBlock
            {
                Text = text ?? "",
                Margin = new Thickness(6, 1, 6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Paint(block, TextBlock.ForegroundProperty, key);
            if (block.Text.Length > 28) block.ToolTip = block.Text;
            if (bold) block.FontWeight = FontWeights.SemiBold;
            Grid.SetColumn(block, index);
            grid.Children.Add(block);
            return block;
        }

        /// <summary>A list row; the wash (WashOrange / WashRed / WashGreen) goes on the item's own background.</summary>
        public static ListBoxItem RowItem(UIElement content, string wash = null, object tag = null)
        {
            var item = new ListBoxItem { Content = content };
            if (!string.IsNullOrEmpty(wash)) Paint(item, Control.BackgroundProperty, wash);
            if (tag != null) item.Tag = tag;
            return item;
        }

        public static ListBoxItem GroupItem(string label, int count)
        {
            var border = new Border { Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(-8, -5, -8, -5) };
            Paint(border, Border.BackgroundProperty, "Head");
            var block = new TextBlock { Text = label + "   (" + count + ")", FontWeight = FontWeights.Bold };
            Paint(block, TextBlock.ForegroundProperty, "Blue");
            border.Child = block;
            return new ListBoxItem { Content = border, IsEnabled = false };
        }
    }

    /// <summary>Column headings as buttons: click sorts by it, again reverses; the sorted heading carries ^ or v.</summary>
    public sealed class ScSortHeader
    {
        private readonly IList<ScColumn> columns;
        private readonly Action onSort;
        private readonly Dictionary<string, Button> buttons = new Dictionary<string, Button>();
        public string Key;
        public bool Descending;

        public ScSortHeader(Grid grid, IList<ScColumn> columns, Action onSort, string key = null)
        {
            this.columns = columns;
            this.onSort = onSort;
            Key = key ?? columns[0].Key;
            ScTable.DefineColumns(grid, columns);
            grid.Children.Clear();
            for (int i = 0; i < columns.Count; i++)
            {
                ScColumn c = columns[i];
                var button = new Button { Content = c.Label, Tag = c.Key };
                ScTable.Paint(button, FrameworkElement.StyleProperty, "HeadButton");
                if (c.Sortable) button.Click += Clicked;
                else button.IsHitTestVisible = false;
                Grid.SetColumn(button, i);
                grid.Children.Add(button);
                buttons[c.Key] = button;
            }
            Relabel();
        }

        private void Clicked(object sender, RoutedEventArgs args)
        {
            string key = (string)((Button)sender).Tag;
            if (key == Key) Descending = !Descending;
            else
            {
                Key = key;
                Descending = false;
            }
            Relabel();
            onSort();
        }

        private void Relabel()
        {
            foreach (ScColumn c in columns)
            {
                string label = c.Label;
                if (c.Key == Key) label += Descending ? "  v" : "  ^";
                buttons[c.Key].Content = label;
            }
        }
    }
}
