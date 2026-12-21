using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.TransferSingle
{
    /// <summary>What an item in either tree is, which decides how it is matched in a target and how it is transferred.</summary>
    public enum TsKind
    {
        Units,
        ObjectStyle,
        LineStyle,
        LinePattern,
        FillPattern,
        Material,
        ViewTemplate,
        Filter,
        Schedule,
        DraftingView,
        ColorScheme,
        SystemType,
        ViewSheetSet,
        DwgSetup,
        PrintSetting,
        Family,
        /// <summary>A view or sheet inside a view/sheet set on the Publish Settings Transfer tab.</summary>
        PublishView,
        /// <summary>A view under Views or Legends on the Transfer Settings tab: copied with what is drawn in it (drafting views, legends) or made again (model views).</summary>
        View,
    }

    /// <summary>
    /// Progress of a read, for the Collecting window: steps (one per kind of setting) and the elements of the step being
    /// read. Throws OperationCanceledException at the next tick once Cancel is pressed.
    /// </summary>
    public sealed class TsReadProgress
    {
        public Action<int, int, string> OnStep;
        public Action<int, int, int> OnElements;
        public Action<string> OnLog;
        public Func<bool> IsCancelled;
        public int StepCount;
        private int step;

        public void Step(string name)
        {
            step++;
            if (OnStep != null) OnStep(Math.Min(step, Math.Max(StepCount, step)), Math.Max(StepCount, step), name);
            if (OnElements != null) OnElements(0, 0, 0);
            Check();
        }

        /// <summary>Every 50th element, and the last.</summary>
        public void Elements(int done, int total, int valid)
        {
            if (done % 50 != 0 && done != total) return;
            if (OnElements != null) OnElements(done, total, valid);
            Check();
        }

        public void Log(string text)
        {
            if (OnLog != null) OnLog(text);
        }

        public void Check()
        {
            if (IsCancelled != null && IsCancelled()) throw new OperationCanceledException("cancelled");
        }
    }

    /// <summary>One tickable row: a setting, a type, an export setup or a family in the source model.</summary>
    public sealed class TsItem
    {
        public string Name;
        public string Extra = "";
        public TsKind Kind;
        public ElementId SourceId = ElementId.InvalidElementId;
        /// <summary>Object and line styles: the built-in parent category, InvalidElementId for a top-level category.</summary>
        public ElementId ParentId = ElementId.InvalidElementId;
        /// <summary>How the same thing is found in a target (see <see cref="TsCore.Enumerate"/>).</summary>
        public string Key;
        public bool Checked;
        public TsGroup Group;
        /// <summary>A view/sheet set being transferred: the source views ticked in it.</summary>
        public List<ElementId> Members;

        /// <summary>Every word typed must be in the category (group), the name or the note: "duct standard" finds Ducts Types / Standard.</summary>
        public bool Match(string term)
        {
            return RevoChrome.MatchesText((Group == null ? "" : (Group.Discipline ?? "") + " " + Group.Name) + " " + Name + " " + Extra, term);
        }
    }

    /// <summary>A heading in the tree: a kind of setting, a "&lt;Category&gt; Types" group or a family category.</summary>
    public sealed class TsGroup
    {
        public string Name;
        /// <summary>Shown at the right of the heading instead of the item count, when set.</summary>
        public string Extra = "";
        /// <summary>Publish tab: the view/sheet set this group is (InvalidElementId for any other group).</summary>
        public ElementId SetId = ElementId.InvalidElementId;
        /// <summary>Families tab: the discipline headings the category sits under (empty on the settings tab).</summary>
        public List<string> Disciplines = new List<string>();

        /// <summary>Settings tab: nested headings above the group, outermost first (Views / Floor Plan); empty for a top-level group.</summary>
        public List<string> Path = new List<string>();

        /// <summary>The headings as one string, for search.</summary>
        public string Discipline
        {
            get
            {
                return (Disciplines == null ? "" : string.Join(" ", Disciplines)) + " " + (Path == null ? "" : string.Join(" ", Path));
            }
        }
        public readonly List<TsItem> Items = new List<TsItem>();

        public TsGroup(string name)
        {
            Name = name;
        }

        public void Add(TsItem item)
        {
            item.Group = this;
            Items.Add(item);
        }

        /// <summary>true all ticked, false none, null some.</summary>
        public bool? State()
        {
            int n = 0;
            foreach (TsItem i in Items)
                if (i.Checked) n++;
            if (n == 0) return false;
            if (n == Items.Count) return true;
            return null;
        }

        public void SetState(bool value)
        {
            foreach (TsItem i in Items) i.Checked = value;
        }

        /// <summary>The category name, with its discipline: "electrical" shows every electrical category whole.</summary>
        public bool OwnMatch(string term)
        {
            return RevoChrome.MatchesText((Discipline ?? "") + " " + Name, term);
        }

        public bool Match(string term)
        {
            return OwnMatch(term) || Items.Any(i => i.Match(term));
        }
    }

    /// <summary>A project open in this Revit session.</summary>
    public sealed class TsDoc
    {
        public const string StateActive = "active";
        public const string StateHostLink = "hostlink";
        public const string StateOpen = "open";
        public const string StateOtherLink = "otherlink";

        public Document Doc;
        public string Title;
        public bool Active;
        public bool Linked;
        /// <summary>Can be written to: open in its own right (not a link), not read-only, not a family.</summary>
        public bool Editable;
        /// <summary>active, hostlink (linked in the active model), open (open in the session), otherlink (linked in another open model).</summary>
        public string State;
        /// <summary>What the source list says about it, e.g. "Linked in this model".</summary>
        public string Note;
    }

    /// <summary>An element of a source or target model under its match key.</summary>
    public sealed class TsEntry
    {
        public string Key;
        public string Name;
        public string Extra = "";
        public string Group;
        /// <summary>Views: the view type heading the group sits under (Floor Plan), the group being the view family type.</summary>
        public string Sub;
        public Element El;
    }

    /// <summary>Reading the open models: the documents, the settings tree and the families tree.</summary>
    public static class TsCore
    {
        public const string Version = "1.7.0";
        public const string ViewsHeading = "Views";
        /// <summary>Legends have their own heading on the Transfer Settings tab, beside Views.</summary>
        public const string LegendsHeading = "Legends";

        public const string PublishGroup = "Publish Settings";
        public const string DwgGroup = "DWG/DXF Export Setups";
        public const string PrintGroup = "Print Settings";

        /// <summary>
        /// The kinds on the Transfer Settings tab, read with <see cref="Enumerate"/>. View/sheet sets, export setups and
        /// print settings have their own tab (Publish Settings Transfer).
        /// </summary>
        public static readonly TsKind[] ElementKinds =
        {
            TsKind.LinePattern, TsKind.FillPattern, TsKind.Material, TsKind.ViewTemplate, TsKind.Filter, TsKind.Schedule,
            TsKind.ColorScheme, TsKind.SystemType, TsKind.View,
        };

        /// <summary>Order of a run: what other things point at goes in first (patterns before styles, filters before templates, views before sets).</summary>
        public static int RunOrder(TsKind kind)
        {
            switch (kind)
            {
                case TsKind.LinePattern: return 0;
                case TsKind.FillPattern: return 1;
                case TsKind.Material: return 2;
                case TsKind.LineStyle: return 3;
                case TsKind.ObjectStyle: return 4;
                case TsKind.Units: return 5;
                case TsKind.SystemType: return 6;
                case TsKind.Filter: return 7;
                case TsKind.ViewTemplate: return 8;
                case TsKind.ColorScheme: return 9;
                case TsKind.Schedule: return 10;
                case TsKind.DraftingView: return 11;
                case TsKind.View: return 11; // after templates and filters, which the views point at
                case TsKind.Family: return 12;
                case TsKind.DwgSetup: return 13;
                case TsKind.PrintSetting: return 14;
                case TsKind.PublishView: return 15; // the views and sheets of the sets, before the sets themselves
                default: return 16; // view/sheet sets last, so views copied in this run are there to be found
            }
        }

        public static string KindLabel(TsKind kind)
        {
            switch (kind)
            {
                case TsKind.Units: return "Project Units";
                case TsKind.ObjectStyle: return "Object Styles";
                case TsKind.LineStyle: return "Line Styles";
                case TsKind.LinePattern: return "Line Patterns";
                case TsKind.FillPattern: return "Fill Patterns";
                case TsKind.Material: return "Materials";
                case TsKind.ViewTemplate: return "View Templates";
                case TsKind.Filter: return "View Filters";
                case TsKind.Schedule: return "Schedules";
                case TsKind.DraftingView: return "Drafting Views";
                case TsKind.ColorScheme: return "Color Fill Schemes";
                case TsKind.SystemType: return "System Types";
                case TsKind.ViewSheetSet: return "View/Sheet Sets";
                case TsKind.DwgSetup: return "DWG/DXF Export Setups";
                case TsKind.PrintSetting: return "Print Settings";
                case TsKind.Family: return "Families";
                case TsKind.PublishView: return "Views and Sheets";
                case TsKind.View: return "Views and Legends";
                default: return kind.ToString();
            }
        }

        public static string Plural(int n, string one, string many)
        {
            return n == 1 ? one : many;
        }

        // ------------------------------------------------------------------
        //  Documents
        // ------------------------------------------------------------------

        /// <summary>
        /// Every project in the session: the active one first, then the links loaded in it, then the other open models,
        /// then models linked only in another open model. Each says which of those it is.
        /// </summary>
        public static List<TsDoc> OpenDocuments(UIApplication uiapp)
        {
            Document active = null;
            try
            {
                active = uiapp.ActiveUIDocument == null ? null : uiapp.ActiveUIDocument.Document;
            }
            catch (Exception)
            {
            }
            var all = new List<Document>();
            foreach (Document d in uiapp.Application.Documents)
            {
                try
                {
                    if (d != null && d.IsValidObject && !d.IsFamilyDocument) all.Add(d);
                }
                catch (Exception)
                {
                }
            }

            // which open model each link is loaded in
            var hostOf = new List<KeyValuePair<Document, Document>>();
            foreach (Document host in all)
            {
                if (host.IsLinked) continue;
                try
                {
                    foreach (RevitLinkInstance inst in Of<RevitLinkInstance>(host))
                    {
                        Document ld = null;
                        try
                        {
                            ld = inst.GetLinkDocument();
                        }
                        catch (Exception)
                        {
                        }
                        if (ld != null) hostOf.Add(new KeyValuePair<Document, Document>(ld, host));
                    }
                }
                catch (Exception)
                {
                }
            }

            var list = new List<TsDoc>();
            foreach (Document d in all)
            {
                try
                {
                    bool isActive = active != null && d.Equals(active);
                    bool linked = d.IsLinked;
                    var t = new TsDoc { Doc = d, Title = d.Title, Active = isActive, Linked = linked, Editable = !linked && !d.IsReadOnly };
                    if (isActive)
                    {
                        t.State = TsDoc.StateActive;
                        t.Note = "This model (active) - copy into other open models";
                    }
                    else if (!linked)
                    {
                        t.State = TsDoc.StateOpen;
                        t.Note = "Open in this session" + (d.IsReadOnly ? " (read only)" : "");
                    }
                    else if (active != null && hostOf.Any(kv => kv.Key.Equals(d) && kv.Value.Equals(active)))
                    {
                        t.State = TsDoc.StateHostLink;
                        t.Note = "Linked in this model";
                    }
                    else
                    {
                        t.State = TsDoc.StateOtherLink;
                        Document host = hostOf.Where(kv => kv.Key.Equals(d)).Select(kv => kv.Value).FirstOrDefault();
                        t.Note = host == null ? "Linked in another open model" : "Linked in " + host.Title;
                    }
                    list.Add(t);
                }
                catch (Exception)
                {
                }
            }
            return list.OrderBy(t => StateOrder(t.State)).ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static int StateOrder(string state)
        {
            switch (state)
            {
                case TsDoc.StateActive: return 0;
                case TsDoc.StateHostLink: return 1;
                case TsDoc.StateOpen: return 2;
                default: return 3;
            }
        }

        // ------------------------------------------------------------------
        //  Named elements, the same reading for the source tree and for matching in a target
        // ------------------------------------------------------------------

        public static IEnumerable<TsEntry> Enumerate(Document doc, TsKind kind, TsReadProgress progress = null)
        {
            var list = new List<TsEntry>();
            switch (kind)
            {
                case TsKind.LinePattern:
                    foreach (LinePatternElement e in Of<LinePatternElement>(doc))
                        list.Add(new TsEntry { Key = e.Name, Name = e.Name, El = e, Group = "Line Patterns" });
                    break;
                case TsKind.FillPattern:
                    foreach (FillPatternElement e in Of<FillPatternElement>(doc))
                    {
                        string target = "Drafting";
                        try
                        {
                            target = e.GetFillPattern().Target == FillPatternTarget.Model ? "Model" : "Drafting";
                        }
                        catch (Exception)
                        {
                        }
                        list.Add(new TsEntry { Key = target + "|" + e.Name, Name = e.Name, Extra = target, El = e, Group = "Fill Patterns" });
                    }
                    break;
                case TsKind.Material:
                    foreach (Material e in Of<Material>(doc))
                        list.Add(new TsEntry { Key = e.Name, Name = e.Name, Extra = Safe(() => e.MaterialClass), El = e, Group = "Materials" });
                    break;
                case TsKind.ViewTemplate:
                    foreach (View v in Of<View>(doc))
                        if (v.IsTemplate)
                            list.Add(new TsEntry { Key = v.Name, Name = v.Name, Extra = Pretty(v.ViewType.ToString()), El = v, Group = "View Templates" });
                    break;
                case TsKind.Filter:
                    foreach (ParameterFilterElement e in Of<ParameterFilterElement>(doc))
                        list.Add(new TsEntry { Key = e.Name, Name = e.Name, Extra = e.GetCategories().Count + " categories", El = e, Group = "View Filters" });
                    break;
                case TsKind.Schedule:
                    foreach (ViewSchedule v in Of<ViewSchedule>(doc))
                    {
                        if (v.IsTemplate || v.IsTitleblockRevisionSchedule) continue;
                        bool keynote = false;
                        try
                        {
                            keynote = v.IsInternalKeynoteSchedule;
                        }
                        catch (Exception)
                        {
                        }
                        if (keynote) continue;
                        list.Add(new TsEntry { Key = v.Name, Name = v.Name, Extra = CategoryName(doc, v.Definition == null ? null : v.Definition.CategoryId), El = v, Group = "Schedules" });
                    }
                    break;
                case TsKind.DraftingView:
                    foreach (ViewDrafting v in Of<ViewDrafting>(doc))
                        if (!v.IsTemplate)
                            list.Add(new TsEntry { Key = v.Name, Name = v.Name, El = v, Group = "Drafting Views" });
                    break;
                case TsKind.ColorScheme:
                    foreach (ColorFillScheme e in Of<ColorFillScheme>(doc))
                    {
                        string cat = CategoryName(doc, e.CategoryId);
                        list.Add(new TsEntry { Key = cat + "|" + e.Name, Name = e.Name, Extra = cat, El = e, Group = "Color Fill Schemes" });
                    }
                    break;
                case TsKind.View:
                {
                    List<View> views = Of<View>(doc).ToList();
                    int done = 0;
                    foreach (View v in views)
                    {
                        done++;
                        if (progress != null) progress.Elements(done, views.Count, list.Count);
                        try
                        {
                            if (v.IsTemplate || !ListedView(v.ViewType)) continue;
                            string type = Safe(() => doc.GetElement(v.GetTypeId()) == null ? "" : doc.GetElement(v.GetTypeId()).Name);
                            bool limited = v.ViewType == ViewType.Elevation || v.ViewType == ViewType.Detail;
                            list.Add(new TsEntry
                            {
                                Key = ViewKey(v),
                                Name = v.Name,
                                Extra = limited ? "settings only, if in the target" : "",
                                Group = string.IsNullOrEmpty(type) ? ViewTypeLabel(v.ViewType) : type,
                                Sub = ViewTypeLabel(v.ViewType),
                                El = v,
                            });
                        }
                        catch (Exception)
                        {
                        }
                    }
                    break;
                }
                case TsKind.SystemType:
                {
                    IList<Element> types = new FilteredElementCollector(doc).WhereElementIsElementType().ToElements();
                    int done = 0;
                    foreach (Element el in types)
                    {
                        done++;
                        if (progress != null) progress.Elements(done, types.Count, list.Count);
                        var t = el as ElementType;
                        if (t == null || t is FamilySymbol) continue;
                        Category cat = t.Category;
                        string name = t.Name;
                        if (cat == null || string.IsNullOrEmpty(name)) continue;
                        string family = Safe(() => t.FamilyName);
                        list.Add(new TsEntry
                        {
                            Key = t.GetType().Name + "|" + cat.Name + "|" + family + "|" + name,
                            Name = string.IsNullOrEmpty(family) ? name : family + " : " + name,
                            El = t,
                            Group = cat.Name + " Types",
                        });
                    }
                    break;
                }
                case TsKind.ViewSheetSet:
                    foreach (ViewSheetSet e in Of<ViewSheetSet>(doc))
                    {
                        int n = 0;
                        try
                        {
                            n = e.Views.Size;
                        }
                        catch (Exception)
                        {
                        }
                        list.Add(new TsEntry { Key = e.Name, Name = "View/Sheet Set: " + e.Name, Extra = n + " views", El = e, Group = PublishGroup });
                    }
                    break;
                case TsKind.DwgSetup:
                    foreach (ExportDWGSettings e in Of<ExportDWGSettings>(doc))
                        list.Add(new TsEntry { Key = e.Name, Name = e.Name, El = e, Group = DwgGroup });
                    break;
                case TsKind.PrintSetting:
                    foreach (PrintSetting e in Of<PrintSetting>(doc))
                        list.Add(new TsEntry { Key = e.Name, Name = e.Name, El = e, Group = PrintGroup });
                    break;
            }
            return list;
        }

        /// <summary>Key to element for a kind in a target. The first of two with one key wins.</summary>
        public static Dictionary<string, Element> Index(Document doc, TsKind kind)
        {
            var map = new Dictionary<string, Element>(StringComparer.OrdinalIgnoreCase);
            if (kind == TsKind.Family)
            {
                foreach (Family f in Of<Family>(doc))
                {
                    string key = FamilyKey(f);
                    if (!map.ContainsKey(key)) map[key] = f;
                }
                return map;
            }
            foreach (TsEntry e in Enumerate(doc, kind))
                if (!map.ContainsKey(e.Key)) map[e.Key] = e.El;
            return map;
        }

        public static string FamilyKey(Family f)
        {
            return (f.FamilyCategory == null ? "Other" : f.FamilyCategory.Name) + "|" + f.Name;
        }

        // ------------------------------------------------------------------
        //  The two trees
        // ------------------------------------------------------------------

        /// <summary>The Transfer Settings tree of a source model: units, object and line styles, and every named element kind.</summary>
        public static List<TsGroup> ReadSettings(Document src, TsReadProgress progress = null)
        {
            var groups = new Dictionary<string, TsGroup>(StringComparer.OrdinalIgnoreCase);
            Func<string, TsGroup> group = name =>
            {
                TsGroup g;
                if (!groups.TryGetValue(name, out g))
                {
                    g = new TsGroup(name);
                    groups[name] = g;
                }
                return g;
            };
            if (progress != null) progress.StepCount = 2 + ElementKinds.Length;

            if (progress != null) progress.Step("Project Units");
            group("Project Units").Add(new TsItem { Name = "Project Units", Kind = TsKind.Units, Key = "units", Extra = "every unit format" });

            if (progress != null) progress.Step("Object Styles and Line Styles");
            Category lines = null;
            try
            {
                lines = Category.GetCategory(src, BuiltInCategory.OST_Lines);
            }
            catch (Exception)
            {
            }
            List<Category> cats = src.Settings.Categories.Cast<Category>().ToList();
            int catDone = 0, styles = 0;
            foreach (Category c in cats)
            {
                catDone++;
                if (progress != null) progress.Elements(catDone, cats.Count, styles);
                if (c == null) continue;
                styles++;
                if (lines != null && c.Id.Equals(lines.Id)) continue;
                string groupName;
                switch (c.CategoryType)
                {
                    case CategoryType.Model: groupName = "Object Styles - Model"; break;
                    case CategoryType.Annotation: groupName = "Object Styles - Annotation"; break;
                    case CategoryType.AnalyticalModel: groupName = "Object Styles - Analytical"; break;
                    default: continue;
                }
                TsGroup g = group(groupName);
                g.Add(new TsItem { Name = c.Name, Kind = TsKind.ObjectStyle, SourceId = c.Id, Key = "cat|" + c.Name });
                foreach (Category s in c.SubCategories)
                    g.Add(new TsItem { Name = c.Name + " : " + s.Name, Kind = TsKind.ObjectStyle, SourceId = s.Id, ParentId = c.Id, Key = "sub|" + c.Name + "|" + s.Name });
            }
            if (lines != null)
                foreach (Category s in lines.SubCategories)
                    group("Line Styles").Add(new TsItem { Name = s.Name, Kind = TsKind.LineStyle, SourceId = s.Id, ParentId = lines.Id, Key = s.Name });
            if (progress != null)
                progress.Log("Object Styles: " + groups.Values.Where(g => g.Name.StartsWith("Object Styles", StringComparison.Ordinal)).Sum(g => g.Items.Count) +
                             ", Line Styles: " + (groups.ContainsKey("Line Styles") ? groups["Line Styles"].Items.Count : 0));

            foreach (TsKind kind in ElementKinds)
            {
                if (progress != null) progress.Step(KindLabel(kind));
                List<TsEntry> entries;
                try
                {
                    entries = Enumerate(src, kind, progress).ToList();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception err)
                {
                    TsLog.Write("read: " + kind + " failed: " + err.Message);
                    if (progress != null) progress.Log(KindLabel(kind) + ": could not be read (" + err.Message + ")");
                    continue;
                }
                if (progress != null)
                {
                    progress.Elements(entries.Count, entries.Count, entries.Count);
                    progress.Log(KindLabel(kind) + ": " + entries.Count);
                }
                foreach (TsEntry e in entries)
                {
                    if (kind == TsKind.View && e.El is View && ((View)e.El).ViewType == ViewType.Legend)
                    {
                        // Legends: one heading of their own
                        group(LegendsHeading).Add(new TsItem { Name = e.Name, Extra = e.Extra ?? "", Kind = kind, SourceId = e.El.Id, Key = e.Key });
                        continue;
                    }
                    if (kind == TsKind.View)
                    {
                        // Views / <view type> / <view family type>
                        TsGroup g = group("view|" + e.Sub + "|" + e.Group);
                        g.Name = e.Group;
                        g.Path = new List<string> { ViewsHeading, e.Sub };
                        g.Add(new TsItem { Name = e.Name, Extra = e.Extra ?? "", Kind = kind, SourceId = e.El.Id, Key = e.Key });
                        continue;
                    }
                    group(e.Group).Add(new TsItem { Name = e.Name, Extra = e.Extra ?? "", Kind = kind, SourceId = e.El.Id, Key = e.Key });
                }
            }

            return Sorted(groups.Values);
        }

        /// <summary>The Transfer Families tree: every loadable family (in-place ones left out) under its category.</summary>
        public static List<TsGroup> ReadFamilies(Document src, TsReadProgress progress = null)
        {
            var groups = new Dictionary<string, TsGroup>(StringComparer.OrdinalIgnoreCase);
            if (progress != null)
            {
                progress.StepCount = 1;
                progress.Step("Families");
            }
            List<Family> families = Of<Family>(src).ToList();
            int done = 0, valid = 0;
            foreach (Family f in families)
            {
                done++;
                if (progress != null) progress.Elements(done, families.Count, valid);
                try
                {
                    if (f.IsInPlace) continue;
                    int types = f.GetFamilySymbolIds().Count;
                    if (types == 0) continue;
                    string cat = f.FamilyCategory == null ? "Other" : f.FamilyCategory.Name;
                    TsGroup g;
                    if (!groups.TryGetValue(cat, out g))
                    {
                        g = new TsGroup(cat) { Disciplines = DisciplinesOf(f.FamilyCategory) };
                        groups[cat] = g;
                    }
                    g.Add(new TsItem { Name = f.Name, Kind = TsKind.Family, SourceId = f.Id, Key = FamilyKey(f), Extra = types + " " + Plural(types, "type", "types") });
                    valid++;
                }
                catch (Exception)
                {
                }
            }
            if (progress != null) progress.Log("Families: " + valid + " loadable in " + groups.Count + " " + Plural(groups.Count, "category", "categories"));
            return Sorted(groups.Values);
        }

        /// <summary>
        /// The Publish Settings Transfer tree: one group per view/sheet set holding its sheets and views (each can be left
        /// out), then the DWG/DXF export setups and the print settings.
        /// </summary>
        public static List<TsGroup> ReadPublish(Document src, TsReadProgress progress = null)
        {
            var list = new List<TsGroup>();
            if (progress != null)
            {
                progress.StepCount = 3;
                progress.Step("View/Sheet Sets");
            }
            List<ViewSheetSet> sets = Of<ViewSheetSet>(src).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
            int setDone = 0;
            foreach (ViewSheetSet set in sets)
            {
                setDone++;
                if (progress != null) progress.Elements(setDone, sets.Count, list.Count);
                try
                {
                    var g = new TsGroup(set.Name) { SetId = set.Id };
                    var seen = new HashSet<ElementId>();
                    foreach (View v in set.Views)
                    {
                        if (v == null || !v.IsValidObject || !seen.Add(v.Id)) continue;
                        g.Add(new TsItem { Name = ViewLabel(v), Extra = ViewKindLabel(v), Kind = TsKind.PublishView, SourceId = v.Id, Key = ViewKey(v) });
                    }
                    if (g.Items.Count == 0) continue;
                    // sheets first, by number; then views by type and name
                    g.Items.Sort((a, b) =>
                    {
                        bool sa = a.Key.StartsWith("sheet|", StringComparison.Ordinal), sb = b.Key.StartsWith("sheet|", StringComparison.Ordinal);
                        if (sa != sb) return sa ? -1 : 1;
                        int c = string.Compare(a.Extra, b.Extra, StringComparison.OrdinalIgnoreCase);
                        return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                    });
                    int sheets = g.Items.Count(i => i.Key.StartsWith("sheet|", StringComparison.Ordinal));
                    int views = g.Items.Count - sheets;
                    g.Extra = "View/Sheet Set: " + sheets + " " + Plural(sheets, "sheet", "sheets") + ", " + views + " " + Plural(views, "view", "views");
                    list.Add(g);
                }
                catch (Exception err)
                {
                    TsLog.Write("read: publish set '" + Safe(() => set.Name) + "' failed: " + err.Message);
                }
            }

            if (progress != null)
            {
                progress.Log("View/Sheet Sets: " + list.Count);
                progress.Step("DWG/DXF Export Setups");
            }
            var dwg = new TsGroup(DwgGroup);
            foreach (ExportDWGSettings e in Of<ExportDWGSettings>(src))
                dwg.Add(new TsItem { Name = e.Name, Kind = TsKind.DwgSetup, SourceId = e.Id, Key = e.Name, Extra = "export setup" });
            if (progress != null)
            {
                progress.Log("DWG/DXF Export Setups: " + dwg.Items.Count);
                progress.Step("Print Settings");
            }
            var print = new TsGroup(PrintGroup);
            foreach (PrintSetting e in Of<PrintSetting>(src))
                print.Add(new TsItem { Name = e.Name, Kind = TsKind.PrintSetting, SourceId = e.Id, Key = e.Name, Extra = "print setting" });
            if (progress != null) progress.Log("Print Settings: " + print.Items.Count);
            foreach (TsGroup g in new[] { dwg, print })
            {
                if (g.Items.Count == 0) continue;
                g.Items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                list.Add(g);
            }
            return list;
        }

        /// <summary>How a view or sheet is matched in another model: a sheet by its number, any other view by its type and name.</summary>
        public static string ViewKey(View v)
        {
            var sheet = v as ViewSheet;
            if (sheet != null) return "sheet|" + sheet.SheetNumber;
            return "view|" + v.ViewType + "|" + v.Name;
        }

        public static string ViewLabel(View v)
        {
            var sheet = v as ViewSheet;
            return sheet != null ? sheet.SheetNumber + " - " + sheet.Name : v.Name;
        }

        public static string ViewKindLabel(View v)
        {
            if (v is ViewSheet) return "Sheet";
            return ViewTypeLabel(v.ViewType);
        }

        /// <summary>The view type as Revit's project browser says it: ThreeD -> 3D View, EngineeringPlan -> Structural Plan.</summary>
        public static string ViewTypeLabel(ViewType t)
        {
            switch (t)
            {
                case ViewType.ThreeD: return "3D View";
                case ViewType.FloorPlan: return "Floor Plan";
                case ViewType.CeilingPlan: return "Ceiling Plan";
                case ViewType.EngineeringPlan: return "Structural Plan";
                case ViewType.AreaPlan: return "Area Plan";
                case ViewType.Section: return "Section";
                case ViewType.Elevation: return "Elevation";
                case ViewType.Detail: return "Detail View";
                case ViewType.DraftingView: return "Drafting View";
                case ViewType.Legend: return "Legend";
                case ViewType.Schedule: return "Schedule";
                case ViewType.DrawingSheet: return "Sheet";
                default: return Pretty(t.ToString());
            }
        }

        /// <summary>The view types listed under Views on the Transfer Settings tab (schedules have their own group).</summary>
        public static bool ListedView(ViewType t)
        {
            switch (t)
            {
                case ViewType.ThreeD:
                case ViewType.FloorPlan:
                case ViewType.CeilingPlan:
                case ViewType.EngineeringPlan:
                case ViewType.AreaPlan:
                case ViewType.Section:
                case ViewType.Elevation:
                case ViewType.Detail:
                case ViewType.DraftingView:
                case ViewType.Legend:
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// The views Revit can copy from one model to another: sheets, drafting views, schedules and legends. Plans,
        /// sections, elevations and 3D views show the model itself and cannot; the target's own is used.
        /// </summary>
        public static bool CopyableView(View v)
        {
            if (v == null) return false;
            return v is ViewSheet || v is ViewDrafting || v is ViewSchedule || v.ViewType == ViewType.Legend;
        }

        /// <summary>Every view and sheet of a model (templates left out) under <see cref="ViewKey"/>; the first of two wins.</summary>
        public static Dictionary<string, View> ViewIndex(Document doc)
        {
            var map = new Dictionary<string, View>(StringComparer.OrdinalIgnoreCase);
            foreach (View v in Of<View>(doc))
            {
                try
                {
                    if (v.IsTemplate) continue;
                    string key = ViewKey(v);
                    if (!map.ContainsKey(key)) map[key] = v;
                }
                catch (Exception)
                {
                }
            }
            return map;
        }

        /// <summary>"Name (1)", "Name (2)" ... : the first that is not taken.</summary>
        public static string FreeName(string name, ICollection<string> taken)
        {
            var set = new HashSet<string>(taken ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            for (int n = 1; n < 1000; n++)
            {
                string candidate = name + " (" + n + ")";
                if (!set.Contains(candidate)) return candidate;
            }
            return name + " (" + DateTime.Now.ToString("yyMMdd-HHmmss") + ")";
        }

        /// <summary>The names a kind of publish setting already has in a model.</summary>
        public static List<string> NamesOf(Document doc, TsKind kind)
        {
            return Enumerate(doc, kind).Select(e => e.Key).ToList();
        }

        // ------------------------------------------------------------------
        //  Disciplines (families tab)
        // ------------------------------------------------------------------

        public const string DiscTags = "Tags";
        public const string DiscMechanical = "Mechanical & Plumbing";
        public const string DiscElectrical = "Electrical";
        /// <summary>Supports and brackets: MEP Ancillary Framing, lifted out of Mechanical &amp; Plumbing.</summary>
        public const string DiscHangers = "Hangers";
        public const string DiscArchitecture = "Architecture";
        public const string DiscStructure = "Structure";
        public const string DiscCivil = "Civil";
        public const string DiscDetail = "Detail Symbols";
        public const string DiscMisc = "Misc";

        /// <summary>The headings in the order shown.</summary>
        public static readonly string[] Disciplines = { DiscTags, DiscMechanical, DiscElectrical, DiscHangers, DiscArchitecture, DiscStructure, DiscCivil, DiscDetail, DiscMisc };

        /// <summary>
        /// Each list holds a category both by its BuiltInCategory name and by the English name Revit shows, so a category
        /// one Revit version lacks, or names differently, still lands. Mechanical &amp; Plumbing, Electrical and Detail
        /// Symbols are the owner's lists; Architecture, Structure and Civil are Revit's own discipline categories less
        /// anything already in those three.
        /// </summary>
        private static HashSet<string> Names(params string[] names)
        {
            return new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        }

        private static readonly HashSet<string> DetailSymbols = Names(
            "OST_GenericAnnotation", "OST_GenericModel", "OST_DetailComponents",
            "Generic Annotations", "Generic Models", "Detail Items");

        private static readonly HashSet<string> Mechanical = Names(
            "OST_DuctTerminal", "OST_DuctAccessory", "OST_DuctFitting", "OST_DuctInsulations", "OST_DuctLinings", "OST_PlaceHolderDucts",
            "OST_DuctCurves", "OST_FireProtection", "OST_FlexDuctCurves", "OST_MechanicalControlDevices", "OST_MechanicalEquipment",
            "OST_MedicalEquipment", "OST_FabricationDuctwork", "OST_FabricationDuctworkStiffeners",
            "OST_FabricationHangers", "OST_PlumbingEquipment", "OST_PlumbingFixtures", "OST_FlexPipeCurves",
            "OST_FabricationPipework", "OST_PipeAccessory", "OST_PipeFitting", "OST_PipeInsulations", "OST_PlaceHolderPipes",
            "OST_PipeCurves", "OST_Sprinklers",
            "Air Terminals", "Duct Accessories", "Duct Fittings", "Duct Insulations", "Duct Linings", "Duct Placeholders", "Ducts",
            "Fire Protection", "Flex Ducts", "Mechanical Control Devices", "Mechanical Equipment", "Medical Equipment",
            "MEP Fabrication Ductwork", "MEP Fabrication Ductwork Stiffeners", "MEP Fabrication Hangers",
            "Plumbing Equipment", "Plumbing Fixtures", "Flex Pipes", "MEP Fabrication Pipework",
            "Pipe Accessories", "Pipe Fittings", "Pipe Insulations", "Pipe Placeholders", "Pipes", "Sprinklers");

        private static readonly HashSet<string> Hangers = Names("OST_MEPAncillaryFraming", "MEP Ancillary Framing");

        private static readonly HashSet<string> Electrical = Names(
            "OST_AudioVisualDevices", "OST_CableTrayFitting", "OST_CableTray", "OST_CommunicationDevices", "OST_ConduitFitting",
            "OST_Conduit", "OST_DataDevices", "OST_ElectricalEquipment", "OST_ElectricalFixtures", "OST_FireAlarmDevices",
            "OST_FireProtection", "OST_LightingDevices", "OST_LightingFixtures", "OST_FabricationContainment", "OST_NurseCallDevices", "OST_SecurityDevices",
            "OST_TelephoneDevices", "OST_Wire",
            "Audio Visual Devices", "Cable Tray Fittings", "Cable Trays", "Communication Devices", "Conduit Fittings", "Conduits",
            "Data Devices", "Electrical Equipment", "Electrical Fixtures", "Fire Alarm Devices", "Fire Protection", "Lighting Devices",
            "Lighting Fixtures", "MEP Fabrication Containment", "Nurse Call Devices", "Security Devices", "Telephone Devices", "Wires");

        private static readonly HashSet<string> Architecture = Names(
            "OST_Areas", "OST_Casework", "OST_Ceilings", "OST_Columns", "OST_CurtainWallPanels", "OST_CurtaSystem", "OST_CurtainWallMullions",
            "OST_Doors", "OST_Entourage", "OST_Floors", "OST_FoodServiceEquipment", "OST_Furniture", "OST_FurnitureSystems", "OST_Mass",
            "OST_Railings", "OST_StairsRailing", "OST_RailingSupport", "OST_RailingTermination", "OST_RailingHandRail", "OST_RailingTopRail",
            "OST_StairsRailingBaluster", "OST_Ramps", "OST_Roofs", "OST_Rooms", "OST_ShaftOpening", "OST_Signage", "OST_SpecialityEquipment",
            "OST_Stairs", "OST_StairsRuns", "OST_StairsLandings", "OST_StairsSupports", "OST_TemporaryStructure", "OST_VerticalCirculation",
            "OST_Walls", "OST_Windows", "OST_IOSModelGroups", "OST_Parts",
            "Areas", "Casework", "Ceilings", "Columns", "Curtain Panels", "Curtain Systems", "Curtain Wall Mullions", "Doors", "Entourage",
            "Floors", "Food Service Equipment", "Furniture", "Furniture Systems", "Mass", "Railings", "Ramps", "Roofs", "Rooms",
            "Shaft Openings", "Signage", "Specialty Equipment", "Stairs", "Temporary Structures", "Vertical Circulation", "Walls", "Windows");

        private static readonly HashSet<string> Structure = Names(
            "OST_StructuralColumns", "OST_StructuralFraming", "OST_StructuralFramingSystem", "OST_StructuralFoundation",
            "OST_StructuralStiffener", "OST_StructuralTruss", "OST_StructuralTendons", "OST_Rebar", "OST_Coupler", "OST_FabricReinforcement",
            "OST_FabricAreas", "OST_AreaRein", "OST_PathRein", "OST_StructConnections",
            "Structural Columns", "Structural Framing", "Structural Beam Systems", "Structural Foundations", "Structural Stiffeners",
            "Structural Trusses", "Structural Tendons", "Structural Rebar", "Structural Rebar Couplers", "Structural Fabric Reinforcement",
            "Structural Fabric Areas", "Structural Area Reinforcement", "Structural Path Reinforcement", "Structural Connections");

        private static readonly HashSet<string> Civil = Names(
            "OST_Site", "OST_Roads", "OST_Parking", "OST_Planting", "OST_Hardscape", "OST_Topography", "OST_Toposolid",
            "OST_ExpansionJoints", "OST_VibrationManagement", "OST_VibrationDampers", "OST_VibrationIsolators", "OST_Abutments",
            "OST_Piers", "OST_BridgeBearings", "OST_BridgeDecks", "OST_BridgeGirders", "OST_BridgeFraming", "OST_BridgeCables",
            "OST_BridgeArches", "OST_BridgeTowers", "OST_BridgeFoundations", "OST_BuildingPad",
            "Site", "Roads", "Parking", "Planting", "Hardscape", "Topography", "Toposolid", "Expansion Joints", "Vibration Management",
            "Abutments", "Piers", "Bearings", "Bridge Decks", "Bridge Framing", "Bridge Cables", "Bridge Arches", "Building Pads");

        /// <summary>
        /// The discipline headings a family category goes under. Every tag goes under Tags whatever its discipline; Detail
        /// Symbols, Hangers (MEP Ancillary Framing), Mechanical &amp; Plumbing and Electrical come next (Fire Protection is in both of the last two, so it
        /// shows under both, ticked as one); then Architecture, Structure and Civil for what is left; everything else is Misc.
        /// </summary>
        public static List<string> DisciplinesOf(Category cat)
        {
            var list = new List<string>();
            if (cat == null)
            {
                list.Add(DiscMisc);
                return list;
            }
            string bic = "";
            try
            {
                long v = cat.Id.Value;
                if (v < 0 && Enum.IsDefined(typeof(BuiltInCategory), (int)v)) bic = ((BuiltInCategory)(int)v).ToString();
            }
            catch (Exception)
            {
            }
            string name = cat.Name ?? "";
            Func<HashSet<string>, bool> isIn = set => (bic.Length > 0 && set.Contains(bic)) || set.Contains(name);

            if (bic.EndsWith("Tags", StringComparison.Ordinal) || name.EndsWith(" Tags", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(DiscTags);
                return list;
            }
            if (isIn(DetailSymbols))
            {
                list.Add(DiscDetail);
                return list;
            }
            if (isIn(Hangers))
            {
                list.Add(DiscHangers);
                return list;
            }
            if (isIn(Mechanical)) list.Add(DiscMechanical);
            if (isIn(Electrical)) list.Add(DiscElectrical);
            if (list.Count > 0) return list;
            if (isIn(Architecture)) list.Add(DiscArchitecture);
            else if (isIn(Structure) || bic.StartsWith("OST_StructConnection", StringComparison.Ordinal)) list.Add(DiscStructure);
            else if (isIn(Civil) || bic.StartsWith("OST_Bridge", StringComparison.Ordinal)) list.Add(DiscCivil);
            else list.Add(DiscMisc);
            return list;
        }

        /// <summary>Groups by name; a group under headings sorts by its headings first, so a heading sits where its name falls.</summary>
        private static List<TsGroup> Sorted(IEnumerable<TsGroup> groups)
        {
            var list = groups.Where(g => g.Items.Count > 0)
                             .OrderBy(g => g.Path != null && g.Path.Count > 0 ? string.Join("\u0001", g.Path) + "\u0001" + g.Name : g.Name, StringComparer.OrdinalIgnoreCase)
                             .ToList();
            foreach (TsGroup g in list) g.Items.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        // ------------------------------------------------------------------
        //  Small helpers
        // ------------------------------------------------------------------

        public static IEnumerable<T> Of<T>(Document doc) where T : Element
        {
            return new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>();
        }

        public static string CategoryName(Document doc, ElementId id)
        {
            try
            {
                if (id == null || id.Equals(ElementId.InvalidElementId)) return "";
                Category c = Category.GetCategory(doc, id);
                return c == null ? "" : c.Name;
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static string Safe(Func<string> fn)
        {
            try
            {
                return fn() ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>FloorPlan -> Floor Plan.</summary>
        public static string Pretty(string camel)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < camel.Length; i++)
            {
                if (i > 0 && char.IsUpper(camel[i]) && !char.IsUpper(camel[i - 1])) sb.Append(' ');
                sb.Append(camel[i]);
            }
            return sb.ToString();
        }

        public static int CheckedCount(IEnumerable<TsGroup> groups)
        {
            int n = 0;
            if (groups == null) return 0;
            foreach (TsGroup g in groups)
                foreach (TsItem i in g.Items)
                    if (i.Checked) n++;
            return n;
        }

        public static List<TsItem> CheckedItems(IEnumerable<TsGroup> groups)
        {
            var list = new List<TsItem>();
            if (groups == null) return list;
            foreach (TsGroup g in groups)
                foreach (TsItem i in g.Items)
                    if (i.Checked) list.Add(i);
            return list;
        }
    }

    /// <summary>Plain key=value settings in %APPDATA%\RevoBIM\transfer_single.txt.</summary>
    public static class TsSettings
    {
        private static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", "1" },
            { "theme", "follow" },
            { "replace", "0" },
            { "tab", "settings" },
            { "settings_source", "" },
            { "families_source", "" },
            { "publish_source", "" },
        };

        private static Dictionary<string, string> data;

        public static string Dir() { return RevoBuild.DataDir(); }
        public static string FilePath() { return Path.Combine(Dir(), "transfer_single.txt"); }
        public static string ErrorPath() { return Path.Combine(Dir(), "transfer_single_last_error.txt"); }
        public static string LogPath() { return Path.Combine(Dir(), "transfer_single.log"); }

        public static void Load()
        {
            data = new Dictionary<string, string>(Defaults);
            try
            {
                if (!File.Exists(FilePath())) return;
                foreach (string raw in File.ReadAllLines(FilePath()))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    if (Defaults.ContainsKey(key)) data[key] = line.Substring(eq + 1).Trim();
                }
            }
            catch (Exception)
            {
            }
        }

        public static string Get(string key)
        {
            if (data == null) Load();
            string value;
            return data.TryGetValue(key, out value) ? value : "";
        }

        public static bool GetBool(string key)
        {
            string v = Get(key).Trim().ToLowerInvariant();
            return v == "1" || v == "true" || v == "yes" || v == "on";
        }

        public static void Set(string key, string value)
        {
            if (data == null) Load();
            value = value ?? "";
            if (data.ContainsKey(key) && data[key] == value) return;
            data[key] = value;
            Save();
        }

        public static void SetBool(string key, bool value)
        {
            Set(key, value ? "1" : "0");
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir());
                var sb = new StringBuilder("# RevoBIM - Transfer Single\n");
                foreach (string key in Defaults.Keys.OrderBy(k => k, StringComparer.Ordinal))
                    sb.Append(key).Append('=').Append(data.ContainsKey(key) ? data[key] : Defaults[key]).Append('\n');
                File.WriteAllText(FilePath(), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static string BuildInfo()
        {
            return "Transfer Single " + TsCore.Version + " | " + RevoBuild.Info();
        }
    }

    /// <summary>The debug log: each session opens with the build line, then compact prefix: lines.</summary>
    public static class TsLog
    {
        private static bool started;

        public static void Write(string message)
        {
            try
            {
                Directory.CreateDirectory(TsSettings.Dir());
                var sb = new StringBuilder();
                if (!started)
                {
                    started = true;
                    File.WriteAllText(TsSettings.LogPath(), "", new UTF8Encoding(false));
                    sb.Append("==== ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append(" ====\n")
                      .Append(TsSettings.BuildInfo()).Append('\n')
                      .Append("runtime: ").Append(System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription).Append('\n');
                }
                sb.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append("  ").Append(message).Append('\n');
                File.AppendAllText(TsSettings.LogPath(), sb.ToString(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }
}
