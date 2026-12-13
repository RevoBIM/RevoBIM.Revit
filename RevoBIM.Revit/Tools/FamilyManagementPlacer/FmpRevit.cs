using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FamilyHarvester;
using RevoBIM.Tools.FamilyManagementPlacer;

using static RevoBIM.Tools.FamilyManagementPlacer.FmpCore;

namespace RevoBIM.Tools.FamilyManagementPlacer
{
    /// <summary>One line of a message window: text and a kind (head, body, muted, warn).</summary>
    public sealed class MsgLine
    {
        public string Text, Kind;
        public MsgLine(string text, string kind) { Text = text; Kind = kind; }
    }

    /// <summary>One row of the results table.</summary>
    public sealed class ResultRow
    {
        public string Label;
        public int Placed, Skipped;
    }

    /// <summary>The outcome of one placement run.</summary>
    public sealed class PlacementResult
    {
        public List<KeyValuePair<string, double>> Columns = new List<KeyValuePair<string, double>>();
        public Dictionary<string, int> Placed = new Dictionary<string, int>();
        public Dictionary<string, int> Skipped = new Dictionary<string, int>();
        public int Tags, TagsMoved, Headings, HeadingsWanted;
        public string HeadingStyle = "", Workset = "", View = "", Kind = "";
        /// <summary>What "Place family elevation at 0mm" did; empty when it was off.</summary>
        public string ElevationNote = "";
        public double Scale;

        public int TotalPlaced() { return Placed.Values.Sum(); }
    }

    /// <summary>
    /// Family Management Placer, Revit side (port of fmp_revit.py): reading the project (families, tags, text
    /// styles, worksets), the placement engine, and the results report.
    /// </summary>
    public static class FmpRevit
    {
        // ---- views ----------------------------------------------------------------------------------

