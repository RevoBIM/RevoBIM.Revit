using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Autodesk.Revit.DB;
using RevoBIM.Tools.StyleManager;

using static RevoBIM.Tools.StyleManager.SmCore;
using Visibility = System.Windows.Visibility;
using Button = System.Windows.Controls.Button;
using Grid = System.Windows.Controls.Grid;

namespace RevoBIM.UI.StyleManager
{
    // ===================================================================== Tag styles
    /// <summary>Grouped by tagged category (collapsible headers) and coloured by family; no duplicate idea here.</summary>
    public sealed class SmTagStylePanel : SmPanel
    {
        public SmTagStylePanel(SmWindow app) : base(app)
        {
            ArrowheadNames = new List<string>();
        }

        public override bool AllowDuplicates { get { return false; } }
        public override string GroupColumn { get { return "Category"; } }
        public override bool HeaderRows { get { return true; } }
        public override string Key { get { return "tags"; } }
        public override string TabTitle { get { return "Tag Styles"; } }
        public override string NavLabel { get { return "Tag\nStyles"; } }
        public override string IconFile { get { return "tab_tags.png"; } }
        public override string Thing { get { return "tag type"; } }
        public override string SheetName { get { return "Tag Styles"; } }
        public override string DeleteWarning
        {
            get { return "Revit deletes every tag placed with a type when the type itself is deleted. Merge them onto another type first."; }
        }

        static readonly SmCol[] Cols =
        {
            C("Tag Family : Type", "FullName", 250, xl: 42),
            C("Tagged Category", "Category", 155, xl: 24),
            C("Family", "FamilyName", 175, xl: 28),
            C("Type Name", "Name", 165, true, 26),
            C("Leader Arrowhead", "Arrowhead", 160, true, 24, choices: true),
            C("Font", "Font", 140, true, 22),
            C("Text Size", "Size", 90, true),
            C("Width Factor", "Width", 90, true),
            C("Bold", "Bold", 65, true, choices: true),
            C("Italic", "Italic", 65, true, choices: true),
            C("Underline", "Underline", 80, true, choices: true),
            C("Colour (R,G,B)", "Colour", 110, true),
            C("Background", "Background", 110, true),
            C("Tags Placed", "Uses", 95, isInt: true),
            C("Status", "Status", 95),
            C("Tag Type Id", "ElemId", 95),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Mass editing", "In the window, ctrl-select several rows and change one cell - every selected row takes the same value."),
                    N("Leader Arrowhead", "Use the exact arrowhead name from the project."),
                    N("Bold / Italic / Underline", "Yes or No."),
                    N("Blank cells", "The tag family does not expose that setting as a type parameter."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage)
        {
            try
            {
                ArrowheadNames = SmMore.ArrowheadLookup(doc).Values.Select(id => ElementName(doc.GetElement(id)))
                                       .OrderBy(x => x, StringComparer.Ordinal).ToList();
            }
            catch (Exception)
            {
                ArrowheadNames = new List<string>();
            }
            var rows = SmMore.GatherTagStyles(doc, (d, t, x) => Progress(d, t, x));
            // the first column shows family : type
            foreach (SmRow row in rows) row.Values["FullName"] = row.Name;
            return rows;
        }

        protected override void OnRefresh()
        {
            if (!ConfirmLongRun("Reading every tag type means walking every annotation element in the model to count what is placed."))
            {
                Log("Refresh cancelled.");
                return;
            }
            base.OnRefresh();
        }

        public override IList<string> ChoicesFor(string name)
        {
            if (name == "Arrowhead")
            {
                var seen = (ArrowheadNames ?? new List<string>()).ToList();
                foreach (SmRow row in Rows)
                {
                    string value = row.Value("Arrowhead").Trim();
                    if (value.Length > 0 && value != NoValue && !seen.Contains(value)) seen.Add(value);
                }
                return new[] { NoValue }.Concat(seen.Where(v => v.Length > 0).OrderBy(v => v, StringComparer.Ordinal)).ToList();
            }
            if (name == "Bold" || name == "Italic" || name == "Underline") return SmStyles.YesNoChoices;
            return new List<string>();
        }

        public override bool CanEdit(SmRow row, SmCol col)
        {
            if (!col.Edit) return false;
            if (col.Name == "Name") return true;
            return row.Editable == null || row.Editable.Contains(col.Name);
        }

        public override string MergeSummary(SmRow row)
        {
            return row.Value("Category") + ", " + row.Value("Font") + " " + row.Value("Size");
        }

        protected override void BuildLegend()
        {
            var panel = Find<WrapPanel>("LegendPanel");
            panel.Children.Clear();
            foreach (DupGroupView group in Groups)
            {
                var btn = new Button
                {
                    Content = (group.Key.Length > 0 ? group.Key : "(none)") + "  (" + group.Count + ")",
                    Background = SmUi.Brush(group.Colour),
                    Foreground = SmUi.Brush("#1A1A1A"),
                    BorderThickness = new Thickness(0),
                    Padding = new Thickness(10, 3, 10, 3),
                    Margin = new Thickness(0, 0, 6, 6),
                    FontWeight = FontWeights.Bold,
                    Cursor = Cursors.Hand,
                    Tag = group.Key,
                    ToolTip = string.Join("\n", group.Names.Take(30)),
                };
                btn.Click += (s, e) => Safe("on_category_click", () =>
                {
                    string key = S(((Button)s).Tag);
                    Grid.SelectedItems.Clear();
                    foreach (object item in Grid.Items)
                    {
                        var view = item as System.Data.DataRowView;
                        if (view == null || S(view["RowKind"]) == "header") continue;
                        if (S(view["GroupKey"]) == key) Grid.SelectedItems.Add(item);
                    }
                    Log("Selected " + Grid.SelectedItems.Count + " tag type(s) in \"" + (key.Length > 0 ? key : "(none)") + "\".");
                });
                panel.Children.Add(btn);
            }
        }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmMore.WriteTagChanges(doc, rows, pending, (d, t, x) => Progress(d, t, x));
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return InTransaction(doc, "RevoBIM - Merge Tag Types",
                () => SmStyles.MergeTypeStyles(doc, rows, result.Keep, result.Drop, typeof(FamilyInstance), "tag", result.Delete));
        }
    }

