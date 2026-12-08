using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.Tools.ProSheets;
using UIApplication = Autodesk.Revit.UI.UIApplication;

namespace RevoBIM.UI.ProSheets
{
    public static partial class PsWindow
    {
        public partial class ProSheetsWindow
        {
            // ==================================================================
            // project templates (1.60.0)
            //
            // The project's own templates live in the model (PsProjectTemplates),
            // so everyone who opens it gets them. On open they are copied into
            // this computer's list and the project's default is loaded; the
            // Templates manager writes, deletes and picks the default.
            // ==================================================================

            public PsProjectTemplates.Stored ProjectTemplates = new PsProjectTemplates.Stored();

            /// <summary>Read the model's templates and bring this computer's list in
            /// line. Returns the project default's name, or "".</summary>
            internal string SyncProjectTemplates()
            {
                try
                {
                    ProjectTemplates = PsProjectTemplates.Read(Doc);
                    var sync = PsProjectTemplates.Sync(Doc, ProjectTemplates);
                    TemplateLog(string.Format(
                        "open: model=\"{0}\" key=\"{1}\" stored={2} [{3}] default=\"{4}\" stamp=\"{5}\" added=[{6}] updated=[{7}] removed=[{8}] kept-local=[{9}]{10}",
                        SafeTitle(), PsConfig.ProjectKey(Doc), ProjectTemplates.Templates.Count,
                        string.Join(", ", ProjectTemplates.Templates.Keys), ProjectTemplates.Default, ProjectTemplates.Stamp,
                        string.Join(", ", sync.Added), string.Join(", ", sync.Updated), string.Join(", ", sync.Removed),
                        string.Join(", ", sync.Kept),
                        string.IsNullOrEmpty(ProjectTemplates.Problem) ? "" : " problem=\"" + ProjectTemplates.Problem + "\""));
                    int came = sync.Added.Count + sync.Updated.Count;
                    if (came > 0)
                        ProjectSyncNote = string.Format(Inv, "{0} project template{1} from the model{2}.",
                                                        came, Plural(came),
                                                        sync.Kept.Count > 0 ? "; " + sync.Kept.Count + " kept as saved on this computer" : "");
                    return ProjectTemplates.Default ?? "";
                }
                catch (Exception err)
                {
                    TemplateLog("open: failed " + err.Message);
                    return "";
                }
            }

            internal string ProjectSyncNote = "";

            internal string SafeTitle()
            {
                try
                {
                    return Doc?.Title ?? "";
                }
                catch (Exception)
                {
                    return "";
                }
            }

            /// <summary>The header's Templates manager button.</summary>
            public void OpenTemplatesManager(object sender = null, RoutedEventArgs args = null)
            {
                var stored = PsProjectTemplates.Read(Doc);
                var local = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                foreach (string name in PsConfig.ProfileNames(Doc))
                    local[name] = PsConfig.ReadProfileRaw(Doc, name);
                PsTemplatesWin.Answer answer;
                try
                {
                    answer = PsTemplatesWin.Ask(local, stored, SafeTitle(), ThemeName, Window);
                }
                catch (Exception err)
                {
                    Say("The Templates manager would not open: " + err.Message);
                    return;
                }
                if (answer == null)
                {
                    Say("Templates manager closed - nothing changed.");
                    return;
                }
                var plan = answer.Plan;
                var takes = answer.Takes ?? new List<string>();
                TemplateLog(string.Format("manager: write=[{0}] delete=[{1}] default={2} take=[{3}]",
                                          string.Join(", ", plan.Writes.Keys), string.Join(", ", plan.Deletes),
                                          plan.Default == null ? "(unchanged)" : "\"" + plan.Default + "\"",
                                          string.Join(", ", takes)));
                if (plan.Empty)
                {
                    AfterTemplatesWrite(true, "", plan, takes, stored);
                    return;
                }
                if (Doc != null && Doc.IsReadOnly)
                {
                    Say("This model is read-only, so the project templates cannot be changed.");
                    return;
                }

                // On Revit's thread.
                void Job(UIApplication uiapp)
                {
                    var (ok, message) = PsProjectTemplates.Write(Doc, plan, UserName);
                    var now = PsProjectTemplates.Read(Doc);
                    OnUi(() => AfterTemplatesWrite(ok, message, plan, takes, now));
                }

                if (Queue(Job))
                    Say("Writing the project templates...");
            }

