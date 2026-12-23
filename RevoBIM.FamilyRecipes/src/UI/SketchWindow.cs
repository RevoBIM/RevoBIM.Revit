using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.FamilyRecipes.Core;

namespace RevoBIM.FamilyRecipes.UI
{
    /// <summary>A small version of Revit's annotation family editor. Closes with Saved true when the symbol is to be kept.</summary>
    public sealed class SketchWindow
    {
        public Window Window { get; private set; }
        public SketchCanvas Canvas { get; private set; }
        public bool Saved { get; private set; }

        readonly SymbolSketch _s; readonly Settings _settings; readonly string _start; readonly Chrome _chrome;
        readonly Func<List<Attachment>> _files; readonly Func<string, string> _pathOf; readonly Func<string, Attachment> _attach;
        readonly Dictionary<Tool, ToggleButton> _tools = new Dictionary<Tool, ToggleButton>(); readonly StackPanel _item, _under, _symbol, _look; readonly TextBlock _hint; readonly string _advice; string _loaded;
        ComboBox _style; Button _undo, _redo; bool _building; bool _asked;

        /// <param name="files">Files already in the Symbols and Family Basis columns that can go underneath.</param>
        /// <param name="attach">Attaches a file from disk to the family and returns it.</param>
        public SketchWindow(SymbolSketch sketch, Settings settings, Func<List<Attachment>> files, Func<string, string> pathOf, Func<string, Attachment> attach, string advice = "")
        {
            _advice = advice ?? "";
            _s = sketch; _settings = settings; _files = files; _pathOf = pathOf; _attach = attach; _start = sketch.ToJson();
            Window = Ui.Load<Window>("SketchWindow.xaml");
            _chrome = new Chrome(Window, Window.Get<Border>("Header"), Window.Get<StackPanel>("HeaderRight"), settings, true);
            _item = Window.Get<StackPanel>("ItemPanel"); _under = Window.Get<StackPanel>("UnderPanel"); _symbol = Window.Get<StackPanel>("SymbolPanel"); _look = Window.Get<StackPanel>("StylePanel"); _hint = Window.Get<TextBlock>("HintText");
            Canvas = new SketchCanvas(sketch); Window.Get<Border>("CanvasHost").Child = Canvas;
            Canvas.Hint += t => { _hint.Text = t; _hint.SetResourceReference(TextBlock.ForegroundProperty, "MutedFill"); };
            Canvas.Moved += () => Window.Get<TextBlock>("WhereText").Text = Canvas.Where;
            Canvas.SelectionChanged += ShowItem; Canvas.ToolChanged += () => { foreach (var t in _tools) t.Value.IsChecked = t.Key == Canvas.Tool; ShowItem(); };
            Canvas.Changed += () => { _undo.IsEnabled = Canvas.CanUndo; _redo.IsEnabled = Canvas.CanRedo; };
            Canvas.ScalePicked += ScaleBy; Canvas.TracePicked += b => Trace(b).Fire("trace");
            Canvas.TextPlaced += t => Window.Dispatcher.BeginInvoke(new Action(() => { var first = Find<TextBox>(_item).FirstOrDefault(); if (first != null) { first.Focus(); first.SelectAll(); } }), System.Windows.Threading.DispatcherPriority.Input);
            Canvas.Restored += () => { FillStyles(); ShowLook(); ShowSymbol(); if (_s.Underlay == null) Canvas.SetUnder(null); else if (_s.Underlay.File + _s.Underlay.Page != _loaded || Canvas.Under == null) LoadUnder(false).Fire("underlay"); ShowUnder(); };
            BuildTools(); BuildTop(); ShowItem(); ShowLook(); ShowUnder(); ShowSymbol();
            Action repaint = () => Canvas.InvalidateVisual(); Theme.Changed += repaint; Window.Closed += (s, e) => Theme.Changed -= repaint;
            Window.Get<Button>("CancelButton").Click += (s, e) => Window.Close();
            Window.Get<Button>("SaveButton").Click += (s, e) => Save();
            Window.Closing += (s, e) =>
            {
                if (Saved || _asked || _s.ToJson() == _start) return;
                if (Prompt.Show(Window, _settings, "Discard sketch", "Close without keeping this symbol?", "Keep drawing", "Discard") != 1) e.Cancel = true; else _asked = true;
            };
            Window.PreviewKeyDown += (s, e) =>
            {
                if (_chrome.Parked || Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is ComboBoxItem) return;
                if (Shortcut(e.Key) || Canvas.Press(e.Key, Keyboard.Modifiers)) e.Handled = true;
            };
            Window.Loaded += (s, e) => { Canvas.Focus(); Canvas.Tool = _s.Items.Count == 0 ? Tool.Line : Tool.Modify; if (_s.Underlay != null) LoadUnder(false).Fire("underlay"); };
        }

        static IEnumerable<T> Find<T>(DependencyObject o) where T : DependencyObject
        { foreach (var c in LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>()) { if (c is T) yield return (T)c; foreach (var d in Find<T>(c)) yield return d; } }

        void Warn(string text) { _hint.Text = text; _hint.SetResourceReference(TextBlock.ForegroundProperty, "OrangeFill"); }

        public bool Save()
        {
            Keyboard.ClearFocus(); var wrong = _s.Problem(); if (wrong != null) { Warn(wrong); return false; }
            Saved = true; Window.Close(); return true;
        }

        // ---- two letter shortcuts, as in Revit ----

        Key _first; DateTime _when;
        bool Shortcut(Key k)
        {
            if (Keyboard.Modifiers != ModifierKeys.None || k < Key.A || k > Key.Z) return false;
            if ((DateTime.UtcNow - _when).TotalSeconds > 1.2) _first = Key.None;
            var pair = _first.ToString() + k; _first = k; _when = DateTime.UtcNow;
            switch (pair)
            {
                case "MD": Canvas.Tool = Tool.Modify; break; case "LI": Canvas.Tool = Tool.Line; break; case "RP": if (_s.RealSize) Canvas.Tool = Tool.RefPlane; break; case "TX": Canvas.Tool = Tool.Text; break;
                case "DE": Canvas.Delete(); break; case "ZE": case "ZF": Canvas.Fit(); break; default: return true;
            }
            _first = Key.None; return true;
        }

