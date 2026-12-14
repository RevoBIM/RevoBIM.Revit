using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.ApplicationServices;

namespace RevoBIM.Helpers
{
    /// <summary>What the end of the journal says about the Project Browser.</summary>
    public sealed class BrowserPick
    {
        /// <summary>The last pick's paths, e.g. "&gt;&gt;Families&gt;&gt;Mechanical Equipment&gt;&gt;Fan&gt;&gt;". Can be empty.</summary>
        public List<string> Paths = new List<string>();
        /// <summary>The last pick's time as seconds of day, -1 when unknown.</summary>
        public double LastTime = -1;
        /// <summary>A click in a view or Esc came after the pick: it is no longer the selection.</summary>
        public bool Cleared;
        /// <summary>The last thing the journal records (of picks, browser focus and view clicks) happened in the Project Browser.</summary>
        public bool InBrowser;
        /// <summary>One line for a debug log.</summary>
        public string Info = "";
    }

    /// <summary>
    /// The Project Browser selection, read from Revit's recording journal. Revit's API has no call for what is picked in
    /// the Project Browser (a family node never reaches Selection.GetElementIds), and the browser is a web view that
    /// Windows UI Automation cannot see (both checked on a live Revit 2024). The browser writes every pick to the
    /// journal as a path, so the end of the journal is read. Used by Family Thumbnail and Bulk Rename.
    ///
    /// The journal lines look like
    ///   Jrn.Browser "SelChange" _ , ">>Families>>Category>>Family>>Type>>"
    /// A single click is a lone "SelChange". A shift or ctrl pick writes "SelChangeMultiple" (first item), then either
    /// one "SelChange" at once for each further item (seen on 2024), or one
    ///   Jrn.Data _ "Item Path" , ">>...>>"
    /// for every selected item, the first included (seen on 2026).
    /// A click in a view (Jrn.LButtonDown / LButtonDblClk) or Esc (ID_CANCEL_EDITOR) after the last pick means the
    /// Project Browser selection has since been replaced or cleared. Jrn.Browser "Activate" is the browser taking focus;
    /// a right click on an item that was not selected is written only after the menu is built (seen on 2026).
    /// </summary>
    public static class BrowserJournal
    {
        /// <summary>Read this much from the end, then more if no pick was found.</summary>
        private static readonly long[] TailSizes = { 1L << 20, 4L << 20, 16L << 20, 64L << 20 };

        private const double BurstGap = 0.3; // seconds between lines of one multiple pick

        private static readonly Regex JournalLine = new Regex(
            "^\\s*'[A-Z] \\d\\d-\\w{3}-\\d{4} (\\d\\d):(\\d\\d):(\\d\\d)\\.(\\d{3});"
            + "|Jrn\\.Browser\\s+\"(SelChangeMultiple|SelChange)\"\\s*_\\s*\\r?\\n\\s*,\\s*\"((?:[^\"]|\"\")*)\""
            + "|Jrn\\.Data\\s*_\\s*\\r?\\n\\s*\"Item Path\"\\s*,\\s*\"((?:[^\"]|\"\")*)\""
            + "|(Jrn\\.LButtonDown\\b|Jrn\\.LButtonDblClk\\b|ID_CANCEL_EDITOR)"
            + "|(Jrn\\.Browser\\s+\"Activate\")",
            RegexOptions.Multiline | RegexOptions.Compiled);

