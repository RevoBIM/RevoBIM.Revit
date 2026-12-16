using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.IfcConverter
{
    /// <summary>The shapes Revit has written of the models reviewed on this computer, one set for each RVT. Only copies: anything here can go.</summary>
    internal static class Scenes
    {
        private const long Room = 4L << 30;

        internal static string Folder
        {
            get
            {
                return Settings.Keep ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "RvtReviews")
                    : Path.Combine(Path.GetTempPath(), "revobim_rvt_reviews_selftest");
            }
        }

        /// <summary>Where the scene of a model is, or will be.</summary>
        internal static string For(string rvt)
        {
            using (SHA1 hash = SHA1.Create())
            {
                string key = string.Concat(hash.ComputeHash(Encoding.UTF8.GetBytes(Path.GetFullPath(rvt).ToUpperInvariant())).Take(8).Select(one => one.ToString("x2")));
                return Path.Combine(Folder, key + ".r3d");
            }
        }

        /// <summary>The scene of the model as it is now, or null. A model with the same size but another time is shown, with touched true: a sync sets the time too.</summary>
        internal static I2rScene Find(string rvt, bool parts, out bool touched)
        {
            touched = false;
            string path = For(rvt);
            I2rScene scene = I2rScene.Read(path, false);
            var file = new FileInfo(rvt);
            if (scene == null || !file.Exists || scene.Length != file.Length) return null;
            touched = scene.Modified != file.LastWriteTimeUtc.Ticks;
            return parts ? I2rScene.Read(path) : scene;
        }

        /// <summary>Those not made for a month go, and the oldest when there is too much.</summary>
        internal static void Tidy()
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                // Half written when its Revit was stopped. One being written is locked.
                foreach (string half in Directory.GetFiles(Folder, "*.r3d.new"))
                {
                    try { File.Delete(half); }
                    catch (IOException) { }
                }
                // Pictures and sheets whose scene has gone.
                foreach (string files in Directory.GetDirectories(Folder, "*.files"))
                {
                    string scene = Path.ChangeExtension(files, ".r3d");
                    if (File.Exists(scene) || File.Exists(scene + ".new")) continue;
                    try { Directory.Delete(files, true); }
                    catch (IOException) { }
                }
                long sum = 0;
                foreach (FileInfo file in new DirectoryInfo(Folder).GetFiles("*.r3d*").OrderByDescending(one => one.LastWriteTimeUtc))
                {
                    var beside = new DirectoryInfo(I2rScene.FilesOf(file.FullName));
                    sum += file.Length + (beside.Exists ? beside.GetFiles().Sum(one => one.Length) : 0);
                    if (sum <= Room && file.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-30)) continue;
                    try
                    {
                        file.Delete();
                        if (file.Extension == ".r3d") File.Delete(I2rScene.ListOf(file.FullName));
                        if (beside.Exists) beside.Delete(true);
                    }
                    catch (IOException) { }
                }
            }
            catch (Exception error) { Trace.WriteLine(error); }
        }

        /// <summary>The Revit year a model was saved in, or 0 when the file does not say. It is plain text in every RVT: "Format: 2024".</summary>
        internal static int SavedIn(string rvt)
        {
            const string mark = "F\0o\0r\0m\0a\0t\0:\0 \0";
            const int most = 1 << 22, over = 64;
            Encoding bytes = Encoding.GetEncoding(28591);
            var buffer = new byte[most + over];
            using (var stream = new FileStream(rvt, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
            {
                int kept = 0;
                for (int read = stream.Read(buffer, 0, most); read > 0; read = stream.Read(buffer, kept, most))
                {
                    string text = bytes.GetString(buffer, 0, kept + read);
                    for (int at = text.IndexOf(mark, StringComparison.Ordinal); at >= 0; at = text.IndexOf(mark, at + 1, StringComparison.Ordinal))
                        if (at + mark.Length + 8 <= text.Length && int.TryParse(text.Substring(at + mark.Length, 8).Replace("\0", ""), NumberStyles.None, CultureInfo.InvariantCulture, out int year) && year > 2000 && year < 2100) return year;
                    // The end goes before the next part, in case the mark is cut in two.
                    int all = kept + read;
                    kept = Math.Min(over, all);
                    Buffer.BlockCopy(buffer, all - kept, buffer, 0, kept);
                }
            }
            return 0;
        }

        /// <summary>The Revit to read a model with: the one it was saved in, or the next newer. An older one cannot open it.</summary>
        internal static RevitInstall Reader(List<RevitInstall> revits, int year)
        {
            return revits.Where(one => one.Problem.Length == 0 && int.Parse(one.Year, CultureInfo.InvariantCulture) >= year).OrderBy(one => one.Year).FirstOrDefault();
        }
    }
}
