using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace RevoBIM.Tools.FamilyHarvester
{
    /// <summary>Names, paths, versions and the fingerprint. No Revit references.</summary>
    public static class PathRules
    {
        public const string FirstVersion = "1.0.0";

        private static readonly Regex BackupPattern =
            new Regex(@"\.\d{4}\.(rfa|rvt|rte|rft)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Folder and file safe form of a Revit name.</summary>
        public static string SafeName(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "_";
            char[] bad = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(text.Length);
            foreach (char c in text) sb.Append(Array.IndexOf(bad, c) >= 0 ? '_' : c);
            string s = sb.ToString().Trim().TrimEnd('.');
            return s.Length == 0 ? "_" : s;
        }

        /// <summary>
        /// One file per family, in the folders the list shows: discipline, then "System Families" for those categories, then
        /// the category. "Mechanical &amp; Plumbing\Duct Accessories\Fire Damper.rfa",
        /// "Electrical\System Families\Cable Tray Fittings\Bend.rfa". A blank discipline leaves that folder out.
        /// </summary>
        public static string RelativePathFor(string discipline, bool isSystem, string category, string familyName)
        {
            string path = string.IsNullOrWhiteSpace(discipline) ? "" : SafeName(discipline);
            if (isSystem) path = Path.Combine(path, SystemFolder);
            return Path.Combine(path, SafeName(category), SafeName(familyName) + ".rfa");
        }

        public const string SystemFolder = "System Families";

        /// <summary>
        /// The Family Catalogue's own folder at the repository root. The mirror never touches it. It holds one image per
        /// family, thumbs\&lt;family Id&gt;.png, sharper than the 128 px preview Revit stores inside the family file, the 2D
        /// image of each of its types (types\), and the library's logo when one was copied in.
        /// </summary>
        public const string CatalogueFolder = "_catalogue";
        public const int ThumbPixels = 256;

        public static string ThumbFolder() { return Path.Combine(CatalogueFolder, "thumbs"); }

        /// <summary>Relative path of a family's catalogue image; null for a record without an Id.</summary>
        public static string ThumbPathFor(string id)
        {
            return string.IsNullOrEmpty(id) ? null : Path.Combine(ThumbFolder(), SafeName(id) + ".png");
        }

        /// <summary>
        /// The 2D plan image of each type of a family: types\&lt;family Id&gt;\&lt;type&gt;.png in the catalogue's folder. The same
        /// picture is the type's Type Image inside the family file.
        /// </summary>
        public const int TypeImagePixels = 256;

        public static string TypeImageRoot() { return Path.Combine(CatalogueFolder, "types"); }

        /// <summary>Relative folder of a family's type images; null for a record without an Id.</summary>
        public static string TypeImageFolder(string id)
        {
            return string.IsNullOrEmpty(id) ? null : Path.Combine(TypeImageRoot(), SafeName(id));
        }

        /// <summary>Relative path of one type's image; null for a record without an Id.</summary>
        public static string TypeImagePathFor(string id, string typeName)
        {
            string folder = TypeImageFolder(id);
            return folder == null ? null : Path.Combine(folder, SafeName(typeName) + ".png");
        }

        /// <summary>Revit's numbered backups: Family.0001.rfa</summary>
        public static bool IsRevitBackup(string fileName) { return BackupPattern.IsMatch(fileName ?? ""); }

        /// <summary>Files the mirror never touches.</summary>
        public static bool IsReserved(string relativePath)
        {
            string name = Path.GetFileName(relativePath);
            if (name.StartsWith("~$", StringComparison.Ordinal)) return true;
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return true;
            if (relativePath.StartsWith(CatalogueFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;

            bool atRoot = relativePath.IndexOf(Path.DirectorySeparatorChar) < 0;
            return atRoot &&
                   (name.Equals(ManifestStore.FileName, StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(ManifestStore.LogFileName, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Bumps MINOR (family changed) or PATCH (forced republish). Accepts "2", "v1.3", "R1.2.4".</summary>
        public static string NextVersion(string previous, bool minor)
        {
            if (string.IsNullOrWhiteSpace(previous)) return FirstVersion;
            int[] parts = Regex.Matches(previous, @"\d+").Cast<Match>().Take(3)
                .Select(m => int.TryParse(m.Value, out int n) ? n : 0).ToArray();

            int major = parts.Length > 0 ? parts[0] : 1;
            int min = parts.Length > 1 ? parts[1] : 0;
            int patch = parts.Length > 2 ? parts[2] : 0;

            if (minor) { min++; patch = 0; }
            else patch++;

            return major + "." + min + "." + patch;
        }

        /// <summary>Order-independent SHA-256 of the given lines.</summary>
        public static string Fingerprint(IEnumerable<string> lines)
        {
            string joined = string.Join("\n", lines.OrderBy(l => l, StringComparer.Ordinal));
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(joined));
                var sb = new StringBuilder(hash.Length * 2);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }

    /// <summary>
    /// DataContractJsonSerializer is in .NET Framework 4.8 and .NET 8/10 alike with no NuGet package, so there is no clash
    /// with the Newtonsoft.Json that Revit loads.
    /// </summary>
    public static class JsonFile
    {
        public static T Read<T>(string path) where T : class
        {
            using (FileStream fs = File.OpenRead(path))
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(fs);
        }

        /// <summary>Writes to %TEMP% first and copies over, so a synced folder never sees a half-written file.</summary>
        public static void Write<T>(string path, T value)
        {
            string tmp = Path.GetTempFileName();
            try
            {
                using (FileStream fs = File.Create(tmp))
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(fs, Encoding.UTF8, false, true, "  "))
                {
                    new DataContractJsonSerializer(typeof(T)).WriteObject(writer, value);
                    writer.Flush();
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.Copy(tmp, path, true);
            }
            finally
            {
                try { File.Delete(tmp); } catch (Exception) { /* temp file */ }
            }
        }
    }

    /// <summary>File moves into the Desktop Connector folder, with retries for files it has locked mid-sync.</summary>
    public static class FileOps
    {
        public static void CopyInto(string source, string destination)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            Retry(() =>
            {
                ClearReadOnly(destination);
                File.Copy(source, destination, true);
            });
        }

        public static void Delete(string path)
        {
            Retry(() =>
            {
                if (!File.Exists(path)) return;
                ClearReadOnly(path);
                File.Delete(path);
            });
        }

        /// <summary>Deepest first; leaves the root alone.</summary>
        public static void RemoveEmptyFolders(string root)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
            foreach (string dir in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            {
                try { if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); }
                catch (Exception) { /* in use or not empty: leave it */ }
            }
        }

        public static void TryDeleteFolder(string path)
        {
            try { if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) Directory.Delete(path, true); }
            catch (Exception) { /* temp folder */ }
        }

        private static void ClearReadOnly(string path)
        {
            if (!File.Exists(path)) return;
            FileAttributes a = File.GetAttributes(path);
            if ((a & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, a & ~FileAttributes.ReadOnly);
        }

        private static void Retry(Action action, int attempts = 4)
        {
            for (int i = 1; ; i++)
            {
                try { action(); return; }
                catch (IOException) when (i < attempts) { Thread.Sleep(400 * i); }
                catch (UnauthorizedAccessException) when (i < attempts) { Thread.Sleep(400 * i); }
            }
        }
    }

    /// <summary>manifest.json and harvest_log.txt at the repository root.</summary>
    public static class ManifestStore
    {
        public const string FileName = "manifest.json";
        public const string LogFileName = "harvest_log.txt";

        public static bool Exists(string repositoryRoot)
        {
            return !string.IsNullOrWhiteSpace(repositoryRoot) && File.Exists(Path.Combine(repositoryRoot, FileName));
        }

        /// <summary>
        /// Empty manifest if none exists. Throws if one exists but cannot be read, because silently starting over would reset
        /// every version number.
        /// </summary>
        public static Manifest Load(string repositoryRoot)
        {
            if (!Exists(repositoryRoot)) return new Manifest();

            Manifest m;
            try
            {
                m = JsonFile.Read<Manifest>(Path.Combine(repositoryRoot, FileName));
            }
            catch (Exception ex)
            {
                throw new InvalidDataException(
                    FileName + " in the repository could not be read (" + ex.Message + "). Fix or remove it before harvesting.", ex);
            }

            if (m == null) m = new Manifest();
            if (m.Families == null) m.Families = new List<FamilyRecord>();
            foreach (FamilyRecord f in m.Families)
                if (f.Types == null) f.Types = new List<string>();
            return m;
        }

        public static void Save(string repositoryRoot, Manifest manifest)
        {
            JsonFile.Write(Path.Combine(repositoryRoot, FileName), manifest);
        }

        public static void AppendLog(string repositoryRoot, string line)
        {
            try { File.AppendAllText(Path.Combine(repositoryRoot, LogFileName), line + Environment.NewLine); }
            catch (Exception) { /* the log is a convenience only */ }
        }
    }
}
