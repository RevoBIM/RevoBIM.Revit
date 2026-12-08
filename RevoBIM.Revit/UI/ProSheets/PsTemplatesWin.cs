using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.Tools.ProSheets;

namespace RevoBIM.UI.ProSheets
{
    /// <summary>
    /// The Templates manager (1.60.0): which of this project's templates are kept
    /// in the model for everyone, and which one is its default.
    ///
    /// Modal, and it changes nothing itself. Every click is staged; Apply hands
    /// back the plan, which the main window writes to the model in one
    /// transaction through its external event (a modal window cannot wait on
    /// one), then takes the project copies asked for into this computer's list.
    /// </summary>
    public static class PsTemplatesWin
    {
        /// <summary>What Apply hands back.</summary>
        public class Answer
        {
            public PsProjectTemplates.Plan Plan = new PsProjectTemplates.Plan();
            // Templates whose project copy replaces the one on this computer.
            public List<string> Takes = new List<string>();
        }

        public class ManagerWindow
        {
            public Dictionary<string, Dictionary<string, string>> Local;
            public PsProjectTemplates.Stored Project;
            public PsProjectTemplates.Plan Plan = new PsProjectTemplates.Plan();
            public HashSet<string> Takes = new HashSet<string>(StringComparer.Ordinal);
            public Answer Result;

            public Window Window;
            public PsUi.Chrome Chrome;
            public DataGrid Grid;
            public DataTable Table;

            public ManagerWindow(Dictionary<string, Dictionary<string, string>> local,
                                 PsProjectTemplates.Stored project, string projectName,
                                 string themeName = "dark", Window owner = null)
            {
                Local = local ?? new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
                Project = project ?? new PsProjectTemplates.Stored();

                Window = PsUi.LoadWindow("ProSheetsTemplates.xaml", themeName);
                Chrome = new PsUi.Chrome(Window, onClose: Cancel);
                if (owner != null)
                {
                    try
                    {
                        Window.Owner = owner;
                    }
                    catch (Exception)
                    {
                    }
                }

                string where = string.IsNullOrEmpty(projectName) ? "this model" : "\"" + projectName + "\"";
                string stamp = string.IsNullOrEmpty(Project.Stamp) ? "" : " Last written by " + Project.Stamp + ".";
                PsUi.SetText(PsUi.Find(Window, "ProjectText"),
                    "Templates written to the project are kept in " + where + ": everyone who opens it, " +
                    "from any local copy, gets them, and the project default loads when Pro Sheets opens." + stamp);
                if (!string.IsNullOrEmpty(Project.Problem))
                    Say("The project templates could not be read: " + Project.Problem);

                Grid = PsUi.Find<DataGrid>(Window, "TemplateGrid");
                Table = new DataTable("templates");
                foreach (string name in new[] { "tname", "tlocal", "tproject", "tdefault" })
                    Table.Columns.Add(name, typeof(string));
                try
                {
                    Grid.ItemsSource = Table.DefaultView;
                }
                catch (Exception)
                {
                }
                Fill();
                Wire();
            }

