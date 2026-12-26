using System;
using System.Collections.Generic;
using System.Drawing.Printing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using RevoBIM.Redline.Core;
using Gdi = System.Drawing;

namespace RevoBIM.Redline.UI
{
    sealed record PrintPaper(string Name, Size Mm, Thickness Margin, PaperSize Size);

    /// <param name="Percent">Null fits each sheet inside the printer's margins.</param>
    /// <param name="File">Only for printers that make a file, so that they don't ask for its name.</param>
    sealed record PrintJob(IReviewDocument Doc, List<int> Pages, string Printer, PrintPaper Paper, double? Percent, int Copies, Paper Colours, int Level, string? File = null);

    /// <summary>Prints what is on the screen's own drawing engine, a strip at a time, so a print always matches the view.</summary>
    static class Printing
    {
        [StructLayout(LayoutKind.Sequential)] struct BITMAPINFOHEADER { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; }
        [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int what);
        [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
        [DllImport("gdi32.dll", SetLastError = true)] static extern int StretchDIBits(IntPtr dc, int x, int y, int w, int h, int sx, int sy, int sw, int sh, byte[] bits, ref BITMAPINFOHEADER info, uint usage, uint how);

        /// <summary>Asks the printer, which can take seconds over a network. Not on the UI thread.</summary>
        public static List<PrintPaper> Papers(string printer)
        {
            var s = new PrinterSettings { PrinterName = printer }; if (!s.IsValid) throw new InvalidOperationException("The printer could not be reached.");
            var list = new List<PrintPaper>(); var page = new PageSettings(s) { Landscape = false };
            foreach (PaperSize p in s.PaperSizes)
            {
                if (p.Width <= 0 || p.Height <= 0) continue; page.PaperSize = p; var a = page.PrintableArea; const double mm = 0.254;
                var margin = a.Width <= 0 || a.Height <= 0 ? new Thickness(5) : new Thickness(Math.Max(0, a.X * mm), Math.Max(0, a.Y * mm), Math.Max(0, (p.Width - a.Right) * mm), Math.Max(0, (p.Height - a.Bottom) * mm));
                list.Add(new PrintPaper(p.PaperName, Sheets.Exact(new Size(p.Width * mm, p.Height * mm)), margin, p));
            }
            return list;
        }

        public static Placed Place(PrintJob job, int page) { var s = job.Doc.PageSize(page); return PrintPlan.Place(new Size(Sheets.Mm(s.Width), Sheets.Mm(s.Height)), job.Paper.Mm, job.Paper.Margin, job.Percent); }

        /// <summary>Blocks until the last page has gone to the printer. A cancelled job is taken back.</summary>
        public static void Run(PrintJob job, Action<int> page, CancellationToken stop)
        {
            using var doc = new PrintDocument { DocumentName = System.IO.Path.GetFileName(job.Doc.Path), PrintController = new StandardPrintController() }; var at = 0;
            doc.PrinterSettings.PrinterName = job.Printer; doc.PrinterSettings.Copies = (short)job.Copies; if (job.File != null) { doc.PrinterSettings.PrintToFile = true; doc.PrinterSettings.PrintFileName = job.File; }
            doc.QueryPageSettings += (s, e) => { e.PageSettings.PaperSize = job.Paper.Size; var p = Place(job, job.Pages[at]); e.PageSettings.Landscape = p.Landscape != job.Paper.Mm.Width > job.Paper.Mm.Height; e.Cancel = stop.IsCancellationRequested; };
            doc.PrintPage += (s, e) =>
            {
                page(at); var g = e.Graphics!; var dc = g.GetHdc(); double dx = GetDeviceCaps(dc, 88), dy = GetDeviceCaps(dc, 90); int ox = GetDeviceCaps(dc, 112), oy = GetDeviceCaps(dc, 113); g.ReleaseHdc(dc);
                DrawPage(g, job, job.Pages[at], dx, dy, ox, oy, stop); e.Cancel = stop.IsCancellationRequested; e.HasMorePages = !e.Cancel && ++at < job.Pages.Count;
            };
            doc.Print(); stop.ThrowIfCancellationRequested();
        }

        /// <param name="ox">How far the printer's first dot is from the edge of the paper, in dots.</param>
        internal static void DrawPage(Gdi.Graphics g, PrintJob job, int page, double dx, double dy, int ox, int oy, CancellationToken stop)
        {
            var place = Place(job, page);
            // Whole printer dots to each drawn dot, and no finer than the eye can use: an A1 at 1200 dots an inch would be 4 GB.
            var most = Math.Max(place.Paper.Width, place.Paper.Height) <= 421 ? 600 : 400; var dots = dx / Math.Ceiling(dx / most); var scale = dots / 72 * place.Percent / 100;
            var (w, h) = TileStore.Pixels(job.Doc, page, 0, scale); double left = place.On.X / 25.4 * dx - ox, top = place.On.Y / 25.4 * dy - oy, kx = place.On.Width / 25.4 * dx / w, ky = place.On.Height / 25.4 * dy / h; const int tile = 2048;
            double pw = place.Paper.Width / 25.4 * dx, ph = place.Paper.Height / 25.4 * dy; var map = job.Colours == Paper.Original ? null : PaperMap.For(job.Level / 255.0, job.Colours == Paper.Inverted);
            // Plain GDI, which puts every dot where it is told. GDI+ lost a row of dots wherever two pieces met.
            var dc = g.GetHdc();
            try { Pieces(dc); } finally { g.ReleaseHdc(dc); }

            void Pieces(IntPtr dc) { SetStretchBltMode(dc, 3); for (var y = 0; y < h; y += tile) for (var x = 0; x < w; x += tile)
            {
                if (stop.IsCancellationRequested) return; int tw = Math.Min(tile, w - x), th = Math.Min(tile, h - y);
                int l = (int)Math.Round(left + x * kx), t = (int)Math.Round(top + y * ky), r = (int)Math.Round(left + (x + tw) * kx), b = (int)Math.Round(top + (y + th) * ky); if (r <= 0 || b <= 0 || l >= pw || t >= ph) continue;
                var part = job.Doc.Draw(page, 0, scale, x, y, tw, th); map?.Apply(part.Pixels, 4); if (map == null && Blank(part.Pixels)) continue;
                var info = new BITMAPINFOHEADER { Size = 40, Width = tw, Height = -th, Planes = 1, Bits = 32 }; // minus: the top row comes first
                if (StretchDIBits(dc, l, t, r - l, b - t, 0, 0, tw, th, part.Pixels, ref info, 0, 0xCC0020) == 0) throw new InvalidOperationException("The printer refused part of page " + (page + 1) + ".");
            } }
        }

        static bool Blank(byte[] p) { foreach (var v in MemoryMarshal.Cast<byte, int>(p)) if ((v & 0xFFFFFF) != 0xFFFFFF) return false; return true; }
    }
}
