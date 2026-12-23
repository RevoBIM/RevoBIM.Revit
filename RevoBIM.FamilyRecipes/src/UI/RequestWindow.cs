using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.FamilyRecipes.Core;

namespace RevoBIM.FamilyRecipes.UI
{
    /// <summary>What the Family Catalogue passes in. See catalogue-hook\FamilyRequestHook.cs.</summary>
    public sealed class RequestOptions
    {
        public string Name = "", Email = "", Folder = "", To = "", ResultFile = "", Theme = "";
        public static RequestOptions Parse(IList<string> args)
        {
            var o = new RequestOptions();
            for (var i = 0; i + 1 < args.Count; i++)
                switch (args[i]) { case "--name": o.Name = args[++i]; break; case "--email": o.Email = args[++i]; break; case "--folder": o.Folder = args[++i]; break; case "--to": o.To = args[++i]; break; case "--result": o.ResultFile = args[++i]; break; case "--theme": o.Theme = args[++i]; break; }
            return o;
        }
    }

    /// <summary>The request form other people fill in. The same page as Add family, with who is asking on top.</summary>
    public sealed class RequestWindow
    {
        public Window Window { get; private set; }
        public EditorView Editor { get; private set; }
        public string SentFile { get; private set; }
        public Action<string> OpenFile = p => Process.Start(new ProcessStartInfo(p) { UseShellExecute = true });

        readonly RequestOptions _o; readonly JobStore _store; readonly Settings _settings; readonly TextBlock _status;

        public RequestWindow(RequestOptions options, Settings settings, JobStore store)
        {
            _o = options; _store = store; _settings = settings;
            Window = new Window { Title = "Request a family", Width = 1320, Height = 860, MinWidth = 1020, MinHeight = 660, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            var header = new Border { Height = 52 }; header.SetResourceReference(Border.BackgroundProperty, "BarFill");
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(right, Dock.Right);
            var bar = new DockPanel { Margin = new Thickness(14, 0, 8, 0), LastChildFill = false }; var brand = Ui.Text("RevoBIM", "BlueFill", 20); brand.FontWeight = FontWeights.Bold; var title = Ui.Text("Request a family", "OrangeFill", 15); title.Margin = new Thickness(12, 3, 0, 0);
            bar.Children.Add(right); bar.Children.Add(brand); bar.Children.Add(title); header.Child = bar; DockPanel.SetDock(header, Dock.Top);

            var job = new FamilyJob { RequestedBy = options.Name.Trim(), RequestEmail = options.Email.Trim() }; Editor = new EditorView(store, job, settings);
            var who = new WrapPanel { Margin = new Thickness(16, 12, 16, 0) }; DockPanel.SetDock(who, Dock.Top);
            Action<string, string, Action<string>> field = (label, value, set) =>
            {
                var t = Ui.Text(label, "MutedFill", 12.5); t.Margin = new Thickness(0, 0, 8, 0); var b = new TextBox { Text = value, Width = 260, Height = 32, Margin = new Thickness(0, 0, 24, 0) };
                b.TextChanged += (s, e) => { set(b.Text.Trim()); Clear(); }; who.Children.Add(t); who.Children.Add(b);
            };
            field("Your name", job.RequestedBy, v => job.RequestedBy = v); field("Your email", job.RequestEmail, v => job.RequestEmail = v);

            var footer = new Border { Height = 56 }; footer.SetResourceReference(Border.BackgroundProperty, "BarFill"); DockPanel.SetDock(footer, Dock.Bottom);
            var foot = new DockPanel { Margin = new Thickness(16, 0, 16, 0) }; var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(buttons, Dock.Right);
            var cancel = Ui.Button("Cancel", "ButtonStyle", (s, e) => Window.Close()); cancel.Height = 38; cancel.Margin = new Thickness(0, 0, 8, 0);
            var send = Ui.Button("Send request", "PrimaryStyle", (s, e) => Send()); send.Height = 38; send.Padding = new Thickness(24, 0, 24, 0); buttons.Children.Add(cancel); buttons.Children.Add(send);
            _status = Ui.Text("Fill in every part. The more the datasheet shows, the better the family.", "MutedFill", 13); foot.Children.Add(buttons); foot.Children.Add(_status); footer.Child = foot;

            var page = new Border { Margin = new Thickness(16, 12, 16, 12), Child = Editor.Root }; var dock = new DockPanel(); foreach (var x in new UIElement[] { header, footer, who, page }) dock.Children.Add(x);
            var frame = new Border { BorderThickness = new Thickness(1), Child = dock }; frame.SetResourceReference(Border.BorderBrushProperty, "FrameFill"); Window.Content = frame;
            new Chrome(Window, header, right, settings, true);
            Editor.Edited += Clear; Editor.Said += t => _status.Text = t;
            Window.Closing += (s, e) =>
            {
                if (SentFile == null && Editor.Dirty && Prompt.Show(Window, _settings, "Discard request", "Close without sending this request?", "Keep editing", "Discard") != 1) { e.Cancel = true; return; }
                _store.Delete(job); if (SentFile == null) Result(false, "", "");
            };
        }

        void Clear() { _status.Text = ""; _status.SetResourceReference(TextBlock.ForegroundProperty, "MutedFill"); }

        public bool Send()
        {
            var job = Editor.Job; var wrong = Rules.RequestProblem(job);
            if (wrong != null) { _status.Text = wrong; _status.SetResourceReference(TextBlock.ForegroundProperty, "OrangeFill"); return false; }
            try
            {
                job.Order = 0; _store.Save(job); _store.Tidy(job);
                var shared = _o.Folder.Length > 0; var folder = shared ? _o.Folder : Path.Combine(AppInfo.Home, "Family requests"); Directory.CreateDirectory(folder);
                var stem = JobStore.CleanName(job.Name + " - " + job.RequestedBy) + " " + DateTime.Now.ToString("yyyy-MM-dd HHmmss"); var file = Path.Combine(folder, stem + JobStore.RequestExtension);
                _store.Export(job, file); string mail = null; var small = new FileInfo(file).Length <= RequestMail.MaxAttachment;
                if (_o.To.Length > 0) { mail = RequestMail.Draft(Path.Combine(AppInfo.Home, "Family requests"), _o.To, job, file, !shared && small); OpenFile(mail); }
                SentFile = file; Result(true, file, mail ?? "");
                Prompt.Show(Window, _settings, "Request ready", mail == null ? "Your request has been sent." : shared || small ? "Your request is ready and an email has opened. Press Send in it to finish." : "Your request is too big to attach. An email has opened that says where the file is: attach it another way, or share a link.", "OK");
                Window.Close(); return true;
            }
            catch (Exception ex) { Log.Error("send request", ex); SentFile = null; Prompt.Show(Window, _settings, "Request not sent", ex.Message, "OK"); return false; }
        }

        void Result(bool sent, string file, string mail)
        {
            if (_o.ResultFile.Length == 0) return;
            try { JobStore.WriteSafely(_o.ResultFile, Json.Write(new Dictionary<string, object> { { "Sent", sent }, { "File", file }, { "EmailDraft", mail }, { "Family", Editor.Job.Name } })); } catch (Exception ex) { Log.Error("request result", ex); }
        }
    }
}
