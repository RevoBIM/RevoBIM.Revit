using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Tools.ProSheets;

namespace RevoBIM.Tools.IfcExport
{
    /// <summary>One 3D view to export, and where its file goes.</summary>
    public sealed class IfxItem
    {
        public long Key;
        public string Label = "";
        public long ViewId;
        public string ViewUniqueId = "";
        public string Folder = "";
        public string BaseName = "";
    }

    /// <summary>What became of one item.</summary>
    public sealed class IfxResult
    {
        public bool Ok;
        public string Path = "";
        public string Message = "";
    }

    /// <summary>
    /// A background IFC export: a folder that the Revit being worked in and the background Revit both read and write.
    /// job.txt (what to do, written once), status.txt (how it is going, rewritten by the background Revit), log.txt, the copy
    /// of the model and an out folder. Plain key=value text, so a stuck job can be read by eye.
    /// </summary>
    public sealed class IfxJob
    {
        /// <summary>Set only on the background Revit's process: the job folder it was started for.</summary>
        public const string EnvironmentName = "REVOBIM_IFC_JOB";

        public const string Version = "0.1.0";

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public string Folder = "";
        public string ModelTitle = "";
        public bool Workshared;
        /// <summary>The user worksets open in the live model: the copy opens the same ones, so the same elements are exported.</summary>
        public List<int> OpenWorksets = new List<int>();
        public Dictionary<string, string> Profile = new Dictionary<string, string>(StringComparer.Ordinal);
        public List<IfxItem> Items = new List<IfxItem>();

        public string ModelPath { get { return Path.Combine(Folder, "model.rvt"); } }
        public string JobPath { get { return Path.Combine(Folder, "job.txt"); } }
        public string StatusPath { get { return Path.Combine(Folder, "status.txt"); } }
        public string LogPath { get { return Path.Combine(Folder, "log.txt"); } }
        public string OutFolder(int index) { return Path.Combine(Folder, "out", index.ToString(Inv)); }

