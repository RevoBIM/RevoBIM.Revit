using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

using static RevoBIM.Tools.StyleManager.SmCore;

namespace RevoBIM.Tools.StyleManager
{
    /// <summary>A type property a tab reads: column, built-in names (tried first), how it reads and writes, labels (fallback).</summary>
    public sealed class SmField
    {
        public string Column;
        public string[] Names;
        public string Kind;
        public string[] Labels;

        public SmField(string column, string name, string kind)
            : this(column, new[] { name }, kind, Array.Empty<string>())
        {
        }

        public SmField(string column, string[] names, string kind, params string[] labels)
        {
            Column = column;
            Names = names ?? Array.Empty<string>();
            Kind = kind;
            Labels = labels ?? Array.Empty<string>();
        }
    }

    /// <summary>Finds the parameter behind a field on one element; walks the parameter list once, only when a label is needed.</summary>
    public sealed class ParamReader
    {
        public readonly Element Element;
        private Dictionary<string, Parameter> _byLabel;
        private List<KeyValuePair<string, Parameter>> _all;
        public readonly HashSet<string> Used = new HashSet<string>(StringComparer.Ordinal);

        static readonly HashSet<string> IdentityParams = new HashSet<string>(StringComparer.Ordinal)
        {
            "type name", "family name", "family and type", "type comments", "description",
            "type mark", "keynote", "model", "manufacturer", "url", "cost", "assembly code",
            "assembly description", "type image", "omniclass number", "omniclass title",
            "code name", "category", "design option", "workset", "edited by", "phase created",
            "phase demolished",
        };

        public ParamReader(Element element)
        {
            Element = element;
        }

        void Index()
        {
            if (_byLabel != null) return;
            _byLabel = new Dictionary<string, Parameter>(StringComparer.Ordinal);
            _all = new List<KeyValuePair<string, Parameter>>();
            List<Parameter> ps;
            try { ps = Element.Parameters.Cast<Parameter>().ToList(); } catch (Exception) { ps = new List<Parameter>(); }
            foreach (Parameter p in ps)
            {
                string name;
                try { name = S(p.Definition.Name); } catch (Exception) { continue; }
                _all.Add(new KeyValuePair<string, Parameter>(name, p));
                string key = name.Trim().ToLowerInvariant();
                if (!_byLabel.ContainsKey(key)) _byLabel[key] = p;
            }
        }

        public Parameter Find(SmField field)
        {
            foreach (string name in field.Names)
            {
                BuiltInParameter? which = Bip(name);
                if (which == null) continue;
                Parameter p = Param(Element, which);
                if (p != null)
                {
                    Mark(p);
                    return p;
                }
            }
            if (field.Labels.Length > 0)
            {
                Index();
                foreach (string label in field.Labels)
                {
                    Parameter p;
                    if (_byLabel.TryGetValue(S(label).Trim().ToLowerInvariant(), out p))
                    {
                        Mark(p);
                        return p;
                    }
                }
            }
            return null;
        }

        void Mark(Parameter p)
        {
            try { Used.Add(S(p.Definition.Name).Trim().ToLowerInvariant()); } catch (Exception) { }
        }

        /// <summary>Every remaining type property with a value, as "Name = value".</summary>
        public string OtherSettings()
        {
            Index();
            var outList = new List<string>();
            foreach (var kv in _all)
            {
                string low = kv.Key.Trim().ToLowerInvariant();
                if (Used.Contains(low) || IdentityParams.Contains(low)) continue;
                string shown = SmStyles.DescribeParam(Element, kv.Value, "", kv.Key).Item1;
                if (shown.Length > 0) outList.Add(kv.Key + " = " + shown);
            }
            return string.Join(";  ", outList.OrderBy(t => t.ToLowerInvariant(), StringComparer.Ordinal));
        }
    }

    /// <summary>Name to ElementId tables a writer may need, each built at most once.</summary>
    public sealed class Lookups
    {
        readonly Document _doc;
        Dictionary<string, ElementId> _arrows, _patterns;

        public Lookups(Document doc)
        {
            _doc = doc;
        }

        public Dictionary<string, ElementId> Arrows()
        {
            return _arrows ?? (_arrows = SmMore.ArrowheadLookup(_doc));
        }

        public Dictionary<string, ElementId> Patterns()
        {
            return _patterns ?? (_patterns = SmStyles.LinePatternMap(_doc).Item1);
        }
    }

    /// <summary>Line styles, text styles and the generic element-type reader and writer.</summary>
    public static class SmStyles
    {
        public const string LineWeights = "Line weight is 1-16, or blank to inherit.";
        public static readonly string[] BackgroundChoices = { "Opaque", "Transparent" };
        public static readonly string[] YesNoChoices = { "Yes", "No" };

