using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>Markups in a PDF. Redline's own carry what is needed to edit them again; if another program has changed one since, it is left as that program drew it.</summary>
    static class PdfMarks
    {
        const string Ours = "/RevoBIMMark", Seal = "/RevoBIMSeal";
        static PdfDocument Open(byte[] bytes) => PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Modify);
        static byte[] Bytes(PdfDocument doc) { using var to = new MemoryStream(); doc.Save(to, false); return to.ToArray(); }

        /// <summary>What another program changes when it edits a markup. Rounded, since numbers may be written out differently.</summary>
        static string Now(PdfDictionary d)
        {
            string List(string key) { try { return string.Join(",", PdfItems.Numbers(d.Elements[key]).Select(n => Math.Round(n, 1).ToString("0.0", CultureInfo.InvariantCulture))); } catch (NotConvertible) { return "?"; } }
            return string.Join("|", List("/Rect"), d.Elements.ContainsKey("/C") ? List("/C") : "", d.Elements.GetString("/M"), d.Elements.GetString("/Contents").Length);
        }

        public static void Sign(PdfDictionary d, Markup m) { d.Elements.SetString(Ours, MarkJson.Write(m)); d.Elements.SetString(Seal, Now(d)); }

        static Markup? Read(PdfDictionary d, int page) => d.Elements.ContainsKey(Ours) && d.Elements.GetString(Seal) == Now(d) && MarkJson.Read(d.Elements.GetString(Ours)) is { } m ? m with { Page = page } : null;

        /// <summary>The markups, and the file without Redline's own (null when it has none).</summary>
        public static (MarksRead Found, byte[]? Without) Read(byte[] bytes)
        {
            using var doc = Open(bytes); var ours = new List<Markup>(); var others = new List<OtherMark>(); var ids = new HashSet<string>(); var answers = new List<(PdfDictionary To, Reply Reply, string State, OtherMark Alone)>(); var mine = new Dictionary<PdfDictionary, string>(ReferenceEqualityComparer.Instance); var theirs = new Dictionary<PdfDictionary, int>(ReferenceEqualityComparer.Instance);
            for (var i = 0; i < doc.PageCount; i++)
            {
                if (doc.Pages[i].Elements["/Annots"].Real() is not PdfArray list) continue;
                for (var n = 0; n < list.Elements.Count; n++)
                {
                    if (list.Elements[n].Real() is not PdfDictionary d) continue;
                    if (Read(d, i) is { } m) { if (!ids.Add(m.Id)) m = m with { Id = Guid.NewGuid().ToString() }; ours.Add(m); mine[d] = m.Id; list.Elements.RemoveAt(n--); continue; }
                    var kind = d.Elements.GetName("/Subtype").TrimStart('/'); if (kind is "" or "Link" or "Widget" or "Popup") continue; // links and form fields
                    var said = Said(d); var when = Comments.Date(d.Elements.GetString("/M")) ?? Comments.Date(d.Elements.GetString("/CreationDate"));
                    double[] r; try { r = PdfItems.Numbers(d.Elements["/Rect"]).ToArray(); } catch (NotConvertible) { r = []; } if (r.Length != 4 || r.Any(v => !double.IsFinite(v))) r = [0, 0, 0, 0];
                    var one = new OtherMark(i, n, kind, d.Elements.GetString("/T"), said, new Rect(new Point(r[0], r[1]), new Point(r[2], r[3])), when, "", []);
                    if (Root(d) is { } root) answers.Add((root, new Reply(one.Author, said, when), d.Elements.GetString("/State"), one)); else { theirs[d] = others.Count; others.Add(one); }
                }
            }
            var replies = new Dictionary<string, List<Reply>>();
            foreach (var (to, reply, state, alone) in answers.OrderBy(a => a.Reply.When ?? DateTime.MinValue))
            {
                // A status is written as a reply. The last one given is the one that counts.
                if (theirs.TryGetValue(to, out var at)) { if (state != "") others[at] = others[at] with { Status = state is "None" or "Unmarked" ? "" : state }; else others[at].Replies.Add(reply); }
                else if (mine.TryGetValue(to, out var id)) { if (!replies.TryGetValue(id, out var had)) replies[id] = had = []; had.Add(state == "" ? reply : reply with { Words = state }); }
                else others.Add(alone); // what it answered has been deleted; the words are still in the file
            }
            return (new MarksRead(ours, others, replies), ours.Count > 0 ? Bytes(doc) : null);
        }

        /// <summary>What a reply is about in the end, through any replies between. Null for a markup of its own.</summary>
        static PdfDictionary? Root(PdfDictionary d)
        {
            if (d.Elements.GetName("/RT") == "/Group") return null; PdfDictionary? root = null; for (var i = 0; i < 50 && d.Elements["/IRT"].Real() is PdfDictionary to; i++) root = d = to; return root;
        }

        /// <summary>Some programs only write the formatted words.</summary>
        static string Said(PdfDictionary d)
        {
            var s = d.Elements.GetString("/Contents"); if (s.Trim() != "" || d.Elements["/RC"].Real() is not PdfString rich) return s.Replace("\r\n", "\n").Replace('\r', '\n');
            return System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(rich.Value, "</p>|<br ?/?>", "\n"), "<[^>]*>", "")).Trim();
        }

        /// <summary>A copy without some of the other programs' markups, or the replies to them.</summary>
        public static byte[] Hide(byte[] plain, IReadOnlyCollection<(int Page, int Index)> which)
        {
            using var doc = Open(plain);
            foreach (var page in which.GroupBy(w => w.Page))
            {
                if (page.Key >= doc.PageCount || doc.Pages[page.Key].Elements["/Annots"].Real() is not PdfArray list) continue; var all = list.Elements.Select(e => e.Real() as PdfDictionary).ToList(); var gone = page.Where(w => w.Index < all.Count && all[w.Index] != null).Select(w => all[w.Index]!).ToHashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
                for (var i = all.Count - 1; i >= 0; i--) if (all[i] is { } d && (gone.Contains(d) || Root(d) is { } r && gone.Contains(r))) list.Elements.RemoveAt(i);
            }
            return Bytes(doc);
        }

        public static byte[] With(byte[] without, IReadOnlyList<Markup> marks)
        {
            using var doc = Open(without); var made = new Dictionary<string, PdfDictionary>();
            foreach (var m in marks) { if (m.Page >= doc.PageCount) throw new InvalidDataException("A markup is on a page this drawing hasn't got."); made[m.Id] = new AnnotationWriter(doc, doc.Pages[m.Page], m.Author).Write(m); }
            // Replies other people made to one of ours still point at the old copy of it.
            for (var i = 0; i < doc.PageCount; i++) if (doc.Pages[i].Elements["/Annots"].Real() is PdfArray list) foreach (var item in list.Elements) if (item.Real() is PdfDictionary d && d.Elements["/IRT"].Real() is PdfDictionary old && old.Elements.ContainsKey(Ours) && made.TryGetValue(old.Elements.GetString("/NM"), out var now)) d.Elements["/IRT"] = now.Reference!;
            return Bytes(doc);
        }

        /// <summary>Opens what was made and compares it with the drawing as it was. Anything wrong stops the save.</summary>
        public static void Check(byte[] before, byte[] made, IReadOnlyList<Markup> marks)
        {
            static void Wrong(string what) => throw new InvalidDataException("The new file did not pass its checks (" + what + "), so nothing was saved. The drawing is as it was.");
            using var a = new PdfFile(before); using var b = new PdfFile(made); if (a.PageCount != b.PageCount) Wrong("the number of pages"); var marked = marks.GroupBy(m => m.Page).ToDictionary(g => g.Key, g => g.Count());
            for (var i = 0; i < a.PageCount; i++)
            {
                var s = a.Size(i); if (s != b.Size(i)) Wrong("the size of page " + (i + 1));
                if (b.Annotations(i).Count != a.Annotations(i).Count + marked.GetValueOrDefault(i)) Wrong("the markups on page " + (i + 1)); if (a.Text(i) != b.Text(i)) Wrong("the text on page " + (i + 1));
                if (!marked.ContainsKey(i) && i >= 20) continue; var scale = 900 / Math.Max(s.Width, s.Height); if (!a.RenderWhole(i, scale, false).Pixels.AsSpan().SequenceEqual(b.RenderWhole(i, scale, false).Pixels)) Wrong("the look of page " + (i + 1));
            }
            if (Read(made).Found.Ours.Count != marks.Count) Wrong("reading the markups back");
        }

        /// <summary>Puts bytes at a path. What was there is copied to the backups first, and is only replaced by a whole file.</summary>
        public static void Put(string path, byte[] bytes)
        {
            var part = path + ".redline-part";
            if (File.Exists(path))
            {
                var folder = Path.Combine(AppInfo.Home, "Redline", "Backups"); Directory.CreateDirectory(folder); var name = Path.GetFileNameWithoutExtension(path); if (name.Length > 80) name = name.Substring(0, 80);
                File.Copy(path, Path.Combine(folder, $"{name} {DateTime.Now:yyyy-MM-dd HHmmss-fff}.pdf"));
            }
            try
            {
                File.WriteAllBytes(part, bytes); if (!File.ReadAllBytes(part).AsSpan().SequenceEqual(bytes)) throw new IOException("The new file could not be read back.");
                if (File.Exists(path)) File.Replace(part, path, null); else File.Move(part, path);
            }
            finally { if (File.Exists(part)) File.Delete(part); }
        }
    }
}
