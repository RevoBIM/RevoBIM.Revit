using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using RevoBIM.Tools.FamilyCatalogue;

// Shared with the RevoBIM Family Catalogue app (RevoBIM.Catalogue\ compiles this file too): no Revit references.
namespace RevoBIM.UI.FamilyCatalogue
{
    /// <summary>
    /// The catalogue's symbols, all filled shapes on a 16 x 16 grid. The discipline ones are Transfer Single's (TsTree), so
    /// a discipline looks the same in every RevoBIM tool; each category has one too, picked by what its name says.
    /// </summary>
    public static class FcIcons
    {
        public const string Home = "M 8,1 L 15.5,7.6 L 13.4,7.6 L 13.4,15 L 9.6,15 L 9.6,10.4 L 6.4,10.4 L 6.4,15 L 2.6,15 L 2.6,7.6 L 0.5,7.6 Z M 11.2,2 L 13,2 L 13,4.4 L 11.2,2.9 Z";
        public const string All = "M 1.5,1.5 L 7,1.5 L 7,7 L 1.5,7 Z M 9,1.5 L 14.5,1.5 L 14.5,7 L 9,7 Z M 1.5,9 L 7,9 L 7,14.5 L 1.5,14.5 Z M 9,9 L 14.5,9 L 14.5,14.5 L 9,14.5 Z";
        public const string Folder = "M 1,3 L 6,3 L 7.5,5 L 15,5 L 15,13.5 L 1,13.5 Z";
        /// <summary>A library: books on a shelf.</summary>
        public const string Library = "M 1.5,2 H 4.6 V 13 H 1.5 Z M 5.9,2 H 9 V 13 H 5.9 Z M 10.3,3.3 L 13.2,2.5 L 15.5,12.2 L 12.6,13 Z M 0.5,14 H 15.5 V 15.5 H 0.5 Z";
        public const string Group = "M 1,2.5 H 6.2 L 7.6,4.3 H 15 V 6 H 1 Z M 1,7 H 15 V 14 H 1 Z";

        private const string Tag = "M 1,4 L 10,4 L 15,8 L 10,12 L 1,12 Z M 10.5,7 A 1,1 0 1 0 10.5,9 A 1,1 0 1 0 10.5,7 Z";
        private const string Drop = "M 8,0.5 C 8,0.5 2.5,7 2.5,10.2 A 5.5,5.5 0 0 0 13.5,10.2 C 13.5,7 8,0.5 8,0.5 Z";
        private const string Bolt = "M 9.5,0.5 L 2.5,9 L 7,9 L 5.5,15.5 L 13.5,6.5 L 9,6.5 Z";
        private const string Hanger = "M 2,0.5 L 14,0.5 L 14,2.2 L 8.8,2.2 L 8.8,6.6 A 4.5,4.5 0 1 1 7.2,6.6 L 7.2,2.2 L 2,2.2 Z M 8,8.4 A 2.6,2.6 0 1 0 8,13.6 A 2.6,2.6 0 1 0 8,8.4 Z";
        private const string House = "M 8,0.5 L 15.5,7 L 13,7 L 13,15 L 9.5,15 L 9.5,10.5 L 6.5,10.5 L 6.5,15 L 3,15 L 3,7 L 0.5,7 Z";
        private const string Beam = "M 1.5,1.5 L 14.5,1.5 L 14.5,4.5 L 9.5,4.5 L 9.5,11.5 L 14.5,11.5 L 14.5,14.5 L 1.5,14.5 L 1.5,11.5 L 6.5,11.5 L 6.5,4.5 L 1.5,4.5 Z";
        private const string Hills = "M 0.5,14 L 5,6 L 8,10.5 L 11,4 L 15.5,14 Z";
        private const string Section = "M 7,2 A 6,6 0 1 0 7,14 A 6,6 0 1 0 7,2 Z M 7,4.5 A 3.5,3.5 0 1 1 7,11.5 A 3.5,3.5 0 1 1 7,4.5 Z M 12,4 L 16,8 L 12,12 Z";

