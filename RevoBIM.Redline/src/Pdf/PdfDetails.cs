using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>What PDFium has no call for: layers, fonts that are missing, and kinds of content that aren't shown. Works on a copy in memory.</summary>
    static class PdfDetails
    {
        static PdfDocument Open(byte[] bytes) => PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Modify);
        static PdfDictionary? Dict(PdfDictionary? from, string key) => from?.Elements[key].Real() as PdfDictionary;
        static List<PdfItem> List(PdfDictionary? from, string key) => (from?.Elements[key].Real() as PdfArray)?.Elements.ToList() ?? [];
        static bool Has(PdfDictionary? from, string key, PdfDictionary group) => List(from, key).Any(i => ReferenceEquals(i.Real(), group));

        /// <summary>The same steps as PDFium, so the ticks match what is drawn: the layer's own view state, then the lists, then the automatic states.</summary>
        static bool Shown(PdfDictionary group, PdfDictionary? config)
        {
            static string State(PdfDictionary g) => Dict(Dict(g, "/Usage"), "/View")?.Elements.GetName("/ViewState") ?? "";
            if (State(group) is { Length: > 0 } own) return own != "/OFF";
            var on = config?.Elements.GetName("/BaseState") != "/OFF"; if (Has(config, "/ON", group)) on = true; if (Has(config, "/OFF", group)) on = false; return on;
        }

        static readonly Lazy<HashSet<string>> Installed = new(() => System.Windows.Media.Fonts.SystemFontFamilies.SelectMany(f => f.FamilyNames.Values.Append(f.Source)).Select(n => n.Replace(" ", "")).ToHashSet(StringComparer.OrdinalIgnoreCase));

        /// <summary>"ABCDEF+Arial-BoldMT" is Arial. PDFium uses the fonts Windows has, so those look right even when the file leaves them out.</summary>
        static bool Known(string font)
        {
            var n = font.Replace(" ", ""); if (n.Length > 7 && n[6] == '+') n = n[7..]; n = n.Split('-', ',')[0]; foreach (var end in new[] { "PSMT", "MT", "PS" }) if (n.EndsWith(end)) { n = n[..^end.Length]; break; }
            return Installed.Value.Contains(n);
        }

        /// <summary>An object and the dictionaries written straight inside it. References are left: each is an object of its own.</summary>
        static IEnumerable<PdfDictionary> Inside(PdfItem? item, int depth)
        {
            if (depth > 12) yield break; if (item is PdfDictionary d) yield return d;
            foreach (var child in item is PdfDictionary e ? e.Elements.Values : item is PdfArray a ? a.Elements : Enumerable.Empty<PdfItem?>()) if (child is PdfDictionary or PdfArray) foreach (var x in Inside(child, depth + 1)) yield return x;
        }

        public static void Read(byte[] bytes, List<Layer> layers, List<string> warnings)
        {
            using var doc = Open(bytes); var layered = Dict(doc.Internals.Catalog, "/OCProperties"); var config = Dict(layered, "/D"); var n = 0;
            foreach (var item in List(layered, "/OCGs")) { if (item.Real() is PdfDictionary g) layers.Add(new Layer(n, g.Elements.GetString("/Name") is { Length: > 0 } name ? name : "Layer " + (n + 1), Shown(g, config), Has(config, "/Locked", g))); n++; }

            var fonts = new SortedSet<string>(); var odd = new SortedDictionary<string, int>();
            foreach (var d in doc.Internals.GetAllObjects().SelectMany(o => Inside(o, 0)))
            {
                var kind = d.Elements.GetName("/Subtype");
                if (d.Elements.GetName("/Type") == "/Font" && kind is not ("/Type0" or "/Type3") && Dict(d, "/FontDescriptor") is var f && (f == null || !new[] { "/FontFile", "/FontFile2", "/FontFile3" }.Any(f.Elements.ContainsKey)))
                    fonts.Add(d.Elements.GetName("/BaseFont").TrimStart('/').Replace("#20", " "));
                if (kind is "/3D" or "/RichMedia" or "/Movie" or "/Sound" or "/Screen") { odd.TryGetValue(kind, out var had); odd[kind] = had + 1; }
            }
            fonts.RemoveWhere(Known); if (fonts.Count > 0) warnings.Add($"{(fonts.Count == 1 ? "1 font isn't" : fonts.Count + " fonts aren't")} in the file or on this PC, so the text may look slightly different: {string.Join(", ", fonts.Take(8))}{(fonts.Count > 8 ? "..." : "")}");
            foreach (var o in odd) warnings.Add($"{o.Value} item{(o.Value == 1 ? "" : "s")} of the kind {o.Key.TrimStart('/')} can't be shown or played.");
            var pages = doc.Pages.Cast<PdfPage>().ToList(); var unit = pages.FindIndex(p => p.Elements.ContainsKey("/UserUnit") && p.Elements.GetReal("/UserUnit") is not (0 or 1));
            if (unit >= 0) warnings.Add($"Page {unit + 1} is measured in larger units than normal (UserUnit {pages[unit].Elements.GetReal("/UserUnit"):0.##}). Its size here, and its size when printed, will be too small.");
        }

        /// <summary>A copy that draws only these layers. Automatic states are taken out, or they would win over the choice.</summary>
        public static byte[] With(byte[] bytes, IReadOnlyCollection<int> shown)
        {
            using var doc = Open(bytes); var layered = Dict(doc.Internals.Catalog, "/OCProperties") ?? throw new InvalidDataException("This drawing has no layers."); var config = Dict(layered, "/D"); if (config == null) layered.Elements["/D"] = config = new PdfDictionary(doc);
            var off = new PdfArray(doc); var n = 0;
            foreach (var item in List(layered, "/OCGs")) { if (item.Real() is PdfDictionary g) { g.Elements.Remove("/Usage"); if (!shown.Contains(n)) off.Elements.Add(item); } n++; }
            config.Elements.SetName("/BaseState", "/ON"); config.Elements["/ON"] = new PdfArray(doc); config.Elements["/OFF"] = off; config.Elements.Remove("/AS");
            using var to = new MemoryStream(); doc.Save(to, false); return to.ToArray();
        }
    }
}
