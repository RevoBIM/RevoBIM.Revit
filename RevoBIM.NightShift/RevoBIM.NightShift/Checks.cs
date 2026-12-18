using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.IfcToRevit;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    internal static partial class Program
    {
        // What the add-in's worker does, as far as the app can see. The model's name says what is to happen to it.
        private static int FakeRevit()
        {
            string folder = Environment.GetEnvironmentVariable(Ns.EnvironmentName) ?? "";
            string waking = Environment.GetEnvironmentVariable(Ns.WakeName) ?? "";
            if (waking.Length > 0) return FakeWake(waking);
            if (folder.Length == 0) return 1;
            NsJob job = NsJob.Read(folder);
            string name = job.Model.Name, work = Path.GetDirectoryName(Path.GetDirectoryName(folder)); // the test's own, which this process was not told
            var status = new NsStatus { Stage = "Revit is loading" };
            void Say(string state, string stage) { status.State = state; status.Stage = stage; status.Write(job); Thread.Sleep(60); }
            if (name == "neverstarts") { status.Write(job); Thread.Sleep(60000); return 1; }
            Say(NsStatus.Opening, "Opening " + name);
            Directory.CreateDirectory(job.LocalFolder);
            File.WriteAllText(Path.Combine(job.LocalFolder, name + ".rvt"), "local");
            if (name == "missing") { status.Error = "The model is not there"; Say(NsStatus.Done, ""); return 0; }
            for (int index = 0; index < job.Shift.Routines.Count && !File.Exists(job.StopPath); index++)
            {
                status.Step = index;
                Say(NsStatus.Working, job.Shift.Routines[index].KindName);
                string once = Path.Combine(work, "crashed_once");
                if (name == "crash" || name == "crashonce" && !File.Exists(once)) { File.WriteAllText(once, ""); Process.GetCurrentProcess().Kill(); }
                if (name == "hang") Thread.Sleep(60000);
                if (name == "slow") for (int wait = 0; wait < 600 && !File.Exists(job.StopPath); wait++) Thread.Sleep(50);
                var outcome = new NsOutcome { Ok = name != "bad", Message = name == "bad" ? "1 file written, 1 not" : "2 files written", Files = { @"C:\out\A & B.pdf", @"C:\out\" + name + ".dwg" }, Notes = { "a note\twith a tab" } };
                if (job.Shift.Routines[index].Kind == NsRoutine.Health) { outcome.Files.Clear(); outcome.Facts.Add(new KeyValuePair<string, double>("Warnings", File.Exists(Path.Combine(work, "second")) ? 15 : 12)); outcome.Facts.Add(new KeyValuePair<string, double>("File size, MB", 101.5)); }
                status.Outcomes[index] = outcome;
            }
            bool stopped = File.Exists(job.StopPath);
            Say(NsStatus.Finishing, "Synchronising with central");
            status.Finish = new NsOutcome { Ok = true, Message = stopped ? "Closed without synchronising" : "Synchronised with central and relinquished" };
            Say(NsStatus.Done, "");
            return 0;
        }

        // What the add-in does with a wake-up, as far as the app can see. It stays running afterwards, as Revit does.
        private static int FakeWake(string folder)
        {
            NsJob job = NsJob.Read(folder);
            var status = new NsStatus { Stage = "Waiting for the Autodesk sign-in" };
            void Say(string state, string stage) { status.State = state; status.Stage = stage; status.Write(job); Thread.Sleep(60); }
            Say(NsStatus.Starting, status.Stage);
            var open = new List<string>();
            foreach (NsModel model in job.Shift.Models)
            {
                Say(NsStatus.Opening, "Opening " + model.Name);
                if (model.Name != "missing") open.Add(model.Name);
            }
            for (int index = 0; index < job.Shift.Routines.Count; index++)
            {
                status.Step = index;
                Say(NsStatus.Working, job.Shift.Routines[index].KindName);
                status.Outcomes[index] = new NsOutcome { Ok = true, Message = "done in " + string.Join(", ", open) };
            }
            if (open.Count == 0) status.Error = "The model is not there";
            status.Finish = new NsOutcome { Ok = open.Count == job.Shift.Models.Count, Message = "Open in Revit for you: " + string.Join(", ", open) };
            status.At = open.Count;
            status.Total = job.Shift.Models.Count;
            Say(NsStatus.Done, "");
            Thread.Sleep(job.Shift.Models.Any(model => model.Name == "stays") ? 5000 : 300);
            return 0;
        }

        private static NsShift Sample(params string[] models)
        {
            return new NsShift
            {
                Name = "Weekly issue, \u00fc & <b>", Year = "2024", Models = models.Select(name => new NsModel { Name = name, Path = Path.Combine(Ns.Work, name + ".rvt") }).ToList(),
                Routines = { new NsRoutine { Template = "Issue", TemplateFile = @"C:\t=x\Issue.txt", Sets = { "Stage 4", "For; comment" }, Published = true, AnyRule = true, Rules = { new NsRule { Field = "BGL_Sheet Series", Values = "Ventilation; Pipework" } } }, new NsRoutine { Kind = NsRoutine.Health } },
            };
        }

        private static int SelfTest(string reportPath)
        {
            var report = new StringBuilder();
            int bad = 0;
            void Check(string what, bool ok, string more = "")
            {
                report.AppendLine((ok ? "ok    " : "WRONG ") + what + (ok || more.Length == 0 ? "" : ": " + more));
                if (!ok) bad++;
            }
            string temp = Path.Combine(Path.GetTempPath(), "RevoBIM_NightShift_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Settings.Keep = false;
            Ns.Home = Path.Combine(temp, "home");
            Ns.Work = Path.Combine(temp, "work");
            Directory.CreateDirectory(Ns.Work);
            try
            {
                // Kept and read back
                NsShift shift = Sample("good");
                shift.Days = 1 << 2;
                shift.Comment = "line one\r\nline = two";
                Check("a shift is stored", shift.Store());
                NsShift back = NsShift.Load(shift.Id);
                Check("and comes back the same", back != null && string.Join("\n", shift.Write().OrderBy(pair => pair.Key)) == string.Join("\n", back.Write().OrderBy(pair => pair.Key)));
                Check("the list has it", NsShift.All().Count == 1 && NsShift.All()[0].Name == shift.Name);
                var card = new NsCard { Year = "2024", Model = new NsModel { Name = "M", Region = "EMEA", Project = "p", Model = "m" }, Worksets = { "A", "B" }, Fields = { ["Series"] = new List<string> { "x", "y=1" } } };
                string cardPath = card.Store();
                Check("a model from Revit comes back", NsCard.Read(cardPath)?.Fields["Series"][1] == "y=1" && NsCard.All()[0].Model.IsCloud && card.Store() == cardPath);

                // Wake-ups
                NsShift wakeUp = NsShift.NewWakeUp();
                wakeUp.Name = "Hospital - phase 2";
                wakeUp.Year = "2024";
                wakeUp.Picture = @"C:\p=q\a.png";
                wakeUp.Accent = "teal";
                wakeUp.Models.Add(new NsModel { Name = "H2-M3", Region = "EMEA", Project = Guid.NewGuid().ToString(), Model = Guid.NewGuid().ToString() });
                Check("a wake-up needs no routine, and is off until given a time", wakeUp.Problem() == "" && !wakeUp.On && wakeUp.KeepsOpen && wakeUp.Next(DateTime.Now) == null);
                Check("a wake-up is kept", wakeUp.Store() && NsShift.Load(wakeUp.Id) is NsShift woke && woke.Tile && woke.Picture == wakeUp.Picture && woke.Accent == "teal" && woke.Finish == NsShift.Open);
                Check("its letters", wakeUp.Initials() == "HP" && new NsShift { Name = "x" }.Initials() == "X" && new NsShift { Name = "_Level 03" }.Initials() == "L0" && new NsShift().Initials() == "?" && new NsShift { Name = "Bob" }.Initials() == "BO");
                Check("a colour from a later version", NsShift.Read(new Dictionary<string, string> { ["accent"] = "gold" }).Accent == "blue");
                Check("a shift that closes still needs a routine", new NsShift { Name = "n", Year = "2024", Models = { wakeUp.Models[0] } }.Problem() == "Add at least one routine.");
                File.Delete(wakeUp.FilePath);

                // Worksets by name
                var byName = new NsShift { Worksets = NsShift.Filter, WorksetFilter = " link ; Shared;;", WorksetWay = NsShift.Lacks };
                Check("worksets that do not contain LINK", byName.FilterWords().Count == 2 && byName.Opens("M_Ventilation") && !byName.Opens("Z-LINK-Architecture") && !byName.Opens("Shared Levels and Grids") && byName.Opens(""));
                byName.WorksetWay = NsShift.Contains;
                Check("worksets that contain LINK", !byName.Opens("M_Ventilation") && byName.Opens("Z-Link-Architecture") && byName.WorksetsText() == "worksets whose name contains link or Shared");
                NsShift filtered = Sample("good");
                filtered.Worksets = NsShift.Filter;
                filtered.WorksetFilter = "LINK";
                NsShift filteredBack = NsShift.Read(filtered.Write());
                Check("the filter is kept, and needs a new add-in", filteredBack.Worksets == NsShift.Filter && filteredBack.WorksetFilter == "LINK" && filteredBack.WorksetWay == NsShift.Lacks && filtered.NeedsAddin == Ns.FirstFilter && Sample("good").NeedsAddin == Ns.FirstAddin && NsShift.NewWakeUp().NeedsAddin == Ns.FirstWake);
                filtered.WorksetFilter = " ; ";
                var keptModel = new NsModel { Name = "K", Region = "US", Project = "P", Model = "M" };
                Check("no worksets kept yet", Ns.KeptWorksets(keptModel) == null);
                Ns.KeepWorksets(keptModel, new List<KeyValuePair<int, string>> { new KeyValuePair<int, string>(0, "Shared Levels and Grids"), new KeyValuePair<int, string>(151, "Z-LINK = ARC") });
                List<KeyValuePair<int, string>> keptBack = Ns.KeptWorksets(new NsModel { Region = "US", Project = "p", Model = "m" });
                Check("worksets kept by id, for the same model however its ids are written", keptBack != null && keptBack.Count == 2 && keptBack[1].Key == 151 && keptBack[1].Value == "Z-LINK = ARC");
                Check("a filter with no word", filtered.Problem() == "Say what the names of the worksets contain.");
                Check("an old add-in is not used for it", new RevitInstall { Year = "2024", Addin = new Version(0, 161, 0) }.ProblemFor(filtered).Contains("too old for worksets by name") && new RevitInstall { Year = "2024", Addin = Ns.FirstFilter }.ProblemFor(filtered) == "");

                // Models on Autodesk Docs, from Revit's journals
                string[] lines =
                {
                    "' 0:< ModelPath Created: Is server path = True, Region = \"EMEA\", Central server = \"\", Path = \"CLD:\\\\EMEA\\{5392edaa-36fc-4c9d-9ce9-193bac015c36}NLHPP\\{87c48d5f-60d3-4ceb-85e5-d9d31939bb59}NPE7-EXT-41AX-ZZZ-M3-XA-140001.rvt\" ",
                    "' 0:< ModelPath Created: Is server path = True, Region = \"US\", Path = \"CLD:\\\\US\\{11111111-2222-3333-4444-555555555555}\\{66666666-7777-8888-9999-000000000000}.rvt\"",
                    "' 0:< Path = \"CLD:\\\\GLOBAL\\{00000000-0000-0000-0000-000000000000}NLHPP\\{00000000-0000-0000-0000-000000000000}NPE7-DB3.rvt\"",
                    "' 0:< Path = \"CLD:\\\\US\\{AAAAAAAA-2222-3333-4444-555555555555}Job,%20with \\{BBBBBBBB-7777-8888-9999-000000000000}Model.v2%20(1).rvt\" and more",
                    "nothing here",
                };
                List<CloudModel> read = CloudModels.Read(lines, "2026", new DateTime(2026, 12, 1));
                Check("cloud models in a journal", read.Count == 2 && read[0].Region == "EMEA" && read[0].Project == "5392edaa-36fc-4c9d-9ce9-193bac015c36" && read[0].ProjectName == "NLHPP" && read[0].Name == "NPE7-EXT-41AX-ZZZ-M3-XA-140001" &&
                                                    read[1].Project == "aaaaaaaa-2222-3333-4444-555555555555" && read[1].ProjectName == "Job, with" && read[1].Name == "Model.v2 (1)", string.Join(" | ", read.Select(one => one.Region + " " + one.ProjectName + " " + one.Name)));
                var again = CloudModels.Read(lines.Take(1), "2024", new DateTime(2026, 12, 9));
                List<CloudModel> merged2 = CloudModels.Merge(read.Concat(again));
                Check("the last time a model was opened", merged2.Count == 2 && merged2.First(one => one.ProjectName == "NLHPP").Year == "2024");
                string journals = Path.Combine(temp, "Revit"), journalFolder = Path.Combine(journals, "Autodesk Revit 2025", "Journals");
                Directory.CreateDirectory(journalFolder);
                File.WriteAllLines(Path.Combine(journalFolder, "journal.0001.txt"), lines);
                List<CloudModel> found = CloudModels.Find(journals);
                Directory.Delete(journals, true);
                List<CloudModel> kept2 = CloudModels.Find(journals);
                Check("found in the journals, and kept after they are gone", found.Count == 3 && found.Count(one => one.Model.Length == 36) == 2 && kept2.Count == 3 && kept2.Any(one => one.Name == "NPE7-EXT-41AX-ZZZ-M3-XA-140001" && one.Year == "2025") && kept2.Any(one => one.Name == "M"), string.Join(" | ", kept2.Select(one => one.Year + " " + one.Name)));
                Check("turned into a model to open", found[0].ToModel().IsCloud && found[0].ToModel().Name == found[0].Name);

                // Rules
                bool Rule(string way, string values, params string[] found) { return new NsRule { Field = "f", Way = way, Values = values }.Allows(found); }
                Check("rules", Rule(NsRule.Is, "a; B", "b") && !Rule(NsRule.Is, "a", "ab") && Rule(NsRule.Not, "a", "b") && !Rule(NsRule.Not, "a;b", "B") && Rule(NsRule.Has, "ent", "Ventilation") && Rule(NsRule.Starts, "ven", "Ventilation") &&
                               !Rule(NsRule.Starts, "ent", "Ventilation") && !Rule(NsRule.Is, "a") && Rule(NsRule.Not, "a") && Rule(NsRule.Is, "", "x"));

                var chosen = new Dictionary<string, List<string>> { ["Level"] = new List<string> { "01" }, ["Series"] = new List<string> { "a", "b" } };
                List<NsRule> merged = RulesWindow.Merge(new List<NsRule> { new NsRule { Field = "Series", Values = "c" }, new NsRule { Field = "Series", Way = NsRule.Not, Values = "z" }, new NsRule { Field = "Gone", Values = "x" }, new NsRule() }, chosen);
                Check("ticked rules", string.Join(" | ", merged) == "Series is a or b | Series is not z | Level is 01", string.Join(" | ", merged));
                string said = back.Routines[0].Detail();
                Check("sheet sets in words", said.StartsWith("sheet sets: the published sets, Stage 4, For; comment; of those, BGL_Sheet Series is"), said);

                // When
                var monday = new DateTime(2026, 12, 14, 21, 0, 0);
                NsShift At(string repeat, Action<NsShift> change = null) { var one = new NsShift { Repeat = repeat, Time = 22 * 60 }; change?.Invoke(one); return one; }
                Check("daily", At(NsShift.Daily).Next(monday) == monday.AddHours(1) && At(NsShift.Daily).Next(monday.AddHours(1)) == monday.AddHours(25));
                Check("weekly", At(NsShift.Weekly, one => one.Days = 1 << 5).Next(monday) == new DateTime(2026, 12, 18, 22, 0, 0) && At(NsShift.Weekly, one => one.Days = 2).Next(monday.AddHours(2)) == new DateTime(2026, 12, 21, 22, 0, 0));
                Check("monthly", At(NsShift.Monthly, one => one.DayOfMonth = 3).Next(monday) == new DateTime(2027, 1, 3, 22, 0, 0) && At(NsShift.Monthly, one => one.DayOfMonth = 31).Next(new DateTime(2027, 2, 1)) == new DateTime(2027, 2, 28, 22, 0, 0));
                Check("once", At(NsShift.Once, one => one.Date = monday.Date).Next(monday) == monday.AddHours(1) && At(NsShift.Once, one => one.Date = monday.Date).Next(monday.AddHours(2)) == null);
                Check("switched off", At(NsShift.Daily, one => one.On = false).Next(monday) == null);
                Check("times as typed", ShiftWindow.TryTime("22:05", out int typed) && typed == 1325 && ShiftWindow.TryTime("730", out typed) && typed == 450 && ShiftWindow.TryTime("9", out typed) && typed == 540 && !ShiftWindow.TryTime("24:00", out typed) && !ShiftWindow.TryTime("x", out typed) && !ShiftWindow.TryTime("", out typed));

                // The task Windows is given
                XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
                foreach (string repeat in new[] { NsShift.Once, NsShift.Daily, NsShift.Weekly, NsShift.Monthly })
                {
                    NsShift one = Sample("good");
                    one.Repeat = repeat;
                    one.Date = monday.Date;
                    one.DayOfMonth = 31;
                    XDocument xml = XDocument.Parse(Scheduler.Xml(one, @"C:\a & b\x.exe", @"PC\me", monday));
                    Check("task, " + repeat, xml.Descendants(ns + "StartBoundary").Single().Value.EndsWith("T22:00:00") && xml.Descendants(ns + "Command").Single().Value == @"C:\a & b\x.exe" && xml.Descendants(ns + "Arguments").Single().Value == "--run " + one.Id &&
                        (repeat != NsShift.Weekly || xml.Descendants(ns + "DaysOfWeek").Single().Elements().Count() == 5) && (repeat != NsShift.Monthly || xml.Descendants(ns + "Day").Single().Value == "Last"));
                }
                // Windows itself is asked to take one, a year ahead, and it is taken out again.
                foreach (string repeat in new[] { NsShift.Once, NsShift.Daily, NsShift.Weekly, NsShift.Monthly })
                {
                    NsShift one = Sample("good");
                    one.Repeat = repeat;
                    one.Name = "Selftest";
                    one.Id = "selftest" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    one.Date = DateTime.Today.AddDays(300);
                    one.DayOfMonth = 31;
                    one.Time = (int)DateTime.Now.AddHours(-1).TimeOfDay.TotalMinutes;
                    string put = Scheduler.Put(one);
                    DateTime? due = one.Next(DateTime.Now);
                    bool has = Scheduler.Has(one.Id, out DateTime next);
                    string gone = Scheduler.Remove(one.Id);
                    Check("Windows takes a task, " + repeat, put.Length == 0 && has && next == due, put + " next " + next + ", due " + due);
                    Check("and lets it go", gone.Length == 0 && !Scheduler.Has(one.Id, out next) && Scheduler.Remove(one.Id).Length == 0, gone);
                }

                // Runs
                Runner Go(NsShift one, Action<Runner> change = null)
                {
                    foreach (NsModel model in one.Models) if (!File.Exists(model.Path)) File.WriteAllText(model.Path, "rvt");
                    var runner = new Runner(one, typeof(Program).Assembly.Location, "--fakerevit") { PollMilliseconds = 20, BeforeRetry = TimeSpan.FromMilliseconds(50), StartLimit = TimeSpan.FromSeconds(20), StopLimit = TimeSpan.FromSeconds(2) };
                    // Each run's folder has the second in its name.
                    runner.Record.Folder += "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
                    change?.Invoke(runner);
                    runner.Run();
                    return runner;
                }
                string Said(Runner runner, int at = 0) { ModelRun one = runner.Record.Models[at]; return one.Went + ", " + one.Attempts + " attempts, " + one.Text + " / " + runner.Record.Went + ", " + runner.Record.Summary + " / " + string.Join("; ", runner.Record.Notes); }

                Runner run = Go(Sample("good", "missing", "bad"));
                Check("a good model", run.Record.Models[0].Went == Went.Good && run.Record.Models[0].Attempts == 1 && run.Record.Models[0].Files == 2 && run.Record.Models[0].Finish.Ok, Said(run));
                Check("one that cannot be opened, tried twice", run.Record.Models[1].Went == Went.Failed && run.Record.Models[1].Attempts == 2 && run.Record.Models[1].Text == "The model is not there", Said(run, 1));
                Check("one with a file missing is not called good, nor tried again", run.Record.Models[2].Went == Went.Failed && run.Record.Models[2].Attempts == 1, Said(run, 2));
                Check("the run is partly done", run.Record.Went == Went.Partly && run.Over, Said(run));
                string page = File.ReadAllText(run.Record.Report);
                Check("the report", page.Contains("A &amp; B.pdf") && page.Contains("&lt;b&gt;") && !page.Contains("<b>\"") && page.Contains("model 1.txt") && page.Contains("file:///C:/out/A%20&amp;%20B.pdf"));
                Check("a log for each model", run.Record.Models.All(one => File.Exists(one.LogFile)));
                Check("the local copies are gone", Directory.GetDirectories(Ns.Jobs).Length == 0);
                Check("the list of runs", RunRecord.All().Count == 1 && RunRecord.All()[0].Went == Went.Partly);

                File.WriteAllText(Path.Combine(Ns.Work, "second"), "");
                run = Go(Sample("good"));
                Check("health against the time before", run.Record.Models[0].Before.TryGetValue("Warnings", out double was) && was == 12 && File.ReadAllText(run.Record.Report).Contains("bad\">+3<"), Said(run));
                Check("a size with a comma in its name", run.Record.Models[0].Before.ContainsKey("File size, MB"));
                run = Go(Sample("crashonce"));
                Check("Revit goes down once", run.Record.Models[0].Went == Went.Good && run.Record.Models[0].Attempts == 2, Said(run));
                run = Go(Sample("crash", "good"));
                Check("Revit goes down every time, and the next model still runs", run.Record.Models[0].Went == Went.Failed && run.Record.Models[0].Text.Contains("closed unexpectedly") && run.Record.Models[1].Went == Went.Good, Said(run));
                NsShift short_ = Sample("slow");
                short_.Retries = 0;
                run = Go(short_, one => one.WorkLimit = TimeSpan.FromSeconds(1));
                Check("over its time: asked to stop, and it does", run.Record.Models[0].Text.StartsWith("Not finished within") && run.Record.Models[0].Finish.Message == "Closed without synchronising", Said(run));
                short_ = Sample("hang");
                short_.Retries = 0;
                Stopwatch clock = Stopwatch.StartNew();
                run = Go(short_, one => one.WorkLimit = TimeSpan.FromSeconds(1));
                Check("stuck: ended", run.Record.Models[0].Went == Went.Failed && run.Record.Models[0].Text.StartsWith("Stuck") && clock.Elapsed.TotalSeconds < 15, Said(run));
                short_ = Sample("neverstarts");
                short_.Retries = 0;
                run = Go(short_, one => one.StartLimit = TimeSpan.FromSeconds(1));
                Check("never gets going: ended", run.Record.Models[0].Text.StartsWith("Revit did not get going"), Said(run));
                run = Go(Sample("slow", "good"), one => new Thread(() => { Thread.Sleep(1200); one.Stop(); }) { IsBackground = true }.Start());
                Check("stopped by hand", run.Record.Went == Went.Stopped && run.Record.Models[0].Went == Went.Stopped && run.Record.Models[1].Went == Went.Stopped, Said(run));

                // A wake-up at work
                Waker Wake(params string[] models)
                {
                    NsShift one = NsShift.NewWakeUp();
                    one.Name = "Morning";
                    one.Year = "2024";
                    one.Models = models.Select(name => new NsModel { Name = name, Path = Path.Combine(Ns.Work, name + ".rvt") }).ToList();
                    var waker = new Waker(one, typeof(Program).Assembly.Location, "--fakerevit") { PollMilliseconds = 20, StartLimit = TimeSpan.FromSeconds(20) };
                    waker.Record.Folder += "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
                    waker.Run();
                    return waker;
                }
                Stopwatch woken = Stopwatch.StartNew();
                Waker wakes = Wake("A", "stays");
                Check("a wake-up: ready, without waiting for Revit to end", wakes.Good && wakes.Over && wakes.Record.Went == Went.Good && woken.Elapsed.TotalSeconds < 15 && wakes.Record.Summary == "Open in Revit for you: A, stays", wakes.Headline + " / " + wakes.Detail + " / " + wakes.Record.Summary);
                Check("its log and report", File.Exists(Path.Combine(wakes.Record.Folder, "wake-up.txt")) && File.ReadAllText(wakes.Record.Report).Contains("Open in Revit for you"));
                wakes = Wake("missing");
                Check("a wake-up that opens nothing", !wakes.Good && wakes.Record.Went == Went.Failed && wakes.Detail == "The model is not there", wakes.Headline + " / " + wakes.Detail);
                wakes = Wake("A", "missing");
                Check("a wake-up that opens some", !wakes.Good && wakes.Record.Went == Went.Partly, wakes.Headline + " / " + wakes.Record.Went);

                // Only when changed
                NsShift careful = Sample("good");
                careful.OnlyChanged = true;
                Check("the first time it runs", Go(careful).Record.Models[0].Went == Went.Good);
                Check("not changed: left out", Go(careful).Record.Models[0].Went == Went.Skipped);
                careful.Routines[0].Rules[0].Values = "Pipework";
                Check("another routine: runs", Go(careful).Record.Models[0].Went == Went.Good);
                File.SetLastWriteTimeUtc(careful.Models[0].Path, DateTime.UtcNow.AddMinutes(5));
                Check("changed: runs", Go(careful).Record.Models[0].Went == Went.Good);

                // Shutting down
                NsShift due2 = At(NsShift.Daily);
                Check("not while something needs the computer", StaysOn(true, false, new List<NsShift>(), monday).Length > 0 && StaysOn(false, true, new List<NsShift>(), monday).Length > 0 && StaysOn(false, false, new List<NsShift> { due2 }, monday).Length > 0 && StaysOn(false, false, new List<NsShift> { due2 }, monday.AddHours(-5)).Length == 0);

                // Every window can be put together, for a shift and for a wake-up.
                if (Application.Current == null) new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                foreach (NsShift kind in new[] { Sample("good"), NsShift.NewWakeUp() })
                    foreach (bool fresh in new[] { true, false })
                    {
                        string broke = "";
                        try { new ShiftWindow(kind.Copy(), fresh).Close(); }
                        catch (Exception error) { broke = error.Message; }
                        Check("the " + (kind.Tile ? "wake-up" : "shift") + " window, " + (fresh ? "new" : "to edit"), broke.Length == 0, broke);
                    }
                string broken = "";
                try { new MainWindow().Close(); new CloudPicker(new List<CloudModel>()).Close(); }
                catch (Exception error) { broken = error.Message; }
                Check("the main window and the Autodesk Docs list", broken.Length == 0, broken);

                string rvt = Path.Combine(temp, "old.rvt");
                File.WriteAllBytes(rvt, new byte[(1 << 24) + 500].Concat(Encoding.Unicode.GetBytes("Format: 2024\r\nBuild")).Concat(new byte[90]).ToArray());
                Check("the year of an RVT", RevitInstall.SavedIn(rvt) == 2024 && RevitInstall.SavedIn(cardPath) == 0);

                // Questions as Revit shows them, stand-ins in this process: windows that belong to another window, whatever their title.
                string Asked(string title, string words, bool loading, bool always, params string[] buttons)
                {
                    string pressed = "";
                    var shown = new ManualResetEventSlim();
                    var asking = new Thread(() =>
                    {
                        var owner = new System.Windows.Forms.Form { ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Left = -3000, Top = -3000, Width = 100, Height = 100 };
                        var question = new System.Windows.Forms.Form { Text = title, Width = 460, Height = 200, ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Left = -2500, Top = -2500 };
                        question.Controls.Add(new System.Windows.Forms.Label { Text = words, Top = 10, Left = 10, Width = 420 });
                        for (int index = 0; index < buttons.Length; index++)
                        {
                            var button = new System.Windows.Forms.Button { Text = buttons[index], Top = 70, Left = 10 + 110 * index, Width = 100 };
                            button.Click += (sender, e) => { pressed = ((System.Windows.Forms.Button)sender).Text; owner.Close(); };
                            question.Controls.Add(button);
                        }
                        owner.Shown += (sender, e) => { question.Show(owner); shown.Set(); };
                        System.Windows.Forms.Application.Run(owner);
                    }) { IsBackground = true };
                    asking.SetApartmentState(ApartmentState.STA);
                    asking.Start();
                    shown.Wait(10000);
                    Thread.Sleep(300);
                    var lines = new List<string>();
                    for (int tries = 0; tries < 12 && pressed.Length == 0; tries++)
                    {
                        lines.AddRange(Computer.AnswerQuestions(Process.GetCurrentProcess().Id, loading, always));
                        if (pressed.Length == 0) Thread.Sleep(250);
                    }
                    if (pressed.Length == 0) { try { foreach (System.Windows.Forms.Form open in System.Windows.Forms.Application.OpenForms.Cast<System.Windows.Forms.Form>().ToList()) open.BeginInvoke(new Action(open.Close)); } catch (Exception) { } }
                    asking.Join(5000);
                    return pressed + " | " + string.Join(" / ", lines);
                }
                string asked = Asked("Security - Unsigned Add-In", "The publisher of this add-in could not be verified. What do you want to do?", false, true, "Always Load", "Load Once", "Do Not Load");
                Check("a new add-in: Always Load is pressed, also once Revit has loaded", asked.StartsWith("Always Load |") && asked.Contains("could not be verified"), asked);
                asked = Asked("Revit", "The publisher of this add-in could not be verified.", true, false, "Always Load", "Load Once", "Do Not Load");
                Check("with the setting off it is left for you", asked.StartsWith(" |") && asked.Contains("NOT ANSWERED"), asked);
                asked = Asked("Some add-in", "A new version is available.", true, true, "Cancel", "Remind me later", "OK");
                Check("anything else while Revit loads: OK, never Cancel", asked.StartsWith("OK |"), asked);
                asked = Asked("Some add-in", "Pick one.", true, true, "Cancel", "Delete");
                Check("nothing harmless to press: left, and asked once", asked.StartsWith(" |") && asked.Contains("NOT ANSWERED") && asked.Split(new[] { "NOT ANSWERED" }, StringSplitOptions.None).Length == 2, asked);
                asked = Asked("Open Model", "Opening model: Model.rvt... Host download completed. The host model failed to open.", true, true, "Close");
                Check("Revit's Open Model window is left alone (its Close stops the open)", asked.StartsWith(" |") && !asked.Contains("pressed"), asked);
                asked = Asked("Some add-in", "Working on it.", true, true, "Close");
                Check("Close is pressed only on a plain Windows dialog, never on a window of its own", asked.StartsWith(" |") && !asked.Contains("pressed"), asked);
                asked = Asked("Some add-in", "Hello.", false, true, "OK");
                Check("once Revit has loaded, its questions are yours", asked.StartsWith(" |"), asked);
                Check("nothing pressed when Revit asks nothing", Computer.AnswerQuestions(Process.GetCurrentProcess().Id, true, true).Count == 0);
                // Always Load done before Revit starts, on a key of its own and a folder of made-up add-ins, never Revit's.
                string addins = Path.Combine(temp, "Addins");
                Directory.CreateDirectory(addins);
                File.WriteAllText(Path.Combine(addins, "Two.addin"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><RevitAddIns><AddIn Type=\"Application\"><Name>First</Name><AddInId>{AAAAAAAA-1111-2222-3333-444444444444}</AddInId></AddIn><AddIn Type=\"Command\"><Text>Second</Text><ClientId>bbbbbbbb-1111-2222-3333-444444444444</ClientId></AddIn></RevitAddIns>");
                File.WriteAllText(Path.Combine(addins, "Broken.addin"), "not xml");
                const string trustKey = @"Software\RevoBIM\NightShiftSelftest\CodeSigning";
                try
                {
                    using (Microsoft.Win32.RegistryKey made = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(trustKey)) made.SetValue("bbbbbbbb-1111-2222-3333-444444444444", 0, Microsoft.Win32.RegistryValueKind.DWord);
                    List<string> marked = Computer.TrustAddins("2024", trustKey, new[] { addins });
                    using (Microsoft.Win32.RegistryKey trusted = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(trustKey))
                        Check("new add-ins marked Always Load; one Revit was told not to load is left so", marked.Count == 1 && marked[0].StartsWith("First") && trusted.GetValue("aaaaaaaa-1111-2222-3333-444444444444") is int one && one == 1 && trusted.GetValue("bbbbbbbb-1111-2222-3333-444444444444") is int other && other == 0, string.Join(", ", marked));
                    Check("and none again the next time", Computer.TrustAddins("2024", trustKey, new[] { addins }).Count == 0);
                }
                finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\RevoBIM\NightShiftSelftest", false); }

                broken = "";
                try { new SettingsWindow().Close(); }
                catch (Exception error) { broken = error.Message; }
                Check("the settings window", broken.Length == 0, broken);
            }
            catch (Exception error) { Check("no errors", false, error.ToString()); }
            try { Directory.Delete(temp, true); }
            catch (Exception) { }
            report.AppendLine(bad == 0 ? "all right" : bad + " WRONG");
            if (reportPath.Length > 0) File.WriteAllText(reportPath, report.ToString());
            return bad == 0 ? 0 : 1;
        }

        private static int Snapshot(string path, string[] how)
        {
            string temp = Path.Combine(Path.GetTempPath(), "RevoBIM_NightShift_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Settings.Keep = false;
            Ns.Home = Path.Combine(temp, "home");
            Ns.Work = Path.Combine(temp, "work");
            Settings.Set("theme", how.Contains("light") ? "light" : "dark");
            new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

            var card = new NsCard
            {
                Year = "2024", Model = new NsModel { Name = "SMP-ZZ-XX-M3-M-0001", Path = @"N:\Projects\Sample\SMP-ZZ-XX-M3-M-0001.rvt" }, Worksets = { "M_Ventilation", "M_Pipework", "Shared Levels and Grids" }, Views = { "Coordination", "Export - NWC" }, Sets = { "Stage 4", "Stage 4 - Ventilation", "For comment" }, Published = { "Stage 4" },
                Fields = { ["Sheet Set"] = new List<string> { "Stage 4" }, ["BGL_Sheet Series"] = new List<string> { "Ventilation", "Pipework", "Schematics" }, ["Sheet Issue Date"] = new List<string> { "01/12/26" }, ["Level"] = new List<string> { "00", "01", "02" } },
            };
            NsShift week = Sample(), month = Sample();
            week.Name = "Friday issue";
            week.Days = 1 << 5;
            week.Models.Add(card.Model);
            week.Routines[0].Folder = @"N:\Projects\Sample\Issue";
            week.Routines[1] = new NsRoutine { Kind = NsRoutine.Nwc, Folder = @"N:\Projects\Sample\NWC", Rules = { new NsRule { Field = "View Name", Way = NsRule.Starts, Values = "Export" } } };
            month.Name = "Model health, all projects";
            month.Repeat = NsShift.Monthly;
            month.DayOfMonth = 31;
            month.Time = 60;
            month.Finish = NsShift.Discard;
            month.After = NsShift.Nothing;
            month.Models.AddRange(new[] { card.Model, new NsModel { Name = "SMP-ZZ-XX-M3-E-0001", Region = "EMEA", Project = "p", Model = "m" } });
            month.Routines.RemoveAt(0);
            var cloud = new NsModel { Name = "NPE7-EXT-41AX-ZZZ-M3-XA-140001", Region = "EMEA", Project = "5392edaa-36fc-4c9d-9ce9-193bac015c36", Model = "87c48d5f-60d3-4ceb-85e5-d9d31939bb59" };
            NsShift morning = NsShift.NewWakeUp(), stand = NsShift.NewWakeUp(), audit = NsShift.NewWakeUp();
            morning.Name = "NLHPP Mechanical";
            morning.Year = "2026";
            morning.On = true;
            morning.Models.Add(cloud);
            stand.Name = "Wrexham KOP Stand";
            stand.Year = "2024";
            stand.Accent = "green";
            stand.Models.AddRange(new[] { card.Model, cloud });
            audit.Name = "Monday model check";
            audit.Year = "2026";
            audit.Accent = "purple";
            audit.Models.Add(cloud);
            audit.Routines.Add(new NsRoutine { Kind = NsRoutine.Health });
            audit.On = true;
            audit.Days = 1 << 1;
            audit.Time = 7 * 60;
            string logo = Path.Combine(temp, "logo.png");
            Directory.CreateDirectory(temp);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create((BitmapSource)Ui.Picture("icon")));
            using (FileStream stream = File.Create(logo)) png.Save(stream);
            audit.Picture = logo;
            if (!how.Contains("empty"))
            {
                card.Store();
                week.Store();
                month.Store();
                if (!how.Contains("notiles")) { morning.Store(); stand.Store(); audit.Store(); }
                var past = new RunRecord { ShiftId = week.Id, ShiftName = week.Name, Started = DateTime.Today.AddDays(-5).AddHours(22), Folder = Path.Combine(Ns.Runs, "1") };
                past.Models.Add(new ModelRun
                {
                    Model = card.Model, Went = Went.Partly, Text = "See below", Attempts = 1, Took = TimeSpan.FromMinutes(47), Before = { ["Warnings"] = 120, ["Views"] = 310 }, Finish = new NsOutcome { Ok = true, Message = "Synchronised with central and relinquished" },
                    Outcomes =
                    {
                        new KeyValuePair<string, NsOutcome>("Pro Sheets: Issue", new NsOutcome { Ok = true, Message = "3 files written", Files = { @"N:\Issue\M-001.pdf", @"N:\Issue\M-002.pdf", @"N:\Issue\M-001.dwg" } }),
                        new KeyValuePair<string, NsOutcome>("NWC Export", new NsOutcome { Message = "No 3D view matches the rules." }),
                        new KeyValuePair<string, NsOutcome>("Model health check", new NsOutcome { Ok = true, Message = "warnings 134", Facts = { new KeyValuePair<string, double>("Warnings", 134), new KeyValuePair<string, double>("Views", 315) } }),
                    },
                });
                past.End();
                if (how.Contains("report")) { File.Copy(past.Report, path, true); return 0; }
            }

            Window window = new MainWindow();
            if (how.Contains("shift")) window = new ShiftWindow(week.Copy(), false) { Height = 1500 };
            if (how.Contains("routine")) window = new RoutineWindow(how.Contains("new") ? null : week.Routines[0], new List<NsCard> { card }, made => { });
            if (how.Contains("pick")) window = new RulesWindow(new List<NsCard> { card }, "BGL_Sheet Series", week.Routines[0].Rules);
            if (how.Contains("run"))
            {
                var runner = new Runner(month, "", "") { Headline = card.Model.Name + ": Pro Sheets, PDF 12 of 48", Detail = "M-012 Ventilation layout, level 3", Progress = 0.25 };
                runner.Record.Models[0].Went = Went.Running;
                runner.Record.Models[0].Text = "Pro Sheets, PDF 12 of 48";
                runner.Record.Models[0].Took = TimeSpan.FromMinutes(14);
                window = new RunWindow(runner);
            }
            if (how.Contains("wakeedit"))
            {
                NsShift edited = audit.Copy();
                edited.Models[0] = card.Model;
                edited.Worksets = NsShift.Filter;
                edited.WorksetFilter = "LINK";
                card.Worksets.Add("Z-LINK-Architecture");
                card.Store();
                window = new ShiftWindow(edited, false) { Height = 1300 };
            }
            if (how.Contains("picker"))
                window = new CloudPicker(CloudModels.Merge(new[]
                {
                    new CloudModel { Region = "EMEA", Project = cloud.Project, ProjectName = "NLHPP", Model = cloud.Model, Name = cloud.Name, Year = "2026", Seen = DateTime.Today.AddDays(-1) },
                    new CloudModel { Region = "EMEA", Project = cloud.Project, ProjectName = "NLHPP", Model = "02f760af-5859-4692-abd8-70ad4d54bb4b", Name = "NPE7-EXT-41AM-ZZZ-M3-XA-200006", Year = "2026", Seen = DateTime.Today.AddDays(-3) },
                    new CloudModel { Region = "US", Project = "11111111-2222-3333-4444-555555555555", ProjectName = "WRX - Wrexham AFC KOP Stand", Model = "66666666-7777-8888-9999-000000000000", Name = "WRX-POP-KOP-ZZZ-M3-AR-024000", Year = "2024", Seen = DateTime.Today.AddDays(-20) },
                }));
            if (how.Contains("waking"))
            {
                var waker = new Waker(morning, "", "") { Headline = "Opening NPE7-EXT-41AX-ZZZ-M3-XA-140001", Detail = "Revit 2026, all worksets open" };
                window = new WakeWindow(waker);
            }
            if (how.Contains("shutdown")) window = Ui.CountdownWindow("Done. 1 of 1 model done, 96 files written", left => "The computer shuts down in " + left + ".", 300, new[] { "Shut down now", "Keep it on" }, out _);
            if (how.Contains("start")) window = Ui.CountdownWindow("\"Friday issue\" is about to start", left => "Revit 2024 will open 1 model and work in the background. It starts in " + left + ".\n\nIf you have one of them open, synchronise and close it first.", 60, new[] { "Start now", "In 30 minutes", "Not this time" }, out _);
            if (how.Contains("narrow")) { window.Width = window.MinWidth; window.Height = window.MinHeight; }
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -5000;
            window.Top = 0;
            window.ShowInTaskbar = window.ShowActivated = false;
            window.Show();
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var content = (FrameworkElement)window.Content;
            var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(path)) encoder.Save(stream);
            try { Directory.Delete(temp, true); }
            catch (Exception) { }
            Environment.Exit(0);
            return 0;
        }
    }
}
