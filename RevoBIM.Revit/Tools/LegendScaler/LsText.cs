using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace RevoBIM.Tools.LegendScaler
{
    /// <summary>Scales as they are typed and shown, the wording, and the names given to groups.</summary>
    internal static class LsText
    {
        public static readonly int[] StandardScales = { 1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000 };
        private const int MinScale = 1, MaxScale = 24000;

        public static string Scale(int scale)
        {
            return "1:" + scale.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The scale somebody typed (50, 1:50, 1 : 50 or 1/50), or null.</summary>
        public static int? ParseScale(string text)
        {
            string raw = Clean(text).Replace(" ", "").Replace(",", "");
            int mark = raw.IndexOf(':');
            if (mark < 0) mark = raw.IndexOf('/');
            if (mark >= 0)
            {
                if (raw.Substring(0, mark) != "1") return null;
                raw = raw.Substring(mark + 1);
            }
            int value;
            if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value)) return null;
            return value < MinScale || value > MaxScale ? (int?)null : value;
        }

        // ---------------------------------------------------------- wording

        public static string Count(int n, string one, string many = null)
        {
            return n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? one : many ?? one + "s");
        }

        /// <summary>A number of elements of one kind, in the words the window and the report use.</summary>
        public static string Count(int n, LsKind kind)
        {
            switch (kind)
            {
                case LsKind.Text: return Count(n, "text note");
                case LsKind.Component: return Count(n, "family", "families");
                case LsKind.Symbol: return Count(n, "symbol");
                case LsKind.Tag: return Count(n, "tag");
                case LsKind.Line: return Count(n, "line");
                case LsKind.Region: return Count(n, "filled region");
                case LsKind.Span: return Count(n, "line based item");
                case LsKind.Image: return Count(n, "image");
                case LsKind.Import: return Count(n, "CAD import");
                case LsKind.Dim: return Count(n, "dimension");
                default: return Count(n, "other element");
            }
        }

        /// <summary>The order kinds are told in.</summary>
        public static readonly LsKind[] KindOrder =
        {
            LsKind.Text, LsKind.Component, LsKind.Symbol, LsKind.Tag, LsKind.Line, LsKind.Region, LsKind.Span, LsKind.Image,
            LsKind.Import, LsKind.Dim, LsKind.Other,
        };

        public static string Contents(IEnumerable<LsItem> items)
        {
            ILookup<LsKind, LsItem> kinds = items.ToLookup(i => i.Kind);
            List<string> parts = KindOrder.Where(kinds.Contains).Select(k => Count(kinds[k].Count(), k)).ToList();
            return parts.Count == 0 ? "Nothing in this view yet" : string.Join(", ", parts);
        }

        /// <summary>How differently something of a fixed size prints: "100 times larger".</summary>
        public static string Times(int oldScale, int newScale)
        {
            double ratio = (double)Math.Max(oldScale, newScale) / Math.Min(oldScale, newScale);
            return Math.Round(ratio, 1, MidpointRounding.AwayFromZero).ToString("0.#", CultureInfo.InvariantCulture) +
                   (oldScale > newScale ? " times larger" : " times smaller");
        }

        public static string PaperSize(LsBox box)
        {
            if (box == null) return "";
            return WholeMm(box.Width) + " x " + WholeMm(box.Height) + " mm on paper";
        }

        private static string WholeMm(double feet)
        {
            return Math.Round(feet * LsPlan.Mm, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
        }

        public static string ResizeHint(int dims, bool resize)
        {
            if (dims == 0)
                return resize ? "They print at the size they do now."
                              : "They keep the size they were drawn at. Lines that touch move as one piece.";
            string word = Count(dims, LsKind.Dim);
            return resize ? word + " will read a different value, because the lines they measure change size."
                          : "Off because the view has " + word + ": the drawing keeps its real size, so the values stay right.";
        }

        // ---------------------------------------------------------- names

        public static string Clean(string text)
        {
            return (text ?? "").Trim();
        }

        /// <summary>The name, or the name with the first free number from 2 after it.</summary>
        public static string FreeName(string wanted, ICollection<string> taken)
        {
            string name = wanted;
            for (int n = 2; taken.Contains(name); n++) name = wanted + " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
            return name;
        }

        /// <summary>
        /// SCH_IMPORT_ and the block's own name: no file name in front, no .dwg behind, and none of the characters Revit refuses.
        /// </summary>
        public static string BlockName(string raw)
        {
            string name = Regex.Split(Clean(raw), "[.]dwg", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
                .Select(p => p.Trim(' ', '.', ':', '-', '_')).LastOrDefault(p => p.Length > 0) ?? "Block";
            return "SCH_IMPORT_" + Regex.Replace(name, @"[\\:{}\[\]|;<>?`~]", "_");
        }

        // ---------------------------------------------------------- lines

        /// <summary>
        /// A polyline with no step shorter than <paramref name="least"/>, which Revit would refuse to draw. Its two ends stay
        /// where they are; empty when the whole of it is too short.
        /// </summary>
        public static List<LsPoint> LongerSteps(IList<LsPoint> points, double least)
        {
            var kept = new List<LsPoint>();
            if (points.Count < 2) return kept;
            Func<LsPoint, LsPoint, double> gap = (a, b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
            LsPoint last = points[points.Count - 1];
            kept.Add(points[0]);
            for (int i = 1; i < points.Count - 1; i++)
                if (gap(points[i], kept[kept.Count - 1]) > least) kept.Add(points[i]);
            while (kept.Count > 1 && gap(kept[kept.Count - 1], last) <= least) kept.RemoveAt(kept.Count - 1);
            if (gap(kept[kept.Count - 1], last) <= least) return new List<LsPoint>();
            kept.Add(last);
            return kept;
        }
    }
}
