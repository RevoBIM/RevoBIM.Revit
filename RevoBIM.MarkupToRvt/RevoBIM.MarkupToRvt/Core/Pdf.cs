using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt.Core
{
    /// <summary>
    /// Reads a PDF page: every line with its colour, every text, every circle. Comments written on the drawing are read as well and kept apart
    /// from it, as their colours can be the same as a duct's. Uses pdfium.dll, which is not safe on two threads at once.
    /// </summary>
    internal static class Pdf
    {
        private const string Dll = "pdfium.dll";
        private const double Mm = 25.4 / 72;
        [StructLayout(LayoutKind.Sequential)] private struct Six { public float A, B, C, D, E, F; }
        [StructLayout(LayoutKind.Sequential)] private struct Four { public float Left, Top, Right, Bottom; }
        [DllImport(Dll)] private static extern void FPDF_InitLibrary();
        [DllImport(Dll)] private static extern IntPtr FPDF_LoadMemDocument(IntPtr data, int size, IntPtr password);
        [DllImport(Dll)] private static extern uint FPDF_GetLastError();
        [DllImport(Dll)] private static extern void FPDF_CloseDocument(IntPtr doc);
        [DllImport(Dll)] private static extern int FPDF_GetPageCount(IntPtr doc);
        [DllImport(Dll)] private static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
        [DllImport(Dll)] private static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Dll)] private static extern float FPDF_GetPageWidthF(IntPtr page);
        [DllImport(Dll)] private static extern float FPDF_GetPageHeightF(IntPtr page);
        [DllImport(Dll)] private static extern int FPDFPage_GetRotation(IntPtr page);
        [DllImport(Dll)] private static extern int FPDF_GetPageBoundingBox(IntPtr page, out Four box);
        [DllImport(Dll)] private static extern int FPDFPage_GetAnnotCount(IntPtr page);
        [DllImport(Dll)] private static extern int FPDFPage_Flatten(IntPtr page, int flag);
        [DllImport(Dll)] private static extern IntPtr FPDFPage_GetAnnot(IntPtr page, int index);
        [DllImport(Dll)] private static extern void FPDFPage_CloseAnnot(IntPtr annot);
        [DllImport(Dll)] private static extern int FPDFPage_GetAnnotIndex(IntPtr page, IntPtr annot);
        [DllImport(Dll)] private static extern int FPDFAnnot_GetSubtype(IntPtr annot);
        [DllImport(Dll)] private static extern int FPDFAnnot_GetFlags(IntPtr annot);
        [DllImport(Dll)] private static extern int FPDFAnnot_GetRect(IntPtr annot, out Four rect);
        [DllImport(Dll)] private static extern IntPtr FPDFAnnot_GetLinkedAnnot(IntPtr annot, [MarshalAs(UnmanagedType.LPStr)] string key);
        [DllImport(Dll)] private static extern uint FPDFAnnot_GetStringValue(IntPtr annot, [MarshalAs(UnmanagedType.LPStr)] string key, byte[] buffer, uint length);
        [DllImport(Dll)] private static extern int FPDFPageObj_GetStrokeWidth(IntPtr obj, out float width);
        [DllImport(Dll)] private static extern int FPDFPage_CountObjects(IntPtr page);
        [DllImport(Dll)] private static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
        [DllImport(Dll)] private static extern int FPDFPageObj_GetType(IntPtr obj);
        [DllImport(Dll)] private static extern int FPDFPageObj_GetMatrix(IntPtr obj, out Six m);
        [DllImport(Dll)] private static extern int FPDFPageObj_GetBounds(IntPtr obj, out float left, out float bottom, out float right, out float top);
        [DllImport(Dll)] private static extern int FPDFPageObj_GetStrokeColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
        [DllImport(Dll)] private static extern int FPDFPageObj_GetFillColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
        [DllImport(Dll)] private static extern IntPtr FPDFPageObj_GetClipPath(IntPtr obj);
        [DllImport(Dll)] private static extern int FPDFClipPath_CountPaths(IntPtr clip);
        [DllImport(Dll)] private static extern int FPDFClipPath_CountPathSegments(IntPtr clip, int path);
        [DllImport(Dll)] private static extern IntPtr FPDFClipPath_GetPathSegment(IntPtr clip, int path, int segment);
        [DllImport(Dll)] private static extern int FPDFFormObj_CountObjects(IntPtr form);
        [DllImport(Dll)] private static extern IntPtr FPDFFormObj_GetObject(IntPtr form, uint index);
        [DllImport(Dll)] private static extern int FPDFPath_CountSegments(IntPtr path);
        [DllImport(Dll)] private static extern IntPtr FPDFPath_GetPathSegment(IntPtr path, int index);
        [DllImport(Dll)] private static extern int FPDFPath_GetDrawMode(IntPtr path, out int fill, out int stroke);
        [DllImport(Dll)] private static extern int FPDFPathSegment_GetPoint(IntPtr segment, out float x, out float y);
        [DllImport(Dll)] private static extern int FPDFPathSegment_GetType(IntPtr segment);
        [DllImport(Dll)] private static extern int FPDFPathSegment_GetClose(IntPtr segment);
        [DllImport(Dll)] private static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(Dll)] private static extern void FPDFText_ClosePage(IntPtr text);
        [DllImport(Dll)] private static extern uint FPDFTextObj_GetText(IntPtr obj, IntPtr text, byte[] buffer, uint length);
        [DllImport(Dll)] private static extern int FPDFTextObj_GetFontSize(IntPtr obj, out float size);
        [DllImport(Dll)] private static extern IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr first, int stride);
        [DllImport(Dll)] private static extern int FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint colour);
        [DllImport(Dll)] private static extern void FPDFBitmap_Destroy(IntPtr bitmap);
        [DllImport(Dll)] private static extern void FPDF_RenderPageBitmap(IntPtr bitmap, IntPtr page, int x, int y, int width, int height, int turn, int flags);

        private static readonly object One = new object();
        private static bool started;

        private static T Page<T>(string path, int index, Func<IntPtr, IntPtr, T> use)
        {
            byte[] bytes = File.ReadAllBytes(path);
            lock (One)
            {
                if (!started) { FPDF_InitLibrary(); started = true; }
                GCHandle held = GCHandle.Alloc(bytes, GCHandleType.Pinned); // pdfium reads from it for as long as the document is open
                try
                {
                    IntPtr doc = FPDF_LoadMemDocument(held.AddrOfPinnedObject(), bytes.Length, IntPtr.Zero);
                    if (doc == IntPtr.Zero) throw new InvalidDataException(FPDF_GetLastError() == 4 ? "This PDF has a password. Save a copy without one and link that." : "This PDF could not be read. It may be damaged.");
                    try
                    {
                        IntPtr page = FPDF_LoadPage(doc, index);
                        if (page == IntPtr.Zero) throw new InvalidDataException("Page " + (index + 1) + " could not be read.");
                        try { return use(doc, page); } finally { FPDF_ClosePage(page); }
                    }
                    finally { FPDF_CloseDocument(doc); }
                }
                finally { held.Free(); }
            }
        }

        internal static MrLines Read(string path, int index, out Sheet sheet)
        {
            var maker = new SheetMaker();
            Page(path, index, (doc, page) =>
            {
                maker.Sheet.Pages = FPDF_GetPageCount(doc);
                maker.Sheet.Width = FPDF_GetPageWidthF(page) * Mm;
                maker.Sheet.Height = FPDF_GetPageHeightF(page) * Mm;
                int own = FPDFPage_CountObjects(page), pictures = 0;
                Matrix place = Place(page);
                List<Marked> marks = Marks(page, place);
                IntPtr all = page;
                // Made part of the page, in memory only, the comments come after what was there and are put in place by pdfium itself.
                if (FPDFPage_GetAnnotCount(page) > 0 && FPDFPage_Flatten(page, 0) == 1) all = FPDF_LoadPage(doc, index);
                if (all == IntPtr.Zero) all = page;
                IntPtr text = FPDFText_LoadPage(all);
                try
                {
                    int count = FPDFPage_CountObjects(all);
                    for (int n = 0; n < count && n < own; n++) Add(maker, FPDFPage_GetObject(all, n), place, text, false, null, 0, ref pictures);
                    for (int n = own, next = 0; n < count; n++)
                    {
                        // pdfium puts them all in one form, each a form in that.
                        IntPtr obj = FPDFPage_GetObject(all, n);
                        int parts = FPDFPageObj_GetType(obj) == 5 ? FPDFFormObj_CountObjects(obj) : 0;
                        Six six;
                        Matrix inside = parts > 0 && FPDFPageObj_GetMatrix(obj, out six) != 0 ? Matrix.Multiply(new Matrix(six.A, six.B, six.C, six.D, six.E, six.F), place) : place;
                        if (parts == 0) Look(maker, obj, place, text, marks, ref next, ref pictures);
                        for (uint k = 0; k < parts; k++) Look(maker, FPDFFormObj_GetObject(obj, k), inside, text, marks, ref next, ref pictures);
                    }
                    maker.Sheet.Marks = marks.Where(one => one.Reply == null).Select(one => one.Mark).ToList();
                }
                finally
                {
                    if (text != IntPtr.Zero) FPDFText_ClosePage(text);
                    if (all != page) FPDF_ClosePage(all);
                }
                maker.Sheet.Scan = maker.Count < 300 && pictures > 0;
                return 0;
            });
            if (maker.Count == 0 && !maker.Sheet.Scan) throw new InvalidDataException("There is nothing drawn on page " + (index + 1) + ".");
            if (maker.Sheet.Scan) maker.Sheet.Notes.Add("This page is a picture, not linework: line it up by eye. There is nothing on it to snap to.");
            sheet = maker.Sheet;
            return maker.Lines();
        }

        /// <summary>A comment while it is being read.</summary>
        private sealed class Marked { internal SheetMark Mark; internal double[] Rect; internal int Index; internal int? Reply; }

        private static string Said(IntPtr annot, string key)
        {
            uint need = FPDFAnnot_GetStringValue(annot, key, null, 0);
            if (need <= 2 || need > 200000) return "";
            var buffer = new byte[need];
            FPDFAnnot_GetStringValue(annot, key, buffer, need);
            return Encoding.Unicode.GetString(buffer).TrimEnd('\0').Trim();
        }

        /// <summary>The comments as objects: what kind, their words, where. A reply is added to the words of what it answers.</summary>
        private static List<Marked> Marks(IntPtr page, Matrix place)
        {
            var found = new List<Marked>();
            int count = FPDFPage_GetAnnotCount(page);
            for (int n = 0; n < count; n++)
            {
                IntPtr annot = FPDFPage_GetAnnot(page, n);
                if (annot == IntPtr.Zero) continue;
                try
                {
                    int type = FPDFAnnot_GetSubtype(annot);
                    Four r;
                    if (type == 2 || type == 16 || type >= 17 || type <= 0 || (FPDFAnnot_GetFlags(annot) & 2) != 0 || FPDFAnnot_GetRect(annot, out r) == 0) continue; // links, pop-ups, form fields and hidden ones
                    Point a = place.Transform(new Point(r.Left, r.Bottom)), b = place.Transform(new Point(r.Right, r.Top));
                    double[] rect = { Tidy(Math.Min(a.X, b.X)), Tidy(Math.Min(a.Y, b.Y)), Tidy(Math.Max(a.X, b.X)), Tidy(Math.Max(a.Y, b.Y)) };
                    string intent = Said(annot, "IT"), subject = Said(annot, "Subj");
                    var one = new Marked { Index = n, Rect = rect, Mark = new SheetMark { Text = Said(annot, "Contents"), Box = rect, Kind = Kind(type, intent + " " + subject) } };
                    if (type == 1 || type == 3)
                    {
                        IntPtr to = FPDFAnnot_GetLinkedAnnot(annot, "IRT");
                        if (to != IntPtr.Zero) { if (Said(annot, "RT") != "Group") one.Reply = FPDFPage_GetAnnotIndex(page, to); FPDFPage_CloseAnnot(to); }
                    }
                    found.Add(one);
                }
                finally { FPDFPage_CloseAnnot(annot); }
            }
            foreach (Marked one in found.Where(one => one.Reply != null && one.Mark.Text.Length > 0))
            {
                Marked to = found.FirstOrDefault(other => other.Index == one.Reply && other != one);
                if (to == null) one.Reply = null; else to.Mark.Text = (to.Mark.Text + "\nReply: " + one.Mark.Text).Trim();
            }
            return found;
        }

        private static string Kind(int type, string more)
        {
            bool Has(string word) { return more.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0; }
            switch (type)
            {
                case 1: return "Sticky note";
                case 3: return Has("Callout") ? "Callout" : "Text";
                case 4: return Has("Arrow") ? "Arrow" : "Line";
                case 5: return "Box";
                case 6: return "Ring";
                case 7: return Has("Cloud") ? "Cloud" : "Outline";
                case 8: return "Line";
                case 9: return "Highlight";
                case 10: case 11: return "Underline";
                case 12: return "Strike-out";
                case 13: return "Stamp";
                case 15: return "Pencil";
                default: return "Mark";
            }
        }

        private static double width, alpha; // of the path read last

        /// <summary>Reads what one comment looks like, and gives it to the comment it is: they come in the order they are in the file, but one without a look is left out.</summary>
        private static void Look(SheetMaker maker, IntPtr obj, Matrix place, IntPtr text, List<Marked> marks, ref int next, ref int pictures)
        {
            var xy = new List<float>();
            int texts = maker.Sheet.Texts.Count;
            width = 0; alpha = 255;
            maker.Heard = (x1, y1, x2, y2) => { xy.Add((float)x1); xy.Add((float)y1); xy.Add((float)x2); xy.Add((float)y2); };
            try { Add(maker, obj, place, text, true, null, 0, ref pictures); } finally { maker.Heard = null; }
            List<SheetText> words = maker.Sheet.Texts.Skip(texts).ToList();
            if (xy.Count == 0 && words.Count == 0) return;
            var xs = xy.Where((v, n) => n % 2 == 0).Select(v => (double)v).Concat(words.Select(one => one.MiddleX)).ToList();
            var ys = xy.Where((v, n) => n % 2 == 1).Select(v => (double)v).Concat(words.Select(one => one.MiddleY)).ToList();
            double[] box = { xs.Min(), ys.Min(), xs.Max(), ys.Max() };
            int best = -1;
            double least = double.MaxValue;
            for (int n = next, tried = 0; n < marks.Count && tried < 6; n++, tried++)
            {
                double off = Enumerable.Range(0, 4).Sum(k => Math.Abs(marks[n].Rect[k] - box[k]));
                if (off < least) { least = off; best = n; }
            }
            if (best < 0 || least > 60 + (box[2] - box[0] + box[3] - box[1]) / 2) return;
            next = best + 1;
            SheetMark mark = marks[best].Mark;
            mark.Xy = xy.ToArray();
            mark.Wide = mark.Kind == "Pencil" && alpha < 200 && width * Mm > 2;
            if (words.Count > 0)
            {
                mark.Colour = words[0].Colour;
                if (mark.Kind != "Callout") return;
                // The arrow's end is what lies furthest from the words. The words' own frame is close round them.
                double high = words.Max(one => one.Height);
                double left = words.Min(one => Math.Min(one.X, one.MiddleX - Math.Abs(one.MiddleX - one.X))), right = words.Max(one => one.MiddleX + Math.Abs(one.MiddleX - one.X)), low = words.Min(one => one.Y), top = words.Max(one => one.Y + high);
                double far = 0;
                for (int n = 0; n + 1 < mark.Xy.Length; n += 2)
                {
                    double dx = Math.Max(0, Math.Max(left - mark.Xy[n], mark.Xy[n] - right)), dy = Math.Max(0, Math.Max(low - mark.Xy[n + 1], mark.Xy[n + 1] - top)), off = Math.Sqrt(dx * dx + dy * dy);
                    if (off > far) { far = off; mark.Tip = new[] { Tidy(mark.Xy[n]), Tidy(mark.Xy[n + 1]) }; }
                }
                mark.Box = new[] { Tidy(left - high / 2), Tidy(low - high / 2), Tidy(right + high / 2), Tidy(top + high / 2) };
            }
        }

        /// <summary>The page's own units to millimetres from the bottom left corner as it is looked at: a page can be stored turned.</summary>
        private static Matrix Place(IntPtr page)
        {
            Four box;
            if (FPDF_GetPageBoundingBox(page, out box) == 0) box = new Four { Right = FPDF_GetPageWidthF(page), Top = FPDF_GetPageHeightF(page) };
            double w = box.Right - box.Left, h = box.Top - box.Bottom;
            var m = new Matrix(1, 0, 0, 1, -box.Left, -box.Bottom);
            switch (FPDFPage_GetRotation(page))
            {
                case 1: m.Append(new Matrix(0, -1, 1, 0, 0, w)); break;
                case 2: m.Append(new Matrix(-1, 0, 0, -1, w, h)); break;
                case 3: m.Append(new Matrix(0, 1, -1, 0, h, 0)); break;
            }
            m.Scale(Mm, Mm);
            return m;
        }

        private static void Add(SheetMaker maker, IntPtr obj, Matrix parent, IntPtr text, bool comment, double[] clip, int depth, ref int pictures)
        {
            if (obj == IntPtr.Zero || depth > 12) return;
            Six six;
            Matrix m = FPDFPageObj_GetMatrix(obj, out six) != 0 ? Matrix.Multiply(new Matrix(six.A, six.B, six.C, six.D, six.E, six.F), parent) : parent;
            clip = Narrower(clip, obj, parent);
            switch (FPDFPageObj_GetType(obj))
            {
                case 1: Words(maker, obj, m, parent, text, comment, clip); break;
                case 2: Path(maker, obj, m, comment, clip); break;
                case 3: pictures++; break;
                case 5:
                    int count = FPDFFormObj_CountObjects(obj);
                    for (uint n = 0; n < count; n++) Add(maker, FPDFFormObj_GetObject(obj, n), m, text, comment, clip, depth + 1, ref pictures);
                    break;
            }
        }

        /// <summary>CAD programs plot past the edge of a viewport and let the page cut it off. The cut is taken as a box.</summary>
        private static double[] Narrower(double[] box, IntPtr obj, Matrix parent)
        {
            IntPtr clip = FPDFPageObj_GetClipPath(obj);
            int paths = clip == IntPtr.Zero ? 0 : FPDFClipPath_CountPaths(clip);
            for (int n = 0; n < paths; n++)
            {
                double left = double.MaxValue, right = double.MinValue, low = double.MaxValue, high = double.MinValue;
                int segments = FPDFClipPath_CountPathSegments(clip, n);
                for (int k = 0; k < segments; k++)
                {
                    float x, y;
                    if (FPDFPathSegment_GetPoint(FPDFClipPath_GetPathSegment(clip, n, k), out x, out y) == 0) continue;
                    Point p = parent.Transform(new Point(x, y));
                    left = Math.Min(left, p.X); right = Math.Max(right, p.X); low = Math.Min(low, p.Y); high = Math.Max(high, p.Y);
                }
                if (left > right) continue;
                box = box == null ? new[] { left, low, right, high } : new[] { Math.Max(box[0], left), Math.Max(box[1], low), Math.Min(box[2], right), Math.Min(box[3], high) };
            }
            return box;
        }

        private static bool Seen(uint r, uint g, uint b, uint a) { return a > 20 && !(r > 245 && g > 245 && b > 245); } // white covers things up; it is not linework
        private static int Colour(uint r, uint g, uint b) { return (int)(r << 16 | g << 8 | b); }

        private static void Words(SheetMaker maker, IntPtr obj, Matrix m, Matrix parent, IntPtr text, bool comment, double[] clip)
        {
            float size;
            if (text == IntPtr.Zero || FPDFTextObj_GetFontSize(obj, out size) == 0) return;
            uint need = FPDFTextObj_GetText(obj, text, null, 0);
            if (need < 4 || need > 8000) return;
            var buffer = new byte[need];
            FPDFTextObj_GetText(obj, text, buffer, need);
            string words = Encoding.Unicode.GetString(buffer).TrimEnd('\0').Trim();
            if (words.Length == 0) return;
            float left, bottom, right, top;
            FPDFPageObj_GetBounds(obj, out left, out bottom, out right, out top);
            Point middle = parent.Transform(new Point((left + right) / 2, (bottom + top) / 2)), at = m.Transform(new Point(0, 0));
            if (clip != null && (middle.X < clip[0] || middle.Y < clip[1] || middle.X > clip[2] || middle.Y > clip[3])) return;
            uint r, g, b, a;
            int colour = FPDFPageObj_GetFillColor(obj, out r, out g, out b, out a) != 0 ? Colour(r, g, b) : -1;
            Vector along = m.Transform(new Vector(1, 0));
            // A capital is about 0.72 of the font's size.
            maker.Sheet.Texts.Add(new SheetText
            {
                Text = words, X = Tidy(at.X), Y = Tidy(at.Y), MiddleX = Tidy(middle.X), MiddleY = Tidy(middle.Y), Height = Tidy(size * m.Transform(new Vector(0, 1)).Length * 0.72),
                Angle = Math.Round(Math.Atan2(along.Y, along.X) * 180 / Math.PI, 2), Colour = colour, Comment = comment,
            });
        }

        private static double Tidy(double value) { return Math.Round(value, 4); }

        private static void Path(SheetMaker maker, IntPtr obj, Matrix m, bool comment, double[] clip)
        {
            int fill, stroke;
            if (FPDFPath_GetDrawMode(obj, out fill, out stroke) == 0) return;
            uint r = 0, g = 0, b = 0, a = 255;
            bool drawn = stroke != 0 && (FPDFPageObj_GetStrokeColor(obj, out r, out g, out b, out a) == 0 || Seen(r, g, b, a));
            if (!drawn && !(fill != 0 && FPDFPageObj_GetFillColor(obj, out r, out g, out b, out a) != 0 && Seen(r, g, b, a))) return;
            float wide;
            if (comment && drawn && FPDFPageObj_GetStrokeWidth(obj, out wide) != 0) { width = Math.Max(width, wide); alpha = Math.Min(alpha, a); }
            int colour = Colour(r, g, b);
            string layer = "Colour " + colour.ToString("X6"), from = comment ? Sheet.Comments : "";

            List<double[]> run = null;
            void Done()
            {
                if (run == null || run.Count < 2) return;
                // Some programs plot a line as a very thin filled box: its middle is the line.
                double left = run.Min(p => p[0]), right = run.Max(p => p[0]), low = run.Min(p => p[1]), high = run.Max(p => p[1]);
                if (!drawn && run.Count <= 6 && Math.Min(right - left, high - low) < 0.4 && Math.Max(right - left, high - low) > 1)
                    run = right - left > high - low ? new List<double[]> { new[] { left, (low + high) / 2 }, new[] { right, (low + high) / 2 } } : new List<double[]> { new[] { (left + right) / 2, low }, new[] { (left + right) / 2, high } };
                else maker.Round(run);
                for (int n = 1; n < run.Count; n++)
                {
                    double x1 = run[n - 1][0], y1 = run[n - 1][1], x2 = run[n][0], y2 = run[n][1];
                    if (clip == null || SheetMaker.Clip(clip, ref x1, ref y1, ref x2, ref y2)) maker.Line(layer, from, colour, x1, y1, x2, y2);
                }
            }

            var bend = new List<Point>();
            int count = FPDFPath_CountSegments(obj);
            for (int n = 0; n < count; n++)
            {
                IntPtr segment = FPDFPath_GetPathSegment(obj, n);
                float x, y;
                if (segment == IntPtr.Zero || FPDFPathSegment_GetPoint(segment, out x, out y) == 0) continue;
                Point p = m.Transform(new Point(x, y));
                int kind = FPDFPathSegment_GetType(segment);
                if (kind == 2) { Done(); run = new List<double[]> { new[] { p.X, p.Y } }; bend.Clear(); }
                else if (run == null) continue;
                else if (kind == 0) run.Add(new[] { p.X, p.Y });
                else if (kind == 1)
                {
                    bend.Add(p);
                    if (bend.Count == 3)
                    {
                        double[] was = run[run.Count - 1];
                        double length = Math.Abs(p.X - was[0]) + Math.Abs(p.Y - was[1]) + Math.Abs(bend[0].X - was[0]) + Math.Abs(bend[0].Y - was[1]);
                        int pieces = length < 0.5 ? 3 : length < 8 ? 6 : 14;
                        for (int k = 1; k <= pieces; k++)
                        {
                            double t = (double)k / pieces, u = 1 - t, c0 = u * u * u, c1 = 3 * u * u * t, c2 = 3 * u * t * t, c3 = t * t * t;
                            run.Add(new[] { c0 * was[0] + c1 * bend[0].X + c2 * bend[1].X + c3 * p.X, c0 * was[1] + c1 * bend[0].Y + c2 * bend[1].Y + c3 * p.Y });
                        }
                        bend.Clear();
                    }
                }
                if (FPDFPathSegment_GetClose(segment) != 0 && run.Count > 1) run.Add(run[0].ToArray());
            }
            Done();
        }

        /// <summary>Part of the page as a picture, comments and all.</summary>
        /// <param name="box">Left, low, right, high in millimetres on the sheet.</param>
        internal static BitmapSource Part(string path, int index, double[] box, double perMm)
        {
            return Page(path, index, (doc, page) =>
            {
                double w = FPDF_GetPageWidthF(page) * Mm, h = FPDF_GetPageHeightF(page) * Mm;
                return Draw(page, (int)((box[2] - box[0]) * perMm), (int)((box[3] - box[1]) * perMm), -(int)(box[0] * perMm), -(int)((h - box[3]) * perMm), (int)(w * perMm), (int)(h * perMm));
            });
        }

        private static BitmapSource Draw(IntPtr page, int wide, int high, int x, int y, int all, int tall)
        {
            wide = Math.Max(1, wide); high = Math.Max(1, high);
            int stride = wide * 4;
            IntPtr bits = Marshal.AllocHGlobal(stride * high);
            try
            {
                IntPtr bitmap = FPDFBitmap_CreateEx(wide, high, 3, bits, stride);
                FPDFBitmap_FillRect(bitmap, 0, 0, wide, high, 0xFFFFFFFF);
                FPDF_RenderPageBitmap(bitmap, page, x, y, all, tall, 0, 1);
                FPDFBitmap_Destroy(bitmap);
                BitmapSource picture = BitmapSource.Create(wide, high, 96, 96, PixelFormats.Bgr32, null, bits, stride * high, stride);
                picture.Freeze();
                return picture;
            }
            finally { Marshal.FreeHGlobal(bits); }
        }

        /// <summary>The page as a picture, comments and all: for one that is only a scan.</summary>
        internal static BitmapSource Picture(string path, int index, int longest)
        {
            return Page(path, index, (doc, page) =>
            {
                double w = FPDF_GetPageWidthF(page), h = FPDF_GetPageHeightF(page), k = longest / Math.Max(w, h);
                return Draw(page, (int)(w * k), (int)(h * k), 0, 0, (int)(w * k), (int)(h * k));
            });
        }
    }
}
