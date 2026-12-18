using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    /// <summary>The wake-ups' buttons on the main page: a card that rises under the mouse and sinks when pressed, with a picture or the name's letters.</summary>
    internal static class Tiles
    {
        internal const double Width = 252, Height = 150;

        // Raised: a shadow under it. Under the mouse it lifts and its edge lights up; pressed, it goes down onto the page.
        private const string Template =
            "<ControlTemplate TargetType=\"Button\" xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" +
            "<Border x:Name=\"face\" CornerRadius=\"10\" Background=\"{DynamicResource CardBrush}\" BorderBrush=\"{DynamicResource EdgeBrush}\" BorderThickness=\"1\" SnapsToDevicePixels=\"True\">" +
            "<Border.RenderTransform><TranslateTransform Y=\"0\"/></Border.RenderTransform>" +
            "<Border.Effect><DropShadowEffect BlurRadius=\"14\" ShadowDepth=\"4\" Direction=\"270\" Opacity=\"0.38\" Color=\"#000000\"/></Border.Effect>" +
            "<ContentPresenter Margin=\"{TemplateBinding Padding}\" HorizontalAlignment=\"Stretch\" VerticalAlignment=\"Stretch\"/></Border>" +
            "<ControlTemplate.Triggers>" +
            "<Trigger Property=\"IsMouseOver\" Value=\"True\">" +
            "<Setter TargetName=\"face\" Property=\"BorderBrush\" Value=\"{DynamicResource BlueBrush}\"/>" +
            "<Setter TargetName=\"face\" Property=\"RenderTransform\"><Setter.Value><TranslateTransform Y=\"-3\"/></Setter.Value></Setter>" +
            "<Setter TargetName=\"face\" Property=\"Effect\"><Setter.Value><DropShadowEffect BlurRadius=\"22\" ShadowDepth=\"8\" Direction=\"270\" Opacity=\"0.45\" Color=\"#000000\"/></Setter.Value></Setter></Trigger>" +
            "<Trigger Property=\"IsKeyboardFocused\" Value=\"True\"><Setter TargetName=\"face\" Property=\"BorderBrush\" Value=\"{DynamicResource BlueBrush}\"/></Trigger>" +
            "<Trigger Property=\"IsPressed\" Value=\"True\">" +
            "<Setter TargetName=\"face\" Property=\"Background\" Value=\"{DynamicResource HoverBrush}\"/>" +
            "<Setter TargetName=\"face\" Property=\"RenderTransform\"><Setter.Value><TranslateTransform Y=\"2\"/></Setter.Value></Setter>" +
            "<Setter TargetName=\"face\" Property=\"Effect\"><Setter.Value><DropShadowEffect BlurRadius=\"4\" ShadowDepth=\"1\" Direction=\"270\" Opacity=\"0.3\" Color=\"#000000\"/></Setter.Value></Setter></Trigger>" +
            "<Trigger Property=\"IsEnabled\" Value=\"False\"><Setter TargetName=\"face\" Property=\"Opacity\" Value=\"0.55\"/></Trigger>" +
            "</ControlTemplate.Triggers></ControlTemplate>";

        private static ControlTemplate template;

        internal static ControlTemplate Face { get { return template ?? (template = (ControlTemplate)XamlReader.Parse(Template)); } }

        /// <summary>The colour of a wake-up. Blue, green, orange and red are the theme's own, so they suit light and dark.</summary>
        internal static void Paint(FrameworkElement element, DependencyProperty property, string accent)
        {
            switch (accent)
            {
                case "green": element.SetResourceReference(property, "GreenBrush"); break;
                case "orange": element.SetResourceReference(property, "OrangeBrush"); break;
                case "red": element.SetResourceReference(property, "RedBrush"); break;
                case "purple": element.SetValue(property, Frozen(Color.FromRgb(0x8E, 0x6C, 0xD8))); break;
                case "teal": element.SetValue(property, Frozen(Color.FromRgb(0x1F, 0xA5, 0x9B))); break;
                default: element.SetResourceReference(property, "BlueBrush"); break;
            }
        }

        private static Brush Frozen(Color colour)
        {
            var brush = new SolidColorBrush(colour);
            brush.Freeze();
            return brush;
        }

        /// <summary>The picture, read into memory so the file is never held; null when it cannot be read.</summary>
        internal static ImageSource Picture(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 160;
                image.UriSource = new Uri(path);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception) { return null; }
        }

        /// <summary>A rounded square: the picture, or the name's letters on the wake-up's colour.</summary>
        internal static FrameworkElement Badge(NsShift shift, double size)
        {
            ImageSource picture = Picture(shift.Picture);
            var square = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(size * 0.22), ClipToBounds = true };
            if (picture != null)
            {
                square.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
                return square;
            }
            Paint(square, Border.BackgroundProperty, shift.Accent);
            square.Child = new TextBlock { Text = shift.Initials(), Foreground = Brushes.White, FontSize = size * 0.38, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            return square;
        }

        /// <summary>The button itself. Only its round play button wakes it up; pressing the rest of it changes it; right-click for the rest.</summary>
        internal static Button Tile(NsShift shift, string next, string problem, Action press, Action edit, ContextMenu menu)
        {
            var stripe = new Border { Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 0, 10) };
            Paint(stripe, Border.BackgroundProperty, shift.Accent);
            FrameworkElement badge = Badge(shift, 52);
            badge.Margin = new Thickness(0, 0, 12, 0);
            badge.VerticalAlignment = VerticalAlignment.Top;
            TextBlock name = Ui.Text(shift.Name.Length > 0 ? shift.Name : "(no name)", 14.5, true);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.MaxHeight = 40;
            var top = new DockPanel();
            DockPanel.SetDock(badge, Dock.Left);
            top.Children.Add(badge);
            string models = shift.Models.Count == 1 ? shift.Models[0].Name : Ns.Plural(shift.Models.Count, "model");
            TextBlock what = Ui.Muted("Revit " + shift.Year + ", " + models);
            what.TextTrimming = TextTrimming.CharacterEllipsis;
            what.TextWrapping = TextWrapping.NoWrap;
            top.Children.Add(Ui.Column(name, Ui.Spaced(what, 0, 2, 0, 0)));
            TextBlock when = Ui.Text(problem.Length > 0 ? problem : next, 12, false, problem.Length > 0 ? "OrangeBrush" : "BlueBrush");
            when.TextTrimming = TextTrimming.CharacterEllipsis;
            when.TextWrapping = TextWrapping.NoWrap;
            // A round play button in its colour: the only thing that wakes it up. It grows under the mouse and dips when pressed;
            // its presses are its own, so the card around it never sees them.
            var go = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Margin = new Thickness(8, 0, 0, 0), Cursor = System.Windows.Input.Cursors.Hand,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 1),
                ToolTip = problem.Length > 0 ? problem : "Wake up now: opens Revit " + shift.Year + " with " + (shift.Models.Count == 1 ? shift.Models[0].Name : Ns.Plural(shift.Models.Count, "model")) + (shift.Routines.Count > 0 ? ", then runs " + Ns.Plural(shift.Routines.Count, "routine") : ""),
            };
            var scale = (ScaleTransform)go.RenderTransform;
            void Size(double to) { scale.ScaleX = scale.ScaleY = to; }
            bool down = false;
            go.MouseEnter += (s, e) => Size(1.12);
            go.MouseLeave += (s, e) => { down = false; Size(1); };
            go.PreviewMouseLeftButtonDown += (s, e) => { e.Handled = true; down = true; Size(0.92); };
            go.PreviewMouseLeftButtonUp += (s, e) =>
            {
                e.Handled = true;
                Size(go.IsMouseOver ? 1.12 : 1);
                if (down) { down = false; press(); }
            };
            Paint(go, Border.BackgroundProperty, shift.Accent);
            go.Child = new System.Windows.Shapes.Path { Data = Geometry.Parse("M 0,0 L 10,6 L 0,12 Z"), Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0) };
            var bottom = new DockPanel();
            DockPanel.SetDock(go, Dock.Right);
            bottom.Children.Add(go);
            bottom.Children.Add(when);
            var face = new DockPanel { LastChildFill = false };
            DockPanel.SetDock(stripe, Dock.Top);
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(bottom, Dock.Bottom);
            face.Children.Add(stripe);
            face.Children.Add(top);
            face.Children.Add(bottom);

            var button = new Button
            {
                Template = Face, Content = face, Width = Width, Height = Height, Padding = new Thickness(14, 10, 14, 12), Margin = new Thickness(0, 0, 14, 14),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = (problem.Length > 0 ? problem + ". " : "") + "Press to change this wake-up. Only the round play button wakes it up. Right-click for more.",
                ContextMenu = menu,
            };
            button.Click += (s, e) => edit();
            return button;
        }
    }
}
