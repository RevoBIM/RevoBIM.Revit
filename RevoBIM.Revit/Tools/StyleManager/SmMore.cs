using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Visual;
using RevoBIM.Helpers;

using static RevoBIM.Tools.StyleManager.SmCore;

namespace RevoBIM.Tools.StyleManager
{
    /// <summary>The additional style types: patterns, regions, assets, templates, viewports, scope boxes, fonts,
    /// arrowheads, parameters, global parameters and tags (the ADDITIONAL STYLE TYPES sections of script.py).</summary>
    public static class SmMore
    {
        public const int UsageCap = 50;

        /// <summary>One table row in the shape every panel expects.</summary>
        public static SmRow MakeRow(long rid, string name, Dictionary<string, object> values, int? usage = 0, string signature = null,
                                    bool deletable = true, bool builtin = false, string status = null)
        {
            var v = new Dictionary<string, object>(values ?? new Dictionary<string, object>(), StringComparer.Ordinal);
            v["Name"] = name;
            v["Uses"] = usage.HasValue ? (object)usage.Value : "?";
            v["Status"] = status ?? (usage.GetValueOrDefault() == 0 ? "Unused" : "OK");
            v["ElemId"] = rid.ToString(Inv);
            return new SmRow
            {
                Id = rid,
                Name = name,
                Usage = usage,
                Deletable = deletable,
                Builtin = builtin,
                Signature = signature,
                Status = (string)v["Status"],
                Values = v,
            };
        }

