using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.MarkupToRvt.Core;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt
{
    /// <summary>
    /// The plan as Revit sent it: its linework, with the grids, room names and crop over it, and the drawings linked to it. Wheel to zoom, middle
    /// button to move, middle button twice to fit.
    /// </summary>
    internal sealed class PlanCanvas : FrameworkElement
    {
        private readonly Raster raster = new Raster();
        internal readonly Sight Sight = new Sight();
        private WriteableBitmap picture;
        private bool stale = true, fit = true;
        private Point? held;

        private MrPlan plan;
        private MrLines lines, gridLines;
        private List<LayerGroup> groups = new List<LayerGroup>();
        /// <summary>Layers switched off, by LayerGroup.Key (KeyOf for a drawing's): kept from plan to plan.</summary>
        internal readonly HashSet<string> Off = new HashSet<string>();
        internal bool Grids = true, Rooms = true;
        /// <summary>Under the mouse, in the model's millimetres.</summary>
        internal event Action<double, double> Pointed;
        internal double DrawMs;

        /// <summary>The drawings to show over the plan, each where its Fit puts it.</summary>
        internal List<Linked> Sheets = new List<Linked>();
        /// <summary>0 is only Revit, 1 only the drawings, half way both in full.</summary>
        internal double Fade = 0.5;
        internal bool OneColour;

        /// <summary>A comment's number on the plan.</summary>
        internal sealed class Mark { internal double[] At; internal string Text, Colour; internal bool Chosen; }
        internal List<Mark> Marks = new List<Mark>();
        /// <summary>Elements to show: what the chosen comment is about.</summary>
        internal List<MrElement> Lit = new List<MrElement>();
        /// <summary>The left button, when no click is being asked for: where in the model, and how near counts.</summary>
        internal event Action<double, double, double> Clicked;

        // What is being asked for with a click.
        private TaskCompletionSource<double[]> asking;
        private Linked askingOn;
        private bool snapping;
        private string prompt = "";
        private double[] corner, pointer;
        private Snap.Kind caught;

        internal IReadOnlyList<LayerGroup> Groups { get { return groups; } }

        internal PlanCanvas()
        {
            ClipToBounds = true;
            Focusable = true;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
            SizeChanged += (s, e) => Stale();
        }

        /// <param name="keep">The same plan sent again: what is looked at stays.</param>
        internal void Show(MrPlan plan, MrLines lines, bool keep)
        {
            this.plan = plan;
            this.lines = lines;
            groups = lines == null ? new List<LayerGroup>() : LayerGroup.Of(lines);
            gridLines = null;
            if (plan != null)
            {
                Sight.Turn(plan);
                if (plan.Grids.Count > 0)
                {
                    double ox = Math.Round(plan.Grids[0].Points[0][0]), oy = Math.Round(plan.Grids[0].Points[0][1]);
                    var xy = new List<float>();
                    foreach (MrGrid grid in plan.Grids) for (int n = 1; n < grid.Points.Length; n++) foreach (double[] p in new[] { grid.Points[n - 1], grid.Points[n] }) { xy.Add((float)(p[0] - ox)); xy.Add((float)(p[1] - oy)); }
                    gridLines = new MrLines { OriginX = ox, OriginY = oy, Layers = { new MrLayer { Name = "Grids", Xy = xy.ToArray() } } };
                }
            }
            if (!keep) fit = true;
            Stale();
        }

        internal void Fit() { fit = true; Stale(); }
        internal void Stale() { stale = true; InvalidateVisual(); }

        internal static int Hex(Brush brush) { Color c = (brush as SolidColorBrush)?.Color ?? Colors.Gray; return c.R << 16 | c.G << 8 | c.B; }
        private Brush Look(string key) { return TryFindResource(key) as Brush ?? Brushes.Gray; }
        internal static string KeyOf(Linked sheet, LayerGroup group) { return sheet.Id + "\n" + group.Key; }

        private IEnumerable<double[]> Extent()
        {
            if (plan?.Crop != null && plan.Crop.Length > 2) return plan.Crop;
            var points = new List<double[]>();
            foreach (MrLayer layer in lines?.Layers ?? new List<MrLayer>())
                for (int n = 0; n + 1 < layer.Xy.Length; n += 2) points.Add(new[] { lines.OriginX + layer.Xy[n], lines.OriginY + layer.Xy[n + 1] });
            return points.Count > 0 ? points : plan?.Grids.SelectMany(one => one.Points) ?? points;
        }

        /// <summary>What the plan covers, square to the model: left, low, right, high.</summary>
        internal double[] Box()
        {
            List<double[]> points = Extent().ToList();
            return points.Count == 0 ? new double[] { 0, 0, 1, 1 } : new[] { points.Min(p => p[0]), points.Min(p => p[1]), points.Max(p => p[0]), points.Max(p => p[1]) };
        }

        /// <summary>Shows a place, and at least this much of the plan round it (mm).</summary>
        internal void Go(double x, double y, double wide, double high)
        {
            if (Sight.Width < 2) return;
            fit = false;
            Sight.X = x; Sight.Y = y;
            Sight.Scale = Math.Min(Sight.Width / wide, Sight.Height / high);
            Stale();
        }

        /// <summary>The middle of what is on the screen.</summary>
        internal double[] Middle() { return new[] { Sight.X, Sight.Y }; }

        // ============================================================ asking for a click

        /// <summary>Has a point clicked and gives it in the model's millimetres, snapped to a line's end or a crossing; null when it is called off (Esc or the right button).</summary>
        /// <param name="on">The drawing it is on, or null for the Revit plan. The other steps back meanwhile.</param>
        /// <param name="from">A corner already given: a box is drawn from it.</param>
        internal Task<double[]> Ask(Linked on, string text, bool snap = true, double[] from = null)
        {
            Cancel();
            asking = new TaskCompletionSource<double[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            askingOn = on; prompt = text; snapping = snap; corner = from; pointer = null; caught = Snap.Kind.None;
            Cursor = Cursors.Cross;
            Focus();
            Stale();
            return asking.Task;
        }

        internal bool Asking { get { return asking != null; } }
        internal void Cancel() { Answer(null); }

        /// <summary>The click itself, or null to call it off.</summary>
        internal void Answer(double[] at)
        {
            TaskCompletionSource<double[]> one = asking;
            if (one == null) return;
            asking = null; askingOn = null; corner = null; pointer = null; prompt = "";
            Cursor = null;
            Stale();
            one.SetResult(at);
        }

        /// <summary>Where a click at this point of the plan would land.</summary>
        internal double[] Near(double x, double y, out Snap.Kind kind)
        {
            kind = Snap.Kind.None;
            double[] at = { x, y };
            if (!snapping) return at;
            double reach = 14 * VisualTreeHelper.GetDpi(this).DpiScaleX / Sight.Scale;
            if (askingOn != null)
            {
                Linked sheet = askingOn;
                double[] own = sheet.Fit.Back(x, y), found = Snap.Find(sheet.Lines, sheet.Groups.Where(one => !Off.Contains(KeyOf(sheet, one))).SelectMany(one => one.Layers), own[0], own[1], reach / sheet.Fit.Scale, out kind);
                return found == null ? at : sheet.Fit.To(found[0], found[1]);
            }
            double[] line = lines == null ? null : Snap.Find(lines, groups.Where(one => !Off.Contains(one.Key)).SelectMany(one => one.Layers), x, y, reach, out kind);
            if (Grids && gridLines != null)
            {
                // The nearest wins: a wall's corner is often a hand's width from where two grids cross. A grid's end means nothing, so it does not count.
                double[] cross = Snap.Find(gridLines, gridLines.Layers, x, y, reach, out Snap.Kind grid);
                double Away(double[] p) { return (p[0] - x) * (p[0] - x) + (p[1] - y) * (p[1] - y); }
                if (cross != null && (line == null || grid == Snap.Kind.Cross && (kind == Snap.Kind.On || Away(cross) < Away(line)))) { kind = grid; return cross; }
            }
            return line ?? at;
        }

        // ============================================================ drawing

        /// <summary>How strongly Revit (null) or a drawing is drawn: what is not being clicked on steps back.</summary>
        private double Strength(Linked sheet)
        {
            if (asking != null) return sheet == askingOn ? 1 : 0.22;
            return Math.Min(1, 2 * (sheet == null ? 1 - Fade : Fade));
        }

        protected override void OnRender(DrawingContext g)
        {
            double wide = ActualWidth, high = ActualHeight;
            if (wide < 2 || high < 2) return;
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            if (stale)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Sight.Width = Math.Max(1, (int)Math.Round(wide * dpi.DpiScaleX));
                Sight.Height = Math.Max(1, (int)Math.Round(high * dpi.DpiScaleY));
                if (fit && plan != null) { Sight.Fit(Extent()); fit = false; }
                int paper = Hex(Look("FieldBrush")), ink = Ink.Mix(Hex(Look("TextBrush")), paper, 0.25), single = Hex(Look("OrangeBrush"));
                raster.Begin(Sight.Width, Sight.Height, paper);
                // The links first, so the model's own is over them, and the drawings over all.
                double revit = Strength(null);
                if (revit > 0.02)
                    foreach (LayerGroup group in groups.Where(one => !Off.Contains(one.Key)).OrderBy(one => one.From.Length == 0))
                        foreach (MrLayer layer in group.Layers) raster.Lines(lines, layer, Sight, Ink.Mix(paper, Ink.Of(layer.Colour, paper, ink), revit));
                foreach (Linked sheet in Sheets.Where(one => Strength(one) > 0.02))
                    foreach (LayerGroup group in sheet.Groups.Where(one => !Off.Contains(KeyOf(sheet, one))))
                        foreach (MrLayer layer in group.Layers) raster.Lines(sheet.Lines, layer, Sight, Ink.Mix(paper, OneColour ? single : Ink.Of(layer.Colour, paper, ink), Strength(sheet)), sheet.Fit);
                if (picture == null || picture.PixelWidth != Sight.Width || picture.PixelHeight != Sight.Height) picture = new WriteableBitmap(Sight.Width, Sight.Height, 96, 96, PixelFormats.Bgr32, null);
                picture.WritePixels(new Int32Rect(0, 0, Sight.Width, Sight.Height), raster.Pixels, Sight.Width * 4, 0);
                stale = false;
                DrawMs = clock.Elapsed.TotalMilliseconds;
            }
            g.DrawImage(picture, new Rect(0, 0, wide, high));
            if (plan == null) return;
            foreach (Linked sheet in Sheets) Paper(g, sheet, dpi);
            Over(g, dpi, wide, high);
            Remarks(g, dpi, wide, high);
            if (asking != null) Asked(g, dpi, wide);
        }

        private Point At(double x, double y, DpiScale dpi) { Sight.ToScreen(x, y, out double px, out double py); return new Point(px / dpi.DpiScaleX, py / dpi.DpiScaleY); }
        private Point At(double[] p, DpiScale dpi) { return At(p[0], p[1], dpi); }

        /// <summary>A drawing's texts, and the page itself when it is only a picture.</summary>
        private void Paper(DrawingContext g, Linked sheet, DpiScale dpi)
        {
            double strength = Strength(sheet);
            if (strength <= 0.02 || sheet.Sheet == null) return;
            Point On(double x, double y) { return At(sheet.Fit.To(x, y), dpi); }
            if (sheet.Picture != null)
            {
                Point top = On(0, sheet.Sheet.Height), right = On(sheet.Sheet.Width, sheet.Sheet.Height), foot = On(0, 0);
                double w = sheet.Picture.PixelWidth, h = sheet.Picture.PixelHeight;
                g.PushOpacity(strength * 0.6); // over the plan, so never quite hiding it
                g.PushTransform(new MatrixTransform((right.X - top.X) / w, (right.Y - top.Y) / w, (foot.X - top.X) / h, (foot.Y - top.Y) / h, top.X, top.Y));
                g.DrawImage(sheet.Picture, new Rect(0, 0, w, h));
                g.Pop();
                g.Pop();
            }
            Point zero = On(0, 0), along = On(1000, 0);
            double size = sheet.Fit.Scale * Sight.Scale / dpi.DpiScaleX, tilt = Math.Atan2(along.Y - zero.Y, along.X - zero.X) * 180 / Math.PI;
            int paper = Hex(Look("FieldBrush")), ink = Hex(Look("TextBrush")), single = Hex(Look("OrangeBrush")), drawn = 0;
            var brushes = new Dictionary<int, Brush>();
            var face = new Typeface("Segoe UI");
            foreach (SheetText text in sheet.Sheet.Texts)
            {
                double high = text.Height * size;
                if (high < 4.5 || high > 400) continue;
                if (sheet.Box != null && (text.MiddleX < sheet.Box[0] || text.MiddleY < sheet.Box[1] || text.MiddleX > sheet.Box[2] || text.MiddleY > sheet.Box[3])) continue;
                Point middle = On(text.MiddleX, text.MiddleY);
                if (middle.X < -200 || middle.Y < -100 || middle.X > ActualWidth + 200 || middle.Y > ActualHeight + 100) continue;
                if (++drawn > 1500) break;
                if (!brushes.TryGetValue(text.Colour, out Brush brush))
                {
                    int c = Ink.Mix(paper, OneColour ? single : Ink.Of(text.Colour, paper, ink), strength);
                    brush = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
                    brush.Freeze();
                    brushes[text.Colour] = brush;
                }
                Point at = On(text.X, text.Y);
                var words = new FormattedText(text.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, high / 0.72, brush, dpi.PixelsPerDip);
                g.PushTransform(new RotateTransform(tilt - text.Angle, at.X, at.Y));
                g.DrawText(words, new Point(at.X, at.Y - words.Baseline));
                g.Pop();
            }
        }

        /// <summary>The crop, room names and grids.</summary>
        private void Over(DrawingContext g, DpiScale dpi, double wide, double high)
        {
            Brush muted = Look("MutedBrush"), blue = Look("BlueBrush");
            FormattedText Words(string text, double size, Brush brush) { return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, dpi.PixelsPerDip); }

            if (plan.Crop != null && plan.Crop.Length > 2)
            {
                var pen = new Pen(muted, 1) { DashStyle = new DashStyle(new double[] { 6, 4 }, 0) };
                for (int n = 0; n < plan.Crop.Length; n++) g.DrawLine(pen, At(plan.Crop[n], dpi), At(plan.Crop[(n + 1) % plan.Crop.Length], dpi));
            }
            if (Rooms && Sight.Scale / dpi.DpiScaleX > 0.012)
                foreach (MrSpot room in plan.Rooms)
                {
                    Point at = At(room.At, dpi);
                    if (at.X < -100 || at.Y < -20 || at.X > wide + 100 || at.Y > high + 20) continue;
                    FormattedText text = Words(string.IsNullOrEmpty(room.Number) ? room.Name : room.Name + "\n" + room.Number, 11, muted);
                    text.TextAlignment = TextAlignment.Center;
                    g.DrawText(text, new Point(at.X, at.Y - text.Height / 2));
                }
            if (!Grids) return;
            var line = new Pen(blue, 1) { DashStyle = new DashStyle(new double[] { 14, 4, 3, 4 }, 0) };
            var ring = new Pen(blue, 1.2);
            // A grid that is in the model and in a link is drawn once.
            foreach (MrGrid grid in plan.Grids.GroupBy(one => one.Name + Math.Round(one.Points[0][0]) + "," + Math.Round(one.Points[0][1])).Select(group => group.First()))
            {
                for (int n = 1; n < grid.Points.Length; n++) g.DrawLine(line, At(grid.Points[n - 1], dpi), At(grid.Points[n], dpi));
                Bubble(At(grid.Points[0], dpi), At(grid.Points[1], dpi), grid.Name);
                Bubble(At(grid.Points[grid.Points.Length - 1], dpi), At(grid.Points[grid.Points.Length - 2], dpi), grid.Name);
            }

            void Bubble(Point end, Point before, string name)
            {
                FormattedText text = Words(name, 11, blue);
                double r = Math.Max(11, text.Width / 2 + 4);
                Vector away = end - before;
                if (away.Length > 0.01) { away.Normalize(); end += away * r; }
                if (end.X < -40 || end.Y < -40 || end.X > wide + 40 || end.Y > high + 40) return;
                g.DrawEllipse(Look("FieldBrush"), ring, end, r, r);
                g.DrawText(text, new Point(end.X - text.Width / 2, end.Y - text.Height / 2));
            }
        }

        /// <summary>The comments' numbers, and the elements the chosen one is about.</summary>
        private void Remarks(DrawingContext g, DpiScale dpi, double wide, double high)
        {
            var pen = new Pen(Look("GreenBrush"), 3);
            foreach (MrElement one in Lit)
            {
                if (one.Line != null && one.Line.Length == 4) g.DrawLine(new Pen(Look("GreenBrush"), 6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, At(one.Line[0], one.Line[1], dpi), At(one.Line[2], one.Line[3], dpi));
                Point[] round = { At(one.Box[0], one.Box[1], dpi), At(one.Box[2], one.Box[1], dpi), At(one.Box[2], one.Box[3], dpi), At(one.Box[0], one.Box[3], dpi) };
                for (int n = 0; n < 4; n++) g.DrawLine(pen, round[n], round[(n + 1) % 4]);
            }
            foreach (Mark one in Marks.OrderBy(one => one.Chosen))
            {
                Point at = At(one.At, dpi);
                if (at.X < -40 || at.Y < -20 || at.X > wide + 40 || at.Y > high + 20) continue;
                var words = new FormattedText(one.Text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), one.Chosen ? 14 : 11, Brushes.White, dpi.PixelsPerDip);
                double w = Math.Max(words.Width + 10, words.Height + 4), h = words.Height + 4;
                var box = new Rect(at.X - w, at.Y - h, w, h);
                g.DrawRoundedRectangle(Look(one.Colour), new Pen(one.Chosen ? Look("TextBrush") : Look("FieldBrush"), one.Chosen ? 2 : 1), box, h / 2, h / 2);
                g.DrawText(words, new Point(box.X + (w - words.Width) / 2, box.Y + 2));
            }
        }

        /// <summary>What to click, the box being drawn, and what the pointer has caught.</summary>
        private void Asked(DrawingContext g, DpiScale dpi, double wide)
        {
            Brush orange = Look("OrangeBrush"), blue = Look("BlueBrush");
            var pen = new Pen(orange, 2);
            if (corner != null && pointer != null && askingOn != null)
            {
                Fit on = askingOn.Fit;
                double[] a = on.Back(corner[0], corner[1]), b = on.Back(pointer[0], pointer[1]);
                Point[] round = { At(on.To(a[0], a[1]), dpi), At(on.To(b[0], a[1]), dpi), At(on.To(b[0], b[1]), dpi), At(on.To(a[0], b[1]), dpi) };
                for (int n = 0; n < 4; n++) g.DrawLine(pen, round[n], round[(n + 1) % 4]);
            }
            if (pointer != null && caught != Snap.Kind.None)
            {
                Point at = At(pointer, dpi);
                if (caught == Snap.Kind.End) g.DrawRectangle(null, pen, new Rect(at.X - 6, at.Y - 6, 12, 12));
                else if (caught == Snap.Kind.Cross) { g.DrawLine(pen, at + new Vector(-7, -7), at + new Vector(7, 7)); g.DrawLine(pen, at + new Vector(-7, 7), at + new Vector(7, -7)); }
                else g.DrawEllipse(null, pen, at, 5, 5);
            }
            var words = new FormattedText(prompt + "\nEsc to stop", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 13, Look("TextBrush"), dpi.PixelsPerDip) { MaxTextWidth = Math.Max(100, wide - 60) };
            var box = new Rect((wide - words.Width) / 2 - 14, 10, words.Width + 28, words.Height + 14);
            g.DrawRoundedRectangle(Look("BarBrush"), new Pen(askingOn == null ? blue : orange, 1.5), box, 6, 6);
            g.DrawText(words, new Point(box.X + 14, box.Y + 7));
        }

        // ============================================================ the mouse

        private Point Pixel(MouseEventArgs e)
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            Point at = e.GetPosition(this);
            return new Point(at.X * dpi.DpiScaleX, at.Y * dpi.DpiScaleY);
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            Point at = Pixel(e);
            Sight.Zoom(at.X, at.Y, Math.Pow(1.0015, e.Delta));
            Stale();
            e.Handled = true;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            Focus();
            if (asking != null && e.ChangedButton == MouseButton.Right) { Cancel(); e.Handled = true; return; }
            if (asking != null && e.ChangedButton == MouseButton.Left)
            {
                Point click = Pixel(e);
                Sight.ToModel(click.X, click.Y, out double cx, out double cy);
                Answer(Near(cx, cy, out _));
                e.Handled = true;
                return;
            }
            if (e.ChangedButton == MouseButton.Left)
            {
                Point click = Pixel(e);
                Sight.ToModel(click.X, click.Y, out double cx, out double cy);
                Clicked?.Invoke(cx, cy, 14 * VisualTreeHelper.GetDpi(this).DpiScaleX / Sight.Scale);
                return;
            }
            if (e.ChangedButton != MouseButton.Middle) return;
            if (e.ClickCount == 2) { Fit(); return; }
            held = Pixel(e);
            CaptureMouse();
            Cursor = Cursors.SizeAll;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Point at = Pixel(e);
            if (held is Point from)
            {
                Sight.Pan(at.X - from.X, at.Y - from.Y);
                held = at;
                Stale();
            }
            if (plan == null) return;
            Sight.ToModel(at.X, at.Y, out double x, out double y);
            Pointed?.Invoke(x, y);
            if (asking == null || held != null) return;
            pointer = Near(x, y, out caught);
            InvalidateVisual();
        }

        protected override void OnMouseUp(MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Middle) ReleaseMouseCapture(); }

        protected override void OnLostMouseCapture(MouseEventArgs e) { held = null; Cursor = asking != null ? Cursors.Cross : null; }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key != Key.Escape || asking == null) return;
            Cancel();
            e.Handled = true;
        }
    }
}
