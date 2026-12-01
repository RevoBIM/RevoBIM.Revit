using System;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RevoBIM.Helpers
{
    /// <summary>
    /// Runs an action once typing pauses, instead of on every key. Search boxes that rebuild a list,
    /// tree or grid use it so a fast typist does not rebuild the list once per letter. Each Poke
    /// restarts the wait; Flush runs a pending action at once; Stop drops it. UI thread only.
    /// An exception from the action is caught, so a timer tick can never take Revit down.
    /// </summary>
    public sealed class TypingDelay
    {
        /// <summary>The wait after the last key before the list is rebuilt.</summary>
        public const int DefaultMs = 180;

        private readonly Action action;
        private readonly DispatcherTimer timer;

        public TypingDelay(Action action, int ms = DefaultMs)
        {
            this.action = action ?? (() => { });
            timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, a) => Flush();
        }

        /// <summary>True while an action is waiting to run.</summary>
        public bool Pending { get { return timer.IsEnabled; } }

        /// <summary>Restart the wait.</summary>
        public void Poke()
        {
            timer.Stop();
            timer.Start();
        }

        /// <summary>Drop a waiting action.</summary>
        public void Stop()
        {
            timer.Stop();
        }

        /// <summary>Run a waiting action now (does nothing when none is waiting).</summary>
        public void Flush()
        {
            if (!timer.IsEnabled) return;
            timer.Stop();
            try { action(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("TypingDelay: " + ex); }
        }

        /// <summary>A TextChanged handler that waits for typing to pause, then runs the action.</summary>
        public static TextChangedEventHandler Text(Action action, int ms = DefaultMs)
        {
            var delay = new TypingDelay(action, ms);
            return (s, a) => delay.Poke();
        }

        /// <summary>
        /// Wraps an existing TextChanged handler so it runs once typing pauses, with the sender and
        /// arguments of the last key. The handler reads the box's text when it runs, so it sees all of it.
        /// </summary>
        public static TextChangedEventHandler Wrap(TextChangedEventHandler handler, int ms = DefaultMs)
        {
            if (handler == null) return (s, a) => { };
            object lastSender = null;
            TextChangedEventArgs lastArgs = null;
            var delay = new TypingDelay(() => handler(lastSender, lastArgs), ms);
            return (s, a) =>
            {
                lastSender = s;
                lastArgs = a;
                delay.Poke();
            };
        }
    }
}
