using System;

namespace RevoBIM.Redline.Core
{
    public readonly record struct Rgb(double R, double G, double B)
    {
        public static Rgb From(int r, int g, int b) => new(r / 255.0, g / 255.0, b / 255.0);
        public string Hex => $"#{Byte(R):X2}{Byte(G):X2}{Byte(B):X2}";
        static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255, MidpointRounding.AwayFromZero);
    }

    /// <summary>What a colour is used for. A pale fill has to stay dark enough for the white linework that lands on it.</summary>
    public enum ColourUse { Line, Fill }

    /// <summary>The dark paper rule: white becomes the paper, black becomes white, colours keep their hue. SPEC 5.4.</summary>
    public static class ColourRule
    {
        public const double DefaultPaper = 18 / 255.0;

        public static Rgb Map(Rgb c, double paper = DefaultPaper, ColourUse use = ColourUse.Line)
        {
            var (h, l, s) = Hls(c); var original = l;
            l = paper + (1 - paper) * (1 - l);
            var ground = new Rgb(paper, paper, paper); var pale = use == ColourUse.Fill && original > 0.6;
            if (s > 0.15 && !pale) while (l < 1 && Contrast(ToRgb(h, l, s), ground) < 4.5) l = Math.Min(1, l + 0.002);
            if (pale) while (l > paper && Contrast(new Rgb(1, 1, 1), ToRgb(h, l, s)) < 3) l = Math.Max(paper, l - 0.002);
            return ToRgb(h, l, s);
        }

        public static double Contrast(Rgb a, Rgb b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }

        static double Luminance(Rgb c)
        {
            static double Linear(double v) => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
        }

        static (double H, double L, double S) Hls(Rgb c)
        {
            double max = Math.Max(c.R, Math.Max(c.G, c.B)), min = Math.Min(c.R, Math.Min(c.G, c.B)), l = (max + min) / 2, d = max - min;
            if (d < 1e-9) return (0, l, 0);
            var s = l <= 0.5 ? d / (max + min) : d / (2 - max - min);
            var h = max == c.R ? (c.G - c.B) / d + (c.G < c.B ? 6 : 0) : max == c.G ? (c.B - c.R) / d + 2 : (c.R - c.G) / d + 4;
            return (h / 6, l, s);
        }

        static Rgb ToRgb(double h, double l, double s)
        {
            if (s <= 0) return new Rgb(l, l, l);
            double q = l <= 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
            double Part(double t) { t -= Math.Floor(t); return t < 1 / 6.0 ? p + (q - p) * 6 * t : t < 0.5 ? q : t < 2 / 3.0 ? p + (q - p) * (2 / 3.0 - t) * 6 : p; }
            return new Rgb(Part(h + 1 / 3.0), Part(h), Part(h - 1 / 3.0));
        }
    }
}
