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
using RevoBIM.IfcConverter;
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

        /// <summary>The setting: add-ins Revit has not loaded before are loaded without asking (Always Load) in a Revit that Night Shift starts.</summary>
        internal static bool AlwaysLoad
        {
            get { return Settings.Get("always_load", "1") != "0"; }
            set { Settings.Set("always_load", value ? "1" : "0"); }
        }

        /// <summary>
        /// What pressing Always Load does, done before Revit starts so it never asks: each add-in installed for that Revit, by its id,
        /// marked as allowed where Revit keeps that (HKCU\SOFTWARE\Autodesk\Revit\Autodesk Revit year\CodeSigning, a DWORD of 1).
        /// One Revit already knows, allowed or not, is left as it is. Gives the names of those it marked.
        /// </summary>
        internal static List<string> TrustAddins(string year, string key = null, IEnumerable<string> folders = null)
        {
            var marked = new List<string>();
            try
            {
                key = key ?? @"SOFTWARE\Autodesk\Revit\Autodesk Revit " + year + @"\CodeSigning";
                using (RegistryKey trust = Registry.CurrentUser.CreateSubKey(key))
                {
                    var known = new HashSet<string>(trust.GetValueNames(), StringComparer.OrdinalIgnoreCase);
                    foreach (KeyValuePair<string, string> addin in Addins(year, folders))
                    {
                        if (known.Contains(addin.Key)) continue;
                        trust.SetValue(addin.Key, 1, RegistryValueKind.DWord);
                        known.Add(addin.Key);
                        marked.Add(addin.Value);
                    }
                }
            }
            catch (Exception error) { marked.Add("(could not be done: " + error.Message + ")"); }
            return marked;
        }

        /// <summary>The add-ins installed for a Revit: id (lower case, as Revit keeps it) and name, from their .addin files.</summary>
        internal static List<KeyValuePair<string, string>> Addins(string year, IEnumerable<string> folders = null)
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), common = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            folders = folders ?? new[]
            {
                Path.Combine(roaming, @"Autodesk\Revit\Addins", year),
                Path.Combine(common, @"Autodesk\Revit\Addins", year),
                Path.Combine(roaming, @"Autodesk\ApplicationPlugins"),
                Path.Combine(common, @"Autodesk\ApplicationPlugins"),
            };
            var found = new List<KeyValuePair<string, string>>();
            foreach (string folder in folders)
            {
                if (!Directory.Exists(folder)) continue;
                bool bundles = folder.EndsWith("ApplicationPlugins", StringComparison.OrdinalIgnoreCase);
                IEnumerable<string> files;
                try { files = Directory.EnumerateFiles(folder, "*.addin", bundles ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).ToList(); }
                catch (Exception) { continue; }
                foreach (string file in files)
                {
                    try
                    {
                        foreach (System.Xml.Linq.XElement addin in System.Xml.Linq.XDocument.Load(file).Descendants().Where(element => element.Name.LocalName == "AddIn"))
                        {
                            string id = addin.Elements().FirstOrDefault(element => element.Name.LocalName == "AddInId" || element.Name.LocalName == "ClientId")?.Value.Trim().Trim('{', '}') ?? "";
                            if (!Guid.TryParse(id, out Guid guid)) continue;
                            string name = addin.Elements().FirstOrDefault(element => element.Name.LocalName == "Name")?.Value.Trim() ?? "";
                            if (found.All(one => one.Key != guid.ToString())) found.Add(new KeyValuePair<string, string>(guid.ToString(), (name.Length > 0 ? name : Path.GetFileNameWithoutExtension(file)) + " (" + Path.GetFileName(file) + ")"));
                        }
                    }
                    catch (Exception) { }
                }
            }
            return found;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int most);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint relation);

        /// <summary>The buttons pressed on a question while Revit loads, best first. Never Cancel or anything that throws work away.</summary>
        private static readonly string[] Harmless = { "OK", "Close", "Continue", "Skip", "Ignore", "Not now", "Later", "Remind me later", "No thanks", "Dismiss", "Got it" };
        private static readonly HashSet<string> Unanswered = new HashSet<string>();
        /// <summary>Titles of windows that show work going on, never answered.</summary>
        private static readonly string[] Busy = { "Open Model", "Opening", "Loading", "Downloading", "Uploading", "Progress", "Synchroniz", "Saving", "Upgrad", "Reload" };
        /// <summary>How each window looked on the last check, by process and window.</summary>
        private static readonly Dictionary<string, string> Looked = new Dictionary<string, string>();

        /// <summary>
        /// Questions on the screen of a Revit that Night Shift started, answered from outside it: what Revit asks before the RevoBIM
        /// add-in is there to answer, and what other add-ins show in windows of their own, which Revit's own event never sees.
        /// A question is a dialog of Revit's process (a Windows dialog, or a window that belongs to another of its windows), whatever its title.
        /// An add-in Revit has not loaded before is answered Always Load (when that setting is on); while Revit loads and opens the models,
        /// anything else gets a harmless button (Harmless). The Autodesk sign-in is never touched. Gives a line for the log for each one
        /// answered, and once for each that could not be.
        /// </summary>
        internal static List<string> AnswerQuestions(int process, bool loading, bool alwaysLoad)
        {
            var said = new List<string>();
            var dialogs = new List<IntPtr>();
            try
            {
                EnumWindows((window, extra) =>
                {
                    GetWindowThreadProcessId(window, out uint owner);
                    if (owner != process || !IsWindowVisible(window)) return true;
                    var kind = new StringBuilder(256);
                    GetClassName(window, kind, kind.Capacity);
                    if (kind.ToString() == "#32770" || GetWindow(window, 4) != IntPtr.Zero) dialogs.Add(window); // 4: GW_OWNER
                    return true;
                }, IntPtr.Zero);
                var seen = new Dictionary<string, string>();
                foreach (IntPtr handle in dialogs)
                {
                    AutomationElement window = AutomationElement.FromHandle(handle);
                    string title = (window.Current.Name ?? "").Trim();
                    if (title.IndexOf("sign in", StringComparison.OrdinalIgnoreCase) >= 0 || title.IndexOf("Autodesk ID", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    // Revit's own progress windows (Open Model, Synchronize, Loading...) are never questions: their Close stops the work
                    // and left Revit hung (18 Dec 2026, the Open Model window of a cloud model).
                    if (Busy.Any(word => title.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                    if (window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ProgressBar)) != null) continue;
                    var kind = new StringBuilder(256);
                    GetClassName(handle, kind, kind.Capacity);
                    bool plain = kind.ToString() == "#32770"; // a Windows dialog: a message box or a task dialog
                    // Not the window's own title-bar buttons: its X is Cancel.
                    List<AutomationElement> buttons = window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>()
                        .Where(button => TreeWalker.ControlViewWalker.GetParent(button)?.Current.ControlType != ControlType.TitleBar).ToList();
                    if (buttons.Count == 0) continue; // progress and splash windows: nothing to answer
                    string Name(AutomationElement button) { return (button.Current.Name ?? "").Replace("&", "").Trim(); }
                    string text = string.Join(" ", window.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)).Cast<AutomationElement>()
                        .Select(one => (one.Current.Name ?? "").Replace("\r", " ").Replace("\n", " ").Trim()).Where(one => one.Length > 0).Distinct());
                    string what = (title.Length > 0 ? title : "a question") + (text.Length > 0 ? ": " + (text.Length > 300 ? text.Substring(0, 300) + "..." : text) : "");
                    // A question waits: answered only once it has looked the same on two checks in a row. A window still at work changes.
                    string key = process + " " + handle;
                    string look = title + "|" + text + "|" + string.Join(",", buttons.Select(Name));
                    seen[key] = look;
                    if (!Looked.TryGetValue(key, out string before) || before != look) continue;
                    AutomationElement always = buttons.FirstOrDefault(button => Name(button).StartsWith("Always Load", StringComparison.OrdinalIgnoreCase));
                    AutomationElement chosen = null;
                    if (always != null) { if (alwaysLoad) chosen = always; }
                    else if (loading)
                        foreach (string wanted in Harmless)
                        {
                            if (wanted == "Close" && !plain) continue; // Close on a window of its own may stop what it is doing
                            chosen = buttons.FirstOrDefault(button => Name(button).StartsWith(wanted, StringComparison.OrdinalIgnoreCase) && button.Current.IsEnabled);
                            if (chosen != null) break;
                        }
                    if (chosen != null && chosen.TryGetCurrentPattern(InvokePattern.Pattern, out object press))
                    {
                        string label = Name(chosen);
                        ((InvokePattern)press).Invoke();
                        said.Add("pressed " + label.Split('\n')[0].Trim() + " on " + what);
                    }
                    else if (Unanswered.Add(process + " " + text))
                        said.Add("NOT ANSWERED (" + (always != null ? "loading new add-ins without asking is off in Settings" : loading ? "no harmless button: " + string.Join(", ", buttons.Select(Name)) : "Revit has loaded") + "): " + what);
                }
                foreach (string old in Looked.Keys.Where(one => one.StartsWith(process + " ")).ToList()) Looked.Remove(old);
                foreach (var one in seen) Looked[one.Key] = one.Value;
            }
            catch (Exception) { }
            return said;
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
