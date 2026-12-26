using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>A PDF as the rest of the app sees it.</summary>
    public sealed class PdfReview : IReviewDocument, ITextSource, IDetails, ILayers
    {
        readonly byte[] _bytes; volatile PdfFile _file; readonly Size[] _sizes; readonly Dictionary<int, (Rect Box, int Rotate)> _boxes = []; readonly object _swap = new(); bool _closed; volatile int _look;
        public string Path { get; }
        public int PageCount => _sizes.Length;
        public int Look => _look;

        /// <summary>Reads the file, so not on the UI thread.</summary>
        public PdfReview(string path)
        {
            Path = path; _bytes = File.ReadAllBytes(path); _file = new PdfFile(_bytes);
            try { _sizes = _file.Sizes(); if (_sizes.Length == 0) throw new InvalidDataException("This PDF has no pages."); } catch { _file.Dispose(); throw; }
        }

        public Size PageSize(int page) => _sizes[page];

        public Raster Draw(int page, int turn, double scale, int x, int y, int width, int height) => _file.OnPage(page, p =>
        {
            lock (_boxes) if (!_boxes.ContainsKey(page)) _boxes[page] = PdfFile.Box(p);
            return PdfFile.Draw(p, scale, x, y, width, height, true, turn);
        });

        public PageTransform Transform(int page, int turn)
        {
            (Rect Box, int Rotate) b; bool had; lock (_boxes) had = _boxes.TryGetValue(page, out b);
            if (!had) { b = _file.OnPage(page, PdfFile.Box); lock (_boxes) _boxes[page] = b; }
            return new PageTransform(b.Box.Left, b.Box.Top, b.Box.Right, b.Box.Bottom, b.Rotate + turn * 90);
        }

        public List<TextHit> Find(int page, string words) => _file.OnPage(page, p =>
        {
            lock (_boxes) if (!_boxes.ContainsKey(page)) _boxes[page] = PdfFile.Box(p);
            var hits = new List<TextHit>(); var text = Native.FPDFText_LoadPage(p); if (text == IntPtr.Zero) return hits;
            var find = Native.FPDFText_FindStart(text, System.Text.Encoding.Unicode.GetBytes(words + "\0"), 0, 0);
            try
            {
                while (find != IntPtr.Zero && hits.Count < 5000 && Native.FPDFText_FindNext(find) != 0)
                {
                    var boxes = new List<Rect>(); var n = Native.FPDFText_CountRects(text, Native.FPDFText_GetSchResultIndex(find), Native.FPDFText_GetSchCount(find));
                    for (var i = 0; i < n; i++) if (Native.FPDFText_GetRect(text, i, out var l, out var t, out var r, out var b) != 0) boxes.Add(new Rect(new Point(l, b), new Point(r, t)));
                    if (boxes.Count > 0) hits.Add(new TextHit(page, boxes));
                }
            }
            finally { if (find != IntPtr.Zero) Native.FPDFText_FindClose(find); Native.FPDFText_ClosePage(text); }
            return hits;
        });

        public Details Read()
        {
            var facts = new List<(string, string)>(); var layers = new List<Layer>(); var warnings = new List<string>(); var info = new FileInfo(Path);
            facts.Add(("File", System.IO.Path.GetFileName(Path))); facts.Add(("Folder", System.IO.Path.GetDirectoryName(Path) ?? "")); facts.Add(("Size", _bytes.Length < 1048576 ? $"{_bytes.Length / 1024.0:0} KB" : $"{_bytes.Length / 1048576.0:0.0} MB"));
            if (info.Exists) facts.Add(("Changed", info.LastWriteTime.ToString("d MMM yyyy HH:mm")));
            var about = _file.About(); foreach (var (name, value) in about.Facts) if (value != "") facts.Add((name, value)); facts.Add(("Pages", PageCount.ToString()));
            var sizes = _sizes.Select(s => { double w = Sheets.Mm(s.Width), h = Sheets.Mm(s.Height); return Sheets.Name(w, h) is { Length: > 0 } iso ? iso : $"{w:0} x {h:0} mm"; }).GroupBy(s => s).ToList(); if (PageCount > 1) facts.Add(("Sheets", string.Join(", ", sizes.Take(6).Select(g => $"{g.Count()} x {g.Key}")) + (sizes.Count > 6 ? "..." : "")));
            warnings.AddRange(about.Warnings);
            try { PdfDetails.Read(_bytes, layers, warnings); }
            catch (Exception ex) { Log.Error("details of " + Path, ex); warnings.Add("The layers and fonts could not be read, so they aren't listed here. The drawing itself is shown as normal."); }
            facts.Add(("Layers", layers.Count.ToString())); return new Details(facts, about.Bookmarks, layers, warnings);
        }

        public void ShowLayers(IReadOnlyCollection<int> shown)
        {
            var next = new PdfFile(PdfDetails.With(_bytes, shown)); PdfFile old;
            lock (_swap)
            {
                if (_closed || next.PageCount != PageCount) { next.Dispose(); ObjectDisposedException.ThrowIf(_closed, this); throw new InvalidDataException("The layers of this drawing can't be switched."); }
                old = _file; _file = next; _look++; // in this order: a tile for the new look must come from the new copy
            }
            old.Dispose();
        }

        public void Dispose() { lock (_swap) { _closed = true; _file.Dispose(); } }
    }
}