        private const string Grille = "M 1.5,1.5 H 14.5 V 14.5 H 1.5 Z M 3.5,3.5 V 12.5 H 12.5 V 3.5 Z M 4.5,4.8 H 11.5 V 6.2 H 4.5 Z M 4.5,7.3 H 11.5 V 8.7 H 4.5 Z M 4.5,9.8 H 11.5 V 11.2 H 4.5 Z";
        private const string Duct = "M 1,5 H 3 V 3.5 H 4.5 V 12.5 H 3 V 11 H 1 Z M 5.5,5 H 10.5 V 11 H 5.5 Z M 11.5,3.5 H 13 V 5 H 15 V 11 H 13 V 12.5 H 11.5 Z";
        private const string Elbow = "M 1,3 H 8 A 5,5 0 0 1 13,8 V 15 H 9 V 8 A 1,1 0 0 0 8,7 H 1 Z";
        private const string Flame = "M 8,0.5 C 9,4 13,6 13,10 A 5,5 0 0 1 3,10 C 3,8 4,6.5 5.5,5.5 C 5.5,7 6.5,8 7.5,8 C 7,5.5 7,3 8,0.5 Z";
        private const string Gear = "M 6.5,0.5 H 9.5 V 2.6 L 11.3,3.3 L 12.8,1.8 L 14.2,3.2 L 12.7,4.7 L 13.4,6.5 H 15.5 V 9.5 H 13.4 L 12.7,11.3 L 14.2,12.8 L 12.8,14.2 L 11.3,12.7 L 9.5,13.4 V 15.5 H 6.5 V 13.4 L 4.7,12.7 L 3.2,14.2 L 1.8,12.8 L 3.3,11.3 L 2.6,9.5 H 0.5 V 6.5 H 2.6 L 3.3,4.7 L 1.8,3.2 L 3.2,1.8 L 4.7,3.3 L 6.5,2.6 Z M 8,5.5 A 2.5,2.5 0 1 0 8,10.5 A 2.5,2.5 0 1 0 8,5.5 Z";
        private const string Bulb = "M 8,0.5 A 5,5 0 0 0 5,9.5 V 11.5 H 11 V 9.5 A 5,5 0 0 0 8,0.5 Z M 5.5,12.5 H 10.5 V 14 H 5.5 Z M 6.5,14.7 H 9.5 V 15.7 H 6.5 Z";
        // a light switch: its plate, and the rocker pressed in at the top
        private const string Switch = "M 3,1 H 13 A 1.5,1.5 0 0 1 14.5,2.5 V 13.5 A 1.5,1.5 0 0 1 13,15 H 3 A 1.5,1.5 0 0 1 1.5,13.5 V 2.5 A 1.5,1.5 0 0 1 3,1 Z M 5.5,3.5 V 12.5 H 10.5 V 3.5 Z M 6.6,4.6 H 9.4 V 8 H 6.6 Z";
        private const string Panel = "M 2.5,1 H 13.5 V 15 H 2.5 Z M 8.8,3.5 L 5.5,8.6 H 7.6 L 6.9,12.5 L 10.5,7.2 H 8.3 Z";
        private const string Socket = "M 3,1.5 H 13 A 1.5,1.5 0 0 1 14.5,3 V 13 A 1.5,1.5 0 0 1 13,14.5 H 3 A 1.5,1.5 0 0 1 1.5,13 V 3 A 1.5,1.5 0 0 1 3,1.5 Z M 5,5.5 H 6.5 V 9 H 5 Z M 9.5,5.5 H 11 V 9 H 9.5 Z M 7.25,10 H 8.75 V 12.5 H 7.25 Z";
        private const string Tray = "M 1,4 H 3 V 11 H 13 V 4 H 15 V 13 H 1 Z M 4.5,6 H 11.5 V 7.3 H 4.5 Z M 4.5,8.3 H 11.5 V 9.6 H 4.5 Z";
        private const string Chip = "M 4,4 H 12 V 12 H 4 Z M 6,6 V 10 H 10 V 6 Z M 5.5,1 H 7 V 3 H 5.5 Z M 9,1 H 10.5 V 3 H 9 Z M 5.5,13 H 7 V 15 H 5.5 Z M 9,13 H 10.5 V 15 H 9 Z M 1,5.5 H 3 V 7 H 1 Z M 1,9 H 3 V 10.5 H 1 Z M 13,5.5 H 15 V 7 H 13 Z M 13,9 H 15 V 10.5 H 13 Z";
        private const string Cube = "M 8,1 L 14.5,4.25 L 8,7.5 L 1.5,4.25 Z M 1.5,5.6 L 7.4,8.55 V 15 L 1.5,12 Z M 14.5,5.6 L 8.6,8.55 V 15 L 14.5,12 Z";
        private const string Hatch = "M 1.5,1.5 H 14.5 V 14.5 H 1.5 Z M 3,3 V 13 H 13 V 3 Z M 4,9.5 L 9.5,4 H 11.5 L 4,11.5 Z M 6,12 L 12,6 V 8 L 8,12 Z";
        private const string Door = "M 3,1 H 13 V 15 H 3 Z M 4.5,2.5 V 13.5 H 11.5 V 2.5 Z M 9.5,7.5 A 0.9,0.9 0 1 0 9.5,9.3 A 0.9,0.9 0 1 0 9.5,7.5 Z";
        private const string Window = "M 1.5,2 H 14.5 V 14 H 1.5 Z M 3,3.5 V 7.25 H 7.25 V 3.5 Z M 8.75,3.5 V 7.25 H 13 V 3.5 Z M 3,8.75 V 12.5 H 7.25 V 8.75 Z M 8.75,8.75 V 12.5 H 13 V 8.75 Z";
        private const string Chair = "M 3,1 H 5 V 8 H 11 V 6 H 13 V 15 H 11 V 11 H 5 V 15 H 3 Z";
        private const string Layers = "M 1,3 H 15 V 5.5 H 1 Z M 1,6.75 H 15 V 9.25 H 1 Z M 1,10.5 H 15 V 13 H 1 Z";
        private const string Angle = "M 3,1.5 H 6 V 11.5 H 13.5 V 14.5 H 3 Z";

