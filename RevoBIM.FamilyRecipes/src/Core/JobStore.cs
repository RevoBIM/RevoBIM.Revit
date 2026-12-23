using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace RevoBIM.FamilyRecipes.Core
{
    public enum Slot { Basis, Symbols }

    /// <summary>
    /// One folder per family: family.json, basis\, symbols\, recipe.json, recipe.claude.json.
    /// The folder is the truth, so a crash or restart loses nothing.
    /// </summary>
    public sealed class JobStore
    {
        public string Root { get; private set; }
        public const string RequestExtension = ".familyrequest";
        const long MaxFile = 100L * 1024 * 1024, MaxPackage = 500L * 1024 * 1024;
        const int MaxFiles = 200;

        /// <summary>Formats Claude can read as they are. The rest are converted to PNG when attached.</summary>
        static readonly string[] Native = { ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".dwg", ".dxf" };
        static readonly string[] Converted = { ".bmp", ".tif", ".tiff" };
        public static string DialogFilter
        {
            get { return "PDFs, images and drawings|" + string.Join(";", Native.Concat(Converted).Select(e => "*" + e)); }
        }
        public static bool Supported(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return Native.Contains(ext) || Converted.Contains(ext);
        }

        public JobStore() : this(Path.Combine(AppInfo.Home, "RevitFamilyRecipes", "Jobs")) { }
        public JobStore(string root) { Root = root; Directory.CreateDirectory(root); }

        public string Folder(FamilyJob job) { return Path.Combine(Root, job.Id); }
        public string SlotFolder(FamilyJob job, Slot slot) { return Path.Combine(Folder(job), slot == Slot.Basis ? "basis" : "symbols"); }
        public string PathOf(FamilyJob job, Slot slot, Attachment a) { return Path.Combine(SlotFolder(job, slot), a.File); }
        public string RecipePath(FamilyJob job) { return Path.Combine(Folder(job), "recipe.json"); }
        public static List<Attachment> ListOf(FamilyJob job, Slot slot) { return slot == Slot.Basis ? job.Basis : job.Symbols; }

        public List<FamilyJob> Load()
        {
            var jobs = new List<FamilyJob>();
            foreach (var dir in Directory.GetDirectories(Root))
            {
                var file = Path.Combine(dir, "family.json");
                if (!File.Exists(file))
                {
                    // An Add that was never finished. Leave anything from the last day alone.
                    if (Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddDays(-1)) TryDelete(dir);
                    continue;
                }
                try
                {
                    var job = Json.Read<FamilyJob>(File.ReadAllText(file));
                    job.Id = Path.GetFileName(dir);
                    if (job.Status == JobStatus.Reading) { job.Status = JobStatus.Ready; job.Message = "The last read was interrupted."; }
                    job.Basis.RemoveAll(a => !File.Exists(PathOf(job, Slot.Basis, a)));
                    job.Symbols.RemoveAll(a => !File.Exists(PathOf(job, Slot.Symbols, a)));
                    jobs.Add(job);
                }
                catch (Exception ex) { Log.Error("reading " + file, ex); }
            }
            return jobs.OrderBy(j => j.Order).ThenBy(j => j.Created).ToList();
        }

        public void Save(FamilyJob job)
        {
            job.Modified = DateTime.UtcNow;
            Directory.CreateDirectory(Folder(job));
            WriteSafely(Path.Combine(Folder(job), "family.json"), Json.Write(job));
        }

        public static void WriteSafely(string path, string text)
        {
            var temp = path + ".tmp";
            File.WriteAllText(temp, text);
            File.Move(temp, path, true);
        }

        public void Delete(FamilyJob job) { TryDelete(Folder(job)); }

        static void TryDelete(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (Exception ex) { Log.Error("deleting " + dir, ex); }
        }

        /// <summary>Copies a file into the job. The original is never moved or changed.</summary>
        public Attachment Attach(FamilyJob job, Slot slot, string source)
        {
            if (!Supported(source)) throw new InvalidOperationException(Path.GetFileName(source) + " is not a PDF, an image or a DWG.");
            if (new FileInfo(source).Length > MaxFile) throw new InvalidOperationException(Path.GetFileName(source) + " is over 100 MB.");
            var ext = Path.GetExtension(source).ToLowerInvariant();
            var convert = Converted.Contains(ext);
            var target = FreePath(SlotFolder(job, slot), Path.GetFileNameWithoutExtension(source), convert ? ".png" : ext);
            if (convert) Previews.SavePng(Previews.LoadImage(source, 0), target);
            else File.Copy(source, target);
            File.SetAttributes(target, FileAttributes.Normal);
            if (DwgImport.Handles(target)) try { DrawingPicture(target); } catch { File.Delete(target); throw; }
            var a = new Attachment { File = Path.GetFileName(target), Original = Path.GetFileName(source) };
            ListOf(job, slot).Add(a);
            return a;
        }

        public Attachment AttachImage(FamilyJob job, Slot slot, System.Windows.Media.Imaging.BitmapSource image)
        {
            var target = FreePath(SlotFolder(job, slot), "Snip", ".png");
            Previews.SavePng(image, target);
            var a = new Attachment { File = Path.GetFileName(target), Original = Path.GetFileName(target) };
            ListOf(job, slot).Add(a);
            return a;
        }

        /// <summary>The picture shown in the tool and given to Claude, which cannot open a DWG itself.</summary>
        static void DrawingPicture(string path)
        {
            var s = new SymbolSketch { Items = DwgImport.Read(path) };
            SketchImport.GiveTypes(s.Items, s);
            Previews.SavePng(SketchDraw.Picture(s, 1800), path + ".png");
        }

        /// <summary>
        /// Saves a sketch into the Symbols column. An edited sketch goes to a new file, so Cancel on the
        /// Add family page still has the old one; Tidy clears it once the family is saved.
        /// </summary>
        public Attachment SaveSketch(FamilyJob job, SymbolSketch sketch, Attachment old)
        {
            var target = FreePath(SlotFolder(job, Slot.Symbols), sketch.Name, SymbolSketch.Extension);
            SketchDraw.Save(sketch, target);
            var a = new Attachment { File = Path.GetFileName(target), Original = (string.IsNullOrWhiteSpace(sketch.Name) ? "Symbol" : sketch.Name.Trim()) + " (sketch)" };
            var at = old == null ? -1 : job.Symbols.IndexOf(old);
            if (at >= 0) job.Symbols[at] = a; else job.Symbols.Add(a);
            return a;
        }

        /// <summary>Sketches and drawings have a picture beside them that travels with them.</summary>
        static bool HasPicture(string file) { return file.EndsWith(SymbolSketch.Extension, StringComparison.OrdinalIgnoreCase) || DwgImport.Handles(file); }

        static string FreePath(string dir, string stem, string ext)
        {
            Directory.CreateDirectory(dir);
            stem = CleanName(stem);
            var path = Path.Combine(dir, stem + ext);
            for (var i = 2; File.Exists(path); i++) path = Path.Combine(dir, stem + " (" + i + ")" + ext);
            return path;
        }

        public static string CleanName(string name)
        {
            var bad = Path.GetInvalidFileNameChars().Concat("\"`<>|:*?/\\").ToArray();
            var clean = new string((name ?? "").Select(c => bad.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim(' ', '.');
            if (clean.Length > 80) clean = clean.Substring(0, 80).Trim();
            return clean.Length == 0 ? "File" : clean;
        }

        /// <summary>Deletes files in the job's folders that the job no longer lists.</summary>
        public void Tidy(FamilyJob job)
        {
            foreach (var slot in new[] { Slot.Basis, Slot.Symbols })
            {
                var dir = SlotFolder(job, slot);
                if (!Directory.Exists(dir)) continue;
                var keep = new HashSet<string>(ListOf(job, slot).SelectMany(a => HasPicture(a.File) ? new[] { a.File, a.File + ".png" } : new[] { a.File }), StringComparer.OrdinalIgnoreCase);
                foreach (var f in Directory.GetFiles(dir))
                    if (!keep.Contains(Path.GetFileName(f)))
                        try { File.Delete(f); } catch (Exception ex) { Log.Error("tidying " + f, ex); }
            }
        }

        public FamilyJob Duplicate(FamilyJob job)
        {
            var copy = job.Copy();
            copy.Id = Guid.NewGuid().ToString("N");
            copy.Status = JobStatus.Ready; copy.Message = ""; copy.CostUsd = null; copy.Created = DateTime.UtcNow;
            foreach (var slot in new[] { Slot.Basis, Slot.Symbols })
            {
                Directory.CreateDirectory(SlotFolder(copy, slot));
                foreach (var a in ListOf(job, slot))
                {
                    File.Copy(PathOf(job, slot, a), PathOf(copy, slot, a));
                    if (HasPicture(a.File)) File.Copy(PathOf(job, slot, a) + ".png", PathOf(copy, slot, a) + ".png");
                }
            }
            Save(copy);
            return copy;
        }

        // ---- request packages: a zip holding request.json, basis\ and symbols\ ----

        public void Export(FamilyJob job, string path)
        {
            var clean = job.Copy();
            clean.Status = JobStatus.Ready; clean.Message = ""; clean.CostUsd = null; clean.Order = 0;
            var temp = path + ".tmp";
            File.Delete(temp);
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(zip.CreateEntry("request.json").Open())) w.Write(Json.Write(clean));
                foreach (var slot in new[] { Slot.Basis, Slot.Symbols })
                    foreach (var a in ListOf(job, slot))
                        zip.CreateEntryFromFile(PathOf(job, slot, a), (slot == Slot.Basis ? "basis/" : "symbols/") + a.File);
            }
            File.Move(temp, path, true);
        }

        /// <summary>
        /// Reads a request sent by someone else. Only the files request.json lists are taken, each by its
        /// bare name and only if it is a PDF or image, so a package can never write outside the job folder.
        /// </summary>
        public FamilyJob Import(string path)
        {
            FamilyJob job;
            using (var zip = ZipFile.OpenRead(path))
            {
                var entry = zip.GetEntry("request.json");
                if (entry == null || entry.Length > 5000000) throw new InvalidDataException("This is not a family request file.");
                using (var r = new StreamReader(entry.Open())) job = Json.Read<FamilyJob>(r.ReadToEnd());
                if (job == null || job.Schema != 1) throw new InvalidDataException("This request was made by a newer version of the tool.");
                job.Id = Guid.NewGuid().ToString("N");
                job.Status = JobStatus.Ready; job.Message = ""; job.CostUsd = null;
                job.Name = job.Name ?? ""; job.Description = job.Description ?? ""; job.SymbolNotes = job.SymbolNotes ?? ""; job.RequestedBy = job.RequestedBy ?? ""; job.RequestEmail = job.RequestEmail ?? ""; job.WebLink = Rules.IsWebLink(job.WebLink) ? job.WebLink.Trim() : "";
                job.Basis = job.Basis ?? new List<Attachment>(); job.Symbols = job.Symbols ?? new List<Attachment>();
                // Take the category from our own list, not the file.
                var known = Disciplines.Find(job.Discipline);
                if (known == null || !known.Categories.Any(c => c.Key == job.Category && c.Value == job.BuiltInCategory))
                { job.Discipline = ""; job.Category = ""; job.BuiltInCategory = ""; }
                try
                {
                    long total = 0; var count = 0;
                    foreach (var slot in new[] { Slot.Basis, Slot.Symbols })
                    {
                        var kept = new List<Attachment>();
                        foreach (var a in ListOf(job, slot))
                        {
                            var name = a == null ? null : a.File;
                            if (string.IsNullOrEmpty(name) || CleanName(Path.GetFileNameWithoutExtension(name)) + Path.GetExtension(name) != name || !(Native.Contains(Path.GetExtension(name).ToLowerInvariant()) || (slot == Slot.Symbols && Path.GetExtension(name).ToLowerInvariant() == SymbolSketch.Extension)))
                                throw new InvalidDataException("The request lists a file that is not allowed: " + name);
                            var file = zip.GetEntry((slot == Slot.Basis ? "basis/" : "symbols/") + name);
                            if (file == null) throw new InvalidDataException("The request is missing " + name + ".");
                            if (++count > MaxFiles) throw new InvalidDataException("The request holds too many files.");
                            Directory.CreateDirectory(SlotFolder(job, slot));
                            total += CopyLimited(file, PathOf(job, slot, a), Math.Min(MaxFile, MaxPackage - total));
                            // Pictures are made again here rather than trusted, which also proves the file can be read.
                            if (DwgImport.Handles(name)) DrawingPicture(PathOf(job, slot, a));
                            else if (HasPicture(name)) SketchDraw.Save(SymbolSketch.Load(PathOf(job, slot, a)), PathOf(job, slot, a));
                            kept.Add(a);
                        }
                        if (slot == Slot.Basis) job.Basis = kept; else job.Symbols = kept;
                    }
                    Save(job);
                }
                catch { Delete(job); throw; }
            }
            return job;
        }

        /// <summary>
        /// Imports a request into a throwaway folder and opens every file in it, so what goes in the email is known
        /// to arrive whole. Throws with the reason when it would not.
        /// </summary>
        public static void CheckPackage(string path)
        {
            var temp = new JobStore(Path.Combine(Path.GetTempPath(), "RfrCheck_" + Guid.NewGuid().ToString("N")));
            try
            {
                var job = temp.Import(path);
                var wrong = Rules.RequestProblem(job); if (wrong != null) throw new InvalidDataException(wrong);
                foreach (var slot in new[] { Slot.Basis, Slot.Symbols })
                    foreach (var a in ListOf(job, slot))
                        try { Previews.Render(temp.PathOf(job, slot, a), 0, 100); }
                        catch (Exception ex) { throw new InvalidDataException((a.Original ?? a.File) + " could not be opened, so it would be no use to the person building the family. Attach another copy.\n\n" + ex.Message, ex); }
            }
            finally { TryDelete(temp.Root); }
        }

        static long CopyLimited(ZipArchiveEntry entry, string target, long limit)
        {
            long total = 0; var buffer = new byte[81920]; int n;
            using (var from = entry.Open())
            using (var to = new FileStream(target, FileMode.CreateNew))
                while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += n;
                    if (total > limit) throw new InvalidDataException("The request is too large.");
                    to.Write(buffer, 0, n);
                }
            return total;
        }
    }

    public static class Rules
    {
        /// <summary>Characters Revit refuses in a family name, plus those Windows refuses in a file name.</summary>
        const string BadNameChars = "\\/:{}[]|;<>?`~*\"";

        /// <summary>Null when the family can be added, otherwise what is missing.</summary>
        public static string Problem(FamilyJob job, IEnumerable<FamilyJob> others)
        {
            var name = (job.Name ?? "").Trim();
            if (name.Length == 0) return "Give the family a name.";
            var bad = name.Where(c => BadNameChars.IndexOf(c) >= 0 || char.IsControl(c)).Distinct().ToArray();
            if (bad.Length > 0) return "Revit does not allow " + string.Join(" ", bad) + " in a family name.";
            if (others.Any(o => o.Id != job.Id && string.Equals(o.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
                return "Another family in the list is already called " + name + ".";
            if (string.IsNullOrEmpty(job.BuiltInCategory)) return "Choose a category.";
            if (job.Basis.Count == 0 && job.Symbols.Count == 0 && string.IsNullOrWhiteSpace(job.Description))
                return "Attach a PDF or image, or describe the family.";
            return null;
        }

        /// <summary>
        /// Everything a request still needs, in the order of the form. Empty when it can go. A request must be
        /// complete, because there is nobody to ask when it is built.
        /// </summary>
        public static List<string> RequestMissing(FamilyJob job)
        {
            var need = new List<string>();
            if (string.IsNullOrWhiteSpace(job.RequestedBy)) need.Add("your name");
            if (!IsEmail(job.RequestEmail)) need.Add("your email address");
            if (!string.IsNullOrWhiteSpace(job.WebLink) && !IsWebLink(job.WebLink)) need.Add("a web page that starts with https:// (or leave it empty)");
            var name = (job.Name ?? "").Trim();
            var bad = name.Where(c => BadNameChars.IndexOf(c) >= 0 || char.IsControl(c)).Distinct().ToArray();
            if (name.Length == 0) need.Add("a family name"); else if (bad.Length > 0) need.Add("a family name without " + string.Join(" ", bad));
            if (string.IsNullOrWhiteSpace(job.Description)) need.Add("a description");
            if (string.IsNullOrEmpty(job.BuiltInCategory)) need.Add("a category");
            if (job.Basis.Count == 0) need.Add("a datasheet or photo under Family Basis" + (IsWebLink(job.WebLink) ? " (save the web page as a PDF)" : ""));
            if (job.Symbols.Count == 0 && string.IsNullOrWhiteSpace(job.SymbolNotes)) need.Add("a symbol or a symbol description (say so if none is needed)");
            return need;
        }

        /// <summary>Null when the request can go, otherwise everything it still needs.</summary>
        public static string RequestProblem(FamilyJob job) { var need = RequestMissing(job); return need.Count == 0 ? null : "Still needed: " + string.Join(", ", need) + "."; }

        static bool IsEmail(string text)
        {
            var at = (text ?? "").Trim(); var sign = at.IndexOf('@');
            return sign > 0 && sign == at.LastIndexOf('@') && at.IndexOf('.', sign) > sign + 1 && !at.Any(char.IsWhiteSpace) && !at.EndsWith(".");
        }

        public static bool IsWebLink(string text)
        {
            Uri u; return Uri.TryCreate((text ?? "").Trim(), UriKind.Absolute, out u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && u.Host.Contains(".");
        }
    }
}
