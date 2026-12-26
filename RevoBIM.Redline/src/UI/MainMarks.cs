using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    /// <summary>The drawing tools: the strip beside the drawing, the bar above it, the list, saving.</summary>
    sealed partial class MainWindow
    {
        static readonly (MarkKind? Kind, Key Key, string Name, string Icon, string Tip)[] Tools =
        [
            (null, Key.V, "Select", "M3,1 L3,13 L6,10 L8,14 L10,13 L8,9 L12,9 Z", "Select. Click picks, drag moves, the round handles change the shape. Ctrl-click adds."),
            (MarkKind.Cloud, Key.C, "Cloud", "M4,11 A3,3 0 0 1 3,6 A3,3 0 0 1 7,3 A3,3 0 0 1 12,5 A3,3 0 0 1 12,11 Z", "Cloud. Drag a box, or click corners and double-click to finish."),
            (MarkKind.Arrow, Key.A, "Arrow", "M2,13 L13,2 M7,2 H13 V8", "Arrow"),
            (MarkKind.Callout, Key.Q, "Callout", "M5,1 H14 V8 H5 Z M5,6 L1,13", "Callout. Press on what it is about, drag to where the words go."),
            (MarkKind.Text, Key.T, "Text", "M2,2 H13 M7.5,2 V13", "Text. Click or drag a box, then type."),
            (MarkKind.Line, Key.L, "Line", "M2,13 L13,2", "Line"),
            (MarkKind.Rectangle, Key.R, "Rectangle", "M2,3 H13 V12 H2 Z", "Rectangle"),
            (MarkKind.Ellipse, Key.E, "Ellipse", "M1,7.5 A6.5,5 0 1 1 14,7.5 A6.5,5 0 1 1 1,7.5 Z", "Ellipse"),
            (MarkKind.Polyline, Key.N, "Polyline", "M1,12 L5,4 L9,10 L14,2", "Polyline. Click each point, double-click to finish."),
            (MarkKind.Polygon, Key.G, "Polygon", "M7,1 L14,6 L11,13 L3,13 L1,6 Z", "Polygon. Click each corner, double-click to finish."),
            (MarkKind.Pen, Key.P, "Pen", "M1,10 C4,1 6,14 9,6 C10,3 12,5 14,4", "Pen. Draw freehand."),
            (MarkKind.Highlight, Key.H, "Highlight", "M1,14 H14 M4,8 L10,1 L13,4 L7,11 H4 Z", "Highlight"),
        ];
        static readonly (Modify? Kind, Key Key, string Name, string Icon, string Tip)[] Drafting =
        [
            (Modify.Move, Key.M, "Move", "M7.5,1 V14 M1,7.5 H14 M5.5,3 L7.5,1 L9.5,3 M5.5,12 L7.5,14 L9.5,12 M3,5.5 L1,7.5 L3,9.5 M12,5.5 L14,7.5 L12,9.5", "Move: pick, base point, second point (M)"),
            (Modify.Copy, Key.C, "Copy", "M1,1 H10 V10 H1 Z M5,12 V14 H14 V5 H12", "Copy: pick, base point, then each place (Shift+C)"),
            (Modify.Rotate, Key.R, "Rotate markup", "M12,4 A6,6 0 1 0 13.5,9 M12.5,0.5 V4.5 H8.5", "Rotate: pick, centre, then an angle (Shift+R)"),
            (Modify.Scale, Key.S, "Scale", "M1,8 H7 V14 H1 Z M5,1 H14 V10 M8,7 L12,3 M9,3 H12 V6", "Scale: pick, base point, then type a scale (Shift+S)"),
            (Modify.Mirror, Key.M, "Mirror", "M7.5,0 V3 M7.5,6 V9 M7.5,12 V15 M5,3 V12 H0.5 Z M10,3 V12 H14.5 Z", "Mirror: pick, then two points of the mirror line (Shift+M)"),
            (Modify.Offset, Key.O, "Offset", "M1,14 V7 A6,6 0 0 1 7,1 H14 M6,14 V9 A3,3 0 0 1 9,6 H14", "Offset: click a markup, then where it goes, or type mm on paper (Shift+O)"),
            (Modify.Trim, Key.T, "Trim", "M10,0 V15 M0,7.5 H6 M12.5,5.5 L15,9.5 M15,5.5 L12.5,9.5", "Trim: click the part to take out, between markups that cross (Shift+T)"),
            (Modify.Extend, Key.E, "Extend", "M14,0 V15 M0,7.5 H11 M8,4.5 L11,7.5 L8,10.5", "Extend: click near an end to lengthen it to the next markup (Shift+E)"),
            (null, Key.J, "Join", "M1,13 L7.5,4 L14,13 M9,2.5 A1.5,1.5 0 1 1 6,2.5 A1.5,1.5 0 1 1 9,2.5 Z", "Join: makes one polyline of picked lines whose ends touch (Shift+J)"),
        ];
        static readonly string[] Steps = ["90", "45", "30", "22.5", "15", "10", "5"];
        static readonly (string Name, string Hex)[] Colours = [("Red", "DC1F1F"), ("Orange", "E87A12"), ("Yellow", "FFD400"), ("Green", "2E9E45"), ("Blue", "1B72BE"), ("Purple", "8A3FC0"), ("Black", "000000")];
        static readonly double[] Widths = [0.5, 1, 2, 3, 5, 8], Sizes = [6, 8, 10, 14, 18, 24, 36, 48], Solid = [1, 0.75, 0.5, 0.4, 0.25];
        const double Bumps = 0.6; // a cloud's bumps against the letter size

        readonly Dictionary<string, ToggleButton> _tools = []; readonly List<(ToggleButton Button, Rgb Colour)> _swatches = []; readonly ComboBox _width = new(), _solid = new(), _size = new(); readonly CheckBox _fill = new() { Content = "Fill" }, _keep = new() { Content = "Keep tool" };
        readonly TextBox _comment = new() { Width = 190, MaxLines = 1, Padding = new Thickness(8, 4, 8, 4), Tag = "Comment", MaxLength = 4000 }; readonly System.Windows.Controls.Canvas _above = new() { ClipToBounds = true }; readonly DispatcherTimer _keeping = new() { Interval = TimeSpan.FromSeconds(4) };
        readonly ToggleButton _ortho = new() { Content = "Ortho" }, _polar = new() { Content = "Polar" }; readonly ComboBox _step = new() { Width = 74, Height = 24, FontSize = 12, Margin = new Thickness(0, 0, 14, 0), ToolTip = "The angles Polar holds to" }; readonly TextBlock _hint = Ui.Text("", "TextFill", 12.5); Button _save = null!, _saveAs = null!, _undo = null!, _redo = null!; Border _bar = null!, _toolStrip = null!; bool _showing, _shutting; string? _commentFor; static List<Markup> _copied = []; (TextBox Box, Markup Mark, DocTab Tab)? _entry;
        /// <summary>Asks whether to save. The bench answers for itself.</summary>
        internal Func<string, Answer>? AskSave { get; set; }

        static Rgb Colour(string hex) { var n = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture); return Rgb.From(n >> 16, n >> 8 & 255, n & 255); }
        static string Hex(Rgb c) => $"{(int)Math.Round(c.R * 255):X2}{(int)Math.Round(c.G * 255):X2}{(int)Math.Round(c.B * 255):X2}";
        double Number(string key) => double.Parse(_settings[key], CultureInfo.InvariantCulture);
        static string Say_(double n) => n.ToString("0.##", CultureInfo.InvariantCulture);
        /// <summary>Paper behind words, a pale tint of the line inside shapes.</summary>
        static Rgb Inside(Markup m) => m.Wordy ? new Rgb(1, 1, 1) : new Rgb(0.8 + m.Colour.R * 0.2, 0.8 + m.Colour.G * 0.2, 0.8 + m.Colour.B * 0.2);

        Markup Fresh(MarkKind k)
        {
            var light = k == MarkKind.Highlight; var m = new Markup { Kind = k, Author = _settings["author"] is { Length: > 0 } a ? a : Environment.UserName, Colour = Colour(_settings[light ? "mark_light" : "mark_colour"]), Width = light ? 0 : k == MarkKind.Text ? 0 : Number("mark_width"), Opacity = light ? 0.4 : Number("mark_solid"), Size = Number("mark_size") * (k == MarkKind.Cloud ? Bumps : 1) };
            return k == MarkKind.Callout || m.Fillable && _settings["mark_fill"] == "1" ? m with { Fill = Inside(m) } : m;
        }

        /// <summary>Puts the drawing, its tools and its bar into the window.</summary>
        void MarkTools()
        {
            var g = new Grid(); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); g.RowDefinitions.Add(new RowDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition()); W.Get<Border>("CanvasHost").Child = g;
            void Put(UIElement e, int row, int column, int span = 1) { Grid.SetRow(e, row); Grid.SetColumn(e, column); Grid.SetColumnSpan(e, span); g.Children.Add(e); }
            var line = new WrapPanel(); _bar = new Border { Child = line, Padding = new Thickness(8, 4, 8, 0) }; _bar.SetResourceReference(Border.BackgroundProperty, "CardFill"); Put(_bar, 0, 0, 2);
            var tools = new WrapPanel { Orientation = Orientation.Vertical }; var drafting = new WrapPanel { Orientation = Orientation.Vertical }; var both = new StackPanel { Orientation = Orientation.Horizontal, Children = { tools, drafting } }; _toolStrip = new Border { Child = both, Padding = new Thickness(5, 5, 1, 0) }; _toolStrip.SetResourceReference(Border.BackgroundProperty, "StripFill"); Put(_toolStrip, 1, 0); Put(Canvas, 1, 1); Put(_above, 1, 1);
            var ask = new Border { Child = _hint, Padding = new Thickness(10, 5, 10, 6), Margin = new Thickness(12), CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Visibility = Visibility.Collapsed }; ask.SetResourceReference(Border.BackgroundProperty, "CardFill"); ask.SetResourceReference(Border.BorderBrushProperty, "BlueFill"); Put(ask, 1, 1);
            Canvas.Hinted += () => { _hint.Text = Canvas.Prompt; ask.Visibility = Canvas.Prompt == "" ? Visibility.Collapsed : Visibility.Visible; };

            static FrameworkElement Icon(string data) { var g = Ui.Glyph(data); g.HorizontalAlignment = HorizontalAlignment.Center; g.VerticalAlignment = VerticalAlignment.Center; return new Grid { Width = 28, Height = 26, Children = { g } }; }
            foreach (var t in Tools)
            {
                var b = new ToggleButton { Content = Icon(t.Icon), ToolTip = $"{t.Tip} ({t.Key})", Width = 32, Height = 30, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 4), Focusable = false }; System.Windows.Automation.AutomationProperties.SetName(b, t.Name);
                b.SetResourceReference(FrameworkElement.StyleProperty, "ToolStyle"); b.Click += (s, e) => { Canvas.Tool = t.Kind; ShowTool(); Canvas.Focus(); }; tools.Children.Add(b); _tools[t.Name] = b;
            }
            foreach (var t in Drafting)
            {
                var b = new ToggleButton { Content = Icon(t.Icon), ToolTip = t.Tip, Width = 32, Height = 30, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 4), Focusable = false }; System.Windows.Automation.AutomationProperties.SetName(b, t.Name);
                b.SetResourceReference(FrameworkElement.StyleProperty, "ToolStyle"); b.Click += (s, e) => { Draft(t.Kind); ShowTool(); Canvas.Focus(); }; drafting.Children.Add(b); _tools[t.Name] = b;
            }
            Angles();

            void Add(FrameworkElement e, double after = 6) { e.Margin = new Thickness(0, 0, after, 4); e.VerticalAlignment = VerticalAlignment.Center; line.Children.Add(e); }
            Button Do(string text, Action click, string tip) { var b = Ui.Button(text, "ButtonStyle", () => { FinishWords(true); click(); }, tip); b.Height = 28; b.FontSize = 12; return b; }
            Add(_save = Do("Save", () => _ = Save(Tab), "Save the markups into this PDF (Ctrl+S). The file as it was is kept in " + Path.Combine(AppInfo.Home, "Redline", "Backups"))); Add(_saveAs = Do("Save as", () => _ = SaveAs(Tab), "Save a copy with the markups (Ctrl+Shift+S)"));
            Add(_undo = Do("Undo", () => Back(true), "Ctrl+Z")); Add(_redo = Do("Redo", () => Back(false), "Ctrl+Y"), 14);
            foreach (var (name, hex) in Colours)
            {
                var dot = new Border { Width = 15, Height = 15, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#" + hex)) }; dot.SetResourceReference(Border.BorderBrushProperty, "MutedFill");
                var b = new ToggleButton { Content = dot, ToolTip = name, Width = 26, Height = 26, Padding = new Thickness(0), Focusable = false }; System.Windows.Automation.AutomationProperties.SetName(b, name); b.SetResourceReference(FrameworkElement.StyleProperty, "ToolStyle"); var c = Colour(hex);
                b.Click += (s, e) => { if (Canvas.Tool == MarkKind.Highlight || Chosen.Any(m => m.Kind == MarkKind.Highlight)) _settings["mark_light"] = hex; if (Canvas.Tool != MarkKind.Highlight && Chosen.All(m => m.Kind != MarkKind.Highlight)) _settings["mark_colour"] = hex; Restyle("Change colour", m => { var n = m with { Colour = c }; return m.Fill != null ? n with { Fill = Inside(n) } : n; }); };
                Add(b, 2); _swatches.Add((b, c));
            }
            void Combo(ComboBox c, double width, string tip, IEnumerable<string> items, Action<int> chosen) { c.Width = width; c.Height = 28; c.ToolTip = tip; foreach (var i in items) c.Items.Add(i); c.SelectionChanged += (s, e) => { if (!_showing && c.SelectedIndex >= 0) chosen(c.SelectedIndex); }; }
            Combo(_width, 78, "Line width, in points on the paper", Widths.Select(w => Say_(w) + " pt"), i => { _settings["mark_width"] = Say_(Widths[i]); Restyle("Change width", m => m.Kind is MarkKind.Highlight or MarkKind.Text ? m : m with { Width = Widths[i] }); });
            Combo(_size, 86, "Letter height in points, and the size of a cloud's bumps", Sizes.Select(s => "Text " + Say_(s)), i => { _settings["mark_size"] = Say_(Sizes[i]); Restyle("Change size", m => m with { Size = Sizes[i] * (m.Kind == MarkKind.Cloud ? Bumps : 1) }); });
            Combo(_solid, 78, "How solid it is", Solid.Select(s => $"{s * 100:0}%"), i => { if (Canvas.Tool != MarkKind.Highlight && Chosen.All(m => m.Kind != MarkKind.Highlight)) _settings["mark_solid"] = Say_(Solid[i]); Restyle("Change opacity", m => m with { Opacity = Solid[i] }); });
            _swatches[^1].Button.Margin = new Thickness(0, 0, 10, 4); Add(_width); Add(_size); Add(_solid, 10); _fill.ToolTip = "A pale tint inside shapes, white paper behind words"; _fill.Click += (s, e) => { var on = _fill.IsChecked == true; _settings["mark_fill"] = on ? "1" : "0"; Restyle("Change fill", m => m.Fillable ? m with { Fill = on ? Inside(m) : null } : m); }; Add(_fill, 10);
            _keep.ToolTip = "Stay on the same tool after drawing"; _keep.IsChecked = Canvas.KeepTool = _settings["keep_tool"] == "1"; _keep.Click += (s, e) => { Canvas.KeepTool = _keep.IsChecked == true; _settings["keep_tool"] = Canvas.KeepTool ? "1" : "0"; }; Add(_keep, 10);
            _comment.ToolTip = "A note kept with the picked markup. Other PDF programs show it too."; _comment.LostKeyboardFocus += (s, e) => Commented(); _comment.KeyDown += (s, e) => { if (e.Key == Key.Enter) { Commented(); Canvas.Focus(); e.Handled = true; } }; Add(_comment, 0);

            Canvas.Template = Fresh; Canvas.ToolChanged += ShowTool; Canvas.Picked += ShowPicked; Canvas.Edited += MarksChanged; Canvas.Told += s => Say(s, true); Canvas.Words += AskWords; Canvas.Moved += PlaceEntry; _keeping.Tick += (s, e) => Keep();
            var list = W.Get<ListBox>("MarkupRows"); list.SelectionChanged += (s, e) => { if (!_showing && list.SelectedItem is CommentRow r) ShowRow(r); }; W.Get<TextBox>("MarkupFilter").TextChanged += (s, e) => MarkupList(); W.Closing += Closing; CommentTools(); ShowTool(); ShowPicked();
        }

        List<Markup> Chosen => Tab is { } t ? t.Marks.Now.Where(m => t.Picked.Contains(m.Id)).ToList() : [];

        void Restyle(string name, Func<Markup, Markup> change)
        {
            var had = Chosen; if (had.Count > 0 && Tab is { } t) { var next = had.Select(m => (Old: m, New: change(m))).Where(x => x.Old != x.New).Select(x => Shape.Fitted(x.New, t.Doc.Transform(x.New.Page, 0).Rotate)).ToList(); if (next.Count > 0) { t.Marks.Swap(name, next); MarksChanged(); } }
            _settings.Save(); ShowPicked();
        }

        void ShowTool() { foreach (var t in Tools) _tools[t.Name].IsChecked = Canvas.Tool == t.Kind && Canvas.Doing == null; foreach (var t in Drafting) _tools[t.Name].IsChecked = t.Kind != null && Canvas.Doing == t.Kind; ShowPicked(); }

        void Draft(Modify? k) { FinishWords(true); if (k is not { } kind) Canvas.Join(); else if (Canvas.Doing == kind) Canvas.Stop(); else Canvas.Start(kind); }

        /// <summary>Ortho, Polar and its angle, at the bottom of the window.</summary>
        void Angles()
        {
            var foot = W.Get<StackPanel>("FooterRight"); var at = 0; foreach (var (b, key, tip) in new[] { (_ortho, "ortho", "Lines and moves go straight across or up and down (F8)"), (_polar, "polar", "Lines and moves catch on set angles when they come near (F10)") })
            {
                b.SetResourceReference(FrameworkElement.StyleProperty, "ToolStyle"); b.Height = 24; b.FontSize = 12; b.Margin = new Thickness(0, 0, 6, 0); b.Focusable = false; b.VerticalAlignment = VerticalAlignment.Center; b.ToolTip = tip; b.Click += (s, e) => Hold(key); foot.Children.Insert(at++, b);
            }
            foreach (var s in Steps) _step.Items.Add(s + "\u00b0"); _step.SelectedIndex = Math.Max(0, Array.IndexOf(Steps, _settings["polar_step"])); _step.VerticalAlignment = VerticalAlignment.Center; foot.Children.Insert(at, _step);
            _step.SelectionChanged += (s, e) => { _settings["polar_step"] = Steps[_step.SelectedIndex]; _settings.Save(); Canvas.PolarStep = Number("polar_step"); }; Canvas.PolarStep = Number("polar_step"); Canvas.Polar = _settings["polar"] == "1"; Canvas.Ortho = _settings["ortho"] == "1"; Held();
        }

        internal void Hold(string which) { if (which == "ortho") Canvas.Ortho = !Canvas.Ortho; else Canvas.Polar = !Canvas.Polar; _settings["ortho"] = Canvas.Ortho ? "1" : "0"; _settings["polar"] = Canvas.Polar ? "1" : "0"; _settings.Save(); Held(); }
        void Held() { _ortho.IsChecked = Canvas.Ortho; _polar.IsChecked = Canvas.Polar; }

        /// <summary>The bar shows the picked markup, or what the next one will be.</summary>
        void ShowPicked()
        {
            Commented(); var had = Chosen; var m = had.Count > 0 ? had[^1] : Fresh(Canvas.Tool ?? MarkKind.Cloud); _showing = true;
            foreach (var (b, c) in _swatches) b.IsChecked = Hex(c) == Hex(m.Colour); _width.SelectedIndex = Array.FindIndex(Widths, w => Math.Abs(w - m.Width) < 0.01); var size = m.Kind == MarkKind.Cloud ? m.Size / Bumps : m.Size; _size.SelectedIndex = Array.FindIndex(Sizes, s => Math.Abs(s - size) < 0.01); _solid.SelectedIndex = Array.FindIndex(Solid, s => Math.Abs(s - m.Opacity) < 0.01);
            _width.IsEnabled = m.Kind is not (MarkKind.Highlight or MarkKind.Text); _size.IsEnabled = m.Wordy || m.Kind == MarkKind.Cloud; _fill.IsEnabled = m.Fillable; _fill.IsChecked = m.Fill != null;
            var one = had.Count == 1 && !had[0].Wordy ? had[0] : null; _commentFor = one?.Id; _comment.Text = one?.Comment ?? ""; _comment.IsEnabled = one != null;
            var list = W.Get<ListBox>("MarkupRows"); list.SelectedItem = had.Count == 1 ? list.Items.Cast<CommentRow>().FirstOrDefault(r => r.Id == had[0].Id) : null; _showing = false;
        }

        void Commented()
        {
            if (_commentFor is not { } id || Tab?.Marks.Now.FirstOrDefault(m => m.Id == id) is not { } m || m.Comment == _comment.Text) return; _commentFor = null; Tab.Marks.Swap("Change comment", [m with { Comment = _comment.Text }]); _commentFor = id; MarksChanged();
        }

        /// <summary>After any change to the markups of the drawing on show.</summary>
        void MarksChanged()
        {
            if (Tab is { } t) { t.Picked.IntersectWith(t.Marks.Now.Select(m => m.Id)); if (!_keeping.IsEnabled) _keeping.Start(); }
            ShowState(); MarkupList(); Canvas.Again();
        }

        internal void Refreshed() => MarksChanged();

        void ShowState()
        {
            var t = Tab; _save.IsEnabled = t is { CanMark: true, Marks.Dirty: true, Saving: false }; _saveAs.IsEnabled = t is { CanMark: true, Saving: false }; _undo.IsEnabled = t?.Marks.CanUndo != null; _redo.IsEnabled = t?.Marks.CanRedo != null;
            _undo.ToolTip = "Undo " + (t?.Marks.CanUndo?.ToLowerInvariant() ?? "") + " (Ctrl+Z)"; _redo.ToolTip = "Redo " + (t?.Marks.CanRedo?.ToLowerInvariant() ?? "") + " (Ctrl+Y)"; foreach (var b in _tools.Values) b.IsEnabled = t is { CanMark: true }; Tabs();
        }

        internal void Back(bool undo) { if (Tab is not { } t || Canvas.Busy) { Canvas.StepBack(); return; } if (Canvas.Doing is Modify.Move or Modify.Rotate or Modify.Scale or Modify.Mirror) Canvas.Stop(); var did = undo ? t.Marks.Undo() : t.Marks.Redo(); if (did == null) return; MarksChanged(); ShowPicked(); Say((undo ? "Undone: " : "Done again: ") + did.ToLowerInvariant()); }

        // ---- typing words ----

        void AskWords(Markup m)
        {
            FinishWords(true); if (Tab is not { } t) return; var box = new TextBox { Text = m.Words, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Arial"), Padding = new Thickness(4), MaxLength = 5000, ToolTip = "Click away or press Ctrl+Enter when done. Escape forgets it." };
            _entry = (box, m, t); _above.Children.Add(box); PlaceEntry(); box.LostKeyboardFocus += (s, e) => { if (_entry?.Box == box && W.IsActive) FinishWords(true); }; W.Dispatcher.BeginInvoke(() => { box.Focus(); box.CaretIndex = box.Text.Length; }, DispatcherPriority.Input);
        }

        void PlaceEntry()
        {
            if (_entry is not { } e) return; if (e.Tab != Tab || e.Mark.Page != Tab.Page) { FinishWords(true); return; } var r = new Rect(Canvas.ToScreen(e.Mark.Points[^2]), Canvas.ToScreen(e.Mark.Points[^1])); var size = Math.Clamp(e.Mark.Size * Tab.View.Zoom, 11, 60);
            e.Box.FontSize = size; e.Box.Width = Math.Max(160, r.Width); e.Box.MinHeight = Math.Max(size * 1.8, 30); System.Windows.Controls.Canvas.SetLeft(e.Box, Math.Clamp(r.X, 0, Math.Max(0, Canvas.ActualWidth - e.Box.Width))); System.Windows.Controls.Canvas.SetTop(e.Box, Math.Clamp(r.Y, 0, Math.Max(0, Canvas.ActualHeight - e.Box.MinHeight)));
        }

        internal void FinishWords(bool keep)
        {
            if (_entry is not { } e) return; _entry = null; var words = e.Box.Text; if (e.Box.IsKeyboardFocusWithin) Canvas.Focus(); _above.Children.Remove(e.Box); if (!keep) return; Canvas.Write(e.Tab, e.Mark, words); ShowState();
            if (Lettering.Missing(words) is { Length: > 0 } odd) Say($"These letters can't be saved in a PDF markup and will show as ?: {odd}", true);
        }

        // ---- keys ----

        /// <summary>True when the key was for the drawing tools.</summary>
        bool MarkKeys(Key key)
        {
            var mods = Keyboard.Modifiers; var ctrl = mods == ModifierKeys.Control;
            if (_entry != null) { if (key == Key.Escape) { FinishWords(false); Canvas.Focus(); return true; } if (ctrl && key == Key.Enter) { FinishWords(true); Canvas.Focus(); return true; } if (!(ctrl && key == Key.S)) return false; FinishWords(true); }
            if (Tab is not { } t) return false; if (key == Key.S && ctrl) { Commented(); _ = Save(t); return true; } if (key == Key.S && mods == (ModifierKeys.Control | ModifierKeys.Shift)) { Commented(); _ = SaveAs(t); return true; }
            if (key == Key.F8 && mods == ModifierKeys.None) { Hold("ortho"); return true; } if (key == Key.F10 && mods == ModifierKeys.None) { Hold("polar"); return true; }
            if (Keyboard.FocusedElement is TextBox) return false;
            if (ctrl) switch (key)
            {
                case Key.Z: Back(true); return true; case Key.Y: Back(false); return true;
                case Key.C: if (Chosen.Count > 0) { _copied = Chosen; Say(_copied.Count == 1 ? "1 markup copied" : _copied.Count + " markups copied"); } return true;
                case Key.V: Paste(_copied); return true; case Key.D: Paste(Chosen); return true;
                case Key.A: if (t.CanMark) { Canvas.Tool = null; Canvas.Pick(t.Marks.Now.Where(m => m.Page == t.Page && !t.HiddenOurs.Contains(m.Id)).Select(m => m.Id).ToArray()); } return true;
                default: return false;
            }
            if (key == Key.Escape) { if (Canvas.ZoomWindow) return false; if (Canvas.Doing != null) Canvas.Stop(); else if (Canvas.Busy) Canvas.Forget(); else if (Canvas.Tool != null) Canvas.Tool = null; else if (t.Picked.Count > 0) Canvas.Pick(); else return false; return true; }
            if (mods is ModifierKeys.None or ModifierKeys.Shift && Canvas.Type(key, mods == ModifierKeys.Shift)) return true;
            if (mods == ModifierKeys.Shift) { var i = Array.FindIndex(Drafting, x => x.Key == key && x.Kind != Modify.Move); if (i < 0) return false; Draft(Drafting[i].Kind); return true; }
            if (mods != ModifierKeys.None) return false;
            if (key == Key.Delete || key == Key.Back) { if (Canvas.Doing != null) return true; if (Canvas.Busy) Canvas.StepBack(); else if (t.Picked.Count > 0) { t.Marks.Remove(t.Picked.ToList()); MarksChanged(); ShowPicked(); } return true; }
            if (key is Key.Enter or Key.Space && (Canvas.Busy || Canvas.Doing != null)) { Canvas.Enter(); return true; } if (key == Key.M) { Draft(Modify.Move); return true; }
            var at = Array.FindIndex(Tools, x => x.Key == key); if (at < 0) return false; Canvas.Tool = Tools[at].Kind; return true;
        }

        internal void Paste(List<Markup> from)
        {
            if (Tab is not { CanMark: true } t || from.Count == 0) return; var by = from.Any(m => m.Page == t.Page && t.Marks.Now.Any(x => x.Points.SequenceEqual(m.Points))) ? Shape.Seen(t.Doc.Transform(t.Page, 0).Rotate, 14, -14) : default;
            var next = from.Select(m => MarkEdit.Move(m, by) with { Id = Guid.NewGuid().ToString(), Page = t.Page, Made = DateTime.UtcNow }).ToList(); if (ReferenceEquals(from, _copied)) _copied = next; t.Marks.Do("Paste", t.Marks.Now.Concat(next)); Canvas.Tool = null; Canvas.Pick(next.Select(m => m.Id).ToArray()); MarksChanged();
        }

        // ---- opening, saving and closing ----

        async Task ReadMarks(DocTab t)
        {
            if (t.Doc is not IMarkupStore store) return;
            try
            {
                var clock = Stopwatch.StartNew(); var look = t.Doc.Look; var read = await Task.Run(store.ReadMarkups); t.Marks.Begin(read.Ours); t.Others = read.Others; t.Replies = read.Replies; t.CanMark = true; Log.Write($"markups of {Path.GetFileName(t.Doc.Path)}: {read.Ours.Count} of ours, {read.Others.Count} others, {clock.ElapsedMilliseconds} ms");
                if (Recovery.Read(t.Doc.Path) is { } kept && !kept.Select(MarkJson.Write).SequenceEqual(read.Ours.Select(MarkJson.Write))) { t.Marks.Do("Put back unsaved markups", kept.Where(m => m.Page < t.Doc.PageCount)); t.Kept = t.Marks.Now; Say("Markups you had not saved last time were put back. Ctrl+Z takes them out again."); }
                if (t == Tab) { ShowState(); MarkupList(); if (t.Doc.Look != look) { Canvas.Settle(); foreach (PageThumb p in _pages.Items) p.Again(); } Canvas.Again(); }
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Error("markups", ex); t.Why = "Markups can't be added to this drawing: " + ex.Message; t.Troubles.Add(t.Why); if (t == Tab) { ShowState(); MarkupList(); Info(); } }
        }

        /// <summary>Unsaved markups go to the recovery file a few seconds after a change.</summary>
        internal void Keep()
        {
            _keeping.Stop();
            foreach (var t in Open_) try { if (t.Marks.Dirty) { if (!ReferenceEquals(t.Kept, t.Marks.Now)) { Recovery.Write(t.Doc.Path, t.Marks.Now); t.Kept = t.Marks.Now; } } else if (t.Kept != null) { Recovery.Forget(t.Doc.Path); t.Kept = null; } }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("recovery", ex); }
        }

        internal async Task<bool> Save(DocTab? t, string? path = null)
        {
            if (t is not { CanMark: true, Saving: false } || t.Doc is not IMarkupStore store || path == null && !t.Marks.Dirty) return t is { Marks.Dirty: false }; var from = t.Doc.Path; path ??= from; var list = t.Marks.Now; t.Saving = true; ShowState(); Say("Saving " + Path.GetFileName(path) + "...");
            try
            {
                if (Open_.Any(o => o != t && string.Equals(o.Doc.Path, path, StringComparison.OrdinalIgnoreCase))) throw new IOException("That drawing is open in another tab.");
                var clock = Stopwatch.StartNew(); await Task.Run(() => store.SaveMarkups(list, path)); t.Marks.Saved(list); Recovery.Forget(from); t.Kept = null; if (t.Marks.Dirty) _keeping.Start(); _settings.Used(path); _settings.Save(); if (t == Tab) W.Title = Path.GetFileName(path) + " - " + AppInfo.Name;
                Say($"Saved {Path.GetFileName(path)}, {list.Count} markup{(list.Count == 1 ? "" : "s")}"); Log.Write($"saved {path}: {list.Count} markups, {clock.ElapsedMilliseconds} ms"); return true;
            }
            catch (Exception ex) { Log.Error("save " + path, ex); Say("Not saved: " + ex.Message, true); return false; }
            finally { t.Saving = false; ShowState(); }
        }

        Task<bool> SaveAs(DocTab? t)
        {
            if (t is not { CanMark: true }) return Task.FromResult(false); var name = Path.GetFileNameWithoutExtension(t.Doc.Path); var d = new Microsoft.Win32.SaveFileDialog { Title = "Save a copy with the markups", Filter = "PDF drawings (*.pdf)|*.pdf", FileName = name + " - marked.pdf", InitialDirectory = Path.GetDirectoryName(t.Doc.Path) };
            return d.ShowDialog(W) == true ? Save(t, d.FileName) : Task.FromResult(false);
        }

        Answer Ask(DocTab t) { var name = Path.GetFileName(t.Doc.Path); if (AskSave != null) return AskSave(name); var w = new AskWindow(this, _settings, name); w.W.ShowDialog(); return w.Answer; }

        /// <summary>Settles unsaved markups. False when the drawing should stay open.</summary>
        async Task<bool> Settled(DocTab t)
        {
            if (!t.Marks.Dirty) return true; var a = Ask(t); if (a == Answer.Cancel) return false; if (a == Answer.Save) return await Save(t) && !t.Marks.Dirty; Recovery.Forget(t.Doc.Path); t.Kept = null; return true;
        }

        void Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            FinishWords(true); Commented(); if (_shutting) return; if (Open_.Any(t => t.Saving)) { e.Cancel = true; Say("Still saving. Close again in a moment."); return; } if (!Open_.Any(t => t.Marks.Dirty)) return; e.Cancel = true; W.Dispatcher.BeginInvoke(() => _ = Shut());
        }

        async Task Shut() { foreach (var t in Open_.Where(t => t.Marks.Dirty).ToList()) { if (t != Tab) Select(t); if (!await Settled(t)) return; } _shutting = true; W.Close(); }
    }
}
