using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace RevoBIM.IfcConverter
{
    /// <summary>Getting the most out of the computer for the Revit doing the work, and how much memory it has to spare.</summary>
    internal static class Power
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Throttling { internal uint Version, ControlMask, StateMask; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Memory
        {
            internal uint Length, Load;
            internal ulong TotalPhysical, FreePhysical, TotalPageFile, FreePageFile, TotalVirtual, FreeVirtual, FreeExtended;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessInformation(IntPtr process, int what, ref Throttling value, uint size);
        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref Memory memory);

        private const uint Continuous = 0x80000000, SystemRequired = 1;

        /// <summary>First in line for the processor, and never slowed by Windows for being minimised. Returns what was done, for the log.</summary>
        internal static string Full(Process process)
        {
            string said = "";
            try
            {
                process.PriorityClass = ProcessPriorityClass.High;
                said = "high priority";
            }
            catch (Exception error) { said = "priority not raised: " + error.Message; }
            try
            {
                // ProcessPowerThrottling, execution speed: taken over from Windows, and off.
                var off = new Throttling { Version = 1, ControlMask = 1, StateMask = 0 };
                said += SetProcessInformation(process.Handle, 4, ref off, (uint)Marshal.SizeOf(off)) ? ", not throttled" : ", throttling left to Windows";
            }
            catch (Exception) { said += ", throttling left to Windows"; }
            return said;
        }

        /// <summary>Keeps the computer from sleeping, for as long as the calling thread lives or until it is let go.</summary>
        internal static void Awake(bool on) { SetThreadExecutionState(on ? Continuous | SystemRequired : Continuous); }

        /// <summary>Memory free now, in GB, or 0 when Windows will not say.</summary>
        internal static double FreeMemory()
        {
            var memory = new Memory { Length = (uint)Marshal.SizeOf(typeof(Memory)) };
            return GlobalMemoryStatusEx(ref memory) ? memory.FreePhysical / 1073741824.0 : 0;
        }

        /// <summary>GB that Revit is likely to want for an IFC of this size: 81 MB peaked at 4.2 GB and 158 MB at 6.</summary>
        internal static double MemoryFor(double megabytes) { return 2.5 + megabytes * 0.023; }
    }
}
