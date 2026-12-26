using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>
    /// PDFium can only do one thing at a time, because its workings are shared inside the library. A copy of the file under another name is a library of its own,
    /// so each painter has one, with one thread that alone may call it. They draw different tiles of a page at the same time.
    /// </summary>
    sealed class PdfPainter
    {
        delegate void Plain(); delegate IntPtr LoadDoc(IntPtr data, UIntPtr size, IntPtr password); delegate void Handle(IntPtr h); delegate IntPtr LoadPage(IntPtr doc, int index); delegate float Length(IntPtr page); delegate int Number(IntPtr page); delegate int Bounds(IntPtr page, out FsRect r);
        delegate IntPtr NewBitmap(int w, int h, int format, IntPtr scan0, int stride); delegate void Fill(IntPtr bmp, int l, int t, int w, int h, uint colour); delegate void Render(IntPtr bmp, IntPtr page, int x, int y, int w, int h, int rotate, int flags);
        readonly LoadDoc _open; readonly Handle _close, _closePage, _freeBitmap; readonly LoadPage _page; readonly Length _width, _height; readonly Number _turn; readonly Bounds _box; readonly NewBitmap _bitmap; readonly Fill _fill; readonly Render _render;

        const int KeepOpen = 3;
        sealed class Held(IntPtr doc) { public readonly IntPtr Doc = doc; public readonly List<(int Index, IntPtr Page)> Pages = []; }
        readonly Dictionary<PdfPages, Held> _held = []; readonly BlockingCollection<Action> _queue = new();

        PdfPainter(IntPtr dll, string name)
        {
            T Get<T>(string call) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(dll, call));
            var begin = Get<Plain>("FPDF_InitLibrary"); _open = Get<LoadDoc>("FPDF_LoadMemDocument64"); _close = Get<Handle>("FPDF_CloseDocument"); _page = Get<LoadPage>("FPDF_LoadPage"); _closePage = Get<Handle>("FPDF_ClosePage");
            _width = Get<Length>("FPDF_GetPageWidthF"); _height = Get<Length>("FPDF_GetPageHeightF"); _turn = Get<Number>("FPDFPage_GetRotation"); _box = Get<Bounds>("FPDF_GetPageBoundingBox");
            _bitmap = Get<NewBitmap>("FPDFBitmap_CreateEx"); _fill = Get<Fill>("FPDFBitmap_FillRect"); _freeBitmap = Get<Handle>("FPDFBitmap_Destroy"); _render = Get<Render>("FPDF_RenderPageBitmap");
            new Thread(() => { begin(); foreach (var job in _queue.GetConsumingEnumerable()) job(); }) { IsBackground = true, Name = name, Priority = ThreadPriority.BelowNormal }.Start(); // the window always comes first
        }

        T Do<T>(Func<T> work)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously); _queue.Add(() => { try { done.SetResult(work()); } catch (Exception ex) { done.SetException(ex); } }); return done.Task.GetAwaiter().GetResult();
        }

        // ---- choosing one ----

        static readonly List<PdfPainter> All = Begin(), Free = [.. All];
        public static int Count => All.Count;

        static List<PdfPainter> Begin()
        {
            var list = new List<PdfPainter>(); var most = Math.Clamp(Environment.ProcessorCount / 3, 1, 6);
            for (var i = 1; i <= most; i++)
            {
                var file = Path.Combine(AppContext.BaseDirectory, "engines", $"pdfium{i}.dll");
                try { if (File.Exists(file)) list.Add(new PdfPainter(NativeLibrary.Load(file), "Painter " + i)); } catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException) { Log.Error("painter " + i, ex); }
            }
            return list;
        }

        /// <summary>Waits for a free painter, and takes one that has this page open already if it can: opening a heavy sheet takes longer than drawing a piece of it.</summary>
        public static T With<T>(PdfPages pages, int index, Func<PdfPainter, IntPtr, T> use)
        {
            PdfPainter p;
            lock (Free) { while (Free.Count == 0) Monitor.Wait(Free); p = Free.Find(f => f.Has(pages, index)) ?? Free[0]; Free.Remove(p); }
            try { return p.Do(() => use(p, p.Open(pages, index))); } finally { lock (Free) { Free.Add(p); Monitor.Pulse(Free); } }
        }

        bool Has(PdfPages pages, int index) { lock (_held) return _held.TryGetValue(pages, out var h) && h.Pages.Exists(x => x.Index == index); }

        IntPtr Open(PdfPages pages, int index)
        {
            ObjectDisposedException.ThrowIf(pages.Closed, pages); Held? h; lock (_held) _held.TryGetValue(pages, out h);
            if (h == null) { var doc = _open(pages.Data, (UIntPtr)(ulong)pages.Length, IntPtr.Zero); if (doc == IntPtr.Zero) throw new InvalidDataException("This PDF could not be opened."); h = new Held(doc); lock (_held) _held[pages] = h; }
            var at = h.Pages.FindIndex(x => x.Index == index); (int, IntPtr) page;
            if (at >= 0) page = h.Pages[at];
            else { var opened = _page(h.Doc, index); if (opened == IntPtr.Zero) throw new InvalidDataException("Page " + (index + 1) + " could not be read."); page = (index, opened); }
            lock (_held) { if (at >= 0) h.Pages.RemoveAt(at); else if (h.Pages.Count >= KeepOpen) { _closePage(h.Pages[0].Page); h.Pages.RemoveAt(0); } h.Pages.Add(page); }
            return page.Item2;
        }

        /// <summary>Closes a drawing in every painter. Pieces still waiting find it closed.</summary>
        public static void Let(PdfPages pages)
        {
            foreach (var p in All) p.Do(() => { Held? h; lock (p._held) p._held.Remove(pages, out h); if (h != null) { foreach (var x in h.Pages) p._closePage(x.Page); p._close(h.Doc); } return 0; });
        }

        // ---- on the painter's own thread ----

        public (Rect Box, int Rotate) Box(IntPtr page) { var turn = _turn(page) * 90; return _box(page, out var r) == 0 ? (new Rect(0, 0, 595, 842), turn) : (new Rect(new Point(r.A, r.B), new Point(r.C, r.D)), turn); }

        /// <summary>The same as PdfFile.Draw.</summary>
        public Raster Draw(IntPtr page, double scale, int x, int y, int width, int height, int turn)
        {
            var pixels = GC.AllocateUninitializedArray<byte>(checked(width * 4 * height)); var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned); var bmp = IntPtr.Zero;
            try
            {
                bmp = _bitmap(width, height, 3, pin.AddrOfPinnedObject(), width * 4); if (bmp == IntPtr.Zero) throw new OutOfMemoryException("No memory for a drawing tile."); _fill(bmp, 0, 0, width, height, 0xFFFFFFFF);
                int w = Math.Max(1, (int)Math.Round(_width(page) * scale)), h = Math.Max(1, (int)Math.Round(_height(page) * scale)); if (turn % 2 != 0) (w, h) = (h, w); _render(bmp, page, -x, -y, w, h, turn & 3, 1);
            }
            finally { if (bmp != IntPtr.Zero) _freeBitmap(bmp); pin.Free(); }
            return new Raster(width, height, pixels);
        }
    }

    /// <summary>A PDF in memory that all the painters read.</summary>
    sealed class PdfPages : IDisposable
    {
        GCHandle _pin; volatile bool _closed; public IntPtr Data { get; } public long Length { get; } public bool Closed => _closed;
        public PdfPages(byte[] bytes) { _pin = GCHandle.Alloc(bytes, GCHandleType.Pinned); Data = _pin.AddrOfPinnedObject(); Length = bytes.Length; }
        public void Dispose() { if (_closed) return; _closed = true; PdfPainter.Let(this); _pin.Free(); }
    }
}