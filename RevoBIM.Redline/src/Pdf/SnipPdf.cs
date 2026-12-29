using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>A picture as a one-page PDF, at the size it had on screen and with every pixel kept, so that all the markup tools and saving work on it.</summary>
    static class SnipPdf
    {
        const string Mark = "/RevoBIMSnip"; const long Most = 120_000_000;

        /// <summary>Makes the PDF in the snips folder and gives its path. A picture that is in that folder is a new snip: the PDF takes its place.</summary>
        public static string From(string picture)
        {
            var bytes = Make(File.ReadAllBytes(picture)); Directory.CreateDirectory(Snips.Folder); var name = Path.GetFileNameWithoutExtension(picture); var to = Path.Combine(Snips.Folder, name + ".pdf"); for (var i = 2; File.Exists(to); i++) to = Path.Combine(Snips.Folder, $"{name} ({i}).pdf");
            File.WriteAllBytes(to, bytes); if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(picture)), Path.GetFullPath(Snips.Folder), StringComparison.OrdinalIgnoreCase)) File.Delete(picture); return to;
        }

        public static byte[] Make(byte[] picture)
        {
            BitmapFrame f; try { f = BitmapDecoder.Create(new MemoryStream(picture), BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0]; }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException or IOException) { throw new InvalidDataException("This picture is damaged, or is of a kind Windows can't read.", ex); }
            int w = f.PixelWidth, h = f.PixelHeight; if ((long)w * h > Most) throw new InvalidDataException($"This picture is too big: {w} x {h}."); var dpi = Math.Round(f.DpiX is >= 50 and <= 1200 ? f.DpiX : 96, 1); // a PNG keeps dots to the metre, which comes back as 95.99
            var all = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0); var rgb = new byte[w * h * 3]; var row = new byte[w * 4];
            for (int y = 0, n = 0; y < h; y++) { all.CopyPixels(new Int32Rect(0, y, w, 1), row, w * 4, 0); for (var i = 0; i < row.Length; i += 4) { var a = row[i + 3]; for (var c = 2; c >= 0; c--) rgb[n++] = (byte)((row[i + c] * a + 255 * (255 - a) + 127) / 255); } } // clear parts go white, as paper

            double wide = Math.Round(w * 72 / dpi, 2), tall = Math.Round(h * 72 / dpi, 2); using var doc = new PdfDocument(); doc.Info.Title = "Snip"; var page = doc.AddPage(); var image = PdfItems.NewStream(doc, rgb);
            image.Elements.SetName("/Type", "/XObject"); image.Elements.SetName("/Subtype", "/Image"); image.Elements.SetInteger("/Width", w); image.Elements.SetInteger("/Height", h); image.Elements.SetName("/ColorSpace", "/DeviceRGB"); image.Elements.SetInteger("/BitsPerComponent", 8);
            var draw = PdfItems.NewStream(doc, System.Text.Encoding.ASCII.GetBytes($"q {PdfItems.N(wide)} 0 0 {PdfItems.N(tall)} 0 0 cm /Im0 Do Q")); page.Elements["/Contents"] = draw.Reference!;
            var list = new PdfDictionary(doc); list.Elements["/Im0"] = image.Reference!; var use = new PdfDictionary(doc); use.Elements["/XObject"] = list; page.Elements["/Resources"] = use; page.Elements[Mark] = List(doc, 0, 0, wide, tall, dpi);
            Box(doc, page, new Rect(0, 0, wide, tall)); using var to = new MemoryStream(); doc.Save(to, false); return to.ToArray();
        }

        static PdfArray List(PdfDocument doc, params double[] v) { var a = new PdfArray(doc); foreach (var n in v) a.Elements.Add(new PdfReal(n)); return a; }
        static void Box(PdfDocument doc, PdfPage page, Rect r) { page.Elements.Remove("/CropBox"); page.Elements["/MediaBox"] = List(doc, r.Left, r.Top, r.Right, r.Bottom); }

        /// <summary>The picture and its pixels for each point, or null when the file isn't one of these.</summary>
        public static (Rect Picture, double Dots)? Read(byte[] bytes)
        {
            if (bytes.AsSpan().IndexOf("/RevoBIMSnip"u8) < 0) return null;
            try
            {
                using var doc = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Modify); if (doc.PageCount != 1 || doc.Pages[0].Elements[Mark].Real() is not PdfArray) return null; var n = PdfItems.Numbers(doc.Pages[0].Elements[Mark]);
                return n.Length == 5 && n.All(double.IsFinite) && n[2] > 0 && n[3] > 0 && n[4] is >= 50 and <= 1200 ? (new Rect(n[0], n[1], n[2], n[3]), n[4] / 72) : null;
            }
            catch (Exception ex) { Log.Error("snip", ex); return null; } // still a PDF like any other
        }

        public static byte[] Resize(byte[] bytes, Rect space)
        {
            using var doc = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Modify); Box(doc, doc.Pages[0], space); using var to = new MemoryStream(); doc.Save(to, false); return to.ToArray();
        }
    }
}
