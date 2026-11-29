using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Tools.StyleManager;

using static RevoBIM.Tools.StyleManager.SmCore;
using Visibility = System.Windows.Visibility;
using Button = System.Windows.Controls.Button;
using Grid = System.Windows.Controls.Grid;

namespace RevoBIM.UI.StyleManager
{
    // ===================================================================== Filters
    public sealed class SmFilterPanel : SmPanel
    {
        Dictionary<long, SmFilters.Usage> _usageCache;

        public SmFilterPanel(SmWindow app) : base(app) { }

        public override string Key { get { return "filters"; } }
        public override string TabTitle { get { return "Filters"; } }
        public override string IconFile { get { return "tab_filters.png"; } }
        public override string Thing { get { return "filter"; } }
        public override string SheetName { get { return "Filters"; } }
        public override IList<SmDupRule> DupRules { get { return new[] { R("Categories", "Categories"), R("Logic", "AND / OR logic"), R("Rules", "Filter rules") }; } }
        public override Tuple<string[], string[]> RevitDialogs
        {
            get { return Tuple.Create(new[] { "Filters", "VisibilityGraphics" }, new[] { "Filters", "Edit Filters" }); }
        }
        public override string DeleteWarning
        {
            get { return "Deleting a filter removes it from every view and template that uses it. The views themselves are not affected."; }
        }

