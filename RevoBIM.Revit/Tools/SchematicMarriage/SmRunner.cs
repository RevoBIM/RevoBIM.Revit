using System;
using System.Collections.Generic;
using System.Windows.Threading;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.SchematicMarriage
{
    /// <summary>
    /// Queue jobs, raise once, run them all in API context (port of Runner in sm_ui.py). Every read and write of the
    /// document from the modeless windows goes out through this one ExternalEvent and comes back through a callback - the
    /// window never waits on the event it raised (that deadlocks). A Pending answer means an earlier request is still
    /// waiting: the job is kept and runs with it. Only a refused job is dropped. After 20 s without Revit running the
    /// request the watchdog frees the window; the job stays queued and runs when Revit is idle again.
    /// </summary>
    public sealed class SmRunner : IExternalEventHandler
    {
        public const string Cancelled = "cancelled";

        private sealed class Job
        {
            public string Label;
            public Func<UIApplication, object> Work;
            public Action<object, string> Done;
            public bool Quiet;
        }

        private readonly List<Job> queue = new List<Job>();
        private readonly ExternalEvent externalEvent;
        private readonly DispatcherTimer watchdog;
        public bool Busy;

        /// <summary>Busy on / off: every window's body goes deaf while a job runs.</summary>
        public Action<bool> OnBusy;
        /// <summary>Status line text and kind ("", ok, warn, bad).</summary>
        public Action<string, string> OnStatus;
        /// <summary>A line for the debug log.</summary>
        public Action<string> OnDebug;

        public SmRunner()
        {
            externalEvent = ExternalEvent.Create(this);
            watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            watchdog.Tick += (s, a) => Watchdog();
        }

        public string GetName()
        {
            return "RevoBIM Schematic Marriage";
        }

        /// <summary>work runs in Revit's API context; done(result, error) runs straight after. error is null, "cancelled" or the exception text.</summary>
        public bool Submit(string label, Func<UIApplication, object> work, Action<object, string> done, bool quiet = false)
        {
            var job = new Job { Label = label, Work = work, Done = done, Quiet = quiet };
            queue.Add(job);
            string answer;
            try
            {
                answer = externalEvent.Raise().ToString();
            }
            catch (Exception ex)
            {
                answer = "error: " + ex.Message;
            }
            if (answer == "Accepted" || answer == "Pending")
            {
                if (!quiet)
                {
                    SetBusy(true);
                    watchdog.Stop();
                    watchdog.Start();
                }
                return true;
            }
            queue.Remove(job);
            Say("Revit did not accept the request (" + answer + ") - try again.", "bad");
            return false;
        }

        public void Execute(UIApplication app)
        {
            try
            {
                while (queue.Count > 0)
                {
                    Job job = queue[0];
                    queue.RemoveAt(0);
                    object result = null;
                    string error = null;
                    try
                    {
                        result = job.Work(app);
                    }
                    catch (SmRevit.PickCancelled)
                    {
                        error = Cancelled;
                    }
                    catch (Exception ex)
                    {
                        error = ex.ToString();
                        Debug("job \"" + job.Label + "\" failed:\n" + error);
                    }
                    if (job.Done != null)
                    {
                        try
                        {
                            job.Done(result, error);
                        }
                        catch (Exception ex)
                        {
                            Debug("callback for \"" + job.Label + "\" failed:\n" + ex);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug("runner crashed:\n" + ex);
            }
            SetBusy(false);
        }

        private void Watchdog()
        {
            // Revit has not run the request in 20 s (a command or dialog is open in Revit). Free the window rather than
            // leave it looking frozen; the job stays queued and runs when Revit is idle again.
            watchdog.Stop();
            if (Busy && queue.Count > 0)
            {
                SetBusy(false);
                Say("Revit has not picked up the request yet - finish or Esc out of what Revit is doing and it will run.", "warn");
                Debug("watchdog freed the window with " + queue.Count + " job(s) queued");
            }
        }

        private void SetBusy(bool on)
        {
            if (!on) watchdog.Stop();
            Busy = on;
            if (OnBusy != null)
            {
                try
                {
                    OnBusy(on);
                }
                catch (Exception)
                {
                }
            }
        }

        private void Say(string text, string kind)
        {
            if (OnStatus == null) return;
            try
            {
                OnStatus(text, kind);
            }
            catch (Exception)
            {
            }
        }

        private void Debug(string text)
        {
            if (OnDebug == null) return;
            try
            {
                OnDebug(text);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// The line a status bar shows for an error: the exception's own message (Python showed the last traceback line,
        /// "Type: message"; a .NET trace starts with it).
        /// </summary>
        public static string Headline(string error)
        {
            if (string.IsNullOrEmpty(error)) return "";
            string first = error.Trim();
            int nl = first.IndexOfAny(new[] { '\r', '\n' });
            if (nl >= 0) first = first.Substring(0, nl);
            int colon = first.IndexOf(": ", StringComparison.Ordinal);
            if (colon > 0 && first.Substring(0, colon).IndexOf(' ') < 0) first = first.Substring(colon + 2);
            return first.Trim();
        }
    }
}