            internal void Wire()
            {
                var pairs = new (string Name, RoutedEventHandler Handler)[]
                {
                    ("WriteButton", (s, a) => WriteSelected()),
                    ("DeleteButton", (s, a) => DeleteSelected()),
                    ("DefaultButton", (s, a) => SetDefault()),
                    ("NoDefaultButton", (s, a) => ClearDefault()),
                    ("TakeButton", (s, a) => TakeSelected()),
                    ("OkButton", (s, a) => Ok()),
                    ("CancelButton", (s, a) => Cancel()),
                };
                foreach (var (name, handler) in pairs)
                {
                    if (!(PsUi.Find(Window, name) is System.Windows.Controls.Primitives.ButtonBase button)) continue;
                    try
                    {
                        button.Click += handler;
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            /// <summary>The project as it will be once Apply writes the plan.</summary>
            public PsProjectTemplates.Stored Working()
            {
                return PsProjectTemplates.Applied(Project, Plan);
            }

            internal void Say(string text)
            {
                PsUi.SetText(PsUi.Find(Window, "StatusText"), text);
            }

            internal void Fill()
            {
                var working = Working();
                var names = new SortedSet<string>(Local.Keys.Concat(Project.Templates.Keys).Concat(working.Templates.Keys),
                                                  StringComparer.OrdinalIgnoreCase);
                var picked = new HashSet<string>(Chosen(), StringComparer.Ordinal);
                try
                {
                    Table.Rows.Clear();
                    foreach (string name in names)
                    {
                        DataRow row = Table.NewRow();
                        row["tname"] = name;
                        row["tlocal"] = LocalText(name);
                        row["tproject"] = ProjectText(name, working);
                        string def = "";
                        if (working.Default == name)
                            def = Project.Default == name ? "★ Default" : "★ Default (to set)";
                        else if (Project.Default == name)
                            def = "(default to clear)";
                        row["tdefault"] = def;
                        Table.Rows.Add(row);
                    }
                }
                catch (Exception)
                {
                }
                Reselect(picked);
                int changes = Plan.Writes.Count + Plan.Deletes.Count + (Plan.Default != null ? 1 : 0) + Takes.Count;
                if (changes > 0)
                    Say(string.Format("{0} change{1} staged. Nothing is written until Apply.", changes, changes == 1 ? "" : "s"));
            }

            internal string LocalText(string name)
            {
                if (Takes.Contains(name))
                    return "Project copy (to take)";
                if (!Local.TryGetValue(name, out var values))
                    return "-";
                return values.TryGetValue(PsProjectTemplates.SourceKey, out string source)
                       && source == PsProjectTemplates.SourceModel ? "Project copy" : "Saved";
            }

            internal string ProjectText(string name, PsProjectTemplates.Stored working)
            {
                if (!working.Templates.TryGetValue(name, out var values))
                    return Project.Templates.ContainsKey(name) ? "To delete" : "-";
                if (Plan.Writes.ContainsKey(name))
                    return Project.Templates.ContainsKey(name) ? "To replace" : "To write";
                if (!Local.TryGetValue(name, out var mine) || Takes.Contains(name))
                    return "Yes";
                return PsProjectTemplates.SameValues(mine, values) ? "Yes, same as here" : "Yes, differs from here";
            }

            public List<string> Chosen()
            {
                var found = new List<string>();
                if (Grid == null) return found;
                try
                {
                    foreach (object item in Grid.SelectedItems)
                    {
                        DataRow row = (item as DataRowView)?.Row;
                        if (row == null) continue;
                        string name = PsNameWin.Cell(row, "tname");
                        if (name.Length > 0 && !found.Contains(name))
                            found.Add(name);
                    }
                }
                catch (Exception)
                {
                }
                return found;
            }

            internal void Reselect(HashSet<string> names)
            {
                if (Grid == null || names.Count == 0) return;
                try
                {
                    Grid.SelectedItems.Clear();
                    foreach (object item in Grid.Items)
                    {
                        DataRow row = (item as DataRowView)?.Row;
                        if (row != null && names.Contains(PsNameWin.Cell(row, "tname")))
                            Grid.SelectedItems.Add(item);
                    }
                }
                catch (Exception)
                {
                }
            }

            internal List<string> ChosenOrSay()
            {
                var names = Chosen();
                if (names.Count == 0)
                    Say("Pick a template in the list first.");
                return names;
            }

            internal void WriteSelected()
            {
                var names = ChosenOrSay();
                if (names.Count == 0) return;
                var missing = new List<string>();
                foreach (string name in names)
                {
                    if (!Local.TryGetValue(name, out var values))
                    {
                        missing.Add(name);
                        continue;
                    }
                    Plan.Deletes.Remove(name);
                    Plan.Writes[name] = PsProjectTemplates.Clean(values);
                }
                Fill();
                if (missing.Count > 0)
                    Say("Not saved on this computer, so there is nothing to write: " + string.Join(", ", missing) +
                        ". Load it and save it with + first.");
            }

            internal void DeleteSelected()
            {
                var names = ChosenOrSay();
                if (names.Count == 0) return;
                var working = Working();
                var gone = names.Where(name => working.Templates.ContainsKey(name)).ToList();
                if (gone.Count == 0)
                {
                    Say("None of those is in the project.");
                    return;
                }
                foreach (string name in gone)
                {
                    Plan.Writes.Remove(name);
                    Takes.Remove(name);
                    if (Project.Templates.ContainsKey(name) && !Plan.Deletes.Contains(name))
                        Plan.Deletes.Add(name);
                    if (Working().Default == name)
                        Plan.Default = "";
                }
                Fill();
            }

            internal void SetDefault()
            {
                var names = ChosenOrSay();
                if (names.Count == 0) return;
                if (names.Count > 1)
                {
                    Say("Pick just one template to be the default.");
                    return;
                }
                string name = names[0];
                if (!Working().Templates.ContainsKey(name))
                {
                    if (!Local.TryGetValue(name, out var values))
                    {
                        Say("\"" + name + "\" is not saved anywhere to be the default.");
                        return;
                    }
                    Plan.Deletes.Remove(name);
                    Plan.Writes[name] = PsProjectTemplates.Clean(values);
                }
                Plan.Default = name == Project.Default ? null : name;
                Fill();
            }

            internal void ClearDefault()
            {
                Plan.Default = Project.Default.Length > 0 ? "" : null;
                Fill();
                if (Project.Default.Length == 0 && Plan.Default == null)
                    Say("The project has no default.");
            }

            internal void TakeSelected()
            {
                var names = ChosenOrSay();
                if (names.Count == 0) return;
                var none = new List<string>();
                foreach (string name in names)
                {
                    if (Project.Templates.ContainsKey(name) && !Plan.Deletes.Contains(name))
                        Takes.Add(name);
                    else
                        none.Add(name);
                }
                Fill();
                if (none.Count > 0)
                    Say("No project copy to take of: " + string.Join(", ", none) + ".");
            }

            internal void Ok()
            {
                if (Plan.Empty && Takes.Count == 0)
                {
                    Close(false);
                    return;
                }
                Result = new Answer { Plan = Plan, Takes = Takes.ToList() };
                Close(true);
            }

            internal void Cancel()
            {
                Result = null;
                Close(false);
            }

            internal void Close(bool ok)
            {
                try
                {
                    Window.DialogResult = ok;
                }
                catch (Exception)
                {
                }
                try
                {
                    Window.Close();
                }
                catch (Exception)
                {
                }
            }

            public Answer Show()
            {
                try
                {
                    Window.ShowDialog();
                }
                catch (Exception)
                {
                }
                return Result;
            }
        }

        public static Answer Ask(Dictionary<string, Dictionary<string, string>> local,
                                 PsProjectTemplates.Stored project, string projectName,
                                 string themeName = "dark", Window owner = null)
        {
            return new ManagerWindow(local, project, projectName, themeName, owner).Show();
        }
    }
}
