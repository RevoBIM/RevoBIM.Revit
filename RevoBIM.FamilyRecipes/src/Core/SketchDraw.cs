using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RevoBIM.FamilyRecipes.Core
{
    /// <summary>Draws sketch items. The editor, the previews and the pictures given to Claude all come through here.</summary>
    public static class SketchDraw
    {
        public struct View
        {
            /// <summary>Pixels per millimetre, and where the insertion point sits.</summary>
            public double Zoom; public Point Origin;
            public Point Map(Point p) { return new Point(Origin.X + p.X * Zoom, Origin.Y - p.Y * Zoom); }
            public Point Back(Point s) { return new Point((s.X - Origin.X) / Zoom, (Origin.Y - s.Y) / Zoom); }
        }

        static FormattedText Format(SketchItem i, TextStyle t, double zoom, Brush ink)
        {
            var face = new Typeface(new FontFamily(t.Font), t.Italic ? FontStyles.Italic : FontStyles.Normal, t.Bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
            GlyphTypeface glyph; var caps = face.TryGetGlyphTypeface(out glyph) && glyph.CapsHeight > 0.3 ? glyph.CapsHeight : 0.716;
            // Revit's text size is the height of the capitals, not the full size of the font.
            var text = i.Shown.Length == 0 ? " " : i.Shown;
            var f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, Math.Max(0.5, Math.Min(30000, t.SizeMm * zoom / caps)), ink, 1.0);
            if (t.Underline) f.SetTextDecorations(TextDecorations.Underline);
            if (i.WrapWidth > 0) f.MaxTextWidth = Math.Max(1, i.WrapWidth * zoom / t.WidthFactor);
            f.TextAlignment = i.H == HAlign.Left ? TextAlignment.Left : i.H == HAlign.Center ? TextAlignment.Center : TextAlignment.Right;
            return f;
        }

        /// <summary>The text box before turning, in pixels from the insertion point.</summary>
        static Rect Box(SketchItem i, TextStyle t, FormattedText f, double zoom)
        {
            var w = (i.WrapWidth > 0 ? f.MaxTextWidth : f.WidthIncludingTrailingWhitespace) * t.WidthFactor; var h = f.Height;
            return new Rect(i.H == HAlign.Left ? 0 : i.H == HAlign.Center ? -w / 2 : -w, i.V == VAlign.Top ? 0 : i.V == VAlign.Middle ? -h / 2 : -h, w, h);
        }

        public static double BelowBaseline(SketchItem i, TextStyle t) { var f = Format(i, t, 20, Brushes.Black); return (f.Height - f.Baseline) / 20; }

        /// <summary>The four corners of a text item, in millimetres.</summary>
        public static List<Point> TextCorners(SketchItem i, SymbolSketch s)
        {
            const double z = 20; var t = s.TypeOf(i); var f = s.Factor; var b = Box(i, t, Format(i, t, z, Brushes.Black), z);
            var a = i.Rotation * Math.PI / 180; var p = i.Points[0];
            return new[] { b.TopLeft, b.TopRight, b.BottomRight, b.BottomLeft }.Select(q => { double x = q.X / z * f, y = -q.Y / z * f; return new Point(p.X + x * Math.Cos(a) - y * Math.Sin(a), p.Y + x * Math.Sin(a) + y * Math.Cos(a)); }).ToList();
        }

        public static List<Point> Outline(SketchItem i, SymbolSketch s)
        {
            if (!i.IsText) return Geo.Outline(i);
            var c = TextCorners(i, s); c.Add(c[0]); return c;
        }

        public static Rect Bounds(SymbolSketch s) { return Geo.Bounds(s.Items.Where(i => i.Kind != ItemKind.Plane).SelectMany(i => Outline(i, s)).Concat(s.Items.Where(i => i.Kind == ItemKind.Plane).Select(i => i.Upright ? new Point(Flex.At(i), 0) : new Point(0, Flex.At(i))))); }

        public static Pen PenFor(LineStyle style, double zoom, Brush ink, double extra)
        {
            var width = Math.Max(1, style.WidthMm * zoom) + extra;
            var pen = new Pen(ink, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            double u = zoom / width;
            if (style.Invisible) pen.DashStyle = new DashStyle(new[] { 0.6 * u, 1.2 * u }, 0);
            else if (style.Dashes.Length > 0) pen.DashStyle = new DashStyle(style.Dashes.Select(d => Math.Max(d, 0.2) * u), 0);
            if (pen.DashStyle.Dashes.Count > 0) pen.DashCap = PenLineCap.Flat;
            return pen;
        }

        /// <param name="ink">Used for black; other text colours are kept.</param>
        /// <param name="mark">When set, everything is drawn in this colour (selection, underlay).</param>
        public static void Item(DrawingContext dc, SketchItem i, SymbolSketch s, View v, Brush ink, Brush paper, Brush mark, bool editing)
        {
            var style = s.StyleOf(i);
            if (i.IsText) { Text(dc, i, s, v, ink, paper, mark, editing); return; }
            if (style.Invisible && !editing && i.Kind != ItemKind.Filled) return;
            if (i.Kind == ItemKind.Plane) return; // the canvas draws these; they never print
            var brush = mark ?? Colour(style.Colour, ink); var pen = PenFor(style, v.Zoom * s.Factor, style.Invisible ? Faded(brush) : brush, mark == null ? 0 : 0.8);
            switch (i.Kind)
            {
                case ItemKind.Line: dc.DrawLine(pen, v.Map(i.Points[0]), v.Map(i.Points[1])); break;
                case ItemKind.Circle: dc.DrawEllipse(null, pen, v.Map(i.Points[0]), i.Radius * v.Zoom, i.Radius * v.Zoom); break;
                case ItemKind.Arc: dc.DrawGeometry(null, pen, Path(Geo.ArcPoints(i.Points, 64), v, false)); break;
                case ItemKind.Filled:
                    dc.DrawGeometry(i.Masking ? paper : mark ?? Colour(i.Fill, ink), style.Invisible && !editing ? null : pen, Path(i.Points, v, true));
                    break;
            }
        }

        /// <summary>Black is shown in the canvas ink, so it reads on a dark background as it does in Revit.</summary>
        static Brush Colour(string hex, Brush ink) { if (string.IsNullOrEmpty(hex) || hex == "#000000") return ink; var b = new SolidColorBrush(LineStyle.Rgb(hex)); b.Freeze(); return b; }

        static Brush Faded(Brush b) { var c = b.CloneCurrentValue(); c.Opacity = 0.5; c.Freeze(); return c; }

        static Geometry Path(IList<Point> pts, View v, bool closed)
        {
            var g = new StreamGeometry();
            using (var c = g.Open()) { c.BeginFigure(v.Map(pts[0]), closed, closed); c.PolyLineTo(pts.Skip(1).Select(v.Map).ToList(), true, true); }
            g.Freeze();
            return g;
        }

        static void Text(DrawingContext dc, SketchItem i, SymbolSketch s, View v, Brush ink, Brush paper, Brush mark, bool editing)
        {
            var t = s.TypeOf(i); var colour = Colour(t.Colour, ink); var zoom = v.Zoom * s.Factor;
            var f = Format(i, t, zoom, mark ?? colour); var box = Box(i, t, f, zoom); var at = v.Map(i.Points[0]);
            dc.PushTransform(new TranslateTransform(at.X, at.Y));
            dc.PushTransform(new RotateTransform(-i.Rotation));
            if (t.Opaque) dc.DrawRectangle(paper, null, box);
            if (t.ShowBorder) { var o = t.BorderOffsetMm * zoom; dc.DrawRectangle(null, new Pen(mark ?? colour, 1), Rect.Inflate(box, o, o)); }
            // A label is boxed with dashes while editing, so it is never mistaken for fixed text.
            if (editing && i.Kind == ItemKind.Label) dc.DrawRectangle(null, new Pen(mark ?? ink, 1) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) }, box);
            dc.PushTransform(new ScaleTransform(t.WidthFactor, 1));
            var x = i.WrapWidth > 0 ? box.X / t.WidthFactor : i.H == HAlign.Left ? 0 : 0;
            dc.DrawText(f, new Point(x, box.Y));
            dc.Pop(); dc.Pop(); dc.Pop();
        }

        /// <summary>Black on white, the longer side the given size.</summary>
        public static BitmapSource Picture(SymbolSketch s, int pixels)
        {
            var b = Bounds(s); if (b.IsEmpty) b = new Rect(-5, -5, 10, 10);
            b.Inflate(Math.Max(0.5, b.Width * 0.06), Math.Max(0.5, b.Height * 0.06));
            var zoom = pixels / Math.Max(b.Width, b.Height);
            int w = Math.Max(1, (int)Math.Ceiling(b.Width * zoom)), h = Math.Max(1, (int)Math.Ceiling(b.Height * zoom));
            var v = new View { Zoom = zoom, Origin = new Point(-b.Left * zoom, b.Bottom * zoom) };
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
                foreach (var i in Ordered(s.Items)) Item(dc, i, s, v, Brushes.Black, Brushes.White, null, false);
            }
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); bmp.Render(dv); bmp.Freeze();
            return bmp;
        }

        /// <summary>Regions go behind linework, as Revit draws them when they are placed first.</summary>
        public static IEnumerable<SketchItem> Ordered(IEnumerable<SketchItem> items) { return items.OrderBy(i => i.Kind == ItemKind.Filled ? 0 : 1); }

        public static void Save(SymbolSketch s, string path)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            JobStore.WriteSafely(path, s.ToJson());
            Previews.SavePng(Picture(s, 1400), path + ".png");
        }
    }
}
