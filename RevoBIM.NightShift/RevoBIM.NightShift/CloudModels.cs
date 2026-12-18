using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RevoBIM.IfcConverter;
using RevoBIM.Tools.IfcToRevit;
using RevoBIM.Tools.NightShift;

namespace RevoBIM.NightShift
{
    /// <summary>A model on Autodesk Docs that Revit has opened on this computer, as its journal wrote it down.</summary>
    internal sealed class CloudModel
    {
        internal string Region = "", Project = "", ProjectName = "", Model = "", Name = "", Year = "";
        internal DateTime Seen;

        internal NsModel ToModel() { return new NsModel { Name = Name, Region = Region, Project = Project, Model = Model }; }
    }

    /// <summary>
    /// The models on Autodesk Docs that can be offered without Autodesk's web services: every time Revit opens or links one it writes its
    /// region, project and model, ids and names, into its journal, as CLD:\\EMEA\{project id}Project name\{model id}Model name.rvt.
    /// What was found is kept, so a model stays on offer after Revit has deleted the old journals.
    /// </summary>
    internal static class CloudModels
    {
        private static readonly Regex Path_ = new Regex(@"CLD:\\\\(?<region>[A-Za-z]+)\\\{(?<project>[0-9A-Fa-f-]{36})\}(?<pname>[^\\""\r\n]*)\\\{(?<model>[0-9A-Fa-f-]{36})\}(?<mname>[^""\r\n]*?)\.rvt", RegexOptions.Compiled);
        private const int MostJournals = 400;

        internal static string StorePath { get { return Path.Combine(Ns.Home, "cloud_models.txt"); } }

        /// <summary>The models in lines of a journal. Ones written with no ids, or no names, are left out.</summary>
        internal static List<CloudModel> Read(IEnumerable<string> lines, string year, DateTime seen)
        {
            var found = new List<CloudModel>();
            foreach (string line in lines)
            {
                if (line.IndexOf("CLD:", StringComparison.Ordinal) < 0) continue;
                foreach (Match match in Path_.Matches(line))
                {
                    string project = match.Groups["project"].Value.ToLowerInvariant(), model = match.Groups["model"].Value.ToLowerInvariant(), name = Plain(match.Groups["mname"].Value);
                    if (project.Trim('0', '-').Length == 0 || model.Trim('0', '-').Length == 0 || name.Length == 0) continue;
                    found.Add(new CloudModel { Region = match.Groups["region"].Value.ToUpperInvariant(), Project = project, ProjectName = Plain(match.Groups["pname"].Value), Model = model, Name = name, Year = year, Seen = seen });
                }
            }
            return found;
        }

        // Some journals write the names as in a web address: Wrexham%20AFC.
        private static string Plain(string name)
        {
            try { name = name.IndexOf('%') >= 0 ? Uri.UnescapeDataString(name) : name; }
            catch (Exception) { }
            return name.Trim();
        }

        /// <summary>One for each model, the last time it was seen, with the newest names and Revit.</summary>
        internal static List<CloudModel> Merge(IEnumerable<CloudModel> all)
        {
            return all.GroupBy(one => one.Model).Select(same =>
            {
                CloudModel last = same.OrderByDescending(one => one.Seen).First();
                if (last.ProjectName.Length == 0) last.ProjectName = same.Select(one => one.ProjectName).FirstOrDefault(name => name.Length > 0) ?? "";
                return last;
            }).OrderBy(one => one.ProjectName, StringComparer.CurrentCultureIgnoreCase).ThenBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Every model known: the ones kept, the Night Shift button's, and those in journals written since the last look.</summary>
        internal static List<CloudModel> Find(string journals = null)
        {
            Dictionary<string, string> kept = I2rJob.ReadStore(StorePath) ?? new Dictionary<string, string>();
            var all = new List<CloudModel>();
            for (int index = 0; index < Ns.Number(kept, "models"); index++)
            {
                string at = "model." + Ns.Put(index) + ".";
                var one = new CloudModel { Region = Ns.Text(kept, at + "region"), Project = Ns.Text(kept, at + "project"), ProjectName = Ns.Text(kept, at + "project_name"), Model = Ns.Text(kept, at + "model"), Name = Ns.Text(kept, at + "name"), Year = Ns.Text(kept, at + "year") };
                DateTime.TryParse(Ns.Text(kept, at + "seen"), CultureInfo.InvariantCulture, DateTimeStyles.None, out one.Seen);
                if (one.Model.Length > 0) all.Add(one);
            }
            foreach (NsCard card in NsCard.All().Where(card => card.Model.IsCloud))
                all.Add(new CloudModel { Region = card.Model.Region, Project = card.Model.Project.ToLowerInvariant(), Model = card.Model.Model.ToLowerInvariant(), Name = card.Model.Name, Year = card.Year, Seen = card.Seen });

            DateTime.TryParse(Ns.Text(kept, "looked"), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime looked);
            DateTime now = DateTime.Now;
            string root = journals ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Autodesk", "Revit");
            var files = new List<FileInfo>();
            try
            {
                foreach (string folder in Directory.GetDirectories(root, "Autodesk Revit *"))
                    if (Directory.Exists(Path.Combine(folder, "Journals"))) files.AddRange(new DirectoryInfo(Path.Combine(folder, "Journals")).GetFiles("journal.*.txt"));
            }
            catch (Exception) { }
            // A journal still being written is looked at again next time.
            foreach (FileInfo file in files.Where(file => looked == DateTime.MinValue || file.LastWriteTime >= looked.AddMinutes(-5)).OrderByDescending(file => file.LastWriteTime).Take(MostJournals))
            {
                string year = Regex.Match(file.DirectoryName ?? "", @"Autodesk Revit (\d{4})").Groups[1].Value;
                try { all.AddRange(Read(Lines(file.FullName), year, file.LastWriteTime)); }
                catch (Exception) { } // Revit may have it open: next time
            }
            List<CloudModel> merged = Merge(all);
            Keep(merged, now);
            return merged;
        }

        // Shared, as Revit has today's journal open.
        private static IEnumerable<string> Lines(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                for (string line = reader.ReadLine(); line != null; line = reader.ReadLine()) yield return line;
        }

        private static void Keep(List<CloudModel> models, DateTime looked)
        {
            var values = new Dictionary<string, string> { ["looked"] = looked.ToString("s", CultureInfo.InvariantCulture), ["models"] = Ns.Put(models.Count) };
            for (int index = 0; index < models.Count; index++)
            {
                string at = "model." + Ns.Put(index) + ".";
                CloudModel one = models[index];
                values[at + "region"] = one.Region;
                values[at + "project"] = one.Project;
                values[at + "project_name"] = one.ProjectName;
                values[at + "model"] = one.Model;
                values[at + "name"] = one.Name;
                values[at + "year"] = one.Year;
                values[at + "seen"] = one.Seen.ToString("s", CultureInfo.InvariantCulture);
            }
            Ns.Save(StorePath, values);
        }
    }