    // ===================================================================== Parameters
    public sealed class SmParameterPanel : SmPanel
    {
        public SmParameterPanel(SmWindow app) : base(app) { }

        public override string Key { get { return "parameters"; } }
        public override string TabTitle { get { return "Parameters"; } }
        public override string NavLabel { get { return "Parameters"; } }
        public override string IconFile { get { return "tab_parameters.png"; } }
        public override string Thing { get { return "parameter"; } }
        public override string SheetName { get { return "Parameters"; } }
        public override bool NeedsAnalysis { get { return true; } }
        public override bool AllowDuplicates { get { return false; } }
        public override string DeleteWarning
        {
            get
            {
                return "Deleting a project parameter removes it from every category it is bound to, and every value held against it goes with " +
                       "it. Analyze first so you can see which ones nothing is using.";
            }
        }

        static readonly SmCol[] Cols =
        {
            C("Parameter Name", "Name", 250, true, 40),
            C("Type", "Kind", 90),
            C("Instance / Type", "Binding", 105),
            C("Discipline", "Discipline", 120, xl: 18),
            C("Type of Parameter", "DataType", 155, xl: 24),
            C("Group Under", "ParamGroup", 165, xl: 24),
            C("Categories", "Categories", 260, xl: 46, wrap: true),
            C("Categories Bound", "CategoryCount", 120, isInt: true),
            C("Elements With A Value", "Uses", 145),
            C("GUID", "Guid", 240, xl: 40),
            C("Status", "Status", 150),
            C("Parameter Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("The list", "Read from the project binding table, so non-shared project parameters are included as well as shared ones. " +
                                  "Anything defined but bound to no category is listed too."),
                    N("Elements With A Value", "\"?\" means not yet analysed. Analyze walks every element of every category the parameter is " +
                                               "bound to and counts those actually holding a value."),
                    N("Renaming", "A shared parameter renamed here is renamed in the project only; the shared parameter file is untouched and " +
                                  "the GUID does not change."),
                    N("Read only columns", "Discipline, type of parameter, group and categories are set when the parameter is created - change " +
                                           "them in Revit's Project Parameters dialog."),
                    N("Merging", "Not offered - moving values from one parameter to another is a data migration rather than a style change."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmMore.GatherParameters(doc); }

        protected override List<string> Analyze(Document doc, List<SmRow> rows, out Dictionary<long, SmObjects.Analysis> results)
        {
            return SmMore.AnalyzeParameters(doc, rows, out results, (d, t, x) => Progress(d, t, x));
        }

        protected override void ApplyAnalysis(Dictionary<long, SmObjects.Analysis> results)
        {
            foreach (var kv in results)
            {
                SmRow row = RowById(kv.Key);
                if (row == null) continue;
                row.Usage = kv.Value.Count;
                row.UsageNames = kv.Value.Where;
                row.Analysed = true;
                row.Values["Uses"] = SmMore.UsageText(kv.Value.Count);
                row.Values["Status"] = kv.Value.Count > 0 ? "Used" : "Unused";
                row.Status = (string)row.Values["Status"];
            }
            RefreshTable();
            App.SetBusy(false);
        }

        protected override void OnAnalyze()
        {
            var rows = SelectedRows();
            if (rows.Count == 0)
            {
                Log("Select the parameters you want to analyse first, or use Select All in the table. Every bound category has to be walked " +
                    "element by element, so a whole-model sweep is slow.");
                return;
            }
            var cats = new HashSet<long>();
            foreach (SmRow row in rows) cats.UnionWith(row.Get("cat_ids", new List<long>()));
            if (!ConfirmLongRun("Analysing " + rows.Count + " parameter(s) means walking every element in " + cats.Count +
                                " category(ies) and reading the value each one holds."))
            {
                Log("Analysis cancelled.");
                return;
            }
            StartAnalyze(rows);
        }

        protected override void OnUnused()
        {
            if (!Rows.Any(r => r.Usage != null))
            {
                Log("Analyze some parameters first - until then there is no way to know which are unused.");
                return;
            }
            SelectWhere(r => r.Usage == 0);
            Log("Selected " + SelectedCount + " analysed parameter(s) that no element holds a value for.");
        }

        public override List<string> ImpactLines(List<SmRow> rows)
        {
            var outList = new List<string>();
            foreach (SmRow row in rows)
            {
                if (row.Usage == null) outList.Add(row.Name + "   -   NOT ANALYSED, usage unknown");
                else if (row.Usage > 0) outList.Add(row.Name + "   -   " + row.Usage + " element(s) hold a value that will be lost");
                else outList.Add(row.Name + "   -   nothing holds a value for it");
            }
            return outList;
        }

        protected override void OnDelete()
        {
            var rows = SelectedRows();
            if (rows.Count == 0)
            {
                Log("Select the parameters you want to delete first.");
                return;
            }
            var unknown = rows.Where(r => r.Usage == null).Select(r => r.Name).ToList();
            if (unknown.Count > 0)
            {
                Log("Analyze these first so you can see what holds a value: " + string.Join(", ", unknown.Take(6)));
                return;
            }
            base.OnDelete();
        }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmMore.WriteNamedElementChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return new List<string> { "Merging parameters is not offered." };
        }

