using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.CalloutTo3D
{
    /// <summary>
    /// Callout to 3D - everything read out of the model. Port of c3d_model.py: read in one pass and cache, because
    /// the callout table is rebuilt on every refresh.
    /// </summary>
    public static class C3dModel
    {
        public static string NameOf(Element element)
        {
            if (element == null) return "";
            try
            {
                string value = element.Name;
                if (!string.IsNullOrEmpty(value)) return value;
            }
            catch (Exception)
            {
            }
            try
            {
                Parameter param = element.get_Parameter(BuiltInParameter.SYMBOL_NAME_PARAM);
                if (param != null) return param.AsString() ?? "";
            }
            catch (Exception)
            {
            }
            return "";
        }

        private static string Lower(string text) { return (text ?? "").Trim().ToLowerInvariant(); }

        // ------------------------------------------------------------------ levels

        public static List<LevelInfo> Levels(Document doc, string source = "Elevation")
        {
            var found = new List<LevelInfo>();
            try
            {
                foreach (Level level in new FilteredElementCollector(doc).OfClass(typeof(Level)).WhereElementIsNotElementType().Cast<Level>())
                {
                    double? z = C3dGeom.LevelModelZ(level, source);
                    if (z == null) continue;
                    found.Add(new LevelInfo { Level = level, Id = level.Id, Name = NameOf(level), ZFt = z.Value, ZMm = C3dCore.FtToMm(z.Value) });
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("level read failed: " + err.Message);
            }
            return found.OrderBy(item => item.ZMm).ToList();
        }

        public static LevelInfo NextLevelAbove(IList<LevelInfo> levelList, double zMm, double tolerance = 1.0)
        {
            return levelList.FirstOrDefault(item => item.ZMm > zMm + tolerance);
        }

        public static LevelInfo NearestLevel(IList<LevelInfo> levelList, double zMm)
        {
            LevelInfo best = null;
            double gap = 0;
            foreach (LevelInfo item in levelList)
            {
                double distance = Math.Abs(item.ZMm - zMm);
                if (best == null || distance < gap)
                {
                    best = item;
                    gap = distance;
                }
            }
            return best;
        }

        // ------------------------------------------------------------------ callouts

        /// <summary>Only a plan or a detail view can be a callout.</summary>
        public static bool IsCalloutKind(View view)
        {
            try
            {
                if (view == null || view.IsTemplate) return false;
            }
            catch (Exception)
            {
                return false;
            }
            if (view is ViewPlan) return true;
            try
            {
                return view.ViewType == ViewType.Detail;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static View CalloutOfViewer(Document doc, Element viewer, Dictionary<string, View> byName)
        {
            var names = new List<string>();
            try
            {
                string own = NameOf(viewer);
                if (!string.IsNullOrEmpty(own)) names.Add(Lower(own));
            }
            catch (Exception)
            {
            }
            try
            {
                Parameter param = viewer.get_Parameter(BuiltInParameter.VIEW_NAME);
                string text = param != null ? Lower(param.AsString()) : "";
                if (text.Length > 0 && !names.Contains(text)) names.Add(text);
            }
            catch (Exception)
            {
            }
            foreach (string name in names)
            {
                View view;
                if (byName.TryGetValue(name, out view) && IsCalloutKind(view)) return view;
            }
            foreach (int step in new[] { 1, -1 })
            {
                Element near = null;
                try
                {
                    near = doc.GetElement(RevitCompat.Id(viewer.Id.Value + step));
                }
                catch (Exception)
                {
                }
                var nearView = near as View;
                if (nearView != null && IsCalloutKind(nearView) && names.Contains(Lower(NameOf(nearView)))) return nearView;
            }
            return null;
        }

        private static View ViewFromMarker(Document doc, Element marker, Dictionary<string, View> byName)
        {
            try
            {
                foreach (Parameter param in marker.Parameters)
                {
                    try
                    {
                        if (param.StorageType != StorageType.ElementId) continue;
                        var target = doc.GetElement(param.AsElementId()) as View;
                        if (target != null) return target;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            foreach (string builtinName in new[] { "VIEW_NAME", "VIEWER_VIEW_NAME", "VIEWPORT_VIEW_NAME" })
            {
                try
                {
                    // looked up by name, as pyRevit did: not every build has all three
                    BuiltInParameter builtin;
                    if (!Enum.TryParse(builtinName, out builtin)) continue;
                    Parameter param = marker.get_Parameter(builtin);
                    if (param == null) continue;
                    string text = Lower(param.AsString());
                    View hit;
                    if (text.Length > 0 && byName.TryGetValue(text, out hit)) return hit;
                }
                catch (Exception)
                {
                }
            }
            try
            {
                string text = Lower(NameOf(marker));
                View hit;
                if (text.Length > 0 && byName.TryGetValue(text, out hit)) return hit;
            }
            catch (Exception)
            {
            }
            return null;
        }

        /// <summary>The name of a view's own ViewFamilyType, cached by type id.</summary>
        public static string ViewTypeName(Document doc, View view, Dictionary<long, string> cache = null)
        {
            ElementId typeId;
            try
            {
                typeId = view.GetTypeId();
            }
            catch (Exception)
            {
                return "";
            }
            long key = typeId.Value;
            string name;
            if (cache != null && cache.TryGetValue(key, out name)) return name;
            name = "";
            try
            {
                Element element = doc.GetElement(typeId);
                if (element != null) name = NameOf(element);
            }
            catch (Exception)
            {
                name = "";
            }
            if (cache != null) cache[key] = name;
            return name;
        }

        /// <summary>Every view family type name in use, with how many views carry it.</summary>
        public static List<KeyValuePair<string, int>> ViewTypeTally(Document doc)
        {
            var cache = new Dictionary<long, string>();
            var tally = new Dictionary<string, int>();
            try
            {
                foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                {
                    try
                    {
                        if (view.IsTemplate) continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    string name = ViewTypeName(doc, view, cache);
                    if (string.IsNullOrEmpty(name)) continue;
                    int n;
                    tally.TryGetValue(name, out n);
                    tally[name] = n + 1;
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("view type tally failed: " + err.Message);
            }
            return tally.OrderBy(p => -p.Value).ThenBy(p => p.Key.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        private static List<string> Tokens(Dictionary<string, string> settings, string key, string fallback)
        {
            string raw;
            if (settings == null || !settings.TryGetValue(key, out raw)) raw = fallback;
            return (raw ?? "").Split(',').Select(p => p.Trim().ToLowerInvariant()).Where(p => p.Length > 0).ToList();
        }

        /// <summary>The views worth looking at, collected once: plans, plans and sections, or every view.</summary>
        public static List<View> ScanViews(Document doc, Dictionary<string, string> settings = null)
        {
            settings = settings ?? new Dictionary<string, string>();
            string mode = Lower(C3dCore.Get(settings, "scan_scope", "plans"));
            Type[] classes;
            if (mode == "plans_sections") classes = new[] { typeof(ViewPlan), typeof(ViewSection) };
            else if (mode == "every") classes = new[] { typeof(View) };
            else classes = new[] { typeof(ViewPlan) };
            var views = new List<View>();
            var seen = new HashSet<long>();
            foreach (Type cls in classes)
            {
                try
                {
                    foreach (View view in new FilteredElementCollector(doc).OfClass(cls).Cast<View>())
                    {
                        try
                        {
                            if (view.IsTemplate) continue;
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        if (!seen.Add(view.Id.Value)) continue;
                        views.Add(view);
                    }
                }
                catch (Exception err)
                {
                    C3dCore.Log("scan of " + cls.Name + " failed: " + err.Message);
                }
            }
            return views;
        }

        /// <summary>Every callout view in the project, with the view it was cut in, and which route found it.</summary>
        public static List<FoundCallout> FindCalloutViews(Document doc, Dictionary<string, string> settings, bool includeCropped, List<View> views,
                                                         out ScanRoutes routes)
        {
            settings = settings ?? new Dictionary<string, string>();
            if (views == null) views = ScanViews(doc, settings);
            var found = new Dictionary<long, FoundCallout>();
            var order = new List<long>();
            var scan = new ScanRoutes();
            routes = scan;
            var typeCache = new Dictionary<long, string>();
            Dictionary<string, View> table = null;
            Func<Dictionary<string, View>> byNameTable = () =>
            {
                if (table == null)
                {
                    table = new Dictionary<string, View>();
                    foreach (View view in views) table[Lower(NameOf(view))] = view;
                }
                return table;
            };
            Action<long, FoundCallout> add = (key, item) =>
            {
                found[key] = item;
                order.Add(key);
                scan.Counts[item.Route] = scan.Counts[item.Route] + 1;
            };

            if (C3dCore.GetBool(settings, "route_viewer", true))
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    var viewers = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Viewers).WhereElementIsNotElementType();
                    Dictionary<string, View> names = byNameTable();
                    foreach (Element viewer in viewers)
                    {
                        View child = CalloutOfViewer(doc, viewer, names);
                        if (child == null) continue;
                        long key = child.Id.Value;
                        if (found.ContainsKey(key)) continue;
                        View parent = null;
                        try
                        {
                            parent = doc.GetElement(viewer.OwnerViewId) as View;
                        }
                        catch (Exception)
                        {
                        }
                        add(key, new FoundCallout { View = child, Parent = parent, Route = "viewer" });
                    }
                }
                catch (Exception err)
                {
                    C3dCore.Log("callout viewer route failed: " + err.Message);
                }
                routes.Ms["viewer"] = clock.Elapsed.TotalMilliseconds;
            }

            if (C3dCore.GetBool(settings, "route_marker", true))
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    var markers = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Callouts).WhereElementIsNotElementType();
                    foreach (Element marker in markers)
                    {
                        View child = ViewFromMarker(doc, marker, byNameTable());
                        if (child == null) continue;
                        long key = child.Id.Value;
                        if (found.ContainsKey(key)) continue;
                        View parent = null;
                        try
                        {
                            parent = doc.GetElement(marker.OwnerViewId) as View;
                        }
                        catch (Exception)
                        {
                        }
                        add(key, new FoundCallout { View = child, Parent = parent, Route = "marker" });
                    }
                }
                catch (Exception err)
                {
                    C3dCore.Log("callout marker route failed: " + err.Message);
                }
                routes.Ms["marker"] = clock.Elapsed.TotalMilliseconds;
            }

            List<string> tokens = Tokens(settings, "type_contains", "Callout");
            if (tokens.Count > 0 && C3dCore.GetBool(settings, "route_type", true))
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    foreach (View view in views)
                    {
                        if (view is ViewSheet) continue;
                        string name = ViewTypeName(doc, view, typeCache).ToLowerInvariant();
                        if (name.Length == 0) continue;
                        if (!tokens.Any(token => name.Contains(token))) continue;
                        long key = view.Id.Value;
                        if (found.ContainsKey(key)) continue;
                        add(key, new FoundCallout { View = view, Parent = null, Route = "type" });
                    }
                }
                catch (Exception err)
                {
                    C3dCore.Log("callout type route failed: " + err.Message);
                }
                routes.Ms["type"] = clock.Elapsed.TotalMilliseconds;
            }

            bool wanted = C3dCore.GetBool(settings, "route_reference", true);
            if (wanted && found.Count > 0 && !C3dCore.GetBool(settings, "route_reference_always", false))
            {
                routes.Ms["reference"] = -1.0;
                wanted = false;
            }
            if (wanted)
            {
                var clock = Stopwatch.StartNew();
                try
                {
                    foreach (View view in views)
                    {
                        ICollection<ElementId> ids;
                        try
                        {
                            ids = view.GetReferenceCallouts();
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        foreach (ElementId cid in ids ?? new List<ElementId>())
                        {
                            Element element;
                            try
                            {
                                element = doc.GetElement(cid);
                            }
                            catch (Exception)
                            {
                                continue;
                            }
                            View child = element as View ?? (element != null ? ViewFromMarker(doc, element, byNameTable()) : null);
                            if (child == null || child.Id == view.Id) continue;
                            long key = child.Id.Value;
                            if (!found.ContainsKey(key)) add(key, new FoundCallout { View = child, Parent = view, Route = "reference" });
                        }
                    }
                }
                catch (Exception err)
                {
                    C3dCore.Log("callout reference route failed: " + err.Message);
                }
                routes.Ms["reference"] = clock.Elapsed.TotalMilliseconds;
            }

            if (includeCropped)
            {
                try
                {
                    foreach (View view in views)
                    {
                        try
                        {
                            if (!(view is ViewPlan || view is ViewSection)) continue;
                            if (!view.CropBoxActive) continue;
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        long key = view.Id.Value;
                        if (found.ContainsKey(key)) continue;
                        add(key, new FoundCallout { View = view, Parent = null, Route = "cropped", Unconfirmed = true });
                    }
                }
                catch (Exception err)
                {
                    C3dCore.Log("callout cropped route failed: " + err.Message);
                }
            }

            C3dCore.Log("callout scan: " + views.Count + " view(s) looked at, " +
                        string.Join(", ", routes.Ms.Where(p => p.Value >= 0).Select(p => p.Key + " " + C3dCore.F0(p.Value) + "ms")));
            return order.Select(k => found[k]).ToList();
        }

        public static Dictionary<long, ViewSheet> SheetsByView(Document doc)
        {
            var table = new Dictionary<long, ViewSheet>();
            try
            {
                foreach (Viewport viewport in new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>())
                {
                    try
                    {
                        table[viewport.ViewId.Value] = doc.GetElement(viewport.SheetId) as ViewSheet;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return table;
        }

        /// <summary>
        /// Which level property is the model's internal Z: worked out from the callouts' crop planes (crop Z minus the
        /// cut plane offset), several asked and the majority winning.
        /// </summary>
        public static string ElevationSource(Document doc, IList<FoundCallout> candidates, Dictionary<long, CropFrame> frames,
                                             out Dictionary<string, int> votes)
        {
            votes = new Dictionary<string, int> { { "Elevation", 0 }, { "ProjectElevation", 0 } };
            var evidence = new List<Tuple<string, double, string, double>>();
            foreach (FoundCallout item in candidates.Take(8))
            {
                View view = item.View;
                Level level = null;
                try
                {
                    level = view.GenLevel;
                }
                catch (Exception)
                {
                }
                if (level == null) continue;
                CropFrame frame = C3dGeom.GetCropFrame(view, frames);
                double? offset = C3dGeom.CutPlaneOffsetMm(view);
                if (frame == null || offset == null) continue;
                double wanted = frame.Z - offset.Value;
                string best = null;
                double gap = 0;
                foreach (string name in new[] { "Elevation", "ProjectElevation" })
                {
                    double value;
                    try
                    {
                        value = C3dCore.FtToMm(name == "Elevation" ? level.Elevation : level.ProjectElevation);
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    double distance = Math.Abs(value - wanted);
                    if (best == null || distance < gap)
                    {
                        best = name;
                        gap = distance;
                    }
                }
                if (best == null || gap > 500.0) continue;
                votes[best] += 1;
                evidence.Add(Tuple.Create(NameOf(view), wanted, best, gap));
            }

            string chosen = votes["ProjectElevation"] > votes["Elevation"] ? "ProjectElevation" : "Elevation";
            if (evidence.Count > 0)
            {
                var first = evidence[0];
                C3dCore.Log("level elevations read from " + chosen + " (" + votes["Elevation"] + " vote(s) for Elevation, " + votes["ProjectElevation"] +
                            " for ProjectElevation); first: " + first.Item1 + " wants " + C3dCore.F1(first.Item2) + "mm and " + first.Item3 + " is " +
                            C3dCore.F1(first.Item4) + "mm away");
            }
            else
            {
                C3dCore.Log("no callout could say which level elevation is the internal one, so Elevation is used");
            }
            return chosen;
        }

        /// <summary>One row per callout, with everything the table and the run need. progress is (done, total, message).</summary>
        public static List<C3dRow> CalloutRows(Document doc, Dictionary<string, string> settings, bool includeCropped, Action<int, int, string> progress,
                                               out ScanRoutes routes)
        {
            Action<int, int, string> say = (done, total, message) =>
            {
                if (progress == null) return;
                try
                {
                    progress(done, total, message);
                }
                catch (Exception)
                {
                }
            };

            say(1, 5, "reading the sheets");
            Dictionary<long, ViewSheet> onSheet = SheetsByView(doc);
            say(2, 5, "looking through the views");
            List<View> views = ScanViews(doc, settings);
            say(3, 5, "looking for callouts in " + views.Count + " view(s)");
            List<FoundCallout> raw = FindCalloutViews(doc, settings, includeCropped, views, out routes);
            say(4, 5, "reading " + raw.Count + " callout(s)");

            var frames = new Dictionary<long, CropFrame>();
            Dictionary<string, int> votes;
            string source = ElevationSource(doc, raw, frames, out votes);
            routes.ElevationSource = source;
            routes.ElevationVotes = votes;
            List<LevelInfo> levelList = Levels(doc, source);
            var rows = new List<C3dRow>();

            int lost = 0;
            foreach (FoundCallout item in raw)
            {
                try
                {
                    View view = item.View;
                    View parent = item.Parent;
                    CropFrame frame = C3dGeom.GetCropFrame(view, frames);
                    Level level = null;
                    try
                    {
                        level = view.GenLevel;
                    }
                    catch (Exception)
                    {
                    }
                    if (level == null && parent != null)
                    {
                        try
                        {
                            level = parent.GenLevel;
                        }
                        catch (Exception)
                        {
                        }
                    }
                    if (level == null && frame != null)
                    {
                        LevelInfo near = NearestLevel(levelList, frame.Z);
                        level = near != null ? near.Level : null;
                    }

                    string levelName = level != null ? NameOf(level) : "";
                    double? levelZ = level != null ? C3dGeom.LevelModelZ(level, source) : null;
                    double levelMm = levelZ != null ? C3dCore.FtToMm(levelZ.Value) : 0.0;
                    LevelInfo above = level != null ? NextLevelAbove(levelList, levelMm) : null;

                    int scale;
                    try
                    {
                        scale = view.Scale;
                    }
                    catch (Exception)
                    {
                        scale = 0;
                    }

                    double[] sizeMm = { 0.0, 0.0 };
                    if (frame != null) sizeMm = new[] { frame.HalfX * 2.0, frame.HalfY * 2.0 };

                    ViewSheet sheet;
                    onSheet.TryGetValue(view.Id.Value, out sheet);
                    rows.Add(new C3dRow
                    {
                        View = view,
                        Id = view.Id,
                        Key = view.Id.Value,
                        Name = NameOf(view),
                        ParentName = parent != null ? NameOf(parent) : "",
                        Level = level,
                        LevelName = levelName,
                        LevelMm = levelMm,
                        NextLevelMm = above != null ? above.ZMm : (double?)null,
                        Scale = scale,
                        Frame = frame,
                        SizeMm = sizeMm,
                        Sheet = sheet,
                        SheetText = sheet != null ? NameOf(sheet) : "",
                        SheetNumber = sheet != null ? sheet.SheetNumber : "",
                        Route = item.Route,
                        Checked = false,
                        XCount = C3dCore.GetInt(settings, "sec_x_count", 1),
                        YCount = C3dCore.GetInt(settings, "sec_y_count", 1),
                        DepthMm = C3dCore.GetFloat(settings, "sec_depth_mm", 500.0),
                        Group = NameOf(view),
                        Size = C3dCore.Get(settings, "sheet_size_default", "A1"),
                        FlipX = C3dCore.GetBool(settings, "sec_flip_x"),
                        FlipY = C3dCore.GetBool(settings, "sec_flip_y"),
                        RangeMm = C3dGeom.ViewRangeMm(doc, view, source),
                        IsCallout = !item.Unconfirmed,
                        Status = item.Unconfirmed ? "a plan, not a callout" : "",
                        Note = "",
                    });
                }
                catch (Exception err)
                {
                    lost += 1;
                    C3dCore.Log("row skipped: " + err.Message);
                }
            }

            say(5, 5, rows.Count + " callout(s)");
            if (lost > 0)
            {
                routes.Lost = lost;
                C3dCore.Log(lost + " callout(s) could not be read into a row");
            }
            return rows.OrderBy(r => r.LevelMm).ThenBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        // ------------------------------------------------------------------ view templates, families and types

        public static bool MatchesKind(string viewType, string kind)
        {
            if (string.IsNullOrEmpty(kind)) return true;
            string[] wanted;
            if (kind == "3d") wanted = new[] { "ThreeD", "ThreeDimensional" };
            else if (kind == "section") wanted = new[] { "Section", "Detail", "Elevation" };
            else wanted = Array.Empty<string>();
            string text = (viewType ?? "").ToLowerInvariant();
            return wanted.Any(w => text.Contains(w.ToLowerInvariant()));
        }

        /// <summary>The name of the view template a view family type applies by default.</summary>
        public static string DefaultTemplateName(Document doc, string familyTypeName, string kind)
        {
            if (string.IsNullOrEmpty(familyTypeName)) return "";
            foreach (NamedItem item in ViewFamilyTypes(doc, kind == "3d" ? ViewFamily.ThreeDimensional : ViewFamily.Section))
            {
                if (Lower(item.Name) != Lower(familyTypeName)) continue;
                ElementId templateId;
                try
                {
                    templateId = ((ViewFamilyType)item.Element).DefaultTemplateId;
                }
                catch (Exception)
                {
                    return "";
                }
                if (templateId == null || templateId.Value <= 0) return "";
                Element template = doc.GetElement(templateId);
                return template != null ? NameOf(template) : "";
            }
            return "";
        }

        /// <summary>Every view template, optionally only those of one kind. A cache walks the project once for several kinds.</summary>
        public static List<NamedItem> ViewTemplates(Document doc, string kind = null, Dictionary<string, List<NamedItem>> cache = null)
        {
            if (cache != null)
            {
                List<NamedItem> all;
                if (!cache.TryGetValue("all", out all))
                {
                    all = ViewTemplates(doc, null);
                    cache["all"] = all;
                }
                return all.Where(item => MatchesKind(item.Kind, kind)).ToList();
            }
            var output = new List<NamedItem>();
            try
            {
                foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                {
                    try
                    {
                        if (!view.IsTemplate) continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    string viewType;
                    try
                    {
                        viewType = view.ViewType.ToString();
                    }
                    catch (Exception)
                    {
                        viewType = "";
                    }
                    if (!MatchesKind(viewType, kind)) continue;
                    output.Add(new NamedItem { Element = view, Id = view.Id, Name = NameOf(view), Kind = viewType });
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("template read failed: " + err.Message);
            }
            return output.OrderBy(item => item.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        /// <summary>Every room tag type loaded, as 'Family : Type'.</summary>
        public static List<NamedItem> RoomTagTypes(Document doc)
        {
            var output = new List<NamedItem>();
            try
            {
                foreach (Element symbol in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_RoomTags).WhereElementIsElementType())
                {
                    string family = "";
                    try
                    {
                        family = (symbol as ElementType)?.FamilyName ?? "";
                    }
                    catch (Exception)
                    {
                    }
                    string name = family.Length > 0 ? family + " : " + NameOf(symbol) : NameOf(symbol);
                    output.Add(new NamedItem { Element = symbol, Id = symbol.Id, Name = name });
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("room tag types could not be read: " + err.Message);
            }
            return output.OrderBy(item => item.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        /// <summary>The room tag to use: the one named, else the project's default, else the first loaded; null when none.</summary>
        public static ElementId RoomTagTypeId(Document doc, string wanted = "")
        {
            List<NamedItem> options = RoomTagTypes(doc);
            if (!string.IsNullOrEmpty(wanted))
                foreach (NamedItem option in options)
                    if (Lower(option.Name) == Lower(wanted)) return option.Id;
            try
            {
                ElementId found = doc.GetDefaultFamilyTypeId(new ElementId(BuiltInCategory.OST_RoomTags));
                if (found != null && found.Value > 0) return found;
            }
            catch (Exception)
            {
            }
            return options.Count > 0 ? options[0].Id : null;
        }

        /// <summary>Every room that is placed and bounded.</summary>
        public static List<Room> PlacedRooms(Document doc)
        {
            var output = new List<Room>();
            try
            {
                foreach (Element element in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType())
                {
                    var room = element as Room;
                    if (room == null) continue;
                    try
                    {
                        if (room.Location == null || room.Area <= 0.0) continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    output.Add(room);
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("rooms could not be read: " + err.Message);
            }
            return output;
        }

        /// <summary>The rooms that already carry a tag in this view.</summary>
        public static HashSet<long> TaggedRoomKeys(Document doc, View view)
        {
            var keys = new HashSet<long>();
            try
            {
                foreach (Element element in new FilteredElementCollector(doc, view.Id).OfCategory(BuiltInCategory.OST_RoomTags).WhereElementIsNotElementType())
                {
                    var tag = element as RoomTag;
                    if (tag == null) continue;
                    try
                    {
                        Room room = tag.Room;
                        if (room != null)
                        {
                            keys.Add(room.Id.Value);
                            continue;
                        }
                    }
                    catch (Exception)
                    {
                    }
                    try
                    {
                        keys.Add(tag.TaggedLocalRoomId.Value);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("room tags in " + NameOf(view) + " could not be read: " + err.Message);
            }
            return keys;
        }

        public static List<NamedItem> ViewFamilyTypes(Document doc, ViewFamily family)
        {
            var output = new List<NamedItem>();
            try
            {
                foreach (ViewFamilyType vft in new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>())
                {
                    try
                    {
                        if (vft.ViewFamily != family) continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    output.Add(new NamedItem { Element = vft, Id = vft.Id, Name = NameOf(vft) });
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("view family type read failed: " + err.Message);
            }
            return output.OrderBy(item => item.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static ViewFamilyType PickViewFamilyType(Document doc, ViewFamily family, string wantedName = "")
        {
            List<NamedItem> options = ViewFamilyTypes(doc, family);
            if (options.Count == 0) return null;
            if (!string.IsNullOrEmpty(wantedName))
                foreach (NamedItem option in options)
                    if (Lower(option.Name) == Lower(wantedName)) return (ViewFamilyType)option.Element;
            return (ViewFamilyType)options[0].Element;
        }

        /// <summary>The template a new view of this family gets by default: the view family type's own DefaultTemplateId.</summary>
        public static ElementId DefaultTemplateId(Document doc, ViewFamily family, ViewFamilyType vft = null)
        {
            try
            {
                ViewFamilyType target = vft ?? PickViewFamilyType(doc, family);
                if (target == null) return ElementId.InvalidElementId;
                ElementId tid = target.DefaultTemplateId;
                if (tid != null && tid.Value > 0) return tid;
            }
            catch (Exception)
            {
            }
            return ElementId.InvalidElementId;
        }

        public static View TemplateByName(Document doc, string name, string kind = null)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (NamedItem item in ViewTemplates(doc, kind))
                if (Lower(item.Name) == Lower(name)) return (View)item.Element;
            return null;
        }

        /// <summary>Every viewport type in the project, three routes merged.</summary>
        public static List<NamedItem> ViewportTypes(Document doc)
        {
            var output = new Dictionary<long, NamedItem>();
            Action<Element> add = element =>
            {
                long key;
                try
                {
                    key = element.Id.Value;
                }
                catch (Exception)
                {
                    return;
                }
                if (output.ContainsKey(key)) return;
                output[key] = new NamedItem { Element = element, Id = element.Id, Name = NameOf(element) };
            };

            try
            {
                foreach (Element element in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Viewports).WhereElementIsElementType()) add(element);
            }
            catch (Exception err)
            {
                C3dCore.Log("viewport type route 1 failed: " + err.Message);
            }

            try
            {
                foreach (ElementType element in new FilteredElementCollector(doc).OfClass(typeof(ElementType)).Cast<ElementType>())
                {
                    string family;
                    try
                    {
                        family = element.FamilyName;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    string f = Lower(family);
                    if (f == "viewport" || f == "viewports") add(element);
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("viewport type route 2 failed: " + err.Message);
            }

            try
            {
                foreach (Viewport viewport in new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>())
                {
                    Element element = null;
                    try
                    {
                        element = doc.GetElement(viewport.GetTypeId());
                    }
                    catch (Exception)
                    {
                    }
                    if (element != null) add(element);
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("viewport type route 3 failed: " + err.Message);
            }
            try
            {
                ElementId def = doc.GetDefaultElementTypeId(ElementTypeGroup.ViewportType);
                Element element = def != null ? doc.GetElement(def) : null;
                if (element != null) add(element);
            }
            catch (Exception)
            {
            }

            return output.Values.OrderBy(item => item.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static Element ViewportTypeByName(Document doc, string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (NamedItem item in ViewportTypes(doc))
                if (Lower(item.Name) == Lower(name)) return item.Element;
            return null;
        }

        /// <summary>What was selected in Revit when the tool opened, as the views it points at.</summary>
        public static SelectionTargets GetSelectionTargets(UIDocument uidoc)
        {
            var output = new SelectionTargets();
            Document doc;
            List<ElementId> ids;
            try
            {
                doc = uidoc.Document;
                ids = uidoc.Selection.GetElementIds().ToList();
            }
            catch (Exception)
            {
                return output;
            }
            output.Count = ids.Count;

            Action<View> addView = view =>
            {
                if (view == null) return;
                try
                {
                    output.Keys.Add(view.Id.Value);
                }
                catch (Exception)
                {
                }
                string name = NameOf(view);
                if (name.Length > 0) output.Names.Add(Lower(name));
            };

            foreach (ElementId elementId in ids)
            {
                Element element = null;
                try
                {
                    element = doc.GetElement(elementId);
                }
                catch (Exception)
                {
                }
                if (element == null) continue;
                var sheet = element as ViewSheet;
                if (sheet != null)
                {
                    try
                    {
                        foreach (ElementId placed in sheet.GetAllPlacedViews()) addView(doc.GetElement(placed) as View);
                    }
                    catch (Exception)
                    {
                    }
                    continue;
                }
                var asView = element as View;
                if (asView != null)
                {
                    addView(asView);
                    continue;
                }
                var viewport = element as Viewport;
                if (viewport != null)
                {
                    try
                    {
                        ElementId viewId = viewport.ViewId;
                        if (viewId != null && viewId.Value > 0)
                        {
                            addView(doc.GetElement(viewId) as View);
                            continue;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
                foreach (string name in NamesOn(element)) output.Names.Add(Lower(name));
                foreach (int step in new[] { 1, -1 })
                {
                    Element near = null;
                    try
                    {
                        near = doc.GetElement(RevitCompat.Id(element.Id.Value + step));
                    }
                    catch (Exception)
                    {
                    }
                    var nearView = near as View;
                    if (nearView != null && output.Names.Contains(Lower(NameOf(nearView)))) addView(nearView);
                }
            }
            return output;
        }

        private static List<string> NamesOn(Element element)
        {
            var names = new List<string>();
            string own = NameOf(element);
            if (own.Length > 0) names.Add(own);
            try
            {
                Parameter param = element.get_Parameter(BuiltInParameter.VIEW_NAME);
                if (param != null)
                {
                    string text = param.AsString();
                    if (!string.IsNullOrEmpty(text) && !names.Contains(text)) names.Add(text);
                }
            }
            catch (Exception)
            {
            }
            return names;
        }

        /// <summary>Whether the view's template holds its scale.</summary>
        public static bool TemplateControlsScale(Document doc, View view)
        {
            try
            {
                ElementId templateId = view.ViewTemplateId;
                if (templateId == null || templateId.Value <= 0) return false;
                var template = doc.GetElement(templateId) as View;
                if (template == null) return false;
                var scaleIds = new HashSet<long>
                {
                    new ElementId(BuiltInParameter.VIEW_SCALE_PULLDOWN_METRIC).Value,
                    new ElementId(BuiltInParameter.VIEW_SCALE).Value,
                };
                var leftAlone = new HashSet<long>(template.GetNonControlledTemplateParameterIds().Select(item => item.Value));
                return !scaleIds.Overlaps(leftAlone);
            }
            catch (Exception err)
            {
                C3dCore.Log("could not tell whether the template holds the scale: " + err.Message);
                return false;
            }
        }

        /// <summary>A title block's paper size, read off one already placed; null when never placed.</summary>
        public static double[] TitleBlockSizeMm(Document doc, NamedItem block)
        {
            if (block == null) return null;
            try
            {
                long wanted = block.Id.Value;
                foreach (Element instance in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType())
                {
                    try
                    {
                        if (instance.GetTypeId().Value != wanted) continue;
                        double width = instance.get_Parameter(BuiltInParameter.SHEET_WIDTH).AsDouble();
                        double height = instance.get_Parameter(BuiltInParameter.SHEET_HEIGHT).AsDouble();
                        if (width > 0 && height > 0) return new[] { C3dCore.FtToMm(width), C3dCore.FtToMm(height) };
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("title block size could not be read: " + err.Message);
            }
            return null;
        }

        /// <summary>Every title block type in the project, as family and type. Two routes.</summary>
        public static List<NamedItem> TitleBlocks(Document doc)
        {
            var output = new Dictionary<long, NamedItem>();
            Action<Element> add = element =>
            {
                long key;
                try
                {
                    key = element.Id.Value;
                }
                catch (Exception)
                {
                    return;
                }
                if (output.ContainsKey(key)) return;
                string family = "";
                try
                {
                    family = (element as ElementType)?.FamilyName ?? "";
                }
                catch (Exception)
                {
                }
                string typeName = NameOf(element);
                string label = family.Length > 0 ? family + ": " + typeName : typeName;
                output[key] = new NamedItem { Element = element, Id = element.Id, Name = label, Family = family, TypeName = typeName };
            };

            try
            {
                foreach (Element element in new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsElementType()) add(element);
            }
            catch (Exception err)
            {
                C3dCore.Log("title block route 1 failed: " + err.Message);
            }

            try
            {
                long? wanted = null;
                try
                {
                    wanted = doc.Settings.Categories.get_Item(BuiltInCategory.OST_TitleBlocks).Id.Value;
                }
                catch (Exception)
                {
                }
                foreach (FamilySymbol element in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
                {
                    try
                    {
                        Category category = element.Category;
                        if (category == null) continue;
                        if (wanted == null || category.Id.Value != wanted.Value) continue;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    add(element);
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("title block route 2 failed: " + err.Message);
            }

            return output.Values.OrderBy(item => item.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        /// <summary>The title block type for a paper size: the one named in settings, then the type name, then the family name.</summary>
        public static NamedItem TitleBlockForSize(Document doc, string size, Dictionary<string, string> mapping)
        {
            List<NamedItem> blocks = TitleBlocks(doc);
            string wanted = "";
            if (mapping != null && size != null) mapping.TryGetValue(size, out wanted);
            if (!string.IsNullOrEmpty(wanted))
            {
                wanted = wanted.Trim();
                string family = "", typeName = wanted;
                int colon = wanted.IndexOf(':');
                if (colon >= 0)
                {
                    family = wanted.Substring(0, colon).Trim();
                    typeName = wanted.Substring(colon + 1).Trim();
                }
                foreach (NamedItem block in blocks)
                {
                    if (family.Length > 0 && Lower(block.Family) != family.ToLowerInvariant()) continue;
                    if (typeName.Length > 0 && Lower(block.TypeName) != typeName.ToLowerInvariant()) continue;
                    return block;
                }
                foreach (NamedItem block in blocks)
                    if (Lower(block.Name) == wanted.ToLowerInvariant()) return block;
                C3dCore.Log("no title block matches '" + wanted + "' for " + size);
            }
            string token = Lower(size);
            if (token.Length > 0)
            {
                foreach (NamedItem block in blocks)
                    if (Lower(block.TypeName).Replace(" ", "").Contains(token)) return block;
                foreach (NamedItem block in blocks)
                {
                    if (Lower(block.Family).Replace(" ", "").Contains(token))
                    {
                        C3dCore.Log("no title block type is named for " + size + "; falling back to '" + block.Name + "' because its family name mentions the size");
                        return block;
                    }
                }
            }
            if (blocks.Count > 0)
                C3dCore.Log("nothing matches the paper size " + size + ", so '" + blocks[0].Name + "' was used - set the title block for each size in Settings");
            return blocks.Count > 0 ? blocks[0] : null;
        }

        /// <summary>Where the title block actually is on the sheet: (left, bottom, width, height) in sheet mm.</summary>
        public static double[] SheetFrameMm(Document doc, ViewSheet sheet)
        {
            try
            {
                double[] best = null;
                foreach (Element block in new FilteredElementCollector(doc, sheet.Id).OfCategory(BuiltInCategory.OST_TitleBlocks).WhereElementIsNotElementType())
                {
                    BoundingBoxXYZ box = block.get_BoundingBox(sheet);
                    if (box == null) continue;
                    var frame = new[]
                    {
                        C3dCore.FtToMm(box.Min.X), C3dCore.FtToMm(box.Min.Y),
                        C3dCore.FtToMm(box.Max.X - box.Min.X), C3dCore.FtToMm(box.Max.Y - box.Min.Y),
                    };
                    if (frame[2] > 1 && frame[3] > 1 && (best == null || frame[2] * frame[3] > best[2] * best[3])) best = frame;
                }
                if (best != null) return best;
            }
            catch (Exception err)
            {
                C3dCore.Log("the title block's box could not be read: " + err.Message);
            }
            try
            {
                BoundingBoxUV outline = sheet.Outline;
                double width = C3dCore.FtToMm(outline.Max.U - outline.Min.U);
                double height = C3dCore.FtToMm(outline.Max.V - outline.Min.V);
                if (width > 1 && height > 1) return new[] { C3dCore.FtToMm(outline.Min.U), C3dCore.FtToMm(outline.Min.V), width, height };
            }
            catch (Exception)
            {
            }
            return new[] { 0.0, 0.0, 841.0, 594.0 };
        }

        public static double[] SheetSizeMm(Document doc, ViewSheet sheet)
        {
            try
            {
                BoundingBoxUV outline = sheet.Outline;
                double width = C3dCore.FtToMm(outline.Max.U - outline.Min.U);
                double height = C3dCore.FtToMm(outline.Max.V - outline.Min.V);
                if (width > 1 && height > 1) return new[] { width, height };
            }
            catch (Exception)
            {
            }
            return new[] { 841.0, 594.0 };
        }

        public static readonly Dictionary<string, double[]> PaperSizes = new Dictionary<string, double[]>
        {
            { "A0", new[] { 1189.0, 841.0 } },
            { "A1", new[] { 841.0, 594.0 } },
            { "A2", new[] { 594.0, 420.0 } },
            { "A3", new[] { 420.0, 297.0 } },
            { "A4", new[] { 297.0, 210.0 } },
        };

        /// <summary>Writable text parameter names available on sheets, for the name push: the bindings, then what 25 sheets carry.</summary>
        public static List<string> SheetParameters(Document doc)
        {
            var names = new HashSet<string>();
            try
            {
                DefinitionBindingMapIterator iterator = doc.ParameterBindings.ForwardIterator();
                iterator.Reset();
                while (iterator.MoveNext())
                {
                    Definition definition;
                    ElementBinding binding;
                    try
                    {
                        definition = iterator.Key;
                        binding = iterator.Current as ElementBinding;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    if (binding == null || definition == null) continue;
                    CategorySet categories;
                    try
                    {
                        categories = binding.Categories;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    foreach (Category category in categories)
                    {
                        try
                        {
                            string n = Lower(category.Name);
                            if (n == "sheets" || n == "sheet") names.Add(definition.Name);
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("sheet parameter bindings read failed: " + err.Message);
            }

            try
            {
                int looked = 0;
                foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
                {
                    looked += 1;
                    try
                    {
                        foreach (Parameter param in sheet.Parameters)
                        {
                            try
                            {
                                if (param.IsReadOnly) continue;
                                if (param.StorageType != StorageType.String) continue;
                                names.Add(param.Definition.Name);
                            }
                            catch (Exception)
                            {
                            }
                        }
                    }
                    catch (Exception)
                    {
                    }
                    if (looked >= 25) break;
                }
            }
            catch (Exception err)
            {
                C3dCore.Log("sheet parameter read failed: " + err.Message);
            }
            return names.OrderBy(text => text.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        /// <summary>Every view and sheet name and number already taken, lower cased.</summary>
        public static void ExistingNames(Document doc, out HashSet<string> views, out HashSet<string> sheets, out HashSet<string> numbers)
        {
            views = new HashSet<string>();
            sheets = new HashSet<string>();
            numbers = new HashSet<string>();
            try
            {
                foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()) views.Add(Lower(NameOf(view)));
            }
            catch (Exception)
            {
            }
            try
            {
                foreach (ViewSheet sheet in new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).Cast<ViewSheet>())
                {
                    sheets.Add(Lower(NameOf(sheet)));
                    try
                    {
                        numbers.Add(Lower(sheet.SheetNumber));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
        }
    }
}
