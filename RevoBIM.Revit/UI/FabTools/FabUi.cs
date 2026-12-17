using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.UI.FabTools
{
    /// <summary>The Fabrication Tools palette: Revit's dark slate like the other RevoBIM tools, or light, following Revit's theme.</summary>
    public sealed class FabPalette
    {
        public bool Dark;
        public Brush Bg, Card, Field, Bar, Text, Sub, Accent, Orange, Line, Bad, Good;

        public static FabPalette Current()
        {
            bool dark = false;
            try { dark = UIThemeManager.CurrentTheme == UITheme.Dark; } catch (Exception) { }
            Func<string, Brush> b = hex =>
            {
                var br = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                br.Freeze();
                return br;
            };
            return dark
                ? new FabPalette
                {
                    Dark = true, Bg = b("#3C4454"), Card = b("#343C4A"), Field = b("#2D3441"), Bar = b("#222933"),
                    Text = b("#E8ECF2"), Sub = b("#A9B3C2"), Accent = b("#5AAEEB"), Orange = b("#F58C1E"), Line = b("#4A5366"),
                    Bad = b("#FF7A6E"), Good = b("#7CD38A"),
                }
                : new FabPalette
                {
                    Bg = b("#F4F6F9"), Card = b("#FFFFFF"), Field = b("#FFFFFF"), Bar = b("#E3E8EF"),
                    Text = b("#1E2530"), Sub = b("#5B6575"), Accent = b("#1E6EBE"), Orange = b("#E07A10"), Line = b("#C9D1DC"),
                    Bad = b("#C0392B"), Good = b("#2E8B57"),
                };
        }
    }

    /// <summary>
    /// A small code-built window for the Fabrication Tools: header with the tool's icon (the logo easter egg is armed on
    /// it), a scrolling body of labelled rows and a button bar. Owned by Revit.
    /// </summary>
    public class FabWindow : Window
    {
        public readonly FabPalette P;
        public readonly StackPanel Body;
        public readonly StackPanel Buttons;
        public readonly TextBlock Status;
        private readonly Image _logo;

        public FabWindow(string title, string subtitle, string iconTool, string version, double width, UIApplication uiapp)
        {
            P = FabPalette.Current();
            Title = "RevoBIM " + title;
            Width = width;
            SizeToContent = SizeToContent.Height;
            MaxHeight = SystemParameters.WorkArea.Height - 40;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            Background = P.Bg;
            Foreground = P.Text;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12.5;
            ShowInTaskbar = false;

            var root = new DockPanel();

            // header
            var header = new Border { Background = P.Bar, Padding = new Thickness(12, 8, 12, 8) };
            var hd = new DockPanel();
            _logo = new Image { Width = 34, Height = 34, Source = Icon(iconTool), Cursor = Cursors.Hand };
            var logoHost = new Border { Child = _logo, Background = Brushes.Transparent, Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(logoHost, Dock.Left);
            hd.Children.Add(logoHost);
            var ver = new TextBlock { Text = "v" + version, Foreground = P.Sub, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(ver, Dock.Right);
            hd.Children.Add(ver);
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = P.Text });
            if (!string.IsNullOrEmpty(subtitle))
                titles.Children.Add(new TextBlock { Text = subtitle, Foreground = P.Sub, TextWrapping = TextWrapping.Wrap });
            hd.Children.Add(titles);
            header.Child = hd;
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // button bar
            var bar = new Border { Background = P.Bar, Padding = new Thickness(12, 8, 12, 8) };
            var barDock = new DockPanel();
            Buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            DockPanel.SetDock(Buttons, Dock.Right);
            barDock.Children.Add(Buttons);
            Status = new TextBlock { Foreground = P.Sub, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) };
            barDock.Children.Add(Status);
            bar.Child = barDock;
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            Body = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
            root.Children.Add(new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;

            try { if (uiapp != null) RevoChrome.OwnToRevit(this, uiapp); } catch (Exception) { }
            try { EggHook.Attach(this, () => P.Dark ? "dark" : "light", logoHost); } catch (Exception) { }
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { DialogResultSafe(false); Close(); } };
        }

        private void DialogResultSafe(bool value)
        {
            try { DialogResult = value; } catch (InvalidOperationException) { }
        }

        /// <summary>Close with OK from a modal window.</summary>
        public void Ok() { DialogResultSafe(true); Close(); }

        public static new ImageSource Icon(string tool)
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("RevoBIM.Resources." + tool + ".icon.png"))
                {
                    if (s == null) return null;
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.StreamSource = s;
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.EndInit();
                    img.Freeze();
                    return img;
                }
            }
            catch (Exception) { return null; }
        }

        // ------------------------------------------------------------------ building blocks

        public TextBlock Heading(string text)
        {
            var t = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Foreground = P.Accent, Margin = new Thickness(0, 10, 0, 4) };
            Body.Children.Add(t);
            return t;
        }

        public TextBlock Note(string text, Panel into = null)
        {
            var t = new TextBlock { Text = text, Foreground = P.Sub, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) };
            (into ?? Body).Children.Add(t);
            return t;
        }

        /// <summary>A label on the left and a control on the right.</summary>
        public UIElement Row(string label, UIElement control, Panel into = null)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var l = new TextBlock { Text = label, Foreground = P.Text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            g.Children.Add(l);
            Grid.SetColumn((UIElement)control, 1);
            g.Children.Add(control);
            (into ?? Body).Children.Add(g);
            return g;
        }

        public ComboBox Combo(IEnumerable<string> items, string selected = null)
        {
            var c = new ComboBox { MinWidth = 120, Padding = new Thickness(4, 2, 4, 2) };
            foreach (string s in items) c.Items.Add(s);
            if (selected != null && c.Items.Contains(selected)) c.SelectedItem = selected;
            else if (c.Items.Count > 0) c.SelectedIndex = 0;
            return c;
        }

        public TextBox Box(string text, double width = 90)
        {
            return new TextBox
            {
                Text = text, Width = width, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(4, 2, 4, 2),
                Background = P.Field, Foreground = P.Text, BorderBrush = P.Line, CaretBrush = P.Text,
            };
        }

        public CheckBox Check(string text, bool on, Panel into = null)
        {
            var c = new CheckBox { Content = text, IsChecked = on, Foreground = P.Text, Margin = new Thickness(0, 3, 0, 3) };
            (into ?? Body).Children.Add(c);
            return c;
        }

        public RadioButton Radio(string group, string text, bool on, Panel into = null)
        {
            var r = new RadioButton { GroupName = group, Content = text, IsChecked = on, Foreground = P.Text, Margin = new Thickness(0, 3, 0, 3) };
            (into ?? Body).Children.Add(r);
            return r;
        }

        public Button AddButton(string text, bool primary, RoutedEventHandler click)
        {
            var b = new Button
            {
                Content = text, MinWidth = 86, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(6, 0, 0, 0),
                Background = primary ? P.Accent : P.Card, Foreground = primary ? Brushes.White : P.Text, BorderBrush = P.Line,
                IsDefault = primary,
            };
            b.Click += click;
            Buttons.Children.Add(b);
            return b;
        }

        public static double Num(TextBox tb, double fallback)
        {
            double d;
            string s = (tb.Text ?? "").Trim().Replace(',', '.');
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : fallback;
        }

        public static string N(double v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }
    }
}
