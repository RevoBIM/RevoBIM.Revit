using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RevoBIM.IfcConverter;

namespace RevoBIM.NightShift
{
    /// <summary>The few controls the windows are put together from, in the colours of every RevoBIM tool (Shared\Theme.xaml).</summary>
    internal static class Ui
    {
        internal static Window Window(string title, double width, double height)
        {
            return new Window { Title = title, Width = width, Height = height, FontFamily = new FontFamily("Segoe UI"), FontSize = 12.5, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        }

        internal static TextBlock Text(string text, double size = 12.5, bool bold = false, string colour = null)
        {
            var block = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            if (bold) block.FontWeight = FontWeights.SemiBold;
            if (colour != null) block.SetResourceReference(TextBlock.ForegroundProperty, colour);
            return block;
        }

        internal static TextBlock Muted(string text) { return Text(text, 11.5, false, "MutedBrush"); }

        internal static Button Button(string text, Action click, string style = "BaseButton", string tip = null)
        {
            var button = new Button { Content = text, ToolTip = tip, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            button.SetResourceReference(FrameworkElement.StyleProperty, style);
            button.Click += (s, e) => click();
            return button;
        }

        /// <summary>A sun, for a wake-up, and a crescent moon, for a shift: drawn, in the colour of the button's own text.</summary>
        internal const string SunIcon = "M 8,4.5 A 3.5,3.5 0 1 0 8,11.5 A 3.5,3.5 0 1 0 8,4.5 Z M 7.3,0 H 8.7 V 2.6 H 7.3 Z M 7.3,13.4 H 8.7 V 16 H 7.3 Z M 0,7.3 V 8.7 H 2.6 V 7.3 Z M 13.4,7.3 V 8.7 H 16 V 7.3 Z M 1.85,2.85 L 2.85,1.85 L 4.7,3.7 L 3.7,4.7 Z M 11.3,12.3 L 12.3,11.3 L 14.15,13.15 L 13.15,14.15 Z M 1.85,13.15 L 3.7,11.3 L 4.7,12.3 L 2.85,14.15 Z M 11.3,3.7 L 13.15,1.85 L 14.15,2.85 L 12.3,4.7 Z";
        internal const string MoonIcon = "M 9.5,0.6 A 7.6,7.6 0 1 0 15.4,10.6 A 6.4,6.4 0 0 1 9.5,0.6 Z";

        /// <summary>A button with a drawn icon before its text.</summary>
        internal static Button Button(string icon, string text, Action click, string style = "BaseButton", string tip = null)
        {
            Button button = Button(text, click, style, tip);
            var glyph = new System.Windows.Shapes.Path { Data = Geometry.Parse(icon), Width = 14, Height = 14, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            glyph.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding("Foreground") { Source = button });
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            button.Content = Row(glyph, label);
            return button;
        }

        internal static StackPanel Row(params UIElement[] parts) { return Stack(Orientation.Horizontal, parts); }
        internal static StackPanel Column(params UIElement[] parts) { return Stack(Orientation.Vertical, parts); }

        private static StackPanel Stack(Orientation way, UIElement[] parts)
        {
            var panel = new StackPanel { Orientation = way };
            foreach (UIElement part in parts) panel.Children.Add(part);
            return panel;
        }

        /// <summary>A label, with its control in the rest of the line.</summary>
        internal static FrameworkElement Field(string label, FrameworkElement control, double wide = 130)
        {
            var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var name = Text(label);
            name.Width = wide;
            DockPanel.SetDock(name, Dock.Left);
            row.Children.Add(name);
            row.Children.Add(control);
            return row;
        }

        internal static Border Card(params UIElement[] parts)
        {
            var card = new Border { Child = Column(parts), Margin = new Thickness(0, 0, 0, 10) };
            card.SetResourceReference(FrameworkElement.StyleProperty, "Card");
            return card;
        }

        internal static ComboBox Combo(IEnumerable<KeyValuePair<string, string>> choices, string chosen, double width = double.NaN)
        {
            var combo = new ComboBox { Width = width, HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
            Fill(combo, choices, chosen);
            return combo;
        }

        internal static void Fill(ComboBox combo, IEnumerable<KeyValuePair<string, string>> choices, string chosen)
        {
            combo.Items.Clear();
            foreach (var choice in choices) combo.Items.Add(new ComboBoxItem { Content = choice.Value, Tag = choice.Key });
            combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == chosen);
        }

        internal static string Chosen(ComboBox combo) { return (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? ""; }
        internal static KeyValuePair<string, string> Choice(string key, string text) { return new KeyValuePair<string, string>(key, text); }
        internal static CheckBox Tick(string text, bool on, string tip = null) { return new CheckBox { Content = text, IsChecked = on, ToolTip = tip, Margin = new Thickness(0, 8, 18, 0), VerticalAlignment = VerticalAlignment.Center }; }
        /// <summary>A routine's own icon, as on the ribbon.</summary>
        internal static Image Icon(string kind, double size)
        {
            var image = new Image { Source = Picture(kind), Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            return image;
        }

        internal static ImageSource Picture(string kind) { return new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/RevoBIM.NightShift;component/shared/" + kind + ".png")); }

        internal static T Spaced<T>(T element, double left, double top, double right, double bottom) where T : FrameworkElement { element.Margin = new Thickness(left, top, right, bottom); return element; }
        internal static T Shown<T>(T element, bool shown) where T : UIElement { element.Visibility = shown ? Visibility.Visible : Visibility.Collapsed; return element; }

        internal static ScrollViewer Scroll(UIElement content) { return new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false }; }

        /// <summary>The body of a window over a line of buttons.</summary>
        internal static Grid Page(UIElement body, UIElement foot)
        {
            var grid = new Grid { Margin = new Thickness(16, 12, 16, 14) };
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.Children.Add(body);
            Grid.SetRow(foot, 1);
            grid.Children.Add(foot);
            return grid;
        }

        /// <summary>
        /// A question that answers itself: the first button is what happens when the time runs out. Returns the button's number.
        /// Closing the window is the last button, which is always the one that does nothing.
        /// </summary>
        internal static int Countdown(string heading, Func<string, string> text, int seconds, params string[] buttons)
        {
            Window window = CountdownWindow(heading, text, seconds, buttons, out Func<int> answer);
            window.ShowDialog();
            return answer();
        }

        internal static Window CountdownWindow(string heading, Func<string, string> text, int seconds, string[] buttons, out Func<int> answer)
        {
            int given = buttons.Length - 1;
            DateTime end = DateTime.Now.AddSeconds(seconds);
            string Left() { TimeSpan left = end - DateTime.Now; return left.TotalSeconds <= 0 ? "0:00" : ((int)left.TotalMinutes) + ":" + left.Seconds.ToString("00"); }
            Window window = Window("RevoBIM Night Shift", 500, double.NaN);
            window.SizeToContent = SizeToContent.Height;
            window.ResizeMode = ResizeMode.NoResize;
            window.Topmost = window.ShowInTaskbar = true;
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            TextBlock body = Text(text(Left()));
            StackPanel row = Spaced(Row(), 0, 18, 0, 0);
            row.HorizontalAlignment = HorizontalAlignment.Right;
            for (int index = buttons.Length - 1; index >= 0; index--)
            {
                int mine = index;
                row.Children.Add(Button(buttons[index], () => { given = mine; window.Close(); }, index == 0 ? "GreenButton" : "BaseButton"));
            }
            window.Content = Spaced(Column(Spaced(Text(heading, 15, true), 0, 0, 0, 8), body, row), 18, 14, 10, 16);
            Shell.Dress(window, Settings.Title, false);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (s, e) =>
            {
                body.Text = text(Left());
                if (DateTime.Now < end) return;
                given = 0;
                window.Close();
            };
            timer.Start();
            window.Closed += (s, e) => timer.Stop();
            answer = () => given;
            return window;
        }
    }

    /// <summary>A text box with a list of what could go in it. Anything else can be typed too.</summary>
    internal sealed class Suggest : Grid
    {
        internal readonly TextBox Box = new TextBox { VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 30 };
        private readonly Func<IEnumerable<string>> choices;
        private readonly bool many;
        private readonly Popup popup = new Popup { Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        private readonly ListBox list = new ListBox { MaxHeight = 300 };

        /// <param name="many">Several, separated by semicolons: choosing one adds it, or takes it away again.</param>
        internal Suggest(string text, Func<IEnumerable<string>> choices, bool many = false)
        {
            this.choices = choices;
            this.many = many;
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Box.Text = text;
            Children.Add(Box);
            Button open = Ui.Spaced(Ui.Button("▾", Open, "BaseButton", "Choose from the list"), 4, 0, 0, 0);
            open.Padding = new Thickness(8, 3, 8, 3);
            SetColumn(open, 1);
            Children.Add(open);
            popup.PlacementTarget = Box;
            popup.Child = list;
            Children.Add(popup);
            list.PreviewMouseLeftButtonUp += (s, e) => { if (list.SelectedItem is ListBoxItem item && item.IsMouseOver && item.Tag is string value) Take(value); };
            list.KeyDown += (s, e) => { if (e.Key == Key.Enter && list.SelectedItem is ListBoxItem item && item.Tag is string value) Take(value); };
        }

        internal string Value { get { return Box.Text.Trim(); } }

        private List<string> Now() { return Box.Text.Split(';').Select(part => part.Trim()).Where(part => part.Length > 0).ToList(); }

        private void Open()
        {
            Show();
            list.MinWidth = ActualWidth;
            popup.IsOpen = true;
        }

        private void Show()
        {
            list.Items.Clear();
            List<string> now = Now();
            foreach (string choice in choices()) list.Items.Add(new ListBoxItem { Content = many && now.Contains(choice, StringComparer.OrdinalIgnoreCase) ? "✓  " + choice : choice, Tag = choice });
            if (list.Items.Count == 0) list.Items.Add(new ListBoxItem { Content = "Nothing to choose from. Type it, or press Night Shift in Revit with the model open.", IsEnabled = false });
        }

        private void Take(string value)
        {
            if (!many)
            {
                Box.Text = value;
                popup.IsOpen = false;
                return;
            }
            List<string> now = Now();
            if (now.RemoveAll(one => string.Equals(one, value, StringComparison.OrdinalIgnoreCase)) == 0) now.Add(value);
            Box.Text = string.Join("; ", now);
            Show();
        }
    }
}
