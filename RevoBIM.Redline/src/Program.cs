using System;
using System.IO;
using System.Windows;
using RevoBIM.Redline.Core;
using RevoBIM.Redline.UI;

namespace RevoBIM.Redline
{
    static class Program
    {
        /// <summary>Any files named on the command line are opened.</summary>
        [STAThread]
        static void Main(string[] args)
        {
            if (OneWindow.Pass(args)) return;
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            try
            {
                var settings = new Settings(Path.Combine(AppInfo.Home, "redline.txt")); Log.On = settings["debug"] == "1"; Log.Start();
                Theme.Start(settings["theme"]); var main = new MainWindow(settings);
                app.DispatcherUnhandledException += (s, e) => { Log.Error("unhandled", e.Exception); main.Say("Something went wrong: " + e.Exception.Message, true); e.Handled = true; };
                main.W.Loaded += (s, e) => { _ = main.Open(args); OneWindow.Listen(files => main.W.Dispatcher.BeginInvoke(() => { main.Front(); _ = main.Open(files); })); };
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
