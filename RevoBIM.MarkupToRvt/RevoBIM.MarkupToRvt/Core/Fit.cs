using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt.Core
{
    /// <summary>
    /// How a drawing lies on the plan: moved, turned and scaled the same both ways, never stretched. x' = A x - B y + X, y' = B x + A y + Y,
    /// from the drawing's millimetres to the model's. Never changed once made.
    /// </summary>
    [DataContract]
    internal sealed class Fit
    {
        [DataMember(Name = "a")] internal double A = 1;
        [DataMember(Name = "b")] internal double B;
        [DataMember(Name = "x")] internal double X;
        [DataMember(Name = "y")] internal double Y;

        internal double Scale { get { return Math.Sqrt(A * A + B * B); } }
        /// <summary>Radians, anticlockwise.</summary>
        internal double Turn { get { return Math.Atan2(B, A); } }

        internal double[] To(double x, double y) { return new[] { A * x - B * y + X, B * x + A * y + Y }; }

        internal double[] Back(double x, double y)
        {
            double k = A * A + B * B;
            x -= X; y -= Y;
            return new[] { (A * x + B * y) / k, (A * y - B * x) / k };
        }

        /// <summary>With this scale and turn, and this point of the drawing on that point of the plan.</summary>
        internal static Fit Of(double scale, double turn, double[] from, double[] to)
        {
            double a = scale * Math.Cos(turn), b = scale * Math.Sin(turn);
            return new Fit { A = a, B = b, X = to[0] - a * from[0] + b * from[1], Y = to[1] - b * from[0] - a * from[1] };
        }

        /// <summary>Null when the two points are the same.</summary>
        internal static Fit Two(double[] from1, double[] to1, double[] from2, double[] to2)
        {
            double fx = from2[0] - from1[0], fy = from2[1] - from1[1], tx = to2[0] - to1[0], ty = to2[1] - to1[1];
            double f = Math.Sqrt(fx * fx + fy * fy), t = Math.Sqrt(tx * tx + ty * ty);
            if (f < 1e-6 || t < 1e-6) return null;
            return Of(t / f, Math.Atan2(ty, tx) - Math.Atan2(fy, fx), from1, to1);
        }

        internal Fit Moved(double dx, double dy) { return new Fit { A = A, B = B, X = X + dx, Y = Y + dy }; }
        /// <summary>Turned and rescaled with this point of the plan staying where it is.</summary>
        internal Fit About(double[] at, double scale, double turn) { return Of(scale, turn, Back(at[0], at[1]), at); }
    }

    /// <summary>One grid, and how far the drawing's is from Revit's.</summary>
    [DataContract]
    internal sealed class GridMiss
    {
        [DataMember(Name = "name")] internal string Name = "";
        [DataMember(Name = "mm")] internal double Mm;
    }

    internal sealed class GridFit
    {
        internal Fit Fit;
        /// <summary>Each grid used, with its error when it is left out of the fit: a grid cannot vouch for itself.</summary>
        internal List<GridMiss> Misses = new List<GridMiss>();
        /// <summary>Names found on both that would not go together with the rest.</summary>
        internal List<string> Left = new List<string>();
        /// <summary>Why there is no fit.</summary>
        internal string Trouble = "";

        internal sealed class Bubble { internal string Name; internal double X, Y; }
        /// <summary>A bubble lies somewhere along its grid's line, so it only says how far sideways the drawing is: across (Nx, Ny), at D.</summary>
        private sealed class Tie { internal string Name; internal double X, Y, Nx, Ny, D; }

        /// <summary>Circles with a short name in them.</summary>
        internal static List<Bubble> Bubbles(Sheet sheet)
        {
            var found = new List<Bubble>();
            foreach (SheetText text in sheet.Texts)
            {
                if (text.Comment || text.Text.Length > 6) continue;
                SheetCircle round = sheet.Circles.Where(c => Math.Abs(c.X - text.MiddleX) < c.R * 0.5 && Math.Abs(c.Y - text.MiddleY) < c.R * 0.5 && c.R > text.Height * 0.6 && c.R < text.Height * 6).OrderBy(c => c.R).FirstOrDefault();
                if (round != null && !found.Any(one => one.Name == Name(text.Text) && Math.Abs(one.X - round.X) + Math.Abs(one.Y - round.Y) < round.R * 0.2)) found.Add(new Bubble { Name = Name(text.Text), X = round.X, Y = round.Y });
            }
            return found;
        }

        private static string Name(string text) { return text.Trim().ToUpperInvariant(); }

        internal static GridFit Find(List<Bubble> bubbles, IEnumerable<MrGrid> grids)
        {
            var ties = new List<Tie>();
            // The model's own grid before a link's of the same name.
            var known = grids.Where(one => one.Points.Length == 2).GroupBy(one => Name(one.Name)).ToDictionary(group => group.Key, group => group.OrderBy(one => !string.IsNullOrEmpty(one.From)).First());
            foreach (Bubble bubble in bubbles)
            {
                if (!known.TryGetValue(bubble.Name, out MrGrid grid)) continue;
                double dx = grid.Points[1][0] - grid.Points[0][0], dy = grid.Points[1][1] - grid.Points[0][1], length = Math.Sqrt(dx * dx + dy * dy);
                if (length < 1) continue;
                double nx = -dy / length, ny = dx / length;
                ties.Add(new Tie { Name = bubble.Name, X = bubble.X, Y = bubble.Y, Nx = nx, Ny = ny, D = nx * grid.Points[0][0] + ny * grid.Points[0][1] });
            }
            if (bubbles.Count == 0) return new GridFit { Trouble = "No grid bubbles were found on this drawing. Use Two points instead." };
            if (ties.Select(one => one.Name).Distinct().Count() < 3) return new GridFit { Trouble = "The drawing's grid names do not match enough of Revit's (" + string.Join(", ", bubbles.Select(one => one.Name).Distinct().Take(12)) + "). Use Two points instead." };

            // Sheets hold other circles with letters in, so tries are made from a few at a time and the one most agree with wins.
            var random = new Random(1);
            List<Tie> best = new List<Tie>();
            int bestNames = 0;
            for (int turn = 0; turn < 4000; turn++)
            {
                List<Tie> few = Enumerable.Range(0, 4).Select(n => ties[random.Next(ties.Count)]).Distinct().ToList();
                if (few.Count < 4) continue;
                Fit guess = Solve(few);
                if (guess == null || guess.Scale < 0.001) continue;
                List<Tie> agree = ties.Where(one => Math.Abs(Miss(guess, one)) < 60).ToList();
                int names = agree.Select(one => one.Name).Distinct().Count();
                // By bubbles, not names: turned a degree, a wrong fit can catch one end of every grid, but not both.
                if (agree.Count > best.Count || agree.Count == best.Count && names > bestNames) { best = agree; bestNames = names; }
            }
            Fit fit = best.Count < 5 ? null : Solve(best);
            // Four numbers are found, so agreement of four ties says nothing: more have to agree, both ways across the plan.
            if (fit == null || bestNames < 3) return new GridFit { Trouble = "The drawing's grids could not be matched to Revit's. Use Two points instead." };
            best = ties.Where(one => Math.Abs(Miss(fit, one)) < 60).ToList();
            fit = Solve(best) ?? fit;

            var result = new GridFit { Fit = fit };
            foreach (var group in best.GroupBy(one => one.Name))
            {
                Fit without = Solve(best.Where(one => one.Name != group.Key).ToList()) ?? fit;
                result.Misses.Add(new GridMiss { Name = group.Key, Mm = Math.Round(group.Max(one => Math.Abs(Miss(without, one))), 1) });
            }
            result.Misses = result.Misses.OrderByDescending(one => one.Mm).ToList();
            result.Left = ties.Select(one => one.Name).Distinct().Where(name => best.All(one => one.Name != name)).ToList();
            return result;
        }

        private static double Miss(Fit fit, Tie tie) { double[] at = fit.To(tie.X, tie.Y); return tie.Nx * at[0] + tie.Ny * at[1] - tie.D; }

        /// <summary>The fit with the least error at all of them, or null when they do not fix it (all one way across, for instance).</summary>
        private static Fit Solve(List<Tie> ties)
        {
            if (ties.Count < 4) return null;
            // About the middle and at a like size, or the numbers are too far apart to solve well.
            double mx = ties.Average(one => one.X), my = ties.Average(one => one.Y), size = Math.Max(1e-9, ties.Max(one => Math.Abs(one.X - mx) + Math.Abs(one.Y - my)));
            var m = new double[4, 5];
            foreach (Tie one in ties)
            {
                double x = (one.X - mx) / size, y = (one.Y - my) / size;
                double[] row = { one.Nx * x + one.Ny * y, one.Ny * x - one.Nx * y, one.Nx, one.Ny, one.D };
                for (int i = 0; i < 4; i++) for (int j = 0; j < 5; j++) m[i, j] += row[i] * row[j] / ties.Count;
            }
            for (int i = 0; i < 4; i++)
            {
                int pivot = i;
                for (int k = i + 1; k < 4; k++) if (Math.Abs(m[k, i]) > Math.Abs(m[pivot, i])) pivot = k;
                if (Math.Abs(m[pivot, i]) < 1e-4) return null;
                for (int j = 0; j < 5; j++) { double was = m[i, j]; m[i, j] = m[pivot, j]; m[pivot, j] = was; }
                for (int k = 0; k < 4; k++)
                {
                    if (k == i) continue;
                    double by = m[k, i] / m[i, i];
                    for (int j = i; j < 5; j++) m[k, j] -= by * m[i, j];
                }
            }
            double a = m[0, 4] / m[0, 0] / size, b = m[1, 4] / m[1, 1] / size, tx = m[2, 4] / m[2, 2], ty = m[3, 4] / m[3, 3];
            return new Fit { A = a, B = b, X = tx - a * mx + b * my, Y = ty - b * mx - a * my };
        }
    }

    /// <summary>What a click means: the end of a line near it, else where two lines cross, else the line itself.</summary>
    internal static class Snap
    {
        internal enum Kind { None, End, Cross, On }

        /// <param name="reach">How near, in the lines' own millimetres.</param>
        internal static double[] Find(MrLines lines, IEnumerable<MrLayer> layers, double x, double y, double reach, out Kind kind)
        {
            kind = Kind.None;
            x -= lines.OriginX; y -= lines.OriginY;
            double best = reach * reach, bestOn = best;
            double[] end = null, on = null;
            var near = new List<double[]>();
            foreach (MrLayer layer in layers)
            {
                float[] xy = layer.Xy;
                for (int n = 0; n + 3 < xy.Length; n += 4)
                {
                    double x1 = xy[n] - x, y1 = xy[n + 1] - y, x2 = xy[n + 2] - x, y2 = xy[n + 3] - y;
                    if (x1 > reach && x2 > reach || x1 < -reach && x2 < -reach || y1 > reach && y2 > reach || y1 < -reach && y2 < -reach) continue;
                    double d1 = x1 * x1 + y1 * y1, d2 = x2 * x2 + y2 * y2, dx = x2 - x1, dy = y2 - y1, long2 = dx * dx + dy * dy;
                    if (d1 < best) { best = d1; end = new[] { x1, y1 }; }
                    if (d2 < best) { best = d2; end = new[] { x2, y2 }; }
                    double t = long2 < 1e-12 ? 0 : Math.Max(0, Math.Min(1, -(x1 * dx + y1 * dy) / long2)), px = x1 + t * dx, py = y1 + t * dy, d = px * px + py * py;
                    if (d > reach * reach) continue;
                    if (d < bestOn) { bestOn = d; on = new[] { px, py }; }
                    if (near.Count < 80) near.Add(new[] { x1, y1, x2, y2 });
                }
            }
            double[] cross = null;
            double bestCross = reach * reach;
            for (int i = 0; i < near.Count; i++) for (int j = i + 1; j < near.Count; j++)
            {
                double[] p = near[i], q = near[j];
                double ax = p[2] - p[0], ay = p[3] - p[1], bx = q[2] - q[0], by = q[3] - q[1], det = ax * by - ay * bx;
                if (Math.Abs(det) < 0.05 * Math.Sqrt((ax * ax + ay * ay) * (bx * bx + by * by)) || Math.Abs(det) < 1e-12) continue; // as good as parallel
                double t = ((q[0] - p[0]) * by - (q[1] - p[1]) * bx) / det, u = ((q[0] - p[0]) * ay - (q[1] - p[1]) * ax) / det;
                if (t < 0 || t > 1 || u < 0 || u > 1) continue;
                double cx = p[0] + t * ax, cy = p[1] + t * ay, d = cx * cx + cy * cy;
                if (d < bestCross) { bestCross = d; cross = new[] { cx, cy }; }
            }
            // A crossing right at the pointer beats an end further off: dashed lines are nothing but ends.
            double[] found = cross != null && (end == null || bestCross <= best) ? cross : end ?? on;
            if (found == null) return null;
            kind = found == cross ? Kind.Cross : found == end ? Kind.End : Kind.On;
            return new[] { found[0] + x + lines.OriginX, found[1] + y + lines.OriginY };
        }
    }
}
