using System;
using System.Collections.Generic;
using System.Linq;

namespace RevoBIM.Tools.LegendScaler
{
    /// <summary>
    /// Where the paper-sized parts of a family are pinned, on each axis. A family's box is its body, at real size, and
    /// whatever in it is sized on paper. Two different pins on one axis mean two such parts: the symbol, and the dot Revit
    /// draws at a room calculation point some way off.
    /// </summary>
    internal sealed class LsPins
    {
        /// <summary>The scales a family is measured at: there a nested symbol outgrows its body.</summary>
        public const int ProbeLow = 6000, ProbeHigh = 12000;
        /// <summary>Pins this close are one and the same.</summary>
        private const double Same = 5.0 / LsPlan.Mm;
        private const double Near = 50.0 / LsPlan.Mm;

        public readonly List<double> X = new List<double>();
        public readonly List<double> Y = new List<double>();
        /// <summary>The middle of the box at the higher probe scale, which is the scale types are lent at.</summary>
        public LsPoint Middle;

        /// <summary>
        /// From the family's box at the two probe scales. An edge that a paper-sized part reaches moves in a straight line
        /// with the scale; run that line back to nothing and it ends at the part's pin.
        /// </summary>
        public static LsPins Of(LsBox low, LsBox high)
        {
            var pins = new LsPins { Middle = high.Centre };
            Edge(low.X0, high.X0, pins.X);
            Edge(low.X1, high.X1, pins.X);
            Edge(low.Y0, high.Y0, pins.Y);
            Edge(low.Y1, high.Y1, pins.Y);
            return pins;
        }

        private static void Edge(double low, double high, List<double> pins)
        {
            double slope = (high - low) / (ProbeHigh - ProbeLow);
            if (Math.Abs(slope) > 0.02 / LsPlan.Mm) pins.Add(low - slope * ProbeLow);   // 0.02 mm on paper
        }

        public static bool Agree(IList<double> pins)
        {
            return pins.Count == 2 && Math.Abs(pins[0] - pins[1]) <= Same;
        }

        /// <summary>The point both axes agree on, or null when a second part is in play.</summary>
        public LsPoint? OnePoint()
        {
            return Agree(X) && Agree(Y) ? new LsPoint((X[0] + X[1]) / 2.0, (Y[0] + Y[1]) / 2.0) : (LsPoint?)null;
        }

        /// <summary>
        /// Whether to believe the geometry's placement of a family. Some legend components give one that has nothing to do with the
        /// view. A true one is inside the family's box, or on its edge, and at every scale, so box and placement have to be from
        /// the same one: the insertion point moves with the scale.
        /// </summary>
        public static bool Within(LsBox box, LsPoint at, int scale)
        {
            return box.Contains(at, Same + 0.1 / LsPlan.Mm * scale);   // 0.1 mm on paper
        }

        /// <summary>
        /// How far the symbol sits from the insertion point, at real size, from the family's box and insertion point at the two
        /// probe scales. Nothing for a family with a calculation point: that is always held at its insertion point.
        /// </summary>
        public static LsPoint OffInsertion(LsPins fromInsertion, bool? dotted)
        {
            var none = new double[0];
            return new LsPoint(Choose(fromInsertion.X, 0.0, none, 0.0, dotted), Choose(fromInsertion.Y, 0.0, none, 0.0, dotted));
        }

        public static bool SamePoint(LsPoint a, LsPoint b)
        {
            return Math.Abs(a.X - b.X) <= Same && Math.Abs(a.Y - b.Y) <= Same;
        }

        /// <summary>
        /// The symbol's place on one axis. <paramref name="insertion"/>: the family's insertion point, or null if it could not
        /// be found. <paramref name="dotted"/>: true, false or null for a family with a room calculation point, without one, or
        /// not known. <paramref name="hints"/>: where the neighbours say the symbol should be.
        /// </summary>
        public static double Choose(IList<double> pins, double? insertion, IList<double> hints, double middle, bool? dotted)
        {
            if (dotted == false && Agree(pins)) return (pins[0] + pins[1]) / 2.0;   // nothing else in it could mislead
            if (insertion != null)
            {
                double at = insertion.Value;
                if (dotted == true) return at;   // any pin may be the calculation dot's
                List<double> near = pins.Where(p => Math.Abs(p - at) <= Near).ToList();
                return near.Count > 0 ? near.OrderBy(p => Math.Abs(p - at)).First() : at;
            }
            if (pins.Count == 0) return middle;
            if (Agree(pins)) return (pins[0] + pins[1]) / 2.0;
            return hints.Count > 0 ? pins.OrderBy(p => hints.Min(h => Math.Abs(p - h))).First() : pins[0];
        }

        /// <summary>
        /// Each vote says how far a family's own symbol sits from the point the stand-in gave. Families with their symbol
        /// squarely on their insertion point all say the same, and that is how far the stand-in is out; calculation dots set
        /// off from their families each say something else. Null without two that agree, or one that is certain.
        /// </summary>
        public static LsPoint? SharedOffset(IList<LsVote> votes)
        {
            LsPoint? best = null;
            int most = 0;
            foreach (LsVote vote in votes)
            {
                int count = votes.Count(v => Math.Abs(v.Out.X - vote.Out.X) <= Same && Math.Abs(v.Out.Y - vote.Out.Y) <= Same) + (vote.Certain ? 1 : 0);
                if (count <= most) continue;
                best = vote.Out;
                most = count;
            }
            return most >= 2 ? best : null;
        }
    }

