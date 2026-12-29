using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    /// <summary>One layer in the list.</summary>
    sealed class LayerRow(Layer layer, Action changed) : INotifyPropertyChanged
    {
        bool _shown = layer.Shown;
        public event PropertyChangedEventHandler? PropertyChanged;
        public int Index => layer.Index; public string Name => layer.Name; public bool Free => !layer.Locked;
        public bool Shown { get => _shown; set { if (_shown == value) return; _shown = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Shown))); changed(); } }
    }

    /// <summary>The panels: pages, bookmarks and layers on the left, properties and warnings on the right.</summary>
    sealed partial class MainWindow
    {
        readonly Dictionary<string, ToggleButton> _sides = []; string _side = "Pages"; readonly DispatcherTimer _switch = new() { Interval = TimeSpan.FromMilliseconds(200) }; bool _switching; readonly HashSet<DocTab> _toSwitch = [];

        void Panels()
        {
            var tabs = W.Get<WrapPanel>("SideTabs"); var rail = W.Get<StackPanel>("RailButtons"); var shut = Ui.Button(Ui.Face("M7,2 L1.5,7.5 L7,13 M13,2 L7.5,7.5 L13,13", ""), "QuietStyle", () => Fold(true)); shut.Height = 26; shut.Padding = new Thickness(5, 0, 5, 0); Tip(shut, "side"); W.Get<Border>("SideFold").Child = shut;
            var open = Ui.Button(Ui.Face("M2,2 L7.5,7.5 L2,13 M8,2 L13.5,7.5 L8,13", ""), "QuietStyle", () => Fold(false)); open.Padding = new Thickness(0); open.Height = 30; open.Margin = new Thickness(0, 0, 0, 6); Tip(open, "side"); rail.Children.Add(open);
            foreach (var name in new[] { "Pages", "Bookmarks", "Layers", "Markups" })
            {
                var b = new ToggleButton { Content = name }; b.SetResourceReference(FrameworkElement.StyleProperty, "ToolStyle"); b.Height = 26; b.FontSize = 12; b.Padding = new Thickness(6, 0, 6, 0); b.Margin = new Thickness(0, 0, 4, 4); b.Click += (s, e) => Side(name); tabs.Children.Add(b); _sides[name] = b;
                var up = Ui.Button(new TextBlock { Text = name, LayoutTransform = new System.Windows.Media.RotateTransform(-90) }, "ButtonStyle", () => { Side(name); Fold(false); }); up.Height = double.NaN; up.Width = 28; up.Padding = new Thickness(0, 12, 0, 12); up.FontSize = 12.5; up.Margin = new Thickness(0, 0, 0, 6); rail.Children.Add(up); _rail[name] = up;
            }
            _slide.Tick += (s, e) => Slide(); if (_settings["panel"] == "0") { _settings["panel"] = "210"; _settings["panel_open"] = "0"; } /* how a hidden panel was kept before 0.5 */ _folded = _settings["panel_open"] == "0"; _pagesColumn.Width = new GridLength(_folded ? Rail : Wide); Folded_();
            Side("Pages"); W.Get<TreeView>("Marks").SelectedItemChanged += (s, e) => { if (e.NewValue is Bookmark { Page: >= 0 } b && Tab != null) Canvas.Go(b.Page, Tab.Turn); };
            var filter = W.Get<TextBox>("LayerFilter"); filter.TextChanged += (s, e) => LayerList(); var all = W.Get<StackPanel>("LayerButtons");
            foreach (var (text, on) in new[] { ("Show all", true), ("Hide all", false) })
            {
                var b = Ui.Button(text, "ButtonStyle", () => { foreach (LayerRow r in W.Get<ListBox>("LayerRows").Items) if (r.Free) r.Shown = on; }, "The layers listed below"); b.Height = 26; b.FontSize = 12; b.Margin = new Thickness(0, 0, 6, 0); all.Children.Add(b);
            }
            _switch.Tick += (s, e) => { _switch.Stop(); _ = SwitchLayers(); };
        }

        // ---- folding the panel away ----

        const double Rail = 38; readonly Dictionary<string, Button> _rail = []; bool _folded; double _slideFrom, _slideTo; long _slideStart; readonly DispatcherTimer _slide = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(12) };
        double Wide => Math.Clamp(int.Parse(_settings["side_width"]), 170, 600);
        internal bool IsFolded => _folded && !_slide.IsEnabled;

        /// <summary>Keeps how wide it is for next time.</summary>
        void Folded() { if (!_folded && !_slide.IsEnabled && _pagesColumn.ActualWidth > 0) _settings["side_width"] = ((int)Math.Clamp(_pagesColumn.ActualWidth, 170, 600)).ToString(); }

        /// <summary>Slides the panel out to the left and leaves its names on a strip, or brings it back. Its contents keep their width on the way, so nothing is laid out again.</summary>
        internal void Fold(bool shut)
        {
            if (shut == _folded) return; Folded(); _folded = shut; _settings["panel_open"] = shut ? "0" : "1"; _settings.Save(); var panel = W.Get<DockPanel>("SidePanel"); panel.Visibility = Visibility.Visible; panel.Width = Wide; panel.HorizontalAlignment = HorizontalAlignment.Right; W.Get<Border>("Rail").Visibility = Visibility.Collapsed; W.Get<GridSplitter>("Splitter").Visibility = Visibility.Collapsed;
            _slideFrom = _pagesColumn.ActualWidth; _slideTo = shut ? Rail : Wide; _slideStart = System.Diagnostics.Stopwatch.GetTimestamp(); _slide.Start();
        }

        void Slide()
        {
            var t = Math.Min(1, System.Diagnostics.Stopwatch.GetElapsedTime(_slideStart).TotalSeconds / 0.24); _pagesColumn.Width = new GridLength(_slideFrom + (_slideTo - _slideFrom) * (1 - Math.Pow(1 - t, 3))); if (t >= 1) { _slide.Stop(); Folded_(); }
        }

        void Folded_()
        {
            var panel = W.Get<DockPanel>("SidePanel"); panel.Width = double.NaN; panel.HorizontalAlignment = HorizontalAlignment.Stretch; panel.Visibility = _folded ? Visibility.Collapsed : Visibility.Visible; W.Get<Border>("Rail").Visibility = _folded ? Visibility.Visible : Visibility.Collapsed; W.Get<GridSplitter>("Splitter").Visibility = _folded ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>A section's name, with how many it holds, on its tab and on the strip.</summary>
        void Named(string side, string text) { _sides[side].Content = text; ((TextBlock)_rail[side].Content).Text = text; }

        internal void Side(string name) { _side = name; foreach (var (n, b) in _sides) b.IsChecked = n == name; W.Get<ListBox>("Pages").Visibility = name == "Pages" ? Visibility.Visible : Visibility.Collapsed; W.Get<Grid>("MarksPanel").Visibility = name == "Bookmarks" ? Visibility.Visible : Visibility.Collapsed; W.Get<DockPanel>("LayersPanel").Visibility = name == "Layers" ? Visibility.Visible : Visibility.Collapsed; W.Get<DockPanel>("MarkupsPanel").Visibility = name == "Markups" ? Visibility.Visible : Visibility.Collapsed; }

        async Task ReadDetails(DocTab tab)
        {
            if (tab.Doc is not IDetails source) return;
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew(); var d = await Task.Run(source.Read); tab.Rows = d.Layers.Select(l => new LayerRow(l, () => LayerChanged(tab))).ToList(); tab.Details = d; if (tab == Tab) Details();
                Log.Write($"details of {Path.GetFileName(tab.Doc.Path)}: {d.Bookmarks.Count} top bookmarks, {d.Layers.Count} layers ({d.Layers.Count(l => !l.Shown)} off), {clock.ElapsedMilliseconds} ms" + string.Concat(d.Warnings.Select(w => "\r\n    warning: " + w)));
            }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Error("details", ex); tab.Troubles.Add("The properties could not be read: " + ex.Message); if (tab == Tab) Details(); }
        }

        /// <summary>Fills the panels for the drawing on show.</summary>
        void Details()
        {
            var d = Tab?.Details; W.Get<TreeView>("Marks").ItemsSource = d?.Bookmarks; Empty("NoMarks", d == null ? "Reading..." : d.Bookmarks.Count == 0 ? "This drawing has no bookmarks." : ""); LayerList(); MarkupList(); Info();
            Named("Layers", d is { Layers.Count: > 0 } ? $"Layers ({d.Layers.Count})" : "Layers");
        }

        void Empty(string name, string text) { var t = W.Get<TextBlock>(name); t.Text = text; t.Visibility = text == "" ? Visibility.Collapsed : Visibility.Visible; }

        void LayerList()
        {
            var words = W.Get<TextBox>("LayerFilter").Text.Trim(); var rows = Tab?.Rows; W.Get<ListBox>("LayerRows").ItemsSource = rows?.Where(r => r.Name.Contains(words, StringComparison.CurrentCultureIgnoreCase)).ToList();
            var any = rows is { Count: > 0 }; W.Get<StackPanel>("LayerTools").Visibility = any ? Visibility.Visible : Visibility.Collapsed; Empty("NoLayers", Tab?.Details == null ? "Reading..." : any ? "" : "This drawing has no layers. Layers are only there when the PDF was made with them.");
        }

        // Several ticks close together are done as one change.
        void LayerChanged(DocTab tab) { _toSwitch.Add(tab); _switch.Stop(); _switch.Start(); }

        async Task SwitchLayers()
        {
            if (_switching) { _switch.Start(); return; }
            foreach (var tab in _toSwitch.ToList()) { _toSwitch.Remove(tab); if (Open_.Contains(tab)) await SwitchLayers(tab); }
        }

        async Task SwitchLayers(DocTab tab)
        {
            if (tab is not { Doc: ILayers source, Rows: { } rows }) return; var want = rows.Where(r => r.Shown).Select(r => r.Index).ToHashSet(); if (tab.ShownNow != null && want.SetEquals(tab.ShownNow)) return; _switching = true;
            try { var clock = System.Diagnostics.Stopwatch.StartNew(); await Task.Run(() => source.ShowLayers(want)); tab.ShownNow = want; if (tab == Tab) { Canvas.Settle(); foreach (PageThumb t in _pages.Items) t.Again(); } Log.Write($"layers: {want.Count} of {rows.Count} shown, {clock.ElapsedMilliseconds} ms"); Say(want.Count == rows.Count ? "All layers shown" : $"{rows.Count - want.Count} of {rows.Count} layers hidden, on screen and in prints"); }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { Log.Error("layers", ex); Say("The layers could not be switched: " + ex.Message, true); }
            finally { _switching = false; }
        }

        // ---- properties and warnings ----

        int _infoPage = -1;
        void ShowInfo() { var on = _info.IsChecked == true; _settings["info"] = on ? "1" : "0"; W.Get<ColumnDefinition>("InfoColumn").Width = new GridLength(on ? 290 : 0); Info(); }

        void Info()
        {
            var problems = (Tab?.Details?.Warnings ?? []).Concat(Tab?.Troubles ?? []).ToList(); _info.Word().Text = problems.Count == 0 ? "Info" : $"Info ({problems.Count})"; FitBar(); _infoPage = Tab?.Page ?? -1; if (_info.IsChecked != true) return;
            var list = W.Get<StackPanel>("InfoList"); list.Children.Clear(); if (Tab is not { } t) return;
            void Heading(string text, string tick) { var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 20, 0, 10) }; var bar = new Border { Width = 4, Height = 16, Margin = new Thickness(0, 0, 8, 0) }; bar.SetResourceReference(Border.BackgroundProperty, tick); row.Children.Add(bar); var h = Ui.Text(text, "TextFill", 15); h.FontWeight = FontWeights.SemiBold; row.Children.Add(h); list.Children.Add(row); }
            void Fact(string name, string value) { var n = Ui.Text(name, "MutedFill", 11.5); var v = Ui.Text(value, "TextFill", 13); v.TextWrapping = TextWrapping.Wrap; v.Margin = new Thickness(0, 1, 0, 9); list.Children.Add(n); list.Children.Add(v); }
            Heading("Warnings", problems.Count > 0 ? "OrangeFill" : "BlueFill"); if (problems.Count == 0) list.Children.Add(Ui.Text(t.Details == null ? "Reading..." : "Nothing to warn about.", "MutedFill")); foreach (var p in problems) { var v = Ui.Text(p); v.TextWrapping = TextWrapping.Wrap; v.Margin = new Thickness(0, 0, 0, 10); list.Children.Add(v); }
            Heading("This page", "BlueFill"); var s = t.Doc.PageSize(t.Page); double w = Sheets.Mm(s.Width), h = Sheets.Mm(s.Height); Fact("Size", $"{w:0} x {h:0} mm" + (Sheets.Name(w, h) is { Length: > 0 } iso ? ", " + iso : ""));
            if (t.Details != null) { Heading("File", "BlueFill"); foreach (var (name, value) in t.Details.Facts) Fact(name, value); }
        }

        // ---- windows over this one ----

        internal void Limit() => _store.Limit = long.Parse(_settings["cache_mb"]) << 20;
        /// <summary>Markups are printed as they are now, saved or not, from a copy in memory. Hidden ones are left out.</summary>
        internal PrintWindow? PrintDialog()
        {
            FinishWords(true); if (Tab is not { } t) return null; var doc = t.Doc;
            var shown = t.Marks.Now.Where(m => !t.HiddenOurs.Contains(m.Id)).ToList(); if (shown.Count > 0 && doc is IMarkupStore store) try { System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait; doc = store.With(shown); } catch (Exception ex) { Log.Error("print", ex); Say("The markups could not be got ready for printing: " + ex.Message, true); return null; } finally { System.Windows.Input.Mouse.OverrideCursor = null; }
            var w = new PrintWindow(this, doc, t.Page, _settings, _store, _settings["invert"] == "1" ? Paper.Inverted : Paper.Dark, Canvas.Level); if (doc != t.Doc) w.W.Closed += (s, e) => { _store.Forget(doc); Task.Run(doc.Dispose); }; return w;
        }

        /// <summary>The frame of the window over this one, while there is one.</summary>
        internal Chrome? Over;

        /// <summary>Brings the window up from the taskbar, a shrunk bar or behind others.</summary>
        public void Front() { if (Over is { Parked: true }) Over.Toggle(); else if (Frame.Parked) Frame.Toggle(); if (W.WindowState == WindowState.Minimized) W.WindowState = WindowState.Normal; W.Activate(); if (!Frame.Parked) { W.Topmost = true; W.Topmost = false; } }
    }
}
