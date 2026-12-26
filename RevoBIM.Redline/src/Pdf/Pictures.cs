using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Pdf;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>
    /// Revit and AutoCAD put shaded views, raster exports and logos on the sheet as pictures with the white paper in them.
    /// Those follow the colour rule like the linework. A photograph, which has no white edge, is left alone.
    /// </summary>
    sealed class Pictures(double paper)
    {
        readonly int[] _map = new int[1 << 24]; // 0 is "not worked out yet"; a result always has the top bit set

        /// <summary>Red, green, blue, 8 bits each; or null for a picture of a kind that is not read.</summary>
        public static byte[]? Read(PdfDictionary image, out int width, out int height)
        {
            width = image.Elements.GetInteger("/Width"); height = image.Elements.GetInteger("/Height"); if (width < 1 || height < 1 || image.Stream == null) return null;
            var filters = image.Elements["/Filter"].Real() is PdfArray a ? a.Elements.Select(e => e.Real()!.ToString()!).ToList() : image.Elements.ContainsKey("/Filter") ? [image.Elements.GetName("/Filter")] : [];
            if (filters.Count > 0 && filters[^1] is "/DCTDecode" or "/DCT")
            {
                var data = image.Stream.Value; if (filters.Count == 2 && filters[0] is "/FlateDecode" or "/Fl") data = Inflate(data); else if (filters.Count != 1) return null;
                var frame = new JpegBitmapDecoder(new MemoryStream(data), BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                if (frame.Format == PixelFormats.Cmyk32 || frame.PixelWidth != width || frame.PixelHeight != height) return null;
                var rgb = new byte[width * 3 * height]; new FormatConvertedBitmap(frame, PixelFormats.Rgb24, null, 0).CopyPixels(rgb, width * 3, 0); return rgb;
            }
            if (image.Elements.GetInteger("/BitsPerComponent") != 8 || image.Elements.ContainsKey("/Decode")) return null;
            Space space; byte[] raw; try { space = Space.Read(image.Elements["/ColorSpace"], null); raw = PdfItems.Bytes(image); } catch (NotConvertible) { return null; }
            var n = space.Count; if (space.Pattern || raw.Length < (long)width * height * n) return null;
            var to = new byte[width * 3 * height]; if (n == 3) { Array.Copy(raw, to, to.Length); return to; }
            if (n != 1) return null;
            var table = Enumerable.Range(0, 256).Select(v => space.To([image.Elements["/ColorSpace"].Real() is PdfArray c && c.Elements[0].Real()!.ToString() is "/Indexed" ? v : v / 255.0])).ToArray();
            for (var i = 0; i < width * height; i++) { var c = table[raw[i]]; to[i * 3] = (byte)Math.Round(c.R * 255); to[i * 3 + 1] = (byte)Math.Round(c.G * 255); to[i * 3 + 2] = (byte)Math.Round(c.B * 255); }
            return to;
        }

        /// <summary>Half of the picture's edge is white, or a quarter of the whole picture is.</summary>
        public static bool OnWhite(byte[] rgb, int width, int height)
        {
            long white = 0, all = 0; void Look(int x, int y) { var i = (y * width + x) * 3; all++; if (rgb[i] >= 250 && rgb[i + 1] >= 250 && rgb[i + 2] >= 250) white++; }
            for (var x = 0; x < width; x++) { Look(x, 0); Look(x, height - 1); } for (var y = 0; y < height; y++) { Look(0, y); Look(width - 1, y); }
            if (white * 2 >= all) return true;
            long plain = 0; for (var i = 0; i + 2 < rgb.Length; i += 3) if (rgb[i] >= 250 && rgb[i + 1] >= 250 && rgb[i + 2] >= 250) plain++;
            return plain * 4 >= (long)width * height;
        }

        public void Map(byte[] rgb)
        {
            for (var i = 0; i + 2 < rgb.Length; i += 3)
            {
                var key = rgb[i] << 16 | rgb[i + 1] << 8 | rgb[i + 2]; var to = _map[key];
                if (to == 0) { var c = ColourRule.Map(Rgb.From(rgb[i], rgb[i + 1], rgb[i + 2]), paper, ColourUse.Fill); _map[key] = to = 1 << 30 | (int)Math.Round(c.R * 255) << 16 | (int)Math.Round(c.G * 255) << 8 | (int)Math.Round(c.B * 255); }
                rgb[i] = (byte)(to >> 16); rgb[i + 1] = (byte)(to >> 8); rgb[i + 2] = (byte)to;
            }
        }

        /// <summary>An inline picture, rewritten. Only the plain kind that print drivers cut views into; anything else is refused.</summary>
        public string Inline(string raw)
        {
            var id = raw.IndexOf("ID", StringComparison.Ordinal); var head = raw[..id]; int Number(string key, int none) => Regex.Match(head, @"/" + key + @"\s*(\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : none;
            int w = Number("(?:W|Width)", 0), h = Number("(?:H|Height)", 0), bits = Number("(?:BPC|BitsPerComponent)", 8), parts = Regex.IsMatch(head, @"/(CS|ColorSpace)\s*/(RGB|DeviceRGB)\b") ? 3 : Regex.IsMatch(head, @"/(CS|ColorSpace)\s*/(G|DeviceGray)\b") ? 1 : 0;
            if (w < 1 || h < 1 || bits != 8 || parts == 0 || head.Contains("/D[") || head.Contains("/Decode ")) throw new NotConvertible("an inline picture of an unusual kind");
            var data = Encoding.Latin1.GetBytes(raw[(id + 3)..^2]); var packed = Regex.IsMatch(head, @"/(F|Filter)\s*/(Fl|FlateDecode)\b"); if (!packed && Regex.IsMatch(head, @"/(F|Filter)\s*[/\[]")) throw new NotConvertible("an inline picture of an unusual kind");
            if (packed) data = Inflate(data); var row = w * parts; if (Number("Predictor", 1) >= 10) data = Unpredict(data, row, parts, h); else if (Number("Predictor", 1) != 1) throw new NotConvertible("an inline picture of an unusual kind");
            if (data.Length < row * h) throw new NotConvertible("an inline picture that is cut short");
            var rgb = parts == 3 ? data[..(row * h)] : data.Take(row * h).SelectMany(v => new[] { v, v, v }).ToArray(); Map(rgb);
            using var to = new MemoryStream(); using (var z = new ZLibStream(to, CompressionLevel.Optimal, true)) z.Write(rgb);
            return $"BI /CS/RGB /W {w} /H {h} /BPC 8 /F/Fl ID " + Encoding.Latin1.GetString(to.ToArray()) + "\nEI";
        }

        static byte[] Inflate(byte[] data)
        {
            try { using var z = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress); using var to = new MemoryStream(); z.CopyTo(to); return to.ToArray(); }
            catch (InvalidDataException) { throw new NotConvertible("a damaged picture"); }
        }

        static byte[] Unpredict(byte[] data, int row, int step, int rows)
        {
            if (data.Length < (row + 1) * rows) throw new NotConvertible("an inline picture that is cut short");
            var to = new byte[row * rows];
            for (var y = 0; y < rows; y++) for (var x = 0; x < row; x++)
            {
                int kind = data[y * (row + 1)], v = data[y * (row + 1) + 1 + x], a = x >= step ? to[y * row + x - step] : 0, b = y > 0 ? to[(y - 1) * row + x] : 0, c = x >= step && y > 0 ? to[(y - 1) * row + x - step] : 0;
                int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                to[y * row + x] = (byte)(v + kind switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, 4 => pa <= pb && pa <= pc ? a : pb <= pc ? b : c, _ => throw new NotConvertible("a damaged picture") });
            }
            return to;
        }
    }
}
