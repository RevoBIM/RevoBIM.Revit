using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using RevoBIM.Redline.Core;

namespace RevoBIM.Redline.UI
{
    /// <summary>What Windows is told about Redline, for this person only: that it opens PDFs, and that snipping starts when they sign in. Windows itself keeps the choice of which program opens PDFs, so that can only be asked for.</summary>
    static class WindowsLinks
    {
        const string Kind = "RevoBIM.Redline.pdf", Classes = @"Software\Classes\", About = @"Software\RevoBIM\Redline\Capabilities", Apps = @"Software\RegisteredApplications", Start = @"Software\Microsoft\Windows\CurrentVersion\Run", StartName = "RevoBIM Redline snipping";
        static string Exe => Environment.ProcessPath!;

        /// <param name="root">The current user's part of the registry. The bench gives a key of its own.</param>
        public static void Register(RegistryKey root, string exe)
        {
            void Put(string key, string name, string value) { using var k = root.CreateSubKey(key); k.SetValue(name, value); }
            Put(Classes + Kind, "", "PDF drawing"); Put(Classes + Kind + @"\DefaultIcon", "", $"\"{exe}\",0"); Put(Classes + Kind + @"\shell\open\command", "", $"\"{exe}\" \"%1\"");
            Put(Classes + @".pdf\OpenWithProgids", Kind, ""); Put(Classes + @"Applications\Redline.exe", "FriendlyAppName", AppInfo.Name); Put(Classes + @"Applications\Redline.exe\shell\open\command", "", $"\"{exe}\" \"%1\""); Put(Classes + @"Applications\Redline.exe\SupportedTypes", ".pdf", "");
            Put(About, "ApplicationName", AppInfo.Name); Put(About, "ApplicationDescription", "Look through PDF drawings, mark them up and print to scale"); Put(About, "ApplicationIcon", $"\"{exe}\",0"); Put(About + @"\FileAssociations", ".pdf", Kind); Put(Apps, AppInfo.Name, About);
        }

        /// <summary>Takes out what Register put in, and nothing else.</summary>
        public static void Unregister(RegistryKey root)
        {
            foreach (var key in new[] { Classes + Kind, Classes + @"Applications\Redline.exe", @"Software\RevoBIM\Redline" }) root.DeleteSubKeyTree(key, false);
            using (var k = root.OpenSubKey(Classes + @".pdf\OpenWithProgids", true)) k?.DeleteValue(Kind, false); using (var k = root.OpenSubKey(Apps, true)) k?.DeleteValue(AppInfo.Name, false);
        }

        public static void AtSignIn(RegistryKey root, string exe, bool on) { using var k = root.CreateSubKey(Start); if (on) k.SetValue(StartName, $"\"{exe}\" --snip"); else k.DeleteValue(StartName, false); }

        public static void Register() { Register(Registry.CurrentUser, Exe); SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); }
        public static void Unregister() { Unregister(Registry.CurrentUser); SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); }
        public static void AtSignIn(bool on) => AtSignIn(Registry.CurrentUser, Exe, on);

        /// <summary>True when a PDF double-clicked in Windows opens in Redline.</summary>
        public static bool OpensPdfs { get { var n = 260; var s = new StringBuilder(n); return AssocQueryString(0, 20, ".pdf", null, s, ref n) == 0 && s.ToString() == Kind; } }

        /// <summary>Opens Redline's own page in Windows Settings, where the person makes it the one for PDFs.</summary>
        public static void Choose() { Register(); Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=" + Uri.EscapeDataString(AppInfo.Name)) { UseShellExecute = true })?.Dispose(); }

        [DllImport("shell32.dll")] static extern void SHChangeNotify(int what, int flags, IntPtr a, IntPtr b);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int AssocQueryString(int flags, int what, string type, string? extra, StringBuilder to, ref int length);
    }
}
