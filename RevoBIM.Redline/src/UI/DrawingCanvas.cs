using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    /// <summary>One open drawing and where its reader is in it.</summary>
    sealed class DocTab(IReviewDocument doc)
    {
        public IReviewDocument Doc { get; } = doc; public Viewport View { get; } = new();
        public int Page { get; private set; } public int Turn { get; private set; }
        public string Words = ""; public List<TextHit> Hits = []; public int Hit = -1;
        /// <summary>The scales of the sharp tiles on show, and of the ones they are replacing.</summary>
        internal double Sharp, Before;
        /// <summary>Null until the file has been read through.</summary>
        internal Details? Details; internal List<LayerRow>? Rows; internal HashSet<int>? ShownNow; internal readonly List<string> Troubles = [];

        public void Go(int page, int turn)
        {
            Page = Math.Clamp(page, 0, Doc.PageCount - 1); Turn = turn & 3; Sharp = Before = 0;
            var s = Doc.PageSize(Page); View.SetPage(Turn % 2 == 0 ? s : new Size(s.Height, s.Width));
        }
    }

    /// <summary>Shows a page. Moving only slides the tiles it has; sharp ones for a new zoom are asked for once the wheel stops.</summary>
    sealed class DrawingCanvas : FrameworkElement
    {
        const double Rough = 1600;
        readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(90) };
        Point? _grab; Point? _from; Rect? _band; bool _zoomWindow; Paper _paper;
        public TileStore Store { get; } public DocTab? Tab { get; private set; }
        /// <summary>The zoom or page changed.</summary>
        public event Action? Moved; public event Action? ZoomWindowEnded;

        public DrawingCanvas(TileStore store)
        {
            Store = store; ClipToBounds = true; Focusable = true; FocusVisualStyle = null; RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
            _settle.Tick += (s, e) => { _settle.Stop(); Settle(); }; store.Ready += () => Dispatcher.BeginInvoke(InvalidateVisual, DispatcherPriority.Render);
            Theme.Changed += InvalidateVisual;
        }

        double Dots => VisualTreeHelper.GetDpi(this).DpiScaleX;
        public Paper Paper => _paper;
        /// <summary>How light dark paper is, 0 to 255.</summary>
        public int Level { get; private set; } = 18;
        public void SetPaper(Paper paper, int level) { _paper = paper; Level = level; Ask(); InvalidateVisual(); }
        TileKey Key(DocTab t, double scale, int x, int y) => new(t.Doc, t.Doc.Look, t.Page, t.Turn, scale, x, y, _paper, _paper == Paper.Original ? 0 : Level);
        public bool ZoomWindow { get => _zoomWindow; set { _zoomWindow = value; Cursor = value ? Cursors.Cross : null; if (!value) { _band = null; _from = null; InvalidateVisual(); } } }

        public void Show(DocTab? tab) { Tab = tab; tab?.View.SetView(ActualWidth, ActualHeight); Settle(); Moved?.Invoke(); }
        public void Go(int page, int turn) { if (Tab == null) return; Tab.Go(page, turn); Settle(); Moved?.Invoke(); }

        /// <summary>Changes the view, then shows it. Sharp tiles follow when it has been still for a moment.</summary>
        public void Change(Action<Viewport> change)
        {
            if (Tab == null) return; var before = Tab.View.Zoom; change(Tab.View); InvalidateVisual();
            if (Tab.View.Zoom == before) Ask(); else { _settle.Stop(); _settle.Start(); Moved?.Invoke(); }
        }

        /// <summary>Takes the zoom it is at as the one to draw for.</summary>
        internal void Settle()
        {
            if (Tab != null) { var now = Tab.View.Zoom * Dots; if (now != Tab.Sharp) { if (Tab.Sharp > 0) Tab.Before = Tab.Sharp; Tab.Sharp = now; } }
            Ask(); InvalidateVisual();
        }

        TileKey Whole(DocTab t) { var s = t.Doc.PageSize(t.Page); return Key(t, Rough / Math.Max(s.Width, s.Height), -1, 0); }

        IEnumerable<TileKey> Tiles(DocTab t, double scale, int ring)
        {
            var (w, h) = TileStore.Pixels(t.Doc, t.Page, t.Turn, scale);
            return t.View.Tiles(scale, ring).Where(p => p.X * Viewport.Tile < w && p.Y * Viewport.Tile < h).Select(p => Key(t, scale, p.X, p.Y));
        }

        void Ask()
        {
            if (Tab == null || ActualWidth < 1) { Store.Want([]); return; }
            var want = new List<TileKey> { Whole(Tab) }; if (Tab.Sharp > 0) want.AddRange(Tiles(Tab, Tab.Sharp, 0).Concat(Tiles(Tab, Tab.Sharp, 1)).Distinct());
            Store.Want(want);
        }

        /// <summary>True when everything on show is there and sharp.</summary>
        public bool Complete => Tab == null || !_settle.IsEnabled && Store.Get(Whole(Tab)) != null && Tiles(Tab, Tab.Sharp, 0).All(k => Store.Get(k) != null);

        protected override void OnRender(DrawingContext d)
        {
            d.DrawRectangle(Theme.Brush("DeskFill"), null, new Rect(RenderSize)); if (Tab is not { } t) return;
            var v = t.View; var dots = Dots; double x0 = Math.Round(v.X * dots) / dots, y0 = Math.Round(v.Y * dots) / dots; var page = new Rect(x0, y0, v.PageWidth * v.Zoom, v.PageHeight * v.Zoom);
            var level = (byte)Level; d.DrawRectangle(_paper == Paper.Original ? Brushes.White : new SolidColorBrush(Color.FromRgb(level, level, level)), null, page);
            var rough = Whole(t); // just after a layer is switched the page as it was is better than blank paper
            if ((Store.Get(rough) ?? Store.Get(rough with { Look = rough.Look - 1 })) is { } whole) d.DrawImage(whole, page);
            foreach (var scale in new[] { t.Before, t.Sharp })
                if (scale > 0) foreach (var k in Tiles(t, scale, 0))
                    if (Store.Get(k) is { } p) { var unit = v.Zoom / scale; d.DrawImage(p, new Rect(x0 + k.X * Viewport.Tile * unit, y0 + k.Y * Viewport.Tile * unit, p.PixelWidth * unit, p.PixelHeight * unit)); }

            if (t.Hits.Any(h => h.Page == t.Page))
            {
                var turn = t.Doc.Transform(t.Page, t.Turn);
                for (var i = 0; i < t.Hits.Count; i++)
                    if (t.Hits[i].Page == t.Page) foreach (var b in t.Hits[i].Boxes)
                    { var r = InPage(turn, b); d.DrawRectangle(Theme.Brush(i == t.Hit ? "FoundNowFill" : "FoundFill"), i == t.Hit ? new Pen(Theme.Brush("OrangeFill"), 2) : null, new Rect(x0 + r.X * v.Zoom - 1, y0 + r.Y * v.Zoom - 1, r.Width * v.Zoom + 2, r.Height * v.Zoom + 2)); }
            }
            d.DrawRectangle(null, new Pen(Theme.Brush("EdgeFill"), 1), page);
            if (_band is { } band) d.DrawRectangle(Theme.Brush("HoverFill"), new Pen(Theme.Brush("BlueFill"), 1.5), band);
        }

        /// <summary>A box in page coordinates as seen, in points from the page's top left.</summary>
        internal static Rect InPage(PageTransform turn, Rect box) { var a = turn.ToView(box.Left, box.Top); var b = turn.ToView(box.Right, box.Bottom); return new Rect(new Point(a.X, a.Y), new Point(b.X, b.Y)); }

        /// <summary>Brings a search result to the middle, close enough to read.</summary>
        public void ShowHit(int index)
        {
            if (Tab == null || index < 0 || index >= Tab.Hits.Count) return;
            Tab.Hit = index; var hit = Tab.Hits[index]; if (hit.Page != Tab.Page) Go(hit.Page, Tab.Turn);
            var r = InPage(Tab.Doc.Transform(hit.Page, Tab.Turn), hit.Boxes[0]);
            Change(v => { var tall = Math.Max(0.1, Math.Min(r.Width, r.Height)) * v.Zoom; if (tall < 14) v.ZoomAt(0, 0, 14 / tall); v.Centre(r.X + r.Width / 2, r.Y + r.Height / 2); });
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo e) { base.OnRenderSizeChanged(e); if (Tab == null) return; Tab.View.SetView(ActualWidth, ActualHeight); _settle.Stop(); _settle.Start(); Moved?.Invoke(); }
        protected override void OnDpiChanged(DpiScale a, DpiScale b) { base.OnDpiChanged(a, b); Settle(); }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            var p = e.GetPosition(this); var notches = e.Delta / 120.0;
            Change(v => { if (Keyboard.Modifiers == ModifierKeys.Shift) v.Pan(notches * 80, 0); else if (Keyboard.Modifiers == ModifierKeys.Control) v.Pan(0, notches * 80); else v.ZoomAt(p.X, p.Y, Math.Pow(1.25, notches)); }); e.Handled = true;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            Focus(); if (Tab == null) return; var p = e.GetPosition(this);
            if (e.ChangedButton == MouseButton.Middle && e.ClickCount == 2) { Change(v => v.SetFit(FitMode.Page)); return; }
            if (e.ChangedButton == MouseButton.Left && _zoomWindow) { _from = p; _band = new Rect(p, p); }
            else if (e.ChangedButton is MouseButton.Left or MouseButton.Middle) { _grab = p; Cursor = Cursors.SizeAll; } else return;
            CaptureMouse(); e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_grab is { } g) { _grab = p; Change(v => v.Pan(p.X - g.X, p.Y - g.Y)); } else if (_from is { } f) { _band = new Rect(f, p); InvalidateVisual(); }
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed) return;
            var band = _band; ReleaseMouseCapture(); if (band is { Width: >= 4, Height: >= 4 } b) { Change(v => v.ZoomTo(b)); ZoomWindow = false; ZoomWindowEnded?.Invoke(); }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e) { _grab = null; _from = null; _band = null; Cursor = _zoomWindow ? Cursors.Cross : null; InvalidateVisual(); }
    }
}
