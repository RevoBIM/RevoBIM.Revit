using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>A PDF as the rest of the app sees it.</summary>
    public sealed class PdfReview : IReviewDocument, ITextSource, IDetails, ILayers, IMarkupStore, ISnip
    {
        byte[] _bytes; byte[]? _plain; IReadOnlyCollection<int>? _shown; IReadOnlyCollection<(int, int)> _hidden = []; volatile PdfFile _file; volatile PdfPages? _pages; readonly Size[] _sizes; readonly Dictionary<int, (Rect Box, int Rotate)> _boxes = []; readonly object _swap = new(); bool _closed; volatile int _look;
        public string Path { get; private set; }
        public int PageCount => _sizes.Length;
        public int Look => _look;

        /// <summary>Reads the file, so not on the UI thread.</summary>
        public PdfReview(string path) : this(path, File.ReadAllBytes(path)) { }

        PdfReview(string path, byte[] bytes)
        {
            Path = path; _bytes = bytes; _file = new PdfFile(_bytes);
            try { _sizes = _file.Sizes(); if (_sizes.Length == 0) throw new InvalidDataException("This PDF has no pages."); } catch { _file.Dispose(); throw; }
            if (PdfPainter.Count > 0) _pages = new PdfPages(_bytes);
            if (SnipPdf.Read(bytes) is { } snip && _file.OnPage(0, PdfFile.Box) is { Rotate: 0 } b) { Picture = snip.Picture; Dots = snip.Dots; Space = b.Box; }
        }

        public Rect? Picture { get; } public double Dots { get; } public Rect Space { get; private set; }

        public void Resize(Rect space)
        {
            if (Picture == null) throw new InvalidOperationException("Only a snip's page can be made bigger.");
            lock (_change)
            {
                var was = _plain; _plain = SnipPdf.Resize(_plain ?? _bytes, space);
                try { Use(_shown == null ? Base() : PdfDetails.With(Base(), _shown), () => { Space = space; _sizes[0] = new Size(space.Width, space.Height); lock (_boxes) _boxes[0] = (space, 0); }); } catch { _plain = was; throw; }
            }
        }

        public Size PageSize(int page) => _sizes[page];

        public Raster Draw(int page, int turn, double scale, int x, int y, int width, int height)
        {
            if (_pages is not { } pages || Single) return Alone(page, turn, scale, x, y, width, height);
            return PdfPainter.With(pages, page, (painter, p) => { lock (_boxes) if (!_boxes.ContainsKey(page)) _boxes[page] = painter.Box(p); return painter.Draw(p, scale, x, y, width, height, turn); });
        }

        /// <summary>The bench sets this, to time one engine against several.</summary>
        internal static bool Single { get; set; }

        /// <summary>For when the copies of the engine are missing.</summary>
        Raster Alone(int page, int turn, double scale, int x, int y, int width, int height) => _file.OnPage(page, p =>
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

        public void ShowLayers(IReadOnlyCollection<int> shown) { lock (_change) { Use(PdfDetails.With(Base(), shown)); _shown = shown; } }

        /// <summary>What the page is drawn from before layers: no markups of ours, and none that are hidden.</summary>
        byte[] Base() => _hidden.Count == 0 ? _plain ?? _bytes : PdfMarks.Hide(_plain ?? _bytes, _hidden);

        public void HideOthers(IReadOnlyCollection<(int Page, int Index)> which)
        {
            lock (_change) { var was = _hidden; _hidden = which; try { var bytes = Base(); Use(_shown == null ? bytes : PdfDetails.With(bytes, _shown)); } catch { _hidden = was; throw; } }
        }

        // ---- markups ----

        readonly object _change = new();

        public MarksRead ReadMarkups()
        {
            lock (_change) { var (found, without) = PdfMarks.Read(_bytes); _plain = without ?? _bytes; if (without != null) Use(_shown == null ? without : PdfDetails.With(without, _shown)); return found; }
        }

        public void SaveMarkups(IReadOnlyList<Markup> marks, string path)
        {
            lock (_change)
            {
                var plain = _plain ?? throw new InvalidOperationException("The markups in this drawing have not been read yet."); var over = string.Equals(path, Path, StringComparison.OrdinalIgnoreCase);
                if (over && _file.Signed) throw new InvalidOperationException("This drawing is signed, and saving into it would break the signature. Use Save as.");
                if (over && File.Exists(path) && !File.ReadAllBytes(path).AsSpan().SequenceEqual(_bytes)) throw new IOException("This file has been changed by something else since it was opened. Use Save as, so that neither version is lost.");
                var made = PdfMarks.With(plain, marks); PdfMarks.Check(plain, made, marks); PdfMarks.Put(path, made); _bytes = made; Path = path;
            }
        }

        public IReviewDocument With(IReadOnlyList<Markup> marks) { lock (_change) { var made = PdfMarks.With(Base(), marks); return new PdfReview(Path, _shown == null ? made : PdfDetails.With(made, _shown)); } }

        /// <summary>Draws from another copy of the same drawing from now on.</summary>
        void Use(byte[] bytes, Action? also = null)
        {
            var next = new PdfFile(bytes); PdfFile old; PdfPages? oldPages;
            lock (_swap)
            {
                if (_closed || next.PageCount != PageCount) { next.Dispose(); ObjectDisposedException.ThrowIf(_closed, this); throw new InvalidDataException("The layers of this drawing can't be switched."); }
                old = _file; oldPages = _pages; _file = next; if (oldPages != null) _pages = new PdfPages(bytes); also?.Invoke(); _look++; // in this order: a tile for the new look must come from the new copy
            }
            old.Dispose(); oldPages?.Dispose();
        }

        public void Dispose() { lock (_swap) { _closed = true; _file.Dispose(); _pages?.Dispose(); } }
    }
}
