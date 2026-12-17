using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Document = Autodesk.Revit.DB.Document;
using ElementId = Autodesk.Revit.DB.ElementId;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;
using UIApplication = Autodesk.Revit.UI.UIApplication;
using RevoBIM.Helpers;
using RevoBIM.Tools.ClickToRvt;

using Grid = System.Windows.Controls.Grid;
using Path = System.Windows.Shapes.Path;
using Rectangle = System.Windows.Shapes.Rectangle;
using Polygon = System.Windows.Shapes.Polygon;
using Shape = System.Windows.Shapes.Shape;




using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;


namespace RevoBIM.UI.ClickToRvt
{
    /// <summary>Files, theme and chrome shared by the Click to RVT Element windows. Port of the top of c2r_ui.py.</summary>
    public static class C2rUi
    {
        /// <summary>Tool version (pyRevit 2.1.0; 2.1.1 is the C# port).</summary>
        public const string Version = "2.2.2";
        private const string LayoutPrefix = "RevoBIM.UI.ClickToRvt.Layouts.";

        public static string SettingsPath => System.IO.Path.Combine(RevoBuild.DataDir(), "click_to_rvt.txt");
        public static string DebugPath => System.IO.Path.Combine(RevoBuild.DataDir(), "click_to_rvt_debug.txt");
        public static string ErrorPath => System.IO.Path.Combine(RevoBuild.DataDir(), "click_to_rvt_error.txt");

        /// <summary>Shared by both windows, so two parked bars never land on each other.</summary>
        public static readonly ChromeConfig DrawerConfig = new ChromeConfig { Palette = s => new Dictionary<string, string>() };

