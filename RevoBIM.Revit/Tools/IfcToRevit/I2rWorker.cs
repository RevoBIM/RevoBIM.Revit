using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using RevoBIM.Tools.IfcExport;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>
    /// The side of the RevoBIM IFC Converter app that runs in Revit. The Revit it starts carries the job folder in an environment
    /// variable; App.OnStartup sees it, builds no ribbon and hands over to this, which converts each IFC in turn and ends.
    /// </summary>
    public static class I2rWorker
    {
        private static string folder;
        private static I2rJob job;
        private static readonly I2rStatus Status = new I2rStatus();
        private static readonly Stopwatch SinceWrite = Stopwatch.StartNew();
        private static readonly HashSet<string> Heard = new HashSet<string>();
        private static bool ran;
        private static DispatcherTimer nudge;

        /// <summary>True in a Revit started by the app. Reads the variable once and clears it, so nothing this Revit starts inherits it.</summary>
        public static bool IsWorker()
        {
            if (folder != null) return folder.Length > 0;
            folder = "";
            try
            {
                folder = Environment.GetEnvironmentVariable(I2rJob.EnvironmentName) ?? "";
                Environment.SetEnvironmentVariable(I2rJob.EnvironmentName, null);
            }
            catch (Exception) { }
            return folder.Length > 0;
        }

        public static void Start(UIControlledApplication app)
        {
            job = new I2rJob { Folder = folder };
            job.Log("Revit " + app.ControlledApplication.VersionNumber + " build " + app.ControlledApplication.VersionBuild + " started, process " +
                    Process.GetCurrentProcess().Id + ", " + Helpers.RevoBuild.Info());
            Status.Stage = "Revit is loading";
            Status.Write(job);
            app.Idling += OnIdling;
            // Idling is only raised when a message arrives, and nobody is moving a mouse over this Revit.
            nudge = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            nudge.Tick += (sender, args) => { if (ran) nudge.Stop(); };
            nudge.Start();
        }

        private static void OnIdling(object sender, IdlingEventArgs args)
        {
            if (ran || !(sender is UIApplication uiapp)) return;
            ran = true;
            try { Run(uiapp); }
            catch (Exception error)
            {
                job.Log("failed: " + error);
                Status.Error = error.Message;
            }
            finally
            {
                Status.State = I2rStatus.Done;
                Write();
                job.Log("ending this Revit");
                // Only ever itself, with nothing open but its own files. Revit's own Exit would save a window layout with no RevoBIM ribbon.
                Process.GetCurrentProcess().Kill();
            }
        }

        private static void Run(UIApplication uiapp)
        {
            job = I2rJob.Read(folder);
            if (!job.Show) IfxNative.Minimise(uiapp.MainWindowHandle);
            using (new IfxStatusBar(uiapp.MainWindowHandle, OnStatusBar, job.Log))
            {
                // Asked for one at a time: the app can add, remove and re-order what has not been started.
                while (Next())
                {
                    int index = Status.Item;
                    I2rItem item = job.Items[index];
                    job.Log("---- " + Path.GetFileName(item.Source));
                    var hooks = new I2rHooks
                    {
                        Stage = stage =>
                        {
                            Status.Stage = stage;
                            Status.Detail = "";
                            Write();
                        },
                        Log = job.Log,
                        Progress = (phase, read, made, total) =>
                        {
                            Status.Phase = phase;
                            Status.Seen = read;
                            Status.Made = made;
                            Status.Total = total;
                            Write();
                        },
                    };
                    if (item.Target.Length == 0)
                    {
                        Status.Outcomes[index] = I2rReview.Run(uiapp, item.Source, item.Scene, hooks, item.Sheets);
                        Write();
                        continue;
                    }
                    I2rResult result = I2rConvert.Run(uiapp, item.Source, item.Target, hooks, job.Options, item.Scene);
                    Status.Outcomes[index] = new I2rOutcome
                    {
                        Ok = result.Error == null,
                        Message = result.Error == null ? result.Summary() : result.Error.Message,
                        Report = result.ReportPath,
                    };
                    Write();
                    // A failed import can leave Revit damaged, so the app starts a fresh one for whatever is left.
                    if (result.Error != null) break;
                }
            }
        }

        // The importer writes to the status bar thousands of times a minute.
        private static void OnStatusBar(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            Status.Detail = text.Trim();
            // Each kind of line once, so the log shows what this Revit says of its progress.
            if (Heard.Count < 30 && Heard.Add(Regex.Replace(Status.Detail, @"\d+", "#"))) job.Log("status bar: " + Status.Detail);
            if (SinceWrite.ElapsedMilliseconds < 750) return;
            SinceWrite.Restart();
            Write();
        }

        private static bool Next() { lock (Status) return job.Next(Status); }

        // The importer is watched from a thread of its own.
        private static void Write() { lock (Status) Status.Write(job); }
    }
}
