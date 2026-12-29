using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using RevoBIM.Helpers;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    /// <summary>
    /// The part that waits by the clock for the snip shortcut, so that it works with the main window closed. A small program of its own (the same exe, started with --snip), with no WPF in it:
    /// it takes the picture, asks what to do with it, and hands it to Redline.
    /// </summary>
    static class Snipper
    {
        static readonly string Name = OneWindow.Name + ".Snip"; static Mutex? _held;
        static bool Running { get { if (!Mutex.TryOpenExisting(Name, out var m)) return false; m.Dispose(); return true; } }

        /// <summary>True when the helper runs but another program, such as another snipping tool, has its shortcut.</summary>
        public static bool Waiting { get { if (!Running) return false; if (!Mutex.TryOpenExisting(Name + ".Key", out var m)) return true; m.Dispose(); return false; } }
        static Mutex? _key;
        /// <summary>Lets the main window know whether the shortcut works.</summary>
        internal static void Holds(bool key) { if (key) _key ??= new Mutex(false, Name + ".Key"); else { _key?.Dispose(); _key = null; } }

        /// <summary>Takes a snip now, as the button does.</summary>
        public static void Ask() { if (!Running || !OneWindow.Send(Name, "snip", 1500)) Start("--snip now"); }
        /// <summary>Called when Redline opens, and after the settings change.</summary>
        public static void Follow(Settings settings) { if (settings["snip"] == "1") { if (!Running) Start("--snip"); else OneWindow.Send(Name, "again", 1500); } else Stop(); }
        /// <summary>Ends it and waits until it has gone, so its files can be replaced.</summary>
        public static void Stop() { if (!Running) return; OneWindow.Send(Name, "stop", 1500); for (var i = 0; i < 50 && Running; i++) Thread.Sleep(100); }
        static void Start(string args) { try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false })?.Dispose(); } catch (Exception ex) { Log.Error("starting the snipper", ex); } }

        public static void Run(Settings settings, bool now)
        {
            _held = new Mutex(true, Name, out var first); if (!first) { if (now) OneWindow.Send(Name, "snip", 1500); return; }
            Application.EnableVisualStyles(); Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); Application.ThreadException += (s, e) => Log.Error("snipper", e.Exception);
            using var tray = new Tray(settings, now); Application.Run(tray); _held.ReleaseMutex(); _held.Dispose();
        }

        /// <summary>True when no other program has this key. False too when our own snipper holds it.</summary>
        public static bool Free(HotKey k) { if (!RegisterHotKey(IntPtr.Zero, 0x5252, k.Modifiers, k.Code)) return false; UnregisterHotKey(IntPtr.Zero, 0x5252); return true; }

        [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr window, int id, int modifiers, int key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p, int flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int kind, out int x, out int y);
        internal static int Dpi(Point p) => GetDpiForMonitor(MonitorFromPoint(p, 2), 0, out var x, out _) == 0 && x >= 96 ? x : 96;
    }

    sealed class Tray : ApplicationContext
    {
        sealed class Ear(Action pressed) : NativeWindow { public void Open() => CreateHandle(new CreateParams()); protected override void WndProc(ref Message m) { if (m.Msg == 0x0312) pressed(); base.WndProc(ref m); } }

        readonly Settings _path; readonly NotifyIcon _icon; readonly Ear _ear; readonly Control _here = new(); readonly ToolStripMenuItem _snip; bool _snipping; Settings _settings; readonly System.Windows.Forms.Timer _again = new() { Interval = 5000 };

        public Tray(Settings settings, bool now)
        {
            _path = _settings = settings; _here.CreateControl(); _ = _here.Handle; _ear = new Ear(Snip); _ear.Open();
            var menu = new ContextMenuStrip(); _snip = new ToolStripMenuItem("Snip part of the screen", null, (s, e) => Later(Snip)); menu.Items.Add(_snip); menu.Items.Add("Open Redline", null, (s, e) => OneWindow.Hand([])); menu.Items.Add("Open the snips folder", null, (s, e) => { Directory.CreateDirectory(Snips.Folder); Process.Start(new ProcessStartInfo(Snips.Folder) { UseShellExecute = true })?.Dispose(); }); menu.Items.Add(new ToolStripSeparator()); menu.Items.Add("Stop snipping until next time", null, (s, e) => ExitThread());
            menu.Opening += (s, e) => Looks.Paint(menu, _settings); _icon = new NotifyIcon { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!), ContextMenuStrip = menu, Visible = true }; _icon.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Later(Snip); };
            _again.Tick += (s, e) => Listen(true, true); Listen(true); OneWindow.Listen(OneWindow.Name + ".Snip", words => _here.BeginInvoke(() => { switch (words.FirstOrDefault()) { case "snip": Snip(); break; case "stop": ExitThread(); break; case "again": _settings = Settings.Again(_path); Listen(false); break; } }));
            if (now) Later(Snip);
        }

        /// <summary>After the menu has gone from the screen.</summary>
        void Later(Action a) { var t = new System.Windows.Forms.Timer { Interval = 250 }; t.Tick += (s, e) => { t.Dispose(); a(); }; t.Start(); }

        /// <param name="retry">Another program had the key. It is tried again quietly until that one lets go.</param>
        void Listen(bool first, bool retry = false)
        {
            var key = HotKey.Read(_settings["snip_key"])!.Value; if (!first) Snipper.UnregisterHotKey(_ear.Handle, 1); var got = Snipper.RegisterHotKey(_ear.Handle, 1, key.Modifiers | 0x4000, key.Code); /* 0x4000: holding it down counts once */ Snipper.Holds(got); _again.Enabled = !got; if (retry && !got) return;
            _snip.ShortcutKeyDisplayString = got ? key.ToString() : ""; _icon.Text = got ? $"RevoBIM Redline: {key} snips the screen" : $"RevoBIM Redline: {key} is taken by another program"; Log.Write(got ? $"snipper: listening for {key}" : $"PROBLEM snipper: {key} is taken by another program");
            if (!got) _icon.ShowBalloonTip(6000, "Snipping with Redline", $"{key} is already used by another program. Free it there, or choose another in Redline's Settings.", ToolTipIcon.Warning);
        }

        void Snip()
        {
            if (_snipping) return; _snipping = true; try { using var o = new Overlay(_settings); o.ShowDialog(); } catch (Exception ex) { Log.Error("snip", ex); _icon.ShowBalloonTip(5000, "Snipping with Redline", "The snip did not work: " + ex.Message, ToolTipIcon.Warning); } finally { _snipping = false; }
        }

        protected override void Dispose(bool disposing) { if (disposing) { _again.Dispose(); Snipper.UnregisterHotKey(_ear.Handle, 1); _icon.Visible = false; _icon.Dispose(); _ear.DestroyHandle(); _here.Dispose(); } base.Dispose(disposing); }
    }

    /// <summary>The house colours, for the menus.</summary>
    static class Looks
    {
        sealed class Colours(Func<string, Color> c) : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground => c("CardFill"); public override Color ImageMarginGradientBegin => c("CardFill"); public override Color ImageMarginGradientMiddle => c("CardFill"); public override Color ImageMarginGradientEnd => c("CardFill");
            public override Color MenuBorder => c("EdgeFill"); public override Color MenuItemBorder => c("BlueFill"); public override Color MenuItemSelected => c("SelectFill"); public override Color MenuItemSelectedGradientBegin => c("SelectFill"); public override Color MenuItemSelectedGradientEnd => c("SelectFill"); public override Color SeparatorDark => c("EdgeFill"); public override Color SeparatorLight => c("CardFill");
        }

        public static Color Of(Settings s, string key) { var dark = s["theme"] == "dark" || s["theme"] != "light" && SystemTheme.IsDark() != false; var p = Theme.Palette.First(x => x.Key == key); return ColorTranslator.FromHtml(dark ? p.Dark : p.Light); }
        public static void Paint(ToolStrip menu, Settings s) { menu.Renderer = new ToolStripProfessionalRenderer(new Colours(k => Of(s, k))) { RoundedEdges = false }; foreach (ToolStripItem i in menu.Items) i.ForeColor = Of(s, "TextFill"); }
    }

    /// <summary>The screen as it was when the shortcut was pressed, over every monitor, with a box to drag. In real pixels throughout, so monitors with different scaling are all right.</summary>
    sealed class Overlay : Form
    {
        readonly Rectangle _area; readonly Bitmap _seen, _dim; readonly ContextMenuStrip _menu = new(); readonly Font _font = new("Segoe UI", 10f); Point _from, _at; bool _dragging; internal Rectangle Box;

        /// <param name="picture">Only the bench gives one, in place of the screen.</param>
        public Overlay(Settings settings, Bitmap? picture = null)
        {
            var clock = Stopwatch.StartNew(); _area = picture == null ? SystemInformation.VirtualScreen : new Rectangle(new Point(-30000, 0), picture.Size); _seen = picture ?? new Bitmap(_area.Width, _area.Height, PixelFormat.Format32bppPArgb); if (picture == null) using (var g = Graphics.FromImage(_seen)) g.CopyFromScreen(_area.Location, Point.Empty, _area.Size);
            _dim = new Bitmap(_seen); using (var g = Graphics.FromImage(_dim)) using (var b = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillRectangle(b, 0, 0, _dim.Width, _dim.Height);
            AutoScaleMode = AutoScaleMode.None; FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual; Bounds = _area; ShowInTaskbar = false; TopMost = true; DoubleBuffered = true; KeyPreview = true; Cursor = Cursors.Cross; Text = "Redline snip"; _at = Here(MousePosition);
            foreach (var (text, act) in new (string, Action)[] { ("Edit in Redline", Edit), ("Copy", Copy), ("Save as...", SaveAs) }) _menu.Items.Add(text, null, (s, e) => Do(act)); _menu.Items[0].Font = new Font(_menu.Font, FontStyle.Bold); _menu.Items.Add(new ToolStripSeparator()); _menu.Items.Add("Cancel", null, (s, e) => Close()); Looks.Paint(_menu, settings);
            Shown += (s, e) => { Bounds = _area; Activate(); Snipper.SetForegroundWindow(Handle); Log.Write($"snip: overlay in {clock.ElapsedMilliseconds} ms, {_area.Width} x {_area.Height}"); };
        }

        Point Here(Point screen) => new(screen.X - _area.X, screen.Y - _area.Y);

        /// <summary>Windows asks for a new size when a window meets a monitor with other scaling. This one covers them all as it is.</summary>
        protected override void WndProc(ref Message m) { if (m.Msg == 0x02E0) return; base.WndProc(ref m); }
        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.CompositingMode = CompositingMode.SourceCopy; g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half; var clip = e.ClipRectangle; g.DrawImage(_dim, clip, clip, GraphicsUnit.Pixel); var lit = Rectangle.Intersect(clip, Box); if (lit is { Width: > 0, Height: > 0 }) g.DrawImage(_seen, lit, lit, GraphicsUnit.Pixel); g.CompositingMode = CompositingMode.SourceOver; g.PixelOffsetMode = PixelOffsetMode.Default;
            using var pen = new Pen(Color.FromArgb(220, 31, 31), 2); if (Box.Width > 0) g.DrawRectangle(pen, Box);
            if (!_menu.Visible) { using var thin = new Pen(Color.FromArgb(160, 255, 255, 255)); g.DrawLine(thin, _at.X, 0, _at.X, Height); g.DrawLine(thin, 0, _at.Y, Width, _at.Y); }
            var tag = Tag_(); using var back = new SolidBrush(Color.FromArgb(230, 34, 41, 51)); g.FillRectangle(back, tag); TextRenderer.DrawText(g, Words, _font, tag, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        string Words => Box.Width > 0 ? $"{Box.Width} x {Box.Height}" : "Drag a box.  Enter: this screen.  Esc: cancel";
        Rectangle Tag_()
        {
            var s = TextRenderer.MeasureText(Words, _font); var r = new Rectangle(_at.X + 18, _at.Y + 18, s.Width + 14, s.Height + 8); var screen = Screen.FromPoint(new Point(_at.X + _area.X, _at.Y + _area.Y)).Bounds; screen.Offset(-_area.X, -_area.Y); if (r.Right > screen.Right) r.X = _at.X - 18 - r.Width; if (r.Bottom > screen.Bottom) r.Y = _at.Y - 18 - r.Height; return r;
        }

        /// <summary>Paints again only what a move touches, or big screens would lag.</summary>
        void Moved(Point to)
        {
            void Dirty() { Invalidate(new Rectangle(_at.X - 1, 0, 3, Height)); Invalidate(new Rectangle(0, _at.Y - 1, Width, 3)); var t = Tag_(); t.Inflate(2, 2); Invalidate(t); if (Box.Width > 0) { var b = Box; b.Inflate(3, 3); Invalidate(b); } }
            Dirty(); _at = to; if (_dragging) Box = Between(_from, to); Dirty(); Update();
        }

        internal static Rectangle Between(Point a, Point b) => Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Right) { Close(); return; } if (e.Button != MouseButtons.Left) return; _dragging = true; _from = e.Location; Box = default; Invalidate(); }
        protected override void OnMouseMove(MouseEventArgs e) => Moved(e.Location);
        protected override void OnMouseUp(MouseEventArgs e) { if (!_dragging || e.Button != MouseButtons.Left) return; _dragging = false; Box = Rectangle.Intersect(Between(_from, e.Location), new Rectangle(Point.Empty, _area.Size)); if (Box.Width < 4 || Box.Height < 4) Box = default; else Offer(e.Location); Invalidate(); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Close(); else if (e.KeyCode == Keys.Enter) { var s = Screen.FromPoint(MousePosition).Bounds; s.Offset(-_area.X, -_area.Y); Box = s; Invalidate(); Offer(_at); }
            e.Handled = true;
        }

        void Offer(Point at) { _menu.Show(this, at); _menu.Items[0].Select(); }

        void Do(Action act) { var box = Box; Hide(); try { act(); } catch (Exception ex) { Log.Error("snip", ex); MessageBox.Show("That did not work: " + ex.Message, AppInfo.Name); } Close(); }

        internal Bitmap Cut() { var b = new Bitmap(Box.Width, Box.Height, PixelFormat.Format24bppRgb); using (var g = Graphics.FromImage(b)) g.DrawImage(_seen, new Rectangle(Point.Empty, Box.Size), Box, GraphicsUnit.Pixel); var dpi = Snipper.Dpi(new Point(_area.X + Box.X + Box.Width / 2, _area.Y + Box.Y + Box.Height / 2)); b.SetResolution(dpi, dpi); return b; }

        internal static string Named(DateTime at) => $"Snip {at:yyyy-MM-dd HHmmss}";
        void Edit() { Directory.CreateDirectory(Snips.Folder); var file = Path.Combine(Snips.Folder, Named(DateTime.Now) + ".png"); using (var b = Cut()) b.Save(file, ImageFormat.Png); OneWindow.Hand([file]); }
        void Copy() { using var b = Cut(); Clipboard.SetDataObject(new DataObject(DataFormats.Bitmap, b), true, 5, 100); }
        void SaveAs()
        {
            using var d = new SaveFileDialog { Title = "Save the snip", Filter = "Picture (*.png)|*.png|Picture (*.jpg)|*.jpg", FileName = Named(DateTime.Now), InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures) }; if (d.ShowDialog() != DialogResult.OK) return; using var b = Cut(); b.Save(d.FileName, Path.GetExtension(d.FileName).Equals(".jpg", StringComparison.OrdinalIgnoreCase) ? ImageFormat.Jpeg : ImageFormat.Png);
        }

        protected override void Dispose(bool disposing) { if (disposing) { _seen.Dispose(); _dim.Dispose(); _menu.Dispose(); _font.Dispose(); } base.Dispose(disposing); }
    }
}
