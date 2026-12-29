using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    /// <summary>One open drawing and where its reader is in it.</summary>
    sealed partial class DocTab(IReviewDocument doc)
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

    /// <summary>
    /// Shows a page. The tiles are pictures the graphics card holds, on a sheet laid out in points. Moving and zooming change only where the sheet is, once a frame,
    /// so nothing is drawn again. The wheel sets where to end up and the view glides there, while the sharp tiles for that place are drawn meanwhile.
    /// </summary>
    sealed partial class DrawingCanvas : FrameworkElement
    {
        /// <summary>Longest side in pixels of the whole page drawn at once, and of the finer layer under the sharp tiles that is there wherever the view goes.</summary>
        const double Rough = 1600, Under = 4096; const int NewEachFrame = 10;
        readonly DispatcherTimer _settle = new() { Interval = TimeSpan.FromMilliseconds(35) };
        readonly VisualCollection _children; readonly ContainerVisual _sheet = new(), _rough = new(), _under = new(), _before = new(), _sharp = new(); readonly DrawingVisual _ground = new(), _over = new(); readonly Dictionary<TileKey, (DrawingVisual Visual, ContainerVisual Layer)> _on = [];
        Viewport? _goal; bool _dirty, _framing, _tilesDirty = true; long _lastFrame; int _told;
        Point? _grab; Point? _from; Rect? _band; bool _zoomWindow; Paper _paper;
        public TileStore Store { get; } public DocTab? Tab { get; private set; }
        /// <summary>The zoom or page changed.</summary>
        public event Action? Moved; public event Action? ZoomWindowEnded;

        public DrawingCanvas(TileStore store)
        {
            Store = store; ClipToBounds = true; Focusable = true; FocusVisualStyle = null; _children = new VisualCollection(this) { _sheet, _over };
            foreach (var v in new Visual[] { _ground, _rough, _under, _before, _sharp }) { RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.Linear); RenderOptions.SetEdgeMode(v, EdgeMode.Aliased); _sheet.Children.Add(v); } // aliased: soft edges would show as lines where tiles meet
            Drawing(); _settle.Tick += (s, e) => { _settle.Stop(); Settle(); };
            store.Ready += () => { if (Interlocked.Exchange(ref _told, 1) == 0) Dispatcher.BeginInvoke(() => { Volatile.Write(ref _told, 0); Refresh(true); }, DispatcherPriority.Input); };
            Theme.Changed += () => { InvalidateVisual(); Refresh(); }; Unloaded += (s, e) => { if (_framing) { _framing = false; CompositionTarget.Rendering -= Frame; } };
        }

        protected override int VisualChildrenCount => _children.Count;
        protected override Visual GetVisualChild(int index) => _children[index];
        protected override void OnRender(DrawingContext d) => d.DrawRectangle(Theme.Brush("DeskFill"), null, new Rect(RenderSize));

        double Dots => VisualTreeHelper.GetDpi(this).DpiScaleX;
        public Paper Paper => _paper;
        /// <summary>How light dark paper is, 0 to 255.</summary>
        public int Level { get; private set; } = 18;
        public void SetPaper(Paper paper, int level) { _paper = paper; Level = level; Repainted(); Ask(); Refresh(true); }
        TileKey Key(DocTab t, double scale, int x, int y) => new(t.Doc, t.Doc.Look, t.Page, t.Turn, scale, x, y, _paper, _paper == Paper.Original ? 0 : Level);
        public bool ZoomWindow { get => _zoomWindow; set { _zoomWindow = value; if (!value) { _band = null; _from = null; } Point_(); Refresh(); } }

        public void Show(DocTab? tab) { _goal = null; Tab = tab; tab?.View.SetView(ActualWidth, ActualHeight); Switched(); Settle(); Moved?.Invoke(); }
        public void Go(int page, int turn) { if (Tab == null) return; _goal = null; Tab.Go(page, turn); Switched(); Settle(); Moved?.Invoke(); }

        /// <summary>Changes the view at once. Sharp tiles follow when the zoom has been still for a moment.</summary>
        public void Change(Action<Viewport> change)
        {
            if (Tab == null) return; if (_goal != null) { Tab.View.Toward(_goal, 1); _goal = null; } var before = Tab.View.Zoom; change(Tab.View); Refresh();
            if (Tab.View.Zoom == before) Ask(); else { _settle.Stop(); _settle.Start(); Moved?.Invoke(); }
        }

        /// <summary>The same, but the view glides there.</summary>
        public void Glide(Action<Viewport> change)
        {
            if (Tab == null) return; _goal ??= Tab.View.Copy(); change(_goal); _settle.Stop(); _settle.Start(); if (!_framing) _lastFrame = Stopwatch.GetTimestamp(); Refresh();
        }

        /// <summary>Takes the zoom it is at, or on its way to, as the one to draw for.</summary>
        internal void Settle()
        {
            if (Tab != null) { var now = (_goal ?? Tab.View).Zoom * Dots; if (now != Tab.Sharp) { if (Tab.Sharp > 0 && Covered(Tab)) Tab.Before = Tab.Sharp; Tab.Sharp = now; } }
            Ask(); Refresh(true);
        }

        TileKey Whole(DocTab t) { var s = t.Doc.PageSize(t.Page); return Key(t, Rough / Math.Max(s.Width, s.Height), -1, 0); }
        static double UnderScale(DocTab t) { var s = t.Doc.PageSize(t.Page); return Under / Math.Max(s.Width, s.Height); }

        IEnumerable<TileKey> Tiles(DocTab t, Viewport v, double scale, int ring)
        {
            var (w, h) = TileStore.Pixels(t.Doc, t.Page, t.Turn, scale);
            return v.Tiles(scale, ring).Where(p => p.X * Viewport.Tile < w && p.Y * Viewport.Tile < h).Select(p => Key(t, scale, p.X, p.Y));
        }

        void Ask()
        {
            if (Tab is not { } t || ActualWidth < 1) { Store.Want([]); return; }
            var v = _goal ?? t.View; var want = new List<TileKey> { Whole(t) };
            if (t.Sharp > 0)
            {
                want.AddRange(Tiles(t, v, t.Sharp, 0)); want.AddRange(Tiles(t, v, t.Sharp, 1)); var under = UnderScale(t);
                if (t.Sharp > under * 1.05) want.AddRange(Tiles(t, v, under, 2)); want.AddRange(Tiles(t, v, t.Sharp, 2)); if (t.Sharp > under * 1.05) want.AddRange(Tiles(t, v, under, 100));
            }
            Store.Want(want.Distinct().ToList());
        }

        bool Covered(DocTab t) => t.Sharp > 0 && Tiles(t, t.View, t.Sharp, 0).All(k => Store.Get(k) != null);

        /// <summary>True when the view is still, and everything on show is there and sharp.</summary>
        public bool Complete => Tab == null || !_settle.IsEnabled && !_dirty && _goal == null && Store.Get(Whole(Tab)) != null && Covered(Tab);

        // ---- once a frame ----

        /// <summary>Something changed: the next frame puts it right. However many times this is called, the work is done once.</summary>
        void Refresh(bool tiles = false) { _dirty = true; _tilesDirty |= tiles; if (_framing) return; _framing = true; CompositionTarget.Rendering += Frame; }

        void Frame(object? sender, EventArgs e)
        {
            var now = Stopwatch.GetTimestamp(); var gone = Math.Min(0.1, (now - _lastFrame) / (double)Stopwatch.Frequency); _lastFrame = now;
            if (_goal != null && Tab != null) { Tab.View.Toward(_goal, 1 - Math.Exp(-gone / 0.045)); if (Tab.View.Zoom == _goal.Zoom && Tab.View.X == _goal.X && Tab.View.Y == _goal.Y) _goal = null; _dirty = true; Moved?.Invoke(); }
            if (!_dirty) { _framing = false; CompositionTarget.Rendering -= Frame; return; }
            _dirty = false; Place(); Timed(now);
        }

        /// <summary>How smooth moving really is on this PC, for the debug log: only frames that follow one another count.</summary>
        readonly List<double> _gaps = []; long _shown; readonly DispatcherTimer _still = new() { Interval = TimeSpan.FromMilliseconds(700) };
        void Timed(long now)
        {
            if (Tab is not { } t) return; var gap = (now - _shown) * 1000.0 / Stopwatch.Frequency; _shown = now; if (gap < 250 && _gaps.Count < 20000) _gaps.Add(gap); if (_still.Tag == null) { _still.Tag = this; _still.Tick += (s, e) => { _still.Stop(); Told_(); }; } _still.Stop(); _still.Start();
            void Told_() { if (_gaps.Count >= 20) { _gaps.Sort(); Log.Write($"moved: {_gaps.Count} frames, {1000 * _gaps.Count / _gaps.Sum():0} a second, usual gap {_gaps[_gaps.Count / 2]:0.0} ms, slowest {_gaps[^1]:0.0} ms, {_on.Count} tiles on show, zoom {t.View.Zoom:0.##}, graphics tier {RenderCapability.Tier >> 16}"); } _gaps.Clear(); }
        }

        void Place()
        {
            if (Tab is not { } t) { foreach (var (v, layer) in _on.Values) layer.Children.Remove(v); _on.Clear(); using (_ground.RenderOpen()) { } using (_over.RenderOpen()) { } return; }
            var view = t.View; var dots = Dots; double x0 = view.X, y0 = view.Y; if (_goal == null) { x0 = Math.Round(x0 * dots) / dots; y0 = Math.Round(y0 * dots) / dots; } // on whole pixels when still, or lines go soft
            var at = new MatrixTransform(view.Zoom, 0, 0, view.Zoom, x0, y0); at.Freeze(); _sheet.Transform = at; var paper = new Rect(0, 0, view.PageWidth, view.PageHeight);
            var level = (byte)Level; using (var d = _ground.RenderOpen()) d.DrawRectangle(_paper == Paper.Original ? Brushes.White : new SolidColorBrush(Color.FromRgb(level, level, level)), null, paper);
            Lay(t); Marked(t); using (var d = _over.RenderOpen()) Above(d, t, x0, y0);
        }

        /// <summary>Puts the tiles that are needed and ready on the sheet, and takes off the ones that aren't.</summary>
        void Lay(DocTab t)
        {
            var need = new Dictionary<TileKey, ContainerVisual>(); var rough = Whole(t); if (Store.Get(rough) == null && _on.ContainsKey(rough with { Look = rough.Look - 1 })) rough = rough with { Look = rough.Look - 1 }; need[rough] = _rough; // after a layer is switched, the page as it was is better than blank paper
            var covered = Covered(t); if (t.Sharp > 0) foreach (var k in Tiles(t, t.View, t.Sharp, 1)) need.TryAdd(k, _sharp);
            if (!covered) { if (t.Before > 0 && t.Before != t.Sharp) foreach (var k in Tiles(t, t.View, t.Before, 0)) need.TryAdd(k, _before); }
            var under = UnderScale(t); if (t.Sharp > under * 1.05) foreach (var k in Tiles(t, t.View, under, 1)) need.TryAdd(k, _under);
            foreach (var k in _on.Keys.Where(k => !need.ContainsKey(k) || need[k] != _on[k].Layer).ToList()) { var (v, layer) = _on[k]; layer.Children.Remove(v); _on.Remove(k); }
            var left = NewEachFrame; _tilesDirty = false;
            foreach (var (k, layer) in need)
            {
                if (_on.ContainsKey(k) || Store.Get(k) is not { } p) continue; if (left-- == 0) { _dirty = _tilesDirty = true; break; } // the rest next frame, so that no frame has too much to send to the card
                var v = new DrawingVisual(); using (var d = v.RenderOpen()) d.DrawImage(p, k.X < 0 ? new Rect(0, 0, t.View.PageWidth, t.View.PageHeight) : new Rect(k.X * Viewport.Tile / k.Scale, k.Y * Viewport.Tile / k.Scale, p.PixelWidth / k.Scale, p.PixelHeight / k.Scale)); layer.Children.Add(v); _on[k] = (v, layer);
            }
        }

        /// <summary>What stays the same thickness at any zoom: the page's edge, search results, handles.</summary>
        void Above(DrawingContext d, DocTab t, double x0, double y0)
        {
            var v = t.View; var seen = new Rect(RenderSize);
            if (t.Hits.Any(h => h.Page == t.Page))
            {
                var turn = t.Doc.Transform(t.Page, t.Turn); Brush found = Theme.Brush("FoundFill"), now = Theme.Brush("FoundNowFill"); var ring = new Pen(Theme.Brush("OrangeFill"), 2);
                for (var i = 0; i < t.Hits.Count; i++)
                    if (t.Hits[i].Page == t.Page) foreach (var b in t.Hits[i].Boxes)
                    { var r = InPage(turn, b); var on = new Rect(x0 + r.X * v.Zoom - 1, y0 + r.Y * v.Zoom - 1, r.Width * v.Zoom + 2, r.Height * v.Zoom + 2); if (seen.IntersectsWith(on)) d.DrawRectangle(i == t.Hit ? now : found, i == t.Hit ? ring : null, on); }
            }
            d.DrawRectangle(null, new Pen(Theme.Brush("EdgeFill"), 1), new Rect(x0, y0, v.PageWidth * v.Zoom, v.PageHeight * v.Zoom)); Handles(d, t, x0, y0); Edges(d, t);
            if (_band is { } band) d.DrawRectangle(Theme.Brush("HoverFill"), new Pen(Theme.Brush("BlueFill"), 1.5), band);
        }

        /// <summary>For the bench: brings the picture up to date without waiting for a frame.</summary>
        internal void Now() { if (_goal != null && Tab != null) { Tab.View.Toward(_goal, 1); _goal = null; Moved?.Invoke(); } do { _dirty = false; Place(); } while (_dirty); }
        internal void Again() => Refresh();

        /// <summary>A box in page coordinates as seen, in points from the page's top left.</summary>
        internal static Rect InPage(PageTransform turn, Rect box) { var a = turn.ToView(box.Left, box.Top); var b = turn.ToView(box.Right, box.Bottom); return new Rect(new Point(a.X, a.Y), new Point(b.X, b.Y)); }

        /// <summary>Brings a search result to the middle, close enough to read.</summary>
        public void ShowHit(int index)
        {
            if (Tab == null || index < 0 || index >= Tab.Hits.Count) return;
            Tab.Hit = index; var hit = Tab.Hits[index]; if (hit.Page != Tab.Page) Go(hit.Page, Tab.Turn);
            var r = InPage(Tab.Doc.Transform(hit.Page, Tab.Turn), hit.Boxes[0]);
            Glide(v => { var tall = Math.Max(0.1, Math.Min(r.Width, r.Height)) * v.Zoom; if (tall < 14) v.ZoomAt(0, 0, 14 / tall); v.Centre(r.X + r.Width / 2, r.Y + r.Height / 2); });
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo e) { base.OnRenderSizeChanged(e); if (Tab == null) return; _goal = null; Tab.View.SetView(ActualWidth, ActualHeight); _settle.Stop(); _settle.Start(); Refresh(true); Moved?.Invoke(); }
        protected override void OnDpiChanged(DpiScale a, DpiScale b) { base.OnDpiChanged(a, b); Settle(); }

        // ---- the mouse ----

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            var p = e.GetPosition(this); var notches = e.Delta / 120.0; e.Handled = true;
            if (Keyboard.Modifiers == ModifierKeys.Shift) Glide(v => v.Pan(notches * 80, 0)); else if (Keyboard.Modifiers == ModifierKeys.Control) Glide(v => v.Pan(0, notches * 80)); else Glide(v => v.ZoomAt(p.X, p.Y, Math.Pow(1.25, notches)));
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            Focus(); if (Tab == null) return; var p = e.GetPosition(this);
            if (e.ChangedButton == MouseButton.Middle && e.ClickCount == 2) { Glide(v => v.SetFit(FitMode.Page)); return; }
            if (e.ChangedButton == MouseButton.Right && (Busy || Doing != null)) { Enter(); e.Handled = true; return; } // as Enter
            if (e.ChangedButton == MouseButton.Left && !_zoomWindow && PressGrip(p)) { CaptureMouse(); e.Handled = true; return; }
            if (e.ChangedButton == MouseButton.Left && _zoomWindow) { _from = p; _band = new Rect(p, p); }
            else if (e.ChangedButton == MouseButton.Left && Press(p, e.ClickCount)) { }
            else if (e.ChangedButton is MouseButton.Left or MouseButton.Middle) { _grab = p; Cursor = Cursors.SizeAll; } else return;
            CaptureMouse(); e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_grab is { } g) { _grab = p; Change(v => v.Pan(p.X - g.X, p.Y - g.Y)); } else if (_grip != null) DragGrip(p); else if (_from is { } f) { _band = new Rect(f, p); Refresh(); } else Drag(p);
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left && !ReleaseGrip()) Release(e.GetPosition(this));
            if (e.LeftButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed) return;
            var band = _band; ReleaseMouseCapture(); if (band is { Width: >= 4, Height: >= 4 } b) { Glide(v => v.ZoomTo(b)); ZoomWindow = false; ZoomWindowEnded?.Invoke(); }
        }

        protected override void OnLostMouseCapture(MouseEventArgs e) { _grab = null; _from = null; _band = null; _grip = null; _pull = null; Let(); Point_(); Refresh(); }
        void Point_() => Cursor = _zoomWindow || Tool != null || Doing != null ? Cursors.Cross : null;
    }
}