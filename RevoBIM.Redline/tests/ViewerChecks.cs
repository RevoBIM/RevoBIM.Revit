using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.Pdf;
using RevoBIM.Redline.UI;

namespace RevoBIM.Redline.Tests
{
    /// <summary>The viewer: where things go, tiles, settings, and the real window, opened off the screen.</summary>
    static partial class Checks
    {
        static (byte R, byte G, byte B) At(BitmapSource b, int x, int y) { var p = new byte[4]; b.CopyPixels(new Int32Rect(x, y, 1, 1), p, 4, 0); return (p[2], p[1], p[0]); }

        static void Views()
        {
            var v = new Viewport(); v.SetPage(new Size(1000, 500)); v.SetView(824, 624);
            Is("fit page fills and centres", Math.Abs(v.Zoom - 0.8) < 1e-9 && Math.Abs(v.X - 12) < 1e-9 && Math.Abs(v.Y - 112) < 1e-9, $"{v.Zoom} {v.X} {v.Y}");
            double px = (300 - v.X) / v.Zoom, py = (200 - v.Y) / v.Zoom; v.ZoomAt(300, 200, 5); Is("zoom keeps the point under the cursor", Math.Abs((300 - v.X) / v.Zoom - px) < 1e-6 && Math.Abs((200 - v.Y) / v.Zoom - py) < 1e-6);
            double cx = (v.Width / 2 - v.X) / v.Zoom; v.SetView(1000, 700); Is("a new window size keeps the middle", Math.Abs((500 - v.X) / v.Zoom - cx) < 1e-6);
            var covered = v.Tiles(1.5); var size = Viewport.Tile / 1.5; double Low(Func<(int X, int Y), double> f) => covered.Min(f); double High(Func<(int X, int Y), double> f) => covered.Max(f);
            Is("tiles cover the view", v.X + Low(t => t.X) * size <= 0 && v.Y + Low(t => t.Y) * size <= 0 && v.X + (High(t => t.X) + 1) * size >= v.Width && v.Y + (High(t => t.Y) + 1) * size >= v.Height && covered.Count < 20, covered.Count.ToString());
            v.Pan(99999, -99999); Is("the page can't be lost", v.X < v.Width && v.Y + v.PageHeight * v.Zoom > 0, $"{v.X} {v.Y}");
            v.SetFit(FitMode.Page); v.ZoomAt(0, 0, 1e9); Is("zoom has a limit", v.Zoom == Viewport.Most); v.ZoomAt(0, 0, 1e-9); Is("zoom out has a limit", v.Zoom > 0.1);
            v.SetFit(FitMode.Page); var z = v.Zoom; v.ZoomTo(new Rect(400, 300, 200, 100)); Is("zoom window fills the view", Math.Abs(v.Zoom / z - 5) < 1e-6, (v.Zoom / z).ToString("0.00"));

            var above = new Rect(-200, -1080, 1920, 1040); Is("the shrunk bar floats above the taskbar", Drawer.Shut(above, 54) == -40 - 54 - 8);
            var open = Drawer.Open(above, new Rect(0, -400, 1400, 860), 1500); Is("it opens wholly on its own screen", open.X == 320 && open.Y == -900, open.ToString());
        }

        static void SettingsFile()
        {
            var path = Path.Combine(AppInfo.Home, "settings-check.txt"); File.WriteAllLines(path, ["version=1", "theme=purple", "paper = dark", "rubbish", "=x", "panel=-5", "later=kept", @"recent=C:\a=b\one.pdf"]);
            var s = new Settings(path); Is("a damaged setting falls back alone", s["theme"] == "follow" && s["paper"] == "dark" && s["panel"] == "210");
            Is("a file name with = survives", s.Recent.SequenceEqual([@"C:\a=b\one.pdf"])); s.Used(@"c:\A=B\ONE.pdf"); Is("a file is listed once", s.Recent.Count == 1); for (var i = 0; i < 20; i++) s.Used(i + ".pdf"); s["theme"] = "light"; s.Save();
            var again = new Settings(path); Is("settings are read back", again["theme"] == "light" && again.Recent.Count == 12 && again.Recent[0] == "19.pdf"); Is("a newer version's settings are kept", File.ReadAllLines(path).Contains("later=kept"));
        }