        /// <summary>Shown value to stored integer for every enumerated setting met while reading, keyed by column.</summary>
        public static readonly Dictionary<string, Dictionary<string, Tuple<string, int>>> EnumValues =
            new Dictionary<string, Dictionary<string, Tuple<string, int>>>(StringComparer.Ordinal);

        public static readonly SmField[] TextFields =
        {
            new SmField("Font", "TEXT_FONT", "string"),
            new SmField("Size", "TEXT_SIZE", "valuestring"),
            new SmField("Width", "TEXT_WIDTH_SCALE", "double"),
            new SmField("Bold", "TEXT_STYLE_BOLD", "bool"),
            new SmField("Italic", "TEXT_STYLE_ITALIC", "bool"),
            new SmField("Underline", "TEXT_STYLE_UNDERLINE", "bool"),
            new SmField("Colour", "LINE_COLOR", "colour"),
            new SmField("LineWeight", "LINE_PEN", "int"),
            new SmField("Background", "TEXT_BACKGROUND", "background"),
            new SmField("ShowBorder", "TEXT_BOX_VISIBILITY", "bool"),
            new SmField("LeaderOffset", "LEADER_OFFSET_SHEET", "valuestring"),
            new SmField("TabSize", "TEXT_TAB_SIZE", "valuestring"),
            new SmField("Arrowhead", "LEADER_ARROWHEAD", "element"),
        };

