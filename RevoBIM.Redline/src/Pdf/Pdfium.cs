using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>
    /// PDFium is not thread-safe, so one thread owns it. Everything that touches the library is posted here; nothing else may call it.
    /// </summary>
    public static class PdfWorker
    {
        static readonly BlockingCollection<Action> Queue = new();
        static readonly Thread Owner = Begin();

        static Thread Begin()
        {
            var t = new Thread(() => { Native.FPDF_InitLibrary(); foreach (var job in Queue.GetConsumingEnumerable()) job(); }) { IsBackground = true, Name = "PDFium" };
            t.Start();
            return t;
        }

        public static T Do<T>(Func<T> work)
        {
            if (Thread.CurrentThread == Owner) return work();
            var done = new System.Threading.Tasks.TaskCompletionSource<T>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            Queue.Add(() => { try { done.SetResult(work()); } catch (Exception ex) { done.SetException(ex); } });
            return done.Task.GetAwaiter().GetResult();
        }

        public static void Do(Action work) => Do(() => { work(); return 0; });
    }

    /// <summary>An open PDF. The bytes are held in memory, so the file on disk is never locked.</summary>
    public sealed class PdfFile : IDisposable
    {
        GCHandle _pin; IntPtr _doc;
        /// <summary>The pages last used stay open: opening a heavy sheet again for every tile costs more than drawing it. Only the worker touches this.</summary>
        readonly List<(int Index, IntPtr Page)> _open = []; const int KeepOpen = 6;
        public int PageCount { get; }

        public PdfFile(string path) : this(File.ReadAllBytes(path)) { }

        public PdfFile(byte[] bytes)
        {
            _pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                PageCount = PdfWorker.Do(() =>
                {
                    _doc = Native.FPDF_LoadMemDocument64(_pin.AddrOfPinnedObject(), (UIntPtr)(ulong)bytes.Length, null);
                    if (_doc == IntPtr.Zero) throw new InvalidDataException(Native.FPDF_GetLastError() == 4 ? "This PDF needs a password." : "This PDF could not be opened.");
                    return Native.FPDF_GetPageCount(_doc);
                });
            }
            catch { _pin.Free(); throw; }
        }

        internal IntPtr Handle => _doc;

        public T OnPage<T>(int index, Func<IntPtr, T> use) => PdfWorker.Do(() =>
        {
            ObjectDisposedException.ThrowIf(_doc == IntPtr.Zero, this);
            var at = _open.FindIndex(o => o.Index == index); IntPtr page;
            if (at >= 0) { page = _open[at].Page; _open.RemoveAt(at); }
            else
            {
                page = Native.FPDF_LoadPage(_doc, index); if (page == IntPtr.Zero) throw new InvalidDataException("Page " + (index + 1) + " could not be read.");
                if (_open.Count >= KeepOpen) { Native.FPDF_ClosePage(_open[0].Page); _open.RemoveAt(0); }
            }
            _open.Add((index, page)); return use(page);
        });

        /// <summary>Every page's size as seen, without opening the pages.</summary>
        public Size[] Sizes() => PdfWorker.Do(() =>
        {
            var all = new Size[PageCount];
            for (var i = 0; i < all.Length; i++) all[i] = Native.FPDF_GetPageSizeByIndexF(_doc, i, out var s) != 0 && s.Width > 0 && s.Height > 0 ? new Size(s.Width, s.Height) : new Size(595, 842);
            return all;
        });

        /// <summary>What shows of the page, in its own coordinates (Top is the lower y), and its rotation in degrees.</summary>
        internal static (Rect Box, int Rotate) Box(IntPtr page)
        {
            var turn = Native.FPDFPage_GetRotation(page) * 90; if (Native.FPDF_GetPageBoundingBox(page, out var r) == 0) return (new Rect(0, 0, 595, 842), turn);
            return (new Rect(new Point(r.A, r.B), new Point(r.C, r.D)), turn);
        }

        /// <summary>Size as it is seen, after rotation, in points.</summary>
        public Size Size(int index) => OnPage(index, p => new Size(Native.FPDF_GetPageWidthF(p), Native.FPDF_GetPageHeightF(p)));

        /// <summary>Part of the page as seen, at a scale in pixels per point. x and y are the tile's top left in pixels of the whole page.</summary>
        public Raster Render(int index, double scale, int x, int y, int width, int height, bool markups = true) => OnPage(index, page => Draw(page, scale, x, y, width, height, markups));

        public Raster RenderWhole(int index, double scale, bool markups = true) => OnPage(index, page =>
            Draw(page, scale, 0, 0, Math.Max(1, (int)Math.Round(Native.FPDF_GetPageWidthF(page) * scale)), Math.Max(1, (int)Math.Round(Native.FPDF_GetPageHeightF(page) * scale)), markups));

        internal static Raster Draw(IntPtr page, double scale, int x, int y, int width, int height, bool markups, int turn = 0)
        {
            var pixels = new byte[checked(width * 4 * height)];
            var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned); var bmp = IntPtr.Zero;
            try
            {
                bmp = Native.FPDFBitmap_CreateEx(width, height, 3, pin.AddrOfPinnedObject(), width * 4);
                if (bmp == IntPtr.Zero) throw new OutOfMemoryException("No memory for a drawing tile.");
                Native.FPDFBitmap_FillRect(bmp, 0, 0, width, height, 0xFFFFFFFF);
                int w = Math.Max(1, (int)Math.Round(Native.FPDF_GetPageWidthF(page) * scale)), h = Math.Max(1, (int)Math.Round(Native.FPDF_GetPageHeightF(page) * scale)); if (turn % 2 != 0) (w, h) = (h, w);
                Native.FPDF_RenderPageBitmap(bmp, page, -x, -y, w, h, turn & 3, markups ? 1 : 0); // no LCD text: its coloured fringes would be recoloured too
            }
            finally { if (bmp != IntPtr.Zero) Native.FPDFBitmap_Destroy(bmp); pin.Free(); }
            return new Raster(width, height, pixels);
        }

        public string Text(int index) => OnPage(index, page =>
        {
            var text = Native.FPDFText_LoadPage(page);
            if (text == IntPtr.Zero) return "";
            try
            {
                var n = Native.FPDFText_CountChars(text); if (n <= 0) return "";
                var buffer = new byte[(n + 1) * 2]; var got = Native.FPDFText_GetText(text, 0, n, buffer);
                return System.Text.Encoding.Unicode.GetString(buffer, 0, Math.Max(0, got - 1) * 2);
            }
            finally { Native.FPDFText_ClosePage(text); }
        });

        /// <summary>PDFium's numbers for the kinds of annotation on the page, in order.</summary>
        public List<int> Annotations(int index) => OnPage(index, page =>
        {
            var kinds = new List<int>();
            for (var i = 0; i < Native.FPDFPage_GetAnnotCount(page); i++)
            {
                var a = Native.FPDFPage_GetAnnot(page, i); if (a == IntPtr.Zero) { kinds.Add(0); continue; }
                kinds.Add(Native.FPDFAnnot_GetSubtype(a)); Native.FPDFPage_CloseAnnot(a);
            }
            return kinds;
        });

        public int Bookmarks() => PdfWorker.Do(() => Count(IntPtr.Zero, 0));
        int Count(IntPtr parent, int depth)
        {
            var n = 0; if (depth > 32) return 0;
            for (var b = Native.FPDFBookmark_GetFirstChild(_doc, parent); b != IntPtr.Zero && n < 100000; b = Native.FPDFBookmark_GetNextSibling(_doc, b)) n += 1 + Count(b, depth + 1);
            return n;
        }

        internal bool Signed => PdfWorker.Do(() => _doc != IntPtr.Zero && Native.FPDF_GetSignatureCount(_doc) > 0);

        internal (List<(string Name, string Value)> Facts, List<Bookmark> Bookmarks, List<string> Warnings) About() => PdfWorker.Do(() =>
        {
            ObjectDisposedException.ThrowIf(_doc == IntPtr.Zero, this); var facts = new List<(string, string)>(); var warnings = new List<string>();
            foreach (var key in new[] { "Title", "Subject", "Author", "Keywords", "Creator", "Producer" }) facts.Add((key == "Creator" ? "Made in" : key == "Producer" ? "Made by" : key, Words((b, n) => Native.FPDF_GetMetaText(_doc, key, b, n))));
            if (Native.FPDF_GetFileVersion(_doc, out var v) != 0) facts.Add(("PDF version", $"{v / 10}.{v % 10}"));
            if (Native.FPDF_GetSignatureCount(_doc) is > 0 and var signed) warnings.Add($"Signed ({signed}). Saving into this file would break the signature.");
            if (Native.FPDF_GetSecurityHandlerRevision(_doc) >= 0) warnings.Add("Protected. Its owner has limited what may be done with it.");
            if (Native.FPDF_GetFormType(_doc) is 2 or 3) warnings.Add("It holds an XFA form, which can't be shown.");
            if (Native.FPDFDoc_GetAttachmentCount(_doc) is > 0 and var files) warnings.Add($"{files} file{(files == 1 ? " is" : "s are")} attached inside it. They aren't opened.");
            if (Native.FPDFDoc_GetJavaScriptActionCount(_doc) > 0) warnings.Add("It contains scripts. They are never run.");
            var left = 20000; return (facts, Below(IntPtr.Zero, 0, ref left), warnings);
        });

        static string Words(Func<byte[]?, uint, uint> read)
        {
            var n = read(null, 0); if (n is < 4 or > 200000) return ""; var b = new byte[n]; read(b, n); return System.Text.Encoding.Unicode.GetString(b, 0, (int)n - 2).Trim('\0', ' ', '\r', '\n');
        }

        /// <summary>A damaged file can point a list back at itself, so both depth and number are limited.</summary>
        List<Bookmark> Below(IntPtr parent, int depth, ref int left)
        {
            var list = new List<Bookmark>(); if (depth > 32) return list;
            for (var b = Native.FPDFBookmark_GetFirstChild(_doc, parent); b != IntPtr.Zero && left-- > 0; b = Native.FPDFBookmark_GetNextSibling(_doc, b))
            {
                var to = Native.FPDFBookmark_GetDest(_doc, b); if (to == IntPtr.Zero && Native.FPDFBookmark_GetAction(b) is var act && act != IntPtr.Zero) to = Native.FPDFAction_GetDest(_doc, act);
                var mark = b; var page = to == IntPtr.Zero ? -1 : Native.FPDFDest_GetDestPageIndex(_doc, to); list.Add(new Bookmark(Words((x, n) => Native.FPDFBookmark_GetTitle(mark, x, n)), page < PageCount ? page : -1, Below(b, depth + 1, ref left)));
            }
            return list;
        }

        public void Dispose()
        {
            if (_doc == IntPtr.Zero) return;
            // Cleared on the worker, so a tile already waiting in the queue finds it gone rather than using a closed file.
            PdfWorker.Do(() => { foreach (var o in _open) Native.FPDF_ClosePage(o.Page); _open.Clear(); Native.FPDF_CloseDocument(_doc); _doc = IntPtr.Zero; });
            _pin.Free();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FsMatrix
    {
        public float A, B, C, D, E, F;
        public readonly Matrix ToMatrix() => new(A, B, C, D, E, F);
    }

    [StructLayout(LayoutKind.Sequential)] struct FsSize { public float Width, Height; }
    [StructLayout(LayoutKind.Sequential)] struct FsRect { public float A, B, C, D; }

    static class Native
    {
        const string Dll = "pdfium.dll";
        [DllImport(Dll)] public static extern void FPDF_InitLibrary();
        [DllImport(Dll)] public static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, UIntPtr size, string? password);
        [DllImport(Dll)] public static extern void FPDF_CloseDocument(IntPtr doc);
        [DllImport(Dll)] public static extern uint FPDF_GetLastError();
        [DllImport(Dll)] public static extern int FPDF_GetPageCount(IntPtr doc);
        [DllImport(Dll)] public static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
        [DllImport(Dll)] public static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Dll)] public static extern float FPDF_GetPageWidthF(IntPtr page);
        [DllImport(Dll)] public static extern float FPDF_GetPageHeightF(IntPtr page);
        [DllImport(Dll)] public static extern IntPtr FPDFBitmap_CreateEx(int w, int h, int format, IntPtr scan0, int stride);
        [DllImport(Dll)] public static extern void FPDFBitmap_FillRect(IntPtr bmp, int l, int t, int w, int h, uint colour);
        [DllImport(Dll)] public static extern void FPDFBitmap_Destroy(IntPtr bmp);
        [DllImport(Dll)] public static extern void FPDF_RenderPageBitmap(IntPtr bmp, IntPtr page, int x, int y, int w, int h, int rotate, int flags);
        [DllImport(Dll)] public static extern int FPDF_GetPageSizeByIndexF(IntPtr doc, int index, out FsSize size);
        [DllImport(Dll)] public static extern int FPDF_GetPageBoundingBox(IntPtr page, out FsRect rect);
        [DllImport(Dll)] public static extern uint FPDF_GetMetaText(IntPtr doc, [MarshalAs(UnmanagedType.LPStr)] string tag, byte[]? buffer, uint length);
        [DllImport(Dll)] public static extern int FPDF_GetFileVersion(IntPtr doc, out int version);
        [DllImport(Dll)] public static extern int FPDF_GetSignatureCount(IntPtr doc);
        [DllImport(Dll)] public static extern int FPDF_GetSecurityHandlerRevision(IntPtr doc);
        [DllImport(Dll)] public static extern int FPDF_GetFormType(IntPtr doc);
        [DllImport(Dll)] public static extern int FPDFDoc_GetAttachmentCount(IntPtr doc);
        [DllImport(Dll)] public static extern int FPDFDoc_GetJavaScriptActionCount(IntPtr doc);
        [DllImport(Dll)] public static extern uint FPDFBookmark_GetTitle(IntPtr bookmark, byte[]? buffer, uint length);
        [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetDest(IntPtr doc, IntPtr bookmark);
        [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetAction(IntPtr bookmark);
        [DllImport(Dll)] public static extern IntPtr FPDFAction_GetDest(IntPtr doc, IntPtr action);
        [DllImport(Dll)] public static extern int FPDFDest_GetDestPageIndex(IntPtr doc, IntPtr dest);
        [DllImport(Dll)] public static extern int FPDFPage_GetRotation(IntPtr page);
        [DllImport(Dll)] public static extern IntPtr FPDFText_FindStart(IntPtr text, byte[] words, uint flags, int start);
        [DllImport(Dll)] public static extern int FPDFText_FindNext(IntPtr find);
        [DllImport(Dll)] public static extern int FPDFText_GetSchResultIndex(IntPtr find);
        [DllImport(Dll)] public static extern int FPDFText_GetSchCount(IntPtr find);
        [DllImport(Dll)] public static extern void FPDFText_FindClose(IntPtr find);
        [DllImport(Dll)] public static extern int FPDFText_CountRects(IntPtr text, int start, int count);
        [DllImport(Dll)] public static extern int FPDFText_GetRect(IntPtr text, int index, out double left, out double top, out double right, out double bottom);
        [DllImport(Dll)] public static extern IntPtr FPDFText_LoadPage(IntPtr page);
        [DllImport(Dll)] public static extern void FPDFText_ClosePage(IntPtr text);
        [DllImport(Dll)] public static extern int FPDFText_CountChars(IntPtr text);
        [DllImport(Dll)] public static extern int FPDFText_GetText(IntPtr text, int start, int count, byte[] buffer);
        [DllImport(Dll)] public static extern uint FPDFText_GetUnicode(IntPtr text, int index);
        [DllImport(Dll)] public static extern IntPtr FPDFText_GetTextObject(IntPtr text, int index);
        [DllImport(Dll)] public static extern int FPDFText_GetMatrix(IntPtr text, int index, out FsMatrix m);
        [DllImport(Dll)] public static extern int FPDFText_GetCharOrigin(IntPtr text, int index, out double x, out double y);
        [DllImport(Dll)] public static extern int FPDFTextObj_GetFontSize(IntPtr obj, out float size);
        [DllImport(Dll)] public static extern IntPtr FPDFTextObj_GetFont(IntPtr obj);
        [DllImport(Dll)] public static extern int FPDFTextObj_GetTextRenderMode(IntPtr obj);
        [DllImport(Dll)] public static extern IntPtr FPDFFont_GetGlyphPath(IntPtr font, uint glyph, float size);
        [DllImport(Dll)] public static extern int FPDFGlyphPath_CountGlyphSegments(IntPtr path);
        [DllImport(Dll)] public static extern IntPtr FPDFGlyphPath_GetGlyphPathSegment(IntPtr path, int index);
        [DllImport(Dll)] public static extern int FPDFPage_GetAnnotCount(IntPtr page);
        [DllImport(Dll)] public static extern IntPtr FPDFPage_GetAnnot(IntPtr page, int index);
        [DllImport(Dll)] public static extern void FPDFPage_CloseAnnot(IntPtr annot);
        [DllImport(Dll)] public static extern int FPDFAnnot_GetSubtype(IntPtr annot);
        [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetFirstChild(IntPtr doc, IntPtr parent);
        [DllImport(Dll)] public static extern IntPtr FPDFBookmark_GetNextSibling(IntPtr doc, IntPtr bookmark);
        [DllImport(Dll)] public static extern int FPDFPage_CountObjects(IntPtr page);
        [DllImport(Dll)] public static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
        [DllImport(Dll)] public static extern int FPDFFormObj_CountObjects(IntPtr form);
        [DllImport(Dll)] public static extern IntPtr FPDFFormObj_GetObject(IntPtr form, uint index);
        [DllImport(Dll)] public static extern int FPDFPageObj_GetType(IntPtr obj);
        [DllImport(Dll)] public static extern int FPDFPageObj_GetMatrix(IntPtr obj, out FsMatrix m);
        [DllImport(Dll)] public static extern int FPDFPageObj_GetBounds(IntPtr obj, out float l, out float b, out float r, out float t);
        [DllImport(Dll)] public static extern int FPDFPageObj_GetFillColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
        [DllImport(Dll)] public static extern int FPDFPageObj_GetStrokeColor(IntPtr obj, out uint r, out uint g, out uint b, out uint a);
        [DllImport(Dll)] public static extern int FPDFPageObj_GetStrokeWidth(IntPtr obj, out float width);
        [DllImport(Dll)] public static extern int FPDFPageObj_GetLineCap(IntPtr obj);
        [DllImport(Dll)] public static extern int FPDFPageObj_GetLineJoin(IntPtr obj);
        [DllImport(Dll)] public static extern int FPDFPageObj_GetDashCount(IntPtr obj);
        [DllImport(Dll)] public static extern int FPDFPageObj_GetDashArray(IntPtr obj, float[] dashes, UIntPtr count);
        [DllImport(Dll)] public static extern IntPtr FPDFPageObj_GetClipPath(IntPtr obj);
        [DllImport(Dll)] public static extern int FPDFClipPath_CountPaths(IntPtr clip);
        [DllImport(Dll)] public static extern int FPDFClipPath_CountPathSegments(IntPtr clip, int path);
        [DllImport(Dll)] public static extern IntPtr FPDFClipPath_GetPathSegment(IntPtr clip, int path, int index);
        [DllImport(Dll)] public static extern int FPDF_PageToDevice(IntPtr page, int x, int y, int w, int h, int rotate, double px, double py, out int dx, out int dy);
        [DllImport(Dll)] public static extern int FPDFPath_CountSegments(IntPtr path);
        [DllImport(Dll)] public static extern IntPtr FPDFPath_GetPathSegment(IntPtr path, int index);
        [DllImport(Dll)] public static extern int FPDFPath_GetDrawMode(IntPtr path, out int fill, out int stroke);
        [DllImport(Dll)] public static extern int FPDFPathSegment_GetPoint(IntPtr seg, out float x, out float y);
        [DllImport(Dll)] public static extern int FPDFPathSegment_GetType(IntPtr seg);
        [DllImport(Dll)] public static extern int FPDFPathSegment_GetClose(IntPtr seg);
    }
}
