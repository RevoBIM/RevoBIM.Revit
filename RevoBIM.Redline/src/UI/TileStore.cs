using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    enum Paper { Original, Dark, Inverted }

    /// <summary>One piece of a page at one scale. X of -1 is the whole page, drawn small, to show at once while the sharp pieces come. Level is how light dark paper is, 0 to 255, and 0 for the original.</summary>
    readonly record struct TileKey(IReviewDocument Doc, int Look, int Page, int Turn, double Scale, int X, int Y, Paper Paper, int Level);

    /// <summary>
    /// Draws tiles away from the window and keeps the ones last used, up to a limit. Each paper has its own copy, and dark ones are made from
    /// the finished original, so changing paper doesn't draw the page again.
    /// </summary>
    sealed class TileStore : IDisposable
    {
        sealed record Entry(TileKey Key, BitmapSource Picture, long Bytes);
        readonly object _gate = new(); readonly Dictionary<TileKey, LinkedListNode<Entry>> _have = []; readonly LinkedList<Entry> _byUse = []; readonly HashSet<TileKey> _busy = [], _failed = [];
        long _limit; List<TileKey> _want = []; bool _stop;
        public long Bytes { get; private set; }
        /// <summary>Pages drawn by the document, not counting ones made from a tile already held.</summary>
        public int Drawn { get; private set; }
        /// <summary>Both are raised on a worker thread.</summary>
        public event Action? Ready; public event Action<TileKey, Exception>? Failed;

        public long Limit { set { lock (_gate) { _limit = value; Trim(); } } }

        public TileStore(long limitBytes, int threads = 0)
        {
            _limit = limitBytes;
            // One for each painter, and one more so that dark paper can be made while they are all drawing.
            if (threads < 1) threads = Math.Max(2, Pdf.PdfPainter.Count + 1); for (var i = 0; i < threads; i++) new Thread(Run) { IsBackground = true, Name = "Tiles " + i, Priority = ThreadPriority.BelowNormal }.Start();
        }

        public BitmapSource? Get(TileKey key)
        {
            lock (_gate) { if (!_have.TryGetValue(key, out var n)) return null; _byUse.Remove(n); _byUse.AddFirst(n); return n.Value.Picture; }
        }

        /// <summary>What the view needs now, most wanted first. Anything asked for before and not started is forgotten.</summary>
        public void Want(List<TileKey> keys) { lock (_gate) { _want = keys; Monitor.PulseAll(_gate); } }

        public bool Idle { get { lock (_gate) return _busy.Count == 0 && _want.All(k => _have.ContainsKey(k) || _failed.Contains(k)); } }

        public void Forget(IReviewDocument doc)
        {
            lock (_gate)
            {
                _want = _want.Where(k => k.Doc != doc).ToList(); _failed.RemoveWhere(k => k.Doc == doc);
                foreach (var n in _have.Values.Where(n => n.Value.Key.Doc == doc).ToList()) Drop(n);
            }
        }

        void Drop(LinkedListNode<Entry> n) { _have.Remove(n.Value.Key); _byUse.Remove(n); Bytes -= n.Value.Bytes; }

        void Put(TileKey key, BitmapSource picture)
        {
            lock (_gate)
            {
                if (_have.ContainsKey(key)) return;
                var bytes = (long)picture.PixelWidth * picture.PixelHeight * 4; _have[key] = _byUse.AddFirst(new Entry(key, picture, bytes)); Bytes += bytes; Trim();
            }
        }

        void Trim() { while (Bytes > _limit && _byUse.Count > 1) Drop(_byUse.Last!); }

        void Run()
        {
            while (true)
            {
                TileKey key;
                lock (_gate)
                {
                    while (true)
                    {
                        if (_stop) return;
                        var at = _want.FindIndex(k => !_have.ContainsKey(k) && !_busy.Contains(k) && !_failed.Contains(k)); if (at >= 0) { key = _want[at]; break; }
                        Monitor.Wait(_gate);
                    }
                    _busy.Add(key);
                }
                Exception? wrong = null;
                try
                {
                    var plain = key with { Paper = Paper.Original, Level = 0 }; var picture = Get(plain);
                    if (picture == null) { picture = Draw(plain); lock (_gate) Drawn++; Put(plain, picture); }
                    if (key.Paper != Paper.Original) Put(key, Recolour(picture, key.Paper, key.Level));
                }
                catch (Exception ex) { wrong = ex; } // a damaged page must not take the thread with it
                lock (_gate) { _busy.Remove(key); if (wrong != null) _failed.Add(key); }
                if (wrong == null) Ready?.Invoke(); else if (wrong is not ObjectDisposedException) Failed?.Invoke(key, wrong);
            }
        }

        /// <summary>The page's size in pixels at a scale. The same rounding as the drawing itself, so tiles meet.</summary>
        public static (int Width, int Height) Pixels(IReviewDocument doc, int page, int turn, double scale)
        {
            var s = doc.PageSize(page); int w = Math.Max(1, (int)Math.Round(s.Width * scale)), h = Math.Max(1, (int)Math.Round(s.Height * scale)); return turn % 2 == 0 ? (w, h) : (h, w);
        }

        static BitmapSource Draw(TileKey k)
        {
            var (w, h) = Pixels(k.Doc, k.Page, k.Turn, k.Scale); const int t = Viewport.Tile;
            return Picture(k.X < 0 ? k.Doc.Draw(k.Page, k.Turn, k.Scale, 0, 0, w, h) : k.Doc.Draw(k.Page, k.Turn, k.Scale, k.X * t, k.Y * t, Math.Min(t, w - k.X * t), Math.Min(t, h - k.Y * t)));
        }

        static BitmapSource Picture(Raster r) { var b = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgr32, null, r.Pixels, r.Width * 4); b.Freeze(); return b; }

        static BitmapSource Recolour(BitmapSource from, Paper paper, int level)
        {
            var p = new byte[from.PixelWidth * from.PixelHeight * 4]; from.CopyPixels(p, from.PixelWidth * 4, 0); PaperMap.For(level / 255.0, paper == Paper.Inverted).Apply(p, 4);
            return Picture(new Raster(from.PixelWidth, from.PixelHeight, p));
        }

        /// <summary>Part of a page, not kept here. Blocks.</summary>
        public static BitmapSource Piece(IReviewDocument doc, int page, double scale, int x, int y, int width, int height, Paper paper, int level) { var plain = Picture(doc.Draw(page, 0, scale, x, y, width, height)); return paper == Paper.Original ? plain : Recolour(plain, paper, level); }

        /// <summary>A small picture of a whole page, not kept here. Blocks.</summary>
        public BitmapSource Small(IReviewDocument doc, int page, int turn, double longest, Paper paper, int level)
        {
            var s = doc.PageSize(page); var plain = Draw(new TileKey(doc, doc.Look, page, turn, longest / Math.Max(s.Width, s.Height), -1, 0, Paper.Original, 0));
            return paper == Paper.Original ? plain : Recolour(plain, paper, level);
        }

        public void Dispose() { lock (_gate) { _stop = true; Monitor.PulseAll(_gate); } }
    }
}