    internal readonly struct LsVote
    {
        public readonly LsPoint Out;
        public readonly bool Certain;

        public LsVote(LsPoint @out, bool certain)
        {
            Out = @out;
            Certain = certain;
        }
    }

    /// <summary>What was measured of one family, and where it is to be held.</summary>
    internal sealed class LsFamily
    {
        public long Key;
        /// <summary>The middle of its box: held when nothing better is found.</summary>
        public LsPoint Middle;
        public LsPins Pins;
        /// <summary>With a room calculation point, without one, or null when it cannot be read.</summary>
        public bool? Dotted;
        /// <summary>Its insertion point, once found.</summary>
        public LsPoint? Insertion;
        /// <summary>The symbol's offset from an insertion point that can be read at any scale, or null when it cannot.</summary>
        public LsPoint? Off;
        /// <summary>How the insertion point was found, for the log.</summary>
        public string Source = "none";
        /// <summary>Set by <see cref="LsHold.Settle"/>: the point that keeps its place on paper.</summary>
        public LsPoint Held;
    }

    /// <summary>
    /// Finds the symbol inside each family, so that is what is held in place. The box round a family also takes in its body and
    /// its room calculation dot, so the middle of the box is no guide. The scaler does the measuring; the deciding is here.
    /// </summary>
    internal static class LsHold
    {
        /// <summary>
        /// Whose type to lend to all the legend components: one whose symbol is certain, else not known, else with a
        /// calculation point. Null when no family has its parts all on one point.
        /// </summary>
        public static LsFamily Lender(IEnumerable<LsFamily> families)
        {
            return families.Where(f => f.Pins.OnePoint() != null).OrderBy(f => f.Dotted == false ? 0 : f.Dotted == null ? 1 : 2).FirstOrDefault();
        }

        /// <summary>
        /// A legend component has no insertion point to read, but may keep the same one when its type is changed. So all were lent
        /// one type and measured (<paramref name="lent"/>, by key), and here every family votes on how far the stand-in itself
        /// is out, those with a calculation point included. Sets the insertion point of each family lent to that has none yet, and
        /// returns how far out the stand-in was; null when the votes do not settle it, and then nothing is set.
        /// Revit 2024 was seen to keep the middle of the box instead. Then the swap only hands back what was there, or contradicts
        /// an insertion point already known, and none of it is used: <paramref name="why"/> says so.
        /// </summary>
        public static LsPoint? TakeSwap(IEnumerable<LsFamily> families, IDictionary<long, LsPins> lent, out int votes, out string why)
        {
            why = "not settled";
            var found = new List<KeyValuePair<LsFamily, LsPoint>>();
            foreach (LsFamily family in families)
            {
                LsPins pins;
                LsPoint? at = lent.TryGetValue(family.Key, out pins) ? pins.OnePoint() : null;
                if (at != null) found.Add(new KeyValuePair<LsFamily, LsPoint>(family, at.Value));
            }
            var said = new List<LsVote>();
            foreach (KeyValuePair<LsFamily, LsPoint> one in found)
            {
                LsPoint? mine = one.Key.Pins.OnePoint();
                if (mine != null) said.Add(new LsVote(mine.Value - one.Value, one.Key.Dotted == false));
            }
            votes = said.Count;
            LsPoint? off = LsPins.SharedOffset(said);
            if (off == null) return null;
            if (found.All(one => LsPins.SamePoint(one.Value + off.Value, one.Key.Pins.Middle)))
            {
                why = "not used: it only gave back the middle of each box";
                return null;
            }
            if (found.Any(one => one.Key.Insertion != null && !LsPins.SamePoint(one.Value + off.Value, one.Key.Insertion.Value)))
            {
                why = "not used: it does not agree with the geometry";
                return null;
            }
            why = "";
            foreach (KeyValuePair<LsFamily, LsPoint> one in found)
            {
                if (one.Key.Insertion != null) continue;
                one.Key.Insertion = one.Value + off.Value;
                one.Key.Source = "type swap";
            }
            return off;
        }

        /// <summary>
        /// Decides where each family is held. <paramref name="textRows"/>: the middle height of every text note. A family whose
        /// pins disagree and whose insertion point is not known goes to the pin nearest a row of text, in the others' column.
        /// </summary>
        public static void Settle(IList<LsFamily> families, IList<double> textRows)
        {
            List<double> columns = families.Where(f => LsPins.Agree(f.Pins.X)).Select(f => (f.Pins.X[0] + f.Pins.X[1]) / 2.0).OrderBy(x => x).ToList();
            var column = new List<double>();
            if (columns.Count > 0) column.Add(columns[columns.Count / 2]);
            foreach (LsFamily f in families)
                f.Held = f.Off != null ? f.Insertion.Value + f.Off.Value : new LsPoint(LsPins.Choose(f.Pins.X, f.Insertion?.X, column, f.Middle.X, f.Dotted),
                                     LsPins.Choose(f.Pins.Y, f.Insertion?.Y, textRows, f.Middle.Y, f.Dotted));
        }
    }
}
