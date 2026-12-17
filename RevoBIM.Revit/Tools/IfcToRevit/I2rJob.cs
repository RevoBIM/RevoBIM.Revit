using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>One IFC to convert, and the RVT it becomes. With no target, an RVT that is only to be read for the 3D review.</summary>
    public sealed class I2rItem
    {
        public string Source = "";
        public string Target = "";
        /// <summary>Where what the 3D review shows of the model goes (I2rScene), or "".</summary>
        public string Scene = "";
        /// <summary>Make PDFs of its sheets too. An add-in from before 0.141 does not know this and leaves them.</summary>
        public bool Sheets;
    }

    /// <summary>What to leave out of the model. Both only repeat what is already there.</summary>
    public sealed class I2rOptions
    {
        /// <summary>Headings of the file's tree that have no shape of their own in the IFC.</summary>
        public bool DropHeadings = true;
        /// <summary>The solids of holes, which are already cut out of the walls and floors.</summary>
        public bool DropHoles = true;
    }

    /// <summary>What became of one item.</summary>
    public sealed class I2rOutcome
    {
        public bool Ok;
        public string Message = "";
        public string Report = "";
    }

    /// <summary>
    /// A conversion job: a folder that the RevoBIM IFC Converter app (RevoBIM.IfcConverter) writes and the Revit it starts reads.
    /// job.txt is what to do, status.txt how it is going (rewritten by Revit), log.txt the running log. Plain key=value text.
    /// Compiled into both the add-in and the app, so it must never reference the Revit API.
    /// </summary>
    public sealed class I2rJob
    {
        /// <summary>Set only on the Revit the app starts: the job folder it was started for.</summary>
        public const string EnvironmentName = "REVOBIM_I2R_JOB";

        /// <summary>The first add-in version that knows what to do with a job. An older one would just open as an ordinary Revit.</summary>
        public static readonly Version FirstAddin = new Version(0, 137, 0);

        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public string Folder = "";
        /// <summary>Leave Revit's window up while it works, instead of on the taskbar.</summary>
        public bool Show;
        public I2rOptions Options = new I2rOptions();
        /// <summary>Only ever added to: an item keeps its number for as long as the job lasts.</summary>
        public List<I2rItem> Items = new List<I2rItem>();
        /// <summary>The numbers of the items to do, in order. The app may change it while Revit works, under Lock.</summary>
        public List<int> Queue = new List<int>();

        public string JobPath { get { return Path.Combine(Folder, "job.txt"); } }
        public string StatusPath { get { return Path.Combine(Folder, "status.txt"); } }
        public string LogPath { get { return Path.Combine(Folder, "log.txt"); } }

        public static string Root()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "IfcToRevitJobs");
        }

        private static string WorkRoot()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "IfcToRevit");
        }

        /// <summary>A folder for a Revit's temporary copies, not made yet. It starts with the number of the process, so that what is left can be told from what is in use.</summary>
        public static string NewWork()
        {
            return Path.Combine(WorkRoot(), Process.GetCurrentProcess().Id.ToString(Inv) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        }

        /// <summary>Deletes the copies of a Revit that has just ended. Windows can hold them for a moment longer. False when some are still there.</summary>
        public static bool ClearWork(int process)
        {
            for (int attempt = 0; ; attempt++)
            {
                string[] left = Directory.Exists(WorkRoot()) ? Directory.GetDirectories(WorkRoot(), process.ToString(Inv) + "-*") : Array.Empty<string>();
                if (left.Length == 0) return true;
                if (attempt == 20) return false;
                if (attempt > 0) Thread.Sleep(250);
                foreach (string folder in left) Drop(folder);
            }
        }

        /// <summary>Copies left by a Revit, or an app, that went down. Those with no process number are from before 0.137.1 and go after two days.</summary>
        public static void ClearLeft()
        {
            try
            {
                if (!Directory.Exists(WorkRoot())) return;
                foreach (string folder in Directory.GetDirectories(WorkRoot()))
                {
                    string[] name = Path.GetFileName(folder).Split('-');
                    if (name.Length == 2 && int.TryParse(name[0], NumberStyles.None, Inv, out int process) ? !Runs(process) : Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddDays(-2)) Drop(folder);
                }
            }
            catch (Exception) { }
        }

        private static bool Runs(int process)
        {
            try { using (Process.GetProcessById(process)) return true; }
            catch (ArgumentException) { return false; }
            catch (Exception) { return true; }
        }

        private static void Drop(string folder)
        {
            try
            {
                foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(folder, true);
            }
            catch (Exception) { }
        }

        public void Write()
        {
            Directory.CreateDirectory(Folder);
            var values = new Dictionary<string, string> { ["show"] = Show ? "1" : "0", ["headings"] = Options.DropHeadings ? "drop" : "keep", ["holes"] = Options.DropHoles ? "drop" : "keep", ["items"] = Items.Count.ToString(Inv),
                                                             ["queue"] = string.Join(",", Queue.Select(index => index.ToString(Inv))) };
            for (int index = 0; index < Items.Count; index++)
            {
                values["item." + index.ToString(Inv) + ".source"] = Items[index].Source;
                values["item." + index.ToString(Inv) + ".target"] = Items[index].Target;
                values["item." + index.ToString(Inv) + ".scene"] = Items[index].Scene;
                values["item." + index.ToString(Inv) + ".sheets"] = Items[index].Sheets ? "1" : "0";
            }
            WriteStore(JobPath, values);
        }

        public static I2rJob Read(string folder)
        {
            var job = new I2rJob { Folder = folder };
            Dictionary<string, string> values = ReadStore(job.JobPath);
            if (values == null) throw new InvalidDataException("The job file could not be read: " + job.JobPath);
            job.Show = Get(values, "show") == "1";
            job.Options.DropHeadings = Get(values, "headings") != "keep";
            job.Options.DropHoles = Get(values, "holes") != "keep";
            int count = Number(Get(values, "items"));
            for (int index = 0; index < count; index++)
            {
                job.Items.Add(new I2rItem
                {
                    Source = Get(values, "item." + index.ToString(Inv) + ".source"),
                    Target = Get(values, "item." + index.ToString(Inv) + ".target"),
                    Scene = Get(values, "item." + index.ToString(Inv) + ".scene"),
                    Sheets = Get(values, "item." + index.ToString(Inv) + ".sheets") == "1",
                });
            }
            job.Queue = Get(values, "queue").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(Number).Where(index => index < count).ToList();
            return job;
        }

        /// <summary>Held by one side at a time, while the queue is changed or the next item taken from it.</summary>
        public IDisposable Lock()
        {
            for (int attempt = 0; ; attempt++)
            {
                try { return new FileStream(Path.Combine(Folder, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException)
                {
                    if (attempt >= 250 || !Directory.Exists(Folder)) throw;
                    Thread.Sleep(20);
                }
            }
        }

        /// <summary>Revit's side: the next item in the queue as it now stands, with the status saying so. False when there is nothing left.</summary>
        public bool Next(I2rStatus status)
        {
            using (Lock())
            {
                I2rJob now = Read(Folder);
                Items = now.Items;
                Queue = now.Queue;
                int at = Queue.FindIndex(index => !status.Outcomes.ContainsKey(index));
                status.State = at < 0 ? I2rStatus.Done : I2rStatus.Converting;
                if (at >= 0)
                {
                    status.Item = Queue[at];
                    status.Stage = status.Detail = status.Phase = "";
                    status.Seen = status.Made = status.Total = 0;
                }
                status.Write(this);
                return at >= 0;
            }
        }

        public void Log(string text)
        {
            try { File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss", Inv) + "  " + text + "\r\n", new UTF8Encoding(false)); }
            catch (Exception) { /* a log that cannot be written never stops a conversion */ }
        }

        internal static string Get(Dictionary<string, string> values, string key)
        {
            return values.TryGetValue(key, out string value) ? value : "";
        }

        internal static int Number(string text)
        {
            return int.TryParse(text, NumberStyles.Integer, Inv, out int value) ? value : 0;
        }

        // Values can hold line breaks (an error message), so those and the backslash are written as \n, \r and \\.
        internal static void WriteStore(string path, Dictionary<string, string> values)
        {
            File.WriteAllLines(path, values.Select(pair => pair.Key + "=" +
                (pair.Value ?? "").Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n")), new UTF8Encoding(false));
        }

        /// <summary>Null when there is no such file, or it is being written.</summary>
        internal static Dictionary<string, string> ReadStore(string path)
        {
            try
            {
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                string[] lines;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    lines = reader.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string line in lines)
                {
                    int at = line.IndexOf('=');
                    if (at <= 0) continue;
                    var value = new StringBuilder();
                    for (int index = at + 1; index < line.Length; index++)
                    {
                        char c = line[index];
                        if (c == '\\' && index + 1 < line.Length)
                        {
                            char next = line[++index];
                            value.Append(next == 'n' ? '\n' : next == 'r' ? '\r' : next);
                        }
                        else value.Append(c);
                    }
                    values[line.Substring(0, at)] = value.ToString();
                }
                return values;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>How the Revit doing the job is getting on.</summary>
    public sealed class I2rStatus
    {
        public const string Starting = "starting";
        public const string Converting = "converting";
        /// <summary>Nothing more will be done by this Revit. Items without an outcome need another one.</summary>
        public const string Done = "done";

        // How far one file has got, in order.
        public const string Geometry = "geometry", Reading = "reading", Creating = "creating", Finishing = "finishing", Sorting = "sorting", Saving = "saving", Reviewing = "reviewing", Sheets = "sheets";

        public string State = Starting;
        public string Phase = "";
        /// <summary>Elements read and elements made so far, of Total in the file (0 when that is not known).</summary>
        public int Seen, Made, Total;
        public int Item;
        /// <summary>The stage the conversion is at.</summary>
        public string Stage = "";
        /// <summary>Revit's own status bar line, which the importer fills with what it is on.</summary>
        public string Detail = "";
        public string Error = "";
        public Dictionary<int, I2rOutcome> Outcomes = new Dictionary<int, I2rOutcome>();

        /// <summary>Written beside the real file and swapped in, so the app never reads half of one.</summary>
        public void Write(I2rJob job)
        {
            var values = new Dictionary<string, string>
            {
                ["state"] = State,
                ["item"] = Item.ToString(CultureInfo.InvariantCulture),
                ["stage"] = Stage,
                ["detail"] = Detail,
                ["error"] = Error,
                ["phase"] = Phase,
                ["read"] = Seen.ToString(CultureInfo.InvariantCulture),
                ["made"] = Made.ToString(CultureInfo.InvariantCulture),
                ["total"] = Total.ToString(CultureInfo.InvariantCulture),
            };
            foreach (var pair in Outcomes)
            {
                string at = "outcome." + pair.Key.ToString(CultureInfo.InvariantCulture) + ".";
                values[at + "ok"] = pair.Value.Ok ? "1" : "0";
                values[at + "message"] = pair.Value.Message;
                values[at + "report"] = pair.Value.Report;
            }
            string fresh = job.StatusPath + ".new";
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    I2rJob.WriteStore(fresh, values);
                    if (File.Exists(job.StatusPath)) File.Replace(fresh, job.StatusPath, null);
                    else File.Move(fresh, job.StatusPath);
                    return;
                }
                catch (Exception) { Thread.Sleep(20); } // the app is reading it
            }
        }

        /// <summary>Null when there is nothing readable yet.</summary>
        public static I2rStatus Read(I2rJob job)
        {
            Dictionary<string, string> values = I2rJob.ReadStore(job.StatusPath);
            if (values == null || !values.ContainsKey("state")) return null;
            var status = new I2rStatus
            {
                State = I2rJob.Get(values, "state"),
                Item = I2rJob.Number(I2rJob.Get(values, "item")),
                Stage = I2rJob.Get(values, "stage"),
                Detail = I2rJob.Get(values, "detail"),
                Error = I2rJob.Get(values, "error"),
                Phase = I2rJob.Get(values, "phase"),
                Seen = I2rJob.Number(I2rJob.Get(values, "read")),
                Made = I2rJob.Number(I2rJob.Get(values, "made")),
                Total = I2rJob.Number(I2rJob.Get(values, "total")),
            };
            for (int index = 0; index < job.Items.Count; index++)
            {
                string at = "outcome." + index.ToString(CultureInfo.InvariantCulture) + ".";
                if (!values.ContainsKey(at + "ok")) continue;
                status.Outcomes[index] = new I2rOutcome
                {
                    Ok = values[at + "ok"] == "1",
                    Message = I2rJob.Get(values, at + "message"),
                    Report = I2rJob.Get(values, at + "report"),
                };
            }
            return status;
        }
    }
}
