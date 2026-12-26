using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.Pdf;
using RevoBIM.Redline.UI;

namespace RevoBIM.Redline.Tests
{
    /// <summary>How smooth moving is, on real sheets in the real window: the gaps between frames, the time the window's own thread is busy, and the wait for sharp linework.</summary>
    static class Speed
    {
        /// <summary>One plain rectangle. If this is not smooth, Windows is holding frames back and no other number here means anything.</summary>
        public static void Control()
        {
            var move = new TranslateTransform(); var v = new System.Windows.Shapes.Rectangle { Width = 200, Height = 200, Fill = Brushes.Orange, RenderTransform = move };
            foreach (var how in new[] { "moved", "redrawn" })
            {
                var w = new Window { Left = 40, Top = 40, Width = 900, Height = 600, Topmost = true, ShowActivated = false, WindowStyle = WindowStyle.None, Content = how == "moved" ? v : null }; var spin = new Redrawn(); if (how == "redrawn") w.Content = spin; w.Show(); Checks.Pump(() => false, 400); var c = Stopwatch.StartNew(); var n = 0;
                void Frame(object? s, EventArgs e) { n++; if (how == "moved") move.X = n % 300; else spin.InvalidateVisual(); }
                CompositionTarget.Rendering += Frame; Checks.Pump(() => false, 1500); CompositionTarget.Rendering -= Frame; Console.WriteLine($"control, {how}: {n * 1000 / c.ElapsedMilliseconds} frames a second"); w.Content = null; w.Close();
            }
        }
        sealed class Redrawn : FrameworkElement { int _n; protected override void OnRender(DrawingContext d) => d.DrawRectangle(Brushes.Orange, null, new Rect(_n++ % 300, 50, 200, 200)); }

        /// <summary>Tiles alone, with no window, so the screen makes no difference: one engine against all of them.</summary>
        public static void Engines(string samples, string only)
        {
            foreach (var file in Directory.GetFiles(samples, "*.pdf").Where(f => f.Contains(only)))
                foreach (var (single, threads) in new[] { (true, 2), (false, 0) })
                {
                    PdfReview.Single = single; var times = new List<string>();
                    for (var round = 0; round < 3; round++)
                    {
                        using var doc = new PdfReview(file); using var store = new TileStore(2L << 30, threads); var s = doc.PageSize(0); var line = new List<long>();
                        foreach (var (wide, paper) in new[] { (2400, Paper.Original), (4096, Paper.Original), (9000, Paper.Original), (20000, Paper.Dark) })
                        {
                            var scale = wide / Math.Max(s.Width, s.Height); var (w, h) = TileStore.Pixels(doc, 0, 0, scale); int cx = Math.Max(0, w / 1024 - 3), cy = Math.Max(0, h / 1024 - 2); var want = new List<TileKey>();
                            for (var y = cy; y < cy + 4 && y * 512 < h; y++) for (var x = cx; x < cx + 6 && x * 512 < w; x++) want.Add(new TileKey(doc, doc.Look, 0, 0, scale, x, y, paper, paper == Paper.Original ? 0 : 18)); var c = Stopwatch.StartNew(); store.Want(want); while (!store.Idle) System.Threading.Thread.Sleep(1); line.Add(c.ElapsedMilliseconds);
                        }
                        times.Add(string.Join("/", line));
                    }
                    Console.WriteLine($"{Path.GetFileName(file)}, {(single ? "one engine " : PdfPainter.Count + " engines")}: a screen of tiles at 2400/4096/9000/20000 dark pixels wide: {string.Join("  ", times)} ms");
                }
            PdfReview.Single = false;
        }

