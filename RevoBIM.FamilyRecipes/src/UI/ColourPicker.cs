using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.FamilyRecipes.Core;

namespace RevoBIM.FamilyRecipes.UI
{
    /// <summary>A swatch that opens a small palette, with a box for an exact RGB value or #RRGGBB.</summary>
    public static class ColourPicker
    {
        // Greys, then the plain CAD colours, then softer and darker ones for services.
        static readonly string[] Swatches = {
            "#000000", "#404040", "#808080", "#A6A6A6", "#C0C0C0", "#D9D9D9", "#F2F2F2", "#FFFFFF",
            "#FF0000", "#FF7F00", "#FFFF00", "#00FF00", "#00FFFF", "#0000FF", "#7F00FF", "#FF00FF",
            "#C00000", "#C55A11", "#BF9000", "#00B050", "#0097A7", "#0070C0", "#7030A0", "#C2185B",
            "#7F0000", "#7F3F00", "#5F5F00", "#006100", "#004D57", "#002060", "#3F007F", "#7F0055" };

        /// <summary>Reads "255, 0, 0", #FF0000 or a colour name. Null when it is none of them.</summary>
        public static string Read(string text)
        {
            text = (text ?? "").Trim(); var parts = text.Split(new[] { ',', ' ', '-' }, StringSplitOptions.RemoveEmptyEntries); byte r, g, b;
            if (parts.Length == 3 && byte.TryParse(parts[0], out r) && byte.TryParse(parts[1], out g) && byte.TryParse(parts[2], out b)) return LineStyle.Hex(Color.FromRgb(r, g, b));
            if (text.Length == 6 && text.All(Uri.IsHexDigit)) text = "#" + text;
            try { return LineStyle.Hex((Color)ColorConverter.ConvertFromString(text)); } catch { return null; }
        }
        static string Rgb(string hex) { var c = LineStyle.Rgb(hex); return c.R + ", " + c.G + ", " + c.B; }

        public static FrameworkElement Make(string value, string name, Action<string> set)
        {
            var now = LineStyle.Hex(LineStyle.Rgb(value));
            var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) }); row.ColumnDefinitions.Add(new ColumnDefinition());
            var chip = new Border { Width = 22, Height = 14, CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(1) }; chip.SetResourceReference(Border.BorderBrushProperty, "MutedFill");
            var open = Ui.Button(chip, "ButtonStyle", null, "Choose a colour"); open.Height = 28; open.Padding = new Thickness(0); open.Margin = new Thickness(0, 0, 6, 0); System.Windows.Automation.AutomationProperties.SetName(open, name);
            var box = new TextBox { Padding = new Thickness(7, 4, 7, 4), ToolTip = "Red, green, blue from 0 to 255, or #RRGGBB. Black shows white on the dark canvas." }; Grid.SetColumn(box, 1); System.Windows.Automation.AutomationProperties.SetName(box, name + " RGB");
            Action show = () => { chip.Background = new SolidColorBrush(LineStyle.Rgb(now)); box.Text = Rgb(now); }; show();
            Action<string> take = hex => { if (hex != null && hex != now) { now = hex; show(); set(hex); } else show(); };
            box.LostKeyboardFocus += (s, e) => take(Read(box.Text)); box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { take(Read(box.Text)); box.SelectAll(); e.Handled = true; } };
            var grid = new UniformGrid { Columns = 8 }; var frame = new Border { Child = grid, Padding = new Thickness(6), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4) };
            frame.SetResourceReference(Border.BackgroundProperty, "CardFill"); frame.SetResourceReference(Border.BorderBrushProperty, "EdgeFill");
            var pop = new Popup { Child = frame, PlacementTarget = open, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, VerticalOffset = 3 };
            foreach (var hex in Swatches)
            {
                var h = hex; var face = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(2), BorderThickness = new Thickness(1), Background = new SolidColorBrush(LineStyle.Rgb(h)) }; face.SetResourceReference(Border.BorderBrushProperty, "EdgeFill");
                var b = Ui.Button(face, "QuietStyle", (s, e) => { pop.IsOpen = false; take(h); }, Rgb(h)); b.Padding = new Thickness(2); b.Width = b.Height = 26; b.MinWidth = 0; System.Windows.Automation.AutomationProperties.SetName(b, Rgb(h)); grid.Children.Add(b);
            }
            open.Click += (s, e) => pop.IsOpen = !pop.IsOpen; row.Children.Add(open); row.Children.Add(box); row.Children.Add(pop);
            return row;
        }
    }
}
