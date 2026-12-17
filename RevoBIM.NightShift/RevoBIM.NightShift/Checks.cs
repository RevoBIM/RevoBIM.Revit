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

                string rvt = Path.Combine(temp, "old.rvt");
                File.WriteAllBytes(rvt, new byte[(1 << 24) + 500].Concat(Encoding.Unicode.GetBytes("Format: 2024\r\nBuild")).Concat(new byte[90]).ToArray());
                Check("the year of an RVT", RevitInstall.SavedIn(rvt) == 2024 && RevitInstall.SavedIn(cardPath) == 0);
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
            if (!how.Contains("empty"))
            {
                card.Store();
                week.Store();
                month.Store();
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