        /// <summary>"plan", "drafting" or null for anything the tool cannot lay out on.</summary>
        public static string ViewKind(View view)
        {
            if (view == null) return null;
            try
            {
                if (view is ViewDrafting) return "drafting";
                var plan = view as ViewPlan;
                if (plan != null)
                {
                    ViewType t = plan.ViewType;
                    if (t == ViewType.FloorPlan || t == ViewType.CeilingPlan || t == ViewType.EngineeringPlan || t == ViewType.AreaPlan) return "plan";
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        public static double ViewScale(View view)
        {
            try
            {
                double v = view.Scale;
                if (v > 0) return v;
            }
            catch (Exception)
            {
            }
            return 0.0;
        }

        // ---- reading the project ---------------------------------------------------------------------

        private static readonly string[] ExcludedNames =
        {
            "OST_TitleBlocks", "OST_ProfileFamilies", "OST_CurtainWallPanels", "OST_Mass", "OST_StackedWalls",
            "OST_MultiCategoryTags", "OST_Coupler", "OST_RvtLinks",
        };

        private static HashSet<long> ExcludedCategories()
        {
            var set = new HashSet<long>();
            foreach (string name in ExcludedNames)
            {
                BuiltInCategory bic;
                if (!Enum.TryParse(name, out bic)) continue;
                try
                {
                    set.Add(new ElementId(bic).Value);
                }
                catch (Exception)
                {
                }
            }
            return set;
        }

        /// <summary>Whether a family can be offered for the active view kind.</summary>
        private static bool FamilyAllowed(Family fam, string kind, HashSet<long> excluded)
        {
            try
            {
                if (fam.IsInPlace) return false;
            }
            catch (Exception)
            {
            }
            Category cat = fam.FamilyCategory;
            if (cat == null) return false;
            try
            {
                if (excluded.Contains(cat.Id.Value)) return false;
            }
            catch (Exception)
            {
            }
            // tags need a host element, not a placement point
            try
            {
                if (cat.CategoryType == CategoryType.Annotation && cat.Name.Trim().ToLowerInvariant().EndsWith("tags")) return false;
            }
            catch (Exception)
            {
            }

            FamilyPlacementType? placement = null;
            try
            {
                placement = fam.FamilyPlacementType;
            }
            catch (Exception)
            {
            }

            if (kind == "drafting")
                return placement == FamilyPlacementType.ViewBased || placement == FamilyPlacementType.CurveBasedDetail;
            return placement != FamilyPlacementType.OneLevelBasedHosted && placement != FamilyPlacementType.Adaptive;
        }

        public static string TypeName(Element symbol)
        {
            Parameter p = symbol.get_Parameter(BuiltInParameter.SYMBOL_NAME_PARAM);
            if (p != null)
            {
                string value = p.AsString();
                if (!string.IsNullOrEmpty(value)) return value;
            }
            return symbol.Name;
        }

        /// <summary>Category, family and type, each sorted by name.</summary>
        public static List<CatNode> Harvest(Document doc, string kind)
        {
            HashSet<long> excluded = ExcludedCategories();
            var buckets = new Dictionary<string, List<FamilyNode>>();
            var classes = new Dictionary<string, Category>();
            foreach (Family fam in new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>())
            {
                try
                {
                    if (!FamilyAllowed(fam, kind, excluded)) continue;
                    var types = new List<TypeNode>();
                    foreach (ElementId sid in fam.GetFamilySymbolIds())
                    {
                        Element sym = doc.GetElement(sid);
                        if (sym != null) types.Add(new TypeNode(TypeName(sym), sid));
                    }
                    if (types.Count == 0) continue;
                    types.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                    string cat = fam.FamilyCategory.Name;
                    List<FamilyNode> list;
                    if (!buckets.TryGetValue(cat, out list))
                    {
                        buckets[cat] = list = new List<FamilyNode>();
                        classes[cat] = fam.FamilyCategory;
                    }
                    list.Add(new FamilyNode(fam.Name, types));
                }
                catch (Exception)
                {
                }
            }
            var cats = new List<CatNode>();
            foreach (string name in buckets.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                List<FamilyNode> fams = buckets[name];
                fams.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
                var node = new CatNode(name, fams);
                try
                {
                    // the Family Catalogue's (and Harvester's) discipline and System Families folder for this category
                    bool isSystem;
                    List<string> disciplines = FhvGroups.Classify(classes[name], out isSystem);
                    if (disciplines.Count > 0) node.Discipline = disciplines[0];
                    node.System = isSystem;
                }
                catch (Exception)
                {
                }
                cats.Add(node);
            }
            return cats;
        }

        /// <summary>Loaded Multi-Category tags as "Family : Type" and their id.</summary>
        public static List<KeyValuePair<string, ElementId>> MultiCategoryTagTypes(Document doc)
        {
            var list = new List<KeyValuePair<string, ElementId>>();
            foreach (Element e in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_MultiCategoryTags).WhereElementIsElementType())
            {
                try
                {
                    var sym = e as FamilySymbol;
                    if (sym == null) continue;
                    list.Add(new KeyValuePair<string, ElementId>(sym.Family.Name + " : " + TypeName(sym), sym.Id));
                }
                catch (Exception)
                {
                }
            }
            list.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        public static List<KeyValuePair<string, TextNoteType>> TextNoteTypes(Document doc)
        {
            var list = new List<KeyValuePair<string, TextNoteType>>();
            try
            {
                foreach (TextNoteType t in new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>())
                    list.Add(new KeyValuePair<string, TextNoteType>(t.Name, t));
            }
            catch (Exception)
            {
            }
            list.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        /// <summary>The wanted text style, or the first one when it is not found (exact says which).</summary>
        public static TextNoteType FindTextType(Document doc, string wanted, out bool exact)
        {
            exact = false;
            List<KeyValuePair<string, TextNoteType>> types = TextNoteTypes(doc);
            if (types.Count == 0) return null;
            string w = (wanted ?? "").Trim().ToLowerInvariant();
            foreach (var pair in types)
            {
                if (pair.Key.Trim().ToLowerInvariant() == w)
                {
                    exact = true;
                    return pair.Value;
                }
            }
            return types[0].Value;
        }

        /// <summary>Alphabetical; empty for a model that is not workshared.</summary>
        public static List<KeyValuePair<string, Workset>> UserWorksets(Document doc)
        {
            var list = new List<KeyValuePair<string, Workset>>();
            if (!doc.IsWorkshared) return list;
            try
            {
                foreach (Workset ws in new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset))
                    list.Add(new KeyValuePair<string, Workset>(ws.Name, ws));
            }
            catch (Exception)
            {
            }
            list.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        /// <summary>Makes the wanted workset active. Returns the previous one (null when not workshared) and a note on where elements went.</summary>
        private static WorksetId ActivateWorkset(Document doc, string wanted, out string note)
        {
            if (!doc.IsWorkshared)
            {
                note = "not workshared";
                return null;
            }
            WorksetTable table = doc.GetWorksetTable();
            WorksetId previous = table.GetActiveWorksetId();
            string w = (wanted ?? "").Trim().ToLowerInvariant();
            if (w.Length > 0)
            {
                foreach (var pair in UserWorksets(doc))
                {
                    if (pair.Key.Trim().ToLowerInvariant() == w)
                    {
                        table.SetActiveWorksetId(pair.Value.Id);
                        note = pair.Key;
                        return previous;
                    }
                }
            }
            string name;
            try
            {
                name = table.GetWorkset(previous).Name;
            }
            catch (Exception)
            {
                name = "the active workset";
            }
            note = w.Length > 0 ? name + " (\"" + wanted + "\" not found)" : name;
            return previous;
        }

        // ---- placement -------------------------------------------------------------------------------

        /// <summary>Deletes warnings so Revit does not stop a run with a dialog nobody asked for. Errors are left alone: those roll back.</summary>
        private sealed class SwallowWarnings : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                try
                {
                    foreach (FailureMessageAccessor msg in accessor.GetFailureMessages())
                    {
                        try
                        {
                            if (msg.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(msg);
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
                catch (Exception)
                {
                }
                return FailureProcessingResult.Continue;
            }
        }

        private static Transaction Quiet(Transaction t)
        {
            try
            {
                FailureHandlingOptions opts = t.GetFailureHandlingOptions();
                opts.SetFailuresPreprocessor(new SwallowWarnings());
                t.SetFailureHandlingOptions(opts);
            }
            catch (Exception)
            {
            }
            return t;
        }

        private static void Activate(Document doc, FamilySymbol symbol)
        {
            if (!symbol.IsActive)
            {
                symbol.Activate();
                doc.Regenerate();
            }
        }

        /// <summary>Places one instance, choosing the overload its placement type needs.</summary>
        private static FamilyInstance PlaceOne(Document doc, FamilySymbol symbol, XYZ point, View view, Level level, bool isDrafting)
        {
            Activate(doc, symbol);
            FamilyPlacementType? kind = null;
            try
            {
                kind = symbol.Family.FamilyPlacementType;
            }
            catch (Exception)
            {
            }
            Line line = Line.CreateBound(point, new XYZ(point.X + 1000.0 * Mm, point.Y, point.Z));

            // Line-based detail items first: they need the curve overload in a drafting view too. Checking the
            // drafting view first sent them through the point overload, which refuses them.
            if (kind == FamilyPlacementType.CurveBasedDetail) return doc.Create.NewFamilyInstance(line, symbol, view);
            if (isDrafting || kind == FamilyPlacementType.ViewBased) return doc.Create.NewFamilyInstance(point, symbol, view);
            if (kind == FamilyPlacementType.CurveBased || kind == FamilyPlacementType.CurveDrivenStructural)
            {
                if (level == null) return doc.Create.NewFamilyInstance(line, symbol, view);
                return doc.Create.NewFamilyInstance(line, symbol, level, StructuralType.NonStructural);
            }
            if (level != null) return doc.Create.NewFamilyInstance(point, symbol, level, StructuralType.NonStructural);
            return doc.Create.NewFamilyInstance(point, symbol, view);
        }

        /// <summary>
        /// The parameters that lift an instance off its level: elevation from level (most point families, which bring their
        /// family's default elevation with them), offset from host (work-plane based), base offset (columns) and the start /
        /// end / z offsets of framing. All exist in Revit 2023 to 2027.
        /// </summary>
        private static readonly BuiltInParameter[] ElevationParams =
        {
            BuiltInParameter.INSTANCE_ELEVATION_PARAM, BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM,
            BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM, BuiltInParameter.STRUCTURAL_BEAM_END0_ELEVATION,
            BuiltInParameter.STRUCTURAL_BEAM_END1_ELEVATION, BuiltInParameter.Z_OFFSET_VALUE,
        };

        /// <summary>
        /// Sets the instance's elevation / offsets from its level to 0. Returns "set" when one was changed, "zero" when all
        /// were already 0, "none" when it has none that can be written (view-based families, hosted ones Revit fixes).
        /// </summary>
        private static string ZeroElevation(FamilyInstance inst, List<string> changedNames)
        {
            bool any = false, changed = false;
            foreach (BuiltInParameter bip in ElevationParams)
            {
                try
                {
                    Parameter p = inst.get_Parameter(bip);
                    if (p == null || p.IsReadOnly || p.StorageType != StorageType.Double) continue;
                    any = true;
                    if (Math.Abs(p.AsDouble()) < 1e-9) continue;
                    if (p.Set(0.0))
                    {
                        changed = true;
                        string name = p.Definition != null ? p.Definition.Name : bip.ToString();
                        if (!changedNames.Contains(name)) changedNames.Add(name);
                    }
                }
                catch (Exception)
                {
                }
            }
            return changed ? "set" : any ? "zero" : "none";
        }

        /// <summary>Where the instance actually ended up; tag offsets are measured from there.</summary>
        private static XYZ AnchorPoint(Element elem, XYZ fallback)
        {
            try
            {
                Location loc = elem.Location;
                var lp = loc as LocationPoint;
                if (lp != null) return lp.Point;
                var lc = loc as LocationCurve;
                if (lc != null) return lc.Curve.Evaluate(0.5, true);
            }
            catch (Exception)
            {
            }
            try
            {
                BoundingBoxXYZ box = elem.get_BoundingBox(null);
                if (box != null) return new XYZ((box.Min.X + box.Max.X) / 2.0, (box.Min.Y + box.Max.Y) / 2.0, fallback.Z);
            }
            catch (Exception)
            {
            }
            return fallback;
        }

        private static IndependentTag MakeTag(Document doc, View view, Element elem, ElementId tagTypeId, XYZ point)
        {
            try
            {
                var sym = doc.GetElement(tagTypeId) as FamilySymbol;
                if (sym != null && !sym.IsActive)
                {
                    sym.Activate();
                    doc.Regenerate();
                }
                IndependentTag tag = IndependentTag.Create(doc, tagTypeId, view.Id, new Reference(elem), false, TagOrientation.Horizontal, point);
                if (tag != null)
                {
                    try
                    {
                        tag.HasLeader = false;
                    }
                    catch (Exception)
                    {
                    }
                }
                return tag;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Revit ignores the creation point for some categories (detail items in a drafting view among them) and
        /// parks the head on the element. Set after a regenerate, where it takes, and read back. True when the
        /// head is within a millimetre of where it was asked.
        /// </summary>
        private static bool SetTagHead(IndependentTag tag, XYZ point)
        {
            try
            {
                tag.TagHeadPosition = point;
            }
            catch (Exception)
            {
                return false;
            }
            try
            {
                return tag.TagHeadPosition.DistanceTo(point) < Mm;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static TextNote MakeHeading(Document doc, View view, string text, XYZ point, TextNoteType tnt)
        {
            if (tnt == null) return null;
            try
            {
                return TextNote.Create(doc, view.Id, point, text, tnt.Id);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private sealed class Placed
        {
            public ElementId ElemId;
            public XYZ Point;
            public bool First;
        }

        /// <summary>
        /// Runs a placement. Returns null when nothing was attempted (refused view, escaped pick). Must run in
        /// Revit's API context, which the ExternalEvent gives it.
        /// </summary>
        public static PlacementResult Execute(UIApplication uiapp, PlacementRequest req, Action<string, List<MsgLine>, string, List<ResultRow>> message, Func<IDisposable> hintFactory = null)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            View view = uidoc.ActiveView;
            string footer = "RevoBIM  v" + FmpCore.Version;

            string kind = ViewKind(view);
            if (kind == null)
            {
                message(ToolName, new List<MsgLine>
                {
                    new MsgLine("Unsupported view", "head"),
                    new MsgLine("Switch to a floor plan or a drafting view and run the tool again.", "body"),
                }, footer, null);
                FmpLog.Write("run: refused, the active view is not a plan or a drafting view");
                return null;
            }
            if (kind != req.Kind)
            {
                message(ToolName, new List<MsgLine>
                {
                    new MsgLine("The active view has changed", "head"),
                    new MsgLine("The family list was built for a " + req.Kind + " view but the active view is now a " + kind + " view. Press Reload, then Run again.", "warn"),
                }, footer, null);
                FmpLog.Write("run: refused, the view changed from " + req.Kind + " to " + kind);
                return null;
            }

            bool isDrafting = kind == "drafting";
            Level level = isDrafting ? null : (view as ViewPlan)?.GenLevel;

            XYZ start;
            IDisposable hint = hintFactory == null ? null : hintFactory();
            try
            {
                start = uidoc.Selection.PickPoint("Click the start point - the top of the first category column");
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                FmpLog.Write("run: pick cancelled");
                return null;
            }
            finally
            {
                if (hint != null) hint.Dispose();
            }

            double baseZ = level != null ? level.Elevation : start.Z;
            double vertFt = req.FamilySpacing * Mm;
            double colFt = req.ColumnSpacing * Mm;
            double gapFt = vertFt * (req.GroupGap / 100.0);
            double famOffFt = req.FamilyTagOffset * Mm;
            double typeOffFt = req.TypeTagOffset * Mm;
            double headFt = req.HeadingOffset * Mm;

            bool exact;
            TextNoteType tnt = FindTextType(doc, req.HeadingStyle, out exact);
            string styleNote = tnt == null ? "no text style in the project"
                : exact ? tnt.Name : tnt.Name + " (\"" + req.HeadingStyle + "\" not found)";

            var result = new PlacementResult { HeadingStyle = styleNote, View = view.Name, Kind = kind, Scale = req.Scale };
            var placed = new List<Placed>();

            string wsNote;
            WorksetId previousWs = ActivateWorkset(doc, req.WorksetName, out wsNote);
            result.Workset = wsNote;
            FmpLog.Write("run: view \"" + view.Name + "\" (" + kind + ", 1:" + FmtNum(req.Scale) + "), " + req.Groups.Count
                         + " categories, workset " + wsNote + ", start (" + FmtNum(start.X) + ", " + FmtNum(start.Y) + ")");

            var group = new TransactionGroup(doc, "RevoBIM | Family Management Placer");
            group.Start();
            try
            {
                // ---- instances --------------------------------------------------------------------
                Transaction t = Quiet(new Transaction(doc, "RevoBIM | Place families"));
                t.Start();
                for (int ci = 0; ci < req.Groups.Count; ci++)
                {
                    CategoryGroup cg = req.Groups[ci];
                    double x = start.X + ci * colFt;
                    result.Columns.Add(new KeyValuePair<string, double>(cg.Name, x));
                    result.Placed[cg.Name] = 0;
                    result.Skipped[cg.Name] = 0;
                    var cursor = new ColumnCursor(vertFt, gapFt);
                    foreach (FamilyGroup fg in cg.Families)
                    {
                        cursor.BeginFamily();
                        bool first = true;
                        foreach (object sidObj in fg.SymbolIds)
                        {
                            var symbol = doc.GetElement((ElementId)sidObj) as FamilySymbol;
                            var point = new XYZ(x, start.Y + cursor.Offset(), baseZ);
                            FamilyInstance inst = null;
                            if (symbol != null)
                            {
                                var sub = new SubTransaction(doc);
                                sub.Start();
                                try
                                {
                                    inst = PlaceOne(doc, symbol, point, view, level, isDrafting);
                                }
                                catch (Exception err)
                                {
                                    inst = null;
                                    FmpLog.Write("place: " + cg.Name + " / " + fg.Name + " / " + TypeName(symbol) + " refused: " + err.Message);
                                }
                                if (inst == null) sub.RollBack();
                                else sub.Commit();
                            }
                            if (inst == null)
                            {
                                result.Skipped[cg.Name]++;
                                continue;
                            }
                            placed.Add(new Placed { ElemId = inst.Id, Point = point, First = first });
                            result.Placed[cg.Name]++;
                            cursor.Advance();
                            first = false;
                        }
                    }
                }

                // ---- elevation 0 mm (Settings, off by default): from the level of the active plan view ---------------
                if (req.ZeroElevation)
                {
                    if (level == null) FmpLog.Write("elevation: 0 mm asked, but a drafting view has no level - left as placed");
                    else
                    {
                        int set = 0, already = 0, none = 0;
                        var names = new List<string>();
                        foreach (Placed rec in placed)
                        {
                            var inst = doc.GetElement(rec.ElemId) as FamilyInstance;
                            string outcome = inst == null ? "none" : ZeroElevation(inst, names);
                            if (outcome == "set") set++;
                            else if (outcome == "zero") already++;
                            else none++;
                        }
                        result.ElevationNote = set + " set to 0 mm, " + already + " already at 0 mm" + (none > 0 ? ", " + none + " with no elevation to set" : "");
                        FmpLog.Write("elevation: level \"" + level.Name + "\" (" + FmtNum(level.Elevation / Mm) + " mm), " + result.ElevationNote
                                     + (names.Count > 0 ? ", parameters " + string.Join(" / ", names) : ""));
                    }
                }
                t.Commit();

                // ---- tags -------------------------------------------------------------------------
                if (req.DoTagging && (req.FamilyTagId != null || req.TypeTagId != null))
                {
                    Transaction t2 = Quiet(new Transaction(doc, "RevoBIM | Tag families"));
                    t2.Start();
                    doc.Regenerate();
                    var wanted = new List<KeyValuePair<IndependentTag, XYZ>>();
                    foreach (Placed rec in placed)
                    {
                        Element elem = doc.GetElement(rec.ElemId);
                        if (elem == null) continue;
                        XYZ p = AnchorPoint(elem, rec.Point);
                        if (req.TypeTagId != null)
                        {
                            var target = new XYZ(p.X + typeOffFt, p.Y, p.Z);
                            IndependentTag tag = MakeTag(doc, view, elem, (ElementId)req.TypeTagId, target);
                            if (tag != null) wanted.Add(new KeyValuePair<IndependentTag, XYZ>(tag, target));
                        }
                        if (rec.First && req.FamilyTagId != null)
                        {
                            var target = new XYZ(p.X, p.Y + famOffFt, p.Z);
                            IndependentTag tag = MakeTag(doc, view, elem, (ElementId)req.FamilyTagId, target);
                            if (tag != null) wanted.Add(new KeyValuePair<IndependentTag, XYZ>(tag, target));
                        }
                    }
                    result.Tags = wanted.Count;
                    doc.Regenerate();
                    foreach (var pair in wanted) if (SetTagHead(pair.Key, pair.Value)) result.TagsMoved++;
                    t2.Commit();
                }

                // ---- headings ---------------------------------------------------------------------
                if (req.ShowHeadings && result.Columns.Count > 0)
                {
                    result.HeadingsWanted = result.Columns.Count;
                    Transaction t3 = Quiet(new Transaction(doc, "RevoBIM | Category headings"));
                    t3.Start();
                    foreach (var col in result.Columns)
                    {
                        var hp = new XYZ(col.Value, start.Y + headFt, baseZ);
                        if (MakeHeading(doc, view, col.Key, hp, tnt) != null) result.Headings++;
                    }
                    t3.Commit();
                }

                group.Assimilate();
            }
            catch (Exception)
            {
                try
                {
                    group.RollBack();
                }
                catch (Exception)
                {
                }
                throw;
            }
            finally
            {
                if (previousWs != null)
                {
                    try
                    {
                        doc.GetWorksetTable().SetActiveWorksetId(previousWs);
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            try
            {
                uidoc.RefreshActiveView();
            }
            catch (Exception)
            {
            }
            FmpLog.Write("result: placed " + result.TotalPlaced() + ", skipped " + result.Skipped.Values.Sum() + ", tags " + result.Tags
                         + " (" + result.TagsMoved + " positioned), headings " + result.Headings + "/" + result.HeadingsWanted
                         + ", heading style " + result.HeadingStyle);
            return result;
        }

        /// <summary>The results window text. forceReason is set when it is shown regardless of the setting.</summary>
        public static void Report(PlacementResult result, Action<string, List<MsgLine>, string, List<ResultRow>> message, string forceReason = null)
        {
            var rows = new List<ResultRow>();
            int totalP = 0, totalS = 0;
            foreach (var col in result.Columns)
            {
                int p, s;
                result.Placed.TryGetValue(col.Key, out p);
                result.Skipped.TryGetValue(col.Key, out s);
                totalP += p;
                totalS += s;
                rows.Add(new ResultRow { Label = col.Key, Placed = p, Skipped = s });
            }
            rows.Add(new ResultRow { Label = "TOTAL", Placed = totalP, Skipped = totalS });

            var lines = new List<MsgLine>();
            if (totalP > 0)
            {
                lines.Add(new MsgLine("Placement complete", "head"));
                lines.Add(new MsgLine(totalP + " instances across " + result.Columns.Count + " categories in \"" + result.View + "\".", "body"));
            }
            else
            {
                lines.Add(new MsgLine("Nothing was placed", "head"));
                lines.Add(new MsgLine("Revit refused every selected type in \"" + result.View + "\". The table shows which categories they were in.", "warn"));
            }
            if (!string.IsNullOrEmpty(forceReason)) lines.Add(new MsgLine(forceReason, "muted"));
            if (totalP > 0 && totalS > 0) lines.Add(new MsgLine(totalS + " types could not be placed in this view and were skipped.", "warn"));
            lines.Add(new MsgLine("Tags: " + result.Tags + " placed, " + result.TagsMoved + " positioned    Headings: " + result.Headings
                                  + "    Workset: " + result.Workset, "muted"));
            if (result.Tags > 0 && result.TagsMoved < result.Tags)
                lines.Add(new MsgLine((result.Tags - result.TagsMoved) + " tags would not move to their offset and are sitting on their element.", "warn"));
            if (result.ElevationNote.Length > 0) lines.Add(new MsgLine("Elevation: " + result.ElevationNote, "muted"));
            if (result.HeadingsWanted > 0)
            {
                lines.Add(new MsgLine("Heading text style: " + result.HeadingStyle, "muted"));
                int missing = result.HeadingsWanted - result.Headings;
                if (missing > 0) lines.Add(new MsgLine(missing + " headings could not be placed.", "warn"));
            }
            message(ToolName, lines, "RevoBIM  v" + FmpCore.Version + "   |   spacing 1:" + FmtNum(result.Scale), rows);
        }
    }

    /// <summary>Runs one placement from the modeless window, in Revit's API context.</summary>
    public sealed class PlacerHandler : IExternalEventHandler
    {
        public PlacementRequest Request;
        public Action<string, List<MsgLine>, string, List<ResultRow>> Message;
        /// <summary>Called when the run is over: true leaves the window open (restored), false closes it.</summary>
        public Action<bool> Finish;
        /// <summary>Shows the floating "click to place" prompt while the pick is open; dispose to close it.</summary>
        public Func<IDisposable> Hint;

        public void Execute(UIApplication uiapp)
        {
            PlacementRequest req = Request;
            Request = null;
            if (req == null) return;
            string footer = "RevoBIM  v" + FmpCore.Version;
            try
            {
                PlacementResult result = FmpRevit.Execute(uiapp, req, Message, Hint);
                if (result == null)
                {
                    Finish(true);
                    return;
                }
                if (result.TotalPlaced() == 0)
                {
                    // silence here would make the run look like it did nothing
                    FmpRevit.Report(result, Message, "Shown because nothing landed, whatever the results setting says.");
                    Finish(true);
                    return;
                }
                if (req.ShowResults) FmpRevit.Report(result, Message);
                Finish(req.KeepOpen);
            }
            catch (Exception err)
            {
                FmpLog.Write("error: " + err);
                string text = err.ToString();
                if (text.Length > 1600) text = text.Substring(text.Length - 1600);
                Message(FmpCore.ToolName, new List<MsgLine>
                {
                    new MsgLine("Something went wrong", "head"),
                    new MsgLine("Everything this run created has been rolled back.", "body"),
                    new MsgLine(text, "muted"),
                }, footer, null);
                Finish(true);
            }
        }

        public string GetName() { return "RevoBIM Family Management Placer"; }
    }
}
