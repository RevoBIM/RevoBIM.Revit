using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>A PDF as the rest of the app sees it.</summary>
    public sealed class PdfReview : IReviewDocument, ITextSource
    {
        readonly PdfFile _file; readonly Size[] _sizes; readonly Dictionary<int, (Rect Box, int Rotate)> _boxes = [];
        public string Path { get; }
        public int PageCount => _sizes.Length;

        /// <summary>Reads the file, so not on the UI thread.</summary>
        public PdfReview(string path)
        {
            Path = path; _file = new PdfFile(path);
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

        public void Dispose() => _file.Dispose();
    }
}
