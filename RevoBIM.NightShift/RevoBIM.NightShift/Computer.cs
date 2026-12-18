using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Microsoft.Win32;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    /// <summary>A Revit on this computer, and whether its RevoBIM add-in knows Night Shift.</summary>
    internal sealed class RevitInstall
    {
        internal string Year = "", Exe = "";
        /// <summary>Why it cannot be used, or "".</summary>
        internal string Problem = "";
        /// <summary>Of its RevoBIM add-in, or null when there is none to read.</summary>
        internal Version Addin;

        /// <summary>Why a wake-up cannot use it, or "".</summary>
        internal string ProblemFor(NsShift shift)
        {
            if (Problem.Length > 0) return Problem;
            Version needs = shift.NeedsAddin;
            return Addin != null && Addin < needs ? "RevoBIM add-in " + Addin + " is too old for " + (shift.Worksets == NsShift.Filter ? "worksets by name" : shift.KeepsOpen ? "a wake-up" : "Night Shift") + ": install " + needs + " or later" : "";
        }

        public override string ToString() { return "Revit " + Year + (Problem.Length > 0 ? "  (" + Problem + ")" : ""); }

        internal static List<RevitInstall> Find()
        {
            var found = new List<RevitInstall>();
            for (int number = 2023; number <= 2027; number++)
            {
                string year = number.ToString(CultureInfo.InvariantCulture), exe = Where(year);
                if (exe.Length > 0) found.Add(new RevitInstall { Year = year, Exe = exe, Problem = Check(year), Addin = AddinVersion(year) });
            }
            return found;
        }

        private static string Where(string year)
        {
            var folders = new List<string>();
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Autodesk\Revit\" + year))
                    if (key != null)
                        foreach (string name in key.GetSubKeyNames())
                            using (RegistryKey product = key.OpenSubKey(name))
                                if (product != null && product.GetValue("InstallationLocation") is string folder) folders.Add(folder);
            }
            catch (Exception) { }
            folders.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk", "Revit " + year));
            return folders.Select(folder => Path.Combine(folder, "Revit.exe")).FirstOrDefault(File.Exists) ?? "";
        }

        private static Version AddinVersion(string year)
        {
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", year, "RevoBIM.Revit.dll"));
                return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
            }
            catch (Exception) { return null; }
        }

        private static string Check(string year)
        {
            string data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), dll = Path.Combine(data, "RevoBIM", year, "RevoBIM.Revit.dll");
            if (!File.Exists(dll) || !File.Exists(Path.Combine(data, "Autodesk", "Revit", "Addins", year, "RevoBIM.addin"))) return "RevoBIM add-in not installed";
            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(dll);
                var version = new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart);
                return version < Ns.FirstAddin ? "RevoBIM add-in " + version + " is too old" : "";
            }
            catch (Exception) { return "RevoBIM add-in could not be read"; }
        }

        /// <summary>The year a model was saved in, or 0 when it is not near either end of the file. Every RVT says "Format: 2024" in plain text.</summary>
        internal static int SavedIn(string rvt)
        {
            const string mark = "F\0o\0r\0m\0a\0t\0:\0 \0";
            const int part = 1 << 24;
            try
            {
                using (var stream = new FileStream(rvt, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    foreach (long from in new[] { 0L, Math.Max(0, stream.Length - part) })
                    {
                        stream.Position = from;
                        var buffer = new byte[(int)Math.Min(part, stream.Length)];
                        int read = 0, got;
                        while (read < buffer.Length && (got = stream.Read(buffer, read, buffer.Length - read)) > 0) read += got;
                        string text = Encoding.GetEncoding(28591).GetString(buffer, 0, read);
                        for (int at = text.IndexOf(mark, StringComparison.Ordinal); at >= 0; at = text.IndexOf(mark, at + 1, StringComparison.Ordinal))
                            if (at + mark.Length + 8 <= text.Length && int.TryParse(text.Substring(at + mark.Length, 8).Replace("\0", ""), NumberStyles.None, CultureInfo.InvariantCulture, out int year) && year > 2000 && year < 2100) return year;
                    }
            }
            catch (Exception) { }
            return 0;
        }
    }

    /// <summary>What Night Shift needs to know of, and ask from, Windows.</summary>
    internal static class Computer
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct LastInput { internal uint Size, Time; }
        private delegate bool EachWindow(IntPtr window, IntPtr extra);

        [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput info);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EachWindow each, IntPtr extra);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int most);
        [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, IntPtr scheme, ref Guid group, ref Guid setting, out uint value);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);

        /// <summary>How long since the mouse or keyboard was last touched.</summary>
        internal static TimeSpan Idle()
        {
            var info = new LastInput { Size = (uint)Marshal.SizeOf(typeof(LastInput)) };
            return GetLastInputInfo(ref info) ? TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time)) : TimeSpan.MaxValue;
        }

        /// <summary>The titles a process has on the screen: what a stuck Revit is asking.</summary>
        internal static List<string> Windows(int process)
        {
            var titles = new List<string>();
            try
            {
                EnumWindows((window, extra) =>
                {
                    GetWindowThreadProcessId(window, out uint owner);
                    var text = new StringBuilder(300);
                    if (owner == process && IsWindowVisible(window) && GetWindowText(window, text, text.Capacity) > 0) titles.Add(text.ToString());
                    return true;
                }, IntPtr.Zero);
            }
            catch (Exception) { }
            return titles;
        }

        /// <summary>
        /// Revit's question about an add-in it has not loaded before ("Security - Unsigned Add-In", or a publisher it does not know),
        /// answered Always Load, so a Revit that Night Shift started does not wait on it. Only in that Revit, and only that question.
        /// Gives what the question said, for the log, or null when there was none.
        /// </summary>
        internal static string AllowAddin(int process)
        {
            try
            {
                if (!Windows(process).Any(title => title.StartsWith("Security", StringComparison.OrdinalIgnoreCase))) return null;
                var mine = new PropertyCondition(AutomationElement.ProcessIdProperty, process);
                foreach (AutomationElement window in AutomationElement.RootElement.FindAll(TreeScope.Children, mine))
                {
                    string title = window.Current.Name ?? "";
                    if (!title.StartsWith("Security", StringComparison.OrdinalIgnoreCase)) continue;
                    AutomationElement always = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>()
                        .FirstOrDefault(button => (button.Current.Name ?? "").TrimStart().StartsWith("Always Load", StringComparison.OrdinalIgnoreCase));
                    if (always == null || !always.TryGetCurrentPattern(InvokePattern.Pattern, out object press)) continue;
                    string said = string.Join(" ", window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>()
                        .Select(text => (text.Current.Name ?? "").Replace("\r", " ").Replace("\n", " ").Trim()).Where(text => text.Length > 0).Distinct());
                    ((InvokePattern)press).Invoke();
                    return title + (said.Length > 0 ? ": " + (said.Length > 400 ? said.Substring(0, 400) + "..." : said) : "");
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>False when Windows is set not to let a task wake the computer on mains power.</summary>
        internal static bool MayWake()
        {
            try
            {
                if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr scheme) != 0) return true;
                var sleep = new Guid("238C9FA8-0AAD-41ED-83F4-97BE242C8F20");
                var timers = new Guid("BD3B718A-0680-4D9D-8AB2-E1D2B4AC806D");
                uint failed = PowerReadACValueIndex(IntPtr.Zero, scheme, ref sleep, ref timers, out uint value);
                LocalFree(scheme);
                return failed != 0 || value == 1; // 0 is never, 2 is Windows' own important ones only
            }
            catch (Exception) { return true; }
        }

        internal static bool AnyRevit()
        {
            Process[] all = Process.GetProcessesByName("Revit");
            foreach (Process one in all) one.Dispose();
            return all.Length > 0;
        }

        /// <summary>Asks Windows to shut down. Not forced, so a program with work that is not saved holds it up.</summary>
        internal static void ShutDown() { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), "/s /t 0") { UseShellExecute = false, CreateNoWindow = true }); }

        internal static void Sleep() { System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false); }

        internal static void Open(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception) { }
        }
    }
}
