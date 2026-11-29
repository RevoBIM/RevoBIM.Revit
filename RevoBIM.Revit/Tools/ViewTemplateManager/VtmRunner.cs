using System;
using System.Collections.Generic;
using System.Windows.Threading;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.ViewTemplateManager
{
    /// <summary>
    /// Revit work from the modeless window (port of vtm_runner.py). Every read and write goes out through one
    /// ExternalEvent and runs when Revit is next idle. Never wait on the event (it runs on the window's own thread);
    /// Raise() answering Pending is not a failure; a refused raise drops only its own job; a 20 s watchdog frees the
    /// window and drops what Revit never ran, so it cannot run later behind the user's back.
    /// </summary>
    public sealed class VtmRunner : IExternalEventHandler
    {
        public const int WatchdogSeconds = 20;
        public const string NotRun = "Revit did not run the request. Finish what you are doing in Revit (an edit mode, an open dialog) and try again.";

        /// <summary>work runs in Revit's API context and returns a result; done(result, error) runs straight after on the UI thread.</summary>
        public sealed class Job
        {
            public readonly string Name;
            public readonly Func<UIApplication, object> Work;
            public readonly Action<object, string> Done;

            public Job(string name, Func<UIApplication, object> work, Action<object, string> done)
            {
                Name = name;
                Work = work;
                Done = done;
            }
        }

        private readonly ExternalEvent externalEvent;
        private readonly DispatcherTimer watchdog;
        private List<Job> queue = new List<Job>();
        public bool Busy;
        public Action<bool> OnBusy;
        public Action<string, string> OnError;

        public VtmRunner()
        {
            externalEvent = ExternalEvent.Create(this);
            watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(WatchdogSeconds) };
            watchdog.Tick += OnWatchdog;
        }

        public void Execute(UIApplication app)
        {
            StopWatchdog();
            List<Job> jobs = queue;
            queue = new List<Job>();
            foreach (Job job in jobs) Run(job, app);
            SetBusy(false);
        }

        public string GetName()
        {
            return "RevoBIM View Template Manager";
        }

        /// <summary>Queue a job. False when it was not queued: one is already waiting, or Revit refused the request.</summary>
        public bool Submit(Job job)
        {
            if (Busy) return false;
            queue.Add(job);
            ExternalEventRequest result;
            try
            {
                result = externalEvent.Raise();
            }
            catch (Exception)
            {
                result = ExternalEventRequest.Denied;
            }
            VtmSettings.Log("job: " + job.Name + " raised -> " + result);
            if (result != ExternalEventRequest.Accepted && result != ExternalEventRequest.Pending)
            {
                queue.Remove(job);
                return false;
            }
            SetBusy(true);
            try
            {
                watchdog.Start();
            }
            catch (Exception)
            {
            }
            return true;
        }

        private void Run(Job job, UIApplication app)
        {
            object result = null;
            string error = null;
            DateTime t0 = DateTime.Now;
            try
            {
                result = job.Work(app);
            }
            catch (Exception err)
            {
                error = err.ToString();
            }
            VtmSettings.Log("job: " + job.Name + " ran in " + (int)(DateTime.Now - t0).TotalMilliseconds + " ms" + (error != null ? " - FAILED: " + error : ""));
            try
            {
                job.Done(result, error);
            }
            catch (Exception err)
            {
                // never swallowed: a table left half-built behind "Working in Revit..." with nothing said is worse than a report
                VtmSettings.Log("job: " + job.Name + " done() failed - " + err);
                if (OnError != null)
                {
                    try
                    {
                        OnError(job.Name, err.ToString());
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        private void OnWatchdog(object sender, EventArgs args)
        {
            StopWatchdog();
            List<Job> jobs = queue;
            queue = new List<Job>();
            foreach (Job job in jobs)
            {
                VtmSettings.Log("job: " + job.Name + " never ran - watchdog dropped it");
                try
                {
                    job.Done(null, NotRun);
                }
                catch (Exception)
                {
                }
            }
            SetBusy(false);
        }

        private void StopWatchdog()
        {
            try
            {
                watchdog.Stop();
            }
            catch (Exception)
            {
            }
        }

        private void SetBusy(bool busy)
        {
            Busy = busy;
            if (OnBusy != null)
            {
                try
                {
                    OnBusy(busy);
                }
                catch (Exception)
                {
                }
            }
        }

        /// <summary>The window has closed: anything still queued is dropped.</summary>
        public void Shut()
        {
            StopWatchdog();
            queue = new List<Job>();
            OnBusy = null;
            OnError = null;
            Busy = false;
        }
    }
}