        // ---- toolbars ----

        void BuildTools()
        {
            var panel = Window.Get<StackPanel>("ToolPanel");
            Action<Tool, string, string, string> tool = (t, name, icon, tip) =>
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal }; var g = Ui.Glyph(icon); g.Width = 18; g.Height = 18; g.Margin = new Thickness(0, 0, 9, 0); row.Children.Add(g);
                var label = new TextBlock { Text = name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center }; row.Children.Add(label);
                var b = new ToggleButton { Content = row, ToolTip = tip }; b.SetResourceReference(FrameworkElement.StyleProperty, "ToolStyle"); System.Windows.Automation.AutomationProperties.SetName(b, name);
                b.Click += (s, e) => { Canvas.Tool = t; Canvas.Focus(); }; _tools[t] = b; panel.Children.Add(b);
            };
            tool(Tool.Modify, "Modify", "M4,2 L4,15 L7.5,11.5 L10,17 L12,16 L9.6,10.8 L14,10.5 Z", "Select, move and edit (MD)");
            tool(Tool.Line, "Line", "M2,16 L16,2", "Joined lines (LI)");
            tool(Tool.Rectangle, "Rectangle", "M2,4 H16 V14 H2 Z", "Four lines, as in Revit");
            tool(Tool.Circle, "Circle", "M9,2 A7,7 0 1 1 8.9,2", "Centre and radius");
            tool(Tool.Arc, "Arc", "M2,14 A8,8 0 0 1 16,14", "Start, end, then a point on it");
            tool(Tool.Region, "Region", "M3,14 L6,3 L15,6 L13,15 Z M5,12 L9,4.2 M8,13.5 L12.5,5.4", "Filled or masking region");
            tool(Tool.Text, "Text", "M3,4 V3 H15 V4 M9,3 V16 M7,16 H11", "Fixed text (TX)");
            tool(Tool.Label, "Label", "M2,4 H12 L16,9 L12,14 H2 Z M5,7.5 H10 M5,10.5 H10", "Text that follows a parameter");
            tool(Tool.RefPlane, "Ref plane", "M9,2 V16 M4,9 H1 M3,7 L1,9 L3,11 M14,9 H17 M15,7 L17,9 L15,11", "A size that a parameter can stretch (RP). Not for generic annotations.");
        }

        Button Small(string text, string tip, Action act) { var b = Ui.Button(text, "QuietStyle", (s, e) => { act(); Canvas.Focus(); }, tip); return b; }

        void BuildTop()
        {
            var top = Window.Get<WrapPanel>("TopBar");
            _undo = Small("Undo", "Ctrl+Z", () => Canvas.Undo()); _redo = Small("Redo", "Ctrl+Y", () => Canvas.Redo()); _undo.IsEnabled = _redo.IsEnabled = false;
            _style = new ComboBox { Width = 158, Height = 28, Margin = new Thickness(6, 0, 10, 0), ToolTip = "Line style for what you draw next, or for what is selected" }; FillStyles();
            _style.SelectionChanged += (s, e) =>
            {
                if (_building || _style.SelectedItem == null) return; UseStyle(_s.LineStyles[_style.SelectedIndex].Name);
            };
            foreach (var b in new UIElement[] { _undo, _redo, Label("Line style", 10), _style, Small("Edit styles", "Colours, weights and patterns, and new line styles", () => { _lookOpen = !_lookOpen; ShowLook(); if (_lookOpen) Defer(() => _look.BringIntoView()); }),
                Small("Mirror left/right", "Move the selection to the other side of the upright reference line. Hold Ctrl to leave a copy.", () => Canvas.Mirror(true, Keyboard.Modifiers == ModifierKeys.Control)),
                Small("Mirror up/down", "Move the selection to the other side of the level reference line. Hold Ctrl to leave a copy.", () => Canvas.Mirror(false, Keyboard.Modifiers == ModifierKeys.Control)),
                Small("Turn 90", "Turn the selection (Space)", () => Canvas.Rotate(-90)), Small("Copy", "Ctrl+D", () => Canvas.Duplicate()), Small("Delete", "Delete", () => Canvas.Delete()), Small("Fit", "Zoom to fit (ZE), or double click the wheel", () => Canvas.Fit()) }) top.Children.Add(b);
            top.Children.Add(Tick("Grid", _s.ShowGrid, v => { _s.ShowGrid = v; Canvas.InvalidateVisual(); }, "Show the grid", 12));
            top.Children.Add(Tick("Snap", _s.SnapToGrid, v => { _s.SnapToGrid = v; }, "Snap to the grid. Ends, middles and centres always snap.", 12));
            top.Children.Add(Tick("Ref lines", _s.ShowReferences, v => { _s.ShowReferences = v; Canvas.InvalidateVisual(); }, "Show the lines through the insertion point", 12));
            var last = new StackPanel { Orientation = Orientation.Horizontal }; last.Children.Add(Label("Grid mm", 12)); top.Children.Add(last); var g = _grid = Number(_s.GridMm, 0.1, 10000, v => { _s.GridMm = v; Canvas.InvalidateVisual(); }); g.Width = 58; g.Height = 28; last.Children.Add(g);
        }

        static TextBlock Label(string text, double left) { var t = Ui.Text(text, "MutedFill", 12); t.Margin = new Thickness(left, 0, 6, 0); return t; }
        static CheckBox Tick(string text, bool on, Action<bool> set, string tip, double left)
        { var c = new CheckBox { Content = new TextBlock { Text = text, FontSize = 12.5 }, IsChecked = on, ToolTip = tip, Margin = new Thickness(left, 5, 0, 5), VerticalAlignment = VerticalAlignment.Center }; c.Click += (s, e) => set(c.IsChecked == true); return c; }

        TextBox Number(double value, double min, double max, Action<double> set)
        {
            var b = new TextBox { Text = N(value), Padding = new Thickness(7, 4, 7, 4) }; var good = value;
            Action take = () => { double v; if (double.TryParse(b.Text.Trim().Replace("mm", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= min && v <= max) { if (Math.Abs(v - good) > 1e-9) { good = v; set(v); } } else b.Text = N(good); };
            b.LostKeyboardFocus += (s, e) => take(); b.KeyDown += (s, e) => { if (e.Key == Key.Enter) { take(); b.SelectAll(); e.Handled = true; } };
            return b;
        }
        static string N(double d) { return d.ToString("0.####", CultureInfo.InvariantCulture); }

        // ---- panel helpers ----

        static void Heading(StackPanel p, string text, string brush)
        {
            var d = new DockPanel { Margin = new Thickness(0, 0, 0, 10) }; var bar = new Border { Width = 4, Height = 17, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 8, 0) }; bar.SetResourceReference(Border.BackgroundProperty, brush);
            var t = Ui.Text(text, "TextFill", 14); t.FontWeight = FontWeights.SemiBold; d.Children.Add(bar); d.Children.Add(t); p.Children.Add(d);
        }
        static void Row(StackPanel p, string label, FrameworkElement e, string tip = null)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 7), ToolTip = tip }; g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(98) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            var t = Ui.Text(label, "MutedFill", 12); t.Margin = new Thickness(0, 0, 6, 0); Grid.SetColumn(e, 1); g.Children.Add(t); g.Children.Add(e); p.Children.Add(g);
        }
        static void Wide(StackPanel p, string label, FrameworkElement e) { p.Children.Add(Ui.Text(label, "MutedFill", 12)); e.Margin = new Thickness(0, 4, 0, 9); p.Children.Add(e); }

        TextBox Words(string value, string hint, string key, Action<string> set, double height = 0)
        {
            var b = new TextBox { Text = value ?? "", Tag = hint, Padding = new Thickness(7, 4, 7, 4) }; if (height > 0) { b.Height = height; b.AcceptsReturn = true; b.TextWrapping = TextWrapping.Wrap; b.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }
            b.TextChanged += (s, e) => { Canvas.Before(key); set(b.Text); Canvas.After(); }; return b;
        }
        FrameworkElement Choice(string[] names, int on, Action<int> set)
        {
            var g = new UniformGrid { Rows = 1 }; var all = new List<ToggleButton>();
            for (var k = 0; k < names.Length; k++) { var n = k; var b = new ToggleButton { Content = new TextBlock { Text = names[k], FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center }, IsChecked = k == on, Margin = new Thickness(0, 0, 3, 0) }; b.SetResourceReference(FrameworkElement.StyleProperty, "ToolStyle"); b.Click += (s, e) => { foreach (var x in all) x.IsChecked = x == b; set(n); }; all.Add(b); g.Children.Add(b); }
            return g;
        }
        void Change(Action act) { Canvas.Before(); act(); Canvas.After(); }

        // ---- properties of what is selected ----

        void ShowItem()
        {
            _item.Children.Clear(); var sel = Canvas.Selection; _building = true;
            var styles = sel.Where(i => i.Drawn).Select(i => _s.StyleOf(i).Name).Distinct().ToList(); _style.SelectedIndex = styles.Count > 1 ? -1 : _s.LineStyles.FindIndex(l => l.Name == (styles.Count == 1 ? styles[0] : Canvas.LineStyleName)); _building = false; if (_lookOpen && _shownStyle != Current()) ShowLook();
            if (sel.Count == 0) { Heading(_item, "Properties", "BlueFill"); _item.Children.Add(Ui.Text(Canvas.Tool == Tool.Modify ? "Select something to see its settings." : "Settings appear here once it is drawn.", "MutedFill", 12.5)); return; }
            if (sel.Count > 1) { Heading(_item, sel.Count + " selected", "BlueFill"); var texts = sel.Where(i => i.IsText).ToList(); if (texts.Count > 0) TypeRows(texts); FollowRows(sel); return; }
            var it = sel[0];
            switch (it.Kind)
            {
                case ItemKind.Text: Heading(_item, "Text", "BlueFill"); Wide(_item, "Contents", Words(it.Text, "", "text" + it.Id, v => it.Text = v.Replace("\r", ""), 62)); TextRows(it); break;
                case ItemKind.Label: Heading(_item, "Label", "BlueFill"); LabelRows(it); TextRows(it); break;
                case ItemKind.Line: Heading(_item, "Line", "BlueFill"); Row(_item, "Length", Number(Geo.Dist(it.Points[0], it.Points[1]), 0.01, 1e6, v => Change(() => { var d = it.Points[1] - it.Points[0]; d.Normalize(); it.Points[1] = it.Points[0] + d * v; }))); break;
                case ItemKind.Circle: Heading(_item, "Circle", "BlueFill"); Row(_item, "Radius", Number(it.Radius, 0.01, 1e6, v => Change(() => it.Radius = v))); XY(it);
                    if (_s.RealSize) { Wide(_item, "Diameter parameter (optional)", Words(it.Parameter, "For example BIM_Spigot Diameter", "par" + it.Id, v => it.Parameter = v.Trim())); Row(_item, "Parameter is", Choice(new[] { "Type", "Instance" }, it.Instance ? 1 : 0, n => Change(() => it.Instance = n == 1))); } break;
                case ItemKind.Plane: Heading(_item, "Reference plane", "BlueFill"); PlaneRows(it); break;
                case ItemKind.Arc: Heading(_item, "Arc", "BlueFill"); Point c; double r; if (Geo.Circle(it.Points[0], it.Points[1], it.Points[2], out c, out r)) _item.Children.Add(Ui.Text("Radius " + N(Math.Round(r, 2)) + " mm. Drag the three squares to change it.", "MutedFill", 12.5)); break;
                case ItemKind.Filled: Heading(_item, "Region", "BlueFill"); Row(_item, "Type", Choice(new[] { "Solid fill", "Masking" }, it.Masking ? 1 : 0, n => { Change(() => it.Masking = n == 1); Defer(ShowItem); }), "A masking region hides the model behind the symbol"); if (!it.Masking) Row(_item, "Fill colour", ColourPicker.Make(it.Fill ?? "#000000", "Fill colour", v => Change(() => it.Fill = v))); break;
            }
            FollowRows(sel);
        }

        /// <summary>Lets an arrow, a label or a small shape ride along with an edge without being stretched itself.</summary>
        void FollowRows(List<SketchItem> items)
        {
            if (!_s.RealSize || (items = items.Where(i => i.Kind != ItemKind.Plane).ToList()).Count == 0) return;
            foreach (var up in new[] { true, false })
            {
                var upright = up; var planes = _s.Items.Where(i => i.Kind == ItemKind.Plane && i.Upright == upright).ToList(); if (planes.Count == 0) continue;
                var keys = new List<string> { null }; var names = new List<string> { "Its corners" };
                foreach (var p in planes)
                {
                    var n = string.IsNullOrWhiteSpace(p.Parameter) ? "Size " + N(Math.Round(Flex.Size(p), 1)) : p.Parameter; var positive = Flex.At(p) >= 0; string a = upright ? "right" : "top", b = upright ? "left" : "bottom";
                    keys.Add(p.Id + "+"); names.Add(n + ", " + (positive ? a : b)); if (p.BothSides) { keys.Add(p.Id + "-"); names.Add(n + ", " + (positive ? b : a)); }
                }
                var now = items.Select(i => { int side; var w = Flex.Follows(_s, i, upright, out side); return w == null ? null : w.Id + (side > 0 ? "+" : "-"); }).Distinct().ToList();
                var box = new ComboBox { Height = 28 }; foreach (var n in names) box.Items.Add(n); box.SelectedIndex = now.Count == 1 ? keys.IndexOf(now[0]) : -1;
                box.SelectionChanged += (s, e) => { if (box.SelectedIndex < 0) return; var k = keys[box.SelectedIndex]; Change(() => { foreach (var i in items) if (upright) i.FollowX = k; else i.FollowY = k; }); };
                Row(_item, upright ? "Follows L/R" : "Follows up/down", box, "Its corners: each corner moves only if it sits on a reference plane. Or pick an edge, and the whole item moves with it and keeps its shape.");
            }
        }

        void PlaneRows(SketchItem it)
        {
            Wide(_item, "Parameter", Words(it.Parameter, "For example BIM_Length", "par" + it.Id, v => it.Parameter = v.Trim()));
            Wide(_item, "What it is for (Claude reads this)", Words(it.Description, "For example: overall length of the unit", "des" + it.Id, v => it.Description = v, 50));
            Row(_item, "Size now (mm)", Number(Math.Round(Flex.Size(it), 4), 0.1, 1e6, v => { Change(() => Flex.To(_s, it, v)); Defer(() => { Canvas.Fit(); ShowItem(); _hint.Text = "Stretched. Ctrl+Z puts it back."; }); }), "Type another size to see the symbol stretch");
            Row(_item, "Measured", Choice(new[] { "Both sides", "One side" }, it.BothSides ? 0 : 1, n => { Change(() => it.BothSides = n == 0); Defer(ShowItem); }), "Both sides: the whole width across the centre, moving equally each way. One side: from the centre line to this plane.");
            Row(_item, "Parameter is", Choice(new[] { "Type", "Instance" }, it.Instance ? 1 : 0, n => Change(() => it.Instance = n == 1)));
            var loose = Flex.Loose(_s, it.Upright); var t = Ui.Text(loose.Count == 0 ? "Everything drawn sits on a plane or the middle line." : loose.Count + (loose.Count == 1 ? " item has" : " items have") + " a corner that is not on a plane, so that corner will stay where it is. Select them and set Follows to move each as one piece.", loose.Count == 0 ? "MutedFill" : "OrangeFill", 12.5); t.TextWrapping = TextWrapping.Wrap; _item.Children.Add(t);
            if (loose.Count > 0) { var b = Ui.Button("Select them", "ButtonStyle", (s, e) => { Canvas.Select(loose); Canvas.Focus(); }); b.Height = 28; b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 8, 0, 0); _item.Children.Add(b); }
        }

        // ---- line styles, which become object styles in Revit ----

        static bool _lookOpen; LineStyle _shownStyle; TextBox _grid;
        LineStyle Current() { var one = Canvas.Selection.Where(i => i.Drawn).Select(i => _s.StyleOf(i)).Distinct().ToList(); return one.Count == 1 ? one[0] : _s.StyleNamed(Canvas.LineStyleName) ?? _s.LineStyles[0]; }

        void FillStyles()
        {
            var was = _building; _building = true; _style.Items.Clear(); foreach (var l in _s.LineStyles) _style.Items.Add(_s.Shown(l));
            _style.SelectedIndex = _s.LineStyles.IndexOf(Current()); _building = was;
        }

        /// <summary>Gives the selection a style. With nothing selected, it is used for what is drawn next.</summary>
        public void UseStyle(string name)
        {
            var picked = Canvas.Selection.Where(i => i.Drawn).ToList(); if (picked.Count > 0) { Canvas.Before(); foreach (var i in picked) i.Style = name; Canvas.After(); } else Canvas.LineStyleName = name;
            FillStyles(); ShowLook();
        }

        /// <summary>Adds a copy of the current style and uses it.</summary>
        public LineStyle NewStyle()
        {
            var from = Current(); var l = from.Invisible ? new LineStyle() : from.Copy(); var n = 1; do l.Name = "Line style " + n++; while (_s.StyleNamed(l.Name) != null);
            Canvas.Before(); _s.LineStyles.Insert(_s.LineStyles.Count(x => !x.Invisible), l); foreach (var i in Canvas.Selection.Where(i => i.Drawn)) i.Style = l.Name; Canvas.LineStyleName = l.Name; Canvas.After(); FillStyles(); ShowLook(); return l;
        }

        void ShowLook()
        {
            _look.Children.Clear(); _look.Visibility = _lookOpen ? Visibility.Visible : Visibility.Collapsed; if (!_lookOpen) { _shownStyle = null; return; }
            var l = _shownStyle = Current(); Heading(_look, "Line styles", "BlueFill");
            var list = new StackPanel(); foreach (var x in _s.LineStyles)
            {
                var style = x; var row = new DockPanel(); var line = new Sample(style); DockPanel.SetDock(line, Dock.Right); row.Children.Add(line); var t = Ui.Text(_s.Shown(style), "TextFill", 12.5); t.TextTrimming = TextTrimming.CharacterEllipsis; t.TextWrapping = TextWrapping.NoWrap; row.Children.Add(t);
                var b = new ToggleButton { Content = row, IsChecked = style == l, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 3) }; b.SetResourceReference(FrameworkElement.StyleProperty, "ToolStyle"); System.Windows.Automation.AutomationProperties.SetName(b, _s.Shown(style)); b.Click += (s, e) => { UseStyle(style.Name); Canvas.Focus(); }; list.Children.Add(b);
            }
            _look.Children.Add(new ScrollViewer { Content = list, MaxHeight = 196, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Margin = new Thickness(0, 0, 0, 8) });
            var fixedName = l.Name == LineStyle.Default || l.Invisible;
            if (l.Invisible) { var t = Ui.Text("Built into Revit. It cannot be changed.", "MutedFill", 12.5); t.Margin = new Thickness(0, 0, 0, 8); _look.Children.Add(t); }
            else
            {
                Action<Action> edit = a => { Change(a); FillStyles(); Defer(ShowLook); };
                if (fixedName) Row(_look, "Name", Ui.Text(_s.Shown(l) + " (the category)", "TextFill", 12.5));
                else
                {
                    var name = new TextBox { Text = l.Name, Padding = new Thickness(7, 4, 7, 4) };
                    Action take = () => { var n = name.Text.Trim(); if (n == l.Name) return; var wrong = LineStyle.NameProblem(n, _s, l); if (wrong != null) { name.Text = l.Name; Warn(wrong); return; } edit(() => { foreach (var i in _s.Items.Where(i => i.Drawn && _s.StyleOf(i) == l).ToList()) i.Style = n; if (Canvas.LineStyleName == l.Name) Canvas.LineStyleName = n; l.Name = n; }); };
                    name.LostKeyboardFocus += (s, e) => take(); name.KeyDown += (s, e) => { if (e.Key == Key.Enter) { take(); e.Handled = true; } }; Row(_look, "Name", name, "The name of the subcategory in Revit's Object Styles");
                }
                Row(_look, "Colour", ColourPicker.Make(l.Colour, "Line colour", v => edit(() => l.Colour = v)));
                var weight = new ComboBox { Height = 28 }; for (var w = 1; w <= 16; w++) weight.Items.Add(w.ToString()); weight.SelectedIndex = l.Weight - 1; weight.SelectionChanged += (s, e) => { if (weight.SelectedIndex >= 0) edit(() => l.Weight = weight.SelectedIndex + 1); }; Row(_look, "Line weight", weight, "Revit pen number, 1 to 16. The project's Line Weights table sets how thick each one prints.");
                var pattern = new ComboBox { Height = 28 }; foreach (var p in LineStyle.Patterns) pattern.Items.Add(p); pattern.SelectedItem = l.Pattern; pattern.SelectionChanged += (s, e) => { var p = (string)pattern.SelectedItem; if (p != null) edit(() => { if (p == LineStyle.Custom) l.Segments = (l.Dashes.Length > 0 ? l.Dashes : new[] { 3.0, 1.0 }).ToList(); l.Pattern = p; }); }; Row(_look, "Line pattern", pattern);
                if (l.Pattern == LineStyle.Custom)
                {
                    var d = new TextBox { Text = string.Join(", ", l.Dashes.Select(N)), Padding = new Thickness(7, 4, 7, 4) };
                    Action take = () => { var got = LineStyle.ReadDashes(d.Text); if (got == null) { d.Text = string.Join(", ", l.Dashes.Select(N)); Warn("Type pairs of dash and gap in mm, such as 4, 1, 0, 1. Use 0 for a dot; nothing else under 0.53."); return; } if (!got.SequenceEqual(l.Segments)) edit(() => l.Segments = got); };
                    d.LostKeyboardFocus += (s, e) => take(); d.KeyDown += (s, e) => { if (e.Key == Key.Enter) { take(); e.Handled = true; } }; Row(_look, "Dash, gap (mm)", d, "Dash, gap, dash, gap in mm. 0 is a dot.");
                }
            }
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            var add = Ui.Button("New style", "ButtonStyle", (s, e) => NewStyle(), "Starts as a copy of the one above"); add.Height = 28; bar.Children.Add(add);
            if (!fixedName) { var del = Ui.Button("Delete style", "ButtonStyle", (s, e) => { Change(() => { foreach (var i in _s.Items.Where(i => i.Drawn && _s.StyleOf(i) == l).ToList()) i.Style = LineStyle.Default; _s.LineStyles.Remove(l); Canvas.LineStyleName = LineStyle.Default; }); FillStyles(); ShowLook(); }, "Anything using it goes back to the category's own style"); del.Height = 28; del.Margin = new Thickness(6, 0, 0, 0); bar.Children.Add(del); }
            _look.Children.Add(bar);
        }

        /// <summary>A short length of the line, drawn as it is on the canvas.</summary>
        sealed class Sample : FrameworkElement
        {
            readonly LineStyle _l; public Sample(LineStyle l) { _l = l; Width = 74; Height = 16; Margin = new Thickness(8, 0, 0, 0); }
            protected override void OnRender(DrawingContext dc)
            {
                dc.DrawRoundedRectangle((Brush)FindResource("SheetFill"), null, new Rect(0, 0, Width, Height), 2, 2); var ink = (Brush)FindResource("InkFill"); if (_l.Colour != "#000000") ink = new SolidColorBrush(LineStyle.Rgb(_l.Colour));
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, Width, Height))); dc.DrawLine(SketchDraw.PenFor(_l, 5, ink, 0), new Point(5, 8), new Point(Width - 5, 8)); dc.Pop();
            }
        }

        void XY(SketchItem it)
        {
            Row(_item, "X", Number(it.Points[0].X, -1e6, 1e6, v => Change(() => it.Points[0] = new Point(v, it.Points[0].Y))));
            Row(_item, "Y", Number(it.Points[0].Y, -1e6, 1e6, v => Change(() => it.Points[0] = new Point(it.Points[0].X, v))));
        }

        void LabelRows(SketchItem it)
        {
            Wide(_item, "Parameter", Words(it.Parameter, "For example BIM_Unit Reference", "par" + it.Id, v => it.Parameter = v.Trim()));
            Wide(_item, "What it is for (Claude reads this)", Words(it.Description, "Say what the label shows and where the value comes from", "des" + it.Id, v => it.Description = v, 74));
            Row(_item, "Sample value", Words(it.Text, "", "sam" + it.Id, v => it.Text = v));
            Row(_item, "Prefix", Words(it.Prefix, "", "pre" + it.Id, v => it.Prefix = v)); Row(_item, "Suffix", Words(it.Suffix, "", "suf" + it.Id, v => it.Suffix = v));
            Row(_item, "Spaces", Number(it.Spaces, 0, 50, v => Change(() => it.Spaces = (int)v)), "Spaces before the next parameter when labels are joined");
            _item.Children.Add(Tick("Break", it.Break, v => Change(() => it.Break = v), "Start a new line after this parameter", 0));
            _item.Children.Add(Tick("Wrap between parameters only", it.WrapBetweenParametersOnly, v => Change(() => it.WrapBetweenParametersOnly = v), "As in Revit's Edit Label", 0));
            Row(_item, "Parameter is", Choice(new[] { "Type", "Instance" }, it.Instance ? 1 : 0, n => Change(() => it.Instance = n == 1)));
        }

        void TextRows(SketchItem it)
        {
            Row(_item, "Horizontal", Choice(new[] { "Left", "Centre", "Right" }, (int)it.H, n => Change(() => it.H = (HAlign)n)));
            Row(_item, "Vertical", Choice(new[] { "Top", "Middle", "Bottom" }, (int)it.V, n => Change(() => it.V = (VAlign)n)));
            XY(it);
            Row(_item, "Rotation", Number(it.Rotation, -360, 360, v => Change(() => it.Rotation = v)));
            Row(_item, "Wrap width", Number(it.WrapWidth, 0, 1000, v => Change(() => it.WrapWidth = v)), "Width of the text box in mm. 0 does not wrap.");
            _item.Children.Add(Tick("Keep readable", it.KeepReadable, v => Change(() => it.KeepReadable = v), "Stay the right way up when the symbol is turned", 0));
            TypeRows(new List<SketchItem> { it });
        }

        void TypeRows(List<SketchItem> items)
        {
            var t = _s.TypeOf(items[0]); var name = new ComboBox { Height = 28 }; foreach (var x in _s.TextTypes) name.Items.Add(x.Name); name.SelectedItem = t.Name;
            name.SelectionChanged += (s, e) => { var n = (string)name.SelectedItem; if (n == null) return; Change(() => { foreach (var i in items) i.TextType = n; }); Canvas.TextTypeName = n; ShowItem(); };
            var gap = new Border { Height = 8 }; _item.Children.Add(gap); Row(_item, "Text type", name);
            var body = new StackPanel { Margin = new Thickness(0, 4, 0, 0) }; var open = new ToggleButton { Content = Ui.Text("Edit type", "TextFill", 12.5), IsChecked = _typeOpen }; open.SetResourceReference(FrameworkElement.StyleProperty, "DisciplineStyle");
            body.Visibility = _typeOpen ? Visibility.Visible : Visibility.Collapsed; open.Click += (s, e) => { _typeOpen = open.IsChecked == true; body.Visibility = _typeOpen ? Visibility.Visible : Visibility.Collapsed; };
            _item.Children.Add(open); _item.Children.Add(body);
            var rename = new TextBox { Text = t.Name, Padding = new Thickness(7, 4, 7, 4) };
            rename.LostKeyboardFocus += (s, e) => { var n = rename.Text.Trim(); if (n.Length == 0 || n == t.Name || _s.TextTypes.Any(x => x.Name == n)) { rename.Text = t.Name; return; } Change(() => { foreach (var i in _s.Items.Where(i => i.IsText && _s.TypeOf(i) == t)) i.TextType = n; t.Name = n; }); Canvas.TextTypeName = n; ShowItem(); };
            Row(body, "Name", rename);
            var font = new ComboBox { Height = 28 }; foreach (var f in FontNames()) font.Items.Add(f); if (!font.Items.Contains(t.Font)) font.Items.Insert(0, t.Font); font.SelectedItem = t.Font; font.SelectionChanged += (s, e) => { if (font.SelectedItem != null) Change(() => t.Font = (string)font.SelectedItem); }; Row(body, "Text font", font);
            Row(body, "Text size", Number(t.SizeMm, 0.2, 200, v => Change(() => t.SizeMm = v)), "Height of the capitals in mm on paper, as Revit measures it");
            Row(body, "Width factor", Number(t.WidthFactor, 0.1, 10, v => Change(() => t.WidthFactor = v))); Row(body, "Tab size", Number(t.TabSizeMm, 0.1, 200, v => Change(() => t.TabSizeMm = v)));
            Row(body, "Background", Choice(new[] { "Opaque", "Transparent" }, t.Opaque ? 0 : 1, n => Change(() => t.Opaque = n == 0)));
            Row(body, "Colour", ColourPicker.Make(t.Colour, "Text colour", v => Change(() => t.Colour = v)));
            var ticks = new WrapPanel(); ticks.Children.Add(Tick("Bold", t.Bold, v => Change(() => t.Bold = v), null, 0)); ticks.Children.Add(Tick("Italic", t.Italic, v => Change(() => t.Italic = v), null, 12)); ticks.Children.Add(Tick("Underline", t.Underline, v => Change(() => t.Underline = v), null, 12)); body.Children.Add(ticks);
            body.Children.Add(Tick("Show border", t.ShowBorder, v => Change(() => t.ShowBorder = v), null, 0)); Row(body, "Border offset", Number(t.BorderOffsetMm, 0, 50, v => Change(() => t.BorderOffsetMm = v)));
            var copy = Ui.Button("Duplicate type", "ButtonStyle", (s, e) => { var n = t.Copy(); n.Name = SketchImport.Free(_s, t.Name); Change(() => { _s.TextTypes.Add(n); foreach (var i in items) i.TextType = n.Name; }); Canvas.TextTypeName = n.Name; ShowItem(); }); copy.Height = 28; copy.HorizontalAlignment = HorizontalAlignment.Left; copy.Margin = new Thickness(0, 4, 0, 0); body.Children.Add(copy);
        }
        static bool _typeOpen; static List<string> _fonts;
        static List<string> FontNames() { return _fonts ?? (_fonts = Fonts.SystemFontFamilies.Select(f => f.Source).Where(f => !f.StartsWith("@")).Distinct().OrderBy(f => f).ToList()); }

        // ---- underlay ----

        void ShowUnder()
        {
            _under.Children.Clear(); Heading(_under, "Underlay", "OrangeFill"); var u = _s.Underlay;
            var list = new ComboBox { Height = 28 }; var files = _files().Where(f => !f.File.EndsWith(SymbolSketch.Extension)).ToList();
            list.Items.Add("None"); foreach (var f in files) list.Items.Add(f.Original ?? f.File); list.Items.Add("Browse...");
            var on = u == null ? 0 : files.FindIndex(f => f.File == u.File) + 1; list.SelectedIndex = Math.Max(0, on);
            list.SelectionChanged += (s, e) => { var n = list.SelectedIndex; if (n < 0) return; if (n == 0) { Change(() => _s.Underlay = null); Canvas.SetUnder(null); Defer(ShowUnder); } else if (n == list.Items.Count - 1) Defer(Browse); else SetUnder(files[n - 1].File).Fire("underlay"); };
            Row(_under, "File", list, "A JPG, PNG, PDF or DWG to trace over"); if (u == null) return;
            var show = Ui.Button(u.Visible ? "Hide underlay" : "Show underlay", "ButtonStyle", null); show.Height = 28; show.Click += (s, e) => { u.Visible = !u.Visible; show.Content = u.Visible ? "Hide underlay" : "Show underlay"; Canvas.InvalidateVisual(); };
            var move = Ui.Button("Move", "ButtonStyle", (s, e) => { Canvas.Tool = Tool.MoveUnderlay; Canvas.Focus(); }); move.Height = 28; move.Margin = new Thickness(6, 0, 0, 0);
            var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 9) }; bar.Children.Add(show); bar.Children.Add(move); _under.Children.Add(bar);
            var fade = new Slider { Minimum = 0.1, Maximum = 1, Value = u.Opacity, VerticalAlignment = VerticalAlignment.Center }; fade.SetResourceReference(FrameworkElement.StyleProperty, "SliderStyle"); fade.ValueChanged += (s, e) => { u.Opacity = fade.Value; Canvas.InvalidateVisual(); }; Row(_under, "Strength", fade);
            if (_pages > 1) Row(_under, "Page (of " + _pages + ")", Number(u.Page + 1, 1, _pages, v => { u.Page = (int)v - 1; LoadUnder(false).Fire("underlay"); }));
            Row(_under, _s.RealSize ? "Real width" : "Width on paper", Number(Canvas.Under == null ? 0 : Math.Round(Canvas.Under.Width * u.Scale, 3), 0.1, 1e6, v => { if (Canvas.Under != null) { Change(() => u.Scale = v / Canvas.Under.Width); Defer(ShowUnder); } }), "Width of the whole file on the symbol, in mm");
            Row(_under, "Rotation", Number(u.Rotation, -360, 360, v => Change(() => u.Rotation = v)));
            var scale = Ui.Button("Scale by two points", "ButtonStyle", (s, e) => { Canvas.Tool = Tool.ScaleUnderlay; Canvas.Focus(); }, "Click two points you know the distance between, then type it"); scale.Height = 28; scale.Margin = new Thickness(0, 2, 0, 9); scale.HorizontalAlignment = HorizontalAlignment.Left; _under.Children.Add(scale);
            if (_measuring > 0)
            {
                var box = Number(Math.Round(_measuring, 3), 0.01, 1e6, v => { var by = v / _measuring; var a = _measureAt; _measuring = 0; Change(() => { u.Scale *= by; u.X = a.X + (u.X - a.X) * by; u.Y = a.Y + (u.Y - a.Y) * by; }); Defer(() => { ShowUnder(); Canvas.Focus(); _hint.Text = "Underlay scaled. The first point you clicked stayed where it was."; }); });
                Row(_under, "That is (mm)", box, _s.RealSize ? "Type the real size and press Enter" : "Type the true size on paper and press Enter"); Defer(() => { box.Focus(); box.SelectAll(); });
            }
            var trace = Ui.Button("Make linework from it", "BlueStyle", (s, e) => { Canvas.Tool = Tool.TraceBox; Canvas.Focus(); }, "Drag a box round the symbol. DWG and vector PDF give exact lines; pictures are traced and need a look."); trace.Height = 30; trace.HorizontalAlignment = HorizontalAlignment.Left; _under.Children.Add(trace);
        }
        int _pages = 1; double _measuring; Point _measureAt;
        void Defer(Action a) { Window.Dispatcher.BeginInvoke(a, System.Windows.Threading.DispatcherPriority.Input); }

        void Browse()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "Choose an underlay", Filter = JobStore.DialogFilter };
            if (d.ShowDialog(Window) == true) try { SetUnder(_attach(d.FileName).File).Fire("underlay"); return; } catch (Exception ex) { Log.Error("underlay", ex); Warn(ex.Message); }
            ShowUnder();
        }

        public Task SetUnder(string file) { Canvas.Before(); _s.Underlay = new Underlay { File = file }; return LoadUnder(true); }

        async Task LoadUnder(bool place)
        {
            var u = _s.Underlay; var path = _pathOf(u.File); _hint.Text = "Opening the underlay...";
            try
            {
                var got = await Task.Run(() => new { Pages = DwgImport.Handles(path) ? 1 : Previews.PageCount(path), Content = UnderlayContent.Load(path, u.Page) }); if (_s.Underlay != u) return;
                _pages = got.Pages; var c = got.Content;
                // A drawing or page at its own size if that suits a symbol, otherwise about 20 mm wide to start from.
                if (place) { var big = Math.Max(c.Width, c.Height); u.Scale = c.Picture != null && !path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || (c.Lines != null && !_s.RealSize && (big > 100 || big < 2)) ? 20 * _s.Factor / Math.Max(1e-6, c.Width) : c.Lines == null ? _s.Factor : 1; }
                _loaded = u.File + u.Page; Canvas.SetUnder(c); Canvas.Fit(); _hint.Text = "Underlay ready. Set its size, then trace over it or make linework from it.";
            }
            catch (Exception ex) { Log.Error("underlay " + path, ex); if (place) _s.Underlay = null; Canvas.SetUnder(null); Warn(ex.Message); }
            ShowUnder();
        }

        void ScaleBy(Point a, Point b) { var d = Geo.Dist(a, b); if (d < 1e-6) return; _measuring = d; _measureAt = a; ShowUnder(); _hint.Text = "Type the true distance between those points in the Underlay panel, then press Enter."; }

        public async Task Trace(Rect box)
        {
            var u = _s.Underlay; if (u == null || Canvas.Under == null) return; var path = _pathOf(u.File); var content = Canvas.Under; _hint.Text = "Tracing..."; Window.IsEnabled = false;
            try
            {
                var r = await Task.Run(() => Tracer.Trace(path, u, content, box));
                if (r.Items.Count == 0) { Warn("Nothing was found in that box. Lines must be wholly inside it."); return; }
                Canvas.Before(); SketchImport.GiveTypes(r.Items, _s); foreach (var i in r.Items) if (i.Drawn) i.Style = Canvas.LineStyleName; _s.Items.AddRange(r.Items); Canvas.Select(r.Items); Canvas.After();
                var n = r.Items.Count + (r.Items.Count == 1 ? " item" : " items");
                if (r.Cut) Warn("Only the first " + Tracer.Limit + " items were taken. Undo, then drag a smaller box."); else _hint.Text = r.Exact ? n + " made from the geometry in the file. They are selected, so you can move or restyle them together." : n + " traced from the picture. Check them against it: corners and curves may need tidying.";
            }
            catch (Exception ex) { Log.Error("trace", ex); Warn("That could not be traced: " + ex.Message); }
            finally { Window.IsEnabled = true; Canvas.Focus(); }
        }

        // ---- the symbol itself ----

        void ShowSymbol()
        {
            _symbol.Children.Clear(); _tools[Tool.RefPlane].Visibility = _s.RealSize ? Visibility.Visible : Visibility.Collapsed; if (_grid != null) _grid.Text = N(Math.Round(_s.GridMm, 4));
            Heading(_symbol, "Symbol", "GreenFill"); Row(_symbol, "Name", Words(_s.Name, "", "name", v => _s.Name = v));
            var use = new ComboBox { Height = 28 }; foreach (var v in SymbolUse.Names) use.Items.Add(v); use.SelectedIndex = Array.IndexOf(SymbolUse.Keys, _s.View); use.SelectionChanged += (s, e) => { if (use.SelectedIndex >= 0) Defer(() => UseAs(SymbolUse.Keys[use.SelectedIndex])); }; Row(_symbol, "Build as", use);
            var own = _s.View == SymbolUse.Annotation || _s.View == SymbolUse.Detail;
            Note(_symbol, _s.View == SymbolUse.Annotation ? "Drawn in paper mm. Stays the same size on the sheet at any view scale." : _s.View == SymbolUse.Detail ? "Drawn at real size in mm. Scales with the view, and reference planes let parameters stretch it." : "Lines drawn in the family itself, at real size in mm.");
            if (_advice.Length > 0) Note(_symbol, _advice);
            if (_s.RealSize) Row(_symbol, "View scale 1 :", Number(_s.ViewScale, 1, 10000, v => { Change(() => _s.ViewScale = v); Canvas.Fit(); }), "The scale it is usually shown at. Text and line weights keep their paper size, so this sets how big they look beside the linework.");
            if (own)
            {
                var inside = Tick("Attach inside the family", _s.Attach, v => { Change(() => _s.Attach = v); Defer(ShowSymbol); }, "Nests the symbol in the family being built and links its parameters to the family's. Untick for a separate family.", 0); _symbol.Children.Add(inside);
                if (_s.Attach) Row(_symbol, "Shown in", Choice(new[] { "Plan", "Front", "Side" }, _s.HostView == "front" ? 1 : _s.HostView == "side" ? 2 : 0, n => Change(() => _s.HostView = new[] { "plan", "front", "side" }[n])));
            }
            if (!own || _s.Attach)
            {
                var levels = new WrapPanel(); levels.Children.Add(Tick("Coarse", _s.Coarse, v => Change(() => _s.Coarse = v), null, 0)); levels.Children.Add(Tick("Medium", _s.Medium, v => Change(() => _s.Medium = v), null, 10)); levels.Children.Add(Tick("Fine", _s.Fine, v => Change(() => _s.Fine = v), null, 10));
                Wide(_symbol, "Shown at these detail levels", levels);
            }
            Wide(_symbol, "Notes for Claude", Words(_s.Notes, "Which family types use it, and anything else that matters", "notes", v => _s.Notes = v, 62));
        }
        static void Note(StackPanel p, string text) { var t = Ui.Text(text, "MutedFill", 12); t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 0, 0, 9); p.Children.Add(t); }

        public void UseAs(string use)
        {
            if (use == _s.View) return; var was = _s.Factor; Change(() => SymbolUse.Change(_s, use)); if (Canvas.Tool == Tool.RefPlane) Canvas.Tool = Tool.Modify; Canvas.Select(new SketchItem[0]); Canvas.Fit(); FillStyles(); ShowLook(); ShowUnder(); ShowSymbol();
            if (Math.Abs(was - _s.Factor) > 1e-9 && _s.Items.Count > 0) _hint.Text = _s.RealSize ? "Now at real size, enlarged " + N(_s.ViewScale) + " times to look the same at 1:" + N(_s.ViewScale) + ". Check the sizes." : "Now at paper size, reduced " + N(was) + " times to look the same.";
        }
    }
}