        protected override void OnMerge()
        {
            Log("Merging is not offered for parameters. Two parameters with the same name hold different values on different elements, so " +
                "combining them means migrating data rather than repointing a style.");
        }
    }

    // ===================================================================== Global parameters
    public sealed class SmGlobalParameterPanel : SmPanel
    {
        public SmGlobalParameterPanel(SmWindow app) : base(app) { }

        public override bool AllowDuplicates { get { return false; } }
        public override string Key { get { return "globalparameters"; } }
        public override string TabTitle { get { return "Global Parameters"; } }
        public override string NavLabel { get { return "Global\nParameters"; } }
        public override string IconFile { get { return "tab_globalparameters.png"; } }
        public override string Thing { get { return "global parameter"; } }
        public override string SheetName { get { return "Global Parameters"; } }
        public override string DeleteWarning
        {
            get { return "Dimensions and parameters driven by a deleted global parameter stop being driven and keep their current values."; }
        }

        static readonly SmCol[] Cols =
        {
            C("Global Parameter", "Name", 240, true, 38),
            C("Data Type", "DataType", 150, xl: 22),
            C("Value", "Value", 150, xl: 22),
            C("Formula", "Formula", 220, xl: 34),
            C("Reporting", "Reporting", 90),
            C("Driving", "Uses", 90, isInt: true),
            C("Status", "Status", 100),
            C("Parameter Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get { return new[] { N("Values and formulas", "Read only in this first release - edit them in Revit.") }; }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmMore.GatherGlobalParameters(doc); }
        public override string MergeSummary(SmRow row) { return row.Value("DataType") + " = " + row.Value("Value"); }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmMore.WriteNamedElementChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return SmMore.MergeByRepoint(doc, rows, result.Keep, result.Drop, "global parameter", result.Delete).Lines;
        }
    }
}
