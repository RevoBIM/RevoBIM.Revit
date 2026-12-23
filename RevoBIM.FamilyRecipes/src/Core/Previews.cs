using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RevoBIM.FamilyRecipes.Core
{
    /// <summary>PDF pages and images as frozen bitmaps, safe to make on a worker thread.</summary>
    public static class Previews
    {
        public static int PageCount(string path)
        {
            return path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? Pdf.PageCount(path) : 1;
        }

        public static BitmapSource Render(string path, int page, int pixelWidth)
        {
            // Sketches and drawings are shown from the picture saved beside them.
            if (path.EndsWith(SymbolSketch.Extension, StringComparison.OrdinalIgnoreCase) || DwgImport.Handles(path)) return LoadImage(path + ".png", pixelWidth);
            return path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? Pdf.Render(path, page, pixelWidth) : LoadImage(path, pixelWidth);
        }

        /// <summary>maxWidth 0 loads at full size. The file is not left locked.</summary>
        public static BitmapSource LoadImage(string path, int maxWidth)
        {
            var bytes = File.ReadAllBytes(path);
            int width; var angle = 0;
            using (var ms = new MemoryStream(bytes))
            {
                var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
                width = frame.PixelWidth;
                angle = Rotation(frame.Metadata as BitmapMetadata);
            }
            var img = new BitmapImage();
            using (var ms = new MemoryStream(bytes))
            {
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (maxWidth > 0 && width > maxWidth) img.DecodePixelWidth = maxWidth;
                img.StreamSource = ms;
                img.EndInit();
            }
            img.Freeze();
            if (angle == 0) return img;
            var turned = new TransformedBitmap(img, new RotateTransform(angle));
            turned.Freeze();
            return turned;
        }

        /// <summary>Phone photos carry their rotation as a tag rather than turning the pixels.</summary>
        static int Rotation(BitmapMetadata meta)
        {
            try
            {
                var v = meta == null ? null : meta.GetQuery("System.Photo.Orientation");
                switch (v == null ? 1 : Convert.ToInt32(v)) { case 3: return 180; case 6: return 90; case 8: return 270; }
            }
            catch { }
            return 0;
        }

        public static void SavePng(BitmapSource image, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(image));
            using (var fs = File.Create(path)) enc.Save(fs);
        }
    }

    /// <summary>The few PDFium calls needed to show a page. PDFium is not thread safe, so every call takes the lock.</summary>
    static partial class Pdf
    {
        const string Dll = "pdfium.dll";
        [DllImport(Dll)] static extern void FPDF_InitLibrary();
        [DllImport(Dll)] static extern IntPtr FPDF_LoadMemDocument64(IntPtr data, UIntPtr size, string password);
        [DllImport(Dll)] static extern void FPDF_CloseDocument(IntPtr doc);
        [DllImport(Dll)] static extern uint FPDF_GetLastError();
        [DllImport(Dll)] static extern int FPDF_GetPageCount(IntPtr doc);
        [DllImport(Dll)] static extern IntPtr FPDF_LoadPage(IntPtr doc, int index);
        [DllImport(Dll)] static extern void FPDF_ClosePage(IntPtr page);
        [DllImport(Dll)] static extern float FPDF_GetPageWidthF(IntPtr page);
        [DllImport(Dll)] static extern float FPDF_GetPageHeightF(IntPtr page);
        [DllImport(Dll)] static extern IntPtr FPDFBitmap_CreateEx(int w, int h, int format, IntPtr scan0, int stride);
        [DllImport(Dll)] static extern void FPDFBitmap_FillRect(IntPtr bmp, int l, int t, int w, int h, uint colour);
        [DllImport(Dll)] static extern void FPDFBitmap_Destroy(IntPtr bmp);
        [DllImport(Dll)] static extern void FPDF_RenderPageBitmap(IntPtr bmp, IntPtr page, int x, int y, int w, int h, int rotate, int flags);

        static readonly object Gate = new object();
        static bool _ready;

        static T Open<T>(string path, Func<IntPtr, T> use)
        {
            var bytes = File.ReadAllBytes(path);
            lock (Gate)
            {
                if (!_ready) { FPDF_InitLibrary(); _ready = true; }
                var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
                var doc = IntPtr.Zero;
                try
                {
                    doc = FPDF_LoadMemDocument64(pin.AddrOfPinnedObject(), (UIntPtr)(ulong)bytes.Length, null);
                    if (doc == IntPtr.Zero)
                        throw new InvalidDataException(FPDF_GetLastError() == 4 ? "This PDF needs a password." : "This PDF could not be opened.");
                    return use(doc);
                }
                finally { if (doc != IntPtr.Zero) FPDF_CloseDocument(doc); pin.Free(); }
            }
        }

        public static int PageCount(string path) { return Open(path, FPDF_GetPageCount); }

        public static BitmapSource Render(string path, int index, int pixelWidth)
        {
            return Open(path, doc =>
            {
                var page = FPDF_LoadPage(doc, index);
                if (page == IntPtr.Zero) throw new InvalidDataException("Page " + (index + 1) + " could not be read.");
                try
                {
                    double pw = FPDF_GetPageWidthF(page), ph = FPDF_GetPageHeightF(page);
                    if (pw <= 0 || ph <= 0) throw new InvalidDataException("Page " + (index + 1) + " has no size.");
                    // Cap the total so a huge drawing at high zoom cannot exhaust memory.
                    var scale = Math.Min(pixelWidth / pw, Math.Sqrt(40e6 / (pw * ph)));
                    int w = Math.Max(1, (int)Math.Round(pw * scale)), h = Math.Max(1, (int)Math.Round(ph * scale));
                    var stride = w * 4;
                    var pixels = new byte[stride * h];
                    var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                    var bmp = IntPtr.Zero;
                    try
                    {
                        bmp = FPDFBitmap_CreateEx(w, h, 3 /* BGRx */, pin.AddrOfPinnedObject(), stride);
                        FPDFBitmap_FillRect(bmp, 0, 0, w, h, 0xFFFFFFFF);
                        FPDF_RenderPageBitmap(bmp, page, 0, 0, w, h, 0, 0x01 | 0x02 /* annotations, LCD text */);
                    }
                    finally { if (bmp != IntPtr.Zero) FPDFBitmap_Destroy(bmp); pin.Free(); }
                    var result = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
                    result.Freeze();
                    return result;
                }
                finally { FPDF_ClosePage(page); }
            });
        }
    }
}
