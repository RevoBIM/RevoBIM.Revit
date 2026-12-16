using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Microsoft.Web.WebView2.Core;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.IfcToRevit;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace RevoBIM.RevitViewer
{
    /// <summary>
    /// Pictures of the sheets for the page (Viewer\sheets.js), drawn from Revit's PDFs by the PDF reader that is part of Windows. The page asks for
    /// https://sheet.example/{scene}/{pdf}: ?small=1 for the list, ?wide= for the whole sheet, and x, y, w, h (in dots of the sheet, 96 to the inch)
    /// with wide and high for a part of it, as sharp as the screen can have it.
    /// </summary>
    internal sealed class SheetPictures
    {
        internal const string Site = "https://sheet.example/";
        private const int Small = 460, Open = 4;
        private static readonly Regex Known = new Regex(@"^/([0-9a-f]{16})/(sheet\d+\.pdf)$");

        private readonly Dictionary<string, Task<PdfDocument>> open = new Dictionary<string, Task<PdfDocument>>();
        private readonly List<string> order = new List<string>();
        // A sheet can hold a lot: those of the list wait for what is being looked at.
        private readonly SemaphoreSlim looked = new SemaphoreSlim(2), listed = new SemaphoreSlim(2);
        private int last;
        /// <summary>How many dots Windows makes of each one asked for: it goes by the screen's scaling. Found with the first sheet.</summary>
        private double scaling;

        internal static string Address(string scene) { return Site + Path.GetFileNameWithoutExtension(scene) + "/"; }

        internal void Attach(CoreWebView2 core)
        {
            core.AddWebResourceRequestedFilter(Site + "*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += async (s, e) =>
            {
                using (e.GetDeferral())
                {
                    const string headers = "Access-Control-Allow-Origin: *\r\nAccess-Control-Expose-Headers: x-size\r\nCache-Control: no-store\r\n";
                    try
                    {
                        Picture got = await Get(new Uri(e.Request.Uri));
                        e.Response = got == null ? core.Environment.CreateWebResourceResponse(null, 204, "Superseded", headers)
                            : core.Environment.CreateWebResourceResponse(new MemoryStream(got.Bytes), 200, "OK", headers + "Content-Type: " + got.Kind + "\r\nx-size: " + got.Size);
                    }
                    catch (Exception error)
                    {
                        try { e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(error.Message)), 500, "Failed", headers + "Content-Type: text/plain; charset=utf-8"); }
                        catch (Exception) { /* the window has closed */ }
                    }
                }
            };
        }

        internal sealed class Picture { internal byte[] Bytes; internal string Kind = "image/png", Size = "1 1"; }

        /// <summary>Null when something newer has been asked for since.</summary>
        internal async Task<Picture> Get(Uri address)
        {
            Match match = Known.Match(address.AbsolutePath);
            if (!match.Success) throw new FileNotFoundException("There is no such sheet.");
            string path = Path.Combine(Scenes.Folder, match.Groups[1].Value + ".files", match.Groups[2].Value);
            NameValueCollection asked = HttpUtility.ParseQueryString(address.Query);
            double Number(string name) { return double.TryParse(asked[name], NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && !double.IsNaN(value) && !double.IsInfinity(value) ? value : 0; }
            if (asked["small"] != null) return await Listed(path);
            int turn = (int)Number("turn");
            if (turn > 0) last = turn;
            await looked.WaitAsync();
            try
            {
                if (turn > 0 && turn != last) return null;
                return await Draw(path, Number("wide"), Number("high"), Number("w") > 0 ? new Rect(Math.Max(0, Number("x")), Math.Max(0, Number("y")), Number("w"), Number("h")) : (Rect?)null);
            }
            finally { looked.Release(); }
        }

        /// <summary>Kept beside the PDF, so a list seen before is there at once.</summary>
        private async Task<Picture> Listed(string path)
        {
            string kept = Path.ChangeExtension(path, ".png");
            await listed.WaitAsync();
            try
            {
                if (File.Exists(kept)) return await Task.Run(() => new Picture { Bytes = File.ReadAllBytes(kept) });
                Picture made = await Draw(path, Small, 0, null);
                try { await Task.Run(() => File.WriteAllBytes(kept, made.Bytes)); }
                catch (IOException) { /* drawn again next time */ }
                catch (UnauthorizedAccessException) { }
                return made;
            }
            finally { listed.Release(); }
        }

        private async Task<Picture> Draw(string path, double wide, double high, Rect? part)
        {
            PdfDocument document = await Document(path);
            using (PdfPage page = document.GetPage(0))
            using (var stream = new InMemoryRandomAccessStream())
            {
                Size size = page.Size;
                if (scaling == 0)
                {
                    using (var trial = new InMemoryRandomAccessStream())
                    {
                        await page.RenderToStreamAsync(trial, new PdfPageRenderOptions { DestinationWidth = 400, DestinationHeight = 40, SourceRect = new Rect(0, 0, 20, 2) });
                        BitmapDecoder made = await BitmapDecoder.CreateAsync(trial);
                        scaling = Math.Max(0.25, made.PixelWidth / 400.0);
                    }
                }
                double most = 8192 / scaling;
                wide /= scaling;
                high /= scaling;
                var how = new PdfPageRenderOptions { BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255) };
                if (part is Rect wanted)
                {
                    how.SourceRect = wanted;
                    how.DestinationWidth = (uint)Math.Max(1, Math.Round(Math.Min(most, wide)));
                    how.DestinationHeight = (uint)Math.Max(1, Math.Round(Math.Min(most, high)));
                }
                // The longer side: a tall sheet is no bigger a picture than a wide one.
                else if (size.Width >= size.Height) how.DestinationWidth = (uint)Math.Max(1, Math.Round(Math.Min(most, wide)));
                else how.DestinationHeight = (uint)Math.Max(1, Math.Round(Math.Min(most, wide)));
                await page.RenderToStreamAsync(stream, how);
                using (Stream from = stream.AsStreamForRead())
                using (var bytes = new MemoryStream())
                {
                    from.Position = 0;
                    await from.CopyToAsync(bytes);
                    return new Picture { Bytes = bytes.ToArray(), Size = size.Width.ToString("R", CultureInfo.InvariantCulture) + " " + size.Height.ToString("R", CultureInfo.InvariantCulture) };
                }
            }
        }

        /// <summary>The last few stay open. Read into memory, so the file can be replaced when the model is read again.</summary>
        private Task<PdfDocument> Document(string path)
        {
            lock (open)
            {
                string key = path + File.GetLastWriteTimeUtc(path).Ticks;
                order.Remove(key);
                order.Add(key);
                if (open.TryGetValue(key, out Task<PdfDocument> found) && !found.IsFaulted) return found;
                while (order.Count > Open) { open.Remove(order[0]); order.RemoveAt(0); }
                return open[key] = Task.Run(async () =>
                {
                    if (!File.Exists(path)) throw new FileNotFoundException("Its PDF is not there any more. Read the model again.");
                    var stream = new InMemoryRandomAccessStream();
                    using (Stream to = stream.AsStreamForWrite())
                    using (FileStream from = File.OpenRead(path))
                    {
                        await from.CopyToAsync(to);
                        await to.FlushAsync();
                        stream.Seek(0);
                        return await PdfDocument.LoadFromStreamAsync(stream);
                    }
                });
            }
        }
    }
}
