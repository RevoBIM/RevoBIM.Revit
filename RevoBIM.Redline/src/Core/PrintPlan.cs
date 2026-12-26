using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace RevoBIM.Redline.Core
{
    /// <summary>Millimetres.</summary>
    public static class Sheets
    {
        public static readonly (string Name, double Short, double Long)[] Iso = [("A0", 841, 1189), ("A1", 594, 841), ("A2", 420, 594), ("A3", 297, 420), ("A4", 210, 297), ("A5", 148, 210)];
        public static double Mm(double points) => points / 72 * 25.4;

        /// <summary>"A1 landscape", or nothing when it isn't a standard size.</summary>
        public static string Name(double width, double height)
        {
            double s = Math.Min(width, height), l = Math.Max(width, height);
            foreach (var i in Iso) if (Math.Abs(i.Short - s) <= 3 && Math.Abs(i.Long - l) <= 3) return i.Name + (width > height ? " landscape" : " portrait");
            return "";
        }

        /// <summary>Printers give sizes in hundredths of an inch, which is up to 0.13 mm out. Standard sizes are put right.</summary>
        public static Size Exact(Size s)
        {
            foreach (var i in Iso) if (Math.Abs(i.Short - s.Width) < 1 && Math.Abs(i.Long - s.Height) < 1) return new Size(i.Short, i.Long); else if (Math.Abs(i.Long - s.Width) < 1 && Math.Abs(i.Short - s.Height) < 1) return new Size(i.Long, i.Short);
            return s;
        }
    }

    /// <summary>Where a sheet goes on the paper. On is in mm from the paper's top left, the way round it is printed.</summary>
    /// <param name="Cut">Part of the sheet falls off the paper.</param>
    /// <param name="Edge">Nothing falls off, but the sheet reaches into the strip this printer can't print.</param>
    public sealed record Placed(double Percent, bool Landscape, Size Paper, Rect On, bool Cut, bool Edge);

    public static class PrintPlan
    {
        /// <param name="paper">As the printer gives it, usually upright.</param>
        /// <param name="margin">The strip at the edges the printer can't reach, for the paper as given.</param>
        /// <param name="percent">Null fits the whole sheet inside the margins.</param>
        public static Placed Place(Size sheet, Size paper, Thickness margin, double? percent)
        {
            var turn = sheet.Width > sheet.Height != paper.Width > paper.Height && Math.Abs(sheet.Width - sheet.Height) > 0.5;
            // The larger margin is used on both sides once turned: which side it moves to depends on the printer.
            double mx = Math.Max(margin.Left, margin.Right), my = Math.Max(margin.Top, margin.Bottom); if (turn) { paper = new Size(paper.Height, paper.Width); (mx, my) = (my, mx); }
            var p = percent ?? 100 * Math.Min((paper.Width - 2 * mx) / sheet.Width, (paper.Height - 2 * my) / sheet.Height); double w = sheet.Width * p / 100, h = sheet.Height * p / 100; var on = new Rect((paper.Width - w) / 2, (paper.Height - h) / 2, w, h);
            var cut = w > paper.Width + 1 || h > paper.Height + 1; // sheets are often a hair over their nominal size
            return new Placed(p, paper.Width > paper.Height, paper, on, cut, !cut && (on.X < mx - 0.1 || on.Y < my - 0.1));
        }

        /// <summary>What 1:50 on the sheet reads once printed.</summary>
        public static string Scale(double percent) => Math.Abs(percent - 100) < 0.05 ? "true to scale" : "1:50 becomes 1:" + (5000 / percent).ToString(Math.Abs(5000 / percent - Math.Round(5000 / percent)) < 0.05 ? "0" : "0.0");

        /// <summary>"1-3, 7" as page indexes in that order, or null when it makes no sense.</summary>
        public static List<int>? Pages(string text, int count)
        {
            var list = new List<int>();
            foreach (var part in text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var ends = part.Split('-', StringSplitOptions.TrimEntries); if (ends.Length > 2 || !int.TryParse(ends[0], out var a) || !int.TryParse(ends[^1], out var b) || a < 1 || b < 1 || a > count || b > count) return null;
                for (var i = a; ; i += Math.Sign(b - a)) { if (!list.Contains(i - 1)) list.Add(i - 1); if (i == b) break; }
            }
            return list.Count > 0 ? list : null;
        }
    }
}
