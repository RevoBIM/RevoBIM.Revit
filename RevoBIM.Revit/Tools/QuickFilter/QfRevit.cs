using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using RevoBIM.Helpers;
using RevoBIM.Tools.HangerAutomation;

namespace RevoBIM.Tools.QuickFilter
{
    /// <summary>
    /// What one Quick Filter window has done to its model: the filters it made, where they were applied, and the test
    /// that is live. Bound to the model the window opened on; every request checks it is still that one.
    /// </summary>
    internal sealed class QfSession
    {
        /// <summary>A filter on the tested view as it was before the test, so a test made straight on the view can be undone.</summary>
        public sealed class Entry
        {
            public ElementId FilterId;
            public bool Had;
            public bool Visible;
            public bool? Enabled;
            public OverrideGraphicSettings Overrides;
        }

        public sealed class LiveTest
        {
            public ElementId ViewId;
            /// <summary>tvp: Temporary View Properties this tool switched on; existing: the user's own; direct: on the view itself.</summary>
            public string Mode = "direct";
            public List<Entry> Entries = new List<Entry>();
            /// <summary>The view as it was read before the test began.</summary>
            public QfViewInfo Info;
        }

        public sealed class Saved
        {
            public Dictionary<string, ElementId> Filters;
            public HashSet<string> Created;
            public LiveTest Test;
        }

        public readonly Document Doc;
        public readonly string DocKey;
        /// <summary>Filter key (<see cref="QfSpec.Key"/>) to the filter made for it.</summary>
        public Dictionary<string, ElementId> Filters = new Dictionary<string, ElementId>();
        /// <summary>Keys of the filters this window created.</summary>
        public HashSet<string> Created = new HashSet<string>();
        /// <summary>Keys applied to a view or a view template, which are therefore kept when the window closes.</summary>
        public readonly HashSet<string> Applied = new HashSet<string>();
        public LiveTest Test;
        /// <summary>The line and fill patterns of this model that an override may name.</summary>
        public readonly HashSet<long> Patterns = new HashSet<long>();

        public QfSession(Document doc)
        {
            Doc = doc;
            DocKey = QfRevit.DocKey(doc);
        }

        public bool Open
        {
            get { return Doc != null && Doc.IsValidObject; }
        }

        /// <summary>Whether closing has anything to put back: a live test, or filters made only for a test.</summary>
        public bool NeedsCleanup
        {
            get { return Test != null || Created.Any(k => !Applied.Contains(k)); }
        }

        public HashSet<string> OwnNamesLower()
        {
            var names = new HashSet<string>();
            if (!Open) return names;
            foreach (ElementId id in Filters.Values)
            {
                Element filter = Doc.GetElement(id);
                if (filter != null) names.Add(filter.Name.ToLowerInvariant());
            }
            return names;
        }

        /// <summary>The state to go back to when Revit rolls a request back, so it matches the model again.</summary>
        public Saved Save()
        {
            return new Saved { Filters = new Dictionary<string, ElementId>(Filters), Created = new HashSet<string>(Created), Test = Test };
        }

        public void Restore(Saved saved)
        {
            Filters = saved.Filters;
            Created = saved.Created;
            Test = saved.Test;
        }
    }

    /// <summary>
    /// Everything of Quick Filter that touches the Revit API (port of qf_core.py). The first reads run in the command;
    /// after that the window is modeless, so each Job* runs inside its ExternalEvent (Helpers\ApiRunner).
    /// </summary>
    internal static class QfRevit
    {
        private sealed class Made
        {
            public QfSpec Spec;
            public ElementId FilterId;
        }

        public static string DocKey(Document doc)
        {
            try
            {
                return string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName;
            }
            catch (Exception)
            {
                return "";
            }
        }

        // ------------------------------------------------------------------ reading the selection

        private static HashSet<long> FilterableCategories()
        {
            return new HashSet<long>(ParameterFilterUtilities.GetAllFilterableCategories().Select(id => id.Value));
        }