        private static readonly Dictionary<string, KeyValuePair<string, string>> Disciplines =
            new Dictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase)
        {
            { "Tags", Pair(Tag, "bText") },
            { "Mechanical & Plumbing", Pair(Drop, "bBlue") },
            { "Electrical", Pair(Bolt, "bOrange") },
            { FcCore.Hangers, Pair(Hanger, "bYellow") },
            { "Architecture", Pair(House, "bPurple") },
            { "Structure", Pair(Beam, "bRed") },
            { "Civil", Pair(Hills, "bGreen") },
            { "Detail Symbols", Pair(Section, "bTeal") },
            { "Misc", Pair(All, "bMuted") },
        };

        // The first word found in a category's name picks its symbol, so the order matters: "duct fitting" before "fitting".
        private static readonly KeyValuePair<string, string>[] Categories =
        {
            Pair(" tag", Tag), Pair("air terminal", Grille), Pair("duct", Duct), Pair("sprinkler", Flame), Pair("fire", Flame),
            Pair("plumbing", Drop), Pair("pipe", Elbow), Pair("mechanical", Gear), Pair("medical", Gear),
            Pair("lighting device", Switch), Pair("lighting", Bulb), Pair("electrical equipment", Panel), Pair("electrical", Socket),
            Pair("cable tray", Tray), Pair("conduit", Tray), Pair("wire", Tray), Pair("containment", Tray),
            Pair("device", Chip), Pair("framing", Hanger), Pair("hanger", Hanger),
            Pair("annotation", Section), Pair("symbol", Section), Pair("detail", Hatch),
            Pair("door", Door), Pair("window", Window), Pair("curtain", Window), Pair("furniture", Chair), Pair("casework", Chair),
            Pair("structural", Beam), Pair("column", Beam), Pair("wall", Layers), Pair("floor", Layers), Pair("ceiling", Layers),
            Pair("roof", House), Pair("profile", Angle), Pair("site", Hills), Pair("planting", Hills), Pair("parking", Hills),
            Pair("topo", Hills), Pair("equipment", Gear),
        };

        private static readonly Dictionary<string, Geometry> Parsed = new Dictionary<string, Geometry>();

        private static KeyValuePair<string, string> Pair(string a, string b) { return new KeyValuePair<string, string>(a, b); }

        /// <summary>The shape, parsed once.</summary>
        public static Geometry Shape(string data)
        {
            Geometry g;
            if (!Parsed.TryGetValue(data, out g))
            {
                g = Geometry.Parse(data);
                g.Freeze();
                Parsed[data] = g;
            }
            return g;
        }

        /// <summary>A discipline's symbol and the palette brush it is drawn in; four squares in grey for one never heard of.</summary>
        public static KeyValuePair<string, string> Discipline(string name)
        {
            KeyValuePair<string, string> icon;
            return Disciplines.TryGetValue(name ?? "", out icon) ? icon : Pair(All, "bMuted");
        }

        /// <summary>A category's symbol; a cube when its name says nothing we know.</summary>
        public static string Category(string name)
        {
            string text = " " + (name ?? "").ToLowerInvariant();
            foreach (KeyValuePair<string, string> pair in Categories)
                if (text.Contains(pair.Key)) return pair.Value;
            return Cube;
        }

        /// <summary>A flat symbol of this size in this brush.</summary>
        public static Path Flat(string data, Brush brush, double size)
        {
            return new Path
            {
                Data = Shape(data), Fill = brush, Width = size, Height = size, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, SnapsToDevicePixels = false,
            };
        }

        /// <summary>
        /// The large symbol of a start page button: the colour run from a light corner to a deep one, a sheen across the
        /// top half, and a soft glow of the same colour behind it.
        /// </summary>
        public static FrameworkElement Shiny(string data, Brush brush, double size)
        {
            Color c = (brush as SolidColorBrush)?.Color ?? Colors.Gray;
            var fill = new LinearGradientBrush { StartPoint = new Point(0.15, 0), EndPoint = new Point(0.85, 1) };
            fill.GradientStops.Add(new GradientStop(Mix(c, Colors.White, 0.55), 0));
            fill.GradientStops.Add(new GradientStop(c, 0.5));
            fill.GradientStops.Add(new GradientStop(Mix(c, Colors.Black, 0.32), 1));
            fill.Freeze();
            var sheen = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(120, 255, 255, 255), 0));
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.48));
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
            sheen.Freeze();

            var grid = new Grid { Width = size, Height = size };
            Path body = Flat(data, fill, size);
            body.Effect = new DropShadowEffect { Color = c, BlurRadius = size * 0.16, ShadowDepth = 0, Opacity = 0.38 };
            grid.Children.Add(body);
            grid.Children.Add(Flat(data, sheen, size));
            return grid;
        }

        public static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }
    }
}
