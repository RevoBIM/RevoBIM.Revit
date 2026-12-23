using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
using RevoBIM.MarkupToRvt.Core;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.DwgReader
{
    /// <summary>drawing.dwg stem: writes stem.mrl and stem.json. Exit code 0; 1 with the reason, for people to read, on the error stream.</summary>
    internal static class Program
    {
        private static readonly SheetMaker Maker = new SheetMaker();
        private static readonly HashSet<string> Missing = new HashSet<string>();

        /// <summary>Row vectors, as in x' = x A + y C + E.</summary>
        private readonly struct Place
        {
            internal readonly double A, B, C, D, E, F;
            internal Place(double a, double b, double c, double d, double e, double f) { A = a; B = b; C = c; D = d; E = e; F = f; }
            internal double[] At(double x, double y) { return new[] { x * A + y * C + E, x * B + y * D + F }; }
            /// <summary>This first, then the other.</summary>
            internal Place Then(Place o) { return new Place(A * o.A + B * o.C, A * o.B + B * o.D, C * o.A + D * o.C, C * o.B + D * o.D, E * o.A + F * o.C + o.E, E * o.B + F * o.D + o.F); }
        }

        /// <summary>What a block hands down to what is in it: a thing on layer 0 is on the block's layer, and one "by block" has its colour.</summary>
        private sealed class Look { internal string Layer = "0"; internal int Colour = -1; }

        private static int Main(string[] args)
        {
            try
            {
                if (args.Length != 2) throw new InvalidDataException("Usage: RevoBIM.DwgReader <drawing> <where to>");
                CadDocument doc;
                try { doc = args[0].EndsWith(".dxf", StringComparison.OrdinalIgnoreCase) ? DxfReader.Read(args[0]) : ACadSharp.IO.DwgReader.Read(args[0]); }
                catch (Exception error) { throw new InvalidDataException("This drawing could not be read. Try saving it as an AutoCAD 2018 DWG. (" + error.Message + ")"); }
                double unit = Millimetres(doc.Header.InsUnits.ToString());
                foreach (Entity one in doc.Entities) Add(one, new Place(unit, 0, 0, unit, 0, 0), new Look(), 0);
                if (Maker.Count == 0) throw new InvalidDataException("There is no linework in this drawing's model space.");
                if (doc.Header.InsUnits.ToString() == "Unitless") Maker.Sheet.Notes.Add("The drawing does not say what its units are. It is taken to be in millimetres.");
                if (Missing.Count > 0) Maker.Sheet.Notes.Add("Drawings attached to this one are not in it: " + string.Join(", ", Missing.Take(6)) + ". Bind them in AutoCAD and link it again if they are needed.");
                Maker.Lines().Write(args[1] + ".mrl");
                MrFile.Write(args[1] + ".json", Maker.Sheet);
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error is InvalidDataException ? error.Message : "This drawing could not be read: " + error.Message);
                return 1;
            }
        }

        private static double Millimetres(string unit) { switch (unit) { case "Inches": return 25.4; case "Feet": return 304.8; case "Centimeters": return 10; case "Decimeters": return 100; case "Meters": return 1000; default: return 1; } }

        private static int Colour(Color colour, ACadSharp.Tables.Layer layer, Look from)
        {
            if (colour.IsByBlock) return from.Colour;
            if (colour.IsByLayer) { if (layer == null || layer.Name == "0" && from.Colour >= 0) return from.Colour; colour = layer.Color; }
            if (!colour.IsTrueColor && (colour.Index == 7 || colour.Index <= 0 || colour.Index > 255)) return -1; // black on white and white on black
            return colour.R << 16 | colour.G << 8 | colour.B;
        }

        private static void Run(Place m, Look look, List<double[]> points)
        {
            List<double[]> at = points.Select(p => m.At(p[0], p[1])).ToList();
            Maker.Round(at);
            for (int n = 1; n < at.Count; n++) Maker.Line(look.Layer, "", look.Colour, at[n - 1][0], at[n - 1][1], at[n][0], at[n][1]);
        }

        private static List<double[]> Arc(double x, double y, double r, double from, double sweep)
        {
            int pieces = Math.Max(4, (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 24)));
            return Enumerable.Range(0, pieces + 1).Select(n => new[] { x + r * Math.Cos(from + sweep * n / pieces), y + r * Math.Sin(from + sweep * n / pieces) }).ToList();
        }

        /// <summary>What is drawn from below has a normal the other way, which turns its x round.</summary>
        private static Place Seen(XYZ normal, Place m) { return normal.Z < 0 ? new Place(-1, 0, 0, 1, 0, 0).Then(m) : m; }

        private static double[] P(XYZ p) { return new[] { p.X, p.Y }; }

        private static void Add(Entity e, Place m, Look from, int depth)
        {
            if (e == null || depth > 16 || Maker.Count >= SheetMaker.Most) return;
            if (e.IsInvisible || e.Layer != null && (!e.Layer.IsOn || e.Layer.Flags.HasFlag(ACadSharp.Tables.LayerFlags.Frozen))) return;
            var look = new Look { Layer = e.Layer == null || e.Layer.Name == "0" ? from.Layer : e.Layer.Name, Colour = Colour(e.Color, e.Layer, from) };
            switch (e)
            {
                case Line l: Run(m, look, new List<double[]> { P(l.StartPoint), P(l.EndPoint) }); break;
                case ACadSharp.Entities.Arc a:
                {
                    double sweep = a.EndAngle - a.StartAngle;
                    while (sweep <= 1e-9) sweep += 2 * Math.PI;
                    Run(Seen(a.Normal, m), look, Arc(a.Center.X, a.Center.Y, a.Radius, a.StartAngle, sweep));
                    break;
                }
                case Circle c: Run(Seen(c.Normal, m), look, Arc(c.Center.X, c.Center.Y, c.Radius, 0, 2 * Math.PI)); break;
                case Ellipse el:
                {
                    List<double[]> points = el.PolygonalVertexes(64).Select(P).ToList();
                    if ((el.IsFullEllipse || Math.Abs(Math.Abs(el.EndParameter - el.StartParameter) - 2 * Math.PI) < 1e-6) && points.Count > 2) points.Add(points[0]);
                    Run(m, look, points);
                    break;
                }
                case Spline sp:
                {
                    List<XYZ> points;
                    if (!sp.TryPolygonalVertexes(64, out points)) break;
                    List<double[]> run = points.Select(P).ToList();
                    if (sp.IsClosed && run.Count > 2) run.Add(run[0]);
                    Run(m, look, run);
                    break;
                }
                case IPolyline pl:
                {
                    List<IVertex> v = pl.Vertices.ToList();
                    var run = new List<double[]>();
                    for (int n = 0; n < v.Count - (pl.IsClosed ? 0 : 1); n++)
                    {
                        IVector p = v[n].Location, q = v[(n + 1) % v.Count].Location;
                        if (run.Count == 0) run.Add(new[] { p[0], p[1] });
                        double bulge = v[n].Bulge, dx = q[0] - p[0], dy = q[1] - p[1], chord = Math.Sqrt(dx * dx + dy * dy);
                        if (Math.Abs(bulge) > 1e-9 && chord > 1e-9)
                        {
                            // The bulge is the tangent of a quarter of the arc's angle, positive anticlockwise.
                            double sweep = 4 * Math.Atan(bulge), off = chord / 2 / Math.Tan(sweep / 2), cx = (p[0] + q[0]) / 2 - dy / chord * off, cy = (p[1] + q[1]) / 2 + dx / chord * off;
                            run.AddRange(Arc(cx, cy, Math.Sqrt((p[0] - cx) * (p[0] - cx) + (p[1] - cy) * (p[1] - cy)), Math.Atan2(p[1] - cy, p[0] - cx), sweep).Skip(1));
                        }
                        else run.Add(new[] { q[0], q[1] });
                    }
                    Run(Seen(pl.Normal, m), look, run);
                    break;
                }
                case Insert ins:
                {
                    if (ins.Block == null) break;
                    if (ins.Block.Flags.HasFlag(ACadSharp.Blocks.BlockTypeFlags.XRef) && !ins.Block.Entities.Any()) { Missing.Add(ins.Block.Name); break; }
                    XYZ zero = ins.Block.BlockEntity.BasePoint;
                    double cos = Math.Cos(ins.Rotation), sin = Math.Sin(ins.Rotation);
                    Place place = new Place(1, 0, 0, 1, -zero.X, -zero.Y).Then(new Place(ins.XScale, 0, 0, ins.YScale, 0, 0)).Then(new Place(cos, sin, -sin, cos, ins.InsertPoint.X, ins.InsertPoint.Y)).Then(Seen(ins.Normal, m));
                    foreach (Entity child in ins.Block.Entities) if (!(child is AttributeDefinition)) Add(child, place, look, depth + 1);
                    foreach (AttributeEntity attribute in ins.Attributes) Add(attribute, m, look, depth + 1);
                    break;
                }
                case Dimension d: if (d.Block != null) foreach (Entity child in d.Block.Entities) Add(child, m, look, depth + 1); break;
                case Hatch h:
                    if (h.IsSolid) foreach (Hatch.BoundaryPath path in h.Paths)
                    {
                        List<double[]> points = path.GetPoints(24).Select(P).ToList();
                        if (points.Count > 2) { points.Add(points[0]); Run(Seen(h.Normal, m), look, points); }
                    }
                    break;
                case AttributeDefinition _: break;
                case TextEntity t:
                {
                    bool by = t.HorizontalAlignment != TextHorizontalAlignment.Left || t.VerticalAlignment != TextVerticalAlignmentType.Baseline;
                    XYZ at = by ? t.AlignmentPoint : t.InsertPoint;
                    double across = t.HorizontalAlignment == TextHorizontalAlignment.Left ? 0 : t.HorizontalAlignment == TextHorizontalAlignment.Right ? 1 : 0.5;
                    double up = t.VerticalAlignment == TextVerticalAlignmentType.Top ? 1 : t.VerticalAlignment == TextVerticalAlignmentType.Middle || t.HorizontalAlignment == TextHorizontalAlignment.Middle ? 0.5 : 0;
                    Words(t.Value, Seen(t.Normal, m), look, P(at), t.Height, t.Rotation, across, up);
                    break;
                }
                case MText mt:
                {
                    int n = (int)mt.AttachmentPoint - 1;
                    if (n < 0 || n > 8) n = 0;
                    Words(mt.PlainText, Seen(mt.Normal, m), look, P(mt.InsertPoint), mt.Height, mt.Rotation, n % 3 / 2.0, 1 - n / 3 / 2.0);
                    break;
                }
            }
        }

        /// <param name="across">0 when the point is the text's left, 1 its right.</param>
        /// <param name="up">0 when it is the foot of the text, 1 the top.</param>
        private static void Words(string text, Place m, Look look, double[] at, double height, double turn, double across, double up)
        {
            string[] lines = (text ?? "").Replace("\r", "").Split('\n');
            double cos = Math.Cos(turn), sin = Math.Sin(turn), step = height * 1.66, tall = height + step * (lines.Length - 1);
            for (int n = 0; n < lines.Length; n++)
            {
                string line = lines[n].Trim();
                if (line.Length == 0) continue;
                double wide = line.Length * height * 0.85; // near enough: the font is not known here
                double[] In(double x, double y) { return m.At(at[0] + x * cos - y * sin, at[1] + x * sin + y * cos); }
                double left = -across * wide, foot = (1 - up) * tall - height - n * step;
                double[] start = In(left, foot), end = In(left + wide, foot), middle = In(left + wide / 2, foot + height / 2), top = In(left, foot + height);
                Maker.Sheet.Texts.Add(new SheetText
                {
                    Text = line, X = start[0], Y = start[1], MiddleX = middle[0], MiddleY = middle[1], Colour = look.Colour,
                    Height = Math.Sqrt((top[0] - start[0]) * (top[0] - start[0]) + (top[1] - start[1]) * (top[1] - start[1])), Angle = Math.Atan2(end[1] - start[1], end[0] - start[0]) * 180 / Math.PI,
                });
            }
        }
    }
}
