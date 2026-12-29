using System;
using System.IO;
using System.Windows;

namespace RevoBIM.Redline.Core
{
    /// <summary>A drawing that is a picture on a page, whose page can be made bigger round it. Boxes are in page coordinates, so markups stay where they are when it grows.</summary>
    public interface ISnip
    {
        /// <summary>Null when this drawing isn't one.</summary>
        Rect? Picture { get; }
        /// <summary>The page: the picture and any space round it.</summary>
        Rect Space { get; }
        /// <summary>Pixels of the picture for each point.</summary>
        double Dots { get; }
        /// <summary>Not on the UI thread. The file changes when it is saved.</summary>
        void Resize(Rect space);
    }

    public static class Snips
    {
        const double Furthest = 6000;
        public static string Folder => Path.Combine(AppInfo.Home, "Redline", "Snips");

        /// <summary>The eight places the page can be pulled by: -1, 0 or 1 each way.</summary>
        public static readonly (int X, int Y)[] Grips = [(-1, -1), (0, -1), (1, -1), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0)];
        public static Point At(Rect r, (int X, int Y) grip) => new(r.X + r.Width * (grip.X + 1) / 2, r.Y + r.Height * (grip.Y + 1) / 2);

        /// <summary>The page with one edge or corner pulled to a point. It never cuts into the picture.</summary>
        public static Rect Pull(Rect picture, Rect space, (int X, int Y) grip, Point to)
        {
            double l = space.Left, r = space.Right, t = space.Top, b = space.Bottom;
            if (grip.X < 0) l = Math.Clamp(to.X, picture.Left - Furthest, picture.Left); if (grip.X > 0) r = Math.Clamp(to.X, picture.Right, picture.Right + Furthest);
            if (grip.Y < 0) t = Math.Clamp(to.Y, picture.Top - Furthest, picture.Top); if (grip.Y > 0) b = Math.Clamp(to.Y, picture.Bottom, picture.Bottom + Furthest);
            return new Rect(new Point(Math.Round(l, 2), Math.Round(t, 2)), new Point(Math.Round(r, 2), Math.Round(b, 2)));
        }

        /// <summary>A quarter of the picture's longer side more, all round.</summary>
        public static Rect More(Rect picture, Rect space) { var by = Math.Max(picture.Width, picture.Height) / 4; var a = Pull(picture, space, (-1, -1), new Point(space.Left - by, space.Top - by)); return Pull(picture, a, (1, 1), new Point(space.Right + by, space.Bottom + by)); }

        public static bool IsPicture(string file) => Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff";
    }
}
