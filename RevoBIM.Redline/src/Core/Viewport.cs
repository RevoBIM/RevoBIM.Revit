using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace RevoBIM.Redline.Core
{
    /// <summary>Where a page sits in the view. Lengths are in screen units; Zoom is screen units for each point. No window needed.</summary>
    public sealed class Viewport
    {
        public const int Tile = 512; public const double Most = 64;
        public double PageWidth { get; private set; } = 1; public double PageHeight { get; private set; } = 1;
        public double Width { get; private set; } = 1; public double Height { get; private set; } = 1;
        public double Zoom { get; private set; } = 1; public double X { get; private set; } public double Y { get; private set; }
        /// <summary>What to do when the window or page changes size: keep fitting, or keep the place.</summary>
        public FitMode Fit { get; private set; } = FitMode.Page;

        double PageZoom => Math.Min((Width - 24) / PageWidth, (Height - 24) / PageHeight);
        double Least => Math.Max(0.002, Math.Min(PageZoom, 1) / 2);

        public Viewport Copy() => (Viewport)MemberwiseClone();

        /// <summary>Part of the way to another view of the same page; 1 is all of it. A point that is in the same place in both stays there all the way.</summary>
        public void Toward(Viewport to, double part)
        {
            Fit = to.Fit; if (part >= 1 || Math.Abs(to.Zoom / Zoom - 1) < 0.0015 && Math.Abs(to.X - X) < 0.3 && Math.Abs(to.Y - Y) < 0.3) { Zoom = to.Zoom; X = to.X; Y = to.Y; return; }
            var z = Zoom * Math.Pow(to.Zoom / Zoom, part); var along = Math.Abs(to.Zoom / Zoom - 1) < 0.0015 ? part : (z - Zoom) / (to.Zoom - Zoom); X += (to.X - X) * along; Y += (to.Y - Y) * along; Zoom = z;
        }

        public void SetPage(Size size) { PageWidth = Math.Max(1, size.Width); PageHeight = Math.Max(1, size.Height); Refit(); }

        public void SetView(double width, double height)
        {
            double cx = (Width / 2 - X) / Zoom, cy = (Height / 2 - Y) / Zoom; Width = Math.Max(1, width); Height = Math.Max(1, height);
            if (Fit != FitMode.None) { Refit(); return; }
            X = Width / 2 - cx * Zoom; Y = Height / 2 - cy * Zoom; Hold();
        }

        public void SetFit(FitMode mode) { Fit = mode; Refit(); }

        void Refit()
        {
            if (Fit == FitMode.Page) { Zoom = Math.Max(0.002, PageZoom); X = (Width - PageWidth * Zoom) / 2; Y = (Height - PageHeight * Zoom) / 2; }
            else if (Fit == FitMode.Width) { Zoom = Math.Max(0.002, (Width - 24) / PageWidth); X = 12; Y = 12; }
            Hold();
        }

        /// <summary>The point under the cursor stays under it.</summary>
        public void ZoomAt(double x, double y, double factor)
        {
            var to = Math.Clamp(Zoom * factor, Least, Most); if (to == Zoom) return;
            X = x - (x - X) * to / Zoom; Y = y - (y - Y) * to / Zoom; Zoom = to; Fit = FitMode.None; Hold();
        }

        public void Pan(double dx, double dy) { X += dx; Y += dy; Fit = FitMode.None; Hold(); }

        /// <summary>Fills the view with a box given in screen units.</summary>
        public void ZoomTo(Rect box)
        {
            if (box.Width < 4 || box.Height < 4) return;
            double cx = (box.X + box.Width / 2 - X) / Zoom, cy = (box.Y + box.Height / 2 - Y) / Zoom; Zoom = Math.Clamp(Zoom * Math.Min(Width / box.Width, Height / box.Height), Least, Most);
            Centre(cx, cy);
        }

        /// <summary>Brings a point of the page, as seen, to the middle.</summary>
        public void Centre(double x, double y) { X = Width / 2 - x * Zoom; Y = Height / 2 - y * Zoom; Fit = FitMode.None; Hold(); }

        /// <summary>A page smaller than the view stays wholly in it; a larger one can't be lost off the edge.</summary>
        void Hold()
        {
            static double One(double at, double page, double view) { var keep = Math.Min(80, view / 4); return page <= view ? Math.Clamp(at, 0, view - page) : Math.Clamp(at, keep - page, view - keep); }
            X = One(X, PageWidth * Zoom, Width); Y = One(Y, PageHeight * Zoom, Height);
        }

        /// <summary>Tiles that show, nearest the middle first. dots is screen pixels for each screen unit. A ring adds that many tiles all round.</summary>
        public List<(int X, int Y)> Tiles(double dots) => Tiles(Zoom * dots, 0);

        public List<(int X, int Y)> Tiles(double scale, int ring)
        {
            double size = Tile / scale * Zoom; int across = (int)Math.Ceiling(PageWidth * scale / Tile), down = (int)Math.Ceiling(PageHeight * scale / Tile);
            int l = Math.Max(0, (int)Math.Floor(-X / size) - ring), t = Math.Max(0, (int)Math.Floor(-Y / size) - ring), r = Math.Min(across - 1, (int)Math.Floor((Width - X) / size) + ring), b = Math.Min(down - 1, (int)Math.Floor((Height - Y) / size) + ring);
            var list = new List<(int X, int Y)>(); if (r < l || b < t || (long)(r - l + 1) * (b - t + 1) > 2000) return list;
            for (var y = t; y <= b; y++) for (var x = l; x <= r; x++) list.Add((x, y));
            double mx = (Width / 2 - X) / size - 0.5, my = (Height / 2 - Y) / size - 0.5;
            return list.OrderBy(p => (p.X - mx) * (p.X - mx) + (p.Y - my) * (p.Y - my)).ToList();
        }
    }

    public enum FitMode { None, Page, Width }

    /// <summary>Where the shrunk bar goes, and where the window opens again. Plain numbers, so a monitor above or left of the main one can be tested.</summary>
    public static class Drawer
    {
        public const double Gap = 8;
        public static double Shut(Rect work, double bar) => work.Bottom - bar - Gap;
        public static Point Open(Rect work, Rect before, double barLeft)
        {
            var x = work.Width <= before.Width ? work.Left : Math.Clamp(barLeft, work.Left, work.Right - before.Width);
            return new Point(x, Math.Max(work.Top, Math.Min(before.Top, work.Bottom - before.Height)));
        }
    }
}