        static void Maps()
        {
            var keep = PaperMap.For(ColourRule.DefaultPaper, false); var worst = 0;
            foreach (var (r, g, b) in new[] { (0, 0, 0), (255, 255, 255), (255, 0, 0), (0, 0, 255), (255, 255, 102), (127, 200, 90) })
                for (var twice = 0; twice < 2; twice++) { var c = ColourRule.Map(Rgb.From(r, g, b), use: ColourUse.Fill); var to = keep.Of(r << 16 | g << 8 | b); worst = new[] { worst, Math.Abs((to >> 16) - (int)Math.Round(c.R * 255)), Math.Abs((to >> 8 & 255) - (int)Math.Round(c.G * 255)), Math.Abs((to & 255) - (int)Math.Round(c.B * 255)) }.Max(); }
            Is("screen colours follow the rule", worst == 0, worst.ToString()); var full = PaperMap.For(ColourRule.DefaultPaper, true); Is("full invert stops at the paper", full.Of(0xFFFFFF) == 0x121212 && full.Of(0) == 0xFFFFFF && full.Of(0xFF0000) == 0x12FFFF, full.Of(0xFF0000).ToString("X6"));
        }

        static double Contrast(string a, string b)
        {
            static Rgb Read(string s) { var c = (Color)ColorConverter.ConvertFromString(s); return Rgb.From(c.R, c.G, c.B); }
            return ColourRule.Contrast(Read(a), Read(b));
        }

        static void Palettes()
        {
            foreach (var dark in new[] { true, false })
            {
                string C(string key) { var p = Theme.Palette.Single(x => x.Key == key); return dark ? p.Dark : p.Light; }
                var weak = new List<string>(); void Read(string text, double least, params string[] on) { foreach (var o in on) if (Contrast(C(text), C(o)) is var c && c < least) weak.Add($"{text} on {o} {c:0.00}"); }
                Read("TextFill", 4.5, "BarFill", "WindowFill", "CardFill", "FieldFill", "StripFill", "ButtonFill", "SelectFill"); Read("MutedFill", 4.5, "BarFill", "WindowFill", "CardFill", "FieldFill", "StripFill"); Read("OnAccentFill", 4.5, "BlueFill", "GreenFill");
                Read("BlueFill", 3, "BarFill"); Read("OrangeFill", 3, "BarFill"); Read("RedFill", 3, "BarFill"); Is("text reads in " + (dark ? "dark" : "light"), weak.Count == 0, string.Join(", ", weak));
            }
        }

        static void Reviews()
        {
            var path = Path.Combine(AppInfo.Home, "review.pdf"); var worst = "";
            File.WriteAllBytes(path, TinyPdf.Page("0 0 400 300", "0 0 1 rg 100 100 20 20 re f BT /F 20 Tf 200 200 Td (Riser) Tj ET", "/CropBox[30 50 330 250]/Rotate 90", "/Font<</F<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>>>"));
            using var doc = new PdfReview(path);
            for (var turn = 0; turn < 4; turn++)
            {
                var t = doc.Transform(0, turn); var (w, h) = TileStore.Pixels(doc, 0, turn, 2); var whole = doc.Draw(0, turn, 2, 0, 0, w, h); var p = t.ToView(110, 110);
                if (!Close(At(whole, (int)(p.X * 2), (int)(p.Y * 2)), 0, 0, 255) || w != (int)(t.Width * 2)) worst += " " + turn;
                var a = doc.Draw(0, turn, 2, 0, 0, 200, h); var b = doc.Draw(0, turn, 2, 200, 0, w - 200, h); var off = 0;
                for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) if (At(whole, x, y) != (x < 200 ? At(a, x, y) : At(b, x - 200, y))) off++; Is("tiles meet at view turn " + turn, off == 0, off + " pixels differ");
            }
            Is("a turned view and its transform agree", worst == "", worst);
            var hits = doc.Find(0, "riser"); Is("a word is found where it is", hits.Count == 1 && hits[0].Boxes.Count == 1 && hits[0].Boxes[0] is var r && r.Left is > 195 and < 206 && r.Top is > 194 and < 204 && r.Height is > 8 and < 22, hits.Count + " " + hits.FirstOrDefault()?.Boxes[0]); Is("a missing word isn't found", doc.Find(0, "duct").Count == 0);
        }

