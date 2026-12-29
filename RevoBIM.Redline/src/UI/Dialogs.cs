using System;
using System.Collections.Generic;
using System.Drawing.Printing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    /// <summary>A window over the main one, with the same frame.</summary>
    class Dialog
    {
        public Window W { get; } protected FrameworkElement Body { get; } protected Settings Settings { get; }
        readonly TextBlock _note;

        protected Dialog(string heading, string layout, double width, MainWindow owner, Settings settings) : this(heading, Ui.Load<FrameworkElement>(layout), width, owner, settings) { }

        protected Dialog(string heading, FrameworkElement body, double width, MainWindow owner, Settings settings)
        {
            Settings = settings; W = Ui.Load<Window>("Dialog.xaml"); W.Title = AppInfo.Name + " - " + heading; W.Width = width; W.Get<TextBlock>("Heading").Text = heading; _note = W.Get<TextBlock>("Note");
            Body = body; W.Get<Border>("Body").Child = Body; owner.Over = new Chrome(W, settings, owner.Frame); W.Closed += (s, e) => owner.Over = null;
            // Centring on a shrunk owner would put it off the bottom of the screen.
            if (owner.W.IsVisible) W.Owner = owner.W; W.WindowStartupLocation = W.Owner != null && !owner.Frame.Parked ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        }

        protected Button AddButton(string text, string style, Action click) { var b = Ui.Button(text, style, click); b.Margin = new Thickness(8, 0, 0, 0); W.Get<StackPanel>("Buttons").Children.Add(b); return b; }
        protected void Note(string text, bool bad = false) { _note.Text = text; _note.SetResourceReference(TextBlock.ForegroundProperty, bad ? "RedFill" : "TextFill"); }
        protected ComboBox Combo(string name) => Body.Get<ComboBox>(name);
    }

    enum Answer { Cancel, Save, Leave }

    /// <summary>Asked when a drawing with unsaved markups is closed.</summary>
    sealed class AskWindow : Dialog
    {
        public Answer Answer { get; private set; }

        public AskWindow(MainWindow owner, Settings settings, string name) : base("Save the markups?", Words(name), 460, owner, settings)
        {
            void End(Answer a) { Answer = a; W.Close(); }
            AddButton("Cancel", "ButtonStyle", () => End(Answer.Cancel)).IsCancel = true; AddButton("Don't save", "ButtonStyle", () => End(Answer.Leave)); AddButton("Save", "BlueStyle", () => End(Answer.Save)).IsDefault = true;
        }

        static TextBlock Words(string name) { var t = Ui.Text(name + " has markups that have not been saved."); t.TextWrapping = TextWrapping.Wrap; return t; }
    }

    /// <summary>Every change shows at once in the window behind.</summary>
    sealed class SettingsWindow : Dialog
    {
        public SettingsWindow(MainWindow owner, Settings settings) : base("Settings", "SettingsView.xaml", 880, owner, settings)
        {
            void Choice(string name, string key, Action changed, params (string Value, string Text)[] options)
            {
                var c = Combo(name); foreach (var o in options) c.Items.Add(o.Text); c.SelectedIndex = Math.Max(0, Array.FindIndex(options, o => o.Value == settings[key]));
                c.SelectionChanged += (s, e) => { if (c.SelectedIndex < 0) return; settings[key] = options[c.SelectedIndex].Value; settings.Save(); changed(); };
            }
            Choice("Theme", "theme", () => Theme.Apply(settings["theme"]), ("follow", "Auto, the same as Windows"), ("dark", "Dark"), ("light", "Light"));
            Choice("Paper", "paper", owner.Repaper, ("original", "Original"), ("dark", "Dark"), ("follow", "Follow the window colours"));
            Choice("Invert", "invert", owner.Repaper, ("0", "Keep colours: red stays red"), ("1", "Full invert: every colour becomes its opposite"));
            Choice("Memory", "cache_mb", owner.Limit, ("512", "512 MB"), ("1024", "1 GB"), ("2048", "2 GB"), ("4096", "4 GB")); if (Combo("Memory").SelectedIndex == 0 && settings["cache_mb"] != "512") Combo("Memory").SelectedIndex = -1; // a value typed into the file
            var name = Body.Get<TextBox>("Author"); name.Text = settings["author"] is { Length: > 0 } a ? a : Environment.UserName; name.TextChanged += (s, e) => { settings["author"] = name.Text.Trim(); settings.Save(); };
            var dark = Body.Get<Slider>("Dark"); void Show() { var v = (byte)dark.Value; Body.Get<Border>("Swatch").Background = new SolidColorBrush(Color.FromRgb(v, v, v)); Body.Get<TextBlock>("Level").Text = $"{v}-{v}-{v}"; }
            dark.Value = int.Parse(settings["paper_level"]); Show(); dark.ValueChanged += (s, e) => { settings["paper_level"] = ((int)dark.Value).ToString(); Show(); owner.Repaper(); };
            Note("Changes are kept as you make them."); ShortcutRows(owner.Letters); Links(owner, settings);
            var close = AddButton("Close", "BlueStyle", W.Close); close.IsDefault = close.IsCancel = true;
        }

        void ShortcutRows(Shortcuts letters)
        {
            const string how = "Two letters, pressed one after the other over the drawing, as in Revit. Empty means none."; var rows = Body.Get<StackPanel>("KeyRows"); var note = Body.Get<TextBlock>("KeyNote"); note.Text = how; var boxes = new Dictionary<string, TextBox>(); var filling = false;
            void Tell(string? wrong) { note.Text = wrong ?? how; note.SetResourceReference(TextBlock.ForegroundProperty, wrong == null ? "MutedFill" : "RedFill"); }
            void Fill() { filling = true; foreach (var (id, b) in boxes) b.Text = letters[id]; filling = false; }
            foreach (var c in Commands.All)
            {
                var box = new TextBox { Width = 58, MaxLength = 2, MaxLines = 1, Padding = new Thickness(6, 3, 6, 3), CharacterCasing = CharacterCasing.Upper, TextAlignment = TextAlignment.Center }; System.Windows.Automation.AutomationProperties.SetName(box, c.Name + " shortcut"); boxes[c.Id] = box;
                box.TextChanged += (s, e) => { if (filling || box.Text.Length == 1) return; Tell(letters.Set(c.Id, box.Text)); }; box.GotKeyboardFocus += (s, e) => box.SelectAll(); box.LostKeyboardFocus += (s, e) => { if (box.Text != letters[c.Id]) Fill(); };
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4), ToolTip = Ui.TipFor(c.Name, c.Also, c.Tip) }; DockPanel.SetDock(box, Dock.Right); row.Children.Add(box); if (c.Also != "") { var also = Ui.Text(c.Also, "MutedFill", 12); also.Margin = new Thickness(0, 0, 12, 0); DockPanel.SetDock(also, Dock.Right); row.Children.Add(also); } row.Children.Add(Ui.Text(c.Name)); rows.Children.Add(row);
            }
            Fill(); var usual = Ui.Button("Put back the usual ones", "ButtonStyle", () => { letters.Usual(); Fill(); Tell(null); }); usual.Height = 26; usual.FontSize = 12; Body.Get<StackPanel>("KeyButtons").Children.Add(usual);
        }

        void Links(MainWindow owner, Settings settings)
        {
            var on = Body.Get<CheckBox>("Snip"); var key = Body.Get<TextBox>("SnipKey"); on.IsChecked = settings["snip"] == "1"; key.Text = settings["snip_key"]; key.IsEnabled = on.IsChecked == true;
            void Use() { settings.Save(); owner.Retip(); var start = settings["snip"] == "1"; _ = Task.Run(() => { try { WindowsLinks.AtSignIn(start); Snipper.Follow(settings); } catch (Exception ex) { Log.Error("snipping", ex); } }); }
            on.Click += (s, e) => { settings["snip"] = on.IsChecked == true ? "1" : "0"; key.IsEnabled = on.IsChecked == true; Use(); Note(on.IsChecked == true ? "Snipping is on, and starts when you sign in to Windows." : "Snipping is off."); };
            key.PreviewKeyDown += (s, e) =>
            {
                var k = e.Key == Key.System ? e.SystemKey : e.Key; if (k is Key.Tab or Key.Escape) return; e.Handled = true; var m = Keyboard.Modifiers; var win = Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin);
                if (k is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin) return;
                var text = (m.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (m.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") + (m.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + (win ? "Win+" : "") + Keyboard_.Named(k);
                if (HotKey.Read(text) is not { } hot) { Note(text + " can't be used. Try letters, numbers, F keys or PrtSc, with Ctrl, Alt or Win.", true); return; } if (hot.ToString() == settings["snip_key"]) return; if (!Snipper.Free(hot)) { Note($"{hot} is already used by another program.", true); return; }
                settings["snip_key"] = key.Text = hot.ToString(); Use(); Note($"{hot} now snips the screen.");
            };
            if (settings["snip"] == "1" && Snipper.Waiting) Note($"{settings["snip_key"]} is used by another program, so it does not snip here yet. Free it there, or choose another.", true);
            var now = Body.Get<TextBlock>("PdfNow"); void Show() => now.Text = WindowsLinks.OpensPdfs ? "PDFs open in Redline when you double-click them." : "PDFs open in another program when you double-click them. Only you can change that, in Windows Settings: choose Set default beside Redline.";
            Show(); W.Activated += (s, e) => Show(); var b = Ui.Button("Open PDFs with Redline...", "ButtonStyle", () => { try { WindowsLinks.Choose(); } catch (Exception ex) { Log.Error("default app", ex); Note("Windows Settings did not open: " + ex.Message, true); } }); Body.Get<StackPanel>("PdfButton").Children.Add(b);
        }
    }

    /// <summary>The list of two-letter shortcuts in Settings, and what Windows is told.</summary>
    static class Keyboard_ { public static string Named(Key k) => k is >= Key.D0 and <= Key.D9 ? ((char)('0' + (k - Key.D0))).ToString() : k == Key.Snapshot ? "PrtSc" : k.ToString(); }

    sealed class PrintWindow : Dialog
    {
        readonly IReviewDocument _doc; readonly int _page; readonly TileStore _store; readonly MainWindow _owner; readonly Paper _dark; readonly int _level; readonly Button _print, _close; readonly TextBox _pages, _percent, _copies; CancellationTokenSource? _running; int _asked; bool _filling;
        List<PrintPaper> _papers = []; string _printer = "";

        public PrintWindow(MainWindow owner, IReviewDocument doc, int page, Settings settings, TileStore store, Paper dark, int level) : base("Print", "Print.xaml", 780, owner, settings)
        {
            _owner = owner; _doc = doc; _page = page; _store = store; _dark = dark; _level = level; _pages = Body.Get<TextBox>("Pages"); _percent = Body.Get<TextBox>("Percent"); _copies = Body.Get<TextBox>("Copies"); _pages.Text = doc.PageCount == 1 ? "1" : "1-" + doc.PageCount;
            foreach (var t in new[] { "Fit inside the margins", "Actual size, 100%", "Half size, 50% (A1 to A3)", "Quarter size, 25%", "Other" }) Combo("Size").Items.Add(t);
            var had = settings["print_size"]; Combo("Size").SelectedIndex = had switch { "fit" => 0, "100" => 1, "50" => 2, "25" => 3, _ => 4 }; _percent.Text = had == "fit" ? "50" : had;
            var quick = Body.Get<StackPanel>("Quick"); foreach (var (text, pages) in new[] { ("All pages", _pages.Text), ("This page", (page + 1).ToString()) }) { var b = Ui.Button(text, "ButtonStyle", () => _pages.Text = pages); b.Height = 28; b.Margin = new Thickness(0, 0, 8, 0); quick.Children.Add(b); }
            _close = AddButton("Close", "ButtonStyle", () => { if (_running != null) { _running.Cancel(); Note("Stopping..."); } else W.Close(); }); _close.IsCancel = true; _print = AddButton("Print", "BlueStyle", () => _ = Print()); _print.IsDefault = true;
            Combo("Printer").SelectionChanged += (s, e) => _ = AskPrinter(); Combo("Paper").SelectionChanged += (s, e) => Work(); Combo("Size").SelectionChanged += (s, e) => Work();
            foreach (var t in new[] { _pages, _percent, _copies }) t.TextChanged += (s, e) => Work(); Body.Get<CheckBox>("Dark").Click += (s, e) => Work(); W.Closing += (s, e) => { if (_running != null) { _running.Cancel(); e.Cancel = true; } };
            Work(); W.Loaded += (s, e) => _ = AskPrinters();
        }

        async Task AskPrinters()
        {
            try
            {
                Note("Looking for printers..."); var (all, usual) = await Task.Run(() => (PrinterSettings.InstalledPrinters.Cast<string>().ToList(), new PrinterSettings().PrinterName));
                if (all.Count == 0) { Note("No printer is set up in Windows.", true); return; }
                foreach (var p in all) Combo("Printer").Items.Add(p); Combo("Printer").SelectedItem = all.Contains(Settings["printer"]) ? Settings["printer"] : all.Contains(usual) ? usual : all[0];
            }
            catch (Exception ex) { Log.Error("printers", ex); Note("The printers could not be listed: " + ex.Message, true); }
        }

        async Task AskPrinter()
        {
            if (Combo("Printer").SelectedItem is not string name) return; var mine = ++_asked; _papers = []; Combo("Paper").Items.Clear(); Note("Asking " + name + " for its paper sizes..."); Work();
            try
            {
                var papers = await Task.Run(() => Printing.Papers(name)); if (mine != _asked) return; if (papers.Count == 0) { Note("This printer gives no paper sizes.", true); return; }
                _papers = papers; _printer = name; _filling = true; foreach (var p in papers) Combo("Paper").Items.Add($"{p.Name}  ({p.Mm.Width:0} x {p.Mm.Height:0} mm)");
                var s = _doc.PageSize(_page); var sheet = Sheets.Name(Sheets.Mm(s.Width), Sheets.Mm(s.Height)).Split(' ')[0]; int Find(string iso) => iso == "" ? -1 : papers.FindIndex(p => Sheets.Name(p.Mm.Width, p.Mm.Height).Split(' ')[0] == iso);
                var last = papers.FindIndex(p => p.Name == Settings["print_paper"]); Combo("Paper").SelectedIndex = new[] { last, Find(sheet), Find("A3"), Find("A4"), 0 }.First(i => i >= 0); _filling = false; Note(""); Work();
            }
            catch (Exception ex) { if (mine != _asked) return; _filling = false; Log.Error("printer " + name, ex); Note(name + ": " + ex.Message, true); }
        }

        /// <summary>The job as the window stands, or null with the reason.</summary>
        internal PrintJob? Job(out string why)
        {
            var at = Combo("Paper").SelectedIndex; why = ""; if (at < 0 || at >= _papers.Count) return null;
            if (PrintPlan.Pages(_pages.Text, _doc.PageCount) is not { } pages) { why = $"Pages: type numbers from 1 to {_doc.PageCount}, such as 1-3, 7."; return null; }
            if (!int.TryParse(_copies.Text, out var copies) || copies is < 1 or > 99) { why = "Copies: type a number from 1 to 99."; return null; }
            double? percent = Combo("Size").SelectedIndex switch { 0 => null, 1 => 100, 2 => 50, 3 => 25, _ => double.TryParse(_percent.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var p) && p is >= 1 and <= 1000 ? p : -1 };
            if (percent < 0) { why = "Size: type a percentage from 1 to 1000."; return null; }
            return new PrintJob(_doc, pages, _printer, _papers[at], percent, copies, Body.Get<CheckBox>("Dark").IsChecked == true ? _dark : Paper.Original, _level);
        }

        void Work()
        {
            if (_filling) return; Body.Get<StackPanel>("Other").Visibility = Combo("Size").SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
            var result = Body.Get<TextBlock>("Result"); var job = Job(out var why); if (_print != null) _print.IsEnabled = job != null && _running == null; Body.Get<Border>("Preview").Child = null;
            if (job == null) { result.Text = why; result.SetResourceReference(TextBlock.ForegroundProperty, "RedFill"); return; }
            var all = job.Pages.Select(p => Printing.Place(job, p)).ToList(); var cut = all.Count(p => p.Cut); var one = all[0]; var many = all.Select(p => Math.Round(p.Percent, 1)).Distinct().Count() > 1;
            result.Text = $"{(many ? "Sheets of different sizes. The first is at " : "Printed at ")}{one.Percent:0.#}%, {PrintPlan.Scale(one.Percent)}." + (cut > 0 ? $" {(cut == 1 && all.Count == 1 ? "The sheet is" : $"{cut} of {all.Count} sheets are")} bigger than the paper, so the edges will be cut off." : all.Any(p => p.Edge) ? " The sheet reaches the very edge, where this printer can't print." : "");
            result.SetResourceReference(TextBlock.ForegroundProperty, cut > 0 ? "OrangeFill" : "TextFill"); _ = Preview(job, one);
        }

        int _previews;
        async Task Preview(PrintJob job, Placed place)
        {
            var mine = ++_previews; await Task.Delay(120); if (mine != _previews) return;
            try
            {
                var picture = await Task.Run(() => _store.Small(job.Doc, job.Pages[0], 0, 700, job.Colours, job.Level)); if (mine != _previews) return;
                var sheet = new Canvas { Width = place.Paper.Width, Height = place.Paper.Height, Background = Brushes.White, ClipToBounds = true }; var image = new Image { Source = picture, Width = place.On.Width, Height = place.On.Height, Stretch = Stretch.Fill }; Canvas.SetLeft(image, place.On.X); Canvas.SetTop(image, place.On.Y); sheet.Children.Add(image);
                Body.Get<Border>("Preview").Child = new Viewbox { Child = sheet };
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Error("print preview", ex); }
        }

        internal async Task Print()
        {
            if (Job(out _) is not { } job || _running != null) return;
            Settings["printer"] = job.Printer; Settings["print_paper"] = job.Paper.Name; Settings["print_size"] = job.Percent is { } p ? p.ToString("0.##", CultureInfo.InvariantCulture) : "fit"; Settings.Save();
            var stop = _running = new CancellationTokenSource(); _print.IsEnabled = Body.Get<StackPanel>("Choices").IsEnabled = false; _close.Content = "Stop"; var clock = System.Diagnostics.Stopwatch.StartNew(); var done = false;
            try
            {
                await Task.Run(() => Printing.Run(job, i => W.Dispatcher.BeginInvoke(() => { if (!stop.IsCancellationRequested) Note($"Printing page {i + 1} of {job.Pages.Count}..."); }), stop.Token)); done = true;
                _owner.Say($"{job.Pages.Count} page{(job.Pages.Count == 1 ? "" : "s")} sent to {job.Printer}"); Log.Write($"print: {job.Pages.Count} pages on {job.Paper.Name}, {job.Percent?.ToString("0.##") ?? "fit"}, {job.Colours}, {clock.ElapsedMilliseconds} ms");
            }
            catch (OperationCanceledException) { Note("Printing was stopped."); }
            catch (Exception ex) { Log.Error("print", ex); Note("It did not print: " + ex.Message, true); }
            finally { _running = null; Body.Get<StackPanel>("Choices").IsEnabled = true; _print.IsEnabled = true; _close.Content = "Close"; }
            if (done) W.Close();
        }
    }
}
