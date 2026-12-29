using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.Pdf;

namespace RevoBIM.Redline.UI
{
    /// <summary>One page in the strip on the left. Its picture is made the first time it is looked at.</summary>
    sealed class PageThumb(DocTab tab, int page, TileStore store, DrawingCanvas canvas) : INotifyPropertyChanged
    {
        static readonly SemaphoreSlim One = new(1); // one at a time, so the drawing itself is never kept waiting long
        ImageSource? _image; bool _asked;
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Name => (page + 1).ToString();
        public ImageSource? Image { get { if (!_asked) { _asked = true; _ = Make(); } return _image; } }
        public void Again() { _asked = false; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image))); }

        async Task Make()
        {
            await One.WaitAsync();
            try { var (how, level) = (canvas.Paper, canvas.Level); _image = await Task.Run(() => store.Small(tab.Doc, page, 0, 260, how, level)); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image))); }
            catch (ObjectDisposedException) { } // the tab was closed first
            catch (Exception ex) { Log.Error("thumbnail " + (page + 1), ex); }
            finally { One.Release(); }
        }
    }

    sealed partial class MainWindow
    {
        public Window W { get; } public DrawingCanvas Canvas { get; } public Chrome Frame { get; } public List<DocTab> Open_ { get; } = [];
        readonly Settings _settings; readonly TileStore _store; readonly HashSet<string> _opening = new(StringComparer.OrdinalIgnoreCase);
        readonly TextBlock _status, _found, _zoom = Ui.Text("", "TextFill", 12), _of = Ui.Text("", "TextFill", 12); readonly TextBox _search, _page = new() { Width = 46, MaxLines = 1, Padding = new Thickness(6, 4, 6, 4), TextAlignment = TextAlignment.Right, Margin = new Thickness(2, 0, 6, 0) };
        readonly ListBox _pages; readonly StackPanel _tabs; readonly ColumnDefinition _pagesColumn; readonly Button _paper, _invert; readonly ToggleButton _window, _info; readonly List<UIElement> _needDoc = [];
        readonly DispatcherTimer _typed = new() { Interval = TimeSpan.FromMilliseconds(400) }; CancellationTokenSource? _searching; bool _filling;
        DocTab? Tab => Canvas.Tab;

        public MainWindow(Settings settings)
        {
            _settings = settings; Letters = new Shortcuts(settings); Letters.Changed += Retip; _lettersGone.Tick += (s, e) => { Letters.Forget(); Say_Letters(""); }; W = Ui.Load<Window>("Main.xaml"); Frame = new Chrome(W, settings);
            _store = new TileStore(long.Parse(settings["cache_mb"]) * 1024 * 1024); Canvas = new DrawingCanvas(_store);
            _status = W.Get<TextBlock>("Status"); _found = W.Get<TextBlock>("Found"); _search = W.Get<TextBox>("Search"); _pages = W.Get<ListBox>("Pages"); _tabs = W.Get<StackPanel>("Tabs"); _pagesColumn = W.Get<ColumnDefinition>("PagesColumn");

            var left = W.Get<StackPanel>("ToolsLeft"); var right = W.Get<StackPanel>("ToolsRight");
            void Add(Panel to, UIElement e, bool needsDoc = true) { ((FrameworkElement)e).Margin = ((FrameworkElement)e).Margin is { Left: 0, Right: 0 } ? new Thickness(0, 0, 6, 0) : ((FrameworkElement)e).Margin; to.Children.Add(e); if (needsDoc) _needDoc.Add(e); }
            Button Tool(string icon, string text, Action click, string id) { var b = Ui.Button(Ui.Face(icon, text), "ButtonStyle", click); b.Height = 30; b.Padding = new Thickness(9, 0, 9, 0); if (text != "") _words.Add(b.Word()); if (id != "") Tip(b, id); return b; }
            ToggleButton Switch(string icon, string text, string id) { var b = new ToggleButton { Content = Ui.Face(icon, text) }; _words.Add(b.Word()); Tip(b, id); b.SetResourceReference(FrameworkElement.StyleProperty, "ToolStyle"); b.Margin = new Thickness(0, 0, 6, 0); b.IsEnabledChanged += (s, e) => b.Opacity = b.IsEnabled ? 1 : 0.4; return b; }

            Add(left, Tool("M1,12 V3 H6 L7.5,5 H13 V7 M1,12 L3.5,7 H15 L12.5,12 Z", "Open", Choose, "open"), false); Add(left, Tool("M4,5 V1 H11 V5 M4,11 H1 V5 H14 V11 H11 M4,9 H11 V14 H4 Z", "Print", () => Run("print"), "print")); Add(left, Tool("M1,4 V1 H4 M7,1 H8 M11,1 H14 V4 M14,7 V8 M14,11 V14 H11 M8,14 H7 M4,14 H1 V11 M1,8 V7", "Snip", () => Run("snip"), "snip"), false);
            Add(left, Tool("M2.5,1 H12.5 V14 H2.5 Z M5.5,5 L7.5,3 L9.5,5 M5.5,10 L7.5,12 L9.5,10", "Fit page", () => Run("fit"), "fit"));
            Add(left, Tool("M1,2 V13 M14,2 V13 M3.5,7.5 H11.5 M5.5,5.5 L3.5,7.5 L5.5,9.5 M9.5,5.5 L11.5,7.5 L9.5,9.5", "Fit width", () => Run("width"), "width"));
            _window = Switch("M10,5.5 A4.5,4.5 0 1 1 1,5.5 A4.5,4.5 0 1 1 10,5.5 Z M9,9 L14,14 M5.5,3.5 V7.5 M3.5,5.5 H7.5", "Zoom window", "zoom"); _window.Click += (s, e) => Canvas.ZoomWindow = _window.IsChecked == true; Canvas.ZoomWindowEnded += () => _window.IsChecked = false; Add(left, _window);
            Add(left, Tool("M12,4 A6,6 0 1 0 13.5,9 M12.5,0.5 V4.5 H8.5", "Rotate", () => Run("turn"), "turn"));
            var back = Tool("M9.5,2 L4.5,7.5 L9.5,13", "", () => Step(-1), ""); back.ToolTip = Ui.TipFor("Previous page", "Page Up", "Goes back a page."); var on = Tool("M5.5,2 L10.5,7.5 L5.5,13", "", () => Step(1), ""); on.ToolTip = Ui.TipFor("Next page", "Page Down", "Goes on a page."); Add(left, back); Add(left, _page); Add(left, _of); Add(left, on); _zoom.MinWidth = 60; _zoom.Margin = new Thickness(8, 0, 1, 0); Add(left, _zoom);

            _invert = Tool("M1,4.5 H13 M10.5,2 L13,4.5 L10.5,7 M14,10.5 H2 M4.5,8 L2,10.5 L4.5,13", " ", () => { settings["invert"] = settings["invert"] == "1" ? "0" : "1"; Repaper(); }, ""); _invert.ToolTip = Ui.TipFor("Colours on dark paper", "", "Keep colours: red stays red. Full invert: every colour becomes its opposite."); Add(right, _invert);
            _paper = Tool("M7.5,1 A6.5,6.5 0 1 1 7.5,14 A6.5,6.5 0 1 1 7.5,1 Z M7.5,1 V14 M9.7,2.5 V12.5 M11.8,4 V11", " ", NextPaper, ""); Add(right, _paper);
            _info = Switch("M7.5,1 A6.5,6.5 0 1 1 7.5,14 A6.5,6.5 0 1 1 7.5,1 Z M7.5,7 V11 M7.5,4 V4.1", "Info", "info"); _info.IsChecked = settings["info"] == "1"; _info.Click += (s, e) => ShowInfo(); Add(right, _info); var set = Tool("M1,3.5 H8 M12,3.5 H14 M10,1.5 V5.5 M1,11.5 H3 M7,11.5 H14 M5,9.5 V13.5", "Settings", () => new SettingsWindow(this, settings).W.ShowDialog(), ""); set.ToolTip = Ui.TipFor("Settings", "", "Colours, paper, your name, keyboard shortcuts, snipping and opening PDFs from Windows."); AutomationProperties.SetName(set, "Settings"); Add(right, set, false); Panels(); MarkTools(); W.SizeChanged += (s, e) => { if (e.WidthChanged && !Frame.Parked) FitBar(); };
            var find = W.Get<StackPanel>("SearchButtons"); foreach (var b in new[] { Ui.Button("\u2039", "QuietStyle", () => Hop(-1), "Previous result (Shift+F3)"), Ui.Button("\u203a", "QuietStyle", () => Hop(1), "Next result (F3 or Enter)") }) find.Children.Add(b);

            _page.KeyDown += (s, e) => { if (e.Key != Key.Enter || Tab == null) return; if (int.TryParse(_page.Text, out var n)) Canvas.Go(n - 1, Tab.Turn); Place(); Canvas.Focus(); e.Handled = true; }; _page.LostKeyboardFocus += (s, e) => Place();
            _search.TextChanged += (s, e) => { if (_filling) return; _typed.Stop(); _typed.Start(); }; _typed.Tick += (s, e) => { _typed.Stop(); _ = Look(); };
            _search.KeyDown += (s, e) => { if (e.Key != Key.Enter) return; if (_typed.IsEnabled) { _typed.Stop(); _ = Look(); } else Hop(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); e.Handled = true; };
            _pages.SelectionChanged += (s, e) => { if (!_filling && Tab != null && _pages.SelectedIndex >= 0 && _pages.SelectedIndex != Tab.Page) Canvas.Go(_pages.SelectedIndex, Tab.Turn); };
            Canvas.Moved += Place; W.PreviewKeyDown += Keys;

            var debug = W.Get<CheckBox>("Debug"); debug.IsChecked = settings["debug"] == "1"; debug.ToolTip = "Write what the tool does to " + Log.FilePath; debug.Click += (s, e) => { settings["debug"] = debug.IsChecked == true ? "1" : "0"; Log.On = debug.IsChecked == true; settings.Save(); };
            W.Get<StackPanel>("FooterRight").Children.Add(Ui.Button("Copy debug", "QuietStyle", CopyDebug, "Copy the end of the debug log")); W.Get<StackPanel>("StartButtons").Children.Add(Ui.Button("Choose PDFs", "BlueStyle", Choose));

            W.DragOver += (s, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            W.Drop += (s, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) _ = Open(files); e.Handled = true; };
            _store.Failed += (k, ex) => { Log.Error($"drawing page {k.Page + 1} tile {k.X},{k.Y} at {k.Scale:0.###}", ex); W.Dispatcher.BeginInvoke(() => Say($"Part of page {k.Page + 1} could not be drawn: {ex.Message}", true)); W.Dispatcher.BeginInvoke(() => { var what = $"Part of page {k.Page + 1} could not be drawn."; if (Open_.FirstOrDefault(t => t.Doc == k.Doc) is { } t && !t.Troubles.Contains(what)) { t.Troubles.Add(what); if (t == Tab) Info(); } }); };
            Theme.Changed += Themed; W.Closed += (s, e) => Closed();

            if (settings["window"] is { Length: > 0 } w)
            {
                var n = w.Split(',').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray(); var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
                // Only if its header would still be on a screen: a monitor may have gone since.
                if (n[2] >= W.MinWidth && n[3] >= W.MinHeight && screens.Contains(new Point(n[0] + 100, n[1] + 20))) { W.WindowStartupLocation = WindowStartupLocation.Manual; W.Left = n[0]; W.Top = n[1]; W.Width = n[2]; W.Height = n[3]; }
            }
            ShowInfo(); Repaper(); Select(null); Say("Ready");
        }

        public void Say(string text, bool bad = false) { _wasSaid = null; _status.Text = text; _status.ToolTip = text; _status.SetResourceReference(TextBlock.ForegroundProperty, bad ? "RedFill" : "TextFill"); Log.Write((bad ? "PROBLEM " : "") + text); }

        // ---- opening and closing ----

        void Choose()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Title = "Open drawings", Filter = "PDFs and pictures|*.pdf;*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|PDF drawings (*.pdf)|*.pdf|All files (*.*)|*.*", Multiselect = true };
            if (d.ShowDialog(W) == true) _ = Open(d.FileNames);
        }

        public async Task Open(string[] files)
        {
            var problems = new List<string>(); DocTab? last = null; var clock = Stopwatch.StartNew();
            foreach (var name in files)
            {
                string file; try { file = Path.GetFullPath(name); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { problems.Add(name + ": not a file name"); continue; }
                if (Open_.FirstOrDefault(t => string.Equals(t.Doc.Path, file, StringComparison.OrdinalIgnoreCase)) is { } had) { last = had; continue; }
                if (!_opening.Add(file)) continue;
                try
                {
                    Say("Opening " + Path.GetFileName(file) + "...");
                    if (Snips.IsPicture(file)) { var picture = file; _opening.Remove(picture); file = await Task.Run(() => SnipPdf.From(picture)); }
                    if (Path.GetExtension(file).ToLowerInvariant() is ".dwg" or ".dxf") throw new InvalidDataException("DWG and DXF drawings can't be opened yet.");
                    var doc = await Task.Run(() => new PdfReview(file)); last = new DocTab(doc); last.Go(0, 0); Open_.Add(last); _settings.Used(file);
                    Log.Write($"opened {file}: {doc.PageCount} pages, first {doc.PageSize(0).Width / 72 * 25.4:0} x {doc.PageSize(0).Height / 72 * 25.4:0} mm, {clock.ElapsedMilliseconds} ms"); Select(last); if (last.Snip != null) Canvas.Natural(); _ = ReadDetails(last); _ = ReadMarks(last);
                }
                catch (Exception ex) { Log.Error("open " + file, ex); problems.Add(Path.GetFileName(file) + ": " + ex.Message); }
                finally { _opening.Remove(file); }
            }
            if (files.Length == 0) return;
            _settings.Save(); if (last != null) Select(last); else Select(Tab);
            if (problems.Count > 0) Say("Not opened: " + string.Join("   ", problems), true); else if (last != null) Say(Path.GetFileName(last.Doc.Path) + (last.Doc.PageCount == 1 ? ", 1 page" : $", {last.Doc.PageCount} pages"));
        }

        public void Close(DocTab tab) => _ = CloseTab(tab);

        async Task CloseTab(DocTab tab)
        {
            FinishWords(true); Commented(); if (tab.Saving) { Say("Still saving. Close it again in a moment."); return; } if (!await Settled(tab) || !Open_.Contains(tab)) return;
            var at = Open_.IndexOf(tab); Open_.Remove(tab); if (tab == Tab) Select(Open_.Count == 0 ? null : Open_[Math.Min(at, Open_.Count - 1)]); else Tabs();
            _store.Forget(tab.Doc); _ = Task.Run(tab.Doc.Dispose); Say("Closed " + Path.GetFileName(tab.Doc.Path));
        }

        void Closed()
        {
            _searching?.Cancel(); Theme.Changed -= Themed; var r = Frame.Normal; _settings["window"] = string.Join(",", new[] { r.Left, r.Top, r.Width, r.Height }.Select(n => n.ToString("0", CultureInfo.InvariantCulture)));
            Folded(); _settings.Save(); _store.Dispose(); Log.Write("closed");
        }

        public void Select(DocTab? tab)
        {
            _searching?.Cancel(); FinishWords(true); Commented(); _commentFor = null; if (tab != Tab) Canvas.Tool = null; Canvas.Show(tab); ShowState(); ShowPicked(); _bar.Visibility = _toolStrip.Visibility = tab == null ? Visibility.Collapsed : Visibility.Visible; var any = tab != null;
            foreach (var e in _needDoc) e.IsEnabled = any;
            W.Get<Border>("StartPage").Visibility = any ? Visibility.Collapsed : Visibility.Visible; W.Get<Border>("TabRow").Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            _filling = true; _pages.ItemsSource = tab == null ? null : Enumerable.Range(0, tab.Doc.PageCount).Select(i => new PageThumb(tab, i, _store, Canvas)).ToList(); _search.Text = tab?.Words ?? ""; _filling = false;
            Repaper(); if (!any) Recent(); Place(); W.Get<TextBox>("LayerFilter").Text = ""; Details(); Count(); W.Title = tab == null ? AppInfo.Name : Path.GetFileName(tab.Doc.Path) + " - " + AppInfo.Name; Canvas.Focus();
        }

        void Tabs()
        {
            _tabs.Children.Clear();
            foreach (var t in Open_)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal }; var name = Ui.Text(Path.GetFileName(t.Doc.Path) + (t.Marks.Dirty ? " *" : "")); name.MaxWidth = 260; name.TextTrimming = TextTrimming.CharacterEllipsis; row.Children.Add(name);
                var shut = Ui.Button(Ui.Glyph("M0,0 L7,7 M7,0 L0,7"), "QuietStyle", () => Close(t), "Close (Ctrl+W)"); shut.Height = 22; shut.Padding = new Thickness(6, 0, 6, 0); shut.Margin = new Thickness(6, 0, -4, 0); row.Children.Add(shut);
                var b = new ToggleButton { Content = row, IsChecked = t == Tab, ToolTip = t.Doc.Path, Focusable = false }; b.SetResourceReference(FrameworkElement.StyleProperty, "ToolStyle"); b.Margin = new Thickness(0, 0, 6, 0);
                b.Click += (s, e) => { if (t == Tab) b.IsChecked = true; else if (Open_.Contains(t)) Select(t); }; b.PreviewMouseDown += (s, e) => { if (e.ChangedButton == MouseButton.Middle) { Close(t); e.Handled = true; } }; _tabs.Children.Add(b);
            }
        }

        void Recent()
        {
            var list = W.Get<StackPanel>("Recent"); list.Children.Clear(); W.Get<TextBlock>("RecentTitle").Visibility = _settings.Recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (var file in _settings.Recent)
            {
                var text = new StackPanel(); text.Children.Add(Ui.Text(Path.GetFileName(file))); var where = Ui.Text(Path.GetDirectoryName(file) ?? "", "MutedFill", 11.5); where.TextTrimming = TextTrimming.CharacterEllipsis; text.Children.Add(where);
                var b = Ui.Button(text, "QuietStyle", () => _ = Open([file]), file); b.Height = 44; b.HorizontalContentAlignment = HorizontalAlignment.Left; list.Children.Add(b);
            }
        }

        // ---- the view ----

        void Step(int by) { if (Tab != null && Tab.Page + by >= 0 && Tab.Page + by < Tab.Doc.PageCount) Canvas.Go(Tab.Page + by, Tab.Turn); }

        void Place()
        {
            if (Tab == null) { _page.Text = _of.Text = _zoom.Text = ""; return; }
            if (!_page.IsKeyboardFocused || _page.Text == "") _page.Text = (Tab.Page + 1).ToString(); _of.Text = "of " + Tab.Doc.PageCount; if (_infoPage != Tab.Page) Info();
            _zoom.Text = (Tab.View.Zoom * 72 / 96 * 100).ToString("0") + "%"; // 100% is the size on paper
            if (_pages.SelectedIndex != Tab.Page && _pages.Items.Count > Tab.Page) { _filling = true; _pages.SelectedIndex = Tab.Page; _filling = false; _pages.ScrollIntoView(_pages.SelectedItem); }
        }

        internal void NextPaper() { if (Tab?.Snip != null) { SwapPaper(); return; } _settings["paper"] = _settings["paper"] switch { "original" => "dark", "dark" => "follow", _ => "original" }; Repaper(); }

        /// <summary>Straight between the drawing's own paper and dark. A snip keeps its own choice, and starts as it was on the screen.</summary>
        internal void SwapPaper() { var to = Canvas.Paper == Paper.Original ? "dark" : "original"; if (Tab is { Snip: not null } t) t.Paper = to; else _settings["paper"] = to; Repaper(); }

        void Themed() { if (_settings["paper"] == "follow") Repaper(); }

        internal void Repaper()
        {
            var how = Tab is { Snip: not null } own ? own.Paper ?? "original" : _settings["paper"]; var dark = how == "dark" || how == "follow" && Theme.Dark; var full = _settings["invert"] == "1"; _paper.Word().Text = "Paper: " + how switch { "original" => "Original", "dark" => "Dark", _ => "Follow theme" }; _paper.ToolTip = Ui.TipFor(_paper.Word().Text, "Ctrl+I", $"Goes round Original, Dark and Follow theme. {(Letters["canvas"] is { Length: 2 } k ? k + " goes" : "The Canvas shortcut goes")} straight between original and dark. Only the screen changes, never the file.");
            _invert.Word().Text = full ? "Full invert" : "Keep colours"; FitBar(); _invert.Visibility = dark ? Visibility.Visible : Visibility.Collapsed; _settings.Save();
            var now = !dark ? Paper.Original : full ? Paper.Inverted : Paper.Dark; var level = int.Parse(_settings["paper_level"]); if (now == Canvas.Paper && level == Canvas.Level) return;
            Canvas.SetPaper(now, level); foreach (PageThumb t in _pages.Items) t.Again(); Log.Write("paper " + now);
        }

        // ---- search ----

        internal async Task Look()
        {
            _searching?.Cancel(); if (Tab is not { Doc: ITextSource source } tab) return;
            var stop = _searching = new CancellationTokenSource(); var words = _search.Text.Trim(); tab.Words = words; tab.Hits = []; tab.Hit = -1; Canvas.Again(); if (words == "") { Count(); return; }
            var clock = Stopwatch.StartNew(); int start = tab.Page, pages = tab.Doc.PageCount;
            try
            {
                for (var i = 0; i < pages; i++)
                {
                    _found.Text = $"Page {i + 1} of {pages}, {tab.Hits.Count} found"; var n = i; var hits = await Task.Run(() => source.Find(n, words)); if (stop.IsCancellationRequested) return;
                    tab.Hits.AddRange(hits); if (tab.Hit < 0 && i >= start && hits.Count > 0) Canvas.ShowHit(tab.Hits.Count - hits.Count); else if (hits.Count > 0) Canvas.Again();
                }
                if (tab.Hit < 0 && tab.Hits.Count > 0) Canvas.ShowHit(0);
                Log.Write($"search over {pages} pages: {tab.Hits.Count} found, {clock.ElapsedMilliseconds} ms"); Count();
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Error("search", ex); Say("Search stopped: " + ex.Message, true); }
        }

        void Hop(int by) { if (Tab is not { Hits.Count: > 0 } t) return; Canvas.ShowHit((t.Hit + by + t.Hits.Count) % t.Hits.Count); Count(); }
        void Count() => _found.Text = Tab == null || Tab.Words == "" ? "" : Tab.Hits.Count == 0 ? "None found" : $"{Tab.Hit + 1} of {Tab.Hits.Count}";

        // ---- keys ----

        void Keys(object sender, KeyEventArgs e)
        {
            if (e.Handled) return; if (MarkKeys(e.Key == Key.System && e.SystemKey == Key.F10 ? Key.F10 : e.Key)) { e.Handled = true; return; } if (_entry != null) return;
            var ctrl = Keyboard.Modifiers == ModifierKeys.Control; var none = Keyboard.Modifiers == ModifierKeys.None; var typing = Keyboard.FocusedElement is TextBox; var done = true;
            switch (e.Key)
            {
                case Key.O when ctrl: Choose(); break;
                case Key.P when ctrl: PrintDialog()?.W.ShowDialog(); break;
                case Key.W when ctrl: if (Tab != null) Close(Tab); break;
                case Key.Tab when ctrl: if (Tab != null) Select(Open_[(Open_.IndexOf(Tab) + 1) % Open_.Count]); break;
                case Key.I when ctrl: NextPaper(); break;
                case Key.F when ctrl: _search.Focus(); _search.SelectAll(); break;
                case Key.R when ctrl: if (Tab != null) Canvas.Go(Tab.Page, Tab.Turn + 1); break;
                case Key.D0 or Key.NumPad0 when ctrl: Canvas.Glide(v => v.SetFit(FitMode.Page)); break;
                case Key.D2 or Key.NumPad2 when ctrl: Canvas.Glide(v => v.SetFit(FitMode.Width)); break;
                case Key.OemPlus or Key.Add when ctrl: Canvas.Glide(v => v.ZoomAt(v.Width / 2, v.Height / 2, 1.25)); break;
                case Key.OemMinus or Key.Subtract when ctrl: Canvas.Glide(v => v.ZoomAt(v.Width / 2, v.Height / 2, 0.8)); break;
                case Key.F3: Hop(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1); break;
                case Key.PageUp: Step(-1); break;
                case Key.PageDown: Step(1); break;
                                case Key.Escape: // never closes the tool
                    Letters.Forget(); Say_Letters(""); if (Canvas.ZoomWindow) { Canvas.ZoomWindow = false; _window.IsChecked = false; } else if (_search.IsKeyboardFocused) { _search.Text = ""; Canvas.Focus(); } break;
                default: done = none && !typing && Letter(e.Key); break;
            }
            e.Handled = done;
        }

        void CopyDebug()
        {
            try
            {
                var text = $"{AppInfo.Name} {AppInfo.Version}, theme {_settings["theme"]}, paper {Canvas.Paper}, {Open_.Count} open, tiles {_store.Bytes / 1048576} MB, screen {VisualTreeHelper.GetDpi(W).DpiScaleX:0.##}x\r\n" + (File.Exists(Log.FilePath) ? File.ReadAllText(Log.FilePath) : "");
                Clipboard.SetText(text.Length > 100000 ? text[..200] + "\r\n...\r\n" + text[^99000..] : text); Say("Debug log copied");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException) { Say("The log could not be copied: " + ex.Message, true); }
        }
    }
}