        sealed class FakeDoc : IReviewDocument
        {
            public int Draws; public string Path => "fake"; public int PageCount => 2; public int Look => 0; public Size PageSize(int page) => new(2048, 1024); public PageTransform Transform(int page, int turn) => new(0, 0, 2048, 1024, turn * 90); public void Dispose() { }
            public Raster Draw(int page, int turn, double scale, int x, int y, int width, int height) { if (page == 1 && x == 0) throw new InvalidDataException("bad tile"); Interlocked.Increment(ref Draws); return new Raster(width, height, Enumerable.Repeat((byte)255, width * height * 4).ToArray()); }
        }

        static bool Wait(Func<bool> until, int ms = 8000) { var c = Stopwatch.StartNew(); while (!until()) { if (c.ElapsedMilliseconds > ms) return false; Thread.Sleep(2); } return true; }

        static void Tiles()
        {
            var doc = new FakeDoc(); using var store = new TileStore(100L << 20); List<TileKey> Keys(int page, Paper paper) => Enumerable.Range(0, 8).Select(i => new TileKey(doc, 0, page, 0, 1, i % 4, i / 4, paper, paper == Paper.Original ? 0 : 18)).ToList();
            store.Want(Keys(0, Paper.Original)); var came = Wait(() => store.Idle); store.Want(Keys(0, Paper.Dark)); came &= Wait(() => store.Idle); Is("all tiles come", came && Keys(0, Paper.Dark).All(k => store.Get(k) != null));
            Is("changing paper doesn't draw the page again", doc.Draws == 8, doc.Draws + " draws"); Is("dark tiles are dark", store.Get(Keys(0, Paper.Dark)[0]) is { } d && At(d, 5, 5) == (18, 18, 18));
            var failed = 0; store.Failed += (k, ex) => Interlocked.Increment(ref failed); store.Want(Keys(1, Paper.Original)); Is("a tile that fails doesn't stop the others", Wait(() => store.Idle) && Wait(() => failed == 2) && Keys(1, Paper.Original).Count(k => store.Get(k) != null) == 6, failed + " failed");
            store.Forget(doc); Is("closing a drawing frees its tiles", store.Bytes == 0, store.Bytes.ToString());
            using var small = new TileStore(3L << 20); small.Want(Keys(0, Paper.Original)); Wait(() => doc.Draws >= 20, 3000); small.Want([]); Wait(() => small.Idle); Is("the tile limit is kept", small.Bytes is > 0 and <= 3L << 20, small.Bytes.ToString());
        }

        /// <summary>Runs the window's own message loop until something is true.</summary>
        internal static bool Pump(Func<bool> until, int ms = 15000)
        {
            var clock = Stopwatch.StartNew(); var frame = new DispatcherFrame(); var good = false; var t = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
            t.Tick += (s, e) => { good = until(); if (good || clock.ElapsedMilliseconds > ms) { t.Stop(); frame.Continue = false; } }; t.Start(); Dispatcher.PushFrame(frame); return good;
        }