        static List<SmRow> Sorted(List<SmRow> rows)
        {
            return rows.OrderBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        static void Bump(Dictionary<long, int> usage, long key)
        {
            usage[key] = (usage.ContainsKey(key) ? usage[key] : 0) + 1;
        }

        static void Note(Dictionary<long, List<string>> where, long key, string label)
        {
            List<string> list;
            if (!where.TryGetValue(key, out list))
            {
                list = new List<string>();
                where[key] = list;
            }
            list.Add(label);
        }

        static List<string> First40(Dictionary<long, List<string>> where, long key)
        {
            List<string> list;
            return where.TryGetValue(key, out list) ? list.Take(40).ToList() : new List<string>();
        }

        static int Count(Dictionary<long, int> usage, long key)
        {
            int n;
            return usage.TryGetValue(key, out n) ? n : 0;
        }

        public static List<Element> CollectTypes(Document doc, BuiltInCategory category, string familyName = null)
        {
            var outList = new List<Element>();
            List<Element> col;
            try { col = new FilteredElementCollector(doc).OfCategory(category).WhereElementIsElementType().ToElements().ToList(); }
            catch (Exception) { return outList; }
            foreach (Element element in col)
            {
                if (familyName != null)
                {
                    try { if (S(((ElementType)element).FamilyName) != familyName) continue; }
                    catch (Exception) { continue; }
                }
                outList.Add(element);
            }
            return outList;
        }

        public static Dictionary<long, int> CountInstances(Document doc, Type revitClass)
        {
            var usage = new Dictionary<long, int>();
            try
            {
                foreach (Element element in new FilteredElementCollector(doc).OfClass(revitClass).WhereElementIsNotElementType())
                    Bump(usage, Eid(element.GetTypeId()));
            }
            catch (Exception)
            {
            }
            return usage;
        }

        /// <summary>Set every writable ElementId parameter pointing at a dropped style to the kept one.</summary>
        public static int RepointElementIdParams(Document doc, HashSet<long> dropSet, ElementId keepEid, List<string> lines, string thing,
                                                 bool includeTypes = true)
        {
            int moved = 0, touched = 0;
            var sources = new List<Func<FilteredElementCollector>> { () => new FilteredElementCollector(doc).WhereElementIsNotElementType() };
            if (includeTypes) sources.Add(() => new FilteredElementCollector(doc).WhereElementIsElementType());
            foreach (var source in sources)
            {
                foreach (Element element in Collect(source))
                {
                    bool hit = false;
                    List<Parameter> ps;
                    try { ps = element.Parameters.Cast<Parameter>().ToList(); } catch (Exception) { continue; }
                    foreach (Parameter p in ps)
                    {
                        try
                        {
                            if (p.StorageType != StorageType.ElementId || p.IsReadOnly) continue;
                            if (!dropSet.Contains(Eid(p.AsElementId()))) continue;
                            p.Set(keepEid);
                            moved++;
                            hit = true;
                        }
                        catch (Exception)
                        {
                        }
                    }
                    if (hit) touched++;
                }
            }
            if (moved > 0) lines.Add("Repointed " + moved + " " + thing + " reference(s) across " + touched + " element(s).");
            return moved;
        }

        /// <summary>Generic merge: repoint every reference, then remove the emptied styles. Opens its own transaction.</summary>
        public static SmResult MergeByRepoint(Document doc, IList<SmRow> rows, long keepId, IList<long> dropIds, string thing,
                                              bool deleteAfter = true, Action<Document, long, HashSet<long>, List<string>> extra = null,
                                              bool includeTypes = true)
        {
            var lines = new List<string>();
            var byId = ById(rows);
            SmRow keep;
            if (!byId.TryGetValue(keepId, out keep)) return SmResult.Abort("Merge aborted - the kept " + thing + " is no longer in the model.");
            var dropSet = new HashSet<long>(dropIds.Where(byId.ContainsKey));
            if (dropSet.Count == 0) return SmResult.Abort("Merge aborted - nothing to merge.");
            ElementId keepEid = Id(keepId);
            var deleted = new List<long>();
            using (var trans = new Transaction(doc, "RevoBIM - Merge " + thing))
            {
                trans.Start();
                Quiet(trans);
                try
                {
                    RepointElementIdParams(doc, dropSet, keepEid, lines, thing, includeTypes);
                    if (extra != null) extra(doc, keepId, dropSet, lines);
                    if (deleteAfter)
                    {
                        var names = dropSet.ToDictionary(d => d, d => byId[d].Name);
                        SmResult del = DeleteElements(doc, dropSet.ToList(), thing, names);
                        lines.AddRange(del.Lines);
                        deleted = del.Ids;
                    }
                    trans.CommitOrThrow();
                }
                catch (Exception ex)
                {
                    try { trans.RollBack(); } catch (Exception) { }
                    return SmResult.Abort("Merge aborted, nothing was changed: " + ex.Message);
                }
            }
            lines.Insert(0, "Merged " + dropSet.Count + " " + thing + "(s) into \"" + keep.Name + "\".");
            return new SmResult(lines, deleted);
        }

        static IEnumerable<Category> CategoriesAndSubs(Document doc)
        {
            var all = new List<Category>();
            try
            {
                foreach (Category cat in doc.Settings.Categories)
                {
                    all.Add(cat);
                    try { all.AddRange(cat.SubCategories.Cast<Category>()); } catch (Exception) { }
                }
            }
            catch (Exception)
            {
            }
            return all;
        }

        // ---------------------------------------------------------------- line patterns
        public static string LinePatternText(LinePattern pattern)
        {
            try
            {
                var parts = new List<string>();
                foreach (LinePatternSegment seg in pattern.GetSegments())
                {
                    string kind = seg.Type.ToString();
                    if (kind.ToLowerInvariant() == "dot") parts.Add("dot");
                    else parts.Add(kind.ToLowerInvariant() + " " + FmtNum(Round(seg.Length * 304.8, 2)));
                }
                return string.Join(", ", parts);
            }
            catch (Exception)
            {
                return "";
            }
        }

        public static List<SmRow> GatherLinePatterns(Document doc)
        {
            var usage = new Dictionary<long, int>();
            var names = new Dictionary<long, List<string>>();
            foreach (Category target in CategoriesAndSubs(doc))
            {
                foreach (GraphicsStyleType st in new[] { GraphicsStyleType.Projection, GraphicsStyleType.Cut })
                {
                    long pid;
                    try { pid = Eid(target.GetLinePatternId(st)); } catch (Exception) { continue; }
                    if (pid > 0)
                    {
                        Bump(usage, pid);
                        Note(names, pid, S(target.Name));
                    }
                }
            }
            var rows = new List<SmRow>();
            foreach (LinePatternElement pattern in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement))).OfType<LinePatternElement>())
            {
                long pid = Eid(pattern.Id);
                string name = ElementName(pattern);
                if (name.Length == 0) continue;
                string segments = LinePatternText(pattern.GetLinePattern());
                SmRow row = MakeRow(pid, name, new Dictionary<string, object> { { "Segments", segments } }, Count(usage, pid),
                                    signature: "LP||" + segments.ToLowerInvariant());
                row.UsageNames = First40(names, pid);
                rows.Add(row);
            }
            return Sorted(rows);
        }

        public static void RepointCategoryLinePatterns(Document doc, long keepId, HashSet<long> dropSet, List<string> lines)
        {
            ElementId keepEid = Id(keepId);
            int moved = 0;
            foreach (Category target in CategoriesAndSubs(doc))
            {
                foreach (GraphicsStyleType st in new[] { GraphicsStyleType.Projection, GraphicsStyleType.Cut })
                {
                    try
                    {
                        if (!dropSet.Contains(Eid(target.GetLinePatternId(st)))) continue;
                        target.SetLinePatternId(keepEid, st);
                        moved++;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            if (moved > 0) lines.Add("Repointed " + moved + " category / subcategory line pattern(s).");
        }

        // ---------------------------------------------------------------- fill patterns and filled regions
        /// <summary>(readable summary, exact comparison string, number of grids) for a pattern.</summary>
        public static Tuple<string, string, int> FillPatternDefinition(FillPattern fill)
        {
            try { if (fill.IsSolidFill) return Tuple.Create("Solid fill", "solid", 0); } catch (Exception) { }
            var shown = new List<string>();
            var exact = new List<string>();
            var grids = fill.GetFillGrids().ToList();
            foreach (FillGrid grid in grids)
            {
                double angle, offset, shift, ox, oy;
                List<double> segments;
                try
                {
                    angle = grid.Angle * 180.0 / Math.PI;
                    offset = grid.Offset * 304.8;
                    shift = grid.Shift * 304.8;
                    UV origin = grid.Origin;
                    ox = origin.U * 304.8;
                    oy = origin.V * 304.8;
                    segments = grid.GetSegments().Select(s => s * 304.8).ToList();
                }
                catch (Exception)
                {
                    continue;
                }
                shown.Add(FmtNum(Round(angle, 2)) + "° @ " + FmtNum(Round(offset, 2)));
                double a360 = angle % 360.0;
                if (a360 < 0) a360 += 360.0;
                exact.Add(FmtNum(Round(a360, 4)) + "|" + FmtNum(Round(offset, 4)) + "|" + FmtNum(Round(shift, 4)) + "|" +
                          FmtNum(Round(ox, 4)) + "|" + FmtNum(Round(oy, 4)) + "|" + string.Join(",", segments.Select(s => FmtNum(Round(s, 4)))));
            }
            return Tuple.Create(string.Join(", ", shown), string.Join(";", exact.OrderBy(x => x, StringComparer.Ordinal)), grids.Count);
        }

        public static List<SmRow> GatherFillPatterns(Document doc)
        {
            var usage = new Dictionary<long, int>();
            var where = new Dictionary<long, List<string>>();
            Action<long, string> bump = (pid, label) =>
            {
                if (pid <= 0) return;
                Bump(usage, pid);
                Note(where, pid, label);
            };
            foreach (Material mat in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(Material))).OfType<Material>())
            {
                string label = "material " + ElementName(mat);
                foreach (Func<ElementId> get in new Func<ElementId>[]
                         {
                             () => mat.SurfaceForegroundPatternId, () => mat.SurfaceBackgroundPatternId,
                             () => mat.CutForegroundPatternId, () => mat.CutBackgroundPatternId,
                         })
                {
                    try { bump(Eid(get()), label); } catch (Exception) { }
                }
            }
            foreach (FilledRegionType frt in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType))).OfType<FilledRegionType>())
            {
                string label = "filled region " + ElementName(frt);
                try { bump(Eid(frt.ForegroundPatternId), label); } catch (Exception) { }
                try { bump(Eid(frt.BackgroundPatternId), label); } catch (Exception) { }
            }

            var rows = new List<SmRow>();
            foreach (FillPatternElement element in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement))).OfType<FillPatternElement>())
            {
                long pid = Eid(element.Id);
                string name = ElementName(element);
                if (name.Length == 0) continue;
                string target = "", kind = "", summary = "", exact = "";
                int grids = 0;
                try
                {
                    FillPattern fill = element.GetFillPattern();
                    target = fill.Target.ToString();
                    kind = fill.HostOrientation.ToString();
                    var def = FillPatternDefinition(fill);
                    summary = def.Item1;
                    exact = def.Item2;
                    grids = def.Item3;
                }
                catch (Exception)
                {
                }
                SmRow row = MakeRow(pid, name, new Dictionary<string, object>
                {
                    { "Target", target }, { "Orientation", kind }, { "Grids", grids }, { "Definition", summary },
                }, Count(usage, pid), signature: "FP");
                row.Dup = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    { "Target", target.ToLowerInvariant() }, { "Orientation", kind.ToLowerInvariant() }, { "Definition", exact },
                };
                row.UsageNames = First40(where, pid);
                rows.Add(row);
            }
            return Sorted(rows);
        }

        public static void RepointFillPatterns(Document doc, long keepId, HashSet<long> dropSet, List<string> lines)
        {
            ElementId keepEid = Id(keepId);
            int moved = 0;
            Action<Func<ElementId>, Action<ElementId>> one = (get, set) =>
            {
                try
                {
                    if (!dropSet.Contains(Eid(get()))) return;
                    set(keepEid);
                    moved++;
                }
                catch (Exception)
                {
                }
            };
            foreach (Material m in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(Material))).OfType<Material>())
            {
                one(() => m.SurfaceForegroundPatternId, v => m.SurfaceForegroundPatternId = v);
                one(() => m.SurfaceBackgroundPatternId, v => m.SurfaceBackgroundPatternId = v);
                one(() => m.CutForegroundPatternId, v => m.CutForegroundPatternId = v);
                one(() => m.CutBackgroundPatternId, v => m.CutBackgroundPatternId = v);
            }
            foreach (FilledRegionType f in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType))).OfType<FilledRegionType>())
            {
                one(() => f.ForegroundPatternId, v => f.ForegroundPatternId = v);
                one(() => f.BackgroundPatternId, v => f.BackgroundPatternId = v);
            }
            if (moved > 0) lines.Add("Repointed " + moved + " material / filled region pattern reference(s).");
        }

        public static List<SmRow> GatherFilledRegions(Document doc)
        {
            var usage = CountInstances(doc, typeof(FilledRegion));
            var patternNames = new Dictionary<long, string>();
            foreach (Element fp in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement))))
                patternNames[Eid(fp.Id)] = ElementName(fp);
            var styleNames = new Dictionary<long, string>();
            foreach (Element gs in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(GraphicsStyle))))
                styleNames[Eid(gs.Id)] = ElementName(gs);
            Func<Dictionary<long, string>, long, string> name = (map, id) =>
            {
                string n;
                return map.TryGetValue(id, out n) ? n : "";
            };
            var rows = new List<SmRow>();
            foreach (FilledRegionType frt in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType))).OfType<FilledRegionType>())
            {
                long tid = Eid(frt.Id);
                string n0 = ElementName(frt);
                if (n0.Length == 0) continue;
                Func<Func<string>, string> safe = fn =>
                {
                    try { return fn(); } catch (Exception) { return ""; }
                };
                string fore = safe(() => name(patternNames, Eid(frt.ForegroundPatternId)));
                string back = safe(() => name(patternNames, Eid(frt.BackgroundPatternId)));
                string foreColour = safe(() => ColourText(frt.ForegroundPatternColor));
                string backColour = safe(() => ColourText(frt.BackgroundPatternColor));
                string masking = safe(() => YesNo(frt.IsMasking));
                string weight = safe(() => frt.LineWeight.ToString(Inv));
                // asked by name, as the pyRevit tool did: no Revit build has this parameter, so the column stays blank
                string boundary = safe(() => name(styleNames, Eid(Param(frt, Bip("FILL_REGION_LINE_STYLE")).AsElementId())));
                var values = new Dictionary<string, object>
                {
                    { "Foreground", fore }, { "ForeColour", foreColour }, { "Background", back }, { "BackColour", backColour },
                    { "Masking", masking }, { "Weight", weight }, { "Boundary", boundary },
                };
                rows.Add(MakeRow(tid, n0, values, Count(usage, tid),
                                 signature: "FR||" + fore.ToLowerInvariant() + "||" + foreColour.ToLowerInvariant() + "||" + back.ToLowerInvariant() +
                                            "||" + backColour.ToLowerInvariant() + "||" + masking.ToLowerInvariant()));
            }
            return Sorted(rows);
        }

        // ---------------------------------------------------------------- appearance assets
        static readonly string[] AssetIdentity =
            { "uiname", "description", "keyword", "thumbnail", "assetlibid", "version", "category", "revision", "localname", "baseschema" };

        static List<AssetProperty> AssetProps(AssetProperties asset)
        {
            var outList = new List<AssetProperty>();
            int size;
            try { size = asset.Size; } catch (Exception) { return outList; }
            for (int i = 0; i < size; i++)
            {
                AssetProperty prop = null;
                try { prop = asset.Get(i); } catch (Exception) { prop = null; }
                if (prop != null) outList.Add(prop);
            }
            return outList;
        }

        /// <summary>Every rendering property that affects how a material looks, as one string (identity fields left out).</summary>
        public static Tuple<string, int> AssetSettings(AssetProperties asset, int depth = 0)
        {
            var parts = new List<string>();
            foreach (AssetProperty prop in AssetProps(asset))
            {
                string name;
                try { name = S(prop.Name); } catch (Exception) { continue; }
                string low = name.ToLowerInvariant();
                if (AssetIdentity.Any(w => low.Contains(w))) continue;
                string value = "";
                // the value sits on different subclasses (doubles arrays, Value): asked by name, as the pyRevit tool did
                MethodInfo doubles = prop.GetType().GetMethod("GetValueAsDoubles", Type.EmptyTypes);
                bool done = false;
                if (doubles != null)
                {
                    try
                    {
                        var arr = doubles.Invoke(prop, null) as System.Collections.IEnumerable;
                        if (arr != null)
                        {
                            value = string.Join(",", arr.Cast<object>().Select(v => FmtNum(Round(Convert.ToDouble(v, Inv), 5))));
                            done = true;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
                if (!done)
                {
                    try
                    {
                        PropertyInfo vp = prop.GetType().GetProperty("Value");
                        object raw = vp != null ? vp.GetValue(prop, null) : null;
                        double d;
                        if (raw is double || raw is float || raw is int || raw is long) value = FmtNum(Round(Convert.ToDouble(raw, Inv), 5));
                        else if (raw is string && TryNum((string)raw, out d)) value = FmtNum(Round(d, 5));
                        else value = S(raw);
                    }
                    catch (Exception)
                    {
                        value = "";
                    }
                }
                if (depth < 1)
                {
                    try
                    {
                        foreach (Asset connected in prop.GetAllConnectedProperties().OfType<Asset>())
                            value += "{" + AssetSettings(connected, depth + 1).Item1 + "}";
                    }
                    catch (Exception)
                    {
                    }
                }
                parts.Add(low + "=" + value);
            }
            parts.Sort(StringComparer.Ordinal);
            return Tuple.Create(string.Join(";", parts), parts.Count);
        }

        public static List<SmRow> GatherAppearanceAssets(Document doc)
        {
            var usage = new Dictionary<long, int>();
            var where = new Dictionary<long, List<string>>();
            foreach (Material mat in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(Material))).OfType<Material>())
            {
                long aid;
                try { aid = Eid(mat.AppearanceAssetId); } catch (Exception) { continue; }
                if (aid > 0)
                {
                    Bump(usage, aid);
                    Note(where, aid, ElementName(mat));
                }
            }
            var rows = new List<SmRow>();
            foreach (AppearanceAssetElement asset in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(AppearanceAssetElement)))
                         .OfType<AppearanceAssetElement>())
            {
                long aid = Eid(asset.Id);
                string name = ElementName(asset);
                if (name.Length == 0) continue;
                string schema = "", settings = "";
                int count = 0;
                try
                {
                    Asset rendering = asset.GetRenderingAsset();
                    schema = S(rendering.Name);
                    var st = AssetSettings(rendering);
                    settings = st.Item1;
                    count = st.Item2;
                }
                catch (Exception)
                {
                    schema = "";
                }
                SmRow row = MakeRow(aid, name, new Dictionary<string, object> { { "Schema", schema }, { "Properties", count } },
                                    Count(usage, aid), signature: "AA");
                row.Dup = new Dictionary<string, string>(StringComparer.Ordinal) { { "Schema", schema.Trim().ToLowerInvariant() }, { "Settings", settings } };
                row.UsageNames = First40(where, aid);
                rows.Add(row);
            }
            return Sorted(rows);
        }

        public static void RepointAppearanceAssets(Document doc, long keepId, HashSet<long> dropSet, List<string> lines)
        {
            ElementId keepEid = Id(keepId);
            int moved = 0;
            foreach (Material mat in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(Material))).OfType<Material>())
            {
                try
                {
                    if (!dropSet.Contains(Eid(mat.AppearanceAssetId))) continue;
                    mat.AppearanceAssetId = keepEid;
                    moved++;
                }
                catch (Exception)
                {
                }
            }
            if (moved > 0) lines.Add("Repointed " + moved + " material(s) onto the kept appearance asset.");
        }

        // ---------------------------------------------------------------- view templates, viewports, scope boxes
        public static List<SmRow> GatherViewTemplates(Document doc)
        {
            var usage = new Dictionary<long, int>();
            var where = new Dictionary<long, List<string>>();
            var views = Collect(() => new FilteredElementCollector(doc).OfClass(typeof(View))).OfType<View>().ToList();
            foreach (View view in views)
            {
                long tid;
                try
                {
                    if (view.IsTemplate) continue;
                    tid = Eid(view.ViewTemplateId);
                }
                catch (Exception)
                {
                    continue;
                }
                if (tid > 0)
                {
                    Bump(usage, tid);
                    Note(where, tid, S(view.Name));
                }
            }
            var rows = new List<SmRow>();
            foreach (View view in views)
            {
                try { if (!view.IsTemplate) continue; } catch (Exception) { continue; }
                long vid = Eid(view.Id);
                string controlled = "";
                try
                {
                    int total = view.GetTemplateParameterIds().Count;
                    int free = view.GetNonControlledTemplateParameterIds().Count;
                    controlled = (total - free) + " of " + total;
                }
                catch (Exception)
                {
                    controlled = "";
                }
                SmRow row = MakeRow(vid, S(view.Name), new Dictionary<string, object>
                {
                    { "ViewType", view.ViewType.ToString() }, { "Controlled", controlled },
                }, Count(usage, vid));
                row.UsageNames = First40(where, vid);
                rows.Add(row);
            }
            return Sorted(rows);
        }

        public static void RepointViewTemplates(Document doc, long keepId, HashSet<long> dropSet, List<string> lines)
        {
            ElementId keepEid = Id(keepId);
            int moved = 0;
            foreach (View view in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(View))).OfType<View>())
            {
                try
                {
                    if (view.IsTemplate) continue;
                    if (!dropSet.Contains(Eid(view.ViewTemplateId))) continue;
                    view.ViewTemplateId = keepEid;
                    moved++;
                }
                catch (Exception)
                {
                }
            }
            if (moved > 0) lines.Add("Moved " + moved + " view(s) onto the kept template.");
        }

        public static readonly SmField[] ViewportFields =
        {
            new SmField("TitleType", new[] { "VIEWPORT_ATTR_LABEL_TAG" }, "readonly", "Title"),
            new SmField("ShowTitle", new[] { "VIEWPORT_ATTR_SHOW_LABEL" }, "enum", "Show Title"),
            new SmField("ShowExtension", new[] { "VIEWPORT_ATTR_SHOW_EXTENSION_LINE" }, "bool", "Show Extension Line"),
            new SmField("LineWeight", new[] { "VIEWPORT_ATTR_LINE_WEIGHT" }, "int", "Line Weight"),
            new SmField("Colour", new[] { "VIEWPORT_ATTR_LINE_COLOR" }, "colour", "Color", "Colour"),
            new SmField("LinePattern", new[] { "VIEWPORT_ATTR_LINE_PATTERN" }, "pattern", "Line Pattern"),
        };

        /// <summary>Every viewport type, gathered from placed viewports, their valid types and the Viewport system family.</summary>
        public static List<SmRow> GatherViewports(Document doc)
        {
            var usage = new Dictionary<long, int>();
            var sheets = new Dictionary<long, HashSet<string>>();
            var typeIds = new HashSet<long>();
            var placed = Collect(() => new FilteredElementCollector(doc).OfClass(typeof(Viewport))).OfType<Viewport>().ToList();
            foreach (Viewport vp in placed)
            {
                long tid = Eid(vp.GetTypeId());
                Bump(usage, tid);
                typeIds.Add(tid);
                try
                {
                    var sheet = (ViewSheet)doc.GetElement(vp.SheetId);
                    string label = S(sheet.SheetNumber) + " - " + S(sheet.Name);
                    if (!sheets.ContainsKey(tid)) sheets[tid] = new HashSet<string>(StringComparer.Ordinal);
                    sheets[tid].Add(label);
                }
                catch (Exception)
                {
                }
            }
            if (placed.Count > 0)
            {
                try { foreach (ElementId eid in placed[0].GetValidTypes()) typeIds.Add(Eid(eid)); } catch (Exception) { }
            }
            foreach (Element e in CollectTypes(doc, BuiltInCategory.OST_Viewports)) typeIds.Add(Eid(e.Id));
            foreach (ElementType e in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(ElementType))).OfType<ElementType>())
            {
                try { if (S(e.FamilyName) == "Viewport") typeIds.Add(Eid(e.Id)); } catch (Exception) { }
            }

            var rows = new List<SmRow>();
            foreach (long tid in typeIds)
            {
                if (tid <= 0) continue;
                Element element = doc.GetElement(Id(tid));
                if (element == null) continue;
                string name = ElementName(element);
                if (name.Length == 0) continue;
                var fr = SmStyles.ReadFields(element, ViewportFields);
                HashSet<string> on;
                sheets.TryGetValue(tid, out on);
                fr.Values["Sheets"] = on != null ? on.Count : 0;
                fr.Values["Other"] = fr.Reader.OtherSettings();
                SmRow row = MakeRow(tid, name, fr.Values, Count(usage, tid), signature: "VP");
                row.Dup = fr.Exact;
                row.Editable = fr.Editable;
                row.UsageNames = on != null ? on.OrderBy(x => x, StringComparer.Ordinal).Take(40).ToList() : new List<string>();
                rows.Add(row);
            }
            return Sorted(rows);
        }

        public static List<SmRow> GatherScopeBoxes(Document doc)
        {
            var usage = new Dictionary<long, int>();
            var where = new Dictionary<long, List<string>>();
            Action<IEnumerable<Element>, BuiltInParameter, Func<Element, string>> scan = (elements, which, label) =>
            {
                try
                {
                    foreach (Element element in elements)
                    {
                        long sid;
                        try
                        {
                            Parameter p = element.get_Parameter(which);
                            if (p == null) continue;
                            sid = Eid(p.AsElementId());
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        if (sid > 0)
                        {
                            Bump(usage, sid);
                            Note(where, sid, label(element));
                        }
                    }
                }
                catch (Exception)
                {
                }
            };
            scan(Collect(() => new FilteredElementCollector(doc).OfClass(typeof(View))), BuiltInParameter.VIEWER_VOLUME_OF_INTEREST_CROP,
                 v => "view " + S(v.Name));
            foreach (var cls in new[] { Tuple.Create(typeof(Grid), "grid"), Tuple.Create(typeof(Level), "level"), Tuple.Create(typeof(ReferencePlane), "referenceplane") })
                scan(Collect(() => new FilteredElementCollector(doc).OfClass(cls.Item1)), BuiltInParameter.DATUM_VOLUME_OF_INTEREST,
                     e => cls.Item2 + " " + ElementName(e));

            var rows = new List<SmRow>();
            foreach (Element box in Collect(() => new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_VolumeOfInterest).WhereElementIsNotElementType()))
            {
                long sid = Eid(box.Id);
                string name = ElementName(box);
                if (name.Length == 0) continue;
                SmRow row = MakeRow(sid, name, null, Count(usage, sid));
                row.UsageNames = First40(where, sid);
                rows.Add(row);
            }
            return Sorted(rows);
        }

        // ---------------------------------------------------------------- fonts and arrowheads
        /// <summary>Arrowhead type properties. Tick Size is the size of whatever the style draws.</summary>
        public static readonly SmField[] ArrowFields =
        {
            new SmField("Style", new[] { "ARROW_TYPE", "ARROW_STYLE" }, "enum", "Arrow Style"),
            new SmField("Filled", new[] { "ARROW_FILLED" }, "bool", "Fill Tick"),
            new SmField("Closed", new[] { "ARROW_CLOSED" }, "bool", "Arrow Closed"),
            new SmField("Angle", new[] { "ARROW_WIDTH_ANGLE" }, "valuestring", "Arrow Width Angle"),
            new SmField("TickSize", new[] { "ARROW_SIZE" }, "valuestring", "Tick Size"),
            new SmField("HeavyEnd", new[] { "ARROW_HEAVY_END_PEN_WEIGHT" }, "int", "Heavy End Pen Weight", "Heavy End Line Weight"),
            new SmField("Centred", new[] { "ARROW_TICK_CENTERED" }, "bool", "Tick Mark Centered", "Tick Mark Centred"),
        };

        static readonly Tuple<Type, string>[] FontHosts =
        {
            Tuple.Create(typeof(TextNoteType), "text style"),
            Tuple.Create(typeof(DimensionType), "dimension style"),
        };

        /// <summary>Stable id for a font name (a font is not an element).</summary>
        public static long FontId(string font)
        {
            unchecked
            {
                ulong h = 14695981039346656037UL;
                foreach (char c in font.ToLowerInvariant())
                {
                    h ^= c;
                    h *= 1099511628211UL;
                }
                return (long)(h % 900000000UL) + 1000;
            }
        }

        public static List<SmRow> GatherFonts(Document doc)
        {
            var tally = new Dictionary<string, Tuple<int[], List<string>>>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var host in FontHosts)
            {
                foreach (Element element in Collect(() => new FilteredElementCollector(doc).OfClass(host.Item1)))
                {
                    string font;
                    try
                    {
                        Parameter p = element.get_Parameter(BuiltInParameter.TEXT_FONT);
                        font = p != null ? S(p.AsString()) : "";
                    }
                    catch (Exception)
                    {
                        font = "";
                    }
                    if (font.Length == 0) continue;
                    Tuple<int[], List<string>> rec;
                    if (!tally.TryGetValue(font, out rec))
                    {
                        rec = Tuple.Create(new int[2], new List<string>());
                        tally[font] = rec;
                        order.Add(font);
                    }
                    rec.Item1[host.Item2 == "text style" ? 0 : 1]++;
                    if (rec.Item2.Count < 40) rec.Item2.Add(host.Item2 + " " + ElementName(element));
                }
            }
            var rows = new List<SmRow>();
            foreach (string font in order)
            {
                var rec = tally[font];
                int total = rec.Item1[0] + rec.Item1[1];
                SmRow row = MakeRow(FontId(font), font, new Dictionary<string, object>
                {
                    { "TextStyles", rec.Item1[0] }, { "DimStyles", rec.Item1[1] },
                }, total, deletable: false, status: total > 0 ? "In use" : "Unused");
                row.X["font_name"] = font;
                row.UsageNames = rec.Item2;
                rows.Add(row);
            }
            return Sorted(rows);
        }

        /// <summary>Rewrite every text and dimension style off the dropped fonts onto the kept one. Opens its own transaction.</summary>
        public static SmResult MergeFonts(Document doc, IList<SmRow> rows, long keepId, IList<long> dropIds)
        {
            var lines = new List<string>();
            var byId = ById(rows);
            SmRow keep;
            if (!byId.TryGetValue(keepId, out keep)) return SmResult.Abort("Merge aborted - the kept font is no longer listed.");
            string keepFont = keep.Get("font_name", keep.Name);
            var dropFonts = new HashSet<string>(dropIds.Where(byId.ContainsKey).Select(d => S(byId[d].Get("font_name", byId[d].Name)).ToLowerInvariant()),
                                                StringComparer.Ordinal);
            if (dropFonts.Count == 0) return SmResult.Abort("Merge aborted - nothing to merge.");
            int moved = 0;
            using (var trans = new Transaction(doc, "RevoBIM - Merge Fonts"))
            {
                trans.Start();
                Quiet(trans);
                try
                {
                    foreach (var host in FontHosts)
                    {
                        foreach (Element element in Collect(() => new FilteredElementCollector(doc).OfClass(host.Item1)))
                        {
                            try
                            {
                                Parameter p = element.get_Parameter(BuiltInParameter.TEXT_FONT);
                                if (p == null || p.IsReadOnly) continue;
                                if (!dropFonts.Contains(S(p.AsString()).ToLowerInvariant())) continue;
                                p.Set(keepFont);
                                moved++;
                                lines.Add("  " + host.Item2 + " \"" + ElementName(element) + "\" -> " + keepFont);
                            }
                            catch (Exception ex)
                            {
                                lines.Add("  Could not change \"" + ElementName(element) + "\" - " + ex.Message);
                            }
                        }
                    }
                    trans.CommitOrThrow();
                }
                catch (Exception ex)
                {
                    try { trans.RollBack(); } catch (Exception) { }
                    return SmResult.Abort("Merge aborted, nothing was changed: " + ex.Message);
                }
            }
            lines.Insert(0, "Moved " + moved + " style(s) onto \"" + keepFont + "\". A font is not a Revit element, so nothing is deleted - " +
                            "the old font simply stops being referenced.");
            return new SmResult(lines);
        }

        /// <summary>name to ElementId for every arrowhead style in the project.</summary>
        public static Dictionary<string, ElementId> ArrowheadLookup(Document doc)
        {
            var lookup = new Dictionary<string, ElementId>(StringComparer.Ordinal);
            foreach (ElementType e in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(ElementType))).OfType<ElementType>())
            {
                try { if (S(e.FamilyName) != "Arrowhead") continue; } catch (Exception) { continue; }
                string name = ElementName(e);
                if (name.Length > 0) lookup[name.Trim().ToLowerInvariant()] = e.Id;
            }
            return lookup;
        }

        public static List<SmRow> GatherArrowheads(Document doc)
        {
            var usage = new Dictionary<long, int>();
            var where = new Dictionary<long, List<string>>();
            var usageOrder = new List<long>();
            foreach (Element element in Collect(() => new FilteredElementCollector(doc).WhereElementIsElementType()))
            {
                List<Parameter> ps;
                try { ps = element.Parameters.Cast<Parameter>().ToList(); } catch (Exception) { continue; }
                foreach (Parameter p in ps)
                {
                    long aid;
                    try
                    {
                        if (p.StorageType != StorageType.ElementId) continue;
                        string name = S(p.Definition.Name).ToLowerInvariant();
                        if (!name.Contains("arrowhead") && !name.Contains("tick mark")) continue;
                        aid = Eid(p.AsElementId());
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    if (aid > 0)
                    {
                        if (!usage.ContainsKey(aid)) usageOrder.Add(aid);
                        Bump(usage, aid);
                        List<string> list;
                        if (!where.TryGetValue(aid, out list))
                        {
                            list = new List<string>();
                            where[aid] = list;
                        }
                        if (list.Count < 40) list.Add(ElementName(element));
                    }
                }
            }
            var candidates = new List<Element>();
            foreach (ElementType e in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(ElementType))).OfType<ElementType>())
            {
                try { if (S(e.FamilyName) == "Arrowhead") candidates.Add(e); } catch (Exception) { }
            }
            foreach (long aid in usageOrder)
            {
                Element element = null;
                try { element = doc.GetElement(Id(aid)); } catch (Exception) { element = null; }
                if (element is ElementType) candidates.Add(element);
            }
            var rows = new List<SmRow>();
            var seen = new HashSet<long>();
            foreach (Element element in candidates)
            {
                long aid = Eid(element.Id);
                if (!seen.Add(aid)) continue;
                string name = ElementName(element);
                if (name.Length == 0) continue;
                var fr = SmStyles.ReadFields(element, ArrowFields);
                fr.Values["Other"] = fr.Reader.OtherSettings();
                SmRow row = MakeRow(aid, name, fr.Values, Count(usage, aid), signature: "AH");
                row.Dup = fr.Exact;
                row.Editable = fr.Editable;
                List<string> w;
                row.UsageNames = where.TryGetValue(aid, out w) ? w : new List<string>();
                rows.Add(row);
            }
            return Sorted(rows);
        }

        // ---------------------------------------------------------------- parameters and global parameters
        /// <summary>(data type, discipline) as Revit words them.</summary>
        public static Tuple<string, string> SpecLabels(Definition definition)
        {
            string dataType = "", discipline = "";
            ForgeTypeId spec = null;
            try { spec = definition.GetDataType(); } catch (Exception) { spec = null; }
            if (spec != null)
            {
                try { dataType = S(LabelUtils.GetLabelForSpec(spec)); }
                catch (Exception)
                {
                    try { dataType = S(spec.TypeId).Split(':')[0].Split('-')[0]; } catch (Exception) { dataType = ""; }
                }
                try { discipline = S(LabelUtils.GetLabelForDiscipline(UnitUtils.GetDiscipline(spec))); } catch (Exception) { discipline = ""; }
            }
            return Tuple.Create(dataType, discipline);
        }

        public static string GroupLabelFor(Definition definition)
        {
            try { return S(LabelUtils.GetLabelForGroup(definition.GetGroupTypeId())); } catch (Exception) { return ""; }
        }

        /// <summary>Every parameter defined in the project, driven from the binding table, then anything defined but not bound.</summary>
        public static List<SmRow> GatherParameters(Document doc)
        {
            var rows = new List<SmRow>();
            var seen = new HashSet<long>();
            Action<long, string, string, string, Definition, List<string>, List<long>, string, bool> add =
                (pid, name, kind, binding, definition, cats, catIds, guid, bound) =>
                {
                    if (string.IsNullOrEmpty(name) || seen.Contains(pid)) return;
                    seen.Add(pid);
                    var spec = SpecLabels(definition);
                    var values = new Dictionary<string, object>
                    {
                        { "Kind", kind },
                        { "Binding", binding },
                        { "Discipline", spec.Item2 },
                        { "DataType", spec.Item1 },
                        { "ParamGroup", GroupLabelFor(definition) },
                        { "Categories", string.Join(", ", cats) },
                        { "CategoryCount", cats.Count },
                        { "Guid", guid },
                    };
                    SmRow row = MakeRow(pid, name, values, null, deletable: true, status: bound ? "Not analysed" : "Defined, not bound");
                    row.X["param_name"] = name;
                    row.X["cat_ids"] = catIds;
                    row.X["shared"] = kind == "Shared";
                    row.X["bound"] = bound;
                    row.Values["Uses"] = bound ? "?" : "0";
                    rows.Add(row);
                };

            try
            {
                DefinitionBindingMapIterator it = doc.ParameterBindings.ForwardIterator();
                it.Reset();
                while (it.MoveNext())
                {
                    Definition definition = it.Key;
                    var binding = it.Current as ElementBinding;
                    var cats = new List<string>();
                    var catIds = new List<long>();
                    try
                    {
                        foreach (Category cat in binding.Categories)
                        {
                            cats.Add(S(cat.Name));
                            catIds.Add(Eid(cat.Id));
                        }
                    }
                    catch (Exception)
                    {
                    }
                    cats.Sort(StringComparer.Ordinal);
                    long pid = -1;
                    var internalDef = definition as InternalDefinition;
                    try { pid = internalDef != null ? Eid(internalDef.Id) : -1; } catch (Exception) { pid = -1; }
                    string guid = "";
                    string kind = "Project";
                    try
                    {
                        var shared = internalDef != null ? doc.GetElement(internalDef.Id) as SharedParameterElement : null;
                        if (shared != null)
                        {
                            kind = "Shared";
                            guid = shared.GuidValue.ToString();
                        }
                    }
                    catch (Exception)
                    {
                    }
                    add(pid, S(definition.Name), kind, binding is InstanceBinding ? "Instance" : "Type", definition, cats, catIds, guid, true);
                }
            }
            catch (Exception)
            {
            }

            foreach (Type cls in new[] { typeof(SharedParameterElement), typeof(ParameterElement) })
            {
                foreach (Element element in Collect(() => new FilteredElementCollector(doc).OfClass(cls)))
                {
                    if (element is GlobalParameter) continue;
                    Definition definition;
                    try { definition = ((ParameterElement)element).GetDefinition(); } catch (Exception) { continue; }
                    if (definition == null) continue;
                    var shared = element as SharedParameterElement;
                    string guid = "";
                    if (shared != null)
                    {
                        try { guid = shared.GuidValue.ToString(); } catch (Exception) { guid = ""; }
                    }
                    add(Eid(element.Id), S(definition.Name), shared != null ? "Shared" : "Project", "", definition,
                        new List<string>(), new List<long>(), guid, false);
                }
            }
            return Sorted(rows);
        }

        public static List<SmRow> GatherGlobalParameters(Document doc)
        {
            var rows = new List<SmRow>();
            List<ElementId> ids;
            try { ids = GlobalParametersManager.GetAllGlobalParameters(doc).ToList(); } catch (Exception) { ids = new List<ElementId>(); }
            foreach (ElementId gid in ids)
            {
                var element = doc.GetElement(gid) as GlobalParameter;
                if (element == null) continue;
                long pid = Eid(gid);
                string name = S(element.Name);
                string value = "";
                try
                {
                    ParameterValue data = element.GetValue();
                    if (data is DoubleParameterValue) value = FmtNum(((DoubleParameterValue)data).Value);
                    else if (data is IntegerParameterValue) value = ((IntegerParameterValue)data).Value.ToString(Inv);
                    else if (data is StringParameterValue) value = S(((StringParameterValue)data).Value);
                    else if (data is ElementIdParameterValue) value = ElementName(doc.GetElement(((ElementIdParameterValue)data).Value));
                }
                catch (Exception)
                {
                    value = "";
                }
                string formula = "";
                try { formula = S(element.GetFormula()); } catch (Exception) { formula = ""; }
                string reporting = "";
                try { reporting = YesNo(element.IsReporting); } catch (Exception) { reporting = ""; }
                string dataType = "";
                try { dataType = S(LabelUtils.GetLabelForSpec(element.GetDefinition().GetDataType())); } catch (Exception) { }
                int uses = 0;
                var labels = new List<string>();
                try
                {
                    // GetDependentGlobalParameters in the pyRevit tool does not exist in the API, so it always counted 0 here;
                    // GetAffectedGlobalParameters is the member that lists them
                    foreach (ElementId dep in element.GetAffectedGlobalParameters())
                    {
                        uses++;
                        labels.Add(S(doc.GetElement(dep).Name));
                    }
                }
                catch (Exception)
                {
                }
                try { uses += element.GetLabeledDimensions().Count; } catch (Exception) { }
                SmRow row = MakeRow(pid, name, new Dictionary<string, object>
                {
                    { "DataType", dataType }, { "Value", value }, { "Formula", formula }, { "Reporting", reporting },
                }, uses);
                row.UsageNames = labels.Take(40).ToList();
                rows.Add(row);
            }
            return Sorted(rows);
        }

        /// <summary>Rename elements, and nothing else.</summary>
        public static SmResult WriteNamedElementChanges(Document doc, IList<SmRow> rows, Dictionary<long, SmChange> pending)
        {
            var result = new SmResult();
            var lines = result.Lines;
            var snapshot = ById(rows);
            var names = NameSet(rows);
            foreach (long rid in pending.Keys.OrderBy(x => x).ToList())
            {
                SmChange change = pending[rid];
                SmRow row;
                snapshot.TryGetValue(rid, out row);
                Element element = doc.GetElement(Id(rid));
                if (row == null || element == null)
                {
                    lines.Add("Skipped id " + rid + " - no longer in the model");
                    continue;
                }
                string why;
                if (!IsWritable(doc, element, out why))
                {
                    lines.Add("Skipped \"" + row.Name + "\" - " + why);
                    continue;
                }
                if (!change.Has("Name")) continue;
                var done = new List<string>();
                Rename(row, change, "Name", names, n => element.Name = n, done, lines);
                if (done.Count > 0)
                {
                    result.Ids.Add(rid);
                    lines.AddRange(done);
                }
            }
            return result;
        }

        // ---------------------------------------------------------------- tag styles
        public static readonly SmField[] TagFields =
        {
            new SmField("Arrowhead", "LEADER_ARROWHEAD", "element"),
            new SmField("Font", "TEXT_FONT", "string"),
            new SmField("Size", "TEXT_SIZE", "valuestring"),
            new SmField("Width", "TEXT_WIDTH_SCALE", "double"),
            new SmField("Bold", "TEXT_STYLE_BOLD", "bool"),
            new SmField("Italic", "TEXT_STYLE_ITALIC", "bool"),
            new SmField("Underline", "TEXT_STYLE_UNDERLINE", "bool"),
            new SmField("Background", "TEXT_BACKGROUND", "valuestring"),
            new SmField("ShowBorder", "LEADER_OFFSET_SHEET", "valuestring"),
            new SmField("Colour", "LINE_COLOR", "colour"),
        };

        public static bool IsTagCategory(Category cat)
        {
            try
            {
                if (cat == null || cat.CategoryType != CategoryType.Annotation) return false;
                string name = S(cat.Name).ToLowerInvariant();
                return name.Contains("tag") || name.EndsWith("keynotes", StringComparison.Ordinal);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static List<SmRow> GatherTagStyles(Document doc, SmReport report = null)
        {
            SmReport note = report ?? ((d, t, x) => { });
            var rows = new List<SmRow>();
            var tagSymbols = Collect(() => new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol))).OfType<FamilySymbol>()
                .Where(s => { try { return IsTagCategory(s.Category); } catch (Exception) { return false; } }).ToList();
            var usage = new Dictionary<long, int>();
            try
            {
                foreach (Element element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
                {
                    long key;
                    try
                    {
                        if (!IsTagCategory(element.Category)) continue;
                        key = Eid(element.GetTypeId());
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    Bump(usage, key);
                }
            }
            catch (Exception)
            {
            }
            int total = tagSymbols.Count;
            for (int i = 0; i < total; i++)
            {
                FamilySymbol symbol = tagSymbols[i];
                if (total > 0 && i % 25 == 0) note(i, total, "Reading tag types...");
                long tid = Eid(symbol.Id);
                string typeName = ElementName(symbol);
                string familyName;
                try { familyName = S(symbol.Family.Name); } catch (Exception) { familyName = S(symbol.FamilyName); }
                string category;
                try { category = S(symbol.Category.Name); } catch (Exception) { category = ""; }
                var values = new Dictionary<string, object>
                {
                    { "Category", category }, { "FamilyName", familyName }, { "TypeName", typeName },
                };
                var parts = new List<string>();
                foreach (SmField f in TagFields)
                {
                    BuiltInParameter? which = Bip(f.Names[0]);
                    if (which == null)
                    {
                        values[f.Column] = "";
                        continue;
                    }
                    string text;
                    if (f.Kind == "colour")
                    {
                        text = "";
                        try
                        {
                            Parameter p = symbol.get_Parameter(which.Value);
                            if (p != null) text = ColourFromInt(p.AsInteger());
                        }
                        catch (Exception)
                        {
                            text = "";
                        }
                    }
                    else
                    {
                        text = SmStyles.ParamDisplay(symbol, which);
                        if (f.Kind == "element" && S(text).Trim().Length == 0)
                        {
                            try { if (symbol.get_Parameter(which.Value) != null) text = NoValue; } catch (Exception) { }
                        }
                    }
                    values[f.Column] = text;
                    parts.Add(f.Column + "=" + S(text).ToLowerInvariant());
                }
                SmRow row = MakeRow(tid, familyName + " : " + typeName, values, Count(usage, tid),
                                    signature: "TAG||" + category.ToLowerInvariant() + "||" + string.Join("||", parts));
                row.Values["Name"] = typeName;
                row.Editable = SmStyles.WritableFields(symbol, TagFields);
                row.X["type_name"] = typeName;
                row.X["family_name"] = familyName;
                row.X["category"] = category;
                rows.Add(row);
            }
            note(0, 0);
            return rows.OrderBy(r => r.Get("category", "").ToLowerInvariant(), StringComparer.Ordinal)
                       .ThenBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static SmResult WriteTagChanges(Document doc, IList<SmRow> rows, Dictionary<long, SmChange> pending, SmReport report = null)
        {
            SmReport note = report ?? ((d, t, x) => { });
            var result = new SmResult();
            var lines = result.Lines;
            var snapshot = ById(rows);
            var arrowheads = ArrowheadLookup(doc);
            var fieldMap = TagFields.ToDictionary(f => f.Column, f => f, StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.Ordinal);
            var keys = pending.Keys.OrderBy(x => x).ToList();
            for (int i = 0; i < keys.Count; i++)
            {
                long tid = keys[i];
                note(i, keys.Count, "Writing tag types...");
                SmChange change = pending[tid];
                SmRow row;
                snapshot.TryGetValue(tid, out row);
                Element symbol = doc.GetElement(Id(tid));
                if (row == null || symbol == null)
                {
                    lines.Add("Skipped id " + tid + " - no longer in the model");
                    continue;
                }
                string why;
                if (!IsWritable(doc, symbol, out why))
                {
                    lines.Add("Skipped \"" + row.Name + "\" - " + why);
                    continue;
                }
                var done = new List<string>();
                if (change.Has("Name"))
                {
                    string wanted = S(change.Get("Name")).Trim();
                    if (names.Count == 0)
                        foreach (SmRow other in rows) names.Add(other.Value("Name").ToLowerInvariant());
                    names.Remove(row.Value("Name").ToLowerInvariant());
                    string final = UniqueNameIn(wanted, names);
                    try
                    {
                        symbol.Name = final;
                        names.Add(final.ToLowerInvariant());
                        done.Add("renamed to \"" + final + "\"");
                    }
                    catch (Exception ex)
                    {
                        lines.Add("Could not rename \"" + row.Name + "\" - " + ex.Message);
                    }
                }
                foreach (string column in change.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList())
                {
                    if (column == "Name" || !fieldMap.ContainsKey(column)) continue;
                    SmField f = fieldMap[column];
                    BuiltInParameter? which = Bip(f.Names[0]);
                    if (which == null)
                    {
                        lines.Add("\"" + row.Name + "\": " + column + " is not available in this Revit version");
                        continue;
                    }
                    string value = S(change[column]).Trim();
                    try
                    {
                        if (f.Kind == "element")
                        {
                            Parameter p = symbol.get_Parameter(which.Value);
                            if (p == null || p.IsReadOnly) throw new Exception("this family does not expose it as a writable type parameter");
                            string low = value.ToLowerInvariant();
                            if (low == NoValue || low == "none" || low == "")
                            {
                                p.Set(ElementId.InvalidElementId);
                            }
                            else
                            {
                                ElementId eid;
                                if (!arrowheads.TryGetValue(low, out eid)) throw new Exception("\"" + value + "\" is not an arrowhead in this project");
                                p.Set(eid);
                            }
                        }
                        else if (f.Kind == "colour")
                        {
                            Color c = ParseColour(value);
                            Parameter p = symbol.get_Parameter(which.Value);
                            if (p == null || p.IsReadOnly) throw new Exception("read only");
                            p.Set(ColourInt(c));
                        }
                        else
                        {
                            SmStyles.WriteParam(symbol, which, value, f.Kind);
                        }
                        done.Add(column.ToLowerInvariant() + " -> " + value);
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": " + column + " not changed - " + ex.Message);
                    }
                }
                if (done.Count > 0)
                {
                    result.Ids.Add(tid);
                    lines.Add(row.Name + ": " + string.Join("; ", done));
                }
            }
            note(0, 0);
            return result;
        }

        // ---------------------------------------------------------------- project parameter usage
        public static string UsageText(int count)
        {
            return count >= UsageCap ? UsageCap + "+" : count.ToString(Inv);
        }

        /// <summary>Which project parameters hold a value somewhere; counting stops at UsageCap per parameter.</summary>
        public static List<string> AnalyzeParameters(Document doc, IList<SmRow> targets, out Dictionary<long, SmObjects.Analysis> found,
                                                     SmReport report = null)
        {
            var result = new Dictionary<long, SmObjects.Analysis>();
            found = result;
            return AnalyzeParameters(doc, targets, result, report);
        }

        static List<string> AnalyzeParameters(Document doc, IList<SmRow> targets, Dictionary<long, SmObjects.Analysis> found, SmReport report)
        {
            SmReport note = report ?? ((d, t, x) => { });
            var lines = new List<string>();
            var wanted = targets.Where(r => !string.IsNullOrEmpty(r.Get("param_name", ""))).ToList();
            if (wanted.Count == 0) return new List<string> { "Nothing to analyse." };

            var definitions = new Dictionary<long, Definition>();
            foreach (SmRow row in wanted)
            {
                Definition def = null;
                try
                {
                    var element = doc.GetElement(Id(row.Id)) as ParameterElement;
                    if (element != null) def = element.GetDefinition();
                }
                catch (Exception)
                {
                    def = null;
                }
                definitions[row.Id] = def;
            }
            Func<Element, SmRow, Parameter> lookup = (element, row) =>
            {
                Definition def;
                if (definitions.TryGetValue(row.Id, out def) && def != null)
                {
                    try { return element.get_Parameter(def); } catch (Exception) { }
                }
                try { return element.LookupParameter(row.Get("param_name", "")); } catch (Exception) { return null; }
            };
            Func<Parameter, bool> hasValue = p =>
            {
                try
                {
                    if (p == null || !p.HasValue) return false;
                    if (p.StorageType == StorageType.String) return S(p.AsString()).Trim().Length > 0;
                    if (p.StorageType == StorageType.ElementId) return Eid(p.AsElementId()) > 0;
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            };
            var byCategory = new Dictionary<long, List<SmRow>>();
            foreach (SmRow row in wanted)
            {
                foreach (long cid in row.Get("cat_ids", new List<long>()))
                {
                    if (!byCategory.ContainsKey(cid)) byCategory[cid] = new List<SmRow>();
                    byCategory[cid].Add(row);
                }
            }
            foreach (SmRow r in wanted) found[r.Id] = new SmObjects.Analysis();
            var catIds = byCategory.Keys.OrderBy(x => x).ToList();
            for (int i = 0; i < catIds.Count; i++)
            {
                long cid = catIds[i];
                note(i, catIds.Count, "Scanning category " + (i + 1) + " of " + catIds.Count + "...");
                var active = byCategory[cid].Where(r => found[r.Id].Count < UsageCap).ToList();
                foreach (bool isType in new[] { false, true })
                {
                    if (active.Count == 0) break;
                    FilteredElementCollector col;
                    try
                    {
                        col = new FilteredElementCollector(doc).OfCategoryId(Id(cid));
                        col = isType ? col.WhereElementIsElementType() : col.WhereElementIsNotElementType();
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    foreach (Element element in col)
                    {
                        foreach (SmRow row in active)
                        {
                            if (!hasValue(lookup(element, row))) continue;
                            found[row.Id].Count++;
                            if (found[row.Id].Where.Count < 20)
                            {
                                string label;
                                try { label = S(element.Category.Name); } catch (Exception) { label = "element"; }
                                found[row.Id].Where.Add(label + " " + Eid(element.Id));
                            }
                        }
                        active = active.Where(r => found[r.Id].Count < UsageCap).ToList();
                        if (active.Count == 0) break;
                    }
                }
            }
            int used = wanted.Count(r => found[r.Id].Count > 0);
            lines.Add("Analysed " + wanted.Count + " parameter(s): " + used + " hold values somewhere, " + (wanted.Count - used) + " hold none.");
            foreach (SmRow row in wanted) lines.Add("  " + row.Name + ": " + UsageText(found[row.Id].Count) + " element(s) with a value");
            note(0, 0);
            return lines;
        }
    }
}