        private static void EnsureDir()
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
            }
            catch (Exception)
            {
            }
        }

        public static C2rSettings LoadSettings()
        {
            try
            {
                return C2rCore.LoadSettings(File.ReadAllText(SettingsPath, Encoding.UTF8));
            }
            catch (Exception)
            {
                return C2rCore.LoadSettings("");
            }
        }

        public static bool SaveSettings(C2rSettings st)
        {
            EnsureDir();
            try
            {
                File.WriteAllText(SettingsPath, C2rCore.DumpSettings(st), new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void ReportError(string stage, string text)
        {
            EnsureDir();
            try
            {
                File.WriteAllText(ErrorPath, stage + "\n" + text, new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            string tail = text.Length > 1500 ? text.Substring(text.Length - 1500) : text;
            TaskDialog.Show("Click to RVT Element", stage + " failed:\n\n" + tail);
        }

        public static Window LoadWindow(string file)
        {
            var win = (Window)XamlReader.Parse(XamlLoader.ReadResource(LayoutPrefix + file));
            win.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(XamlLoader.ReadResource(LayoutPrefix + "Theme.xaml")));
            return win;
        }

        public static bool CanvasDark() => ChromeConfig.CanvasIsDark() == true;

        public static SolidColorBrush Brush(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        public static void ApplyPalette(Window win, string name)
        {
            foreach (var kv in C2rCore.Palettes[name]) win.Resources[kv.Key] = Brush(kv.Value);
        }

        public static TextBlock ThemedText(string text, string key = "Text", double size = 0, bool bold = false)
        {
            var tb = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            tb.SetResourceReference(TextBlock.ForegroundProperty, key);
            if (size > 0) tb.FontSize = size;
            if (bold) tb.FontWeight = FontWeights.SemiBold;
            return tb;
        }

        /// <summary>The message of an error string from the runner (its first line, without the exception type).</summary>
        public static string ErrLine(string err)
        {
            string first = (err ?? "").Trim().Split('\n')[0].Trim();
            int i = first.IndexOf(": ", StringComparison.Ordinal);
            return i > 0 && first.Substring(0, i).IndexOf(' ') < 0 ? first.Substring(i + 2) : first;
        }
    }

    /// <summary>The debug log: the last 200 lines kept, written to click_to_rvt_debug.txt while Debug is ticked.</summary>
    public sealed class C2rLog
    {
        public bool On;
        public readonly List<string> Lines = new List<string>();

        public C2rLog(bool on)
        {
            On = on;
        }

        public void Write(string msg)
        {
            string line = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + msg;
            Lines.Add(line);
            if (Lines.Count > 200) Lines.RemoveRange(0, Lines.Count - 200);
            if (!On) return;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.AppendAllText(C2rUi.DebugPath, line + "\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>Header drag, full screen, resize grips, keys and the shrink drawer for one borderless window. Port of c2r_ui.Chrome.</summary>
    public sealed class C2rChrome
    {
        private readonly Window win;
        private readonly Func<bool> busy;
        public readonly WindowDrawer Drawer;
        private double[] full;

        public C2rChrome(Window win, Func<bool> busy, string[] grips)
        {
            this.win = win;
            this.busy = busy;
            var header = (FrameworkElement)win.FindName("Header");
            var root = (Panel)win.FindName("Root");
            var gripsEl = (UIElement)win.FindName("Grips");
            Drawer = new WindowDrawer(C2rUi.DrawerConfig, win, header, (FrameworkElement)win.FindName("Body"), (Button)win.FindName("ShrinkBtn"), null, null, gripsEl,
                WindowDrawer.ChildrenOf(root, header, gripsEl));
            header.MouseLeftButtonDown += HeaderDown;
            win.PreviewKeyDown += OnKey;
            var fullBtn = win.FindName("FullBtn") as Button;
            if (fullBtn != null) fullBtn.Click += (s, a) => ToggleFull();
            foreach (string name in grips)
            {
                var th = win.FindName(name) as Thumb;
                string sides = name.Substring(4).ToLowerInvariant();
                if (th != null) th.DragDelta += (s, e) => Grip(sides, e);
            }
        }

        private bool HasFull => win.FindName("FullBtn") != null;

        private void HeaderDown(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (e.ClickCount == 2)
                {
                    if (Drawer.Parked) Drawer.Expand();
                    else if (HasFull) ToggleFull();
                    return;
                }
                if (Drawer.Parked && busy()) return;
                if (full != null && !Drawer.Parked) LeaveFull();
                win.DragMove();
            }
            catch (Exception)
            {
            }
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            try
            {
                Key key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (RevoChrome.CtrlDown() && RevoChrome.ShiftDown() && key == Key.H)
                {
                    Drawer.Toggle();
                    e.Handled = true;
                    return;
                }
                if (Drawer.Parked)
                {
                    if (key == Key.Escape || key == Key.Return || key == Key.Enter || key == Key.F11) Drawer.Expand();
                    e.Handled = true;
                    return;
                }
                if (key == Key.F11 && HasFull)
                {
                    ToggleFull();
                    e.Handled = true;
                }
                else if (key == Key.Escape && full != null)
                {
                    LeaveFull();
                    e.Handled = true;
                }
            }
            catch (Exception)
            {
            }
        }

        public void ToggleFull()
        {
            if (Drawer.Parked || Drawer.Sliding) return;
            if (full == null)
            {
                full = new[] { win.Left, win.Top, win.Width, win.Height };
                double l, t, r, b;
                RevoChrome.WorkArea(win, out l, out t, out r, out b);
                win.Left = l;
                win.Top = t;
                win.Width = r - l;
                win.Height = b - t;
            }
            else
            {
                LeaveFull();
            }
        }

        public void LeaveFull()
        {
            if (full == null) return;
            double[] f = full;
            full = null;
            win.Left = f[0];
            win.Top = f[1];
            win.Width = f[2];
            win.Height = f[3];
        }

        private void Grip(string sides, DragDeltaEventArgs e)
        {
            try
            {
                if (Drawer.Parked || Drawer.Sliding) return;
                full = null;
                double w = double.IsNaN(win.Width) ? win.ActualWidth : win.Width;
                double h = double.IsNaN(win.Height) ? win.ActualHeight : win.Height;
                if (sides.Contains("l"))
                {
                    double nw = Math.Max(win.MinWidth, w - e.HorizontalChange);
                    win.Left = win.Left + (w - nw);
                    win.Width = nw;
                }
                if (sides.Contains("r")) win.Width = Math.Max(win.MinWidth, w + e.HorizontalChange);
                if (sides.Contains("t"))
                {
                    double nh = Math.Max(win.MinHeight, h - e.VerticalChange);
                    win.Top = win.Top + (h - nh);
                    win.Height = nh;
                }
                if (sides.Contains("b")) win.Height = Math.Max(win.MinHeight, h + e.VerticalChange);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>
    /// The Click to RVT Element window: what the points are (Auto or a kind, with a type for each), systems, level, insulation
    /// and options on the left; the last selection, its preview and the ways to place it on the right. Modeless, owned by
    /// Revit; every Revit call goes through one ExternalEvent. Port of c2r_ui.MainWindow.
    /// </summary>
    public sealed class C2rWindow
    {
        private static C2rWindow live;

        private const string AutoType = "Auto - closest size";
        private const string AutoLevel = "Auto - level below";
        private static readonly string[] MainGrips = { "GripL", "GripR", "GripT", "GripB", "GripTL", "GripTR", "GripBL", "GripBR" };

        public readonly UIApplication UiApp;
        public readonly C2rSettings St;
        public readonly Catalogue Cat;
        public readonly Window Win;
        public readonly C2rLog Log;
        public readonly WindowDrawer Drawer;
        private readonly C2rChrome chrome;
        private readonly ApiRunner runner;
        private readonly Dictionary<string, RadioButton> kindRadios = new Dictionary<string, RadioButton>();
        private readonly Dictionary<string, ComboBox> kindCombos = new Dictionary<string, ComboBox>();
        private bool busy, stop;
        private DateTime askedAt = DateTime.Now;
        private RunResult last;
        private Preview preview;
        private string resolved = "dark";

        private T N<T>(string name) where T : class => Win.FindName(name) as T;

        private C2rWindow(UIApplication uiapp, C2rSettings st, Catalogue cat)
        {
            UiApp = uiapp;
            St = st;
            Cat = cat;
            Log = new C2rLog(st["debug"] == "1");
            Win = C2rUi.LoadWindow("ClickToRvt.xaml");
            chrome = new C2rChrome(Win, () => busy, MainGrips);
            Drawer = chrome.Drawer;
            runner = new ApiRunner("RevoBIM Click to RVT Element").CreateEvent();
            runner.Dispatcher = Win.Dispatcher;
            runner.DropOnWatchdog = true;
            runner.Log = Log.Write;
            runner.OnWatchdog = n => Stuck();
            ApplyTheme();
            ThemedWindow.LoadIcon(N<Image>("Logo"), "RevoBIM.Resources.ClickToRvt.icon.png");
            N<TextBlock>("VersionText").Text = "v" + C2rUi.Version;
            try
            {
                new WindowInteropHelper(Win).Owner = uiapp.MainWindowHandle;
            }
            catch (Exception)
            {
            }
            BuildKinds();
            FillOptions();
            Wire();
            // Three slow clicks on the logo open the RevoBIM Arcade.
            EggHook.Attach(Win, () => resolved, N<UIElement>("Logo"));
            Log.Write("--- Click to RVT Element " + C2rUi.Version + " opened, " + cat.Clouds + " point clouds");
            Log.Write(RevoBuild.Info());
        }

        // ------------------------------------------------------------------ open

        /// <summary>Opens the window, or brings back the one already open.</summary>
        public static void Launch(UIApplication uiapp)
        {
            if (live != null)
            {
                try
                {
                    if (live.Win.IsVisible)
                    {
                        live.BringBack();
                        return;
                    }
                }
                catch (Exception)
                {
                }
                live = null;
            }
            C2rSettings st = C2rUi.LoadSettings();
            Document doc = uiapp.ActiveUIDocument.Document;
            Catalogue cat = C2rBuild.ReadCatalogue(doc, st);
            try
            {
                cat.Clouds = C2rCloud.CloudsIn(doc).Count;
            }
            catch (Exception)
            {
                cat.Clouds = 0;
            }
            var ui = new C2rWindow(uiapp, st, cat);
            live = ui;
            ui.Win.Show();
            ui.Win.Activate();
            if (cat.Clouds == 0) ui.Status("No point cloud in this model - link one (Insert > Point Cloud) first", "Orange");
        }

        public void BringBack()
        {
            if (Drawer.Parked) Drawer.Expand();
            if (Win.WindowState == WindowState.Minimized) Win.WindowState = WindowState.Normal;
            Win.Activate();
        }

        // ------------------------------------------------------------------ setup

        private void Wire()
        {
            N<Button>("CloseBtn").Click += (s, a) => OnClose();
            N<Button>("GearBtn").Click += (s, a) => OnSettings();
            N<Button>("ThemeBtn").Click += (s, a) => OnTheme();
            N<Button>("BoxBtn").Click += (s, a) => StartBox();
            N<Button>("StopBtn").Click += (s, a) => OnStop();
            N<Button>("ConnectBtn").Click += (s, a) => OnConnect();
            N<Button>("SelectBtn").Click += (s, a) => OnSelect();
            N<Button>("DeleteBtn").Click += (s, a) => OnDelete();
            N<CheckBox>("DebugChk").Click += (s, a) => OnDebug();
            N<Canvas>("Preview").SizeChanged += (s, a) => DrawPreview();
            Win.Activated += (s, a) =>
            {
                if (St["theme"] == "follow")
                {
                    try
                    {
                        ApplyTheme();
                    }
                    catch (Exception)
                    {
                    }
                }
            };
            Win.Closed += (s, a) =>
            {
                runner.Alive = false;
                if (ReferenceEquals(live, this)) live = null;
            };
        }

        private Grid KindRow(string key, string label, string glyph, string accent, List<TypeInfo> types, string tip)
        {
            var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24.0) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112.0) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            var p = new Path { Data = Geometry.Parse(glyph), StrokeThickness = 1.4, Width = 16, Height = 16, Stretch = Stretch.None, VerticalAlignment = VerticalAlignment.Center };
            p.SetResourceReference(Shape.StrokeProperty, accent);
            g.Children.Add(p);
            var rb = new RadioButton { GroupName = "Kind", Content = label, IsChecked = St["kind"] == key, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
            Grid.SetColumn(rb, 1);
            g.Children.Add(rb);
            kindRadios[key] = rb;
            if (types == null)
            {
                TextBlock note = C2rUi.ThemedText("works out what the selection is", "Muted", 11);
                Grid.SetColumn(note, 2);
                g.Children.Add(note);
                return g;
            }
            var cb = new ComboBox();
            cb.Items.Add(AutoType);
            string want = St["type_" + key];
            int sel = 0;
            foreach (TypeInfo t in types)
            {
                cb.Items.Add(t.Name);
                if (t.Name == want) sel = cb.Items.Count - 1;
            }
            cb.SelectedIndex = sel;
            if (types.Count == 0)
            {
                cb.IsEnabled = false;
                cb.ToolTip = "No " + label.ToLowerInvariant() + " types in this model";
            }
            Grid.SetColumn(cb, 2);
            g.Children.Add(cb);
            kindCombos[key] = cb;
            return g;
        }

        private void BuildKinds()
        {
            var rows = N<StackPanel>("KindRows");
            rows.Children.Add(KindRow("auto", "Auto-detect", "M8,1 L9.8,6.2 L15,8 L9.8,9.8 L8,15 L6.2,9.8 L1,8 L6.2,6.2 Z", "GreenGlyph", null,
                "Let the tool decide what the selected points are"));
            foreach (string group in new[] { "MEP", "Architecture", "Structure" })
            {
                var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) };
                var tick = new Border { Width = 3, Height = 12, Margin = new Thickness(0, 0, 6, 0) };
                tick.SetResourceReference(Border.BackgroundProperty, C2rCore.GroupAccent[group]);
                head.Children.Add(tick);
                head.Children.Add(C2rUi.ThemedText(group, "Muted", 11));
                rows.Children.Add(head);
                foreach (string[] k in C2rCore.Kinds)
                {
                    if (k[2] != group) continue;
                    rows.Children.Add(KindRow(k[0], k[1], k[3], C2rCore.GroupAccent[k[2]], Cat.Get(k[0]), "The selected points are a " + k[1].ToLowerInvariant()));
                }
            }
            if (!kindRadios.Values.Any(rb => rb.IsChecked == true)) kindRadios["auto"].IsChecked = true;
        }

        private static void FillCombo(ComboBox cb, IEnumerable<string> names, string want, string first = null)
        {
            cb.Items.Clear();
            if (first != null) cb.Items.Add(first);
            int sel = 0;
            foreach (string n in names)
            {
                cb.Items.Add(n);
                if (n == want) sel = cb.Items.Count - 1;
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = sel;
        }

        private void FillOptions()
        {
            FillCombo(N<ComboBox>("PipeSysCombo"), Cat.PipeSystems.Select(kv => kv.Key), St["pipe_system"]);
            FillCombo(N<ComboBox>("DuctSysCombo"), Cat.DuctSystems.Select(kv => kv.Key), St["duct_system"]);
            FillCombo(N<ComboBox>("LevelCombo"), Cat.Levels.Select(l => l.Name), St["level"], AutoLevel);
            N<CheckBox>("FollowChk").IsChecked = St["follow"] == "1";
            N<CheckBox>("SquareChk").IsChecked = St["square"] == "1";
            N<CheckBox>("ConnectChk").IsChecked = St["connect"] == "1";
            N<TextBox>("InsulationBox").Text = St["insulation_mm"] == "0" || St["insulation_mm"] == "0.0" ? "" : St["insulation_mm"];
            N<CheckBox>("AutoPlaceChk").IsChecked = St["auto_place"] == "1";
            N<CheckBox>("ContinuousChk").IsChecked = St["continuous"] == "1";
            N<CheckBox>("DebugChk").IsChecked = St["debug"] == "1";
        }

        // ------------------------------------------------------------------ options

        public Opts ReadOpts()
        {
            string kind = "auto";
            foreach (var kv in kindRadios)
                if (kv.Value.IsChecked == true) kind = kv.Key;
            St["kind"] = kind;
            var types = new Dictionary<string, string>();
            foreach (string k in C2rCore.KindKeys)
            {
                ComboBox cb = kindCombos[k];
                string v = cb.SelectedIndex <= 0 ? "" : Convert.ToString(cb.SelectedItem, CultureInfo.InvariantCulture);
                types[k] = v;
                St["type_" + k] = v;
            }
            Func<string, bool, string> combo = (name, auto) =>
            {
                var cb = N<ComboBox>(name);
                if (cb.SelectedIndex < (auto ? 1 : 0)) return "";
                return Convert.ToString(cb.SelectedItem, CultureInfo.InvariantCulture);
            };
            St["pipe_system"] = combo("PipeSysCombo", false);
            St["duct_system"] = combo("DuctSysCombo", false);
            St["level"] = combo("LevelCombo", true);
            St["follow"] = N<CheckBox>("FollowChk").IsChecked == true ? "1" : "0";
            St["square"] = N<CheckBox>("SquareChk").IsChecked == true ? "1" : "0";
            St["connect"] = N<CheckBox>("ConnectChk").IsChecked == true ? "1" : "0";
            double ins;
            string insText = (N<TextBox>("InsulationBox").Text ?? "").Trim();
            if (insText.Length == 0) insText = "0";
            if (double.TryParse(insText, NumberStyles.Float, CultureInfo.InvariantCulture, out ins)) ins = Math.Max(0.0, Math.Min(200.0, ins));
            else ins = 0.0;
            St["insulation_mm"] = ins.ToString("0.#####", CultureInfo.InvariantCulture);
            St["auto_place"] = N<CheckBox>("AutoPlaceChk").IsChecked == true ? "1" : "0";
            St["continuous"] = N<CheckBox>("ContinuousChk").IsChecked == true ? "1" : "0";
            C2rUi.SaveSettings(St);
            return new Opts
            {
                Kind = kind, Types = types, PipeSystem = St["pipe_system"], DuctSystem = St["duct_system"], Level = St["level"],
                Follow = St["follow"] == "1", Insulation = ins, AutoPlace = St["auto_place"] == "1", Continuous = St["continuous"] == "1", Square = St["square"] == "1", Connect = St["connect"] == "1",
            };
        }

        // ------------------------------------------------------------------ state

        public void Status(string text, string key = "Muted")
        {
            try
            {
                var tb = N<TextBlock>("StatusText");
                tb.Text = text;
                tb.SetResourceReference(TextBlock.ForegroundProperty, key);
                tb.ToolTip = text;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The body and the header controls go deaf for a run; the shrink button never does.</summary>
        private void SetBusy(bool on)
        {
            busy = on;
            foreach (string name in new[] { "Body", "GearBtn", "ThemeBtn", "FullBtn", "CloseBtn", "BoxBtn", "ConnectBtn", "DebugChk" })
            {
                var el = N<UIElement>(name);
                if (el != null) el.IsEnabled = !on;
            }
            N<Button>("StopBtn").IsEnabled = on;
        }

        private void Stuck()
        {
            SetBusy(false);
            Status("Revit did not answer - the window has been freed. Try again.", "Orange");
        }

        private void Fail(string where, Exception ex)
        {
            Log.Write(where + " failed\n" + ex);
            Status(where + " failed - see the debug log", "Red");
        }

        // ------------------------------------------------------------------ theme

        private void ApplyTheme()
        {
            resolved = C2rCore.ResolveTheme(St["theme"], C2rUi.CanvasDark());
            C2rUi.ApplyPalette(Win, resolved);
            var label = N<TextBlock>("ThemeLabel");
            if (label != null) label.Text = C2rCore.ThemeLabel(St["theme"]);
        }

        private void OnTheme()
        {
            try
            {
                St["theme"] = C2rCore.NextTheme(St["theme"]);
                C2rUi.SaveSettings(St);
                ApplyTheme();
            }
            catch (Exception ex)
            {
                Fail("Theme", ex);
            }
        }

        // ------------------------------------------------------------------ actions

        private void StartBox()
        {
            if (busy)
            {
                Log.Write("select ignored: busy");
                return;
            }
            try
            {
                stop = false;
                Opts opts = ReadOpts();
                C2rSettings st = St.Copy();
                Action<string> log = Log.Write;
                SetBusy(true);
                askedAt = DateTime.Now;
                string what = opts.Kind == "auto" ? "" : " " + C2rCore.KindLabel(opts.Kind).ToLowerInvariant();
                Status("Drag a box round the" + what + " points in Revit - Escape stops", "Blue");
                bool ok = runner.Submit("box", app => C2rJobs.BoxJob(app, opts, st, log), (res, err) => BoxDone(res as RunResult, err, opts));
                if (!ok)
                {
                    SetBusy(false);
                    Status("Revit would not take the request - try again", "Orange");
                }
            }
            catch (Exception ex)
            {
                SetBusy(false);
                Fail("Select points", ex);
            }
        }

        private void BoxDone(RunResult res, string err, Opts opts)
        {
            SetBusy(false);
            if (err != null)
            {
                Log.Write("box job failed\n" + err);
                Status("Failed: " + C2rUi.ErrLine(err), "Red");
                return;
            }
            if (res == null) return;
            if (res.Cancelled)
            {
                Status("Stopped", "Muted");
                return;
            }
            if (res.Cands != null && res.Cands.Count > 0)
            {
                last = res;
                ShowResult();
            }
            if (!string.IsNullOrEmpty(res.Error)) Status(res.Error, "Orange");
            else Status(Summary(), "Text");
            // ask for the next box only when this one was really dragged: see C2rCore.ShouldRearm
            if (C2rCore.ShouldRearm(res, opts.Continuous, stop, (DateTime.Now - askedAt).TotalSeconds))
                Win.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(StartBox));
        }

        private string Summary()
        {
            if (last == null || last.Placed == null) return "Recognised - pick how to place it under Place as";
            Candidate c = last.Cands[last.Placed.Value];
            Rec rec = c.Rec;
            string extra = "";
            if (rec.Shape == "round" || rec.Shape == "rect")
                extra = " - " + (rec.P0.Dist(rec.P1) / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " m";
            return C2rCore.KindLabel(c.Kind) + " placed - " + c.Measure + " -> " + c.Text + extra + " - " + rec.Npts + " pts - fit " +
                   rec.Rms.ToString("0.0", CultureInfo.InvariantCulture) + " mm" + Joined(last.Notes);
        }

        private static string Joined(List<string> notes)
        {
            return notes == null || notes.Count == 0 ? "" : " - " + string.Join(", ", notes);
        }

        /// <summary>Join the runs selected in Revit to the runs near them.</summary>
        private void OnConnect()
        {
            if (busy) return;
            try
            {
                ReadOpts();
                C2rSettings st = St.Copy();
                Action<string> log = Log.Write;
                SetBusy(true);
                Status("Connecting the selected runs...", "Blue");
                bool ok = runner.Submit("connect", app => C2rJobs.ConnectJob(app, st, log), (res, err) =>
                {
                    SetBusy(false);
                    if (err != null)
                    {
                        Log.Write("connect failed\n" + err);
                        Status(C2rUi.ErrLine(err), "Orange");
                        return;
                    }
                    var done = res as C2rConnect.Outcome;
                    if (done == null || done.Notes.Count == 0) Status("Nothing to connect: no open end of the selected runs has a run of the same category within reach", "Muted");
                    else Status("Connect: " + string.Join(", ", done.Notes), done.Made > 0 ? "Text" : "Orange");
                });
                if (!ok)
                {
                    SetBusy(false);
                    Status("Revit would not take the request - try again", "Orange");
                }
            }
            catch (Exception ex)
            {
                SetBusy(false);
                Fail("Connect", ex);
            }
        }

        private void OnStop()
        {
            stop = true;
            Status("Stopping after this one - press Escape in Revit to cancel the box", "Orange");
        }

        private void AltClick(int index)
        {
            if (busy || last == null) return;
            try
            {
                Opts opts = ReadOpts();
                C2rSettings st = St.Copy();
                RunResult lastNow = last;
                Action<string> log = Log.Write;
                SetBusy(true);
                Status("Placing...", "Blue");
                bool ok = runner.Submit("place", app => C2rJobs.PlaceJob(app, lastNow, index, opts, st, log), (res, err) => PlaceDone(res as RunResult, err));
                if (!ok)
                {
                    SetBusy(false);
                    Status("Revit would not take the request - try again", "Orange");
                }
            }
            catch (Exception ex)
            {
                SetBusy(false);
                Fail("Place", ex);
            }
        }

        private void PlaceDone(RunResult res, string err)
        {
            SetBusy(false);
            if (err != null)
            {
                Log.Write("place failed\n" + err);
                Status("Not placed: " + C2rUi.ErrLine(err), "Red");
                return;
            }
            last.Ids = res.Ids;
            last.Placed = res.Placed;
            last.Notes = res.Notes ?? new List<string>();
            last.Error = null;
            ShowResult();
            Status(Summary(), "Text");
        }

        private void OnSelect()
        {
            if (busy || last == null || last.Ids == null || last.Ids.Count == 0) return;
            List<ElementId> ids = last.Ids;
            Document from = last.Doc;
            runner.Submit("select", app => C2rJobs.SelectJob(app, from, ids), (res, err) => Status(err == null ? "Selected in Revit" : "Select failed", "Muted"));
        }

        private void OnDelete()
        {
            if (busy || last == null || last.Ids == null || last.Ids.Count == 0) return;
            List<ElementId> ids = last.Ids;
            Document from = last.Doc;
            SetBusy(true);
            bool ok = runner.Submit("delete", app => C2rJobs.DeleteJob(app, from, ids), (res, err) =>
            {
                SetBusy(false);
                if (err != null)
                {
                    Log.Write("delete failed\n" + err);
                    Status("Delete failed", "Red");
                    return;
                }
                last.Ids = new List<ElementId>();
                last.Notes = new List<string>();
                last.Placed = null;
                ShowResult();
                Status("Deleted - pick another way to place it, or select again", "Muted");
            });
            if (!ok) SetBusy(false);
        }

        private void OnDebug()
        {
            St["debug"] = N<CheckBox>("DebugChk").IsChecked == true ? "1" : "0";
            Log.On = St["debug"] == "1";
            C2rUi.SaveSettings(St);
        }

        private void OnSettings()
        {
            try
            {
                new C2rSettingsDialog(this).Show();
            }
            catch (Exception ex)
            {
                Fail("Settings", ex);
            }
        }

        private void OnClose()
        {
            try
            {
                ReadOpts();
            }
            catch (Exception)
            {
            }
            Win.Close();
        }

        public void FailFromDialog(string where, Exception ex)
        {
            Fail(where, ex);
        }

        // ------------------------------------------------------------------ result

        private void ShowResult()
        {
            List<Candidate> cands = last.Cands;
            int? placed = last.Placed;
            Candidate lead = placed != null ? cands[placed.Value] : cands[0];
            Rec rec = lead.Rec;
            N<TextBlock>("ResultTitle").Text = C2rCore.Describe(rec);
            N<TextBlock>("ResultDetail").Text = lead.Measure + " - " + lead.Conf + " confidence - " + rec.Npts + " of the " + last.Npts +
                                                " selected points - fit " + rec.Rms.ToString("0.0", CultureInfo.InvariantCulture) + " mm";
            var panel = N<WrapPanel>("AltPanel");
            panel.Children.Clear();
            for (int k = 0; k < Math.Min(6, cands.Count); k++)
            {
                Candidate c = cands[k];
                var b = new Button { Style = (Style)Win.FindResource("AltBtn") };
                var sp = new StackPanel();
                sp.Children.Add(C2rUi.ThemedText(c.Text, "Text", 0, placed == k));
                sp.Children.Add(C2rUi.ThemedText(c.Type.Name + " - " + c.Conf, "Muted", 10.5));
                b.Content = sp;
                b.Tag = placed == k ? "placed" : "";
                b.ToolTip = placed == k ? "Placed" : (placed != null ? "Swap to this" : "Place this");
                int index = k;
                b.Click += (s, a) => AltClick(index);
                panel.Children.Add(b);
            }
            bool has = last.Ids != null && last.Ids.Count > 0;
            N<Button>("SelectBtn").IsEnabled = has;
            N<Button>("DeleteBtn").IsEnabled = has;
            preview = rec.Preview;
            DrawPreview();
        }

        private void DrawPreview()
        {
            var cv = N<Canvas>("Preview");
            try
            {
                cv.Children.Clear();
                Preview prev = preview;
                if (prev == null) return;
                double W = cv.ActualWidth > 0 ? cv.ActualWidth : 360.0;
                double H = cv.ActualHeight > 0 ? cv.ActualHeight : 180.0;
                List<double[]> pts = prev.Pts ?? new List<double[]>();
                List<List<double[]>> shapes = prev.Shapes ?? new List<List<double[]>>();
                List<double> xs = pts.Select(p => p[0]).Concat(shapes.SelectMany(s => s.Select(q => q[0]))).ToList();
                List<double> ys = pts.Select(p => p[1]).Concat(shapes.SelectMany(s => s.Select(q => q[1]))).ToList();
                if (xs.Count == 0) return;
                double x0 = xs.Min(), x1 = xs.Max(), y0 = ys.Min(), y1 = ys.Max();
                double sx = Math.Max(1.0, x1 - x0), sy = Math.Max(1.0, y1 - y0);
                const double m = 14.0;
                double scale = Math.Min((W - 2 * m) / sx, (H - 2 * m) / sy);
                double ox = (W - sx * scale) / 2.0, oy = (H - sy * scale) / 2.0;
                Func<double, double, Point> tx = (x, y) => new Point(ox + (x - x0) * scale, H - (oy + (y - y0) * scale));
                int step = Math.Max(1, pts.Count / 900);
                for (int k = 0; k < pts.Count; k += step)
                {
                    Point pt = tx(pts[k][0], pts[k][1]);
                    var r = new Rectangle { Width = 2.2, Height = 2.2, Opacity = 0.75 };
                    r.SetResourceReference(Shape.FillProperty, "Dot");
                    Canvas.SetLeft(r, pt.X - 1.1);
                    Canvas.SetTop(r, pt.Y - 1.1);
                    cv.Children.Add(r);
                }
                foreach (List<double[]> s in shapes)
                {
                    var poly = new Polygon { StrokeThickness = 2.0 };
                    var pc = new PointCollection();
                    foreach (double[] q in s) pc.Add(tx(q[0], q[1]));
                    poly.Points = pc;
                    poly.SetResourceReference(Shape.StrokeProperty, "Fit");
                    cv.Children.Add(poly);
                }
                N<TextBlock>("CaptionText").Text = string.Format(CultureInfo.InvariantCulture, "{0} - view {1:0} x {2:0} mm", prev.Caption ?? "", sx, sy);
            }
            catch (Exception ex)
            {
                Log.Write("preview: " + ex);
            }
        }
    }

    /// <summary>The settings dialog: fields built in code, checked against the allowed ranges on Save. Port of c2r_ui.SettingsDialog.</summary>
    public sealed class C2rSettingsDialog
    {
        private static readonly string[][] Fields =
        {
            new[] { "Cloud", null, null },
            new[] { "spacing_mm", "Point spacing asked of Revit", "mm" },
            new[] { "max_points", "Most points per read", "" },
            new[] { "noise_mm", "Scan noise", "mm (Matterport about 6 to 10)" },
            new[] { "max_rms_mm", "Largest fit error accepted", "mm - worse fits are refused" },
            new[] { "plan_depth", "In a plan view, a box takes", null },
            new[] { "Runs", null, null },
            new[] { "majority", "Size a run on", null },
            new[] { "snap_axis_deg", "Square runs within", "degrees of level / plumb" },
            new[] { "conduit_max_mm", "Largest conduit (on Auto)", "mm OD" },
            new[] { "trace_step_mm", "Follow: step", "mm" },
            new[] { "trace_gap_mm", "Follow: gap jumped", "mm" },
            new[] { "trace_max_m", "Follow: longest run", "m" },
            new[] { "connect_reach_mm", "Connect: reach to a run close by", "mm" },
            new[] { "connect_square_deg", "Connect: square bends within", "degrees of 90 / 45 (0 = as measured)" },
            new[] { "Walls and slabs", null, null },
            new[] { "wall_fallback_mm", "Wall thickness if far face unscanned", "mm" },
            new[] { "wall_make_type", "No wall type of the measured width", null },
            new[] { "wall_match_mm", "A wall type fits within", "mm of the measured width" },
            new[] { "wall_round_mm", "New wall types rounded to", "mm" },
            new[] { "wall_wip_name", "New wall type name", "{w} is the width" },
            new[] { "wall_height", "Wall height", null },
            new[] { "slab_cell_mm", "Slab outline grid", "mm" },
            new[] { "floor_outline", "Slab outline", null },
            new[] { "Structure", null, null },
            new[] { "column_w_params", "Column width parameters", "first found wins" },
            new[] { "column_d_params", "Column depth parameters", "" },
            new[] { "beam_w_params", "Beam width parameters", "" },
            new[] { "beam_d_params", "Beam depth parameters", "" },
        };

        private static readonly Dictionary<string, string[][]> ChoiceLabels = new Dictionary<string, string[][]>
        {
            { "wall_height", new[] { new[] { "cloud", "From the cloud" }, new[] { "levels", "Level to level above" } } },
            { "majority", new[] { new[] { "1", "What most of it agrees on" }, new[] { "0", "All of its points together" } } },
            { "wall_make_type", new[] { new[] { "1", "Make a WIP type of that width" }, new[] { "0", "Use the nearest type" } } },
            { "floor_outline", new[] { new[] { "traced", "Traced outline" }, new[] { "rectangle", "Rectangle" } } },
            { "plan_depth", new[] { new[] { "cut", "Cut plane to view depth" }, new[] { "top", "The whole view range" }, new[] { "all", "Everything under the box" } } },
        };

        private static readonly string[] DialogGrips = { "GripR", "GripB", "GripBR" };

        private readonly C2rWindow main;
        private readonly Window win;
        private readonly WindowDrawer drawer;
        private Dictionary<string, Control> boxes = new Dictionary<string, Control>();

        private T N<T>(string name) where T : class => win.FindName(name) as T;

        public C2rSettingsDialog(C2rWindow main)
        {
            this.main = main;
            win = C2rUi.LoadWindow("Settings.xaml");
            var chrome = new C2rChrome(win, () => false, DialogGrips);
            drawer = chrome.Drawer;
            drawer.SetOwner(main.Drawer);
            C2rUi.ApplyPalette(win, C2rCore.ResolveTheme(main.St["theme"], C2rUi.CanvasDark()));
            ThemedWindow.LoadIcon(N<Image>("Logo"), "RevoBIM.Resources.ClickToRvt.icon.png");
            N<TextBlock>("VersionText").Text = "v" + C2rUi.Version;
            Build(main.St);
            N<Button>("CloseBtn").Click += (s, a) => win.Close();
            N<Button>("CancelBtn").Click += (s, a) => win.Close();
            N<Button>("SaveBtn").Click += (s, a) => OnSave();
            N<Button>("ResetBtn").Click += (s, a) => OnReset();
            win.Closed += (s, a) =>
            {
                try
                {
                    if (main.Drawer.Parked) main.Drawer.Expand();
                }
                catch (Exception)
                {
                }
            };
        }

        private void Build(C2rSettings st)
        {
            var g = N<Grid>("Fields");
            g.Children.Clear();
            g.RowDefinitions.Clear();
            g.ColumnDefinitions.Clear();
            foreach (GridLength w in new[] { new GridLength(230.0), new GridLength(1.0, GridUnitType.Star), new GridLength(150.0) })
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            int row = 0;
            foreach (string[] f in Fields)
            {
                string key = f[0], label = f[1], hint = f[2];
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32.0) });
                if (label == null)
                {
                    var head = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
                    var tick = new Border { Width = 4, Height = 14, Margin = new Thickness(0, 0, 6, 2) };
                    tick.SetResourceReference(Border.BackgroundProperty, row == 0 ? "Blue" : "Orange");
                    head.Children.Add(tick);
                    head.Children.Add(C2rUi.ThemedText(key, "Text", 0, true));
                    Grid.SetRow(head, row);
                    Grid.SetColumnSpan(head, 3);
                    g.Children.Add(head);
                    row++;
                    continue;
                }
                TextBlock lab = C2rUi.ThemedText(label, "Muted");
                Grid.SetRow(lab, row);
                g.Children.Add(lab);
                Control ctl;
                string[][] choices;
                if (ChoiceLabels.TryGetValue(key, out choices))
                {
                    var cb = new ComboBox();
                    foreach (string[] c in choices)
                    {
                        cb.Items.Add(c[1]);
                        if (st[key] == c[0]) cb.SelectedIndex = cb.Items.Count - 1;
                    }
                    ctl = cb;
                }
                else
                {
                    ctl = new TextBox { Text = st[key], Tag = C2rCore.Defaults[key] };
                }
                ctl.Margin = new Thickness(0, 3, 8, 3);
                Grid.SetRow(ctl, row);
                Grid.SetColumn(ctl, 1);
                g.Children.Add(ctl);
                if (!string.IsNullOrEmpty(hint))
                {
                    TextBlock h = C2rUi.ThemedText(hint, "Muted", 11);
                    Grid.SetRow(h, row);
                    Grid.SetColumn(h, 2);
                    g.Children.Add(h);
                }
                boxes[key] = ctl;
                row++;
            }
        }

        private Dictionary<string, string> Values()
        {
            var d = new Dictionary<string, string>(main.St.Values);
            foreach (var kv in boxes)
            {
                string[][] choices;
                if (ChoiceLabels.TryGetValue(kv.Key, out choices))
                {
                    int i = ((ComboBox)kv.Value).SelectedIndex;
                    if (i >= 0) d[kv.Key] = choices[i][0];
                }
                else
                {
                    d[kv.Key] = (((TextBox)kv.Value).Text ?? "").Trim();
                }
            }
            return d;
        }

        private void OnSave()
        {
            try
            {
                Dictionary<string, string> d = Values();
                C2rSettings check = C2rCore.LoadSettings(C2rCore.DumpSettings(new C2rSettings(d)));
                List<string> bad = boxes.Keys.Where(k => check[k] != d[k]).ToList();
                if (bad.Count > 0)
                {
                    List<string> labels = Fields.Where(f => f[1] != null && bad.Contains(f[0])).Select(f => f[1]).ToList();
                    var tb = N<TextBlock>("StatusText");
                    tb.Text = "Out of range: " + string.Join(", ", labels);
                    tb.SetResourceReference(TextBlock.ForegroundProperty, "Red");
                    return;
                }
                foreach (var kv in check.Values) main.St[kv.Key] = kv.Value;
                C2rUi.SaveSettings(main.St);
                win.Close();
            }
            catch (Exception ex)
            {
                main.FailFromDialog("Save settings", ex);
            }
        }

        private void OnReset()
        {
            var d = new Dictionary<string, string>(main.St.Values);
            foreach (string key in boxes.Keys) d[key] = C2rCore.Defaults[key];
            boxes = new Dictionary<string, Control>();
            Build(new C2rSettings(d));
            N<TextBlock>("StatusText").Text = "Defaults shown - Save to keep them";
        }

        public void Show()
        {
            win.Owner = main.Win;
            win.WindowStartupLocation = main.Drawer.Parked ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            win.ShowDialog();
        }
    }
}