        internal static MainWindow Offscreen(string theme, out Settings settings)
        {
            settings = new Settings(Path.Combine(AppInfo.Home, "window-check.txt")); settings["theme"] = theme; settings["paper"] = "follow"; settings["invert"] = "0";
            if (Application.Current == null) { _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; Theme.Start(theme); } else Theme.Apply(theme);
            var m = new MainWindow(settings) { AskSave = n => Answer.Leave }; m.W.WindowStartupLocation = WindowStartupLocation.Manual; m.W.Left = -20000; m.W.Top = 0; m.W.ShowActivated = false; m.W.ShowInTaskbar = false; m.W.Show(); return m;
        }

        internal static BitmapSource Picture(Window w)
        {
            w.UpdateLayout(); var root = (FrameworkElement)w.Content; var dpi = VisualTreeHelper.GetDpi(root).DpiScaleX; var b = new RenderTargetBitmap((int)(root.ActualWidth * dpi), (int)(root.ActualHeight * dpi), 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
            var back = new DrawingVisual(); using (var d = back.RenderOpen()) d.DrawRectangle(w.Background, null, new Rect(root.RenderSize)); b.Render(back); b.Render(root); return b;
        }

        /// <summary>The share of the window that is near white.</summary>
        internal static double White(BitmapSource b) { var p = new byte[b.PixelWidth * b.PixelHeight * 4]; b.CopyPixels(p, b.PixelWidth * 4, 0); var n = 0; for (var i = 0; i < p.Length; i += 4) if (p[i] > 225 && p[i + 1] > 225 && p[i + 2] > 225) n++; return n * 4.0 / p.Length; }

        static void RealWindow()
        {
            var good = Path.Combine(AppInfo.Home, "window.pdf"); File.WriteAllBytes(good, TinyPdf.Page("0 0 842 595", "2 w 100 100 m 700 500 l S BT /F 20 Tf 200 200 Td (Riser A riser B) Tj ET", "", "/Font<</F<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>>>"));
            var bad = Path.Combine(AppInfo.Home, "broken.pdf"); File.WriteAllText(bad, "not a drawing"); var m = Offscreen("dark", out var settings);
            try
            {
                Is("the start page has no white in dark", White(Picture(m.W)) < 0.01, White(Picture(m.W)).ToString("0.000"));
                var open = m.Open([bad, good]); Is("a drawing opens and is drawn", Pump(() => open.IsCompleted && m.Canvas.Tab != null && m.Canvas.Complete && m.Canvas.Tab.View.Zoom > 0.5), "zoom " + m.Canvas.Tab?.View.Zoom);
                Is("a broken file is reported and the good one still opens", m.Open_.Count == 1 && m.W.Get<TextBlock>("Status").Text.Contains("broken.pdf")); Is("nothing is white on dark paper", White(Picture(m.W)) < 0.02, White(Picture(m.W)).ToString("0.000"));
                var zoom = m.Canvas.Tab!.View.Zoom; m.Canvas.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, 120) { RoutedEvent = UIElement.MouseWheelEvent }); Is("the wheel zooms", Pump(() => Math.Abs(m.Canvas.Tab.View.Zoom / zoom - 1.25) < 1e-6, 5000)); Is("sharp tiles follow the wheel", Pump(() => m.Canvas.Complete && m.Canvas.Tab.Sharp > m.Canvas.Tab.Before, 5000));
                m.Canvas.Change(v => v.SetFit(FitMode.Page)); m.W.Get<TextBox>("Search").Text = "riser"; Pump(() => m.Canvas.Tab!.Hits.Count == 2 && m.Canvas.Tab.Hit == 0, 5000); Is("search fills the count", m.W.Get<TextBlock>("Found").Text == "1 of 2", m.W.Get<TextBlock>("Found").Text);
                m.NextPaper(); Pump(() => m.Canvas.Complete, 5000); Is("the paper button gives the original back", m.Canvas.Paper == Paper.Original && White(Picture(m.W)) > 0.2, m.Canvas.Paper.ToString());
                m.Frame.Toggle(); Pump(() => m.Frame.Parked, 3000); Is("shrinking leaves the bar", m.W.ActualHeight is > 40 and < 70, m.W.ActualHeight.ToString("0")); m.Frame.Toggle(); Pump(() => !m.Frame.Parked, 3000); Is("it opens at its own height", Math.Abs(m.W.ActualHeight - 860) < 2, m.W.ActualHeight.ToString("0"));
                m.Close(m.Open_[0]); Is("closing the last drawing shows the start page", m.W.Get<Border>("StartPage").IsVisible && m.Canvas.Tab == null); Is("the drawing isn't locked or changed", Try(() => File.Delete(good)));
            }
            finally { m.W.Close(); }
            static bool Try(Action a) { try { a(); return true; } catch (IOException) { return false; } }
        }
    }

    /// <summary>The window on real drawings: pictures to look at and the times that matter.</summary>
    static class Tour
    {
        public static void Run(string samples, string to, string only)
        {
            Directory.CreateDirectory(to); var m = Checks.Offscreen("dark", out _); Checks.Pump(() => false, 300); Survey.Png(Checks.Picture(m.W), Path.Combine(to, "start_dark.png"));
            foreach (var file in Directory.GetFiles(samples, "*.pdf").Where(f => f.Contains(only)))
            {
                var name = Path.GetFileNameWithoutExtension(file); long Time(Action a) { var c = Stopwatch.StartNew(); a(); var ok = Checks.Pump(() => m.Canvas.Complete, 30000); return ok ? c.ElapsedMilliseconds : -1; }
                var clock = Stopwatch.StartNew(); var open = m.Open([file]); Checks.Pump(() => open.IsCompleted && m.Canvas.Complete, 30000); var first = clock.ElapsedMilliseconds; Checks.Pump(() => false, 1500); Survey.Png(Checks.Picture(m.W), Path.Combine(to, name + "_dark.png"));
                Checks.Pump(() => m.Canvas.Tab?.Details != null, 30000);
                var original = Time(m.NextPaper); var v = m.Canvas.Tab!.View; var zoomed = Time(() => m.Canvas.Change(x => x.ZoomAt(x.Width * 0.4, x.Height * 0.4, 6))); var dark = Time(m.NextPaper); Checks.Pump(() => false, 200); Survey.Png(Checks.Picture(m.W), Path.Combine(to, name + "_zoomed.png"));
                var deep = Time(() => m.Canvas.Change(x => x.ZoomAt(x.Width * 0.4, x.Height * 0.4, 1000))); var pan = 0.0; m.Canvas.Change(x => x.SetFit(FitMode.Width)); Checks.Pump(() => m.Canvas.Complete, 30000);
                for (var i = 0; i < 100; i++) { var c = Stopwatch.StartNew(); m.Canvas.Change(x => x.Pan(0, -4)); m.W.UpdateLayout(); pan = Math.Max(pan, c.Elapsed.TotalMilliseconds); }
                var turned = Time(() => m.Canvas.Go(m.Canvas.Tab.Page, 1)); m.Canvas.Go(m.Canvas.Tab.Page, 0); m.Canvas.Change(x => x.SetFit(FitMode.Page));
                Theme.Apply("light"); Checks.Pump(() => m.Canvas.Complete, 30000); Checks.Pump(() => false, 1000); Survey.Png(Checks.Picture(m.W), Path.Combine(to, name + "_light.png")); Theme.Apply("dark"); m.NextPaper();
                Console.WriteLine($"{name}: first view {first} ms, paper {original} ms, zoom {zoomed} ms, dark at zoom {dark} ms, zoom {Viewport.Most}x {deep} ms, turned {turned} ms, slowest pan step {pan:0.0} ms, tiles held {m.Canvas.Store.Bytes >> 20} MB (-1 is over 30 s)");
            }
            m.W.Close();
        }
    }
}
