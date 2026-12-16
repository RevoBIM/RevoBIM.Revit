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
    /// A window with a model in 3D. The page in Viewer\ does the drawing (web-ifc reads the shapes of an IFC, Revit has written those of an RVT,
    /// three.js draws them), in the WebView2 that comes with Windows; everything it shows is on this computer. What the list beside the model says
    /// is the window's own.
    /// </summary>
    internal abstract class ViewerWindow : Window
    {
        private const string Page = "https://viewer.example/", Model = "https://model.example/";
        private readonly WebView2 view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x2D, 0x34, 0x40) };
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private bool begun, ready;
        /// <summary>A bar over the model, when anything is put in it.</summary>
        protected readonly StackPanel Strip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 8, 10, 8) };

        protected ViewerWindow(string title, string heading)
        {
            Title = title;
            Width = 1440;
            Height = 880;
            MinWidth = 900;
            MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;
            var whole = new DockPanel();
            DockPanel.SetDock(Strip, Dock.Top);
            whole.Children.Add(Strip);
            whole.Children.Add(view);
            // The page takes the mouse from the window, so a rim is left for sizing it by.
            Content = new Border { Padding = new Thickness(5, 0, 5, 5), Child = whole };
            Shell.Dress(this, heading, false, true);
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
        protected abstract string Source { get; }
        /// <summary>The model's name, for showing.</summary>
        protected abstract string Caption { get; }
        /// <summary>The list is only for looking: no categories are chosen in it.</summary>
        protected virtual bool Review { get { return false; } }
        /// <summary>The page is up and has been told what to draw.</summary>
        protected abstract void Begun();
        protected abstract void Hear(string type, Dictionary<string, object> message);

        private async Task<string> Begin()
        {
            try
            {
                if (!File.Exists(Path.Combine(Folder, "index.html"))) return "Its files are missing. Install the RevoBIM IFC Converter again.";
                string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "IfcViewer");
                CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, data);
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
                core.WebMessageReceived += (s, e) => { try { Got(json.Deserialize<Dictionary<string, object>>(e.WebMessageAsJson)); } catch (Exception error) { Trace.WriteLine(error); } };
                core.ProcessFailed += (s, e) =>
                {
                    if (e.ProcessFailedKind != CoreWebView2ProcessFailedKind.RenderProcessExited) return;
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        Prompt.Ask(this, "The 3D viewer ran out of memory.", "This model is too big for it. " + (Review ? "The model itself is not affected." : "Your matches are not affected."), "Close");
                        Close();
                    }));
                };
                begun = true;
                Restart();
                return "";
            }
            catch (WebView2RuntimeNotFoundException) { return "It needs Microsoft Edge WebView2, which comes with Windows 11 and can be had free from Microsoft for Windows 10."; }
            catch (ObjectDisposedException) { return ""; }
            catch (Exception error) { return error.Message; }
        }

        // ============================================================ to the page

        protected void Send(object message) { if (ready) view.CoreWebView2.PostWebMessageAsJson(json.Serialize(message)); }

        private void Theme() { Send(new { type = "theme", light = Shell.IsLight }); }

        /// <summary>No model, only a line of text, with a bar when share is under 1.</summary>
        protected void Say(string text, double share) { Send(new { type = "blank", text, share }); }

        /// <summary>A page keeps to the folders it began with, so another model is a page of its own. That gives the last one's memory back too.</summary>
        protected void Restart()
        {
            if (!begun) return;
            ready = false;
            if (Source.Length > 0) view.CoreWebView2.SetVirtualHostNameToFolderMapping("model.example", Path.GetDirectoryName(Source), CoreWebView2HostResourceAccessKind.Allow);
            view.CoreWebView2.Navigate(Page + "index.html");
        }

        private void Got(Dictionary<string, object> message)
        {
            string type = message["type"] as string;
            if (type != "ready") { Hear(type, message); return; }
            ready = true;
            Theme();
            if (Review) Send(new { type = "review" });
            if (Source.Length > 0) Send(new { type = "load", url = Model + Uri.EscapeDataString(Path.GetFileName(Source)), name = Caption });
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

    /// <summary>The model of the Inspect and match window in 3D. The groups and categories stay that window's: this passes them to the page, and the page's choices back.</summary>
    internal sealed class Viewer3D : ViewerWindow
    {
        private readonly InspectWindow inspect;
        private string shown = "";

        internal Viewer3D(InspectWindow inspect) : base("RevoBIM IFC Converter - 3D viewer", "3D viewer")
        {
            this.inspect = inspect;
            shown = inspect.ShownFile;
        }

        protected override string Source { get { return shown; } }
        protected override string Caption { get { return Path.GetFileName(shown); } }
        protected override void Begun() { Groups(); }

        /// <summary>The groups as the window lists them now, with the model first when it is another one.</summary>
        internal void Groups()
        {
            string file = inspect.ShownFile;
            if (file.Length == 0) return;
            if (file != shown)
            {
                shown = file;
                Restart();
                return;
            }
            Send(new
            {
                type = "groups", file, ways = inspect.WayTitles, way = inspect.WayIndex, picks = inspect.Choices.Select(pick => new[] { pick.Name, pick.Value }),
                rows = inspect.Shown.Select(row => Row(row, inspect.Numbers(row).ToArray())),
            });
        }

        /// <summary>The same groups, after a category was chosen here or in the window.</summary>
        internal void Update() { Send(new { type = "update", rows = inspect.Shown.Select(row => Row(row, null)) }); }

        private Dictionary<string, object> Row(InspectWindow.GroupRow row, int[] ids)
        {
            var one = new Dictionary<string, object>
            {
                ["key"] = row.Value, ["title"] = row.Title, ["count"] = row.Members.Count, ["now"] = row.Now, ["choice"] = row.Choice.Value, ["choiceName"] = row.Choice.Name,
                ["lost"] = row.LostCount, ["number"] = row.Order, ["lostIds"] = inspect.LostNumbers(row).ToArray(), ["hint"] = row.Open ? row.Hint : "", ["hintValue"] = row.Suggestion,
            };
            if (ids != null) one["ids"] = ids;
            return one;
        }

        protected override void Hear(string type, Dictionary<string, object> message)
        {
            switch (type)
            {
                case "way":
                    inspect.WayIndex = (int)message["index"];
                    break;
                case "choose":
                    inspect.Choose(((System.Collections.ArrayList)message["keys"]).Cast<string>().ToList(), (string)message["value"], (bool)message["rest"]);
                    break;
                case "facts":
                    int id = Convert.ToInt32(message["id"]);
                    List<string[]> facts = inspect.FactsOf(id, out string name);
                    Send(new { type = "facts", id, name, facts });
                    inspect.Point(id);
                    break;
            }
        }
    }
}