        // ---------------------------------------------------------------- line styles
        /// <summary>(name to id, id to name) for every line pattern, Solid included.</summary>
        public static Tuple<Dictionary<string, ElementId>, Dictionary<long, string>> LinePatternMap(Document doc)
        {
            var lookup = new Dictionary<string, ElementId>(StringComparer.Ordinal);
            var names = new Dictionary<long, string>();
            try
            {
                foreach (LinePatternElement lp in new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement)).OfType<LinePatternElement>())
                {
                    lookup[S(lp.Name).Trim().ToLowerInvariant()] = lp.Id;
                    names[Eid(lp.Id)] = S(lp.Name);
                }
            }
            catch (Exception)
            {
            }
            try
            {
                ElementId solid = LinePatternElement.GetSolidPatternId();
                lookup["solid"] = solid;
                names[Eid(solid)] = "Solid";
            }
            catch (Exception)
            {
            }
            return Tuple.Create(lookup, names);
        }

        /// <summary>Rename a line style or subcategory through its GraphicsStyle (Category.Name is read only).</summary>
        public static void RenameSubcategory(Category subcat, string newName)
        {
            Exception last = null;
            foreach (GraphicsStyleType st in new[] { GraphicsStyleType.Projection, GraphicsStyleType.Cut })
            {
                GraphicsStyle gs;
                try { gs = subcat.GetGraphicsStyle(st); }
                catch (Exception ex)
                {
                    last = ex;
                    continue;
                }
                if (gs == null) continue;
                try
                {
                    gs.Name = newName;
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                }
            }
            // (the pyRevit tool also tried Category.Name, which the API never allows: read only)
            throw new Exception(last != null && last.Message.Length > 0 ? last.Message : "Revit would not accept the new name");
        }

        static List<Category> LineSubcategories(Document doc)
        {
            try
            {
                Category lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
                return lines.SubCategories.Cast<Category>().ToList();
            }
            catch (Exception)
            {
                return new List<Category>();
            }
        }

        /// <summary>Every line subcategory with its graphics, plus how many curves use it.</summary>
        public static List<SmRow> GatherLineStyles(Document doc)
        {
            var rows = new List<SmRow>();
            var patternNames = LinePatternMap(doc).Item2;
            var usage = new Dictionary<long, int>();
            foreach (Element e in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(CurveElement)).WhereElementIsNotElementType()))
            {
                GraphicsStyle style;
                try { style = ((CurveElement)e).LineStyle as GraphicsStyle; } catch (Exception) { continue; }
                if (style == null) continue;
                long key = Eid(style.Id);
                usage[key] = (usage.ContainsKey(key) ? usage[key] : 0) + 1;
            }

            foreach (Category subcat in LineSubcategories(doc))
            {
                string name;
                try { name = S(subcat.Name); } catch (Exception) { continue; }
                long cid = Eid(subcat.Id);
                long gsId = -1;
                try
                {
                    GraphicsStyle gs = subcat.GetGraphicsStyle(GraphicsStyleType.Projection);
                    if (gs != null) gsId = Eid(gs.Id);
                }
                catch (Exception)
                {
                }
                int? weight;
                try { weight = subcat.GetLineWeight(GraphicsStyleType.Projection); } catch (Exception) { weight = null; }
                string colour;
                try { colour = ColourText(subcat.LineColor); } catch (Exception) { colour = ""; }
                string pattern = "";
                long patternId = -1;
                try
                {
                    patternId = Eid(subcat.GetLinePatternId(GraphicsStyleType.Projection));
                    if (!patternNames.TryGetValue(patternId, out pattern)) pattern = patternId < 0 ? "Solid" : "";
                }
                catch (Exception)
                {
                    pattern = "";
                }
                int uses = usage.ContainsKey(gsId) ? usage[gsId] : 0;
                bool builtin = cid < 0;
                string w = weight == null || weight == -1 ? "" : weight.Value.ToString(Inv);
                var row = new SmRow
                {
                    Id = cid,
                    Name = name,
                    Kind = "Line Style",
                    Usage = uses,
                    Builtin = builtin,
                    Deletable = !builtin,
                    Complex = builtin,
                    Signature = builtin ? null : "LINE||" + (weight == null ? "" : weight.Value.ToString(Inv)) + "||" +
                                                 colour.ToLowerInvariant() + "||" + S(pattern).ToLowerInvariant(),
                    Status = builtin ? "Built in" : (uses == 0 ? "Unused" : "OK"),
                };
                row.X["gs_id"] = gsId;
                row.X["pattern_id"] = patternId;
                row.Values["Name"] = name;
                row.Values["Weight"] = w;
                row.Values["Colour"] = colour;
                row.Values["Pattern"] = pattern;
                row.Values["Uses"] = uses;
                row.Values["Status"] = row.Status;
                row.Values["ElemId"] = cid.ToString(Inv);
                rows.Add(row);
            }
            return rows.OrderBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static SmResult WriteLineChanges(Document doc, IList<SmRow> rows, Dictionary<long, SmChange> pending)
        {
            var result = new SmResult();
            var lines = result.Lines;
            var snapshot = ById(rows);
            var patternLookup = LinePatternMap(doc).Item1;
            var names = NameSet(rows);
            var subcats = new Dictionary<long, Category>();
            foreach (Category sc in LineSubcategories(doc)) subcats[Eid(sc.Id)] = sc;

            foreach (long cid in pending.Keys.OrderBy(x => x).ToList())
            {
                SmChange change = pending[cid];
                SmRow row;
                snapshot.TryGetValue(cid, out row);
                Category subcat;
                subcats.TryGetValue(cid, out subcat);
                if (row == null || subcat == null)
                {
                    lines.Add("Skipped line style id " + cid + " - no longer in the model");
                    continue;
                }
                if (row.Builtin)
                {
                    lines.Add("Skipped \"" + row.Name + "\" - built-in line styles cannot be edited");
                    continue;
                }
                var done = new List<string>();
                Rename(row, change, "Name", names, n => RenameSubcategory(subcat, n), done, lines);

                if (change.Has("Weight"))
                {
                    try
                    {
                        int weight = RoundInt(Float(change.Get("Weight")));
                        if (weight < 1 || weight > 16) throw new Exception("line weight must be 1-16");
                        subcat.SetLineWeight(weight, GraphicsStyleType.Projection);
                        done.Add("weight -> " + weight);
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": weight not changed - " + ex.Message);
                    }
                }
                if (change.Has("Colour"))
                {
                    try
                    {
                        subcat.LineColor = ParseColour(change.Get("Colour"));
                        done.Add("colour -> " + change.Get("Colour"));
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": colour not changed - " + ex.Message);
                    }
                }
                if (change.Has("Pattern"))
                {
                    string wanted = S(change.Get("Pattern")).Trim();
                    ElementId pid;
                    if (!patternLookup.TryGetValue(wanted.ToLowerInvariant(), out pid))
                    {
                        lines.Add("\"" + row.Name + "\": pattern not changed - \"" + wanted + "\" is not a line pattern in this project");
                    }
                    else
                    {
                        try
                        {
                            subcat.SetLinePatternId(pid, GraphicsStyleType.Projection);
                            done.Add("pattern -> " + wanted);
                        }
                        catch (Exception ex)
                        {
                            lines.Add("\"" + row.Name + "\": pattern not changed - " + ex.Message);
                        }
                    }
                }
                if (done.Count > 0)
                {
                    result.Ids.Add(cid);
                    lines.Add((change.Has("Name") ? change.Get("Name") : row.Name) + ": " + string.Join("; ", done));
                }
            }
            return result;
        }

        /// <summary>Repoint every curve drawn with the dropped styles onto the kept one. Caller owns the transaction.</summary>
        public static SmResult MergeLineStyles(Document doc, IList<SmRow> rows, long keepId, IList<long> dropIds, bool deleteAfter = true)
        {
            var lines = new List<string>();
            var byId = ById(rows);
            SmRow keep;
            if (!byId.TryGetValue(keepId, out keep)) return SmResult.Abort("Merge aborted - the kept style is no longer in the model.");
            var keepGs = doc.GetElement(Id(keep.Get("gs_id", -1L))) as GraphicsStyle;
            if (keepGs == null) return SmResult.Abort("Merge aborted - could not resolve the kept line style.");

            var dropGs = new HashSet<long>();
            foreach (long did in dropIds)
            {
                SmRow r;
                if (byId.TryGetValue(did, out r)) dropGs.Add(r.Get("gs_id", -1L));
            }
            var affected = new List<Element>();
            foreach (Element e in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(CurveElement)).WhereElementIsNotElementType()))
            {
                try
                {
                    GraphicsStyle style = ((CurveElement)e).LineStyle as GraphicsStyle;
                    if (style != null && dropGs.Contains(Eid(style.Id))) affected.Add(e);
                }
                catch (Exception)
                {
                }
            }
            var mf = SmGroups.ApplyAll(doc, affected, e => ((CurveElement)e).LineStyle = keepGs, lines, "curve", "restyle curve",
                                       "{0} curve(s) sit inside groups - rebuilding those groups so they stay grouped...");
            int moved = mf.Item1, failed = mf.Item2;
            lines.Insert(0, "Moved " + moved + " curve(s) onto \"" + keep.Name + "\"" + (failed > 0 ? ", " + failed + " could not be moved" : "") + ".");

            var deleted = new List<long>();
            if (deleteAfter)
            {
                if (failed > 0)
                {
                    lines.Add("Not deleting the replaced styles: " + failed + " curve(s) still use them and deleting a line style " +
                              "deletes its curves. Fix the reported items and merge again.");
                }
                else
                {
                    var removable = dropIds.Where(d => byId.ContainsKey(d) && byId[d].Deletable).ToList();
                    var blocked = dropIds.Where(d => byId.ContainsKey(d) && !byId[d].Deletable).Select(d => byId[d].Name).ToList();
                    if (blocked.Count > 0) lines.Add("Kept built-in style(s): " + string.Join(", ", blocked));
                    var names = removable.ToDictionary(d => d, d => byId[d].Name);
                    SmResult del = DeleteElements(doc, removable, "Line style", names);
                    lines.AddRange(del.Lines);
                    deleted = del.Ids;
                }
            }
            return new SmResult(lines, deleted);
        }

        // ---------------------------------------------------------------- text styles
        public static List<SmRow> GatherTextStyles(Document doc)
        {
            var rows = new List<SmRow>();
            var usage = new Dictionary<long, int>();
            foreach (Element note in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(TextNote)).WhereElementIsNotElementType()))
            {
                long key = Eid(note.GetTypeId());
                usage[key] = (usage.ContainsKey(key) ? usage[key] : 0) + 1;
            }
            foreach (Element tt in Collect(() => new FilteredElementCollector(doc).OfClass(typeof(TextNoteType))))
            {
                long tid = Eid(tt.Id);
                string name = ElementName(tt);
                var values = new Dictionary<string, object>(StringComparer.Ordinal) { { "Name", name } };
                var exact = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (SmField f in TextFields)
                {
                    Parameter param = Param(tt, Bip(f.Names[0]));
                    string display = "";
                    string raw = "";
                    if (param != null)
                    {
                        try
                        {
                            switch (f.Kind)
                            {
                                case "string":
                                    display = S(param.AsString());
                                    raw = display.Trim().ToLowerInvariant();
                                    break;
                                case "bool":
                                {
                                    int flag = param.AsInteger();
                                    display = YesNo(flag != 0);
                                    raw = flag != 0 ? "1" : "0";
                                    break;
                                }
                                case "background":
                                {
                                    int flag = param.AsInteger();
                                    display = flag != 0 ? "Transparent" : "Opaque";
                                    raw = flag != 0 ? "1" : "0";
                                    break;
                                }
                                case "colour":
                                    display = ColourFromInt(param.AsInteger());
                                    raw = display;
                                    break;
                                case "int":
                                    display = param.AsInteger().ToString(Inv);
                                    raw = display;
                                    break;
                                case "double":
                                    display = FmtNum(param.AsDouble());
                                    raw = FmtNum(Round(param.AsDouble(), 6));
                                    break;
                                case "element":
                                {
                                    Element target = doc.GetElement(param.AsElementId());
                                    display = target != null ? ElementName(target) : NoValue;
                                    raw = display.Trim().ToLowerInvariant();
                                    break;
                                }
                                default:
                                    display = S(param.AsValueString());
                                    try { raw = FmtNum(Round(param.AsDouble(), 9)); }
                                    catch (Exception) { raw = display.Trim().ToLowerInvariant(); }
                                    break;
                            }
                        }
                        catch (Exception)
                        {
                            display = "";
                            raw = "";
                        }
                    }
                    values[f.Column] = display;
                    exact[f.Column] = raw;
                }
                int uses = usage.ContainsKey(tid) ? usage[tid] : 0;
                values["Uses"] = uses;
                values["Status"] = uses == 0 ? "Unused" : "OK";
                values["ElemId"] = tid.ToString(Inv);
                rows.Add(new SmRow
                {
                    Id = tid,
                    Name = name,
                    Kind = "Text Style",
                    Usage = uses,
                    Signature = "TEXT",
                    Dup = exact,
                    Editable = WritableFields(tt, TextFields),
                    Status = (string)values["Status"],
                    Values = values,
                });
            }
            return rows.OrderBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static SmResult WriteTextChanges(Document doc, IList<SmRow> rows, Dictionary<long, SmChange> pending)
        {
            var result = new SmResult();
            var lines = result.Lines;
            var snapshot = ById(rows);
            var names = NameSet(rows);
            Dictionary<string, ElementId> arrows = null;

            foreach (long tid in pending.Keys.OrderBy(x => x).ToList())
            {
                SmChange change = pending[tid];
                SmRow row;
                snapshot.TryGetValue(tid, out row);
                Element element = doc.GetElement(Id(tid));
                if (row == null || element == null)
                {
                    lines.Add("Skipped text style id " + tid + " - no longer in the model");
                    continue;
                }
                string why;
                if (!IsWritable(doc, element, out why))
                {
                    lines.Add("Skipped \"" + row.Name + "\" - " + why);
                    continue;
                }
                var done = new List<string>();
                Rename(row, change, "Name", names, n => element.Name = n, done, lines);

                foreach (SmField f in TextFields)
                {
                    if (!change.Has(f.Column)) continue;
                    string text = S(change.Get(f.Column)).Trim();
                    Parameter param = Param(element, Bip(f.Names[0]));
                    if (param == null || param.IsReadOnly)
                    {
                        lines.Add("\"" + row.Name + "\": " + f.Column + " is read only");
                        continue;
                    }
                    try
                    {
                        string low = text.Trim().ToLowerInvariant();
                        switch (f.Kind)
                        {
                            case "string": param.Set(text); break;
                            case "bool": param.Set(low == "yes" || low == "true" || low == "1" ? 1 : 0); break;
                            case "background": param.Set(low.StartsWith("trans", StringComparison.Ordinal) ? 1 : 0); break;
                            case "double": param.Set(Float(text)); break;
                            case "int":
                            {
                                int weight = RoundInt(Float(text));
                                if (weight < 1 || weight > 16) throw new Exception("line weight must be 1-16");
                                param.Set(weight);
                                break;
                            }
                            case "colour": param.Set(ColourInt(ParseColour(text))); break;
                            case "element":
                                if (low == NoValue || low == "none" || low == "")
                                {
                                    param.Set(ElementId.InvalidElementId);
                                }
                                else
                                {
                                    if (arrows == null) arrows = SmMore.ArrowheadLookup(doc);
                                    ElementId eid;
                                    if (!arrows.TryGetValue(low, out eid)) throw new Exception("\"" + text + "\" is not an arrowhead in this project");
                                    param.Set(eid);
                                }
                                break;
                            default:
                                if (!param.SetValueString(text)) throw new Exception("Revit would not accept \"" + text + "\"");
                                break;
                        }
                        done.Add(f.Column.ToLowerInvariant() + " -> " + text);
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": " + f.Column + " not changed - " + ex.Message);
                    }
                }
                if (done.Count > 0)
                {
                    result.Ids.Add(tid);
                    lines.Add((change.Has("Name") ? change.Get("Name") : row.Name) + ": " + string.Join("; ", done));
                }
            }
            return result;
        }

        public static SmResult MergeTextStyles(Document doc, IList<SmRow> rows, long keepId, IList<long> dropIds, bool deleteAfter = true)
        {
            var lines = new List<string>();
            var byId = ById(rows);
            SmRow keep;
            if (!byId.TryGetValue(keepId, out keep)) return SmResult.Abort("Merge aborted - the kept text style is no longer in the model.");
            var dropSet = new HashSet<long>(dropIds);
            var affected = Collect(() => new FilteredElementCollector(doc).OfClass(typeof(TextNote)).WhereElementIsNotElementType())
                .Where(n => { try { return dropSet.Contains(Eid(n.GetTypeId())); } catch (Exception) { return false; } }).ToList();
            var mf = SmGroups.ApplyAll(doc, affected, e => e.ChangeTypeId(Id(keepId)), lines, "note", "retype note",
                                       "{0} text note(s) sit inside groups - rebuilding those groups so they stay grouped...");
            int moved = mf.Item1, failed = mf.Item2;
            lines.Insert(0, "Moved " + moved + " text note(s) onto \"" + keep.Name + "\"" + (failed > 0 ? ", " + failed + " could not be moved" : "") + ".");
            var deleted = new List<long>();
            if (deleteAfter)
            {
                if (failed > 0)
                {
                    lines.Add("Not deleting the replaced styles: " + failed + " note(s) still use them and deleting a text style deletes its notes.");
                }
                else
                {
                    var names = rows.Where(r => dropSet.Contains(r.Id)).ToDictionary(r => r.Id, r => r.Name);
                    SmResult del = DeleteElements(doc, dropIds, "Text style", names);
                    lines.AddRange(del.Lines);
                    deleted = del.Ids;
                }
            }
            return new SmResult(lines, deleted);
        }

        // ---------------------------------------------------------------- generic element type styles
        /// <summary>Best readable form of a parameter value.</summary>
        public static string ParamDisplay(Element element, BuiltInParameter? which)
        {
            Parameter param = Param(element, which);
            if (param == null) return "";
            try
            {
                switch (param.StorageType)
                {
                    case StorageType.String: return S(param.AsString());
                    case StorageType.Integer:
                    {
                        string t = S(param.AsValueString());
                        return t.Length > 0 ? t : param.AsInteger().ToString(Inv);
                    }
                    case StorageType.Double:
                    {
                        string t = S(param.AsValueString());
                        return t.Length > 0 ? t : FmtNum(param.AsDouble());
                    }
                    case StorageType.ElementId:
                    {
                        Element target = element.Document.GetElement(param.AsElementId());
                        return target != null ? ElementName(target) : "";
                    }
                }
            }
            catch (Exception)
            {
                return "";
            }
            return "";
        }

        /// <summary>Write one parameter, choosing the right Set overload. Raises on refusal.</summary>
        public static void WriteParam(Element element, BuiltInParameter? which, string text, string kind)
        {
            Parameter param = Param(element, which);
            if (param == null) throw new Exception("this type does not carry that parameter");
            if (param.IsReadOnly) throw new Exception("read only");
            text = S(text).Trim();
            string low = text.ToLowerInvariant();
            switch (kind)
            {
                case "string": param.Set(text); return;
                case "bool": param.Set(low == "yes" || low == "true" || low == "1" ? 1 : 0); return;
                case "double": param.Set(Float(text)); return;
                case "int": param.Set(RoundInt(Float(text))); return;
            }
            if (!param.SetValueString(text)) throw new Exception("Revit would not accept \"" + text + "\"");
        }

        /// <summary>(what the table shows, what the duplicate rules compare) for a parameter.</summary>
        public static Tuple<string, string> DescribeParam(Element element, Parameter param, string kind, string column)
        {
            if (param == null) return Tuple.Create("", "");
            try
            {
                StorageType storage = param.StorageType;
                if (kind == "colour")
                {
                    string text = ColourFromInt(param.AsInteger());
                    return Tuple.Create(text, text);
                }
                if (kind == "bool")
                {
                    int flag = param.AsInteger();
                    return Tuple.Create(YesNo(flag != 0), flag != 0 ? "1" : "0");
                }
                if (storage == StorageType.String)
                {
                    string text = S(param.AsString());
                    return Tuple.Create(text, text.Trim().ToLowerInvariant());
                }
                if (storage == StorageType.Integer)
                {
                    int number = param.AsInteger();
                    string shown = S(param.AsValueString());
                    if (shown.Length == 0) shown = number.ToString(Inv);
                    if (shown != number.ToString(Inv))
                    {
                        Dictionary<string, Tuple<string, int>> table;
                        if (!EnumValues.TryGetValue(column, out table))
                        {
                            table = new Dictionary<string, Tuple<string, int>>(StringComparer.Ordinal);
                            EnumValues[column] = table;
                        }
                        table[shown.Trim().ToLowerInvariant()] = Tuple.Create(shown, number);
                    }
                    return Tuple.Create(shown, number.ToString(Inv));
                }
                if (storage == StorageType.Double)
                {
                    double number = param.AsDouble();
                    string shown = S(param.AsValueString());
                    if (shown.Length == 0) shown = FmtNum(number);
                    return Tuple.Create(shown, FmtNum(Round(number, 9)));
                }
                if (storage == StorageType.ElementId)
                {
                    ElementId eid = param.AsElementId();
                    Element target = null;
                    if (Eid(eid) > 0)
                    {
                        try { target = element.Document.GetElement(eid); } catch (Exception) { target = null; }
                    }
                    string shown;
                    if (target != null) shown = ElementName(target);
                    else if (kind == "pattern") shown = "Solid";
                    else shown = NoValue;
                    return Tuple.Create(shown, shown.Trim().ToLowerInvariant());
                }
            }
            catch (Exception)
            {
                return Tuple.Create("", "");
            }
            return Tuple.Create("", "");
        }

        public sealed class FieldRead
        {
            public Dictionary<string, object> Values = new Dictionary<string, object>(StringComparer.Ordinal);
            public Dictionary<string, string> Exact = new Dictionary<string, string>(StringComparer.Ordinal);
            public HashSet<string> Editable = new HashSet<string>(StringComparer.Ordinal);
            public ParamReader Reader;
        }

        public static FieldRead ReadFields(Element element, IEnumerable<SmField> fields)
        {
            var r = new FieldRead { Reader = new ParamReader(element) };
            foreach (SmField f in fields)
            {
                Parameter param = r.Reader.Find(f);
                var d = DescribeParam(element, param, f.Kind, f.Column);
                r.Values[f.Column] = d.Item1;
                r.Exact[f.Column] = d.Item2;
                if (param != null && f.Kind != "readonly")
                {
                    try { if (!param.IsReadOnly) r.Editable.Add(f.Column); } catch (Exception) { }
                }
            }
            return r;
        }

        /// <summary>Write one field from the text a cell holds. Raises with a plain reason.</summary>
        public static void WriteField(Element element, SmField field, string text, ParamReader reader, Lookups lookups)
        {
            Parameter param = reader.Find(field);
            if (param == null) throw new Exception("this type does not carry that setting");
            if (field.Kind == "readonly" || param.IsReadOnly) throw new Exception("read only");
            text = S(text).Trim();
            string low = text.ToLowerInvariant();
            switch (field.Kind)
            {
                case "bool":
                    param.Set(low == "yes" || low == "true" || low == "1" ? 1 : 0);
                    break;
                case "colour":
                    param.Set(ColourInt(ParseColour(text)));
                    break;
                case "arrow":
                case "pattern":
                    if (low == NoValue || low == "none" || low == "")
                    {
                        param.Set(ElementId.InvalidElementId);
                    }
                    else
                    {
                        var table = field.Kind == "arrow" ? lookups.Arrows() : lookups.Patterns();
                        ElementId eid;
                        if (!table.TryGetValue(low, out eid)) throw new Exception("\"" + text + "\" is not in this project");
                        param.Set(eid);
                    }
                    break;
                case "enum":
                {
                    Dictionary<string, Tuple<string, int>> table;
                    Tuple<string, int> hit = null;
                    if (EnumValues.TryGetValue(field.Column, out table)) table.TryGetValue(low, out hit);
                    if (hit != null) param.Set(hit.Item2);
                    else if (!param.SetValueString(text)) param.Set(RoundInt(Float(text)));
                    break;
                }
                case "int":
                    param.Set(RoundInt(Float(text)));
                    break;
                case "double":
                    param.Set(Float(text));
                    break;
                case "string":
                    param.Set(text);
                    break;
                default:
                    if (!param.SetValueString(text)) throw new Exception("Revit would not accept \"" + text + "\"");
                    break;
            }
        }

        /// <summary>Which of these fields the element carries as a writable parameter.</summary>
        public static HashSet<string> WritableFields(Element element, IEnumerable<SmField> fields)
        {
            return ReadFields(element, fields).Editable;
        }

        public static List<SmRow> GatherTypeStyles(Document doc, Type revitClass, IList<SmField> fields, Type usageClass = null)
        {
            var usage = new Dictionary<long, int>();
            if (usageClass != null)
            {
                foreach (Element inst in Collect(() => new FilteredElementCollector(doc).OfClass(usageClass).WhereElementIsNotElementType()))
                {
                    long key = Eid(inst.GetTypeId());
                    usage[key] = (usage.ContainsKey(key) ? usage[key] : 0) + 1;
                }
            }
            List<Element> types;
            try { types = new FilteredElementCollector(doc).OfClass(revitClass).WhereElementIsElementType().ToElements().ToList(); }
            catch (Exception) { types = Collect(() => new FilteredElementCollector(doc).OfClass(revitClass)); }

            var rows = new List<SmRow>();
            foreach (Element element in types)
            {
                long tid = Eid(element.Id);
                string name = ElementName(element);
                if (name.Length == 0) continue;
                FieldRead fr = ReadFields(element, fields);
                fr.Values["Name"] = name;
                int uses = usage.ContainsKey(tid) ? usage[tid] : 0;
                fr.Values["Uses"] = uses;
                fr.Values["Status"] = uses == 0 ? "Unused" : "OK";
                fr.Values["ElemId"] = tid.ToString(Inv);
                rows.Add(new SmRow
                {
                    Id = tid,
                    Name = name,
                    Usage = uses,
                    Signature = "TYPE",
                    Dup = fr.Exact,
                    Editable = fr.Editable,
                    Status = (string)fr.Values["Status"],
                    Values = fr.Values,
                });
            }
            return rows.OrderBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }

        public static SmResult WriteTypeChanges(Document doc, IList<SmRow> rows, Dictionary<long, SmChange> pending, IList<SmField> fields)
        {
            var result = new SmResult();
            var lines = result.Lines;
            var snapshot = ById(rows);
            var fieldMap = new Dictionary<string, SmField>(StringComparer.Ordinal);
            foreach (SmField f in fields) fieldMap[f.Column] = f;
            var names = NameSet(rows);
            var lookups = new Lookups(doc);

            foreach (long tid in pending.Keys.OrderBy(x => x).ToList())
            {
                SmChange change = pending[tid];
                SmRow row;
                snapshot.TryGetValue(tid, out row);
                Element element = doc.GetElement(Id(tid));
                if (row == null || element == null)
                {
                    lines.Add("Skipped id " + tid + " - no longer in the model");
                    continue;
                }
                string why;
                if (!IsWritable(doc, element, out why))
                {
                    lines.Add("Skipped \"" + row.Name + "\" - " + why);
                    continue;
                }
                var done = new List<string>();
                Rename(row, change, "Name", names, n => element.Name = n, done, lines);
                var reader = new ParamReader(element);
                foreach (string column in change.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList())
                {
                    if (column == "Name" || !fieldMap.ContainsKey(column)) continue;
                    try
                    {
                        WriteField(element, fieldMap[column], change[column], reader, lookups);
                        done.Add(column.ToLowerInvariant() + " -> " + S(change[column]).Trim());
                    }
                    catch (Exception ex)
                    {
                        lines.Add("\"" + row.Name + "\": " + column + " not changed - " + ex.Message);
                    }
                }
                if (done.Count > 0)
                {
                    result.Ids.Add(tid);
                    lines.Add((change.Has("Name") ? change.Get("Name") : row.Name) + ": " + string.Join("; ", done));
                }
            }
            return result;
        }

        /// <summary>Retype every instance of the dropped types onto the kept one, groups and all.</summary>
        public static SmResult MergeTypeStyles(Document doc, IList<SmRow> rows, long keepId, IList<long> dropIds, Type usageClass,
                                               string thing, bool deleteAfter = true)
        {
            var lines = new List<string>();
            var byId = ById(rows);
            SmRow keep;
            if (!byId.TryGetValue(keepId, out keep)) return SmResult.Abort("Merge aborted - the kept " + thing + " is no longer in the model.");
            var dropSet = new HashSet<long>(dropIds);
            var affected = Collect(() => new FilteredElementCollector(doc).OfClass(usageClass).WhereElementIsNotElementType())
                .Where(n => { try { return dropSet.Contains(Eid(n.GetTypeId())); } catch (Exception) { return false; } }).ToList();
            var mf = SmGroups.ApplyAll(doc, affected, e => e.ChangeTypeId(Id(keepId)), lines, thing, "retype",
                                       "{0} " + thing + "(s) sit inside groups - rebuilding those groups so they stay grouped...");
            int moved = mf.Item1, failed = mf.Item2;
            lines.Insert(0, "Moved " + moved + " " + thing + "(s) onto \"" + keep.Name + "\"" + (failed > 0 ? ", " + failed + " could not be moved" : "") + ".");
            var deleted = new List<long>();
            if (deleteAfter)
            {
                if (failed > 0)
                {
                    lines.Add("Not deleting the replaced types: " + failed + " " + thing + "(s) still use them.");
                }
                else
                {
                    var names = rows.Where(r => dropSet.Contains(r.Id)).ToDictionary(r => r.Id, r => r.Name);
                    SmResult del = DeleteElements(doc, dropIds, thing, names);
                    lines.AddRange(del.Lines);
                    deleted = del.Ids;
                }
            }
            return new SmResult(lines, deleted);
        }
    }
}
