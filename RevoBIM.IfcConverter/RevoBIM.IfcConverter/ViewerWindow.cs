using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace RevoBIM.IfcConverter
{
    /// <summary>
    /// A window with a model in 3D. The app's page in Viewer\ does the drawing (web-ifc reads the shapes of an IFC, Revit has written those of an
    /// RVT, three.js draws them), in the WebView2 that comes with Windows; everything it shows is on this computer. Shared with the Revit Viewer.
    /// </summary>
    internal abstract class ViewerWindow : Window
    {
        private const string Page = "https://viewer.example/", Model = "https://model.example/";
        private readonly WebView2 view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x2D, 0x34, 0x40) };
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private bool begun, ready;
        /// <summary>A bar over the model, when anything is put in it.</summary>
        protected readonly StackPanel Strip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 8, 10, 8) };

        protected ViewerWindow(string title, string heading, bool main = false)
        {
            Title = title;
            Width = 1440;
            Height = 880;
            MinWidth = 900;
            MinHeight = 560;
            WindowStartupLocation = main ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;
            var whole = new DockPanel();
            DockPanel.SetDock(Strip, Dock.Top);
            whole.Children.Add(Strip);
            whole.Children.Add(view);
            // The page takes the mouse from the window, so a rim is left for sizing it by.
            Content = new Border { Padding = new Thickness(5, 0, 5, 5), Child = whole };
            Shell.Dress(this, heading, main, true);
            Shell.Painted += Theme;
            Closed += (s, e) => { Shell.Painted -= Theme; view.Dispose(); };
            Loaded += async (s, e) =>
            {
                if (Strip.Children.Count == 0) Strip.Visibility = Visibility.Collapsed;
                string trouble = await Begin();
                if (trouble.Length == 0 || !IsLoaded) return;
                Prompt.Ask(this, "The 3D viewer could not start.", trouble, "Close");
                Close();
            };
        }

        private static string Folder { get { return Path.Combine(Path.GetDirectoryName(typeof(ViewerWindow).Assembly.Location), "Viewer"); } }

        /// <summary>The file the page is to draw, or "" for none.</summary>
        protected virtual string Source { get { return ""; } }
        /// <summary>The model's name, for showing.</summary>
        protected virtual string Caption { get { return ""; } }
        /// <summary>The folder the page may read models from, or "".</summary>
        protected virtual string Models { get { return Source.Length > 0 ? Path.GetDirectoryName(Source) : ""; } }
        /// <summary>What is safe when the page runs out of memory.</summary>
        protected virtual string Unharmed { get { return "Your matches are not affected."; } }
        /// <summary>For the browser the page runs in, beside the graphics card switches every viewer has (Gpu).</summary>
        protected virtual string Switches { get { return ""; } }

        /// <summary>
        /// The page draws on the graphics card, on every machine: the high-performance one where a laptop has two (as Windows' "High performance"
        /// graphics setting does), rasterising and uploading on the card, and drivers Chromium would otherwise refuse are tried too. Where the
        /// graphics process failed twice, the next start keeps to Chromium's own list of safe drivers (and its own drawing with the processor,
        /// SwiftShader or WARP, where none is), so a bad driver never leaves the viewer black. Chromium's processes (page, graphics, workers)
        /// already spread over the processor's cores.
        /// </summary>
        private static string Gpu
        {
            get
            {
                string safe = "--force_high_performance_gpu --enable-gpu-rasterization --enable-zero-copy";
                return File.Exists(SafeMark) ? safe : safe + " --ignore-gpu-blocklist";
            }
        }

        /// <summary>There: the graphics process failed with all drivers allowed, so only Chromium's safe ones are used. Taken away after 14 days.</summary>
        private static string SafeMark { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", Settings.App + "_gpu_safe.txt"); } }

        private static void CheckSafeMark()
        {
            try { if (File.Exists(SafeMark) && (DateTime.Now - File.GetLastWriteTime(SafeMark)).TotalDays > 14) File.Delete(SafeMark); }
            catch (Exception) { }
        }

        private int gpuFailures;
        /// <summary>Before the page is opened.</summary>
        protected virtual void Attach(CoreWebView2 core) { }
        /// <summary>The page is up and has been told what to draw.</summary>
        protected abstract void Begun();
        protected abstract void Hear(string type, Dictionary<string, object> message);

        private async Task<string> Begin()
        {
            try
            {
                if (!File.Exists(Path.Combine(Folder, "index.html"))) return "Its files are missing. Install the RevoBIM " + Settings.Title + " again.";
                string data = Settings.Keep ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", Settings.App == "ifc_converter" ? "IfcViewer" : "RevitViewer")
                    : Path.Combine(Path.GetTempPath(), "revobim_" + Settings.App + "_page");
                CheckSafeMark();
                CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, data, new CoreWebView2EnvironmentOptions((Gpu + " " + Switches).Trim()));
                await view.EnsureCoreWebView2Async(environment);
                CoreWebView2 core = view.CoreWebView2;
                core.Settings.AreDevToolsEnabled = core.Settings.AreDefaultContextMenusEnabled = core.Settings.IsStatusBarEnabled = core.Settings.IsZoomControlEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = core.Settings.IsGeneralAutofillEnabled = false;
                core.SetVirtualHostNameToFolderMapping("viewer.example", Folder, CoreWebView2HostResourceAccessKind.Allow);
                // Nothing but the viewer's own page is ever shown.
                core.NavigationStarting += (s, e) => { if (!e.Uri.StartsWith(Page, StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
                core.NewWindowRequested += (s, e) => e.Handled = true;
                core.PermissionRequested += (s, e) => e.State = CoreWebView2PermissionState.Deny;
                core.WebMessageReceived += (s, e) =>
                {
                    try
                    {
                        var message = json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson);
                        // Files dropped on the page: only the app is told where they are.
                        if (e.AdditionalObjects != null && e.AdditionalObjects.Count > 0) message["files"] = e.AdditionalObjects.OfType<CoreWebView2File>().Select(file => file.Path).ToArray();
                        Got(message);
                    }
                    catch (Exception error) { Trace.WriteLine(error); }
                };
                core.ProcessFailed += (s, e) =>
                {
                    if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.GpuProcessExited)
                    {
                        // Chromium starts the graphics process again by itself. Twice failed: next time, only the drivers it knows to be safe.
                        Trace.WriteLine("RevoBIM viewer: the graphics process stopped (" + e.Reason + ", exit " + e.ExitCode + ")");
                        if (++gpuFailures >= 2 && !File.Exists(SafeMark))
                            try { Directory.CreateDirectory(Path.GetDirectoryName(SafeMark)); File.WriteAllText(SafeMark, DateTime.Now.ToString("s") + " the graphics process stopped twice: " + e.Reason); } catch (Exception) { }
                        return;
                    }
                    if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited) return;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Prompt.Ask(this, "The 3D viewer ran out of memory.", "This is too much for it. " + Unharmed, "Close");
                        Close();
                    }));
                };
                Attach(core);
                begun = true;
                Restart();
                return "";
            }
            catch (WebView2RuntimeNotFoundException) { return "It needs Microsoft Edge WebView2, which comes with Windows 11 and can be had free from Microsoft for Windows 10."; }
            catch (ObjectDisposedException) { return ""; }
            catch (Exception error) { return error.Message; }
        }

        // ============================================================ to the page

        protected string Address(string file) { return Model + Uri.EscapeDataString(Path.GetFileName(file)); }

        protected void Send(object message) { if (ready) view.CoreWebView2.PostWebMessageAsJson(json.Serialize(message)); }

        private void Theme() { Send(new { type = "theme", light = Shell.IsLight }); }

        /// <summary>A page keeps to the folders it began with, so another model is a page of its own. That gives the last one's memory back too.</summary>
        protected void Restart()
        {
            if (!begun) return;
            ready = false;
            if (Models.Length > 0) view.CoreWebView2.SetVirtualHostNameToFolderMapping("model.example", Models, CoreWebView2HostResourceAccessKind.Allow);
            view.CoreWebView2.Navigate(Page + "index.html");
        }

        private void Got(Dictionary<string, object> message)
        {
            string type = message["type"] as string;
            if (type != "ready") { Hear(type, message); return; }
            ready = true;
            Theme();
            if (Source.Length > 0) Send(new { type = "load", url = Address(Source), name = Caption });
            Begun();
        }

        // ============================================================ for the app's own checks

        /// <summary>What a line of script comes to, once the model is up. The script gives text or a number.</summary>
        internal async Task<string> Try(string script) { return await view.CoreWebView2.ExecuteScriptAsync(script); }

        internal async Task<string> Await(TimeSpan limit)
        {
            Stopwatch clock = Stopwatch.StartNew();
            while (clock.Elapsed < limit)
            {
                await Task.Delay(100);
                if (!ready) continue;
                string state = (await Try("document.body.dataset.ready || ''")).Trim('"');
                if (state.Length > 0) return state == "yes" ? "" : await Try("document.getElementById('waitText').textContent");
            }
            return "nothing after " + limit.TotalSeconds + " s";
        }

        internal async Task Picture(string path)
        {
            using (FileStream stream = File.Create(path)) await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
        }
    }
}
