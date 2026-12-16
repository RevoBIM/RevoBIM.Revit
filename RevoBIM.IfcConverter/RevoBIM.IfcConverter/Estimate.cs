using System;
using System.Collections.Generic;
using System.Linq;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.IfcConverter
{
    /// <summary>
    /// How long one file has left. A conversion goes through seven phases. Two of them are counted element by element, so their speed is
    /// measured as they run; the rest are timed against what the same phase took for earlier files on this computer, by size.
    /// </summary>
    internal sealed class Estimate
    {
        private sealed class Phase
        {
            internal string Name;
            internal bool ByElement;
            /// <summary>Seconds for each MB or element, from the first two real conversions. Replaced by this computer's own.</summary>
            internal double Rate;
        }

        private static readonly Phase[] Phases =
        {
            new Phase { Name = I2rStatus.Geometry, Rate = 0.3 }, new Phase { Name = I2rStatus.Reading, Rate = 0.4 },
            new Phase { Name = I2rStatus.Creating, ByElement = true, Rate = 0.005 }, new Phase { Name = I2rStatus.Finishing, Rate = 0.35 },
            new Phase { Name = I2rStatus.Sorting, ByElement = true, Rate = 0.0006 }, new Phase { Name = I2rStatus.Saving, Rate = 0.05 },
            new Phase { Name = I2rStatus.Reviewing, ByElement = true, Rate = 0.001 },
        };

        /// <summary>Starting Revit, until it is ready for its first file.</summary>
        internal static double StartSeconds
        {
            get { return Settings.Number("speed.start", 45); }
            set { Settings.Set("speed.start", value); }
        }

        private readonly double megabytes;
        private readonly double[] spent = new double[Phases.Length];
        private int at;
        private bool wentBack;

        internal Estimate(double megabytes) { this.megabytes = megabytes; }

        private double Planned(int index, int elements)
        {
            Phase phase = Phases[index];
            // Not counted (.ifczip): the usual number for its size.
            double size = phase.ByElement ? (elements > 0 ? elements : megabytes * 80) : megabytes;
            return 1 + Settings.Number("speed." + phase.Name, phase.Rate) * size;
        }

        /// <summary>For a file not begun: seconds from start to finish.</summary>
        internal double Whole(int elements) { return Enumerable.Range(0, Phases.Length).Sum(index => Planned(index, elements)); }

        /// <summary>Seconds left, given where it has got to and the seconds since the last call.</summary>
        internal double Left(string phase, int seen, int made, int total, double seconds)
        {
            int now = Math.Max(0, Array.FindIndex(Phases, p => p.Name == phase));
            // Back at the start: a way of importing that failed, and the next one begun. Any other step back is only Revit making a few more.
            if (now == 0 && at > 0) { wentBack = true; Array.Clear(spent, 0, spent.Length); }
            at = now;
            spent[at] += seconds;

            double planned = Planned(at, total), left;
            int count = phase == I2rStatus.Creating ? made : phase == I2rStatus.Reading ? seen : 0;
            double done = total > 0 ? Math.Min(1, (double)count / total) : 0;
            if (done > 0)
            {
                // The speed so far counts for more the further along it is.
                double trust = Math.Min(1, done * 4), measured = spent[at] * (1 - done) / done;
                left = trust * measured + (1 - trust) * planned * (1 - done);
            }
            else
            {
                // Nothing to count: on time until 80 % of the plan, then ever slower, as it has taken longer than the plan.
                double part = spent[at] / planned;
                left = planned * (part < 0.8 ? 1 - part : 0.2 * Math.Exp(-(part - 0.8) / 0.2));
            }
            for (int index = at + 1; index < Phases.Length; index++) left += Planned(index, total);
            return left;
        }

        /// <summary>The file went through, so its times are what to expect next time. Half old, half new, after the first.</summary>
        internal void Learn(int elements)
        {
            if (wentBack || at != Phases.Length - 1 || megabytes < 5) return;
            for (int index = 0; index < Phases.Length; index++)
            {
                double size = Phases[index].ByElement ? elements : megabytes;
                if (size <= 0) continue;
                string key = "speed." + Phases[index].Name;
                double rate = Math.Max(0, spent[index] - 1) / size, old = Settings.Number(key, -1);
                Settings.Set(key, old < 0 ? rate : (old + rate) / 2);
            }
        }

        /// <summary>Where the time went, for the log.</summary>
        internal string Times() { return string.Join(", ", Phases.Select((phase, index) => phase.Name + " " + spent[index].ToString("0") + " s")); }
    }
}