        static readonly SmCol[] Cols =
        {
            C("Filter Name", "Name", 240, true, 38),
            C("Type", "Kind", 70),
            C("Categories", "Categories", 190, true, 34, true),
            C("Logic", "Logic", 55, true),
            C("Rules", "Rules", 330, true, 62, true),
            C("Rule Count", "RuleCount", 42, isInt: true),
            C("Used On Views", "ViewUses", 55, isInt: true),
            C("Used On Templates", "TemplateUses", 78, isInt: true),
            C("Via View Template", "Inherited", 60, isInt: true),
            C("Total Uses", "TotalUses", 55, isInt: true),
            C("Status", "Status", 120),
            C("Filter Id", "ElemId", 80),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Rules format", "[Parameter Name] operator value - one rule per line (Alt+Enter)."),
                    N("Operators", "equals, not equals, contains, does not contain, begins with, does not begin with, ends with, " +
                                   "does not end with, >, >=, <, <=, has value, has no value"),
                    N("Numbers", "Numeric values are in project display units."),
                    N("New filters", "Leave Filter Id blank or type NEW to create a filter."),
                };
            }
        }

        public override bool CanEdit(SmRow row, SmCol col)
        {
            if (!col.Edit) return false;
            if (col.Name == "Name") return true;
            return row.Kind == "Rules" && !row.Complex;
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage)
        {
            Dictionary<long, SmFilters.Usage> usage = reuseUsage ? _usageCache : null;
            var rows = SmFilters.GatherFilters(doc, SettingBool(App.Settings, "include_selection_filters", true), ref usage);
            _usageCache = usage;
            foreach (SmRow row in rows)
            {
                var views = row.Get("views", new List<string>());
                var templates = row.Get("templates", new List<string>());
                var inherited = row.Get("inherited", new List<string>());
                var rules = SmFilters.RuleTexts(row);
                row.Usage = views.Count + templates.Count;
                row.UsageNames = templates.Select(n => "[Template] " + n).Concat(views).ToList();
                row.Deletable = true;
                row.Builtin = false;
                row.Values = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "Name", row.Name },
                    { "Kind", row.Kind },
                    { "Categories", string.Join(", ", SmFilters.CatNames(row)) },
                    { "Logic", SmFilters.Logic(row) },
                    { "Rules", string.Join("   |   ", rules) },
                    { "RuleCount", rules.Count },
                    { "ViewUses", views.Count },
                    { "TemplateUses", templates.Count },
                    { "Inherited", inherited.Count },
                    { "TotalUses", row.Usage },
                    { "Status", row.Status },
                    { "ElemId", row.Id.ToString(Inv) },
                };
            }
            return rows;
        }

        public override string MergeSummary(SmRow row)
        {
            return string.Join("   |   ", SmFilters.RuleTexts(row));
        }

        public override List<string> DiffRecords(List<Dictionary<string, string>> records, Dictionary<long, SmChange> pending,
                                                 List<SmNewFilter> created)
        {
            var raw = new Dictionary<long, SmChange>();
            var lines = SmFilters.DiffExcelRecords(records, Rows, raw, created);
            foreach (var kv in raw)
            {
                var item = new SmChange();
                if (kv.Value.Has("name")) item["Name"] = kv.Value.Get("name");
                if (kv.Value.Has("cats")) item["Categories"] = kv.Value.Get("cats");
                if (kv.Value.Has("logic")) item["Logic"] = kv.Value.Get("logic");
                if (kv.Value.Has("rules")) item["Rules"] = S(kv.Value.Get("rules")).Replace("\r", "\n").Replace("\n", "   |   ");
                if (item.Count > 0) pending[kv.Key] = item;
            }
            return lines;
        }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            var translated = new Dictionary<long, SmChange>();
            foreach (var kv in pending)
            {
                var item = new SmChange();
                if (kv.Value.Has("Name")) item["name"] = kv.Value.Get("Name");
                if (kv.Value.Has("Categories")) item["cats"] = kv.Value.Get("Categories");
                if (kv.Value.Has("Logic")) item["logic"] = S(kv.Value.Get("Logic")).Trim().ToUpperInvariant();
                if (kv.Value.Has("Rules")) item["rules"] = S(kv.Value.Get("Rules")).Replace("|", "\n");
                translated[kv.Key] = item;
            }
            return SmFilters.WriteFilterChanges(doc, rows, translated, created);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return SmFilters.MergeFilters(doc, result.Keep, result.Drop, result.Overrides, result.Delete);
        }
    }

    // ===================================================================== Line styles
    public sealed class SmLinePanel : SmPanel
    {
        public SmLinePanel(SmWindow app) : base(app) { }

        public override string Key { get { return "lines"; } }
        public override string TabTitle { get { return "Line Styles"; } }
        public override string IconFile { get { return "tab_lines.png"; } }
        public override string Thing { get { return "line style"; } }
        public override string SheetName { get { return "Line Styles"; } }
        public override IList<SmDupRule> DupRules { get { return new[] { R("Weight", "Line weight"), R("Colour", "Line colour"), R("Pattern", "Line pattern") }; } }
        public override Tuple<string[], string[]> RevitDialogs { get { return Tuple.Create(new[] { "LineStyles" }, new[] { "Line Styles" }); } }
        public override string DeleteWarning
        {
            get
            {
                return "Revit deletes every line drawn with a line style when the style itself is deleted. Merge them onto another style " +
                       "first if you want to keep the geometry.";
            }
        }

        static readonly SmCol[] Cols =
        {
            C("Line Style Name", "Name", 260, true, 38),
            C("Weight", "Weight", 70, true),
            C("Colour (R,G,B)", "Colour", 120, true),
            C("Line Pattern", "Pattern", 170, true, 24),
            C("Uses", "Uses", 70, isInt: true),
            C("Status", "Status", 120),
            C("Line Style Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Weight", "Line weight is a whole number from 1 to 16."),
                    N("Colour", "Colour is \"R,G,B\" with each channel 0-255."),
                    N("Line Pattern", "Use the exact pattern name as it appears in the project, or Solid."),
                    N("Built in styles", "Revit built-in line styles are read only and cannot be deleted."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmStyles.GatherLineStyles(doc); }

        public override List<string> ImpactLines(List<SmRow> rows)
        {
            return rows.Select(r => r.Name + "   -   " + (r.Usage ?? 0) + " curve(s) drawn with this style will be deleted").ToList();
        }

        public override string MergeSummary(SmRow row)
        {
            return "weight " + V(row, "Weight") + ", colour " + V(row, "Colour") + ", pattern " + V(row, "Pattern");
        }

        static string V(SmRow row, string column)
        {
            return row.Values.ContainsKey(column) ? row.Value(column) : "-";
        }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmStyles.WriteLineChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return InTransaction(doc, "RevoBIM - Merge Line Styles", () => SmStyles.MergeLineStyles(doc, rows, result.Keep, result.Drop, result.Delete));
        }
    }

    // ===================================================================== Text styles
    public sealed class SmTextPanel : SmPanel
    {
        public SmTextPanel(SmWindow app) : base(app) { }

        public override string Key { get { return "text"; } }
        public override string TabTitle { get { return "Text Styles"; } }
        public override string IconFile { get { return "tab_text.png"; } }
        public override string Thing { get { return "text style"; } }
        public override string SheetName { get { return "Text Styles"; } }
        public override IList<SmDupRule> DupRules
        {
            get
            {
                return new[]
                {
                    R("Font", "Font"), R("Size", "Text size"), R("Width", "Width factor"), R("Bold", "Bold"), R("Italic", "Italic"),
                    R("Underline", "Underline"), R("Colour", "Colour"), R("LineWeight", "Line weight"),
                    R("Background", "Background (opaque / transparent)"), R("ShowBorder", "Show border"),
                    R("LeaderOffset", "Leader / border offset"), R("TabSize", "Tab size"), R("Arrowhead", "Leader arrowhead"),
                };
            }
        }
        public override string DeleteWarning
        {
            get
            {
                return "Revit deletes every text note that uses a text style when the style itself is deleted. Merge them onto another " +
                       "style first if you want to keep the notes.";
            }
        }

        static readonly SmCol[] Cols =
        {
            C("Text Style Name", "Name", 230, true, 38),
            C("Font", "Font", 150, true, 24),
            C("Size", "Size", 80, true),
            C("Width Factor", "Width", 85, true),
            C("Bold", "Bold", 60, true, choices: true),
            C("Italic", "Italic", 60, true, choices: true),
            C("Underline", "Underline", 75, true, choices: true),
            C("Colour (R,G,B)", "Colour", 110, true),
            C("Line Weight", "LineWeight", 85, true),
            C("Background", "Background", 105, true, choices: true),
            C("Show Border", "ShowBorder", 90, true, choices: true),
            C("Leader/Border Offset", "LeaderOffset", 130, true),
            C("Tab Size", "TabSize", 80, true),
            C("Leader Arrowhead", "Arrowhead", 160, true, 24, choices: true),
            C("Uses", "Uses", 60, isInt: true),
            C("Status", "Status", 100),
            C("Text Style Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Size", "Type the size the way Revit shows it, for example 2.5 mm."),
                    N("Bold / Italic / Underline", "Yes or No."),
                    N("Width Factor", "A plain number, for example 0.8."),
                    N("Colour", "R,G,B with each channel 0-255."),
                    N("Background", "Opaque or Transparent."),
                    N("Show Border", "Yes or No."),
                    N("Line Weight", "A whole number from 1 to 16."),
                    N("Leader Arrowhead", "The exact arrowhead name from the project, or (none)."),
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
            return SmStyles.GatherTextStyles(doc);
        }

        public override IList<string> ChoicesFor(string name)
        {
            if (name == "Bold" || name == "Italic" || name == "Underline" || name == "ShowBorder") return SmStyles.YesNoChoices;
            if (name == "Background") return SmStyles.BackgroundChoices;
            if (name == "Arrowhead") return new[] { NoValue }.Concat((ArrowheadNames ?? new List<string>()).Where(n => n.Length > 0)).ToList();
            return new List<string>();
        }

        public override bool CanEdit(SmRow row, SmCol col)
        {
            if (!col.Edit) return false;
            if (col.Name == "Name") return true;
            return row.Editable == null || row.Editable.Contains(col.Name);
        }

        public override List<string> ImpactLines(List<SmRow> rows)
        {
            return rows.Select(r => r.Name + "   -   " + (r.Usage ?? 0) + " text note(s) using this style will be deleted").ToList();
        }

        public override string MergeSummary(SmRow row)
        {
            return row.Value("Font") + " " + row.Value("Size") + ", width " + row.Value("Width");
        }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmStyles.WriteTextChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return InTransaction(doc, "RevoBIM - Merge Text Styles", () => SmStyles.MergeTextStyles(doc, rows, result.Keep, result.Drop, result.Delete));
        }
    }

    // ===================================================================== Dimension styles
    public sealed class SmDimensionPanel : SmPanel
    {
        public SmDimensionPanel(SmWindow app) : base(app) { }

        /// <summary>Dimension type properties, text first; each carries the label Revit prints as a fallback.</summary>
        public static readonly SmField[] DimFields =
        {
            new SmField("Font", new[] { "TEXT_FONT" }, "string", "Text Font"),
            new SmField("Size", new[] { "TEXT_SIZE" }, "valuestring", "Text Size"),
            new SmField("Width", new[] { "TEXT_WIDTH_SCALE" }, "double", "Width Factor"),
            new SmField("Bold", new[] { "TEXT_STYLE_BOLD" }, "bool", "Bold"),
            new SmField("Italic", new[] { "TEXT_STYLE_ITALIC" }, "bool", "Italic"),
            new SmField("Underline", new[] { "TEXT_STYLE_UNDERLINE" }, "bool", "Underline"),
            new SmField("Background", new[] { "DIM_TEXT_BACKGROUND", "TEXT_BACKGROUND" }, "enum", "Text Background"),
            new SmField("Colour", new[] { "LINE_COLOR" }, "colour", "Color", "Colour"),
            new SmField("TextOffset", new[] { "TEXT_DIST_TO_LINE", "DIM_STYLE_TEXT_DIST_TO_LINE" }, "valuestring", "Text Offset"),
            new SmField("ReadConvention", new[] { "DIM_STYLE_READ_CONVENTION" }, "enum", "Read Convention"),
            new SmField("SuppressSpaces", new[] { "DIM_STYLE_SUPPRESS_SPACES" }, "bool", "Suppress Spaces"),
            new SmField("Units", new[] { "DIM_STYLE_LENGTH_UNITS_FORMAT" }, "readonly", "Units Format"),
            new SmField("ShowOpening", new[] { "DIM_STYLE_SHOW_OPENING_HEIGHT" }, "bool", "Show Opening Height"),
            new SmField("TickMark", new[] { "DIM_LEADER_ARROWHEAD", "DIM_STYLE_TICK_MARK" }, "arrow", "Tick Mark"),
            new SmField("InteriorTick", new[] { "DIM_STYLE_INTERIOR_TICK_MARK" }, "arrow", "Interior Tick Mark"),
            new SmField("LineWeight", new[] { "DIM_STYLE_DIM_LINE_WEIGHT", "LINE_PEN" }, "int", "Line Weight"),
            new SmField("TickWeight", new[] { "DIM_STYLE_TICK_MARK_PEN", "DIM_STYLE_TICK_MARK_LINE_WEIGHT" }, "int", "Tick Mark Line Weight"),
            new SmField("DimExt", new[] { "DIM_STYLE_DIM_LINE_EXTENSION" }, "valuestring", "Dimension Line Extension"),
            new SmField("WitnessControl", new[] { "DIM_STYLE_WITNS_LINE_CNTRL" }, "enum", "Witness Line Control"),
            new SmField("WitnessGap", new[] { "DIM_STYLE_WITNESS_LINE_GAP_TO_ELEMENT" }, "valuestring", "Witness Line Gap to Element"),
            new SmField("WitnessExt", new[] { "DIM_STYLE_WITNESS_LINE_EXTENSION" }, "valuestring", "Witness Line Extension"),
            new SmField("Centreline", new[] { "DIM_STYLE_CENTERLINE_SYMBOL" }, "readonly", "Centerline Symbol"),
        };

        public override IList<SmField> Fields { get { return DimFields; } }
        public override string Key { get { return "dimensions"; } }
        public override string TabTitle { get { return "Dimension Styles"; } }
        public override string IconFile { get { return "tab_dims.png"; } }
        public override string Thing { get { return "dimension style"; } }
        public override string SheetName { get { return "Dimension Styles"; } }
        public override IList<SmDupRule> DupRules
        {
            get
            {
                return new[]
                {
                    R("Font", "Text font"), R("Size", "Text size"), R("Width", "Width factor"), R("Bold", "Bold"), R("Italic", "Italic"),
                    R("Underline", "Underline"), R("Background", "Text background (opaque / transparent)"), R("Colour", "Colour"),
                    R("TextOffset", "Text offset"), R("ReadConvention", "Read convention"), R("SuppressSpaces", "Suppress spaces"),
                    R("Units", "Units format"), R("ShowOpening", "Show opening height", false), R("TickMark", "Tick mark"),
                    R("InteriorTick", "Interior tick mark"), R("LineWeight", "Dimension line weight"), R("TickWeight", "Tick mark line weight"),
                    R("DimExt", "Dimension line extension"), R("WitnessControl", "Witness line control"), R("WitnessGap", "Witness line gap"),
                    R("WitnessExt", "Witness line extension"), R("Centreline", "Centreline symbol", false),
                };
            }
        }
        public override string DeleteWarning
        {
            get
            {
                return "Revit deletes every dimension that uses a dimension style when the style itself is deleted. Merge them onto another " +
                       "style first if you want to keep the dimensions.";
            }
        }

        static readonly SmCol[] Cols =
        {
            C("Dimension Style Name", "Name", 230, true, 38),
            C("Text Font", "Font", 140, true, 22),
            C("Text Size", "Size", 80, true),
            C("Width Factor", "Width", 85, true),
            C("Bold", "Bold", 60, true, choices: true),
            C("Italic", "Italic", 60, true, choices: true),
            C("Underline", "Underline", 75, true, choices: true),
            C("Text Background", "Background", 115, true, choices: true),
            C("Colour (R,G,B)", "Colour", 110, true),
            C("Text Offset", "TextOffset", 90, true),
            C("Read Convention", "ReadConvention", 130, true, choices: true),
            C("Suppress Spaces", "SuppressSpaces", 110, true, choices: true),
            C("Units Format", "Units", 120, xl: 22),
            C("Show Opening Height", "ShowOpening", 135, true, choices: true),
            C("Tick Mark", "TickMark", 150, true, 22, choices: true),
            C("Interior Tick Mark", "InteriorTick", 150, true, 22, choices: true),
            C("Line Weight", "LineWeight", 85, true),
            C("Tick Weight", "TickWeight", 85, true),
            C("Dim Line Extension", "DimExt", 125, true),
            C("Witness Line Control", "WitnessControl", 140, true, choices: true),
            C("Witness Gap", "WitnessGap", 90, true),
            C("Witness Extension", "WitnessExt", 115, true),
            C("Centreline Symbol", "Centreline", 130),
            C("Uses", "Uses", 60, isInt: true),
            C("Status", "Status", 90),
            C("Dimension Style Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Sizes and distances", "Type them the way Revit shows them, for example 2.5 mm."),
                    N("Bold / Italic / Underline", "Yes or No."),
                    N("Width Factor", "A plain number, for example 0.8."),
                    N("Weights", "Whole numbers 1-16."),
                    N("Units Format", "Read only here - open the type in Revit to change it."),
                    N("Tick marks", "The exact arrowhead name from the project, or (none)."),
                    N("Colour", "R,G,B with each channel 0-255. It colours the text and the lines."),
                    N("Blank cells", "That setting is not on this kind of dimension type - a radial or spot type carries different ones to a linear type."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage)
        {
            LoadLookups(doc);
            return SmStyles.GatherTypeStyles(doc, typeof(DimensionType), DimFields, typeof(Dimension));
        }

        public override List<string> ImpactLines(List<SmRow> rows)
        {
            return rows.Select(r => r.Name + "   -   " + (r.Usage ?? 0) + " dimension(s) using this style will be deleted").ToList();
        }

        public override string MergeSummary(SmRow row)
        {
            return row.Value("Font") + " " + row.Value("Size") + ", tick " + row.Value("TickMark");
        }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmStyles.WriteTypeChanges(doc, rows, pending, DimFields);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return InTransaction(doc, "RevoBIM - Merge Dimension Styles",
                () => SmStyles.MergeTypeStyles(doc, rows, result.Keep, result.Drop, typeof(Dimension), "dimension", result.Delete));
        }
    }

    // ===================================================================== Object styles
    public sealed class SmObjectStylePanel : SmPanel
    {
        public SmObjectStylePanel(SmWindow app) : base(app) { }

        public override string Key { get { return "objects"; } }
        public override string TabTitle { get { return "Object Styles"; } }
        public override string IconFile { get { return "tab_objects.png"; } }
        public override string Thing { get { return "object style"; } }
        public override string SheetName { get { return "Object Styles"; } }
        public override bool NeedsAnalysis { get { return true; } }
        public override Tuple<string[], string[]> RevitDialogs { get { return Tuple.Create(new[] { "ObjectStyles" }, new[] { "Object Styles" }); } }
        public override IList<SmDupRule> DupRules
        {
            get
            {
                return new[]
                {
                    R("ProjWeight", "Projection line weight"), R("CutWeight", "Cut line weight"), R("Colour", "Line colour"),
                    R("ProjPattern", "Projection line pattern"), R("CutPattern", "Cut line pattern"), R("Material", "Material", false),
                };
            }
        }
        public override string DeleteWarning
        {
            get
            {
                return "Deleting a custom subcategory does NOT delete geometry: the elements on it revert to the parent category style, " +
                       "exactly as if you had merged them into the parent. The one exception is a subcategory that came in with an import, " +
                       "where the imported geometry goes with it.";
            }
        }

        protected override string DupScope(SmRow row) { return SmObjects.Parent(row).ToLowerInvariant(); }
        protected override string DupRulesNote() { return "Always within the same parent category"; }

        static readonly SmCol[] Cols =
        {
            C("Object Style", "FullName", 250, xl: 40),
            C("Name", "Name", 170, true, 28),
            C("Parent Category", "Parent", 150, xl: 26),
            C("Type", "Kind", 130, xl: 20),
            C("Projection Weight", "ProjWeight", 90, true),
            C("Cut Weight", "CutWeight", 80, true),
            C("Line Colour (R,G,B)", "Colour", 115, true),
            C("Projection Pattern", "ProjPattern", 135, true, 22),
            C("Cut Pattern", "CutPattern", 125, true, 22),
            C("Material", "Material", 150, true, 26),
            C("Uses", "Uses", 60),
            C("Status", "Status", 110),
            C("Category Id", "ElemId", 95),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Weights", "Whole numbers 1-16. Blank means inherit from the parent category."),
                    N("Colour", "Line colour is \"R,G,B\" with each channel 0-255."),
                    N("Patterns", "Use the exact line pattern name from the project, or Solid."),
                    N("Material", "Use the exact material name from the project."),
                    N("Uses", "\"?\" means not yet analysed, \"-\" means Revit will not report usage for that built-in style."),
                    N("Categories", "Revit categories and its own built-in subcategories cannot be renamed or deleted, but they can be merge targets."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmObjects.GatherObjectStyles(doc); }

        protected override List<string> Analyze(Document doc, List<SmRow> rows, out Dictionary<long, SmObjects.Analysis> results)
        {
            return SmObjects.AnalyzeObjectStyles(doc, Rows, rows, out results, (d, t, x) => Progress(d, t, x));
        }

        public override bool CanEdit(SmRow row, SmCol col)
        {
            if (!col.Edit) return false;
            if (col.Name == "Name") return !row.Builtin;
            return true;
        }

        /// <summary>Built-in categories and subcategories are valid targets, which is how a stray subcategory is folded back.</summary>
        protected override List<SmRow> MergeTargets()
        {
            var parents = new HashSet<string>(SelectedRows().Where(r => !SmObjects.IsCategory(r)).Select(SmObjects.Parent));
            if (parents.Count != 1) return Rows.ToList();
            string parent = parents.First();
            return Rows.Where(r => SmObjects.Parent(r) == parent || (SmObjects.IsCategory(r) && r.Name == parent)).ToList();
        }

        public override List<string> ImpactLines(List<SmRow> rows)
        {
            return rows.Select(r => r.Name + "   -   " + (r.Usage == null ? "not analysed, usage unknown"
                                                                           : r.Usage + " element(s) will revert to the \"" + SmObjects.Parent(r) + "\" category style")).ToList();
        }

        public override string MergeSummary(SmRow row)
        {
            Func<string, string> v = c => row.Values.ContainsKey(c) ? row.Value(c) : "-";
            return "proj " + v("ProjWeight") + " / cut " + v("CutWeight") + ", colour " + v("Colour");
        }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmObjects.WriteObjectStyleChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            // no transaction here: EditFamily and LoadFamily refuse to run with one open
            return SmObjects.MergeObjectStyles(doc, rows, result.Keep, result.Drop, result.Delete,
                                               (d, t, x) => Progress(d, t, x)).Lines;
        }

        protected override void OnAnalyze()
        {
            var rows = SelectedRows().Where(r => !r.Builtin).ToList();
            if (rows.Count == 0)
            {
                Log("Select the object styles you want to analyse first.");
                return;
            }
            if (!ConfirmLongRun("Counting what uses " + rows.Count + " object style(s) means opening every family of the parent category, " +
                                "and any family nested inside them."))
            {
                Log("Analysis cancelled.");
                return;
            }
            StartAnalyze(rows);
        }

        protected override void OnMerge()
        {
            if (App.PendingCount() > 0)
            {
                Log("Apply or discard staged changes before merging.");
                return;
            }
            var rows = SelectedRows().Where(r => !r.Builtin).ToList();
            if (rows.Count == 0)
            {
                Log("Select the custom subcategories you want to merge away. Revit categories and built-in subcategories can be the target " +
                    "of a merge but cannot themselves be merged away.");
                return;
            }
            var parents = new HashSet<string>(rows.Select(SmObjects.Parent));
            if (parents.Count > 1)
            {
                Log("Those subcategories belong to different categories (" + string.Join(", ", parents.Where(p => p.Length > 0).OrderBy(p => p, StringComparer.Ordinal)) +
                    "). Revit can only merge subcategories that share a parent category.");
                return;
            }
            if (rows.Any(r => r.Usage == null))
            {
                Log("Analyze the selected subcategories first, so you can see what will move before anything is written.");
                return;
            }
            var dialog = new SmMergeDialog(App.Window, rows, Thing, false, MergeSummary, MergeTargets());
            SmMergeChoice result = dialog.Show();
            if (result == null)
            {
                Log("Merge cancelled.");
                return;
            }
            List<SmRow> drops;
            if (rows.Any(r => r.Id == result.Keep))
            {
                drops = rows.Where(r => r.Id != result.Keep).ToList();
            }
            else
            {
                drops = rows.ToList();
                result.Drop = drops.Select(r => r.Id).ToList();
            }
            if (drops.Count == 0)
            {
                Log("Nothing to merge - the target is the only style selected.");
                return;
            }
            SmRow keepRow = RowById(result.Keep);
            string keepName = keepRow != null ? keepRow.Name : "";
            int moving = drops.Sum(r => r.Usage ?? 0);
            var confirm = new SmConfirmDeleteDialog(App.Window, "Confirm object style merge",
                "Merging subcategories edits and reloads families.",
                "Subcategory assignment lives inside each family, so every \"" + parents.First() + "\" family - and any family nested inside " +
                "them - has to be opened, repointed onto \"" + keepName + "\" and loaded back over itself. About " + moving + " element(s) will " +
                "move. This can take a while and cannot be undone with a single Ctrl+Z, so save or sync first.",
                ImpactLines(drops), "MERGE AND RELOAD FAMILIES");
            if (!confirm.Show())
            {
                Log("Merge cancelled.");
                return;
            }
            App.SetBusy(true);
            Log("Merging " + result.Drop.Count + " subcategory(ies) - editing and reloading families...");
            QueueMerge(result);
        }

        protected override void OnDelete()
        {
            var rows = SelectedRows().Where(r => !r.Builtin).ToList();
            if (rows.Any(r => r.Usage == null))
            {
                Log("Analyze the selected subcategories first, so the confirmation can tell you how many elements will revert to the parent style.");
                return;
            }
            base.OnDelete();
        }
    }

    // ===================================================================== Materials
    public sealed class SmMaterialPanel : SmPanel
    {
        public SmMaterialPanel(SmWindow app) : base(app) { }

        public override string Key { get { return "materials"; } }
        public override string TabTitle { get { return "Materials"; } }
        public override string IconFile { get { return "tab_materials.png"; } }
        public override string Thing { get { return "material"; } }
        public override string SheetName { get { return "Materials"; } }
        public override Tuple<string[], string[]> RevitDialogs { get { return Tuple.Create(new[] { "Materials" }, new[] { "Material Browser", "Materials" }); } }
        public override IList<SmDupRule> DupRules
        {
            get
            {
                return new[]
                {
                    R("Colour", "Shading colour"), R("Transparency", "Transparency"), R("SurfacePattern", "Surface pattern"),
                    R("SurfaceColour", "Surface pattern colour"), R("CutPattern", "Cut pattern"), R("CutColour", "Cut pattern colour"),
                    R("Shininess", "Shininess", false), R("Smoothness", "Smoothness", false), R("Class", "Material class", false),
                    R("Category", "Material category", false),
                };
            }
        }
        public override string DeleteWarning
        {
            get
            {
                return "Anything painted or built with a deleted material falls back to the category material. Merge onto another material " +
                       "first to keep the appearance.";
            }
        }

        static readonly SmCol[] Cols =
        {
            C("Material Name", "Name", 230, true, 40),
            C("Class", "Class", 120, true, 20),
            C("Category", "Category", 120, true, 20),
            C("Shading Colour (R,G,B)", "Colour", 130, true),
            C("Transparency", "Transparency", 90, true),
            C("Shininess", "Shininess", 80, true),
            C("Smoothness", "Smoothness", 85, true),
            C("Surface Pattern", "SurfacePattern", 140, true, 22),
            C("Surface Colour", "SurfaceColour", 110, true),
            C("Cut Pattern", "CutPattern", 140, true, 22),
            C("Cut Colour", "CutColour", 110, true),
            C("Uses", "Uses", 60, isInt: true),
            C("Status", "Status", 90),
            C("Material Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Colours", "All colours are \"R,G,B\" with each channel 0-255."),
                    N("Transparency", "0-100. Shininess is 0-128, Smoothness is 0-100."),
                    N("Patterns", "Use the exact fill pattern name from the project."),
                    N("Appearance assets", "Rendering assets are not editable here - use Revit's Material Browser."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmObjects.GatherMaterials(doc); }

        public override List<string> ImpactLines(List<SmRow> rows)
        {
            return rows.Select(r => r.Name + "   -   used by " + (r.Usage ?? 0) + " element(s), which will fall back to their category material").ToList();
        }

        public override string MergeSummary(SmRow row)
        {
            Func<string, string> v = c => row.Values.ContainsKey(c) ? row.Value(c) : "-";
            return "colour " + v("Colour") + ", surface " + v("SurfacePattern");
        }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmObjects.WriteMaterialChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return InTransaction(doc, "RevoBIM - Merge Materials", () => SmObjects.MergeMaterials(doc, rows, result.Keep, result.Drop, result.Delete));
        }
    }

    // ===================================================================== Line patterns
    public sealed class SmLinePatternPanel : SmPanel
    {
        public SmLinePatternPanel(SmWindow app) : base(app) { }

        public override string Key { get { return "linepatterns"; } }
        public override string TabTitle { get { return "Line Patterns"; } }
        public override string NavLabel { get { return "Line\nPatterns"; } }
        public override string IconFile { get { return "tab_linepatterns.png"; } }
        public override string Thing { get { return "line pattern"; } }
        public override string SheetName { get { return "Line Patterns"; } }
        public override IList<SmDupRule> DupRules { get { return new[] { R("Segments", "Dashes, dots and spaces") }; } }
        public override Tuple<string[], string[]> RevitDialogs { get { return Tuple.Create(new[] { "LinePatterns" }, new[] { "Line Patterns" }); } }
        public override string DeleteWarning
        {
            get { return "Anything drawn with a deleted line pattern falls back to a solid line. Merge onto another pattern first to keep the appearance."; }
        }

        static readonly SmCol[] Cols =
        {
            C("Line Pattern Name", "Name", 260, true, 40),
            C("Segments", "Segments", 300, xl: 46, wrap: true),
            C("Uses", "Uses", 70, isInt: true),
            C("Status", "Status", 110),
            C("Line Pattern Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Segments", "Read only - segment lengths are edited in Revit."),
                    N("Uses", "How many categories and subcategories draw with the pattern."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmMore.GatherLinePatterns(doc); }
        public override string MergeSummary(SmRow row) { return row.Value("Segments"); }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmMore.WriteNamedElementChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return SmMore.MergeByRepoint(doc, rows, result.Keep, result.Drop, "line pattern", result.Delete, SmMore.RepointCategoryLinePatterns).Lines;
        }
    }

    // ===================================================================== Filled regions
    public sealed class SmFilledRegionPanel : SmPanel
    {
        public SmFilledRegionPanel(SmWindow app) : base(app) { }

        public override string Key { get { return "filledregions"; } }
        public override string TabTitle { get { return "Filled Regions"; } }
        public override string NavLabel { get { return "Filled\nRegions"; } }
        public override string IconFile { get { return "tab_filledregions.png"; } }
        public override string Thing { get { return "filled region type"; } }
        public override string SheetName { get { return "Filled Regions"; } }
        public override IList<SmDupRule> DupRules
        {
            get
            {
                return new[]
                {
                    R("Foreground", "Foreground pattern"), R("ForeColour", "Foreground colour"), R("Background", "Background pattern"),
                    R("BackColour", "Background colour"), R("Masking", "Masking"), R("Weight", "Line weight", false),
                    R("Boundary", "Boundary line style", false),
                };
            }
        }
        public override string DeleteWarning
        {
            get { return "Revit deletes every filled region drawn with a type when the type itself is deleted. Merge them onto another type first."; }
        }

        static readonly SmCol[] Cols =
        {
            C("Filled Region Type", "Name", 230, true, 38),
            C("Foreground Pattern", "Foreground", 160, xl: 24),
            C("Foreground Colour", "ForeColour", 115),
            C("Background Pattern", "Background", 160, xl: 24),
            C("Background Colour", "BackColour", 115),
            C("Masking", "Masking", 70),
            C("Line Weight", "Weight", 80),
            C("Boundary Line Style", "Boundary", 160, xl: 24),
            C("Uses", "Uses", 60, isInt: true),
            C("Status", "Status", 100),
            C("Filled Region Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get { return new[] { N("Patterns and colours", "Read only in this first release - edit them in Revit type properties. Names can be changed here.") }; }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmMore.GatherFilledRegions(doc); }

        public override string MergeSummary(SmRow row)
        {
            Func<string, string> v = c => row.Values.ContainsKey(c) ? row.Value(c) : "-";
            return v("Foreground") + " / " + v("Background");
        }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmMore.WriteNamedElementChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return InTransaction(doc, "RevoBIM - Merge Filled Regions",
                () => SmStyles.MergeTypeStyles(doc, rows, result.Keep, result.Drop, typeof(FilledRegion), "filled region", result.Delete));
        }
    }

    // ===================================================================== Fill patterns
    public sealed class SmFillPatternPanel : SmPanel
    {
        public SmFillPatternPanel(SmWindow app) : base(app) { }

        public override string Key { get { return "fillpatterns"; } }
        public override string TabTitle { get { return "Fill Patterns"; } }
        public override string NavLabel { get { return "Fill\nPatterns"; } }
        public override string IconFile { get { return "tab_fillpatterns.png"; } }
        public override string Thing { get { return "fill pattern"; } }
        public override string SheetName { get { return "Fill Patterns"; } }
        public override IList<SmDupRule> DupRules
        {
            get
            {
                return new[]
                {
                    R("Definition", "Pattern lines (angle, spacing, dashes)"), R("Target", "Drafting or model"), R("Orientation", "Orientation in host"),
                };
            }
        }
        public override Tuple<string[], string[]> RevitDialogs { get { return Tuple.Create(new[] { "FillPatterns" }, new[] { "Fill Patterns" }); } }
        public override string DeleteWarning
        {
            get { return "Materials and filled regions using a deleted fill pattern lose it and fall back to no pattern. Merge first to keep the appearance."; }
        }

        static readonly SmCol[] Cols =
        {
            C("Fill Pattern Name", "Name", 260, true, 40),
            C("Target", "Target", 110),
            C("Orientation", "Orientation", 140, xl: 22),
            C("Grid Lines", "Grids", 75, isInt: true),
            C("Pattern Lines (angle @ spacing mm)", "Definition", 260, xl: 46, wrap: true),
            C("Uses", "Uses", 70, isInt: true),
            C("Status", "Status", 110),
            C("Fill Pattern Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Uses", "How many material and filled region slots reference the pattern."),
                    N("Target", "Drafting patterns scale with the view; model patterns do not."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmMore.GatherFillPatterns(doc); }
        public override string MergeSummary(SmRow row) { return row.Value("Target") + ", " + row.Value("Orientation"); }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmMore.WriteNamedElementChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return SmMore.MergeByRepoint(doc, rows, result.Keep, result.Drop, "fill pattern", result.Delete, SmMore.RepointFillPatterns).Lines;
        }
    }

    // ===================================================================== Appearance assets
    public sealed class SmAppearanceAssetPanel : SmPanel
    {
        public SmAppearanceAssetPanel(SmWindow app) : base(app) { }

        public override string Key { get { return "assets"; } }
        public override string TabTitle { get { return "Material Appearance Assets"; } }
        public override string NavLabel { get { return "Material\nAppearance Assets"; } }
        public override string IconFile { get { return "tab_assets.png"; } }
        public override string Thing { get { return "appearance asset"; } }
        public override string SheetName { get { return "Appearance Assets"; } }
        public override IList<SmDupRule> DupRules { get { return new[] { R("Settings", "Every appearance setting"), R("Schema", "Asset type") }; } }
        public override string DeleteWarning
        {
            get { return "A material whose appearance asset is deleted loses its rendering appearance. Merge onto another asset first."; }
        }

        static readonly SmCol[] Cols =
        {
            C("Appearance Asset", "Name", 300, true, 44),
            C("Asset Schema", "Schema", 220, xl: 30),
            C("Settings Compared", "Properties", 120, isInt: true),
            C("Materials Using It", "Uses", 110, isInt: true),
            C("Status", "Status", 110),
            C("Asset Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get { return new[] { N("Editing", "Only the name can be changed here - the asset itself is edited in Revit's Material Browser.") }; }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmMore.GatherAppearanceAssets(doc); }
        public override string MergeSummary(SmRow row) { return row.Value("Schema"); }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmMore.WriteNamedElementChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return SmMore.MergeByRepoint(doc, rows, result.Keep, result.Drop, "appearance asset", result.Delete, SmMore.RepointAppearanceAssets).Lines;
        }
    }

    // ===================================================================== View templates
    public sealed class SmViewTemplatePanel : SmPanel
    {
        public SmViewTemplatePanel(SmWindow app) : base(app) { }

        public override bool AllowDuplicates { get { return false; } }
        public override string Key { get { return "viewtemplates"; } }
        public override string TabTitle { get { return "View Templates"; } }
        public override string NavLabel { get { return "View\nTemplates"; } }
        public override string IconFile { get { return "tab_viewtemplates.png"; } }
        public override string Thing { get { return "view template"; } }
        public override string SheetName { get { return "View Templates"; } }
        public override string DeleteWarning
        {
            get { return "Views driven by a deleted template keep their current settings but stop being controlled. No views are deleted."; }
        }

        static readonly SmCol[] Cols =
        {
            C("View Template", "Name", 280, true, 44),
            C("View Type", "ViewType", 150, xl: 22),
            C("Parameters Controlled", "Controlled", 140),
            C("Views Using It", "Uses", 100, isInt: true),
            C("Status", "Status", 100),
            C("Template Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Editing", "Only the name can be changed here - the settings themselves are edited in Revit."),
                    N("Duplicates", "Templates are not compared for identical settings in this first release; the duplicate columns stay blank."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmMore.GatherViewTemplates(doc); }
        public override string MergeSummary(SmRow row) { return row.Value("ViewType") + ", " + row.Value("Controlled") + " controlled"; }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmMore.WriteNamedElementChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return SmMore.MergeByRepoint(doc, rows, result.Keep, result.Drop, "view template", result.Delete, SmMore.RepointViewTemplates, false).Lines;
        }
    }

    // ===================================================================== Viewports
    public sealed class SmViewportPanel : SmPanel
    {
        public SmViewportPanel(SmWindow app) : base(app) { }

        public override IList<SmField> Fields { get { return SmMore.ViewportFields; } }
        public override string Key { get { return "viewports"; } }
        public override string TabTitle { get { return "Viewports"; } }
        public override string NavLabel { get { return "Viewports"; } }
        public override string IconFile { get { return "tab_viewports.png"; } }
        public override string Thing { get { return "viewport type"; } }
        public override string SheetName { get { return "Viewports"; } }
        public override IList<SmDupRule> DupRules
        {
            get
            {
                return new[]
                {
                    R("TitleType", "Title family"), R("ShowTitle", "Show title"), R("ShowExtension", "Show extension line"),
                    R("LineWeight", "Line weight"), R("Colour", "Line colour"), R("LinePattern", "Line pattern"),
                };
            }
        }
        public override string DeleteWarning
        {
            get { return "Revit will not delete a viewport type that is still in use. Merge the placed views onto another type first."; }
        }

        static readonly SmCol[] Cols =
        {
            C("Viewport Type", "Name", 260, true, 42),
            C("Title Family", "TitleType", 200, xl: 28),
            C("Show Title", "ShowTitle", 130, true, choices: true),
            C("Show Extension Line", "ShowExtension", 135, true, choices: true),
            C("Line Weight", "LineWeight", 85, true),
            C("Line Colour (R,G,B)", "Colour", 125, true),
            C("Line Pattern", "LinePattern", 140, true, 22, choices: true),
            C("Views Placed", "Uses", 95, isInt: true),
            C("Sheets", "Sheets", 70, isInt: true),
            C("Other Settings", "Other", 260, xl: 50, wrap: true),
            C("Status", "Status", 100),
            C("Viewport Type Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Show Title", "As Revit words it - for example Yes, No, If Not Default."),
                    N("Line Pattern", "The exact line pattern name from the project, or Solid."),
                    N("Title Family", "Read only here - pick the title family in Revit."),
                    N("Sheets", "How many sheets the views placed with this type sit on. Hover the merge window to see which."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage)
        {
            LoadLookups(doc);
            return SmMore.GatherViewports(doc);
        }

        public override string MergeSummary(SmRow row)
        {
            return row.Value("TitleType") + ", title " + row.Value("ShowTitle") + ", on " + (row.Values.ContainsKey("Sheets") ? row.Value("Sheets") : "0") + " sheet(s)";
        }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmStyles.WriteTypeChanges(doc, rows, pending, SmMore.ViewportFields);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return InTransaction(doc, "RevoBIM - Merge Viewport Types",
                () => SmStyles.MergeTypeStyles(doc, rows, result.Keep, result.Drop, typeof(Viewport), "viewport", result.Delete));
        }
    }

    // ===================================================================== Scope boxes
    public sealed class SmScopeBoxPanel : SmPanel
    {
        public SmScopeBoxPanel(SmWindow app) : base(app) { }

        public override bool AllowDuplicates { get { return false; } }
        public override string Key { get { return "scopeboxes"; } }
        public override string TabTitle { get { return "Scope Boxes"; } }
        public override string NavLabel { get { return "Scope\nBoxes"; } }
        public override string IconFile { get { return "tab_scopeboxes.png"; } }
        public override string Thing { get { return "scope box"; } }
        public override string SheetName { get { return "Scope Boxes"; } }
        public override string DeleteWarning
        {
            get { return "Views cropped to a deleted scope box lose that crop, and datums scoped to it revert to their own extents. No views are deleted."; }
        }

        static readonly SmCol[] Cols =
        {
            C("Scope Box Name", "Name", 300, true, 44),
            C("Views and Datums Using It", "Uses", 160, isInt: true),
            C("Status", "Status", 110),
            C("Scope Box Id", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get { return new[] { N("Extents", "A scope box has no properties beyond its name and its extents, which are set by dragging it in a view.") }; }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmMore.GatherScopeBoxes(doc); }
        public override string MergeSummary(SmRow row) { return (row.Values.ContainsKey("Uses") ? row.Value("Uses") : "0") + " use(s)"; }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmMore.WriteNamedElementChanges(doc, rows, pending);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return SmMore.MergeByRepoint(doc, rows, result.Keep, result.Drop, "scope box", result.Delete).Lines;
        }
    }

    // ===================================================================== Fonts
    public sealed class SmFontPanel : SmPanel
    {
        public SmFontPanel(SmWindow app) : base(app) { }

        public override bool AllowDuplicates { get { return false; } }
        public override string Key { get { return "fonts"; } }
        public override string TabTitle { get { return "Fonts"; } }
        public override string NavLabel { get { return "Fonts"; } }
        public override string IconFile { get { return "tab_fonts.png"; } }
        public override string Thing { get { return "font"; } }
        public override string SheetName { get { return "Fonts"; } }
        public override string DeleteWarning { get { return ""; } }

        static readonly SmCol[] Cols =
        {
            C("Font", "Name", 300, xl: 40),
            C("Text Styles", "TextStyles", 110, isInt: true),
            C("Dimension Styles", "DimStyles", 130, isInt: true),
            C("Total Uses", "Uses", 100, isInt: true),
            C("Status", "Status", 110),
            C("Row Key", "ElemId", 100),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Fonts are not elements", "A font is a piece of text on a style, not something Revit stores as an element, so fonts cannot " +
                                                "be renamed or deleted - only merged, which rewrites the styles that use them."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmMore.GatherFonts(doc); }

        public override string MergeSummary(SmRow row)
        {
            return (row.Values.ContainsKey("TextStyles") ? row.Value("TextStyles") : "0") + " text, " +
                   (row.Values.ContainsKey("DimStyles") ? row.Value("DimStyles") : "0") + " dimension style(s)";
        }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return new SmResult();
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return SmMore.MergeFonts(doc, rows, result.Keep, result.Drop).Lines;
        }

        protected override void OnDelete()
        {
            Log("A font is not a Revit element, so there is nothing to delete. Merge it into another font instead - that rewrites every text and " +
                "dimension style using it, and the font simply stops being referenced.");
        }
    }

    // ===================================================================== Arrowheads
    public sealed class SmArrowheadPanel : SmPanel
    {
        public SmArrowheadPanel(SmWindow app) : base(app) { }

        public override IList<SmField> Fields { get { return SmMore.ArrowFields; } }
        public override string Key { get { return "arrowheads"; } }
        public override string TabTitle { get { return "Arrowheads"; } }
        public override string NavLabel { get { return "Arrowheads"; } }
        public override string IconFile { get { return "tab_arrowheads.png"; } }
        public override string Thing { get { return "arrowhead"; } }
        public override string SheetName { get { return "Arrowheads"; } }
        public override IList<SmDupRule> DupRules
        {
            get
            {
                return new[]
                {
                    R("Style", "Arrow style"), R("Filled", "Fill tick"), R("Closed", "Arrow closed"), R("Angle", "Arrow width angle"),
                    R("TickSize", "Tick size"), R("HeavyEnd", "Heavy end line weight"), R("Centred", "Tick mark centred"),
                };
            }
        }
        public override string DeleteWarning
        {
            get { return "Text, dimension and spot types pointing at a deleted arrowhead fall back to another one. Merge first to control which."; }
        }

        static readonly SmCol[] Cols =
        {
            C("Arrowhead Name", "Name", 230, true, 38),
            C("Arrow Style", "Style", 160, true, 22, choices: true),
            C("Fill Tick", "Filled", 75, true, choices: true),
            C("Arrow Closed", "Closed", 95, true, choices: true),
            C("Arrow Width Angle", "Angle", 125, true),
            C("Tick Size", "TickSize", 90, true),
            C("Heavy End Line Weight", "HeavyEnd", 145, true),
            C("Tick Mark Centred", "Centred", 120, true, choices: true),
            C("Other Settings", "Other", 240, xl: 50, wrap: true),
            C("Types Using It", "Uses", 105, isInt: true),
            C("Status", "Status", 95),
            C("Arrowhead Id", "ElemId", 95),
        };
        public override IList<SmCol> Columns { get { return Cols; } }

        public override IList<Tuple<string, string>> ExcelNotes
        {
            get
            {
                return new[]
                {
                    N("Arrow Style", "As Revit words it, for example Arrow, Diagonal, Dot, Loop."),
                    N("Sizes and angles", "Type them the way Revit shows them, for example 2.5 mm."),
                    N("Tick Size", "Revit has no separate arrow size - Tick Size is the size of whatever the style draws."),
                    N("Blank cells", "That setting only exists for some arrow styles - Arrow Closed only applies to arrows, Heavy End only to heavy end ticks."),
                };
            }
        }

        public override List<SmRow> Read(Document doc, bool reuseUsage) { return SmMore.GatherArrowheads(doc); }
        public override string MergeSummary(SmRow row) { return row.Value("Style") + ", tick size " + row.Value("TickSize"); }

        public override SmResult Write(Document doc, List<SmRow> rows, Dictionary<long, SmChange> pending, List<SmNewFilter> created)
        {
            return SmStyles.WriteTypeChanges(doc, rows, pending, SmMore.ArrowFields);
        }

        public override List<string> MergeImpl(Document doc, List<SmRow> rows, SmMergeChoice result)
        {
            return SmMore.MergeByRepoint(doc, rows, result.Keep, result.Drop, "arrowhead", result.Delete).Lines;
        }
    }
}