        public static void Run(string samples, string only)
        {
            Control(); Console.WriteLine($"graphics tier {RenderCapability.Tier >> 16}");
            foreach (var file in Directory.GetFiles(samples, "*.pdf").Where(f => f.Contains(only)))
            {
                var m = Checks.Offscreen("dark", out var settings); settings["paper"] = "original"; m.Repaper(); m.W.Left = 40; m.W.Top = 40; m.W.Width = 1700; m.W.Height = 1000; m.W.Topmost = true; // on the screen, or Windows doesn't draw it
                var clock = Stopwatch.StartNew(); var open = m.Open([file]); Checks.Pump(() => open.IsCompleted && m.Canvas.Complete, 30000); Console.WriteLine($"{Path.GetFileName(file)}: first view {clock.ElapsedMilliseconds} ms"); Checks.Pump(() => m.Canvas.Tab?.Details != null, 20000); Checks.Pump(() => false, 800);
                void Wheel(int notches) => m.Canvas.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, notches * 120) { RoutedEvent = UIElement.MouseWheelEvent });
                void Move(string what, int ms, Action<int> step)
                {
                    var gaps = new List<double>(); var busy = 0.0; var last = 0.0; var c = Stopwatch.StartNew(); var n = 0; TimeSpan seen = default; var cpu = Process.GetCurrentProcess().TotalProcessorTime;
                    void Frame(object? s, EventArgs e) { var at = ((RenderingEventArgs)e).RenderingTime; if (at == seen) return; seen = at; var now = c.Elapsed.TotalMilliseconds; if (last > 0) gaps.Add(now - last); last = now; var b = Stopwatch.StartNew(); step(n++); m.W.UpdateLayout(); busy += b.Elapsed.TotalMilliseconds; }
                    CompositionTarget.Rendering += Frame; Checks.Pump(() => c.ElapsedMilliseconds > ms, ms + 3000); CompositionTarget.Rendering -= Frame; var used = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds / Math.Max(1, n); gaps.Sort(); if (gaps.Count == 0) { Console.WriteLine("  " + what + ": no frames"); return; }
                    var sharp = Stopwatch.StartNew(); var ok = Checks.Pump(() => m.Canvas.Complete, 30000); Console.WriteLine($"  {what}: {gaps.Count * 1000 / ms} frames a second, usual gap {gaps[gaps.Count / 2]:0.0} ms, slow ones {gaps[gaps.Count * 95 / 100]:0.0} ms, worst {gaps[^1]:0.0} ms, window busy {busy / n:0.00} ms a frame, all cores {used:0.0} ms a frame, sharp {(ok ? sharp.ElapsedMilliseconds : -1)} ms after");
                }
                Move("zooming in", 1000, i => { if (i % 6 == 0 && i < 60) Wheel(1); });
                Move("panning close", 2000, i => m.Canvas.Change(v => v.Pan(i % 200 < 100 ? -9 : 9, i % 200 < 100 ? -5 : 5)));
                Move("zooming out", 1000, i => { if (i % 6 == 0 && i < 36) Wheel(-1); });
                Move("panning", 2000, i => m.Canvas.Change(v => v.Pan(i % 200 < 100 ? -9 : 9, i % 200 < 100 ? -5 : 5)));
                // One wheel step at a time, from the whole sheet inwards: how long until the linework is sharp again.
                m.Canvas.Change(v => v.SetFit(FitMode.Page)); Checks.Pump(() => m.Canvas.Complete, 30000); var waits = new List<long>(); for (var i = 0; i < 12; i++) { var z = m.Canvas.Tab!.View.Zoom; var c = Stopwatch.StartNew(); Wheel(1); Checks.Pump(() => m.Canvas.Tab.View.Zoom > z * 1.2 && m.Canvas.Complete, 30000); waits.Add(c.ElapsedMilliseconds); }
                Console.WriteLine("  sharp after each wheel step: " + string.Join(", ", waits) + " ms, average " + (int)waits.Average());
                waits.Clear(); for (var i = 0; i < 8; i++) { var c = Stopwatch.StartNew(); m.Canvas.Change(v => v.Pan(i % 2 == 0 ? -v.Width : v.Width * 0.9, i % 4 < 2 ? -v.Height * 0.9 : v.Height)); Checks.Pump(() => m.Canvas.Complete, 30000); waits.Add(c.ElapsedMilliseconds); } Console.WriteLine("  sharp after moving a whole screen: " + string.Join(", ", waits) + " ms");
                m.W.Close();
                using var doc = new PdfReview(file); foreach (var scale in new[] { 0.5, 1.5, 6 }) { var c = Stopwatch.StartNew(); var n = 0; for (var i = 0; i < 6; i++) { doc.Draw(0, 0, scale, 512 * (i % 3), 512 * (i / 3), 512, 512); n++; } Console.WriteLine($"  a tile at {scale}: {c.Elapsed.TotalMilliseconds / n:0} ms"); }
            }
        }
    }
}