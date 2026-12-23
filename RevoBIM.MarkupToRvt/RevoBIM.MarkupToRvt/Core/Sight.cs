using System;
using System.Collections.Generic;
using System.Linq;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt.Core
{
    /// <summary>
    /// Where the plan is on the screen: the model's millimetres to pixels and back. A plan that is turned in Revit is turned here too, by its
    /// own right and up.
    /// </summary>
    internal sealed class Sight
    {
        internal double X, Y;              // the model point in the middle
        internal double Scale = 0.05;      // pixels a millimetre
        internal double Rx = 1, Ry, Ux, Uy = 1;
        internal int Width = 1, Height = 1;

        internal void Turn(MrPlan plan) { Rx = plan.Right[0]; Ry = plan.Right[1]; Ux = plan.Up[0]; Uy = plan.Up[1]; }

        internal void ToScreen(double x, double y, out double px, out double py)
        {
            x -= X; y -= Y;
            px = Width / 2.0 + (x * Rx + y * Ry) * Scale;
            py = Height / 2.0 - (x * Ux + y * Uy) * Scale;
        }

        internal void ToModel(double px, double py, out double x, out double y)
        {
            double u = (px - Width / 2.0) / Scale, v = (Height / 2.0 - py) / Scale;
            x = X + u * Rx + v * Ux;
            y = Y + u * Ry + v * Uy;
        }

        /// <summary>Bigger or smaller with the point under the mouse staying where it is.</summary>
        internal void Zoom(double px, double py, double by)
        {
            ToModel(px, py, out double x, out double y);
            Scale = Math.Max(1e-5, Math.Min(20, Scale * by));
            ToModel(px, py, out double nx, out double ny);
            X += x - nx; Y += y - ny;
        }

        internal void Pan(double dx, double dy)
        {
            X -= dx / Scale * Rx - dy / Scale * Ux;
            Y -= dx / Scale * Ry - dy / Scale * Uy;
        }

        internal void Fit(IEnumerable<double[]> points)
        {
            double left = double.MaxValue, right = double.MinValue, low = double.MaxValue, high = double.MinValue;
            foreach (double[] p in points)
            {
                double u = p[0] * Rx + p[1] * Ry, v = p[0] * Ux + p[1] * Uy;
                left = Math.Min(left, u); right = Math.Max(right, u); low = Math.Min(low, v); high = Math.Max(high, v);
            }
            if (left > right) return;
            double mu = (left + right) / 2, mv = (low + high) / 2;
            X = mu * Rx + mv * Ux; Y = mu * Ry + mv * Uy;
            Scale = Math.Max(1e-5, Math.Min(20, 0.94 * Math.Min(Width / Math.Max(1, right - left), Height / Math.Max(1, high - low))));
        }
    }

    /// <summary>
    /// Draws lines into a picture, a pixel wide and smooth. A busy plan has hundreds of thousands, which WPF's own shapes are too slow for while
    /// the plan is moved about.
    /// </summary>
    internal sealed class Raster
    {
        internal int Width, Height;
        internal int[] Pixels = new int[0];

        internal void Begin(int width, int height, int background)
        {
            Width = width; Height = height;
            if (Pixels.Length != width * height) Pixels = new int[width * height];
            background |= unchecked((int)0xFF000000);
            for (int n = 0; n < Pixels.Length; n++) Pixels[n] = background;
        }

        /// <param name="fit">Where a drawing's lines are on the plan; null for the plan's own.</param>
        internal void Lines(MrLines from, MrLayer layer, Sight sight, int colour, Fit fit = null)
        {
            // The layer's floats are from the drawing's origin: that much is put in the constant part once.
            double[] zero = fit == null ? new[] { from.OriginX, from.OriginY } : fit.To(from.OriginX, from.OriginY);
            double k = sight.Scale, ox = zero[0] - sight.X, oy = zero[1] - sight.Y;
            double ax = sight.Rx * k, ay = sight.Ry * k, bx = -sight.Ux * k, by = -sight.Uy * k;
            double cx = Width / 2.0 + ox * ax + oy * ay, cy = Height / 2.0 + ox * bx + oy * by;
            if (fit != null)
            {
                double p = ax * fit.A + ay * fit.B, q = ay * fit.A - ax * fit.B, r = bx * fit.A + by * fit.B, s = by * fit.A - bx * fit.B;
                ax = p; ay = q; bx = r; by = s;
            }
            float[] xy = layer.Xy;
            for (int n = 0; n + 3 < xy.Length; n += 4)
                Line(cx + xy[n] * ax + xy[n + 1] * ay, cy + xy[n] * bx + xy[n + 1] * by, cx + xy[n + 2] * ax + xy[n + 3] * ay, cy + xy[n + 2] * bx + xy[n + 3] * by, colour);
        }

        internal void Line(double x1, double y1, double x2, double y2, int colour)
        {
            double right = Width - 1, bottom = Height - 1;
            if (x1 < 0 && x2 < 0 || y1 < 0 && y2 < 0 || x1 > right && x2 > right || y1 > bottom && y2 > bottom) return;
            double dx = x2 - x1, dy = y2 - y1, from = 0, to = 1;
            if (!Cut(-dx, x1, ref from, ref to) || !Cut(dx, right - x1, ref from, ref to) || !Cut(-dy, y1, ref from, ref to) || !Cut(dy, bottom - y1, ref from, ref to)) return;
            x2 = x1 + dx * to; y2 = y1 + dy * to; x1 += dx * from; y1 += dy * from;

            bool steep = Math.Abs(dy) > Math.Abs(dx);
            if (steep) { double t = x1; x1 = y1; y1 = t; t = x2; x2 = y2; y2 = t; }
            if (x1 > x2) { double t = x1; x1 = x2; x2 = t; t = y1; y1 = y2; y2 = t; }
            int first = (int)(x1 + 0.5), last = (int)(x2 + 0.5);
            double slope = x2 - x1 < 1e-9 ? 0 : (y2 - y1) / (x2 - x1), at = y1 + slope * (first - x1);
            for (int along = first; along <= last; along++, at += slope)
            {
                int side = (int)Math.Floor(at);
                int part = (int)((at - side) * 256);
                if (steep) { Dot(side, along, colour, 256 - part); Dot(side + 1, along, colour, part); }
                else { Dot(along, side, colour, 256 - part); Dot(along, side + 1, colour, part); }
            }
        }

        private static bool Cut(double p, double q, ref double from, ref double to)
        {
            if (Math.Abs(p) < 1e-12) return q >= 0;
            double r = q / p;
            if (p < 0) { if (r > to) return false; if (r > from) from = r; }
            else { if (r < from) return false; if (r < to) to = r; }
            return true;
        }

        private void Dot(int x, int y, int colour, int part)
        {
            if (part <= 0 || (uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
            int at = y * Width + x, old = Pixels[at], keep = 256 - part;
            int r = ((old >> 16 & 255) * keep + (colour >> 16 & 255) * part) >> 8, g = ((old >> 8 & 255) * keep + (colour >> 8 & 255) * part) >> 8, b = ((old & 255) * keep + (colour & 255) * part) >> 8;
            Pixels[at] = unchecked((int)0xFF000000) | r << 16 | g << 8 | b;
        }
    }

    /// <summary>Colours that can be seen on the canvas: Revit's black is the canvas's own ink, and one too close to the background is moved towards it.</summary>
    internal static class Ink
    {
        internal static int Of(int colour, int background, int ink)
        {
            if (colour < 0) return ink;
            int r = colour >> 16 & 255, g = colour >> 8 & 255, b = colour & 255;
            if (Math.Max(r, Math.Max(g, b)) < 40) return ink;
            for (int step = 0; step < 6 && Math.Abs(Light(colour) - Light(background)) < 70; step++) colour = Mix(colour, ink, 0.25);
            return colour;
        }

        internal static double Light(int colour) { return 0.299 * (colour >> 16 & 255) + 0.587 * (colour >> 8 & 255) + 0.114 * (colour & 255); }

        internal static int Mix(int a, int b, double part)
        {
            int One(int shift) { return (int)Math.Round((a >> shift & 255) * (1 - part) + (b >> shift & 255) * part); }
            return One(16) << 16 | One(8) << 8 | One(0);
        }
    }

    /// <summary>A category of a plan, from the model or one link, with all its colours: what is switched on and off.</summary>
    internal sealed class LayerGroup
    {
        internal string Name = "", From = "";
        internal List<MrLayer> Layers = new List<MrLayer>();
        internal int Count { get { return Layers.Sum(one => one.Count); } }
        /// <summary>The colour most of it has.</summary>
        internal int Colour { get { return Layers.OrderByDescending(one => one.Count).First().Colour; } }
        internal string Key { get { return From + "\n" + Name; } }

        /// <summary>The model's own first, then each link, by name.</summary>
        internal static List<LayerGroup> Of(MrLines lines)
        {
            return lines.Layers.GroupBy(one => new { one.From, one.Name }).Select(group => new LayerGroup { Name = group.Key.Name, From = group.Key.From, Layers = group.ToList() })
                .OrderBy(one => one.From.Length > 0).ThenBy(one => one.From, StringComparer.CurrentCultureIgnoreCase).ThenBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }
}
