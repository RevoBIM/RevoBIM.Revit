using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using RevoBIM.Tools.FabConvert;
using Path = System.Windows.Shapes.Path;
using ComboBox = System.Windows.Controls.ComboBox;

namespace RevoBIM.UI.FabConvert
{
    /// <summary>Colours of the FAB Convert window, dark or light. No Revit API here, so the window can be run without Revit.</summary>
    public sealed class FcvSkin
    {
        public readonly bool Dark;
        public readonly Brush Bg, Card, Field, Bar, Text, Sub, Accent, Line, Bad, Good, Warn, Canvas, Grid, NodeSystem, NodeService, NodePart;

        public FcvSkin(bool dark)
        {
            Dark = dark;
            Bg = B(dark ? "#3C4454" : "#F4F6F9"); Card = B(dark ? "#343C4A" : "#FFFFFF"); Field = B(dark ? "#2D3441" : "#FFFFFF");
            Bar = B(dark ? "#222933" : "#E3E8EF"); Text = B(dark ? "#E8ECF2" : "#1E2530"); Sub = B(dark ? "#A9B3C2" : "#5B6575");
            Accent = B(dark ? "#2F86C6" : "#1E6EBE"); Line = B(dark ? "#4A5366" : "#C9D1DC"); Bad = B(dark ? "#FF7A6E" : "#C0392B");
            Good = B(dark ? "#7CD38A" : "#2E8B57"); Warn = B(dark ? "#F5B041" : "#C77700"); Canvas = B(dark ? "#262C37" : "#EDF0F4");
            Grid = B(dark ? "#303846" : "#DDE3EA"); NodeSystem = B(dark ? "#2B5F86" : "#CFE3F5"); NodeService = B(dark ? "#8A5315" : "#FBE0C2");
            NodePart = B(dark ? "#3E6B4A" : "#D3EBD9");
        }

        public static Brush B(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
    }

    /// <summary>
    /// The node graph: systems on the left with a dot for the system and one per fitting type, fabrication services and parts
    /// on the right. Drag dot to dot to match. Wheel zooms, dragging the background moves the view, a click picks a wire and
    /// Delete or a right click takes it off. All matches live in the FcvGraph; this only draws and edits it.
    /// </summary>
    public sealed class FcvCanvas : Border
    {
        private sealed class Port
        {
            public string Node = "";
            public bool Out;
            public FcvSystem S;
            public FcvRow R;
            public FcvService V;
            public FcvButton B;
            public FrameworkElement Dot;
            public Ellipse Mark;
        }

        private sealed class Wire
        {
            public Port From, To;
            public Path Line, Hit;
        }

        private readonly FcvSkin _k;
        private readonly Canvas _world = new Canvas();
        private readonly Canvas _wires = new Canvas();
        private readonly Canvas _nodes = new Canvas();
        private readonly MatrixTransform _view = new MatrixTransform();
        private readonly Dictionary<string, Border> _node = new Dictionary<string, Border>();
        private readonly List<Port> _ports = new List<Port>();
        private readonly List<Wire> _wire = new List<Wire>();
        private readonly TextBlock _empty;
        private readonly Path _loose;
        private readonly DrawingBrush _dots;

        private Wire _picked;
        private Port _dragPort;
        private string _dragNode;
        private Point _grab;
        private bool _pan;
        private double _nodeX, _nodeY;

        public FcvGraph Graph = new FcvGraph();
        /// <summary>The worst preflight result of each system, drawn as the bar on its node.</summary>
        public readonly Dictionary<string, FcvLevel> Flags = new Dictionary<string, FcvLevel>();
        public bool Checked;
        public Func<FcvSystem, string> ClassText = s => "";
        public event Action Changed;
        public event Action<string> Message;
        public event Action<List<FcvButton>> NeedImages;
        public event Action<List<long>> ShowIds;

