using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.Tools.FamilyCatalogue
{
    /// <summary>The one name FcIcons.cs needs from the Family Catalogue's FcCore.cs, which is not compiled in here.</summary>
    internal static class FcCore { public const string Hangers = "Hangers"; }
}

namespace RevoBIM.MarkupToRvt
{
    /// <summary>
    /// With nothing: the window on the last job. --job folder: from the Markup to RVT button in Revit; when the app is open already it shows
    /// that job. --selftest [report.txt]: the checks, with a stand-in for Revit. --snapshot png [light] [empty|systems|types|families]
    /// [turned]: a picture of the window with a made-up project.
    /// </summary>
    internal static partial class Program
    {
        private const string OneOnly = @"Local\RevoBIM.MarkupToRvt";

        [STAThread]
        private static int Main(string[] args)
        {
            Settings.App = "markup_to_rvt";
            Settings.Title = "Markup to RVT";
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Crashed(e.ExceptionObject as Exception);
            string first = args.Length > 0 ? args[0] : "";
            if (first == "--selftest") return SelfTest(args.Length > 1 ? args[1] : "");
            if (first == StandInFlag && args.Length > 1) return StandIn(args[1], args.Skip(2).ToArray());
            if (first == "--shots" && args.Length > 2) return ShotsOf(args[1], args[2]);
            if (first == "--snapshot" && args.Length > 1) return Snapshot(args[1], args.Skip(2).ToArray());

            string job = first == "--job" && args.Length > 1 ? args[1] : "";
            using (new Mutex(true, OneOnly, out bool only))
            {
                if (!only)
                {
                    // The window that is open takes it from here. Windows lets it come to the front only if this one, just started, says so.
                    foreach (Process other in Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName)) using (other) AllowSetForegroundWindow(other.Id);
                    MrFile.Whole(OpenPath, fresh => File.WriteAllText(fresh, job, new UTF8Encoding(false)));
                    return 0;
                }
                MrFile.Delete(OpenPath);
                new Application().Run(new MainWindow(job));
            }
            return 0;
        }

        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int process);

        /// <summary>What a second start leaves for the first: the job to show, or nothing for just coming to the front.</summary>
        internal static string OpenPath { get { return Path.Combine(Path.GetDirectoryName(MrJob.Root), "open.txt"); } }

        private static void Crashed(Exception error)
        {
            string path = Path.Combine(Path.GetDirectoryName(MrJob.Root), "crash.txt");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  RevoBIM Markup to RVT " + typeof(Program).Assembly.GetName().Version.ToString(3) + "\r\n" + error + "\r\n\r\n");
                if (Settings.Keep) MessageBox.Show("Markup to RVT has to close: " + (error?.Message ?? "an error") + "\n\nYour job is saved. The details are in " + path + ". Send that file to RevoBIM.", "RevoBIM Markup to RVT", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception) { }
        }
    }
}
