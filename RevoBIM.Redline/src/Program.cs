using System;
using System.IO;
using System.Windows;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.UI;

namespace RevoBIM.Redline
{
    static class Program
    {
        /// <summary>For the installer and for the snipping helper. None of these opens the window.</summary>
        static void Told(string[] args)
        {
            try
            {
                var settings = new Settings(Path.Combine(AppInfo.Home, "redline.txt")); Log.On = settings["debug"] == "1";
                switch (args[0])
                {
                    case "--snip": Snipper.Run(settings, args.Length > 1 && args[1] == "now"); break;
                    case "--snip-stop": Snipper.Stop(); break;
                    case "--snip-on" or "--snip-off": var on = args[0] == "--snip-on"; settings["snip"] = on ? "1" : "0"; settings.Save(); WindowsLinks.AtSignIn(on); Snipper.Follow(settings); break;
                    case "--register": WindowsLinks.Register(); break;
                    case "--unregister": Snipper.Stop(); WindowsLinks.AtSignIn(false); WindowsLinks.Unregister(); break;
                }
            }
            catch (Exception ex) { Log.Error(args[0], ex); Environment.ExitCode = 1; }
        }

        /// <summary>Any files named on the command line are opened.</summary>
        [STAThread]
        static void Main(string[] args)
        {
            if (args is [{ } first, ..] && first.StartsWith("--")) { Told(args); return; }
            if (OneWindow.Pass(args)) return;
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            try
            {
                var settings = new Settings(Path.Combine(AppInfo.Home, "redline.txt")); Log.On = settings["debug"] == "1"; Log.Start();
                Theme.Start(settings["theme"]); var main = new MainWindow(settings);
                app.DispatcherUnhandledException += (s, e) => { Log.Error("unhandled", e.Exception); main.Say("Something went wrong: " + e.Exception.Message, true); e.Handled = true; };
                main.W.Loaded += (s, e) => { System.Threading.Tasks.Task.Run(() => Snipper.Follow(settings)); _ = main.Open(args); OneWindow.Listen(files => main.W.Dispatcher.BeginInvoke(() => { main.Front(); _ = main.Open(files); })); };
                app.Run(main.W);
            }
            catch (Exception ex)
            {
                Log.Error("start up", ex);
                MessageBox.Show(AppInfo.Name + " could not start: " + ex.Message + "\n\nDetails are in " + Log.FilePath, AppInfo.Name);
            }
        }
    }
}