    /// <summary>Choosing a model on Autodesk Docs: the ones this computer's Revit has opened, by project, with a search.</summary>
    internal sealed class CloudPicker : Window
    {
        internal NsModel Chosen;
        internal string ChosenYear = "";
        private List<CloudModel> all;
        private readonly StackPanel list = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        private readonly TextBox search = new TextBox { MinHeight = 30, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBlock count = Ui.Muted("");

        internal CloudPicker(List<CloudModel> known = null)
        {
            Title = "Add from Autodesk Docs";
            Width = 720;
            Height = 620;
            MinWidth = 520;
            MinHeight = 360;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            TextBlock intro = Ui.Muted("Models on Autodesk Docs (ACC, Forma, BIM 360) that Revit has opened on this computer, from its journals. Not here? Open it once in Revit, then press Look again.");
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            Button again = Ui.Spaced(Ui.Button("Look again", () => Load(null)), 8, 0, 0, 0);
            DockPanel.SetDock(again, Dock.Right);
            top.Children.Add(again);
            top.Children.Add(search);
            search.ToolTip = "Search by project or model name";
            search.TextChanged += (s, e) => Fill();
            var head = Ui.Column(intro, Ui.Spaced(top, 0, 10, 0, 0), count);
            var body = new DockPanel();
            DockPanel.SetDock(head, Dock.Top);
            body.Children.Add(head);
            body.Children.Add(Ui.Spaced(Ui.Scroll(list), 0, 8, 0, 0));
            StackPanel buttons = Ui.Spaced(Ui.Row(Ui.Button("Cancel", Close)), 0, 10, -8, 0);
            buttons.HorizontalAlignment = HorizontalAlignment.Right;
            Content = Ui.Page(body, buttons);
            Shell.Dress(this, Title, false);
            Loaded += (s, e) => { Load(known); search.Focus(); };
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) Close(); };
        }

        private void Load(List<CloudModel> known)
        {
            if (known != null) { all = known; Fill(); return; }
            list.Children.Clear();
            list.Children.Add(Ui.Muted("Looking through Revit's journals..."));
            System.Threading.Tasks.Task.Run(() => CloudModels.Find()).ContinueWith(task => Dispatcher.BeginInvoke(new Action(() =>
            {
                all = task.IsFaulted ? new List<CloudModel>() : task.Result;
                Fill();
            })));
        }

        private void Fill()
        {
            if (all == null) return;
            list.Children.Clear();
            string[] words = search.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            List<CloudModel> shown = all.Where(one => words.All(word => (one.ProjectName + " " + one.Name).IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0)).ToList();
            count.Text = all.Count == 0 ? "" : Ns.Plural(shown.Count, "model") + (shown.Count < all.Count ? " of " + all.Count : "") + " in " + Ns.Plural(shown.Select(one => one.Project).Distinct().Count(), "project");
            if (all.Count == 0) list.Children.Add(Ui.Card(Ui.Text("None found", 13, true), Ui.Muted("Open the model once in Revit (from Revit's Home, under Autodesk Docs), close Revit, and press Look again. Or open it and press Night Shift in Revit (RevoBIM tab, Management, BIM Tools).")));
            foreach (var project in shown.GroupBy(one => one.Project))
            {
                var rows = new StackPanel();
                foreach (CloudModel one in project)
                {
                    CloudModel model = one;
                    var line = new DockPanel { Margin = new Thickness(0, 6, -8, 0) };
                    Button add = Ui.Button("Add", () => { Chosen = model.ToModel(); ChosenYear = model.Year; DialogResult = true; }, "GreenButton");
                    DockPanel.SetDock(add, Dock.Right);
                    line.Children.Add(add);
                    line.Children.Add(Ui.Column(Ui.Text(model.Name, 12.5, true), Ui.Muted((model.Year.Length > 0 ? "Revit " + model.Year + ", " : "") + "last opened " + model.Seen.ToString("ddd d MMM yyyy") + ", " + model.Region)));
                    rows.Children.Add(line);
                }
                string name = project.OrderByDescending(one => one.Seen).Select(one => one.ProjectName).FirstOrDefault(text => text.Length > 0) ?? "";
                list.Children.Add(Ui.Card(Ui.Text(name.Length > 0 ? name : "Project " + project.Key, 14, true), rows));
            }
        }
    }
}