        public FcvCanvas(FcvSkin skin)
        {
            _k = skin;
            ClipToBounds = true;
            Focusable = true;
            FocusVisualStyle = null;
            _dots = new DrawingBrush(new GeometryDrawing(skin.Grid, null, new EllipseGeometry(new Point(1.5, 1.5), 1.5, 1.5)))
            {
                TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, ViewboxUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 24, 24), Viewbox = new Rect(0, 0, 24, 24), Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
            };
            _world.RenderTransform = _view;
            _loose = new Path { Stroke = skin.Accent, StrokeThickness = 2.5, StrokeDashArray = new DoubleCollection { 4, 3 }, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            _world.Children.Add(_wires);
            _world.Children.Add(_nodes);
            _world.Children.Add(_loose);
            _empty = new TextBlock
            {
                Foreground = skin.Sub, FontSize = 14, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, IsHitTestVisible = false,
            };
            var host = new Grid { Background = skin.Canvas };
            host.Children.Add(new Border { Background = _dots, IsHitTestVisible = false });
            host.Children.Add(_world);
            host.Children.Add(_empty);
            Child = host;
            AllowDrop = true;
            Drop += OnDrop;
            MouseWheel += OnWheel;
            MouseDown += OnDown;
            MouseMove += OnMove;
            MouseUp += OnUp;
            LostMouseCapture += (s, e) => EndDrag();
            KeyDown += (s, e) =>
            {
                if ((e.Key == Key.Delete || e.Key == Key.Back) && _picked != null) { Cut(_picked); e.Handled = true; }
            };
        }

        public void SayEmpty(string text) { _empty.Text = text; }

        // ------------------------------------------------------------------ drawing

        /// <summary>Draws everything again from the graph. Nodes with no place yet are arranged.</summary>
        public void Build()
        {
            _nodes.Children.Clear();
            _wires.Children.Clear();
            _node.Clear();
            _ports.Clear();
            _wire.Clear();
            _picked = null;
            FcvGraph g = Graph;
            _empty.Visibility = g.Model.Systems.Count == 0 && g.ShownServices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (FcvSystem s in g.Model.Systems) AddNode("s:" + s.Key, SystemNode(s));
            foreach (FcvService v in g.Model.Services.Where(v => g.ShownServices.Contains(v.Id))) AddNode("v:" + v.Id, ServiceNode(v));
            var want = new List<FcvButton>();
            foreach (FcvButton b in g.ShownButtons.Select(g.Button).Where(b => b != null))
            {
                AddNode("b:" + b.Key, PartNode(b));
                if (b.Png == null && !b.ImageAsked) { b.ImageAsked = true; want.Add(b); }
            }
            List<string> lost = _node.Keys.Where(k => !g.Positions.ContainsKey(k)).ToList();
            if (lost.Count == _node.Count) Arrange(false);
            else foreach (string k in lost) PlaceFree(k);
            foreach (string k in _node.Keys) Move(k);
            _world.UpdateLayout();
            foreach (FcvSystem s in g.Model.Systems)
            {
                FcvService v = g.ServiceOf(s);
                if (v != null) AddWire(s, null, _ports.FirstOrDefault(p => p.V != null && p.V.Id == v.Id));
                foreach (FcvRow r in s.Rows)
                    foreach (FcvButton b in g.ButtonsOf(s, r)) AddWire(s, r, _ports.FirstOrDefault(p => p.B != null && p.B.Key == b.Key));
            }
            foreach (Port p in _ports) Paint(p);
            if (want.Count > 0 && NeedImages != null) NeedImages(want);
        }

        private void AddNode(string key, Border node)
        {
            _node[key] = node;
            _nodes.Children.Add(node);
            node.Tag = key;
            node.MouseLeftButtonDown += (s, e) =>
            {
                if (e.Handled) return;
                Focus();
                _dragNode = key;
                _grab = e.GetPosition(_world);
                double[] at = Graph.Positions[key];
                _nodeX = at[0];
                _nodeY = at[1];
                Panel.SetZIndex(node, _nodes.Children.Cast<UIElement>().Max(x => Panel.GetZIndex(x)) + 1);
                CaptureMouse();
                e.Handled = true;
            };
        }

        private void Move(string key)
        {
            double[] at = Graph.Positions[key];
            Canvas.SetLeft(_node[key], at[0]);
            Canvas.SetTop(_node[key], at[1]);
        }