            /// <summary>Back on the window: the local copies of what was written are
            /// marked as the project's, the copies asked for are taken, and the
            /// list is brought in line.</summary>
            internal void AfterTemplatesWrite(bool ok, string message, PsProjectTemplates.Plan plan,
                                              List<string> takes, PsProjectTemplates.Stored now)
            {
                TemplateLog(string.Format("write: ok={0} \"{1}\" now={2} [{3}] default=\"{4}\"",
                                          ok, message, now?.Templates.Count ?? 0,
                                          string.Join(", ", now?.Templates.Keys ?? Enumerable.Empty<string>()),
                                          now?.Default ?? ""));
                if (!ok)
                {
                    new PsUi.Prompt(
                        title: "Templates manager",
                        headline: "The project templates were not changed.",
                        message: message,
                        primary: "Close", themeName: ThemeName, owner: Window).Show();
                    Say(message);
                    return;
                }
                ProjectTemplates = now ?? new PsProjectTemplates.Stored();
                // What was written is now the project's: its copy here follows the
                // model from now on, until it is saved again by hand.
                var copies = plan.Writes.Keys.Concat(takes ?? new List<string>()).Distinct().ToList();
                int taken = 0;
                foreach (string name in copies)
                {
                    if (!ProjectTemplates.Templates.TryGetValue(name, out var values))
                        continue;
                    var copy = PsProjectTemplates.Clean(values);
                    copy[PsProjectTemplates.SourceKey] = PsProjectTemplates.SourceModel;
                    if (PsConfig.SaveProfile(Doc, name, copy) && takes != null && takes.Contains(name))
                        taken++;
                }
                var sync = PsProjectTemplates.Sync(Doc, ProjectTemplates);
                string current = PsUi.ComboText(C<ComboBox>("ProfileCombo"), NoTemplate);
                bool gone = !string.IsNullOrEmpty(current) && !PsConfig.ProfileNames(Doc).Contains(current);
                FillProfiles(selected: gone ? null : current);
                // A template the user is on that was just taken from the project:
                // show its settings.
                if (!gone && !string.IsNullOrEmpty(current) && takes != null && takes.Contains(current))
                {
                    Profile = PsConfig.LoadProfile(Doc, current);
                    ApplyProfile(Profile);
                    RefreshAll();
                }
                var parts = new List<string>();
                if (!plan.Empty && !string.IsNullOrEmpty(message))
                    parts.Add("Project templates saved in the model: " + message.TrimEnd('.') + ".");
                if (taken > 0)
                    parts.Add(string.Format(Inv, "{0} project cop{1} taken onto this computer.", taken, taken == 1 ? "y" : "ies"));
                if (sync.Removed.Count > 0)
                    parts.Add("Removed from this computer with the project: " + string.Join(", ", sync.Removed) + ".");
                if (!plan.Empty)
                    parts.Add("Save the model (and sync with central) so others get them.");
                Say(parts.Count > 0 ? string.Join(" ", parts) : "Nothing changed.");
            }

            /// <summary>After a template is saved here: say when the project holds a
            /// different version of it, since nobody else sees this one.</summary>
            internal string ProjectNote(string name, Dictionary<string, string> saved)
            {
                try
                {
                    if (ProjectTemplates != null && ProjectTemplates.Templates.TryGetValue(name ?? "", out var values)
                        && !PsProjectTemplates.SameValues(values, saved))
                        return " The project's copy is different: write it to the project in the Templates manager " +
                               "so everyone gets this one.";
                }
                catch (Exception)
                {
                }
                return "";
            }

            /// <summary>One line per event in logs\pro_sheets_project_templates.txt,
            /// newest last, so a pasted log settles what the model held.</summary>
            internal static void TemplateLog(string line)
            {
                try
                {
                    string path = Path.Combine(Path.GetDirectoryName(PsConfig.ErrorPath()) ?? PsConfig.AppdataRoot(),
                                               "pro_sheets_project_templates.txt");
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length > 512 * 1024)
                        File.Delete(path);
                    File.AppendAllText(path, string.Format("{0:yyyy-MM-dd HH:mm:ss} Pro Sheets {1} (add-in {2}) {3}\n",
                                                           DateTime.Now, PsVersion.Version, AddinVersion(), line),
                                       new UTF8Encoding(false));
                }
                catch (Exception)
                {
                }
            }

            internal static string AddinVersion()
            {
                try
                {
                    return typeof(PsProjectTemplates).Assembly.GetName().Version?.ToString() ?? "";
                }
                catch (Exception)
                {
                    return "";
                }
            }
        }
    }
}
