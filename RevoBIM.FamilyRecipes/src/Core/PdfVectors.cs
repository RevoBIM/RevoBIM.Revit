using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace RevoBIM.FamilyRecipes.Core
{
    /// <summary>Reads the linework out of a PDF page. A page that is only a scan gives nothing.</summary>
    static partial class Pdf
    {
        [StructLayout(LayoutKind.Sequential)] struct FS_MATRIX { public float A, B, C, D, E, F; }
        [DllImport(Dll)] static extern int FPDFPage_CountObjects(IntPtr page);
        [DllImport(Dll)] static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
        [DllImport(Dll)] static extern int FPDFPageObj_GetType(IntPtr obj);
        [DllImport(Dll)] static extern int FPDFPageObj_GetMatrix(IntPtr obj, out FS_MATRIX m);
        [DllImport(Dll)] static extern int FPDFFormObj_CountObjects(IntPtr form);
        [DllImport(Dll)] static extern IntPtr FPDFFormObj_GetObject(IntPtr form, uint index);
        [DllImport(Dll)] static extern int FPDFPath_CountSegments(IntPtr path);
        [DllImport(Dll)] static extern IntPtr FPDFPath_GetPathSegment(IntPtr path, int index);
        [DllImport(Dll)] static extern int FPDFPath_GetDrawMode(IntPtr path, out int fill, out int stroke);
        [DllImport(Dll)] static extern int FPDFPathSegment_GetPoint(IntPtr seg, out float x, out float y);
        [DllImport(Dll)] static extern int FPDFPathSegment_GetType(IntPtr seg);
        [DllImport(Dll)] static extern int FPDFPathSegment_GetClose(IntPtr seg);
        [DllImport(Dll)] static extern int FPDFPageObj_GetFillColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
        [DllImport(Dll)] static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(Dll)] static extern void FPDFText_ClosePage(IntPtr text);
        [DllImport(Dll)] static extern uint FPDFTextObj_GetText(IntPtr obj, IntPtr text, byte[] buffer, uint length);
        [DllImport(Dll)] static extern int FPDFTextObj_GetFontSize(IntPtr obj, out float size);

        const double Mm = 25.4 / 72; const int MaxObjects = 60000;

        static T OnPage<T>(string path, int index, Func<IntPtr, T> use)
        {
            return Open(path, doc =>
            {
                var page = FPDF_LoadPage(doc, index);
                if (page == IntPtr.Zero) throw new System.IO.InvalidDataException("Page " + (index + 1) + " could not be read.");
                try { return use(page); } finally { FPDF_ClosePage(page); }
            });
        }

        public static Size SizeMm(string path, int index) { return OnPage(path, index, p => new Size(FPDF_GetPageWidthF(p) * Mm, FPDF_GetPageHeightF(p) * Mm)); }

        /// <summary>Lines, arcs, circles, solid fills and text in millimetres from the middle of the page, y up.</summary>
        public static List<SketchItem> Vectors(string path, int index)
        {
            return OnPage(path, index, page =>
            {
                var items = new List<SketchItem>(); var text = FPDFText_LoadPage(page);
                try
                {
                    var m = new Matrix(Mm, 0, 0, Mm, -FPDF_GetPageWidthF(page) * Mm / 2, -FPDF_GetPageHeightF(page) * Mm / 2);
                    for (var i = 0; i < Math.Min(MaxObjects, FPDFPage_CountObjects(page)); i++) Add(items, FPDFPage_GetObject(page, i), m, text, 0);
                }
                finally { if (text != IntPtr.Zero) FPDFText_ClosePage(text); }
                return items;
            });
        }

        static void Add(List<SketchItem> items, IntPtr obj, Matrix parent, IntPtr text, int depth)
        {
            if (obj == IntPtr.Zero || depth > 8 || items.Count > MaxObjects) return;
            FS_MATRIX f; var m = FPDFPageObj_GetMatrix(obj, out f) != 0 ? Matrix.Multiply(new Matrix(f.A, f.B, f.C, f.D, f.E, f.F), parent) : parent;
            switch (FPDFPageObj_GetType(obj))
            {
                case 1: Words(items, obj, m, text); break;
                case 2: Path(items, obj, m); break;
                case 5: for (uint i = 0; i < FPDFFormObj_CountObjects(obj); i++) Add(items, FPDFFormObj_GetObject(obj, i), m, text, depth + 1); break;
            }
        }

        static void Words(List<SketchItem> items, IntPtr obj, Matrix m, IntPtr text)
        {
            float size; if (text == IntPtr.Zero || FPDFTextObj_GetFontSize(obj, out size) == 0) return;
            var need = FPDFTextObj_GetText(obj, text, null, 0); if (need < 4 || need > 4000) return;
            var buffer = new byte[need]; FPDFTextObj_GetText(obj, text, buffer, need);
            var words = Encoding.Unicode.GetString(buffer).TrimEnd('\0', ' '); if (words.Trim().Length == 0) return;
            var up = m.Transform(new Vector(0, 1)).Length; var along = m.Transform(new Vector(1, 0));
            // Capitals are about 0.72 of the font size, and Revit measures text by its capitals.
            items.Add(new SketchItem { Kind = ItemKind.Text, Text = words, Points = { m.Transform(new Point(0, 0)) }, Radius = size * up * 0.72, Rotation = Math.Round(Math.Atan2(along.Y, along.X) * 180 / Math.PI, 2), H = HAlign.Left, V = VAlign.Bottom, OnBaseline = true });
        }

        static void Path(List<SketchItem> items, IntPtr obj, Matrix m)
        {
            int fill, stroke; if (FPDFPath_GetDrawMode(obj, out fill, out stroke) == 0 || (fill == 0 && stroke == 0)) return;
            uint r = 0, g = 0, b = 0, a = 255; if (fill != 0) FPDFPageObj_GetFillColor(obj, out r, out g, out b, out a);
            var solid = fill != 0 && a > 40 && r + g + b < 600; if (!solid && stroke == 0) return; // white fills are page background
            var loops = new List<List<object>>(); Point at = new Point(), start = new Point(); List<object> loop = null; var curve = new List<Point>();
            for (var i = 0; i < FPDFPath_CountSegments(obj); i++)
            {
                var s = FPDFPath_GetPathSegment(obj, i); float x, y; if (s == IntPtr.Zero || FPDFPathSegment_GetPoint(s, out x, out y) == 0) continue;
                var p = m.Transform(new Point(x, y)); var type = FPDFPathSegment_GetType(s);
                if (type == 2) { loop = new List<object>(); loops.Add(loop); at = start = p; curve.Clear(); }
                else if (loop == null) continue;
                else if (type == 0) { if (Geo.Dist(at, p) > 1e-6) loop.Add(new[] { at, p }); at = p; }
                else if (type == 1) { curve.Add(p); if (curve.Count == 3) { loop.Add(new[] { at, curve[0], curve[1], curve[2] }); at = curve[2]; curve.Clear(); } }
                if (loop != null && FPDFPathSegment_GetClose(s) != 0 && Geo.Dist(at, start) > 1e-6) { loop.Add(new[] { at, start }); at = start; }
            }
            foreach (var l in loops.Where(l => l.Count > 0))
            {
                var pieces = l.Cast<Point[]>().ToList(); var pts = new List<Point> { pieces[0][0] };
                foreach (var q in pieces) if (q.Length == 2) pts.Add(q[1]); else for (var k = 1; k <= 12; k++) pts.Add(Bezier(q, k / 12.0));
                var closed = Geo.Dist(pts[0], pts[pts.Count - 1]) < 1e-3; var box = Geo.Bounds(pts); var size = Math.Max(box.Width, box.Height);
                if (solid)
                {
                    var shape = Geo.Simplify(pts, Math.Max(0.002, size * 0.002)); if (closed && shape.Count > 1) shape.RemoveAt(shape.Count - 1);
                    // CAD exports often draw a line as a very thin filled box.
                    if (Math.Min(box.Width, box.Height) < 0.4 && size > 1) items.Add(box.Width > box.Height ? SketchItem.Line(new Point(box.Left, (box.Top + box.Bottom) / 2), new Point(box.Right, (box.Top + box.Bottom) / 2), LineStyle.Default) : SketchItem.Line(new Point((box.Left + box.Right) / 2, box.Top), new Point((box.Left + box.Right) / 2, box.Bottom), LineStyle.Default));
                    else if (shape.Count >= 3) items.Add(new SketchItem { Kind = ItemKind.Filled, Points = shape, Style = LineStyle.Default });
                    continue;
                }
                Point c; double radius;
                if (pieces.All(q => q.Length == 4) && Geo.FitCircle(pts, out c, out radius) < Math.Max(0.004, radius * 0.004))
                { items.Add(closed ? SketchItem.Circle(c, radius, LineStyle.Default) : SketchItem.Arc(pts[0], pts[pts.Count / 2], pts[pts.Count - 1], LineStyle.Default)); continue; }
                foreach (var q in pieces)
                {
                    if (q.Length == 2) { items.Add(SketchItem.Line(q[0], q[1], LineStyle.Default)); continue; }
                    var run = Enumerable.Range(0, 13).Select(k => Bezier(q, k / 12.0)).ToList();
                    if (Geo.FitCircle(run, out c, out radius) < Math.Max(0.01, Geo.Dist(q[0], q[3]) * 0.01) && radius < 1000) items.Add(SketchItem.Arc(run[0], run[6], run[12], LineStyle.Default));
                    else { run = Geo.Simplify(run, Math.Max(0.01, size * 0.003)); for (var k = 1; k < run.Count; k++) items.Add(SketchItem.Line(run[k - 1], run[k], LineStyle.Default)); }
                }
            }
        }

        static Point Bezier(Point[] q, double t)
        {
            double u = 1 - t, a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
            return new Point(a * q[0].X + b * q[1].X + c * q[2].X + d * q[3].X, a * q[0].Y + b * q[1].Y + c * q[2].Y + d * q[3].Y);
        }
    }
}
