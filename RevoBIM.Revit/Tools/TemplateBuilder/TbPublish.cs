using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace RevoBIM.Tools.TemplateBuilder
{
    [DataContract]
    public sealed class TbMaster
    {
        [DataMember(Order = 1)] public string Name = "";
        [DataMember(Order = 2)] public int Year;
        [DataMember(Order = 3)] public string Version = "";
        [DataMember(Order = 4)] public long Size;
        [DataMember(Order = 5)] public string Sha256 = "";
    }

    /// <summary>RevoBIM-masters.json: what this tool put in the folder, and so all it may ever take out of it.</summary>
    [DataContract]
    public sealed class TbManifest
    {
        public const string FileName = "RevoBIM-masters.json";
        [DataMember(Order = 1)] public int Schema = 1;
        [DataMember(Order = 2)] public string Version = "";
        [DataMember(Order = 3)] public string Date = "";
        [DataMember(Order = 4)] public string User = "";
        [DataMember(Order = 5)] public string MainFile = "";
        [DataMember(Order = 6)] public string Settings = "";
        [DataMember(Order = 7)] public List<TbMaster> Files = new List<TbMaster>();

        /// <summary>Null when there is none. A damaged one throws: without it nothing in the folder can be told apart.</summary>
        public static TbManifest Load(string folder)
        {
            string path = Path.Combine(folder, FileName);
            if (!File.Exists(path)) return null;
            TbManifest found;
            try { found = TbJson.Read<TbManifest>(File.ReadAllText(path, Encoding.UTF8)); }
            catch (Exception error) { throw new TbStop(FileName + " in the masters folder is damaged, so what was published cannot be told from anything else: " + error.Message); }
            if (found == null || found.Files == null || found.Files.Any(f => f == null || string.IsNullOrEmpty(f.Name) || f.Name != Path.GetFileName(f.Name)))
                throw new TbStop(FileName + " in the masters folder is damaged. Move it away to start the folder again.");
            return found;
        }
    }

    /// <summary>Something the user has to decide or put right. Its message is shown as it is.</summary>
    public sealed class TbStop : Exception
    {
        public TbStop(string message) : base(message) { }
    }

    /// <summary>What the swap is to do, all of it decided beforehand.</summary>
    public sealed class TbPublishJob
    {
        public string Folder = "";
        /// <summary>The finished files, still in staging. Name, Year and Version are filled in; size and hash are worked out.</summary>
        public List<KeyValuePair<string, TbMaster>> Fresh = new List<KeyValuePair<string, TbMaster>>();
        /// <summary>Names of published files for years not built this time that stay in the folder.</summary>
        public List<string> Leave = new List<string>();
        /// <summary>Files this tool did not publish that the user ticked as replaced.</summary>
        public List<string> AlsoReplace = new List<string>();
        /// <summary>Published files edited since that the user said may go.</summary>
        public List<string> EditedOk = new List<string>();
        public int KeepPrevious = 1;
        public string User = "", MainFile = "", Settings = "", Version = "";
        public Action<string> Log = s => { };
        /// <summary>For the tests: called before each step, and may throw.</summary>
        public Action<string> Before = s => { };
    }

    /// <summary>
    /// The swap of one set of masters for the next. Nothing is removed that is not listed in the folder's own JSON or ticked by
    /// the user, and a failure at any step puts the old set back. No Revit in here.
    /// </summary>
    public static class TbPublish
    {
        private const string Temporary = ".revobim-new";

        public static string PreviousRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "TemplateBuilder", "Previous");

        public static string Hash(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

        public static bool IsInside(string path, string folder)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(folder)) return false;
            try
            {
                string whole = Path.GetFullPath(path), root = Path.GetFullPath(folder).TrimEnd('\\', '/') + "\\";
                return whole.Length > root.Length && whole.StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        /// <summary>Why this cannot be the masters folder, or "". ask is set when it can be, once the user has confirmed it.</summary>
        public static string FolderProblem(string folder, string mainFile, out string ask)
        {
            ask = "";
            if (string.IsNullOrWhiteSpace(folder)) return "Choose the masters folder";
            string whole;
            try
            {
                if (!Path.IsPathRooted(folder)) return "Give the whole path of the masters folder";
                whole = Path.GetFullPath(folder).TrimEnd('\\', '/');
                if (whole.Equals((Path.GetPathRoot(Path.GetFullPath(folder)) ?? "").TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) return "The masters folder cannot be a whole drive";
            }
            catch (Exception) { return "That is not a folder path"; }
            if (!Directory.Exists(whole)) return "The masters folder cannot be reached: " + whole;
            string probe = Path.Combine(whole, "revobim-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(probe, "");
                File.Delete(probe);
            }
            catch (Exception) { return "The masters folder cannot be written to: " + whole; }
            try
            {
                if (!string.IsNullOrEmpty(mainFile) && Path.IsPathRooted(mainFile) &&
                    whole.Equals((Path.GetDirectoryName(Path.GetFullPath(mainFile)) ?? "").TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    ask = "This is the folder the main file is in";
            }
            catch (Exception) { }
            return "";
        }

        /// <summary>Templates in the folder that this tool did not put there.</summary>
        public static List<string> Unlisted(string folder, TbManifest manifest)
        {
            if (!Directory.Exists(folder)) return new List<string>();
            var listed = new HashSet<string>(manifest == null ? new string[0] : manifest.Files.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);
            return Directory.GetFiles(folder, "*.rte").Select(Path.GetFileName).Where(n => !listed.Contains(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Published files that are not as they were published: someone has edited them.</summary>
        public static List<string> Edited(string folder, TbManifest manifest)
        {
            if (manifest == null) return new List<string>();
            return manifest.Files.Where(f => File.Exists(Path.Combine(folder, f.Name)) && !Same(Path.Combine(folder, f.Name), f)).Select(f => f.Name).ToList();
        }

        private static bool Same(string path, TbMaster file)
        {
            return new FileInfo(path).Length == file.Size && string.Equals(Hash(path), file.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The first of these files that is open somewhere, or "".</summary>
        public static string InUse(string folder, IEnumerable<string> names)
        {
            foreach (string name in names)
            {
                string path = Path.Combine(folder, name);
                if (!File.Exists(path)) continue;
                try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { } }
                catch (IOException) { return name; }
                catch (UnauthorizedAccessException) { return name; }
            }
            return "";
        }

        /// <summary>Copies, checks the copy, and only then deletes: the two folders are usually on different drives.</summary>
        private static void MoveSafely(string from, string to)
        {
            File.Copy(from, to, false);
            if (Hash(from) != Hash(to)) throw new IOException("The copy of " + Path.GetFileName(from) + " did not match");
            File.SetAttributes(from, FileAttributes.Normal);
            File.Delete(from);
        }

        public static TbManifest Run(TbPublishJob job)
        {
            string folder = Path.GetFullPath(job.Folder);
            if (job.Fresh.Count == 0) throw new TbStop("There is nothing to publish");
            TbManifest old = TbManifest.Load(folder);
            var listed = old == null ? new List<TbMaster>() : old.Files;
            var freshNames = new HashSet<string>(job.Fresh.Select(f => f.Value.Name), StringComparer.OrdinalIgnoreCase);
            if (freshNames.Count != job.Fresh.Count) throw new TbStop("Two years would have the same file name");

            List<string> edited = Edited(folder, old).Where(n => !job.EditedOk.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
            if (edited.Count > 0) throw new TbStop("Edited since it was published: " + string.Join(", ", edited) + ". Nothing has been changed");

            // A year being left keeps its file, unless the new set has a file of that name.
            List<TbMaster> stay = listed.Where(f => job.Leave.Contains(f.Name, StringComparer.OrdinalIgnoreCase) && !freshNames.Contains(f.Name) && File.Exists(Path.Combine(folder, f.Name))).ToList();
            List<string> going = listed.Select(f => f.Name).Where(n => stay.All(s => !s.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))
                .Concat(job.AlsoReplace.Where(n => n == Path.GetFileName(n))).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(n => File.Exists(Path.Combine(folder, n))).ToList();
            string clash = freshNames.FirstOrDefault(n => File.Exists(Path.Combine(folder, n)) && !going.Contains(n, StringComparer.OrdinalIgnoreCase));
            if (clash != null) throw new TbStop("There is already a " + clash + " in the folder that this tool did not publish. Tick it as replaced, or change the file name");
            string open = InUse(folder, going);
            if (open.Length > 0) throw new TbStop(open + " is open somewhere. Close it and try again. Nothing has been changed");

            string mine = Path.Combine(PreviousRoot, TbJson.Hash(folder.ToLowerInvariant()));
            string holding = Path.Combine(mine, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture));
            string manifestPath = Path.Combine(folder, TbManifest.FileName);
            var temporary = new List<string>();
            var moved = new List<string>();
            var placed = new List<string>();
            bool manifestHeld = false, manifestWritten = false;
            var next = new TbManifest
            {
                Version = job.Version, Date = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), User = job.User, MainFile = job.MainFile, Settings = job.Settings,
            };
            try
            {
                job.Before("copy");
                foreach (KeyValuePair<string, TbMaster> one in job.Fresh)
                {
                    string hash = Hash(one.Key), to = Path.Combine(folder, one.Value.Name + Temporary);
                    temporary.Add(to);
                    File.Copy(one.Key, to, true);
                    File.SetAttributes(to, FileAttributes.Normal);
                    if (Hash(to) != hash) throw new IOException("The copy of " + one.Value.Name + " in the masters folder did not match");
                    next.Files.Add(new TbMaster { Name = one.Value.Name, Year = one.Value.Year, Version = one.Value.Version, Size = new FileInfo(to).Length, Sha256 = hash });
                    job.Log("copied in " + one.Value.Name + ", " + hash);
                }
                next.Files.AddRange(stay);

                job.Before("hold");
                Directory.CreateDirectory(holding);
                if (File.Exists(manifestPath))
                {
                    File.Copy(manifestPath, Path.Combine(holding, TbManifest.FileName), true);
                    manifestHeld = true;
                }
                foreach (string name in going)
                {
                    MoveSafely(Path.Combine(folder, name), Path.Combine(holding, name));
                    moved.Add(name);
                    job.Log("held " + name);
                }

                job.Before("place");
                foreach (KeyValuePair<string, TbMaster> one in job.Fresh)
                {
                    string to = Path.Combine(folder, one.Value.Name);
                    File.Move(to + Temporary, to);
                    placed.Add(to);
                }

                job.Before("manifest");
                manifestWritten = true;
                TbJson.Save(manifestPath, next);
                job.Before("done");
            }
            catch (Exception error)
            {
                job.Log("the swap failed, putting the old set back: " + error);
                var stuck = new List<string>();
                foreach (string path in placed.Concat(temporary).Concat(new[] { manifestPath + ".new" })) Try(() => { if (File.Exists(path)) File.Delete(path); }, Path.GetFileName(path), stuck);
                foreach (string name in moved) Try(() => File.Copy(Path.Combine(holding, name), Path.Combine(folder, name), true), name, stuck);
                // A move that got as far as its copy left the original where it was, so only its spare copy is dropped with the folder.
                if (manifestHeld) Try(() => File.Copy(Path.Combine(holding, TbManifest.FileName), manifestPath, true), TbManifest.FileName, stuck);
                else if (manifestWritten) Try(() => { if (File.Exists(manifestPath)) File.Delete(manifestPath); }, TbManifest.FileName, stuck);
                if (stuck.Count > 0)
                    throw new TbStop("Publishing failed (" + error.Message + ") and these could not be put back: " + string.Join(", ", stuck) + ". The old set is safe in " + holding);
                Try(() => { if (Directory.Exists(holding)) Directory.Delete(holding, true); }, "", new List<string>());
                throw new TbStop("Publishing failed, and the old set was put back: " + error.Message);
            }
            Prune(mine, Math.Max(0, job.KeepPrevious), going.Count == 0 ? holding : "", job.Log);
            return next;
        }

        private static void Try(Action action, string name, List<string> stuck)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    action();
                    return;
                }
                catch (Exception) { System.Threading.Thread.Sleep(200); }
            }
            stuck.Add(name);
        }

        /// <summary>Only ever the folders this tool made on this PC, by the name it gives them.</summary>
        private static void Prune(string mine, int keep, string empty, Action<string> log)
        {
            try
            {
                if (empty.Length > 0 && Directory.Exists(empty)) Directory.Delete(empty, true);
                foreach (string old in Directory.GetDirectories(mine).Where(d => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(d), @"^[0-9]{8}-[0-9]{6}-[0-9]{3}$"))
                                                .OrderByDescending(d => d, StringComparer.Ordinal).Skip(keep)) Directory.Delete(old, true);
            }
            catch (Exception error) { log("an old set on this PC could not be cleared: " + error.Message); }
        }
    }
}
