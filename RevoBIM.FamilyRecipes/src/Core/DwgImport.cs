using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CSMath;
using Point = System.Windows.Point;

namespace RevoBIM.FamilyRecipes.Core
{
    /// <summary>
    /// Reads a DWG or DXF into sketch items, in millimetres, centred on the origin.
    /// Uses ACadSharp (MIT). Blocks are followed; hatch patterns, 3D and images are left out.
    /// </summary>
    public static class DwgImport
    {
        const int Limit = 20000;
        public static bool Handles(string path) { var e = Path.GetExtension(path).ToLowerInvariant(); return e == ".dwg" || e == ".dxf"; }

        public static List<SketchItem> Read(string path)
        {
            CadDocument doc;
            try { doc = path.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase) ? DxfReader.Read(path) : DwgReader.Read(path); }
            catch (Exception ex) { Log.Error("dwg " + path, ex); throw new InvalidDataException("This drawing could not be read. Try saving it as an AutoCAD 2018 DWG. (" + ex.Message + ")"); }
            var items = new List<SketchItem>(); var unit = Millimetres(doc.Header.InsUnits);
            var m = Matrix.Identity; m.Scale(unit, unit);
            foreach (var e in doc.Entities) Add(items, e, m, 0);
            var b = Geo.Bounds(items.SelectMany(i => i.IsText ? i.Points : Geo.Outline(i)));
            if (b.IsEmpty) throw new InvalidDataException("There is no linework in this drawing's model space.");
            var centre = Matrix.Identity; centre.Translate(-(b.Left + b.Right) / 2, -(b.Top + b.Bottom) / 2);
            foreach (var i in items) i.Transform(centre);
            return items;
        }

        static double Millimetres(ACadSharp.Types.Units.UnitsType u)
        {
            switch (u.ToString()) { case "Inches": return 25.4; case "Feet": return 304.8; case "Centimeters": return 10; case "Meters": return 1000; default: return 1; }
        }

        static Point P(XYZ p) { return new Point(p.X, p.Y); }
        static Point P(XY p) { return new Point(p.X, p.Y); }

        static void Add(List<SketchItem> list, Entity e, Matrix m, int depth)
        {
            if (list.Count >= Limit || depth > 12 || e == null) return;
            if (e.IsInvisible || (e.Layer != null && (!e.Layer.IsOn || e.Layer.Flags.HasFlag(ACadSharp.Tables.LayerFlags.Frozen)))) return;
            const string style = LineStyle.Default;
            switch (e)
            {
                case Line l: Put(list, m, SketchItem.Line(P(l.StartPoint), P(l.EndPoint), style)); break;
                case Arc a:
                {
                    m = Ocs(a.Normal, m); var c = P(a.Center); var sweep = a.EndAngle - a.StartAngle; while (sweep <= 1e-9) sweep += 2 * Math.PI;
                    Put(list, m, SketchItem.Arc(Geo.On(c, a.Radius, a.StartAngle), Geo.On(c, a.Radius, a.StartAngle + sweep / 2), Geo.On(c, a.Radius, a.StartAngle + sweep), style)); break;
                }
                case Circle c: Put(list, Ocs(c.Normal, m), SketchItem.Circle(P(c.Center), c.Radius, style)); break;
                case Ellipse el:
                {
                    var full = Math.Abs(Math.Abs(el.EndParameter - el.StartParameter) - 2 * Math.PI) < 1e-6 || el.IsFullEllipse;
                    if (full && Math.Abs(el.RadiusRatio - 1) < 1e-4) Put(list, m, SketchItem.Circle(P(el.Center), el.MajorAxis / 2, style));
                    else Run(list, m, el.PolygonalVertexes(64).Select(P).ToList(), full);
                    break;
                }
                case Spline sp: { List<XYZ> pts; if (sp.TryPolygonalVertexes(64, out pts)) Run(list, m, pts.Select(P).ToList(), sp.IsClosed); break; }
                case IPolyline pl:
                {
                    m = Ocs(pl.Normal, m); var v = pl.Vertices.ToList();
                    for (var i = 0; i < v.Count - (pl.IsClosed ? 0 : 1); i++) Bulge(list, m, V(v[i]), V(v[(i + 1) % v.Count]), v[i].Bulge);
                    break;
                }
                case Insert ins:
                {
                    if (ins.Block == null) break;
                    var b = Matrix.Identity; var o = ins.Block.BlockEntity.BasePoint;
                    b.Translate(-o.X, -o.Y); b.Scale(ins.XScale, ins.YScale); b.Rotate(ins.Rotation * 180 / Math.PI); b.Translate(ins.InsertPoint.X, ins.InsertPoint.Y);
                    var world = Matrix.Multiply(b, Ocs(ins.Normal, m));
                    foreach (var child in ins.Block.Entities) if (!(child is AttributeDefinition)) Add(list, child, world, depth + 1);
                    foreach (var at in ins.Attributes) Add(list, at, m, depth + 1);
                    break;
                }
                case Dimension d: if (d.Block != null) foreach (var child in d.Block.Entities) Add(list, child, m, depth + 1); break;
                case Hatch h:
                    if (!h.IsSolid) break;
                    foreach (var path in h.Paths)
                    {
                        var pts = Geo.Simplify(path.GetPoints(48).Select(P).ToList(), 1e-4);
                        if (pts.Count > 3 && Geo.Dist(pts[0], pts[pts.Count - 1]) < 1e-6) pts.RemoveAt(pts.Count - 1);
                        if (pts.Count >= 3) Put(list, Ocs(h.Normal, m), new SketchItem { Kind = ItemKind.Filled, Points = pts, Style = style });
                    }
                    break;
                case Solid s:
                    Put(list, m, new SketchItem { Kind = ItemKind.Filled, Points = { P(s.FirstCorner), P(s.SecondCorner), P(s.FourthCorner), P(s.ThirdCorner) }, Style = style }); break;
                case AttributeDefinition _: break;
                case TextEntity t:
                {
                    var middle = t.HorizontalAlignment != TextHorizontalAlignment.Left || t.VerticalAlignment != TextVerticalAlignmentType.Baseline;
                    var h = t.HorizontalAlignment == TextHorizontalAlignment.Right ? HAlign.Right : t.HorizontalAlignment == TextHorizontalAlignment.Left ? HAlign.Left : HAlign.Center;
                    var v = t.VerticalAlignment == TextVerticalAlignmentType.Top ? VAlign.Top : t.VerticalAlignment == TextVerticalAlignmentType.Middle || t.HorizontalAlignment == TextHorizontalAlignment.Middle ? VAlign.Middle : VAlign.Bottom;
                    Words(list, Ocs(t.Normal, m), t.Value, P(middle ? t.AlignmentPoint : t.InsertPoint), t.Height, t.Rotation, h, v, v == VAlign.Bottom && t.VerticalAlignment != TextVerticalAlignmentType.Bottom); break;
                }
                case MText mt:
                {
                    var n = (int)mt.AttachmentPoint - 1; if (n < 0 || n > 8) n = 0;
                    Words(list, Ocs(mt.Normal, m), mt.PlainText, P(mt.InsertPoint), mt.Height, mt.Rotation, (HAlign)(n % 3), (VAlign)(n / 3)); break;
                }
            }
        }