        private static string ReadTail(string path, long size, out bool whole)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long length = stream.Length;
                long start = Math.Max(0, length - size);
                stream.Seek(start, SeekOrigin.Begin);
                var buffer = new byte[length - start];
                int done = 0;
                while (done < buffer.Length)
                {
                    int got = stream.Read(buffer, done, buffer.Length - done);
                    if (got <= 0) break;
                    done += got;
                }
                whole = start == 0;
                return Encoding.UTF8.GetString(buffer, 0, done);
            }
        }

        /// <summary>
        /// The Project Browser's current selection as journal paths, and a one-line account of what was read (for a
        /// debug log). Never throws: no journal or no pick gives an empty list and the reason.
        /// </summary>
        public static List<string> ReadSelection(Application app, out string info)
        {
            BrowserPick pick = Read(app);
            info = pick.Info;
            return pick.Paths;
        }

        /// <summary>
        /// What the end of the journal says about the Project Browser. Never throws. maxSize caps how much of the
        /// journal is read (the right-click menu reads only the last megabyte).
        /// </summary>
        public static BrowserPick Read(Application app, long maxSize = 64L << 20)
        {
            string path;
            try
            {
                path = app.RecordingJournalFilename;
            }
            catch (Exception err)
            {
                return new BrowserPick { Info = "journal: Revit gave no journal file name (" + err.Message + ")" };
            }
            if (string.IsNullOrEmpty(path)) return new BrowserPick { Info = "journal: Revit gave no journal file name" };
            try
            {
                BrowserPick pick = new BrowserPick();
                foreach (long size in TailSizes)
                {
                    if (size > maxSize && size != TailSizes[0]) break;
                    bool whole;
                    pick = Parse(ReadTail(path, size, out whole));
                    if (pick.Paths.Count > 0 || whole) break;
                }
                if (pick.Paths.Count == 0)
                {
                    pick.Info = "journal " + path + ": no Project Browser pick found" + (pick.InBrowser ? ", browser has focus" : "");
                    return pick;
                }
                string age = "";
                double when = pick.LastTime;
                if (when >= 0)
                    age = ", last line at " + ((int)(when / 3600)).ToString("00") + ":" + ((int)(when % 3600 / 60)).ToString("00") + ":" + ((int)(when % 60)).ToString("00");
                pick.Info = "journal " + path + ": " + pick.Paths.Count + " browser pick(s)" + age
                            + (pick.Cleared ? ", cleared since (view click or Esc)" : "")
                            + (pick.InBrowser ? ", browser has focus" : "");
                return pick;
            }
            catch (Exception err)
            {
                return new BrowserPick { Info = "journal: could not be read (" + err.Message + ")" };
            }
        }

        /// <summary>The Project Browser selection the journal text ends with (can be empty), and its last line's time as seconds of day (-1 when unknown).</summary>
        public static List<string> FromJournal(string text, out double lastTime)
        {
            BrowserPick pick = Parse(text);
            lastTime = pick.LastTime;
            return pick.Paths;
        }

        /// <summary>What the journal text ends with, as far as the Project Browser goes.</summary>
        public static BrowserPick Parse(string text)
        {
            var pick = new BrowserPick();
            double now = -1;
            var current = new List<string>();
            double lastTime = -1;
            bool burst = false;
            bool afterMultiple = false;
            bool itemsStarted = false;
            foreach (Match match in JournalLine.Matches(text ?? ""))
            {
                if (match.Groups[1].Success)
                {
                    now = int.Parse(match.Groups[1].Value) * 3600 + int.Parse(match.Groups[2].Value) * 60
                          + int.Parse(match.Groups[3].Value) + int.Parse(match.Groups[4].Value) / 1000.0;
                    continue;
                }
                if (match.Groups[9].Success)
                {
                    pick.InBrowser = true;
                    continue;
                }
                if (match.Groups[8].Success)
                {
                    if (current.Count > 0) pick.Cleared = true;
                    pick.InBrowser = false;
                    afterMultiple = false;
                    continue;
                }
                if (match.Groups[7].Success)
                {
                    // The full list of a multiple pick (2026): it replaces what the SelChangeMultiple line started.
                    if (!afterMultiple) continue;
                    string item = match.Groups[7].Value.Replace("\"\"", "\"");
                    if (!itemsStarted)
                    {
                        current = new List<string>();
                        itemsStarted = true;
                    }
                    if (!current.Contains(item)) current.Add(item);
                    continue;
                }
                if (!match.Groups[6].Success) continue;
                string kind = match.Groups[5].Value;
                string path = match.Groups[6].Value.Replace("\"\"", "\"");
                bool joined = burst && lastTime >= 0 && now >= 0 && now - lastTime >= 0 && now - lastTime <= BurstGap;
                pick.Cleared = false;
                pick.InBrowser = true;
                if (kind == "SelChangeMultiple")
                {
                    current = new List<string> { path };
                    burst = true;
                    afterMultiple = true;
                    itemsStarted = false;
                }
                else if (joined && !itemsStarted)
                {
                    if (!current.Contains(path)) current.Add(path);
                }
                else
                {
                    current = new List<string> { path };
                    burst = false;
                    afterMultiple = false;
                    itemsStarted = false;
                }
                lastTime = now;
            }
            pick.Paths = current;
            pick.LastTime = lastTime;
            return pick;
        }

        /// <summary>A journal path's parts: "&gt;&gt;Families&gt;&gt;Category&gt;&gt;Family&gt;&gt;" gives Families, Category, Family.</summary>
        public static List<string> PathParts(string path)
        {
            var parts = new List<string>();
            foreach (string part in (path ?? "").Split(new[] { ">>" }, StringSplitOptions.None))
                if (part.Trim().Length > 0) parts.Add(part);
            return parts;
        }
    }
}
