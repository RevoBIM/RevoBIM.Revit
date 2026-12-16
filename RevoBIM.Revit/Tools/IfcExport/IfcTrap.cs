using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace RevoBIM.Tools.IfcExport
{
    /// <summary>
    /// What went wrong inside Revit's IFC exporter. It catches its own errors and reports only "an unrecoverable error", so the errors
    /// are noted as they are thrown, before it catches them. Nothing is handled or changed here. Dispose it as soon as the export returns.
    /// </summary>
    internal sealed class IfcTrap : IDisposable
    {
        private const int Keep = 12;
        private const int StackLimit = 20000;

        private readonly int thread = Thread.CurrentThread.ManagedThreadId;
        private readonly Queue<(string Text, StackTrace Stack)> last = new Queue<(string, StackTrace)>();
        private bool inside;

        public IfcTrap() { AppDomain.CurrentDomain.FirstChanceException += OnThrown; }

        public int Count { get; private set; }

        public void Dispose() { AppDomain.CurrentDomain.FirstChanceException -= OnThrown; }

        private void OnThrown(object sender, FirstChanceExceptionEventArgs args)
        {
            if (inside || Thread.CurrentThread.ManagedThreadId != thread) return;
            inside = true;
            try
            {
                Count++;
                // A stack is cheap, not free: a model that throws on every element must not be slowed by it.
                StackTrace stack = Count <= StackLimit ? new StackTrace(1, false) : null;
                last.Enqueue((args.Exception.GetType().Name + ": " + args.Exception.Message, stack));
                if (last.Count > Keep) last.Dequeue();
            }
            catch (Exception) { }
            finally { inside = false; }
        }

        /// <summary>The error that most likely ended the export: the last one thrown outside the export of a single element, or "".</summary>
        public string Fatal()
        {
            var read = last.Select(e => (e.Text, Frames: Frames(e.Stack))).Where(e => e.Frames.Any(f => f.StartsWith("Revit.IFC.", StringComparison.Ordinal))).ToList();
            if (read.Count == 0) return "";
            int at = read.FindLastIndex(e => !e.Frames.Any(f => f.EndsWith(".ExportElement", StringComparison.Ordinal)));
            var pick = read[at >= 0 ? at : read.Count - 1];
            return pick.Text.Replace("\r", " ").Replace("\n", " ") + " (in " + pick.Frames.First(f => f.StartsWith("Revit.IFC.", StringComparison.Ordinal)) + ")";
        }

        /// <summary>For the debug log: the last errors, each with where it came from.</summary>
        public IEnumerable<string> Lines()
        {
            yield return string.Format(CultureInfo.InvariantCulture, "IFC errors inside Revit's exporter: {0} thrown, the last {1}:", Count, last.Count);
            foreach (var entry in last)
                yield return "  " + entry.Text.Replace("\r", " ").Replace("\n", " ") + " | " + string.Join(" < ", Frames(entry.Stack).Take(14));
        }

        private static List<string> Frames(StackTrace stack)
        {
            var names = new List<string>();
            foreach (StackFrame frame in stack?.GetFrames() ?? new StackFrame[0])
            {
                var method = frame?.GetMethod();
                if (method != null) names.Add((method.DeclaringType == null ? "" : method.DeclaringType.FullName + ".") + method.Name);
            }
            return names;
        }
    }
}