        /// <summary>The element as a filter sees it, or null and why it cannot be used.</summary>
        private static QfItem Describe(Element element, out string why)
        {
            why = "";
            if (element == null)
            {
                why = "element not found";
                return null;
            }
            if (element is RevitLinkInstance)
            {
                why = "whole link selected";
                return null;
            }
            Category category = element.Category;
            if (category == null)
            {
                why = "no category";
                return null;
            }
            string family = "", type = "";
            try
            {
                var instance = element as FamilyInstance;
                if (instance != null && instance.Symbol != null)
                {
                    family = instance.Symbol.FamilyName ?? "";
                    type = instance.Symbol.Name ?? "";
                }
                else
                {
                    var elementType = element.Document.GetElement(element.GetTypeId()) as ElementType;
                    if (elementType != null)
                    {
                        family = elementType.FamilyName ?? "";
                        type = elementType.Name ?? "";
                    }
                }
            }
            catch (Exception ex)
            {
                QfLog.Add("describe failed on " + element.Id.Value + ": " + ex.Message);
            }
            if (family.Length == 0 && type.Length == 0)
            {
                why = "no family or type name";
                return null;
            }
            return new QfItem { Category = category.Name, CategoryId = category.Id.Value, Family = family, Type = type };
        }

        /// <summary>An element selected or picked: in this model, or inside the link instance named.</summary>
        private sealed class Found
        {
            public Element Element;
            /// <summary>The linked model's title; null for an element of this model.</summary>
            public string Link;
            public long LinkId;
        }

        private static QfSelection Collect(Document doc, IEnumerable<Found> elements)
        {
            var data = new QfSelection();
            HashSet<long> filterable = FilterableCategories();
            foreach (Found found in elements)
            {
                bool linked = found.Link != null;
                string why;
                QfItem item = Describe(found.Element, out why);
                if (item == null) data.Skip(why);
                else if (!filterable.Contains(item.CategoryId)) data.Skip("category not filterable (" + item.Category + ")");
                else if (linked && !QfCore.LinkedCategoryOk(item.CategoryId)) data.Skip("custom category in link (" + item.Category + ")");
                else
                {
                    item.Linked = linked;
                    item.Ref = found.LinkId + ":" + found.Element.Id.Value;
                    if (linked && !data.Links.Contains(found.Link)) data.Links.Add(found.Link);
                    data.Items.Add(item);
                }
            }
            // which rule parameters each category can be filtered by, read once so the window can work out any
            // combination the user leaves ticked without asking Revit again
            foreach (QfItem item in data.Items)
                if (!data.ParamsByCat.ContainsKey(item.CategoryId)) data.ParamsByCat[item.CategoryId] = RuleParamsOf(doc, item.CategoryId);
            return data;
        }

        private static HashSet<string> RuleParamsOf(Document doc, long categoryId)
        {
            var names = new HashSet<string>();
            try
            {
                var filterable = new HashSet<long>(ParameterFilterUtilities
                    .GetFilterableParametersInCommon(doc, new List<ElementId> { RevitCompat.Id(categoryId) }).Select(id => id.Value));
                foreach (string name in QfCore.RuleParams.Values.SelectMany(n => n))
                {
                    BuiltInParameter parameter;
                    if (Enum.TryParse(name, out parameter) && filterable.Contains(new ElementId(parameter).Value)) names.Add(name);
                }
            }
            catch (Exception ex)
            {
                QfLog.Add("GetFilterableParametersInCommon failed for category " + categoryId + ": " + ex.Message);
            }
            return names;
        }

        private static List<Found> LinkedElements(Document doc, IEnumerable<Reference> references)
        {
            var found = new List<Found>();
            foreach (Reference reference in references)
            {
                try
                {
                    if (reference.LinkedElementId == ElementId.InvalidElementId) continue;
                    var link = doc.GetElement(reference.ElementId) as RevitLinkInstance;
                    Document linked = link == null ? null : link.GetLinkDocument();
                    if (linked == null) continue;
                    found.Add(new Found { Element = linked.GetElement(reference.LinkedElementId), Link = linked.Title ?? "", LinkId = link.Id.Value });
                }
                catch (Exception ex)
                {
                    QfLog.Add("link reference skipped: " + ex.Message);
                }
            }
            return found;
        }

        private static IEnumerable<Found> HostElements(Document doc, IEnumerable<ElementId> ids)
        {
            return ids.Select(id => new Found { Element = doc.GetElement(id) });
        }

        /// <summary>
        /// What is selected in Revit, host elements and elements inside links (Tab into the link) together: all of it is
        /// the basis for the filter.
        /// </summary>
        public static QfSelection ReadSelection(UIDocument uidoc)
        {
            Document doc = uidoc.Document;
            IList<Reference> references;
            try
            {
                references = uidoc.Selection.GetReferences();
            }
            catch (Exception ex)
            {
                QfLog.Add("GetReferences failed: " + ex.Message);
                references = new List<Reference>();
            }
            List<Found> linked = LinkedElements(doc, references);
            // a link instance comes with the elements selected inside it: it is not a host element of the selection
            var links = new HashSet<long>(linked.Select(f => f.LinkId));
            List<ElementId> host = uidoc.Selection.GetElementIds().Where(id => !links.Contains(id.Value)).ToList();
            QfLog.Add("selection: " + host.Count + " host, " + linked.Count + " linked element(s)");
            return Collect(doc, HostElements(doc, host).Concat(linked));
        }