        static Point V(IVertex v) { var p = v.Location; return new Point(p[0], p[1]); }

        /// <summary>Entities drawn from below carry a normal of (0,0,-1), which mirrors their x.</summary>
        static Matrix Ocs(XYZ normal, Matrix m) { return normal.Z < 0 ? Matrix.Multiply(new Matrix(-1, 0, 0, 1, 0, 0), m) : m; }

        static void Words(List<SketchItem> list, Matrix m, string text, Point at, double height, double angle, HAlign h, VAlign v, bool baseline = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            // The height travels in Radius until the text is given a type.
            Put(list, m, new SketchItem { Kind = ItemKind.Text, Text = text.Trim(), Points = { at }, Radius = height, Rotation = angle * 180 / Math.PI, H = h, V = v, OnBaseline = baseline });
        }

        static void Bulge(List<SketchItem> list, Matrix m, Point a, Point b, double bulge)
        {
            if (Geo.Dist(a, b) < 1e-9) return;
            if (Math.Abs(bulge) < 1e-9) { Put(list, m, SketchItem.Line(a, b, LineStyle.Default)); return; }
            // The bulge is the height of the arc over half its chord; positive bends to the right of a to b.
            var d = b - a; var mid = Geo.Mid(a, b) + new Vector(d.Y, -d.X) * (bulge / 2);
            Put(list, m, SketchItem.Arc(a, mid, b, LineStyle.Default));
        }

        static void Run(List<SketchItem> list, Matrix m, List<Point> pts, bool closed)
        {
            if (closed && pts.Count > 2) pts.Add(pts[0]);
            pts = Geo.Simplify(pts, Geo.Bounds(pts).IsEmpty ? 0 : Math.Max(Geo.Bounds(pts).Width, Geo.Bounds(pts).Height) * 0.002);
            for (var i = 1; i < pts.Count; i++) if (Geo.Dist(pts[i - 1], pts[i]) > 1e-9) Put(list, m, SketchItem.Line(pts[i - 1], pts[i], LineStyle.Default));
        }

        static void Put(List<SketchItem> list, Matrix m, SketchItem i)
        {
            var even = Math.Abs(m.M11 * m.M21 + m.M12 * m.M22) < 1e-6 * Math.Abs(m.Determinant) + 1e-12 && Math.Abs((m.M11 * m.M11 + m.M12 * m.M12) / Math.Max(1e-12, m.M21 * m.M21 + m.M22 * m.M22) - 1) < 1e-3;
            if (!even && (i.Kind == ItemKind.Arc || i.Kind == ItemKind.Circle)) { Run(list, m, Geo.Outline(i), false); return; }
            i.Transform(m); list.Add(i);
        }
    }
}
