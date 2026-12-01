using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Tools.SheetManager
{
    /// <summary>One parameter row of the template editor (Parameter, Value, Include).</summary>
    public sealed class ShtmTplRow
    {
        public string Id = "";              // the parameter id as text, or "display_style"
        public string Name = "";
        public bool? Include;
        public string Kind = "revit";       // revit | scale | text | enum | element | yesno | intchoice | display | tab
        public string Value = "";
        /// <summary>(stored key, shown label); the key is an enum member name, an element id or a number, as text.</summary>
        public List<KeyValuePair<string, string>> Choices;
        public bool Editable;
        public string Bip = "";
        public string Tab = "";
        public int? CurrentInt;
        public bool ReadOnly;
    }

    public sealed class ShtmCatRow
    {
        public long Id;
        public string Name = "";
        public bool Visible, Halftone;
    }

    public sealed class ShtmFilterRow
    {
        public long Id;
        public string Name = "";
        public bool Enabled = true, Visible = true, Halftone, Adding;
    }

    public sealed class ShtmRangeRow
    {
        public string Plane = "", Label = "", Level = "", LevelLabel = "", OffsetText = "";
    }

    /// <summary>What Apply on the template editor writes: only what differs from what was read.</summary>
    public sealed class ShtmTplChanges
    {
        public string Name;
        public Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, bool> Include = new Dictionary<string, bool>(StringComparer.Ordinal);
        public Dictionary<long, Dictionary<string, bool>> Categories = new Dictionary<long, Dictionary<string, bool>>();
        public Dictionary<long, Dictionary<string, bool>> FilterSet = new Dictionary<long, Dictionary<string, bool>>();
        public List<long> FilterAdd = new List<long>();
        public List<long> FilterRemove = new List<long>();
        public Dictionary<string, KeyValuePair<string, double?>> Range = new Dictionary<string, KeyValuePair<string, double?>>(StringComparer.Ordinal);
        public List<string> RangeBad = new List<string>();

        public int Count()
        {
            return Values.Count + Include.Count + (Name != null ? 1 : 0) + Categories.Count + FilterSet.Count + FilterAdd.Count + FilterRemove.Count + Range.Count;
        }
    }

    public sealed class ShtmTplReport
    {
        public bool Ok;
        public List<string> Problems = new List<string>();
        public Dictionary<string, string> Refused = new Dictionary<string, string>(StringComparer.Ordinal);
        public long Id;
        public string Name;
    }

    public sealed class ShtmTplJob
    {
        public string Action = "";          // duplicate | rename | edit
        public long Id;
        public string Name = "";
        public ShtmTplChanges Changes;
        public List<ShtmTplRow> Rows;
        public Document Doc;
        public Action<ShtmTplReport> Done;
    }

    /// <summary>View templates from the Duplicate window: read, duplicate, rename, edit (port of shtm_vt.py).</summary>
    public static class ShtmVt
    {
        public const string RevitOnly = "edit in Revit";
        public const string NoneLabel = "<none>";
        public const string DisplayKey = "display_style";

        private static readonly string[] ScaleParams = { "VIEW_SCALE_PULLDOWN_METRIC", "VIEW_SCALE_PULLDOWN_IMPERIAL" };
        private static readonly string[] ScaleFollows = { "VIEW_SCALE" };

        private static readonly Dictionary<string, string[][]> Enums = new Dictionary<string, string[][]>(StringComparer.Ordinal)
        {
            { "VIEW_DETAIL_LEVEL", new[] { new[] { "Coarse", "Coarse" }, new[] { "Medium", "Medium" }, new[] { "Fine", "Fine" } } },
            { "VIEW_DISCIPLINE", new[] { new[] { "Architectural", "Architectural" }, new[] { "Structural", "Structural" }, new[] { "Mechanical", "Mechanical" },
                                          new[] { "Electrical", "Electrical" }, new[] { "Plumbing", "Plumbing" }, new[] { "Coordination", "Coordination" } } },
            { "VIEW_PARTS_VISIBILITY", new[] { new[] { "ShowPartsOnly", "Show Parts" }, new[] { "ShowOriginalOnly", "Show Original" },
                                                new[] { "ShowPartsAndOriginal", "Show Both" } } },
        };

        private static readonly Dictionary<string, string> VgTabs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "VIS_GRAPHICS_MODEL", "model" }, { "VIS_GRAPHICS_ANNOTATION", "annotation" }, { "VIS_GRAPHICS_FILTERS", "filters" },
            { "PLAN_VIEW_RANGE", "range" },
        };

        public static readonly string[][] DisplayStyles =
        {
            new[] { "Wireframe", "Wireframe" }, new[] { "HLR", "Hidden Line" }, new[] { "Shading", "Shaded" },
            new[] { "ShadingWithEdges", "Shaded with edges" }, new[] { "FlatColors", "Consistent Colors" }, new[] { "Realistic", "Realistic" },
            new[] { "RealisticWithEdges", "Realistic with edges" },
        };

        public static readonly string[][] Planes =
        {
            new[] { "TopClipPlane", "Top" }, new[] { "CutPlane", "Cut plane" }, new[] { "BottomClipPlane", "Bottom" }, new[] { "ViewDepthPlane", "View depth" },
        };

        public static readonly string[][] RangeLevels =
        {
            new[] { "Current", "Associated Level" }, new[] { "LevelAbove", "Level Above" }, new[] { "LevelBelow", "Level Below" },
            new[] { "Unlimited", "Unlimited" },
        };

        private static string Label(string[][] pairs, string key)
        {
            foreach (string[] pair in pairs)
                if (pair[0] == key) return pair[1];
            return null;
        }

        public static string RangeLabel(string key)
        {
            return Label(RangeLevels, key);
        }

        private static string BipName(Parameter param)
        {
            try
            {
                var definition = param.Definition as InternalDefinition;
                return definition == null ? "" : definition.BuiltInParameter.ToString();
            }
            catch (Exception)
            {
                return "";
            }
        }

        private static bool IsYesNo(Parameter param)
        {
            try
            {
                return param.Definition.GetDataType() == SpecTypeId.Boolean.YesNo;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>What an element-id parameter can be set to: everything of the class of what it holds (or is known to hold).</summary>
        private static List<KeyValuePair<string, string>> ElementChoices(Document doc, Parameter param, string bip)
        {
            Element current = null;
            try
            {
                current = doc.GetElement(param.AsElementId());
            }
            catch (Exception)
            {
            }
            Type kind = current != null ? current.GetType() : null;
            bool known = bip == "VIEW_PHASE_FILTER" || bip == "VIEW_PHASE";
            if (kind == null && bip == "VIEW_PHASE_FILTER") kind = typeof(PhaseFilter);
            if (kind == null && bip == "VIEW_PHASE") kind = typeof(Phase);
            if (kind == null) return null;
            var choices = new List<KeyValuePair<string, string>>();
            try
            {
                foreach (Element element in new FilteredElementCollector(doc).OfClass(kind))
                    choices.Add(new KeyValuePair<string, string>(ShtmModel.Text(ShtmModel.Eid(element.Id)), ShtmModel.ElementName(element)));
            }
            catch (Exception)
            {
                return null;
            }
            choices = choices.OrderBy(c => c.Value, ShtmCore.Natural).ToList();
            if (!known) choices.Insert(0, new KeyValuePair<string, string>("-1", NoneLabel));
            return choices;
        }

        /// <summary>Every parameter the template can control, as Revit lists them, plus its visual style first.</summary>
        public static List<ShtmTplRow> TemplateRows(Document doc, View template)
        {
            var controlled = template.GetTemplateParameterIds().ToList();
            var loose = new HashSet<long>(template.GetNonControlledTemplateParameterIds().Select(ShtmModel.Eid));
            var parameters = new Dictionary<long, Parameter>();
            foreach (Parameter param in template.Parameters)
            {
                try
                {
                    parameters[ShtmModel.Eid(param.Id)] = param;
                }
                catch (Exception)
                {
                }
            }
            var rows = new List<ShtmTplRow>();
            foreach (ElementId pid in controlled)
            {
                long key = ShtmModel.Eid(pid);
                string name = ShtmModel.ParameterNameFromId(doc, pid);
                var row = new ShtmTplRow
                {
                    Id = ShtmModel.Text(key), Include = !loose.Contains(key), Kind = "revit", Value = RevitOnly, Editable = false,
                    Name = name.Length > 0 ? name : ShtmModel.Text(key),
                };
                Parameter param;
                if (!parameters.TryGetValue(key, out param))
                {
                    rows.Add(row);
                    continue;
                }
                row.Name = param.Definition.Name;
                string bip = BipName(param);
                StorageType? storage = null;
                try
                {
                    storage = param.StorageType;
                }
                catch (Exception)
                {
                }
                bool readOnly = false;
                try
                {
                    readOnly = param.IsReadOnly;
                }
                catch (Exception)
                {
                }
                if (ScaleParams.Contains(bip))
                {
                    row.Kind = "scale";
                    row.Value = ShtmCore.ScaleText(template.Scale);
                    row.Editable = true;
                }
                else if (ScaleFollows.Contains(bip))
                {
                    row.Kind = "text";
                    row.Value = ShtmModel.ParamText(param);
                    row.Editable = false;
                }
                else if (Enums.ContainsKey(bip))
                {
                    string current = "";
                    try
                    {
                        if (bip == "VIEW_DETAIL_LEVEL") current = template.DetailLevel.ToString();
                        else if (bip == "VIEW_DISCIPLINE") current = template.Discipline.ToString();
                        else if (bip == "VIEW_PARTS_VISIBILITY") current = template.PartsVisibility.ToString();
                    }
                    catch (Exception)
                    {
                    }
                    row.Kind = "enum";
                    row.Value = Label(Enums[bip], current) ?? current;
                    row.Editable = true;
                    row.Choices = Enums[bip].Select(p => new KeyValuePair<string, string>(p[0], p[1])).ToList();
                    row.Bip = bip;
                }
                else if (storage == StorageType.ElementId)
                {
                    var choices = ElementChoices(doc, param, bip);
                    string current = NoneLabel;
                    try
                    {
                        Element held = doc.GetElement(param.AsElementId());
                        if (held != null) current = ShtmModel.ElementName(held);
                    }
                    catch (Exception)
                    {
                    }
                    row.Kind = "element";
                    row.Value = current;
                    row.Choices = choices;
                    row.Editable = choices != null && choices.Count > 0 && !readOnly;
                }
                else if (storage == StorageType.Integer && IsYesNo(param))
                {
                    row.Kind = "yesno";
                    row.Value = param.AsInteger() == 1 ? "Yes" : "No";
                    row.Choices = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("1", "Yes"), new KeyValuePair<string, string>("0", "No") };
                    row.Editable = !readOnly;
                }
                else if (storage == StorageType.String || storage == StorageType.Double)
                {
                    row.Kind = "text";
                    row.Value = ShtmModel.ParamText(param);
                    row.Editable = !readOnly;
                }
                else if (storage == StorageType.Integer)
                {
                    // a list of choices Revit shows as a drop-down; the choices are the values this project already uses
                    row.Kind = "intchoice";
                    row.Value = ShtmModel.ParamText(param);
                    row.CurrentInt = param.AsInteger();
                    row.Editable = false;
                    row.ReadOnly = readOnly;
                }
                string tab;
                if (VgTabs.TryGetValue(bip, out tab))
                {
                    row.Kind = "tab";
                    row.Tab = tab;
                    row.Value = "Edit...";
                    row.Editable = false;
                }
                rows.Add(row);
            }
            FillIntChoices(doc, rows);
            ShtmTplRow display = DisplayRow(template);
            if (display != null) rows.Insert(0, display);
            return rows;
        }

        private static void FillIntChoices(Document doc, List<ShtmTplRow> rows)
        {
            var wanted = rows.Where(r => r.Kind == "intchoice").ToList();
            if (wanted.Count == 0) return;
            var seen = wanted.ToDictionary(r => r.Id, r => new SortedDictionary<int, string>());
            List<View> views;
            try
            {
                views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().ToList();
            }
            catch (Exception)
            {
                views = new List<View>();
            }
            foreach (View view in views)
            {
                foreach (ShtmTplRow row in wanted)
                {
                    try
                    {
                        int id = int.Parse(row.Id, CultureInfo.InvariantCulture);
                        Parameter param = view.get_Parameter((BuiltInParameter)id);
                        if (param == null || !param.HasValue) continue;
                        int number = param.AsInteger();
                        if (!seen[row.Id].ContainsKey(number))
                        {
                            string text = param.AsValueString();
                            seen[row.Id][number] = string.IsNullOrEmpty(text) ? number.ToString(CultureInfo.InvariantCulture) : text;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            foreach (ShtmTplRow row in wanted)
            {
                SortedDictionary<int, string> choices = seen[row.Id];
                if (row.CurrentInt != null && !choices.ContainsKey(row.CurrentInt.Value))
                    choices[row.CurrentInt.Value] = !string.IsNullOrEmpty(row.Value) ? row.Value : row.CurrentInt.Value.ToString(CultureInfo.InvariantCulture);
                row.Choices = choices.Select(p => new KeyValuePair<string, string>(p.Key.ToString(CultureInfo.InvariantCulture), p.Value)).ToList();
                row.Editable = choices.Count > 1 && !row.ReadOnly;
                if (string.IsNullOrEmpty(row.Value) && row.CurrentInt != null && choices.ContainsKey(row.CurrentInt.Value)) row.Value = choices[row.CurrentInt.Value];
            }
        }

        private static ShtmTplRow DisplayRow(View template)
        {
            string current;
            try
            {
                current = template.DisplayStyle.ToString();
            }
            catch (Exception)
            {
                return null;
            }
            string shown = Label(DisplayStyles, current);
            if (shown == null) return null;
            return new ShtmTplRow
            {
                Id = DisplayKey, Name = "Visual Style (Model Display)", Include = null, Kind = "display", Value = shown, Editable = current.Length > 0,
                Choices = DisplayStyles.Select(p => new KeyValuePair<string, string>(p[0], p[1])).ToList(),
            };
        }

        /// <summary>The top-level categories of a kind ("Model" or "Annotation") the template can show or hide.</summary>
        public static List<ShtmCatRow> CategoryRows(Document doc, View template, string kind)
        {
            var rows = new List<ShtmCatRow>();
            List<Category> categories;
            try
            {
                categories = doc.Settings.Categories.Cast<Category>().ToList();
            }
            catch (Exception)
            {
                return rows;
            }
            foreach (Category category in categories)
            {
                try
                {
                    if (category.CategoryType.ToString() != kind) continue;
                    if (!template.CanCategoryBeHidden(category.Id)) continue;
                    rows.Add(new ShtmCatRow
                    {
                        Id = ShtmModel.Eid(category.Id), Name = category.Name, Visible = !template.GetCategoryHidden(category.Id),
                        Halftone = template.GetCategoryOverrides(category.Id).Halftone,
                    });
                }
                catch (Exception)
                {
                }
            }
            return rows.OrderBy(r => r.Name, ShtmCore.Natural).ToList();
        }

        public static List<ShtmFilterRow> FilterRows(Document doc, View template)
        {
            var rows = new List<ShtmFilterRow>();
            List<ElementId> ids;
            try
            {
                ids = template.GetFilters().ToList();
            }
            catch (Exception)
            {
                return rows;
            }
            foreach (ElementId id in ids)
            {
                Element element = doc.GetElement(id);
                if (element == null) continue;
                bool enabled = true;
                try
                {
                    enabled = template.GetIsFilterEnabled(id);
                }
                catch (Exception)
                {
                }
                try
                {
                    rows.Add(new ShtmFilterRow
                    {
                        Id = ShtmModel.Eid(id), Name = ShtmModel.ElementName(element), Enabled = enabled, Visible = template.GetFilterVisibility(id),
                        Halftone = template.GetFilterOverrides(id).Halftone,
                    });
                }
                catch (Exception)
                {
                }
            }
            return rows;
        }

        /// <summary>Every rule-based filter in the project not already on the template, by name.</summary>
        public static List<KeyValuePair<long, string>> FiltersAvailable(Document doc, ICollection<long> applied)
        {
            var output = new List<KeyValuePair<long, string>>();
            try
            {
                foreach (ParameterFilterElement element in new FilteredElementCollector(doc).OfClass(typeof(ParameterFilterElement)).Cast<ParameterFilterElement>())
                {
                    long key = ShtmModel.Eid(element.Id);
                    if (applied.Contains(key)) continue;
                    output.Add(new KeyValuePair<long, string>(key, ShtmModel.ElementName(element)));
                }
            }
            catch (Exception)
            {
            }
            return output.OrderBy(p => p.Value, ShtmCore.Natural).ToList();
        }

        private static ElementId RangeLevelId(string key)
        {
            switch (key)
            {
                case "Current": return PlanViewRange.Current;
                case "LevelAbove": return PlanViewRange.LevelAbove;
                case "LevelBelow": return PlanViewRange.LevelBelow;
                case "Unlimited": return PlanViewRange.Unlimited;
            }
            return null;
        }

        private static PlanViewPlane PlaneOf(string name)
        {
            return (PlanViewPlane)Enum.Parse(typeof(PlanViewPlane), name);
        }

        /// <summary>A plan template's view range, plane by plane - or null for a template with none.</summary>
        public static List<ShtmRangeRow> RangeRows(Document doc, View template)
        {
            var plan = template as ViewPlan;
            if (plan == null) return null;
            PlanViewRange range;
            try
            {
                range = plan.GetViewRange();
            }
            catch (Exception)
            {
                return null;
            }
            if (range == null) return null;
            var rows = new List<ShtmRangeRow>();
            foreach (string[] pair in Planes)
            {
                try
                {
                    PlanViewPlane plane = PlaneOf(pair[0]);
                    ElementId levelId = range.GetLevelId(plane);
                    string key = null, label;
                    foreach (string[] level in RangeLevels)
                        if (ShtmModel.Eid(RangeLevelId(level[0])) == ShtmModel.Eid(levelId))
                        {
                            key = level[0];
                            break;
                        }
                    if (key == null)
                    {
                        Element level = doc.GetElement(levelId);
                        key = "id:" + ShtmModel.Text(ShtmModel.Eid(levelId));
                        label = level != null ? ShtmModel.ElementName(level) : "(a level)";
                    }
                    else
                    {
                        label = RangeLabel(key);
                    }
                    rows.Add(new ShtmRangeRow { Plane = pair[0], Label = pair[1], Level = key, LevelLabel = label, OffsetText = ShtmCore.MmText(range.GetOffset(plane)) });
                }
                catch (Exception)
                {
                }
            }
            return rows;
        }

        public static int ViewsUsing(Document doc, long templateId)
        {
            int count = 0;
            try
            {
                foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                {
                    try
                    {
                        if (!view.IsTemplate && ShtmModel.Eid(view.ViewTemplateId) == templateId) count++;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return count;
        }

        /// <summary>Every view and template name, lower case.</summary>
        public static HashSet<string> TakenNames(Document doc)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (View view in new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>())
                    names.Add(ShtmModel.ElementName(view).Trim().ToLowerInvariant());
            }
            catch (Exception)
            {
            }
            return names;
        }

        /// <summary>Only what differs from what was read (shtm_core.template_changes).</summary>
        public static void TemplateChanges(ShtmTplChanges changes, List<ShtmTplRow> rows, Dictionary<string, string> edits, Dictionary<string, bool> includes,
                                           string nameBefore, string nameAfter)
        {
            var byId = new Dictionary<string, ShtmTplRow>(StringComparer.Ordinal);
            foreach (ShtmTplRow row in rows) byId[row.Id] = row;
            foreach (var pair in edits)
            {
                ShtmTplRow row;
                if (!byId.TryGetValue(pair.Key, out row) || !row.Editable) continue;
                if ((pair.Value ?? "") != (row.Value ?? "")) changes.Values[pair.Key] = pair.Value;
            }
            foreach (var pair in includes)
            {
                ShtmTplRow row;
                if (byId.TryGetValue(pair.Key, out row) && pair.Value != (row.Include ?? false)) changes.Include[pair.Key] = pair.Value;
            }
            string name = (nameAfter ?? "").Trim();
            changes.Name = name.Length > 0 && name != nameBefore ? name : null;
        }

        // ====================== writing ======================

        private static bool SetName(Element element, string name)
        {
            try
            {
                element.Name = name;
            }
            catch (Exception)
            {
                return false;
            }
            return ShtmModel.ElementName(element) == name;
        }

        /// <summary>A copy of the template under name. CopyElements works for templates on every release; View.Duplicate is the fallback.</summary>
        public static long DuplicateTemplate(Document doc, View template, string name)
        {
            ElementId newId = null;
            try
            {
                ICollection<ElementId> copied = ElementTransformUtils.CopyElements(doc, new List<ElementId> { template.Id }, doc, Transform.Identity,
                                                                                    new CopyPasteOptions());
                foreach (ElementId item in copied)
                {
                    var element = doc.GetElement(item) as View;
                    if (element != null && element.IsTemplate)
                    {
                        newId = item;
                        break;
                    }
                }
            }
            catch (Exception)
            {
                newId = null;
            }
            if (newId == null) newId = template.Duplicate(ViewDuplicateOption.Duplicate);
            Element copy = doc.GetElement(newId);
            if (!SetName(copy, name)) throw new InvalidOperationException("the copy was made but would not take the name '" + name + "'");
            return ShtmModel.Eid(newId);
        }

        private static string LabelKey(List<KeyValuePair<string, string>> choices, string text)
        {
            foreach (var pair in choices ?? new List<KeyValuePair<string, string>>())
                if (pair.Value == text) return pair.Key;
            return null;
        }

        /// <summary>One value onto the template. Returns null, or why it would not go.</summary>
        public static string WriteValue(View template, ShtmTplRow row, string text)
        {
            Parameter param = null;
            foreach (Parameter p in template.Parameters)
            {
                try
                {
                    if (ShtmModel.Text(ShtmModel.Eid(p.Id)) == row.Id)
                    {
                        param = p;
                        break;
                    }
                }
                catch (Exception)
                {
                }
            }
            try
            {
                switch (row.Kind)
                {
                    case "scale":
                    {
                        int? scale = ShtmCore.ParseScale(text);
                        if (scale == null) return "'" + text + "' is not a scale - type 1 : 50 or 50";
                        template.Scale = scale.Value;
                        return null;
                    }
                    case "enum":
                    {
                        string key = LabelKey(row.Choices, text);
                        if (key == null) return "'" + text + "' is not one of the choices";
                        if (row.Bip == "VIEW_DETAIL_LEVEL") template.DetailLevel = (ViewDetailLevel)Enum.Parse(typeof(ViewDetailLevel), key);
                        else if (row.Bip == "VIEW_DISCIPLINE") template.Discipline = (ViewDiscipline)Enum.Parse(typeof(ViewDiscipline), key);
                        else if (row.Bip == "VIEW_PARTS_VISIBILITY") template.PartsVisibility = (PartsVisibility)Enum.Parse(typeof(PartsVisibility), key);
                        else return "'" + text + "' is not one of the choices";
                        return null;
                    }
                    case "display":
                    {
                        string key = LabelKey(row.Choices, text);
                        if (key == null) return "'" + text + "' is not one of the choices";
                        template.DisplayStyle = (DisplayStyle)Enum.Parse(typeof(DisplayStyle), key);
                        return null;
                    }
                }
                if (param == null) return "Revit no longer lists this parameter on the template";
                switch (row.Kind)
                {
                    case "intchoice":
                    {
                        string key = LabelKey(row.Choices, text);
                        if (key == null) return "'" + text + "' is not one of the choices";
                        if (!param.Set(int.Parse(key, CultureInfo.InvariantCulture))) return "Revit would not take '" + text + "'";
                        return null;
                    }
                    case "element":
                    {
                        string key = LabelKey(row.Choices, text);
                        if (key == null) return "'" + text + "' is not one of the choices";
                        long id = long.Parse(key, CultureInfo.InvariantCulture);
                        if (!param.Set(id > 0 ? ShtmModel.NewId(id) : ElementId.InvalidElementId)) return "Revit would not take '" + text + "'";
                        return null;
                    }
                    case "yesno":
                        if (!param.Set(text == "Yes" ? 1 : 0)) return "Revit would not take '" + text + "'";
                        return null;
                    case "text":
                    {
                        if (param.StorageType == StorageType.String) return param.Set(text ?? "") ? null : "Revit would not take '" + text + "'";
                        if (param.SetValueString(text ?? "")) return null;
                        double number;
                        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                        {
                            try
                            {
                                if (param.Set(number)) return null;
                            }
                            catch (Exception)
                            {
                            }
                        }
                        return "Revit would not take '" + text + "'";
                    }
                }
            }
            catch (Exception error)
            {
                return string.IsNullOrEmpty(error.Message) ? "Revit would not take it" : error.Message;
            }
            return "this one is edited in Revit's own View Templates dialog";
        }
    }

    /// <summary>Duplicate, rename or edit a view template, one transaction each. A queue, so a second job does not overwrite the first.</summary>
    public sealed class ShtmTemplateHandler : IExternalEventHandler
    {
        public readonly List<ShtmTplJob> Jobs = new List<ShtmTplJob>();

        public void Execute(UIApplication app)
        {
            var jobs = Jobs.ToList();
            Jobs.Clear();
            foreach (ShtmTplJob job in jobs) One(app, job);
        }

        private static void One(UIApplication app, ShtmTplJob job)
        {
            var report = new ShtmTplReport { Id = job.Id };
            Transaction transaction = null;
            try
            {
                string refused;
                Document doc = ShtmJobs.JobDocument(app, job.Doc, out refused);
                if (refused != null) throw new InvalidOperationException(refused);
                var template = doc.GetElement(ShtmModel.NewId(job.Id)) as View;
                if (template == null) throw new InvalidOperationException("the view template is no longer in the model");
                transaction = new Transaction(doc, "RevoBIM - " + job.Action + " view template");
                transaction.Start();
                if (job.Action == "duplicate")
                {
                    report.Id = ShtmVt.DuplicateTemplate(doc, template, job.Name);
                    report.Name = job.Name;
                }
                else if (job.Action == "rename")
                {
                    if (!SetName(template, job.Name)) throw new InvalidOperationException("Revit would not take the name '" + job.Name + "' - it may be in use");
                    report.Name = job.Name;
                }
                else if (job.Action == "edit")
                {
                    Edit(template, job, report);
                }
                TransactionStatus status = transaction.Commit();
                if (status != TransactionStatus.Committed) throw new InvalidOperationException("Revit did not keep the change (" + status + ")");
                report.Ok = true;
            }
            catch (Exception error)
            {
                try
                {
                    if (transaction != null && transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                }
                catch (Exception)
                {
                }
                report.Problems.Add(error.Message);
                ShtmCore.Log("view template job failed:\n" + error);
            }
            finally
            {
                if (transaction != null) transaction.Dispose();
            }
            if (job.Done != null)
            {
                try
                {
                    job.Done(report);
                }
                catch (Exception error)
                {
                    ShtmCore.Log("the view template callback failed: " + error);
                }
            }
        }

        private static bool SetName(Element element, string name)
        {
            try
            {
                element.Name = name;
            }
            catch (Exception)
            {
                return false;
            }
            return ShtmModel.ElementName(element) == name;
        }

        private static void Edit(View template, ShtmTplJob job, ShtmTplReport report)
        {
            ShtmTplChanges changes = job.Changes;
            if (!string.IsNullOrEmpty(changes.Name))
            {
                if (SetName(template, changes.Name)) report.Name = changes.Name;
                else report.Problems.Add("Revit would not take the name '" + changes.Name + "' - it may be in use");
            }
            if (changes.Include.Count > 0)
            {
                var loose = new HashSet<long>(template.GetNonControlledTemplateParameterIds().Select(ShtmModel.Eid));
                foreach (var pair in changes.Include)
                {
                    long key = long.Parse(pair.Key, CultureInfo.InvariantCulture);
                    if (pair.Value) loose.Remove(key);
                    else loose.Add(key);
                }
                template.SetNonControlledTemplateParameterIds(loose.OrderBy(k => k).Select(ShtmModel.NewId).ToList());
            }
            var rows = new Dictionary<string, ShtmTplRow>(StringComparer.Ordinal);
            foreach (ShtmTplRow row in job.Rows) rows[row.Id] = row;
            foreach (var pair in changes.Values)
            {
                ShtmTplRow row;
                if (!rows.TryGetValue(pair.Key, out row)) continue;
                string why = ShtmVt.WriteValue(template, row, pair.Value);
                if (why != null) report.Refused[pair.Key] = why;
            }
            foreach (var pair in changes.Categories)
            {
                ElementId id = ShtmModel.NewId(pair.Key);
                try
                {
                    bool value;
                    if (pair.Value.TryGetValue("visible", out value)) template.SetCategoryHidden(id, !value);
                    if (pair.Value.TryGetValue("halftone", out value))
                    {
                        OverrideGraphicSettings settings = template.GetCategoryOverrides(id);
                        settings.SetHalftone(value);
                        template.SetCategoryOverrides(id, settings);
                    }
                }
                catch (Exception error)
                {
                    report.Refused["cat:" + pair.Key] = error.Message;
                }
            }
            foreach (long key in changes.FilterRemove)
            {
                try
                {
                    template.RemoveFilter(ShtmModel.NewId(key));
                }
                catch (Exception error)
                {
                    report.Refused["filter:" + key] = error.Message;
                }
            }
            foreach (long key in changes.FilterAdd)
            {
                try
                {
                    template.AddFilter(ShtmModel.NewId(key));
                }
                catch (Exception error)
                {
                    report.Refused["filter:" + key] = error.Message;
                }
            }
            foreach (var pair in changes.FilterSet)
            {
                ElementId id = ShtmModel.NewId(pair.Key);
                try
                {
                    bool value;
                    if (pair.Value.TryGetValue("enabled", out value)) template.SetIsFilterEnabled(id, value);
                    if (pair.Value.TryGetValue("visible", out value)) template.SetFilterVisibility(id, value);
                    if (pair.Value.TryGetValue("halftone", out value))
                    {
                        OverrideGraphicSettings settings = template.GetFilterOverrides(id);
                        settings.SetHalftone(value);
                        template.SetFilterOverrides(id, settings);
                    }
                }
                catch (Exception error)
                {
                    report.Refused["filter:" + pair.Key] = error.Message;
                }
            }
            if (changes.Range.Count > 0)
            {
                try
                {
                    var plan = (ViewPlan)template;
                    PlanViewRange range = plan.GetViewRange();
                    foreach (var pair in changes.Range)
                    {
                        var plane = (PlanViewPlane)Enum.Parse(typeof(PlanViewPlane), pair.Key);
                        if (pair.Value.Key != null)
                        {
                            string key = pair.Value.Key;
                            ElementId levelId;
                            if (key.StartsWith("id:", StringComparison.Ordinal)) levelId = ShtmModel.NewId(long.Parse(key.Substring(3), CultureInfo.InvariantCulture));
                            else if (key == "Current") levelId = PlanViewRange.Current;
                            else if (key == "LevelAbove") levelId = PlanViewRange.LevelAbove;
                            else if (key == "LevelBelow") levelId = PlanViewRange.LevelBelow;
                            else levelId = PlanViewRange.Unlimited;
                            range.SetLevelId(plane, levelId);
                        }
                        if (pair.Value.Value != null) range.SetOffset(plane, pair.Value.Value.Value);
                    }
                    plan.SetViewRange(range);
                }
                catch (Exception error)
                {
                    report.Refused["range"] = error.Message;
                }
            }
        }

        public string GetName()
        {
            return "RevoBIM Sheet Manager - view templates";
        }
    }
}