        // ------------------------------------------------------------------ the project and the view

        public static HashSet<string> FilterNamesLower(Document doc)
        {
            return new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Select(f => f.Name.ToLowerInvariant()));
        }

        public static QfViewInfo ViewInfo(Document doc, View view)
        {
            var info = new QfViewInfo();
            if (view == null) return info;
            info.ViewId = view.Id.Value;
            info.Name = view.Name;
            try
            {
                info.OverridesAllowed = !view.IsTemplate && view.AreGraphicsOverridesAllowed();
            }
            catch (Exception)
            {
            }
            var template = doc.GetElement(view.ViewTemplateId) as View;
            if (template == null) return info;
            info.TemplateValid = true;
            info.TemplateId = template.Id.Value;
            info.TemplateName = template.Name;
            info.TemplateControlsFilters = TemplateControlsFilters(template);
            return info;
        }

        /// <summary>Whether the template has Filters ticked in its Include column, so a view on it cannot hold its own.</summary>
        private static bool TemplateControlsFilters(View template)
        {
            try
            {
                long filters = new ElementId(BuiltInParameter.VIS_GRAPHICS_FILTERS).Value;
                return template.GetNonControlledTemplateParameterIds().All(id => id.Value != filters);
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>The line and fill patterns, for the override editor: Solid first, then by name; solid fills before the rest.</summary>
        public static QfPatterns ReadPatterns(Document doc)
        {
            var patterns = new QfPatterns();
            try
            {
                patterns.Lines.Add(new QfPattern { Id = LinePatternElement.GetSolidPatternId().Value, Name = "Solid", Solid = true });
                patterns.Lines.AddRange(new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement))
                    .Select(p => new QfPattern { Id = p.Id.Value, Name = p.Name })
                    .OrderBy(p => p.Name.ToLowerInvariant(), StringComparer.Ordinal));
            }
            catch (Exception ex)
            {
                QfLog.Add("line patterns: " + ex.Message);
            }
            try
            {
                foreach (FillPatternElement element in new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>())
                {
                    var pattern = new QfPattern { Id = element.Id.Value, Name = element.Name };
                    try
                    {
                        FillPattern fill = element.GetFillPattern();
                        pattern.Solid = fill.IsSolidFill;
                        pattern.Target = fill.Target.ToString();
                    }
                    catch (Exception)
                    {
                    }
                    patterns.Fills.Add(pattern);
                }
                patterns.Fills = patterns.Fills.OrderBy(p => !p.Solid).ThenBy(p => p.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
            }
            catch (Exception ex)
            {
                QfLog.Add("fill patterns: " + ex.Message);
            }
            return patterns;
        }

        // ------------------------------------------------------------------ transactions and worksharing

        /// <summary>One transaction round the body; an exception rolls it back and goes on, and so does a commit Revit refuses.</summary>
        private static void Run(Document doc, string name, Action body)
        {
            TransactionStatus status = RevoTransaction.Run(doc, name, body, new RevoWarningsDeleted(QfLog.Add));
            if (status != TransactionStatus.Committed)
                throw new InvalidOperationException("Revit did not commit \"" + name + "\" (" + status + ")");
        }

        /// <summary>"" when the element can be edited (always, in a model that is not workshared), else who has it.</summary>
        private static string Checkout(Document doc, ElementId id)
        {
            if (!doc.IsWorkshared) return "";
            try
            {
                if (WorksharingUtils.CheckoutElements(doc, new List<ElementId> { id }).Contains(id)) return "";
            }
            catch (Exception ex)
            {
                QfLog.Add("checkout failed: " + ex.Message);
            }
            string owner = "";
            try
            {
                owner = WorksharingUtils.GetWorksharingTooltipInfo(doc, id).Owner;
            }
            catch (Exception)
            {
            }
            return "Owned by " + (string.IsNullOrEmpty(owner) ? "another user" : owner) + " - ask them to sync and relinquish";
        }

        // ------------------------------------------------------------------ graphics

        private static void Set(List<string> skipped, string what, Action setter)
        {
            try
            {
                setter();
            }
            catch (Exception ex)
            {
                skipped.Add(what + " (" + ex.Message + ")");
            }
        }

        private static Color ToColor(QfRgb rgb)
        {
            return new Color(rgb.R, rgb.G, rgb.B);
        }

        /// <summary>
        /// The overrides a filter gets: only what the row overrides, everything else left "By ..." as in Revit's own
        /// dialog. An override Revit refuses is left out and named in <paramref name="skipped"/>, never fatal.
        /// </summary>
        private static OverrideGraphicSettings MakeOverrides(QfGraphics g, ISet<long> patterns, List<string> skipped)
        {
            var ogs = new OverrideGraphicSettings();
            Func<long?, bool> known = id => id != null && patterns.Contains(id.Value);

            if (g.ProjLine.Color != null) Set(skipped, "projection line colour", () => ogs.SetProjectionLineColor(ToColor(g.ProjLine.Color.Value)));
            if (known(g.ProjLine.Pattern)) Set(skipped, "projection line pattern", () => ogs.SetProjectionLinePatternId(RevitCompat.Id(g.ProjLine.Pattern.Value)));
            if (g.ProjLine.Weight != null) Set(skipped, "projection line weight", () => ogs.SetProjectionLineWeight(g.ProjLine.Weight.Value));
            if (g.CutLine.Color != null) Set(skipped, "cut line colour", () => ogs.SetCutLineColor(ToColor(g.CutLine.Color.Value)));
            if (known(g.CutLine.Pattern)) Set(skipped, "cut line pattern", () => ogs.SetCutLinePatternId(RevitCompat.Id(g.CutLine.Pattern.Value)));
            if (g.CutLine.Weight != null) Set(skipped, "cut line weight", () => ogs.SetCutLineWeight(g.CutLine.Weight.Value));

            if (g.ProjFg.Color != null) Set(skipped, "surface foreground colour", () => ogs.SetSurfaceForegroundPatternColor(ToColor(g.ProjFg.Color.Value)));
            if (known(g.ProjFg.Pattern)) Set(skipped, "surface foreground pattern", () => ogs.SetSurfaceForegroundPatternId(RevitCompat.Id(g.ProjFg.Pattern.Value)));
            if (g.ProjFg.Visible != null) Set(skipped, "surface foreground visibility", () => ogs.SetSurfaceForegroundPatternVisible(g.ProjFg.Visible.Value));
            if (g.ProjBg.Color != null) Set(skipped, "surface background colour", () => ogs.SetSurfaceBackgroundPatternColor(ToColor(g.ProjBg.Color.Value)));
            if (known(g.ProjBg.Pattern)) Set(skipped, "surface background pattern", () => ogs.SetSurfaceBackgroundPatternId(RevitCompat.Id(g.ProjBg.Pattern.Value)));
            if (g.ProjBg.Visible != null) Set(skipped, "surface background visibility", () => ogs.SetSurfaceBackgroundPatternVisible(g.ProjBg.Visible.Value));

            if (g.CutFg.Color != null) Set(skipped, "cut foreground colour", () => ogs.SetCutForegroundPatternColor(ToColor(g.CutFg.Color.Value)));
            if (known(g.CutFg.Pattern)) Set(skipped, "cut foreground pattern", () => ogs.SetCutForegroundPatternId(RevitCompat.Id(g.CutFg.Pattern.Value)));
            if (g.CutFg.Visible != null) Set(skipped, "cut foreground visibility", () => ogs.SetCutForegroundPatternVisible(g.CutFg.Visible.Value));
            if (g.CutBg.Color != null) Set(skipped, "cut background colour", () => ogs.SetCutBackgroundPatternColor(ToColor(g.CutBg.Color.Value)));
            if (known(g.CutBg.Pattern)) Set(skipped, "cut background pattern", () => ogs.SetCutBackgroundPatternId(RevitCompat.Id(g.CutBg.Pattern.Value)));
            if (g.CutBg.Visible != null) Set(skipped, "cut background visibility", () => ogs.SetCutBackgroundPatternVisible(g.CutBg.Visible.Value));

            if (g.Transparency != null) Set(skipped, "transparency", () => ogs.SetSurfaceTransparency(g.Transparency.Value));
            if (g.Halftone) Set(skipped, "halftone", () => ogs.SetHalftone(true));
            return ogs;
        }

        private static string SkipNote(List<string> skipped)
        {
            List<string> unique = skipped.Distinct().ToList();
            if (unique.Count == 0) return "";
            QfLog.Add("overrides skipped: " + string.Join("; ", unique));
            return "  (skipped: " + string.Join(", ", unique.Take(3)) + (unique.Count > 3 ? "..." : "") + ")";
        }

        // ------------------------------------------------------------------ making the filters

        private static ElementFilter RuleFilter(QfSpec spec)
        {
            BuiltInParameter parameter;
            if (spec.ParamName == null || !Enum.TryParse(spec.ParamName, out parameter))
                throw new InvalidOperationException("no parameter to filter " + string.Join(", ", spec.CategoryNames) + " by");
            var parameterId = new ElementId(parameter);
            List<ElementFilter> parts = spec.Values
                .Select(v => (ElementFilter)new ElementParameterFilter(ParameterFilterRuleFactory.CreateContainsRule(parameterId, v))).ToList();
            return parts.Count == 1 ? parts[0] : new LogicalOrFilter(parts);
        }

        private static ParameterFilterElement FilterOf(Document doc, QfSession session, string key)
        {
            ElementId id;
            return session.Filters.TryGetValue(key, out id) ? doc.GetElement(id) as ParameterFilterElement : null;
        }

        private static ElementId EnsureOne(Document doc, QfSpec spec, QfSession session)
        {
            var categories = new HashSet<ElementId>(spec.CategoryIds.Select(RevitCompat.Id));
            ElementFilter rule = RuleFilter(spec);
            if (!ParameterFilterElement.ElementFilterIsAcceptableForParameterFilterElement(doc, categories, rule))
                throw new InvalidOperationException("Revit will not accept this rule for " + string.Join(", ", spec.CategoryNames));

            ParameterFilterElement filter = FilterOf(doc, session, spec.Key);
            if ((filter == null || !string.Equals(filter.Name, spec.Name, StringComparison.OrdinalIgnoreCase))
                && !ParameterFilterElement.IsNameUnique(doc, spec.Name))
            {
                // a last check against the model itself: someone may have synced in a filter of this name since the
                // window read the list
                string free = QfCore.UniqueName(spec.Name, FilterNamesLower(doc));
                QfLog.Add("name in use: \"" + spec.Name + "\" -> \"" + free + "\"");
                spec.Name = free;
            }
            if (filter != null)
            {
                if (filter.Name != spec.Name) filter.Name = spec.Name;
                filter.SetCategories(categories);
                filter.SetElementFilter(rule);
                QfLog.Add("filter updated: " + spec.Name);
                return filter.Id;
            }
            filter = ParameterFilterElement.Create(doc, spec.Name, categories, rule);
            session.Filters[spec.Key] = filter.Id;
            session.Created.Add(spec.Key);
            QfLog.Add("filter created: " + spec.Name + " id " + filter.Id.Value);
            return filter.Id;
        }

        /// <summary>Deletes the filters made only for a test that match nothing on screen any more. Inside a transaction.</summary>
        private static void DropStale(Document doc, IEnumerable<QfSpec> specs, QfSession session)
        {
            var current = new HashSet<string>(specs.Select(s => s.Key));
            foreach (string key in QfCore.StaleKeys(session.Created, session.Applied, current))
            {
                ElementId id;
                if (session.Filters.TryGetValue(key, out id) && doc.GetElement(id) != null)
                {
                    doc.Delete(id);
                    QfLog.Add("stale test filter removed: " + key);
                }
                session.Filters.Remove(key);
                session.Created.Remove(key);
            }
        }

        /// <summary>
        /// The filters of the specs, made or brought up to date, in spec order. A filter that is to be renamed is first
        /// given a name nothing else has, so two filters can swap names without colliding.
        /// </summary>
        private static List<Made> EnsureFilters(Document doc, List<QfSpec> specs, QfSession session)
        {
            var made = new List<Made>();
            Run(doc, "Quick Filter - filters", () =>
            {
                DropStale(doc, specs, session);
                foreach (QfSpec spec in specs)
                {
                    ParameterFilterElement filter = FilterOf(doc, session, spec.Key);
                    if (filter != null && filter.Name != spec.Name) filter.Name = filter.Name + " (renaming " + filter.Id.Value + ")";
                }
                foreach (QfSpec spec in specs) made.Add(new Made { Spec = spec, FilterId = EnsureOne(doc, spec, session) });
            });
            return made;
        }

        /// <summary>Adds (or updates) one filter on a view or a view template with its graphics, and says how it was before.</summary>
        private static QfSession.Entry PutFilter(View view, Made made, ISet<long> patterns, List<string> skipped)
        {
            ElementId id = made.FilterId;
            var entry = new QfSession.Entry { FilterId = id, Had = view.IsFilterApplied(id) };
            if (entry.Had)
            {
                entry.Visible = view.GetFilterVisibility(id);
                entry.Overrides = view.GetFilterOverrides(id);
                entry.Enabled = view.GetIsFilterEnabled(id);
            }
            else view.AddFilter(id);
            QfGraphics g = made.Spec.Graphics;
            view.SetFilterOverrides(id, MakeOverrides(g, patterns, skipped));
            view.SetFilterVisibility(id, g.Visible);
            view.SetIsFilterEnabled(id, g.Enabled);
            return entry;
        }

        private static void Restore(View view, QfSession.Entry entry)
        {
            if (!view.IsFilterApplied(entry.FilterId)) return;
            if (!entry.Had)
            {
                view.RemoveFilter(entry.FilterId);
                return;
            }
            view.SetFilterOverrides(entry.FilterId, entry.Overrides);
            view.SetFilterVisibility(entry.FilterId, entry.Visible);
            if (entry.Enabled != null) view.SetIsFilterEnabled(entry.FilterId, entry.Enabled.Value);
        }

        /// <summary>The names of the filters Revit did not keep as asked. A call that returns nothing is not evidence.</summary>
        private static List<string> NotKept(View view, IEnumerable<Made> made)
        {
            return made.Where(m => !view.IsFilterApplied(m.FilterId) || view.GetFilterVisibility(m.FilterId) != m.Spec.Graphics.Visible)
                       .Select(m => m.Spec.Name).ToList();
        }

        // ------------------------------------------------------------------ the test

        /// <summary>Ends the live test and puts the view back. "" when it went, else what is left to do by hand.</summary>
        private static string EndTest(Document doc, QfSession session)
        {
            QfSession.LiveTest test = session.Test;
            if (test == null) return "";
            var view = doc.GetElement(test.ViewId) as View;
            if (view == null)
            {
                session.Test = null;
                return "Test view no longer exists";
            }
            Run(doc, "Quick Filter - end test", () =>
            {
                if (test.Mode == "tvp")
                {
                    view.EnableTemporaryViewPropertiesMode(ElementId.InvalidElementId);
                    if (view.IsTemporaryViewPropertiesModeEnabled()) view.DisableTemporaryViewMode(TemporaryViewMode.TemporaryViewProperties);
                }
                else foreach (QfSession.Entry entry in test.Entries) Restore(view, entry);
            });
            session.Test = null;
            if (test.Mode == "tvp" && view.IsTemporaryViewPropertiesModeEnabled())
            {
                QfLog.Add("end test: temporary view properties still on");
                return "Temporary View Properties is still on in " + view.Name;
            }
            QfLog.Add("test ended on " + view.Name);
            return "";
        }

        /// <summary>The model the window opened on, when it is the one in front; null and why otherwise.</summary>
        private static Document ActiveModel(UIApplication uiapp, QfSession session, out string why)
        {
            why = "";
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc == null ? null : uidoc.Document;
            if (ModelGuard.IsSame(session.Doc, doc)) return doc;
            why = "Quick Filter was opened on another model - go back to it, or press Quick Filter again here";
            return null;
        }

        private static QfResult WithNames(QfResult result, Document doc, QfSession session)
        {
            result.Names = FilterNamesLower(doc);
            result.Own = session.OwnNamesLower();
            return result;
        }

        private static void RefreshView(UIApplication uiapp)
        {
            try
            {
                uiapp.ActiveUIDocument.RefreshActiveView();
            }
            catch (Exception)
            {
            }
        }

        // ------------------------------------------------------------------ jobs: each runs inside the ExternalEvent

        /// <summary>
        /// Test in View: the filters are made and added to the active view under Temporary View Properties (the user's own
        /// when it is already on; the view itself when Revit cannot start it and no template holds the filters), so
        /// nothing lasts until Apply.
        /// </summary>
        public static QfResult JobTest(UIApplication uiapp, List<QfSpec> specs, QfSession session)
        {
            string why;
            Document doc = ActiveModel(uiapp, session, out why);
            if (doc == null) return QfResult.Fail(why);
            View view = doc.ActiveView;
            // a view under test is read as it was before Temporary View Properties went on
            QfViewInfo info = session.Test != null && session.Test.ViewId == view.Id ? session.Test.Info : ViewInfo(doc, view);
            if (!info.OverridesAllowed) return QfResult.Fail("This view cannot take filters");

            var skipped = new List<string>();
            var test = new QfSession.LiveTest { ViewId = view.Id, Info = info };
            List<Made> made;
            QfSession.Saved before = session.Save();
            using (var group = new TransactionGroup(doc, "Quick Filter - test in view"))
            {
                group.Start();
                try
                {
                    string note = EndTest(doc, session);
                    if (note.Length > 0) throw new InvalidOperationException(note);
                    made = EnsureFilters(doc, specs, session);
                    Run(doc, "Quick Filter - test", () =>
                    {
                        if (view.IsTemporaryViewPropertiesModeEnabled()) test.Mode = "existing";
                        else if (view.CanEnableTemporaryViewPropertiesMode()
                                 && view.EnableTemporaryViewPropertiesMode(info.TemplateValid ? RevitCompat.Id(info.TemplateId.Value) : view.Id))
                            test.Mode = "tvp";
                        if (test.Mode == "direct" && info.TemplateControlsFilters)
                            throw new InvalidOperationException("Revit would not start Temporary View Properties on this view");
                        test.Entries = made.Select(m => PutFilter(view, m, session.Patterns, skipped)).ToList();
                    });
                    group.Assimilate();
                }
                catch (Exception ex)
                {
                    try
                    {
                        group.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    session.Restore(before);
                    QfLog.Add("test failed: " + ex);
                    return QfResult.Fail("Test failed: " + ex.Message);
                }
            }
            session.Test = test;
            List<string> bad = NotKept(view, made);
            RefreshView(uiapp);
            if (bad.Count > 0) return QfResult.Fail("Revit did not take " + string.Join(", ", bad) + " on this view");
            string how = test.Mode == "tvp" ? "Temporary View Properties"
                       : test.Mode == "existing" ? "your Temporary View Properties"
                       : "the view (removed when the test ends)";
            QfLog.Add("test live on " + info.Name + " via " + test.Mode + ", " + made.Count + " filter(s)");
            return WithNames(QfResult.Done("Testing " + made.Count + " filter(s) in " + info.Name + " using " + how + SkipNote(skipped)), doc, session);
        }

        public static QfResult JobEndTest(UIApplication uiapp, QfSession session)
        {
            if (!session.Open) return QfResult.Fail("The model the test was in has closed");
            string note;
            try
            {
                note = EndTest(session.Doc, session);
            }
            catch (Exception ex)
            {
                QfLog.Add("end test failed: " + ex);
                return QfResult.Fail("Could not end the test: " + ex.Message);
            }
            RefreshView(uiapp);
            return new QfResult { Ok = note.Length == 0, Message = note.Length == 0 ? "Test ended - view back as it was" : note };
        }

        /// <summary>
        /// Apply to View or to its View Template. A live test is ended first, and the filters go on the view that was
        /// being tested.
        /// </summary>
        public static QfResult JobApply(UIApplication uiapp, List<QfSpec> specs, QfSession session, bool toTemplate)
        {
            string why;
            Document doc = ActiveModel(uiapp, session, out why);
            if (doc == null) return QfResult.Fail(why);
            View view = null;
            if (session.Test != null)
            {
                view = doc.GetElement(session.Test.ViewId) as View;
                string note;
                try
                {
                    note = EndTest(doc, session);
                }
                catch (Exception ex)
                {
                    QfLog.Add("end test before apply failed: " + ex);
                    return QfResult.Fail("Could not end the test: " + ex.Message);
                }
                if (note.Length > 0) return QfResult.Fail(note);
            }
            view = view ?? doc.ActiveView;
            QfViewInfo info = ViewInfo(doc, view);
            QfTargetState state = QfCore.TargetState(info);
            if (toTemplate && !state.CanTemplate) return QfResult.Fail(state.TemplateReason);
            if (!toTemplate && !state.CanView) return QfResult.Fail(state.ViewReason);
            View target = toTemplate ? (View)doc.GetElement(RevitCompat.Id(info.TemplateId.Value)) : view;
            string kind = toTemplate ? "view template" : "view";
            string held = Checkout(doc, target.Id);
            if (held.Length > 0) return QfResult.Fail(held);

            var skipped = new List<string>();
            List<Made> made;
            QfSession.Saved before = session.Save();
            using (var group = new TransactionGroup(doc, "Quick Filter - apply"))
            {
                group.Start();
                try
                {
                    made = EnsureFilters(doc, specs, session);
                    Run(doc, "Quick Filter - apply", () =>
                    {
                        foreach (Made m in made) PutFilter(target, m, session.Patterns, skipped);
                    });
                    group.Assimilate();
                }
                catch (Exception ex)
                {
                    try
                    {
                        group.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    session.Restore(before);
                    QfLog.Add("apply failed: " + ex);
                    return QfResult.Fail("Apply failed: " + ex.Message);
                }
            }
            List<string> bad = NotKept(target, made);
            if (bad.Count > 0) return QfResult.Fail("Revit did not keep " + string.Join(", ", bad) + " on " + target.Name);
            foreach (Made m in made) session.Applied.Add(m.Spec.Key);
            RefreshView(uiapp);
            List<string> names = made.Select(m => m.Spec.Name).ToList();
            QfLog.Add("applied " + string.Join(", ", names) + " to " + kind + " " + target.Name);
            string shown = names.Count == 1 ? "\"" + names[0] + "\"" : names.Count + " filters";
            return WithNames(QfResult.Done(shown + " applied to " + kind + " " + target.Name + SkipNote(skipped)), doc, session);
        }

        /// <summary>
        /// The window is closing: a live test is ended, and filters this window only ever tested (never applied) are
        /// deleted so tests do not litter the project. Works on the window's own model whichever is in front.
        /// </summary>
        public static QfResult JobClose(QfSession session)
        {
            if (!session.Open) return QfResult.Done();
            var notes = new List<string>();
            try
            {
                string note = EndTest(session.Doc, session);
                if (note.Length > 0) notes.Add(note);
                if (session.NeedsCleanup)
                    Run(session.Doc, "Quick Filter - remove test filters", () => DropStale(session.Doc, new QfSpec[0], session));
            }
            catch (Exception ex)
            {
                QfLog.Add("close clean-up failed: " + ex);
            }
            return new QfResult { Ok = notes.Count == 0, Message = string.Join(" / ", notes) };
        }

        /// <summary>
        /// Pick host or linked elements in Revit, to add to the table. The pick ends with Finish: Revit's own on the
        /// Options Bar, or the window's floating button, which presses it (the Hanger tools' FhaFinish does the pressing).
        /// Escape gives "Pick cancelled".
        /// </summary>
        /// <param name="started">Called as the pick begins, with the active view's rectangle on screen (left, top, right, bottom in pixels) or null.</param>
        /// <param name="ended">Called when the pick is over, however it ended.</param>
        public static QfResult JobPick(UIApplication uiapp, QfSession session, bool linked, Action<int[]> started, Action ended)
        {
            string why;
            Document doc = ActiveModel(uiapp, session, out why);
            if (doc == null) return QfResult.Fail(why);
            UIDocument uidoc = uiapp.ActiveUIDocument;
            int[] viewRect = null;
            try
            {
                ElementId active = doc.ActiveView.Id;
                UIView uiView = uidoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == active);
                if (uiView != null)
                {
                    Rectangle r = uiView.GetWindowRectangle();
                    viewRect = new[] { r.Left, r.Top, r.Right, r.Bottom };
                }
            }
            catch (Exception ex)
            {
                QfLog.Add("view rectangle not read: " + ex.Message);
            }

            IList<Reference> references;
            string outcome = "error";
            FhaFinish.LogSink = QfLog.Add;
            FhaFinish.Arm(new FinishRequest { Title = "Quick Filter - add " + (linked ? "linked " : "") + "elements", MainWindow = uiapp.MainWindowHandle });
            try
            {
                if (started != null) started(viewRect);
                references = uidoc.Selection.PickObjects(
                    linked ? ObjectType.LinkedElement : ObjectType.Element,
                    "Quick Filter - pick " + (linked ? "linked " : "") + "elements, then Finish");
                outcome = "picked " + references.Count;
            }
            catch (Exception ex)
            {
                QfLog.Add("pick ended: " + ex.Message);
                return QfResult.Fail("Pick cancelled");
            }
            finally
            {
                FhaFinish.Disarm(outcome);
                FhaFinish.LogSink = null;
                try
                {
                    if (ended != null) ended();
                }
                catch (Exception ex)
                {
                    QfLog.Add("pick end: " + ex.Message);
                }
            }
            QfResult result = QfResult.Done();
            result.Data = Collect(doc, linked ? LinkedElements(doc, references) : HostElements(doc, references.Select(r => r.ElementId)));
            return result;
        }

        /// <summary>
        /// The active view, re-read when the user comes back to the window. While a test is live the buttons act on the
        /// tested view, as it was before Temporary View Properties went on.
        /// </summary>
        public static QfResult JobView(UIApplication uiapp, QfSession session)
        {
            string why;
            Document doc = ActiveModel(uiapp, session, out why);
            if (doc == null) return QfResult.Fail(why);
            QfResult result = QfResult.Done();
            result.View = session.Test != null ? session.Test.Info : ViewInfo(doc, doc.ActiveView);
            return WithNames(result, doc, session);
        }
    }
}