        private Border Shell(Brush head, UIElement header, UIElement body, double width, Brush bar)
        {
            var stack = new StackPanel();
            stack.Children.Add(new Border { Background = head, CornerRadius = new CornerRadius(5, 5, body == null ? 5 : 0, body == null ? 5 : 0), Child = header, Padding = new Thickness(10, 6, 2, 6) });
            if (body != null) stack.Children.Add(body);
            var outer = new Border
            {
                Width = width, Background = _k.Card, BorderBrush = bar ?? _k.Line, BorderThickness = new Thickness(bar == null ? 1 : 2), CornerRadius = new CornerRadius(6), Child = stack, Cursor = Cursors.SizeAll,
            };
            return outer;
        }

        private TextBlock T(string text, Brush brush = null, double size = 12, bool bold = false)
        {
            return new TextBlock
            {
                Text = text, Foreground = brush ?? _k.Text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            };
        }

        private Port Dot(string node, bool isOut)
        {
            var mark = new Ellipse { Width = 12, Height = 12, StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var hit = new Grid { Width = 24, Height = 24, Background = Brushes.Transparent, Cursor = Cursors.Cross, VerticalAlignment = VerticalAlignment.Center };
            hit.Children.Add(mark);
            var p = new Port { Node = node, Out = isOut, Dot = hit, Mark = mark };
            _ports.Add(p);
            hit.MouseLeftButtonDown += (s, e) =>
            {
                Focus();
                _dragPort = p;
                _loose.Visibility = Visibility.Visible;
                Point a = Centre(p);
                _loose.Data = Curve(a, a, p.Out);
                CaptureMouse();
                e.Handled = true;
            };
            return p;
        }

        private void Paint(Port p)
        {
            bool wired = _wire.Any(w => w.From == p || w.To == p);
            Brush c = p.V != null || p.R == null && p.B == null ? _k.Warn : _k.Good;
            p.Mark.Stroke = c;
            p.Mark.Fill = wired ? c : _k.Card;
        }

        private static DockPanel Row(UIElement left, UIElement middle, UIElement right)
        {
            var d = new DockPanel { LastChildFill = true };
            if (left != null) { DockPanel.SetDock(left, Dock.Left); d.Children.Add(left); }
            if (right != null) { DockPanel.SetDock(right, Dock.Right); d.Children.Add(right); }
            if (middle != null) d.Children.Add(middle);
            return d;
        }

        private Border SystemNode(FcvSystem s)
        {
            string key = "s:" + s.Key;
            bool on = !Graph.SystemOff.Contains(s.Key);
            Port port = Dot(key, true);
            port.S = s;
            var tick = new CheckBox { IsChecked = on, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Untick to leave this system out of the conversion", Cursor = Cursors.Arrow };
            tick.Click += (o, e) =>
            {
                if (tick.IsChecked == true) Graph.SystemOff.Remove(s.Key); else Graph.SystemOff.Add(s.Key);
                Edited(true);
            };
            var title = new StackPanel();
            title.Children.Add(T(s.Name, null, 13, true));
            string facts = s.Elements.Count + (s.Pipe ? " pipe" : " duct") + " elements" + (s.MaxVelocity > 0 ? ", " + FcvText.F(s.MaxVelocity) + " m/s" : "") + (s.PressurePa != 0 ? ", " + FcvText.F(Math.Abs(s.PressurePa), "0") + " Pa" : "");
            title.Children.Add(T(facts, _k.Sub, 11));
            var body = new StackPanel { Margin = new Thickness(0, 4, 0, 4), Opacity = on ? 1 : 0.45 };
            if (!s.Pipe)
            {
                var pick = new ComboBox { Width = 120, FontSize = 11, Cursor = Cursors.Arrow, ToolTip = "The DW/144 pressure class this system is checked against" };
                string cls;
                Graph.SystemClass.TryGetValue(s.Key, out cls);
                pick.Items.Add("Work out" + ClassText(s));
                foreach (string c in new[] { "Class A (low)", "Class B (medium)", "Class C (high)" }) pick.Items.Add(c);
                pick.SelectedIndex = cls == "A" ? 1 : cls == "B" ? 2 : cls == "C" ? 3 : 0;
                pick.SelectionChanged += (o, e) =>
                {
                    if (pick.SelectedIndex <= 0) Graph.SystemClass.Remove(s.Key); else Graph.SystemClass[s.Key] = "ABC".Substring(pick.SelectedIndex - 1, 1);
                    Edited(false);
                };
                DockPanel line = Row(null, T("DW/144 class", _k.Sub, 11), pick);
                line.Margin = new Thickness(10, 0, 24, 4);
                body.Children.Add(line);
            }
            foreach (FcvRow r in s.Rows)
            {
                Port rp = Dot(key, true);
                rp.S = s;
                rp.R = r;
                if (r.Kind == FcvKind.Flex) { _ports.Remove(rp); rp.Dot.Visibility = Visibility.Hidden; }
                var words = new StackPanel();
                words.Children.Add(T(FcvText.Kind(r.Kind) + (r.Shape == FcvShape.Any ? "" : ", " + FcvText.Shape(r.Shape)), null, 12));
                words.Children.Add(T(r.Label, _k.Sub, 10.5));
                int parts = Graph.ButtonsOf(s, r).Count;
                string state = parts > 0 ? "" : r.Kind == FcvKind.Flex ? "stays" : r.Inline ? "stays a family" : "Revit picks";
                var right = new StackPanel { Orientation = Orientation.Horizontal };
                right.Children.Add(T(state, _k.Sub, 10.5));
                TextBlock count = T("x" + r.Count, null, 11.5, true);
                count.Margin = new Thickness(8, 0, 2, 0);
                right.Children.Add(count);
                right.Children.Add(rp.Dot);
                var line = new Border { Child = Row(null, words, right), Padding = new Thickness(10, 2, 2, 2), Background = Brushes.Transparent, ToolTip = r.Label + "\n" + r.Count + " in this system. Double-click to show them in Revit." };
                FcvRow row = r;
                line.MouseLeftButtonDown += (o, e) =>
                {
                    if (e.ClickCount != 2 || ShowIds == null) return;
                    ShowIds(s.Elements.Where(x => x.FamilyKey == row.FamilyKey).Select(x => x.Id).ToList());
                    e.Handled = true;
                };
                body.Children.Add(line);
            }
            FcvLevel flag;
            Brush bar = !Checked || !on ? null : !Flags.TryGetValue(s.Key, out flag) || flag == FcvLevel.Info ? _k.Good : flag == FcvLevel.Blocker ? _k.Bad : _k.Warn;
            return Shell(_k.NodeSystem, Row(tick, title, port.Dot), body, 350, bar);
        }

        private UIElement Close(Action off, string tip)
        {
            var x = new Border { Child = T("\u2715", _k.Sub, 11), Padding = new Thickness(6, 2, 8, 2), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = tip };
            x.MouseLeftButtonDown += (s, e) => { e.Handled = true; off(); };
            return x;
        }

        private Border ServiceNode(FcvService v)
        {
            string key = "v:" + v.Id;
            Port port = Dot(key, false);
            port.V = v;
            var words = new StackPanel { Margin = new Thickness(2, 0, 0, 0) };
            words.Children.Add(T(v.Name, null, 13, true));
            words.Children.Add(T("Fabrication service, " + v.Buttons.Count + " parts", _k.Sub, 11));
            Border node = Shell(_k.NodeService, Row(port.Dot, words, Close(() =>
            {
                foreach (string s in Graph.SystemService.Where(x => x.Value == v.Id).Select(x => x.Key).ToList()) Graph.SystemService.Remove(s);
                Graph.ShownServices.Remove(v.Id);
                Edited(true);
            }, "Take this service off the canvas")), null, 280, null);
            ((Border)((StackPanel)node.Child).Children[0]).Padding = new Thickness(2, 6, 0, 6);
            node.ToolTip = v.Name;
            return node;
        }

        private Border PartNode(FcvButton b)
        {
            string key = "b:" + b.Key;
            Port port = Dot(key, false);
            port.B = b;
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(port.Dot);
            left.Children.Add(new Border { Width = 38, Height = 38, Background = Brushes.White, CornerRadius = new CornerRadius(3), Margin = new Thickness(0, 0, 8, 0), Child = new Image { Source = Picture(b.Png), Margin = new Thickness(2) } });
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(T(b.Name, null, 12.5, true));
            words.Children.Add(T((b.Kind == FcvKind.Other ? "Part" : FcvText.Kind(b.Kind)) + (b.Shape == FcvShape.Any ? "" : ", " + FcvText.Shape(b.Shape)), _k.Text, 11));
            words.Children.Add(T(b.ServiceName, _k.Sub, 10.5));
            Border node = Shell(_k.NodePart, Row(left, words, Close(() =>
            {
                foreach (string r in Graph.RowButtons.Keys.ToList()) Graph.Unwire(r, b.Key);
                Graph.ShownButtons.Remove(b.Key);
                Edited(true);
            }, "Take this part off the canvas")), null, 300, null);
            ((Border)((StackPanel)node.Child).Children[0]).Padding = new Thickness(2, 5, 0, 5);
            node.ToolTip = b.Name + "\n" + b.ServiceName + " > " + b.PaletteName;
            return node;
        }

        public static ImageSource Picture(byte[] png)
        {
            if (png == null) return null;
            try
            {
                var img = new BitmapImage();
                img.BeginInit();
                img.StreamSource = new MemoryStream(png);
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.EndInit();
                img.Freeze();
                return img;
            }
            catch (Exception) { return null; }
        }

        // ------------------------------------------------------------------ wires

        private Point Centre(Port p)
        {
            return p.Dot.TransformToAncestor(_world).Transform(new Point(12, 12));
        }

        private static Geometry Curve(Point a, Point b, bool fromOut)
        {
            double pull = Math.Max(50, Math.Abs(b.X - a.X) / 2) * (fromOut ? 1 : -1);
            var g = new PathGeometry();
            var f = new PathFigure { StartPoint = a };
            f.Segments.Add(new BezierSegment(new Point(a.X + pull, a.Y), new Point(b.X - pull, b.Y), b, true));
            g.Figures.Add(f);
            return g;
        }

        private void AddWire(FcvSystem s, FcvRow r, Port to)
        {
            Port from = _ports.FirstOrDefault(p => p.S == s && p.R == r);
            if (from == null || to == null) return;
            var w = new Wire
            {
                From = from, To = to,
                Line = new Path { Stroke = r == null ? _k.Warn : _k.Good, StrokeThickness = r == null ? 3 : 2, IsHitTestVisible = false, Opacity = 0.9 },
                Hit = new Path { Stroke = Brushes.Transparent, StrokeThickness = 14, Cursor = Cursors.Hand, ToolTip = "Click, then Delete to remove this match (or right-click it)" },
            };
            w.Hit.MouseLeftButtonDown += (o, e) => { Focus(); Pick(w); e.Handled = true; };
            w.Hit.MouseRightButtonDown += (o, e) => { e.Handled = true; Cut(w); };
            _wires.Children.Add(w.Line);
            _wires.Children.Add(w.Hit);
            _wire.Add(w);
            Lay(w);
        }

        private static readonly double Thin = 2;

        private void Pick(Wire w)
        {
            if (_picked != null) { _picked.Line.Stroke = _picked.From.R == null ? _k.Warn : _k.Good; _picked.Line.StrokeThickness = _picked.From.R == null ? 3 : Thin; }
            _picked = w;
            if (w == null) return;
            w.Line.Stroke = _k.Accent;
            w.Line.StrokeThickness = 4;
            Say("Press Delete to remove this match.");
        }

        private void Lay(Wire w)
        {
            w.Line.Data = w.Hit.Data = Curve(Centre(w.From), Centre(w.To), true);
        }

        private void Cut(Wire w)
        {
            if (w.To.V != null) Graph.SystemService.Remove(w.From.S.Key);
            else Graph.Unwire(w.From.S.RowKey(w.From.R), w.To.B.Key);
            Edited(true);
        }

        /// <summary>Why two dots cannot be joined, or empty when they can.</summary>
        private static string Refuse(Port a, Port b)
        {
            Port from = a.Out ? a : b, to = a.Out ? b : a;
            if (from.Out == to.Out) return "Join a dot on a system to a dot on a service or part.";
            if (from.R == null && to.B != null) return "A whole system goes to a service (orange). Use a fitting's own dot for a part.";
            if (from.R != null && to.V != null) return "A fitting goes to a part (green). Use the system's top dot for a service.";
            if (to.V != null && !(from.S.Pipe ? to.V.Pipe : to.V.Duct)) return "'" + to.V.Name + "' has no " + (from.S.Pipe ? "pipe" : "duct") + " parts.";
            return "";
        }

        private void Join(Port a, Port b)
        {
            string no = Refuse(a, b);
            if (no.Length > 0) { Say(no); return; }
            Port from = a.Out ? a : b, to = a.Out ? b : a;
            if (to.V != null) Graph.SystemService[from.S.Key] = to.V.Id;
            else Graph.Wire(from.S, from.R, to.B);
            Edited(true);
            if (to.V != null) Say("'" + from.S.Name + "' will convert with '" + to.V.Name + "'.");
            else if (!from.R.Inline)
                Say("Every " + FcvText.Shape(to.B.Shape) + " " + FcvText.Kind(from.R.Kind).ToLowerInvariant() + " in '" + from.S.Name + "' may now only become the parts it is joined to.");
        }

        // ------------------------------------------------------------------ mouse

        private void OnDown(object sender, MouseButtonEventArgs e)
        {
            Focus();
            if (e.ChangedButton == MouseButton.Right && e.Handled) return;
            Pick(null);
            _pan = true;
            _grab = e.GetPosition(this);
            CaptureMouse();
            Cursor = Cursors.ScrollAll;
        }

        private void OnMove(object sender, MouseEventArgs e)
        {
            if (_dragPort != null) _loose.Data = Curve(Centre(_dragPort), e.GetPosition(_world), _dragPort.Out);
            else if (_dragNode != null)
            {
                Point p = e.GetPosition(_world);
                Graph.Positions[_dragNode] = new[] { _nodeX + p.X - _grab.X, _nodeY + p.Y - _grab.Y };
                Move(_dragNode);
                _world.UpdateLayout();
                foreach (Wire w in _wire.Where(w => w.From.Node == _dragNode || w.To.Node == _dragNode)) Lay(w);
            }
            else if (_pan)
            {
                Point p = e.GetPosition(this);
                Matrix m = _view.Matrix;
                m.Translate(p.X - _grab.X, p.Y - _grab.Y);
                _grab = p;
                Look(m);
            }
        }

        private void OnUp(object sender, MouseButtonEventArgs e)
        {
            Port from = _dragPort;
            bool moved = _dragNode != null;
            Point at = e.GetPosition(_world);
            ReleaseMouseCapture();
            EndDrag();
            if (from != null)
            {
                Port to = Nearest(from, at);
                if (to != null) Join(from, to);
            }
            else if (moved && Changed != null) Changed();
        }

        /// <summary>The dot dropped on: the nearest one within reach, else the only dot of the service or part under the mouse.</summary>
        private Port Nearest(Port from, Point at)
        {
            Port near = _ports.Where(p => p != from && p.Node != from.Node).OrderBy(p => (Centre(p) - at).Length).FirstOrDefault();
            if (near != null && (Centre(near) - at).Length < 26) return near;
            foreach (var n in _node)
            {
                double[] o = Graph.Positions[n.Key];
                if (n.Key == from.Node || !new Rect(o[0], o[1], n.Value.ActualWidth, n.Value.ActualHeight).Contains(at)) continue;
                List<Port> own = _ports.Where(p => p.Node == n.Key).ToList();
                if (own.Count == 1) return own[0];
            }
            return null;
        }

        private void EndDrag()
        {
            _dragPort = null;
            _dragNode = null;
            _pan = false;
            _loose.Visibility = Visibility.Collapsed;
            Cursor = null;
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            double f = e.Delta > 0 ? 1.12 : 1 / 1.12;
            Matrix m = _view.Matrix;
            if (m.M11 * f < 0.15 || m.M11 * f > 2.5) return;
            Point p = e.GetPosition(this);
            m.ScaleAt(f, f, p.X, p.Y);
            Look(m);
            e.Handled = true;
        }

        private void Look(Matrix m)
        {
            _view.Matrix = m;
            double s = 24 * m.M11;
            while (s < 14) s *= 2;
            _dots.Viewport = new Rect(m.OffsetX % s, m.OffsetY % s, s, s);
        }

        private void OnDrop(object sender, DragEventArgs e)
        {
            object o = e.Data.GetData("RevoBIM.FabConvert");
            if (o == null) return;
            Point at = e.GetPosition(_world);
            Add(o, at);
        }

        /// <summary>Puts a service or a part from the list on the canvas, at a point or in the first free place.</summary>
        public void Add(object o, Point? at)
        {
            var v = o as FcvService;
            var b = o as FcvButton;
            if (v == null && b == null) return;
            string key = v != null ? "v:" + v.Id : "b:" + b.Key;
            bool there = _node.ContainsKey(key);
            if (v != null) Graph.ShownServices.Add(v.Id); else Graph.ShownButtons.Add(b.Key);
            if (at.HasValue) Graph.Positions[key] = new[] { at.Value.X - 20, at.Value.Y - 20 };
            else if (!there) Graph.Positions.Remove(key);
            Edited(true);
            Say(there ? "It is already on the canvas." : "Now drag from a " + (v != null ? "system's top dot" : "fitting's dot") + " to it.");
        }

        private void Edited(bool rebuild)
        {
            Checked = false;
            if (rebuild) Build();
            if (Changed != null) Changed();
        }

        private void Say(string text) { if (Message != null) Message(text); }

        // ------------------------------------------------------------------ layout

        private double HeightOf(string key)
        {
            Border n = _node[key];
            n.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return n.DesiredSize.Height;
        }

        private void PlaceFree(string key)
        {
            char c = key[0];
            double x = c == 's' ? 40 : c == 'v' ? 560 : 960, y = 40;
            foreach (string k in _node.Keys.Where(k => k != key && k[0] == c && Graph.Positions.ContainsKey(k)))
                y = Math.Max(y, Graph.Positions[k][1] + HeightOf(k) + 18);
            Graph.Positions[key] = new[] { x, y };
        }

        /// <summary>Lines the nodes up in three columns: systems, services, then parts beside the fittings joined to them.</summary>
        public void Arrange(bool redraw = true)
        {
            var g = Graph;
            double y = 40;
            var middle = new Dictionary<string, double>();
            var rowAt = new Dictionary<string, double>();
            foreach (FcvSystem s in g.Model.Systems)
            {
                string k = "s:" + s.Key;
                if (!_node.ContainsKey(k)) continue;
                double h = HeightOf(k);
                g.Positions[k] = new[] { 40.0, y };
                middle[s.Key] = y;
                for (int i = 0; i < s.Rows.Count; i++) rowAt[s.RowKey(s.Rows[i])] = y + (s.Pipe ? 50 : 80) + i * 36;
                y += h + 30;
            }
            y = 40;
            foreach (FcvService v in g.Model.Services.Where(v => g.ShownServices.Contains(v.Id))
                         .OrderBy(v => g.SystemService.Where(x => x.Value == v.Id && middle.ContainsKey(x.Key)).Select(x => middle[x.Key]).DefaultIfEmpty(1e6).Average()))
            {
                string k = "v:" + v.Id;
                if (!_node.ContainsKey(k)) continue;
                double want = g.SystemService.Where(x => x.Value == v.Id && middle.ContainsKey(x.Key)).Select(x => middle[x.Key]).DefaultIfEmpty(y).Min();
                y = Math.Max(y, want);
                g.Positions[k] = new[] { 560.0, y };
                y += HeightOf(k) + 18;
            }
            y = 40;
            Func<string, double> at = b => g.RowButtons.Where(r => r.Value.Contains(b) && rowAt.ContainsKey(r.Key)).Select(r => rowAt[r.Key]).DefaultIfEmpty(1e6).Average();
            foreach (string b in g.ShownButtons.Where(b => _node.ContainsKey("b:" + b)).OrderBy(at))
            {
                double want = at(b);
                if (want < 1e6) y = Math.Max(y, want - 20);
                g.Positions["b:" + b] = new[] { 960.0, y };
                y += HeightOf("b:" + b) + 12;
            }
            if (!redraw) return;
            Build();
            if (Changed != null) Changed();
        }

        /// <summary>Zooms so every node is in sight, never larger than life.</summary>
        public void Fit()
        {
            if (_node.Count == 0 || ActualWidth < 10) { Look(Matrix.Identity); return; }
            Rect all = Rect.Empty;
            foreach (string k in _node.Keys) all.Union(new Rect(Graph.Positions[k][0], Graph.Positions[k][1], _node[k].Width, HeightOf(k)));
            double f = Math.Min(1, Math.Min((ActualWidth - 40) / all.Width, (ActualHeight - 40) / all.Height));
            f = Math.Max(0.75, f);     // a long list of systems is better scrolled than unreadable
            var m = new Matrix();
            m.Scale(f, f);
            m.Translate(20 - all.X * f, 20 - all.Y * f);
            Look(m);
        }
    }
}
