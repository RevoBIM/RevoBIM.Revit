using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using RevoBIM.Tools.IfcToRevit;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    internal enum Went { Waiting, Running, Good, Partly, Failed, Skipped, Stopped }

    /// <summary>One model of a run and what became of it.</summary>
    internal sealed class ModelRun
    {
        internal NsModel Model = new NsModel();
        internal volatile Went Went = Went.Waiting;
        internal volatile string Text = "Waiting";
        internal TimeSpan Took;
        internal int Attempts;
        internal string LogFile = "";
        internal List<KeyValuePair<string, NsOutcome>> Outcomes = new List<KeyValuePair<string, NsOutcome>>();
        internal NsOutcome Finish;
        /// <summary>The health counts of the run before, by name.</summary>
        internal Dictionary<string, double> Before = new Dictionary<string, double>();
        internal int Files { get { return Outcomes.Sum(pair => pair.Value.Files.Count); } }
    }

    /// <summary>One run of a shift, kept in a folder of its own: run.txt for the app's list, report.html to read and a log for each model.</summary>
    internal sealed class RunRecord
    {
        internal const int Most = 200;
        internal string Folder = "", ShiftId = "", ShiftName = "", Summary = "";
        internal DateTime Started, Ended;
        internal Went Went = Went.Running;
        internal List<string> Notes = new List<string>();
        internal List<ModelRun> Models = new List<ModelRun>();

        internal string Report { get { return Path.Combine(Folder, "report.html"); } }
        private string Store { get { return Path.Combine(Folder, "run.txt"); } }

        internal static RunRecord Begin(NsShift shift)
        {
            DateTime now = DateTime.Now;
            return new RunRecord { ShiftId = shift.Id, ShiftName = shift.Name, Started = now, Folder = Path.Combine(Ns.Runs, now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + shift.Id) };
        }

        /// <summary>Works out how it all went, and writes it.</summary>
        internal void End()
        {
            Ended = DateTime.Now;
            if (Went == Went.Running)
            {
                int good = Models.Count(one => one.Went == Went.Good), skipped = Models.Count(one => one.Went == Went.Skipped), files = Models.Sum(one => one.Files), bad = Models.Count - good - skipped;
                Went = Models.Any(one => one.Went == Went.Stopped) ? Went.Stopped : bad == 0 ? (good == 0 && skipped > 0 ? Went.Skipped : Went.Good) : good > 0 || Models.Any(one => one.Went == Went.Partly) ? Went.Partly : Went.Failed;
                var parts = new List<string> { good + " of " + Ns.Plural(Models.Count, "model") + " done" };
                if (skipped > 0) parts.Add(skipped + " not changed, left out");
                if (bad > 0) parts.Add(bad + " to look at");
                if (files > 0) parts.Add(Ns.Plural(files, "file") + " written");
                Summary = string.Join(", ", parts);
            }
            Save();
        }

        private void Save()
        {
            Directory.CreateDirectory(Folder);
            Ns.Save(Store, new Dictionary<string, string>
            {
                ["shift"] = ShiftId, ["name"] = ShiftName, ["summary"] = Summary, ["went"] = Went.ToString(),
                ["started"] = Started.ToString("s", CultureInfo.InvariantCulture), ["ended"] = Ended.ToString("s", CultureInfo.InvariantCulture),
            });
            File.WriteAllText(Report, Html(), new UTF8Encoding(true));
        }

        internal static List<RunRecord> All()
        {
            var found = new List<RunRecord>();
            if (!Directory.Exists(Ns.Runs)) return found;
            foreach (string folder in Directory.GetDirectories(Ns.Runs).OrderByDescending(Path.GetFileName))
            {
                Dictionary<string, string> values = I2rJob.ReadStore(Path.Combine(folder, "run.txt"));
                if (values == null || !Enum.TryParse(Ns.Text(values, "went"), out Went went)) continue;
                var run = new RunRecord { Folder = folder, ShiftId = Ns.Text(values, "shift"), ShiftName = Ns.Text(values, "name"), Summary = Ns.Text(values, "summary"), Went = went };
                DateTime.TryParse(Ns.Text(values, "started"), CultureInfo.InvariantCulture, DateTimeStyles.None, out run.Started);
                DateTime.TryParse(Ns.Text(values, "ended"), CultureInfo.InvariantCulture, DateTimeStyles.None, out run.Ended);
                found.Add(run);
            }
            return found;
        }

        internal static void ClearOld()
        {
            try { foreach (string folder in Directory.GetDirectories(Ns.Runs).OrderByDescending(Path.GetFileName).Skip(Most)) Directory.Delete(folder, true); }
            catch (Exception) { }
        }

        internal static string Word(Went went)
        {
            switch (went)
            {
                case Went.Good: return "Done";
                case Went.Partly: return "Partly done";
                case Went.Failed: return "Failed";
                case Went.Skipped: return "Skipped";
                case Went.Stopped: return "Stopped";
                case Went.Running: return "Running";
                default: return "Waiting";
            }
        }

        internal static string Spell(TimeSpan time) { return time.TotalHours >= 1 ? (int)time.TotalHours + " h " + time.Minutes + " min" : time.TotalMinutes >= 1 ? (int)time.TotalMinutes + " min" : (int)time.TotalSeconds + " s"; }

        private string Html()
        {
            string E(string text) { return WebUtility.HtmlEncode(text); }
            string Colour(Went went) { return went == Went.Good ? "good" : went == Went.Skipped ? "quiet" : went == Went.Partly ? "warn" : "bad"; }
            var page = new StringBuilder();
            page.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>" + E(ShiftName) + "</title><style>" +
                ":root{--bg:#f4f6f9;--card:#fff;--line:#d9dee6;--text:#1f2630;--muted:#5d6775;--blue:#1f6fae;--good:#2b7f43;--warn:#a85c0a;--bad:#b3332d}" +
                "@media(prefers-color-scheme:dark){:root{--bg:#2d3440;--card:#3b4453;--line:#4f596c;--text:#f2f4f7;--muted:#b2bac6;--blue:#4fa3e3;--good:#63cf82;--warn:#f0a850;--bad:#ee7a75}}" +
                "body{font:14px/1.5 'Segoe UI',sans-serif;background:var(--bg);color:var(--text);margin:0;padding:28px}main{max-width:980px;margin:auto}h1{font-size:24px;margin:0}h2{font-size:17px;margin:0 0 2px}" +
                "h3{font-size:14px;margin:14px 0 2px}.muted{color:var(--muted)}section{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:16px 20px;margin-top:16px}" +
                ".good{color:var(--good)}.warn{color:var(--warn)}.bad{color:var(--bad)}.quiet{color:var(--muted)}b.state{font-weight:600}table{border-collapse:collapse;margin-top:6px}td,th{padding:3px 22px 3px 0;text-align:left}" +
                "td.n,th.n{text-align:right;font-variant-numeric:tabular-nums}th{color:var(--muted);font-weight:400}a{color:var(--blue)}ul{margin:4px 0;padding-left:20px}details{margin-top:4px}.path{overflow-wrap:anywhere}</style></head><body><main>");
            page.Append("<h1>" + E(ShiftName) + "</h1><div class=\"muted\">RevoBIM Night Shift, " + E(Started.ToString("dddd d MMMM yyyy, HH:mm")) + " to " + E(Ended.ToString("HH:mm")) + " (" + Spell(Ended - Started) + ")</div>");
            page.Append("<p><b class=\"state " + Colour(Went) + "\">" + Word(Went) + ".</b> " + E(Summary) + "</p>");
            if (Notes.Count > 0) page.Append("<ul>" + string.Concat(Notes.Select(note => "<li>" + E(note) + "</li>")) + "</ul>");
            foreach (ModelRun one in Models)
            {
                page.Append("<section><h2>" + E(one.Model.Name) + "</h2><div class=\"muted path\">" + E(one.Model.Where) + "</div><div><b class=\"state " + Colour(one.Went) + "\">" + Word(one.Went) + "</b> in " + Spell(one.Took) +
                            (one.Attempts > 1 ? ", at the " + (one.Attempts == 2 ? "second" : one.Attempts == 3 ? "third" : one.Attempts + "th") + " attempt" : "") + (one.Text.Length > 0 ? ". " + E(one.Text) : "") + "</div>");
                foreach (var pair in one.Outcomes)
                {
                    NsOutcome outcome = pair.Value;
                    page.Append("<h3>" + E(pair.Key) + "</h3><div><b class=\"state " + (outcome.Ok ? "good\">Done" : "bad\">Not right") + ".</b> " + E(outcome.Message) + "</div>");
                    if (outcome.Notes.Count > 0) page.Append("<ul class=\"muted\">" + string.Concat(outcome.Notes.Select(note => "<li>" + E(note) + "</li>")) + "</ul>");
                    if (outcome.Facts.Count > 0)
                    {
                        page.Append("<table><tr><th></th><th class=\"n\">Now</th><th class=\"n\">Last time</th><th class=\"n\">Change</th></tr>");
                        foreach (var fact in outcome.Facts)
                        {
                            bool known = one.Before.TryGetValue(fact.Key, out double was);
                            double change = Math.Round(fact.Value - was, 1);
                            page.Append("<tr><td>" + E(fact.Key) + "</td><td class=\"n\">" + Figure(fact.Value) + "</td><td class=\"n\">" + (known ? Figure(was) : "") + "</td><td class=\"n " + (Health.Worse(fact.Key, change) ? "bad" : "muted") + "\">" + (known && change != 0 ? (change > 0 ? "+" : "") + Figure(change) : "") + "</td></tr>");
                        }
                        page.Append("</table>");
                    }
                    if (outcome.Files.Count > 0)
                    {
                        page.Append("<details" + (outcome.Files.Count <= 12 ? " open" : "") + "><summary>" + Ns.Plural(outcome.Files.Count, "file") + "</summary><ul>");
                        foreach (string file in outcome.Files) page.Append("<li class=\"path\">" + (Link(file) is string link ? "<a href=\"" + E(link) + "\">" + E(file) + "</a>" : E(file)) + "</li>");
                        page.Append("</ul></details>");
                    }
                }
                if (one.Finish != null) page.Append("<h3>Leaving the model</h3><div><b class=\"state " + (one.Finish.Ok ? "good\">Done" : "bad\">Look at this") + ".</b> " + E(one.Finish.Message) + "</div>");
                if (one.LogFile.Length > 0) page.Append("<p><a href=\"" + E(Path.GetFileName(one.LogFile)) + "\">Log</a></p>");
                page.Append("</section>");
            }
            return page.Append("</main></body></html>").ToString();
        }

        private static string Link(string file) { return Uri.TryCreate(file, UriKind.Absolute, out Uri uri) ? uri.AbsoluteUri : null; }
        private static string Figure(double value) { return value.ToString(value == Math.Floor(value) ? "N0" : "N1", CultureInfo.InvariantCulture); }
    }

    /// <summary>The health counts from night to night, in one CSV that Excel opens.</summary>
    internal static class Health
    {
        internal static string FilePath { get { return Path.Combine(Ns.Home, "model_health.csv"); } }
        // More of these is not a worse model.
        private static readonly HashSet<string> Neutral = new HashSet<string> { "Elements", "Sheets", "Views", "Revit links", "Groups" };

        internal static bool Worse(string name, double change) { return change > 0 && !Neutral.Contains(name); }

        /// <summary>The counts of the last time this model was looked at.</summary>
        internal static Dictionary<string, double> Last(NsModel model)
        {
            var found = new Dictionary<string, double>();
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadLines(FilePath).Skip(1))
                    {
                        List<string> cells = Cells(line);
                        if (cells.Count == 5 && string.Equals(cells[2], model.Key, StringComparison.OrdinalIgnoreCase) && double.TryParse(cells[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)) found[cells[3]] = value;
                    }
            }
            catch (Exception) { }
            return found;
        }

        /// <summary>Returns what went wrong, or "": it may be open in Excel.</summary>
        internal static string Add(NsModel model, DateTime at, List<KeyValuePair<string, double>> facts)
        {
            try
            {
                var lines = new StringBuilder();
                if (!File.Exists(FilePath)) lines.Append("Date,Model,Where,Count,Value\r\n");
                foreach (var fact in facts) lines.Append(string.Join(",", new[] { at.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), model.Name, model.Key, fact.Key, fact.Value.ToString("R", CultureInfo.InvariantCulture) }.Select(Cell)) + "\r\n");
                Directory.CreateDirectory(Ns.Home);
                File.AppendAllText(FilePath, lines.ToString(), new UTF8Encoding(!File.Exists(FilePath)));
                return "";
            }
            catch (Exception error) { return "The counts were not added to " + FilePath + ": " + error.Message; }
        }

        private static string Cell(string text) { return text.IndexOfAny(new[] { ',', '"' }) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text; }

        private static List<string> Cells(string line)
        {
            var cells = new List<string>();
            var cell = new StringBuilder();
            bool quoted = false;
            for (int at = 0; at < line.Length; at++)
            {
                char c = line[at];
                if (c == '"' && quoted && at + 1 < line.Length && line[at + 1] == '"') { cell.Append('"'); at++; }
                else if (c == '"') quoted = !quoted;
                else if (c == ',' && !quoted) { cells.Add(cell.ToString()); cell.Clear(); }
                else cell.Append(c);
            }
            cells.Add(cell.ToString());
            return cells;
        }
    }
}
