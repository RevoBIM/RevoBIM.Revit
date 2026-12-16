using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>
    /// What Revit says about a run but not to the add-in: its journal and the importer's own log. "Importer could not finalize the import
    /// process" is all the API gives; the reason is only ever in these. No Revit API here.
    /// </summary>
    public static class I2rDebug
    {
        private static readonly Regex Telling = new Regex(@"DBG_ERROR|DBG_WARN|API_ERROR|exception|could not|TaskDialog", RegexOptions.IgnoreCase);
        // Cloud traffic and file lists, which say nothing about an import.
        private static readonly Regex Chatter = new Regex(@"https?:|ModelPath Created|SessionToken|File not found exception|version conflict", RegexOptions.IgnoreCase);
        private static readonly Regex Stamp = new Regex(@"^\s*'?\s*([A-Z] \S+ \S+;)?\s*(\[[0-9a-f]+\])?\s*(\d+:<)?\s*");

        public static long Length(string journal)
        {
            try { return new FileInfo(journal).Length; }
            catch (Exception) { return 0; }
        }

        /// <summary>The lines written since <paramref name="from"/> that tell of trouble, each once with its count, in order.</summary>
        public static List<string> Journal(string journal, long from)
        {
            var counts = new Dictionary<string, int>();
            var order = new List<string>();
            try
            {
                using (var stream = new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    if (from < stream.Length) stream.Seek(from, SeekOrigin.Begin);
                    string line;
                    int follow = 0;
                    while ((line = reader.ReadLine()) != null)
                    {
                        bool telling = Telling.IsMatch(line) && !Chatter.IsMatch(line);
                        if (line.Contains("System exception in")) follow = 3; // the step and the element it was on come next
                        else if (follow > 0)
                        {
                            follow--;
                            telling |= !Chatter.IsMatch(line);
                        }
                        if (!telling) continue;
                        string text = Stamp.Replace(line, "").Trim();
                        if (text.Length == 0) continue;
                        if (text.Length > 400) text = text.Substring(0, 400) + "...";
                        if (!counts.TryGetValue(text, out int count)) order.Add(text);
                        counts[text] = count + 1;
                    }
                }
            }
            catch (Exception error) { order.Add("the journal could not be read: " + error.Message); }
            // The end is where a failure is.
            return order.Skip(Math.Max(0, order.Count - 60)).Select(t => (counts.TryGetValue(t, out int n) && n > 1 ? n + " x  " : "") + t).ToList();
        }

        /// <summary>The importer's log.html in a folder, as text: the errors and warnings, each kind once with its count.</summary>
        public static List<string> ImporterLog(string folder, string keepAs, out string kept)
        {
            kept = "";
            var lines = new List<string>();
            try
            {
                foreach (string path in Directory.GetFiles(folder, "*.html"))
                {
                    string html;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(stream, Encoding.UTF8)) html = reader.ReadToEnd();
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(keepAs));
                        File.WriteAllText(keepAs, html, new UTF8Encoding(true));
                        kept = keepAs;
                    }
                    catch (Exception) { }
                    string text = Regex.Replace(html, @"<br\s*/?>|</(p|tr|div|li|h\d)>", "\n", RegexOptions.IgnoreCase);
                    text = WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]+>", " "));
                    lines.AddRange(text.Split('\n').Select(l => Regex.Replace(l, @"\s+", " ").Trim())
                        .Where(l => Regex.IsMatch(l, "error|warning|fail|cannot|invalid", RegexOptions.IgnoreCase))
                        .GroupBy(l => Regex.Replace(l, @"#?\d+", "#")).OrderByDescending(g => g.Count()).Take(40)
                        .Select(g => g.Count() + " x  " + (g.First().Length > 300 ? g.First().Substring(0, 300) + "..." : g.First())));
                }
            }
            catch (Exception error) { lines.Add("the importer's log could not be read: " + error.Message); }
            return lines;
        }
    }
}