        /// <summary>Local, not roaming: the copies of the models live here while they are exported.</summary>
        public static string Root()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "IfcJobs");
        }

        public bool Write()
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["title"] = ModelTitle,
                ["workshared"] = Workshared ? "1" : "0",
                ["worksets"] = string.Join(",", OpenWorksets.Select(id => id.ToString(Inv))),
                ["items"] = Items.Count.ToString(Inv),
            };
            for (int index = 0; index < Items.Count; index++)
            {
                IfxItem item = Items[index];
                string at = "item." + index.ToString(Inv) + ".";
                values[at + "key"] = item.Key.ToString(Inv);
                values[at + "label"] = item.Label;
                values[at + "view_id"] = item.ViewId.ToString(Inv);
                values[at + "view_uid"] = item.ViewUniqueId;
                values[at + "folder"] = item.Folder;
                values[at + "name"] = item.BaseName;
            }
            foreach (var pair in Profile) values["profile." + pair.Key] = pair.Value ?? "";
            return PsConfig.WriteStore(JobPath, values, "RevoBIM background IFC export " + Version);
        }

        public static IfxJob Read(string folder)
        {
            var job = new IfxJob { Folder = folder };
            Dictionary<string, string> values = PsConfig.ReadStore(job.JobPath);
            if (values.Count == 0) throw new InvalidDataException("The job file could not be read: " + job.JobPath);
            job.ModelTitle = Get(values, "title");
            job.Workshared = Get(values, "workshared") == "1";
            foreach (string part in Get(values, "worksets").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                job.OpenWorksets.Add((int)Number(part));
            long count = Number(Get(values, "items"));
            for (int index = 0; index < count; index++)
            {
                string at = "item." + index.ToString(Inv) + ".";
                job.Items.Add(new IfxItem
                {
                    Key = Number(Get(values, at + "key")),
                    Label = Get(values, at + "label"),
                    ViewId = Number(Get(values, at + "view_id")),
                    ViewUniqueId = Get(values, at + "view_uid"),
                    Folder = Get(values, at + "folder"),
                    BaseName = Get(values, at + "name"),
                });
            }
            foreach (var pair in values)
            {
                if (pair.Key.StartsWith("profile.", StringComparison.Ordinal))
                    job.Profile[pair.Key.Substring("profile.".Length)] = pair.Value;
            }
            return job;
        }

        public void Log(string text)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss.fff", Inv) + "  " + text + "\n", new UTF8Encoding(false));
            }
            catch (Exception) { /* a log that cannot be written never stops an export */ }
        }

        internal static string Get(Dictionary<string, string> values, string key)
        {
            return values.TryGetValue(key, out string value) ? value ?? "" : "";
        }

        internal static long Number(string text)
        {
            return long.TryParse((text ?? "").Trim(), NumberStyles.Integer, Inv, out long value) ? value : 0;
        }
    }

    /// <summary>How the background Revit is getting on.</summary>
    public sealed class IfxStatus
    {
        public const string Starting = "starting";
        public const string Opening = "opening";
        public const string Exporting = "exporting";
        public const string Done = "done";
        public const string Failed = "failed";

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public string State = "";
        /// <summary>The item being written, from 0.</summary>
        public int Item;
        /// <summary>Revit's own status bar line, which the exporter fills with the element it is on.</summary>
        public string Detail = "";
        public string Error = "";
        public Dictionary<int, IfxResult> Results = new Dictionary<int, IfxResult>();

        /// <summary>Written beside the real file and swapped in, so the other Revit never reads half of one.</summary>
        public void Write(IfxJob job)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["state"] = State,
                ["item"] = Item.ToString(Inv),
                ["detail"] = Detail,
                ["error"] = Error,
            };
            foreach (var pair in Results)
            {
                string at = "result." + pair.Key.ToString(Inv) + ".";
                values[at + "ok"] = pair.Value.Ok ? "1" : "0";
                values[at + "path"] = pair.Value.Path;
                values[at + "message"] = pair.Value.Message;
            }
            string fresh = job.StatusPath + ".new";
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    if (!PsConfig.WriteStore(fresh, values)) return;
                    if (File.Exists(job.StatusPath)) File.Replace(fresh, job.StatusPath, null);
                    else File.Move(fresh, job.StatusPath);
                    return;
                }
                catch (Exception)
                {
                    System.Threading.Thread.Sleep(20); // the other Revit is reading it
                }
            }
        }

        /// <summary>Null when there is nothing readable yet.</summary>
        public static IfxStatus Read(IfxJob job, int items)
        {
            Dictionary<string, string> values = PsConfig.ReadStore(job.StatusPath);
            if (!values.ContainsKey("state")) return null;
            var status = new IfxStatus
            {
                State = IfxJob.Get(values, "state"),
                Item = (int)IfxJob.Number(IfxJob.Get(values, "item")),
                Detail = IfxJob.Get(values, "detail"),
                Error = IfxJob.Get(values, "error"),
            };
            for (int index = 0; index < items; index++)
            {
                string at = "result." + index.ToString(Inv) + ".";
                if (!values.ContainsKey(at + "ok")) continue;
                status.Results[index] = new IfxResult
                {
                    Ok = values[at + "ok"] == "1",
                    Path = IfxJob.Get(values, at + "path"),
                    Message = IfxJob.Get(values, at + "message"),
                };
            }
            return status;
        }

        /// <summary>
        /// How far through a status line such as "Processing element 1234 of 60000: 5678" is, 0 to 1, or -1. Read off the first
        /// two numbers, so it does not depend on Revit's language.
        /// </summary>
        public static double Fraction(string detail)
        {
            var numbers = System.Text.RegularExpressions.Regex.Matches(detail ?? "", @"\d+");
            if (numbers.Count < 2) return -1;
            double done, total;
            if (!double.TryParse(numbers[0].Value, NumberStyles.None, Inv, out done)) return -1;
            if (!double.TryParse(numbers[1].Value, NumberStyles.None, Inv, out total)) return -1;
            return total > 0 && done <= total ? done / total : -1;
        }
    }
}
