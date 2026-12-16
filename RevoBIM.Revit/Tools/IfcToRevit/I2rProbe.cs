using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>
    /// How far Revit's IFC importer has got. It has no progress event, but its log keeps running totals (entities read by class, elements
    /// to make, elements made). Revit's own thread is busy importing, so they are looked at from another one, once a second: plain
    /// numbers only, never the Revit API. Where an importer has no such totals, nothing is reported.
    /// </summary>
    internal sealed class I2rProbe : IDisposable
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private readonly int total;
        private readonly Action<string, int, int> told;
        private readonly Timer timer;
        // The log of the import before this one stays in place until this one begins.
        private readonly object before;
        private List<object> classes;
        private int same;
        private bool looking;

        /// <param name="total">How many elements the file holds, 0 when not known.</param>
        /// <param name="told">phase, elements read, elements made. Called on a thread of its own.</param>
        internal I2rProbe(int total, Action<string, int, int> told)
        {
            this.total = total;
            this.told = told;
            try { before = Log(); }
            catch (Exception) { }
            timer = new Timer(_ => Look(), null, 1000, 1000);
        }

        private static object Log()
        {
            Assembly library = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Revit.IFC.Import");
            return library?.GetType("Revit.IFC.Import.Importer")?.GetProperty("TheLog", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
        }

        private void Look()
        {
            if (looking) return;
            looking = true;
            try
            {
                object log = Log();
                if (log == null || ReferenceEquals(log, before)) return;
                int toMake = Number(log, "m_TotalElementCount"), made = Number(log, "m_TotalCreatedElements");
                int read = Read(log);
                string phase = made > 0 ? I2rStatus.Creating : read > 0 ? I2rStatus.Reading : I2rStatus.Geometry;
                // Everything made and nothing more happening: Revit is regenerating and saving.
                same = made > 0 && made >= toMake ? same + 1 : 0;
                if (same >= 3) phase = I2rStatus.Finishing;
                // The importer's own total also counts types, so the share done is what carries over to the file's count.
                int shown = toMake > 0 && total > 0 ? (int)Math.Min(total, (long)total * made / toMake) : made;
                told(phase, total > 0 ? Math.Min(total, read) : read, shown);
            }
            catch (Exception) { /* caught part way through a change: there is another look in a second */ }
            finally { looking = false; }
        }

        private static int Number(object log, string field)
        {
            return log.GetType().GetField(field, Any)?.GetValue(log) is int value ? value : 0;
        }

        private int Read(object log)
        {
            // Asked for class by class: going through the table would fail whenever the importer adds to it.
            if (!(log.GetType().GetField("m_ProcessedEntities", Any)?.GetValue(log) is IDictionary table)) return 0;
            if (classes == null)
            {
                Type key = table.GetType().GetGenericArguments()[0];
                classes = Enum.GetValues(key).Cast<object>().Where(value => I2rMap.IsProduct(value.ToString())).Distinct().ToList();
            }
            int read = 0;
            foreach (object one in classes)
                if (table[one] is int count) read += count;
            return read;
        }

        public void Dispose() { timer.Dispose(); }
    }
}
