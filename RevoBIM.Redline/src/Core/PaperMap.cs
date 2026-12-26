using System;
using System.Collections.Generic;

namespace RevoBIM.Redline.Core
{
    /// <summary>
    /// Finished pixels for dark paper. Each colour is worked out once and remembered. Two threads working out the same one get the same answer, so no lock.
    /// Pixels use the fill rule: the soft edge of a line is a pale colour, and lifting it would make every line ragged.
    /// </summary>
    public sealed class PaperMap
    {
        static readonly Dictionary<(int, bool), PaperMap> Made = [];
        readonly int[] _to = new int[1 << 24]; readonly double _paper; readonly bool _full; readonly int _level;

        PaperMap(double paper, bool full) { _paper = paper; _full = full; _level = (int)Math.Round(paper * 255); }

        public static PaperMap For(double paper, bool full)
        {
            var key = ((int)Math.Round(paper * 255), full);
            lock (Made) return Made.TryGetValue(key, out var had) ? had : Made[key] = new PaperMap(paper, full);
        }

        /// <summary>From and to 0xRRGGBB.</summary>
        public int Of(int rgb)
        {
            var known = _to[rgb]; if (known != 0) return known & 0xFFFFFF; // the marker bit tells "black" from "not yet"
            int r = rgb >> 16, g = rgb >> 8 & 255, b = rgb & 255, to;
            if (_full) to = Math.Max(_level, 255 - r) << 16 | Math.Max(_level, 255 - g) << 8 | Math.Max(_level, 255 - b);
            else { var c = ColourRule.Map(Rgb.From(r, g, b), _paper, ColourUse.Fill); to = (int)Math.Round(c.R * 255) << 16 | (int)Math.Round(c.G * 255) << 8 | (int)Math.Round(c.B * 255); }
            _to[rgb] = to | 1 << 30;
            return to;
        }

        /// <param name="step">3 for red, green, blue; 4 for BGRx.</param>
        public void Apply(byte[] p, int step)
        {
            int red = step == 3 ? 0 : 2, blue = 2 - red;
            for (var i = 0; i + step <= p.Length; i += step) { var to = Of(p[i + red] << 16 | p[i + 1] << 8 | p[i + blue]); p[i + red] = (byte)(to >> 16); p[i + 1] = (byte)(to >> 8); p[i + blue] = (byte)to; }
        }
    }
}
