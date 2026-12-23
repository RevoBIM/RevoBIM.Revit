using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.MarkupToRvt.Core;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt
{
    /// <summary>The plan as Revit sent it: its linework, with the grids, room names and crop over it. Wheel to zoom, middle button to move, middle button twice to fit.</summary>
    internal sealed class PlanCanvas : FrameworkElement
    {
        private readonly Raster raster = new Raster();
        internal readonly Sight Sight = new Sight();
        private WriteableBitmap picture;
        private bool stale = true, fit = true;
        private Point? held;

        private MrPlan plan;
        private MrLines lines;
        private List<LayerGroup> groups = new List<LayerGroup>();
        /// <summary>Layers switched off, by LayerGroup.Key: kept from plan to plan.</summary>
        internal readonly HashSet<string> Off = new HashSet<string>();
        internal bool Grids = true, Rooms = true;
        /// <summary>Under the mouse, in the model's millimetres.</summary>
        internal event Action<double, double> Over;
        internal double DrawMs;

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
            if (plan != null) Sight.Turn(plan);
            if (!keep) fit = true;
            Stale();
        }

        internal void Fit() { fit = true; Stale(); }
        internal void Stale() { stale = true; InvalidateVisual(); }

        internal static int Hex(Brush brush) { Color c = (brush as SolidColorBrush)?.Color ?? Colors.Gray; return c.R << 16 | c.G << 8 | c.B; }
        private Brush Look(string key) { return TryFindResource(key) as Brush ?? Brushes.Gray; }

        private IEnumerable<double[]> Extent()
        {
            if (plan?.Crop != null && plan.Crop.Length > 2) return plan.Crop;
            var points = new List<double[]>();
            foreach (MrLayer layer in lines?.Layers ?? new List<MrLayer>())
                for (int n = 0; n + 1 < layer.Xy.Length; n += 2) points.Add(new[] { lines.OriginX + layer.Xy[n], lines.OriginY + layer.Xy[n + 1] });
            return points.Count > 0 ? points : plan?.Grids.SelectMany(one => one.Points) ?? points;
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
                int paper = Hex(Look("FieldBrush")), ink = Ink.Mix(Hex(Look("TextBrush")), paper, 0.25);
                raster.Begin(Sight.Width, Sight.Height, paper);
                // The links first, so the model's own is over them.
                foreach (LayerGroup group in groups.Where(one => !Off.Contains(one.Key)).OrderBy(one => one.From.Length == 0))
                    foreach (MrLayer layer in group.Layers) raster.Lines(lines, layer, Sight, Ink.Of(layer.Colour, paper, ink));
                if (picture == null || picture.PixelWidth != Sight.Width || picture.PixelHeight != Sight.Height) picture = new WriteableBitmap(Sight.Width, Sight.Height, 96, 96, PixelFormats.Bgr32, null);
                picture.WritePixels(new Int32Rect(0, 0, Sight.Width, Sight.Height), raster.Pixels, Sight.Width * 4, 0);
                stale = false;
                DrawMs = clock.Elapsed.TotalMilliseconds;
            }
            g.DrawImage(picture, new Rect(0, 0, wide, high));
            if (plan == null) return;

            Brush muted = Look("MutedBrush"), blue = Look("BlueBrush");
            Point At(double[] p) { Sight.ToScreen(p[0], p[1], out double x, out double y); return new Point(x / dpi.DpiScaleX, y / dpi.DpiScaleY); }
            FormattedText Words(string text, double size, Brush brush) { return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, dpi.PixelsPerDip); }

            if (plan.Crop != null && plan.Crop.Length > 2)
            {
                var pen = new Pen(muted, 1) { DashStyle = new DashStyle(new double[] { 6, 4 }, 0) };
                for (int n = 0; n < plan.Crop.Length; n++) g.DrawLine(pen, At(plan.Crop[n]), At(plan.Crop[(n + 1) % plan.Crop.Length]));
            }
            if (Rooms && Sight.Scale / dpi.DpiScaleX > 0.012)
                foreach (MrSpot room in plan.Rooms)
                {
                    Point at = At(room.At);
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
                for (int n = 1; n < grid.Points.Length; n++) g.DrawLine(line, At(grid.Points[n - 1]), At(grid.Points[n]));
                Bubble(At(grid.Points[0]), At(grid.Points[1]), grid.Name);
                Bubble(At(grid.Points[grid.Points.Length - 1]), At(grid.Points[grid.Points.Length - 2]), grid.Name);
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
            Over?.Invoke(x, y);
        }

        protected override void OnMouseUp(MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Middle) ReleaseMouseCapture(); }

        protected override void OnLostMouseCapture(MouseEventArgs e) { held = null; Cursor = null; }
    }
}
