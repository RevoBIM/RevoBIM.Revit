using System;
using System.Collections.Generic;
using System.Windows.Threading;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.LevelManager
{
    /// <summary>
    /// The ExternalEvent runner every Revit read and write from the modeless window goes through (port of lvm_ops.py).
    /// Never wait on the event from the window that raised it: Revit raises it on the window's own thread. Jobs are queued,
    /// Raise() is called, and each result comes back through a callback posted onto the window's dispatcher. A Pending
    /// answer queues behind the earlier request. A 20 s watchdog frees the window but keeps the queue (a Pending request may
    /// still run); a job queued before the window closed never starts, unless it is housekeeping.
    /// </summary>
    public sealed class LvmRunner : IExternalEventHandler
    {
        public const int WatchdogSeconds = 20;

        private sealed class Job
        {
            public string Name;
            public Func<UIApplication, object> Work;
            public Action<object, string> Done;
            public bool Always;
        }

        public ExternalEvent Event;
        public Dispatcher Dispatcher;
        public bool Busy;
        public DateTime? BusySince;
        public Action<bool> OnBusy;
        public Action<string> Log = s => { };
        /// <summary>True while Execute is inside a job (a pick is running in Revit).</summary>
        public bool Running;
        /// <summary>False once the window has closed.</summary>
        public bool Alive = true;

        private readonly List<Job> jobs = new List<Job>();
        private DispatcherTimer timer;

        public string GetName()
        {
            return "RevoBIM Level Manager";
        }

        public void Execute(UIApplication uiapp)
        {
            Running = true;
            try
            {
                while (jobs.Count > 0)
                {
                    Job job = jobs[0];
                    jobs.RemoveAt(0);
                    if (!Alive && !job.Always)
                    {
                        // queued before the window closed - a pick must not start in Revit with no window to come back to
                        Log("job: skipped '" + job.Name + "': the window has closed");
                        continue;
                    }
                    Run(uiapp, job);
                }
            }
            finally
            {
                Running = false;
                SetBusy(false);
            }
        }

        private void Run(UIApplication uiapp, Job job)
        {
            object result = null;
            string error = null;
            DateTime t0 = DateTime.Now;
            try
            {
                result = job.Work(uiapp);
            }
            catch (Exception ex)
            {
                error = ex.ToString();
                Log("job: '" + job.Name + "' failed:\n" + error);
            }
            Log("job: '" + job.Name + "' ran in " + (int)(DateTime.Now - t0).TotalMilliseconds + " ms");
            Post(job, result, error);
        }

        private void Post(Job job, object result, string error)
        {
            if (job.Done == null) return;
            Action deliver = () =>
            {
                try
                {
                    job.Done(result, error);
                }
                catch (Exception ex)
                {
                    Log("job: '" + job.Name + "' callback failed:\n" + ex);
                }
            };
            if (Dispatcher != null)
            {
                try
                {
                    Dispatcher.BeginInvoke(deliver);
                    return;
                }
                catch (Exception)
                {
                }
            }
            deliver();
        }

        /// <summary>True when the job will run. always: run even after the window has closed (housekeeping).</summary>
        public bool Submit(string name, Func<UIApplication, object> work, Action<object, string> done, bool always = false)
        {
            if (!Alive && !always) return false;
            var job = new Job { Name = name, Work = work, Done = done, Always = always };
            jobs.Add(job);
            ExternalEventRequest status;
            try
            {
                status = Event.Raise();
            }
            catch (Exception ex)
            {
                Log("job: Raise() failed for '" + name + "': " + ex.Message);
                status = ExternalEventRequest.Denied;
            }
            if (status == ExternalEventRequest.Accepted || status == ExternalEventRequest.Pending)
            {
                SetBusy(true);
                return true;
            }
            jobs.Remove(job);
            Log("job: Raise() refused '" + name + "': " + status);
            return false;
        }

        private void SetBusy(bool value)
        {
            Busy = value;
            BusySince = value ? DateTime.Now : (DateTime?)null;
            if (OnBusy != null)
            {
                try
                {
                    OnBusy(value);
                }
                catch (Exception)
                {
                }
            }
            if (value) ArmWatchdog();
        }

        private void ArmWatchdog()
        {
            try
            {
                if (timer == null)
                {
                    timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    timer.Tick += OnTick;
                }
                timer.Start();
            }
            catch (Exception)
            {
            }
        }

        private void OnTick(object sender, EventArgs args)
        {
            if (!Busy)
            {
                timer.Stop();
                return;
            }
            if (BusySince == null || Running) return;
            double waited = (DateTime.Now - BusySince.Value).TotalSeconds;
            if (waited > WatchdogSeconds)
            {
                // free the window; the queue is kept - a Pending request may still run
                Log("job: watchdog freed the window after " + (int)waited + "s (" + jobs.Count + " queued)");
                SetBusy(false);
                timer.Stop();
            }
        }
    }
}
