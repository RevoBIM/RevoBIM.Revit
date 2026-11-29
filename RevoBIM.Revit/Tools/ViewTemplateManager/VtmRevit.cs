using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;

namespace RevoBIM.Tools.ViewTemplateManager
{
    /// <summary>
    /// View Template Manager: the Revit side (port of the read and write half of vtm_core.py). One pass over the
    /// document builds the table; Apply writes every staged edit in one transaction and proves each by reading it back;
    /// Delete removes templates in one transaction. Workshared models borrow the templates first.
    /// </summary>
    public static class VtmRevit
    {
        /// <summary>BuiltInParameter name to the enum shown as a dropdown.</summary>
        private static readonly KeyValuePair<string, Type>[] ChoiceEnums =
        {
            new KeyValuePair<string, Type>("VIEW_DETAIL_LEVEL", typeof(ViewDetailLevel)),
            new KeyValuePair<string, Type>("VIEW_DISCIPLINE", typeof(ViewDiscipline)),
            new KeyValuePair<string, Type>("MODEL_GRAPHICS_STYLE", typeof(DisplayStyle)),
            new KeyValuePair<string, Type>("VIEW_PARTS_VISIBILITY", typeof(PartsVisibility)),
        };

        /// <summary>BuiltInParameter name to element class, so an ElementId cell has a dropdown even when every template holds None.</summary>
        private static readonly KeyValuePair<string, Type>[] ElementClasses =
        {
            new KeyValuePair<string, Type>("VIEW_PHASE_FILTER", typeof(PhaseFilter)),
            new KeyValuePair<string, Type>("VIEW_PHASE", typeof(Phase)),
        };

        /// <summary>Columns shown the first time the window opens, in this order.</summary>
        private static readonly string[] CoreBipNames =
        {
            "VIEW_SCALE", "VIEW_DETAIL_LEVEL", "VIEW_DISCIPLINE", "MODEL_GRAPHICS_STYLE", "VIEW_PARTS_VISIBILITY",
            "VIEWER_CROP_REGION", "VIEWER_CROP_REGION_VISIBLE", "VIEWER_ANNOTATION_CROP_ACTIVE", "VIEW_PHASE_FILTER", "VIEW_PHASE",
        };

        public static string Key(ElementId id)
        {
            return id == null ? "0" : id.Value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The key of a BuiltInParameter by name, or null where the release lacks it.</summary>
        public static string BipKey(string name)
        {
            BuiltInParameter bip;
            if (!Enum.TryParse(name, false, out bip)) return null;
            return ((long)(int)bip).ToString(CultureInfo.InvariantCulture);
        }

        public static string ElemName(Element element)
        {
            if (element == null) return "";
            try
            {
                return element.Name ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>Rename an element; neither route reliably raises, so the name is read back.</summary>
        public static bool SetElemName(Element element, string newName)
        {
            try
            {
                element.Name = newName;
            }
            catch (Exception)
            {
            }
            return ElemName(element) == newName;
        }

        private static Dictionary<string, List<Option>> ChoiceMap()
        {
            var outMap = new Dictionary<string, List<Option>>();
            foreach (KeyValuePair<string, Type> entry in ChoiceEnums)
            {
                string key = BipKey(entry.Key);
                if (key == null) continue;
                var options = new List<Option>();
                try
                {
                    foreach (object value in Enum.GetValues(entry.Value))
                    {
                        long number;
                        try
                        {
                            number = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        string label = VtmCore.Pretty(value.ToString());
                        string low = label.ToLowerInvariant();
                        if (low == "undefined" || low == "invalid") continue;
                        options.Add(new Option(number, label));
                    }
                }
                catch (Exception)
                {
                    options.Clear();
                }
                if (options.Count > 0) outMap[key] = options;
            }
            return outMap;
        }

        private static string ParamKey(Parameter param)
        {
            try
            {
                return Key(param.Id);
            }
            catch (Exception)
            {
            }
            return null;
        }

        private static string ParamGroup(Parameter param)
        {
            try
            {
                return LabelUtils.GetLabelForGroup(param.Definition.GetGroupTypeId()) ?? "";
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

        private static string BipLabel(string key)
        {
            try
            {
                int number = int.Parse(key, CultureInfo.InvariantCulture);
                if (Enum.IsDefined(typeof(BuiltInParameter), number))
                {
                    var bip = (BuiltInParameter)number;
                    string label = null;
                    try
                    {
                        label = LabelUtils.GetLabelFor(bip);
                    }
                    catch (Exception)
                    {
                    }
                    if (!string.IsNullOrEmpty(label)) return label;
                    return VtmCore.Pretty(bip.ToString());
                }
            }
            catch (Exception)
            {
            }
            return "Parameter " + key;
        }

        private static string ValueString(Parameter param, string fallback)
        {
            try
            {
                string text = param.AsValueString();
                if (!string.IsNullOrEmpty(text)) return text;
            }
            catch (Exception)
            {
            }
            return fallback ?? "";
        }

        /// <summary>Everything the window needs, in one pass over the document.</summary>
        public static VtmModel ReadModel(Document doc)
        {
            var model = new VtmModel();
            Dictionary<string, List<Option>> choices = ChoiceMap();
            var elementClasses = new Dictionary<string, Type>();
            foreach (KeyValuePair<string, Type> entry in ElementClasses)
            {
                string key = BipKey(entry.Key);
                if (key != null) elementClasses[key] = entry.Value;
            }

            List<View> views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().ToList();
            foreach (View view in views) model.KnownIds.Add(view.Id.Value);

            var templates = new List<View>();
            var usage = new Dictionary<long, int>();
            var usageNames = new Dictionary<long, List<string>>();
            foreach (View view in views)
            {
                try
                {
                    if (view.IsTemplate)
                    {
                        templates.Add(view);
                        continue;
                    }
                }
                catch (Exception)
                {
                    continue;
                }
                long key;
                try
                {
                    key = view.ViewTemplateId.Value;
                }
                catch (Exception)
                {
                    continue;
                }
                if (key > 0)
                {
                    int n;
                    usage.TryGetValue(key, out n);
                    usage[key] = n + 1;
                    List<string> names;
                    if (!usageNames.TryGetValue(key, out names)) usageNames[key] = names = new List<string>();
                    if (names.Count < 40) names.Add(ElemName(view));
                }
            }

            var defaults = new Dictionary<long, int>();
            try
            {
                foreach (ViewFamilyType vft in new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>())
                {
                    model.KnownIds.Add(vft.Id.Value);
                    long key;
                    try
                    {
                        key = vft.DefaultTemplateId.Value;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    if (key > 0)
                    {
                        int n;
                        defaults.TryGetValue(key, out n);
                        defaults[key] = n + 1;
                    }
                }
            }
            catch (Exception)
            {
                model.Warnings.Add("Default templates on view types could not be read.");
            }

            var elementSeenClasses = new Dictionary<string, HashSet<Type>>();
            ReadSpecialLevels(model);

            foreach (View view in templates)
            {
                var row = new TemplateRow(view, ElemName(view));
                int n;
                usage.TryGetValue(row.IdValue, out n);
                row.UsedViews = n;
                defaults.TryGetValue(row.IdValue, out n);
                row.UsedDefaults = n;
                List<string> names;
                row.UsedNames = usageNames.TryGetValue(row.IdValue, out names) ? names : new List<string>();
                try
                {
                    row.ViewType = VtmCore.Pretty(view.ViewType.ToString());
                }
                catch (Exception)
                {
                    row.ViewType = "";
                }

                // which parameters this template can and does control
                ICollection<ElementId> controllable;
                ICollection<ElementId> nonControlled;
                try
                {
                    controllable = view.GetTemplateParameterIds();
                }
                catch (Exception)
                {
                    controllable = new List<ElementId>();
                }
                try
                {
                    nonControlled = view.GetNonControlledTemplateParameterIds();
                }
                catch (Exception)
                {
                    nonControlled = new List<ElementId>();
                }
                var nonControlledKeys = new HashSet<string>(nonControlled.Select(Key));
                foreach (ElementId pid in controllable)
                {
                    string key = Key(pid);
                    row.Controllable.Add(key);
                    if (!nonControlledKeys.Contains(key)) row.Controlled.Add(key);
                    ColumnDef column;
                    if (!model.Columns.TryGetValue(key, out column))
                    {
                        column = new ColumnDef(key, BipLabel(key)) { Kind = VtmCore.KindFlagOnly };
                        model.Columns[key] = column;
                    }
                    column.Controllable += 1;
                }

                // the parameters themselves
                foreach (Parameter param in view.Parameters)
                {
                    string key = ParamKey(param);
                    if (key == null) continue;
                    string label;
                    try
                    {
                        label = param.Definition.Name;
                    }
                    catch (Exception)
                    {
                        label = BipLabel(key);
                    }
                    ColumnDef column;
                    if (!model.Columns.TryGetValue(key, out column))
                    {
                        column = new ColumnDef(key, label);
                        model.Columns[key] = column;
                    }
                    else if (column.Kind == VtmCore.KindFlagOnly) column.Label = label;
                    column.Seen += 1;
                    if (string.IsNullOrEmpty(column.Group)) column.Group = ParamGroup(param);

                    var cell = new Cell();
                    StorageType storage = StorageType.None;
                    try
                    {
                        storage = param.StorageType;
                    }
                    catch (Exception)
                    {
                    }
                    bool readOnly = true;
                    try
                    {
                        readOnly = param.IsReadOnly;
                    }
                    catch (Exception)
                    {
                    }

                    if (storage == StorageType.String)
                    {
                        cell.Kind = VtmCore.KindText;
                        try
                        {
                            cell.Str = param.AsString();
                        }
                        catch (Exception)
                        {
                            cell.Str = null;
                        }
                        cell.Text = cell.Str ?? "";
                    }
                    else if (storage == StorageType.Integer)
                    {
                        try
                        {
                            cell.Num = param.AsInteger();
                        }
                        catch (Exception)
                        {
                            cell.Num = null;
                        }
                        string fallback = cell.Num == null ? "" : cell.Num.Value.ToString(CultureInfo.InvariantCulture);
                        List<Option> options;
                        if (choices.TryGetValue(key, out options))
                        {
                            cell.Kind = VtmCore.KindChoice;
                            column.Options = options;
                            cell.Text = column.OptionLabel(cell.Num) ?? ValueString(param, fallback);
                        }
                        else if (IsYesNo(param))
                        {
                            cell.Kind = VtmCore.KindYesNo;
                            column.Options = new List<Option> { new Option(1, "Yes"), new Option(0, "No") };
                            cell.Text = cell.Num != null && cell.Num.Value != 0 ? "Yes" : "No";
                        }
                        else
                        {
                            cell.Kind = VtmCore.KindInt;
                            cell.Text = ValueString(param, fallback);
                        }
                    }
                    else if (storage == StorageType.Double)
                    {
                        cell.Kind = VtmCore.KindDouble;
                        try
                        {
                            cell.Dbl = param.AsDouble();
                        }
                        catch (Exception)
                        {
                            cell.Dbl = null;
                        }
                        cell.Text = ValueString(param, cell.Dbl == null ? "" : cell.Dbl.Value.ToString(CultureInfo.InvariantCulture));
                    }
                    else if (storage == StorageType.ElementId)
                    {
                        cell.Kind = VtmCore.KindElement;
                        ElementId target = null;
                        try
                        {
                            target = param.AsElementId();
                        }
                        catch (Exception)
                        {
                        }
                        long value = target == null ? 0 : target.Value;
                        cell.Num = value;
                        if (value > 0)
                        {
                            column.ElementIds[value] = target;
                            Element element = doc.GetElement(target);
                            string name = ElemName(element);
                            cell.Text = name.Length > 0 ? name : value.ToString(CultureInfo.InvariantCulture);
                            if (element != null)
                            {
                                HashSet<Type> seen;
                                if (!elementSeenClasses.TryGetValue(key, out seen)) elementSeenClasses[key] = seen = new HashSet<Type>();
                                seen.Add(element.GetType());
                            }
                        }
                        else cell.Text = "(None)";
                    }
                    else
                    {
                        cell.Kind = VtmCore.KindReadOnly;
                        cell.Text = "";
                    }

                    if (readOnly)
                    {
                        cell.Editable = false;
                        if (column.Kind == VtmCore.KindFlagOnly || column.Kind == VtmCore.KindReadOnly) column.Kind = VtmCore.KindReadOnly;
                    }
                    else
                    {
                        cell.Editable = cell.Kind != VtmCore.KindReadOnly;
                        if (cell.Editable) column.Kind = cell.Kind;
                    }
                    row.Cells[key] = cell;
                }

                row.ViewRange = ReadViewRange(view, model, doc);
                model.Rows.Add(row);
            }

            AddViewRangeColumn(model);

            // dropdowns for the ElementId columns
            var elementCache = new Dictionary<Type, List<KeyValuePair<Option, ElementId>>>();
            foreach (KeyValuePair<string, ColumnDef> entry in model.Columns)
            {
                ColumnDef column = entry.Value;
                if (column.Kind != VtmCore.KindElement) continue;
                HashSet<Type> classes;
                classes = elementSeenClasses.TryGetValue(entry.Key, out classes) ? new HashSet<Type>(classes) : new HashSet<Type>();
                Type seeded;
                if (elementClasses.TryGetValue(entry.Key, out seeded)) classes.Add(seeded);
                var options = new List<Option> { new Option(0, "(None)") };
                foreach (Type cls in classes)
                {
                    List<KeyValuePair<Option, ElementId>> cached;
                    if (!elementCache.TryGetValue(cls, out cached))
                    {
                        cached = new List<KeyValuePair<Option, ElementId>>();
                        try
                        {
                            foreach (Element element in new FilteredElementCollector(doc).OfClass(cls))
                                cached.Add(new KeyValuePair<Option, ElementId>(new Option(element.Id.Value, ElemName(element)), element.Id));
                        }
                        catch (Exception)
                        {
                            cached.Clear();
                        }
                        elementCache[cls] = cached;
                    }
                    foreach (KeyValuePair<Option, ElementId> pair in cached)
                    {
                        options.Add(pair.Key);
                        column.ElementIds[pair.Key.Value] = pair.Value;
                    }
                }
                var seenValues = new HashSet<long>();
                var unique = new List<Option>();
                foreach (Option o in options)
                {
                    if (!seenValues.Add(o.Value)) continue;
                    unique.Add(o);
                }
                column.Options = unique;
                if (unique.Count < 2) column.Kind = VtmCore.KindReadOnly;
            }

            // ordering: the core parameters first, then everything else by name
            var coreKeys = new List<string>();
            foreach (string name in CoreBipNames)
            {
                string key = BipKey(name);
                if (key != null && model.Columns.ContainsKey(key) && !coreKeys.Contains(key))
                {
                    coreKeys.Add(key);
                    model.Columns[key].Core = true;
                }
            }
            List<string> rest = model.Columns.Keys.Where(k => !coreKeys.Contains(k))
                .OrderBy(k => (model.Columns[k].Label ?? "").ToLowerInvariant(), StringComparer.Ordinal).ToList();
            model.Order = VtmCore.FixedKeys.Concat(coreKeys).Concat(rest).ToList();

            var fixedLabels = new Dictionary<string, string>
            {
                { VtmCore.KeyName, "Template Name" }, { VtmCore.KeyType, "View Type" }, { VtmCore.KeyUsed, "Used" }, { VtmCore.KeyDefault, "Default" },
            };
            var fixedWidths = new Dictionary<string, double>
            {
                { VtmCore.KeyName, 260 }, { VtmCore.KeyType, 130 }, { VtmCore.KeyUsed, 58 }, { VtmCore.KeyDefault, 62 },
            };
            foreach (string key in VtmCore.FixedKeys)
            {
                model.Columns[key] = new ColumnDef(key, fixedLabels[key])
                {
                    Core = true,
                    Kind = key == VtmCore.KeyName ? VtmCore.KindText : VtmCore.KindReadOnly,
                    Width = fixedWidths[key],
                    Group = "Identity",
                };
            }

            model.ViewTypes = model.Rows.Where(r => r.ViewType.Length > 0).Select(r => r.ViewType).Distinct()
                .OrderBy(t => t, StringComparer.Ordinal).ToList();
            List<TemplateRow> sorted = model.Rows.OrderBy(r => r.ViewType.ToLowerInvariant(), StringComparer.Ordinal)
                .ThenBy(r => r.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
            model.Rows.Clear();
            model.Rows.AddRange(sorted);
            return model;
        }

        /// <summary>The PlanViewRange ids for Associated Level, Level Above, Level Below and Unlimited, read from the API.</summary>
        private static void ReadSpecialLevels(VtmModel model)
        {
            foreach (string[] pair in VtmCore.SpecialLevels)
            {
                ElementId id = null;
                try
                {
                    switch (pair[0])
                    {
                        case "Current":
                            id = PlanViewRange.Current;
                            break;
                        case "LevelAbove":
                            id = PlanViewRange.LevelAbove;
                            break;
                        case "LevelBelow":
                            id = PlanViewRange.LevelBelow;
                            break;
                        case "Unlimited":
                            id = PlanViewRange.Unlimited;
                            break;
                    }
                }
                catch (Exception)
                {
                    id = null;
                }
                if (id == null) continue;
                long value = id.Value;
                model.LevelIds[value] = id;
                model.LevelLabels[value] = pair[1];
                model.LevelSpecial[value] = pair[0];
            }
        }

        /// <summary>
        /// {plane: (level, offset ft)}, or null for a template that is not a plan. Ceiling plans look upward - their depth
        /// sits above the cut and Revit's dialog has no Bottom - so they are left to Revit.
        /// </summary>
        public static ViewRangeData ReadViewRange(View view, VtmModel model, Document doc)
        {
            var plan = view as ViewPlan;
            if (plan == null) return null;
            try
            {
                if (view.ViewType == ViewType.CeilingPlan) return null;
            }
            catch (Exception)
            {
            }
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
            var outRange = new ViewRangeData();
            foreach (PlaneDef plane in VtmCore.Planes)
            {
                ElementId levelId;
                double offset;
                try
                {
                    levelId = range.GetLevelId(plane.Plane);
                    offset = range.GetOffset(plane.Plane);
                }
                catch (Exception)
                {
                    return null;
                }
                long value = levelId.Value;
                if (!model.LevelIds.ContainsKey(value)) model.LevelIds[value] = levelId;
                if (!model.LevelLabels.ContainsKey(value))
                {
                    Element element = value > 0 ? doc.GetElement(levelId) : null;
                    string name = ElemName(element);
                    model.LevelLabels[value] = name.Length > 0 ? name : "Level " + value.ToString(CultureInfo.InvariantCulture);
                }
                outRange[plane.Key] = new PlaneValue(value, offset);
            }
            return outRange;
        }

        /// <summary>A View Range column when any template is a plan. Its include tick is the PLAN_VIEW_RANGE parameter's.</summary>
        private static void AddViewRangeColumn(VtmModel model)
        {
            List<TemplateRow> plans = model.Rows.Where(r => r.ViewRange != null).ToList();
            if (plans.Count == 0) return;
            string flag = BipKey("PLAN_VIEW_RANGE");
            if (flag == null || !plans.Any(r => r.Controllable.Contains(flag)))
            {
                // fall back to whatever the templates call "View Range"
                foreach (KeyValuePair<string, ColumnDef> entry in model.Columns)
                {
                    if ((entry.Value.Label ?? "").Trim().ToLowerInvariant() == "view range")
                    {
                        flag = entry.Key;
                        break;
                    }
                }
            }
            model.Columns[VtmCore.KeyViewRange] = new ColumnDef(VtmCore.KeyViewRange, "View Range")
            {
                Kind = VtmCore.KindViewRange,
                Group = "Extents",
                Width = 300,
                Seen = plans.Count,
            };
            if (flag != null)
            {
                model.FlagKeys[VtmCore.KeyViewRange] = flag;
                // its own column holds no value - in Values it would be a second, empty "View Range"
                ColumnDef flagColumn;
                if (model.Columns.TryGetValue(flag, out flagColumn)) flagColumn.Kind = VtmCore.KindFlagOnly;
            }
            foreach (TemplateRow row in plans)
            {
                row.Cells[VtmCore.KeyViewRange] = new Cell
                {
                    Kind = VtmCore.KindViewRange,
                    Text = VtmCore.ViewRangeText(row.ViewRange, model.LevelLabels, model.LevelSpecial),
                    Editable = true,
                };
            }
        }

        /// <summary>Write a staged view range and read it back.</summary>
        private static bool WriteViewRange(View view, ViewRangeData staged, VtmModel model, out string message)
        {
            message = "";
            var plan = view as ViewPlan;
            if (plan == null)
            {
                message = "not a plan template.";
                return false;
            }
            try
            {
                PlanViewRange range = plan.GetViewRange();
                foreach (PlaneDef plane in VtmCore.Planes)
                {
                    PlaneValue pv;
                    if (!staged.TryGetValue(plane.Key, out pv)) continue;
                    ElementId levelId;
                    if (!model.LevelIds.TryGetValue(pv.Level, out levelId))
                    {
                        message = plane.Label + ": that level is no longer in the model - refresh.";
                        return false;
                    }
                    range.SetLevelId(plane.Plane, levelId);
                    range.SetOffset(plane.Plane, pv.Offset);
                }
                plan.SetViewRange(range);
            }
            catch (Exception err)
            {
                message = err.Message;
                return false;
            }
            ViewRangeData back = ReadViewRange(view, model, view.Document);
            if (back == null)
            {
                message = "Revit did not keep the view range.";
                return false;
            }
            var compare = new ViewRangeData();
            foreach (string key in staged.Keys)
            {
                PlaneValue pv;
                if (!back.TryGetValue(key, out pv))
                {
                    message = "Revit did not keep the view range.";
                    return false;
                }
                compare[key] = pv;
            }
            if (!VtmCore.SameViewRange(compare, staged, model.LevelSpecial))
            {
                message = "Revit did not keep the view range.";
                return false;
            }
            return true;
        }

        // ------------------------------------------------------------------ writing

        private sealed class WarningSwallower : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                try
                {
                    accessor.DeleteAllWarnings();
                }
                catch (Exception)
                {
                }
                return FailureProcessingResult.Continue;
            }
        }

        private static Dictionary<string, Parameter> ParamsByKey(View view)
        {
            var outMap = new Dictionary<string, Parameter>();
            foreach (Parameter param in view.Parameters)
            {
                string key = ParamKey(param);
                if (key != null) outMap[key] = param;
            }
            return outMap;
        }

        /// <summary>Check the templates out of central before writing. Returns the rows held; problems name the ones that are not.</summary>
        public static List<TemplateRow> Borrow(Document doc, List<TemplateRow> rows, List<string> problems)
        {
            bool workshared = false;
            try
            {
                workshared = doc.IsWorkshared;
            }
            catch (Exception)
            {
            }
            if (!workshared || rows.Count == 0) return new List<TemplateRow>(rows);
            var ids = rows.Select(r => r.Id).ToList();
            HashSet<long> heldValues;
            try
            {
                ICollection<ElementId> held = WorksharingUtils.CheckoutElements(doc, ids);
                heldValues = new HashSet<long>(held.Select(i => i.Value));
            }
            catch (Exception err)
            {
                problems.Add("Nothing was written - the templates could not be borrowed from central: " + err.Message);
                return new List<TemplateRow>();
            }
            var kept = new List<TemplateRow>();
            foreach (TemplateRow row in rows)
            {
                if (heldValues.Contains(row.IdValue))
                {
                    kept.Add(row);
                    continue;
                }
                string owner = "";
                try
                {
                    owner = WorksharingUtils.GetWorksharingTooltipInfo(doc, row.Id).Owner;
                }
                catch (Exception)
                {
                }
                problems.Add(row.Name + ": in use by " + (string.IsNullOrEmpty(owner) ? "another user" : owner) + " - not changed.");
            }
            return kept;
        }

        private static void Quiet(Transaction transaction, bool clearAfterRollback)
        {
            try
            {
                FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(new WarningSwallower());
                if (clearAfterRollback) options.SetClearAfterRollback(true);
                transaction.SetFailureHandlingOptions(options);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Write every staged edit in one transaction. Returns how many changes were written; problems collects the rest.</summary>
        public static int ApplyEdits(Document doc, VtmModel model, List<string> problems, Action<string> log)
        {
            int changed = 0;
            List<TemplateRow> rows = model.Rows.Where(r => r.Edits.Count > 0 || r.FlagEdits.Count > 0).ToList();
            if (rows.Count == 0) return 0;
            rows = Borrow(doc, rows, problems);
            if (rows.Count == 0) return 0;

            // a rename clashing with an existing view name is refused before the write
            var existing = new Dictionary<string, long>();
            foreach (TemplateRow row in model.Rows) existing[row.Name.ToLowerInvariant()] = row.IdValue;

            using (var transaction = new Transaction(doc, "RevoBIM: edit view templates"))
            {
                transaction.Start();
                Quiet(transaction, true);
                try
                {
                    foreach (TemplateRow row in rows)
                    {
                        Dictionary<string, Parameter> parameters = ParamsByKey(row.View);

                        // 1. the name
                        object staged;
                        if (row.Edits.TryGetValue(VtmCore.KeyName, out staged))
                        {
                            string newName = (string)staged;
                            long clash;
                            if (existing.TryGetValue(newName.ToLowerInvariant(), out clash) && clash != row.IdValue)
                                problems.Add(row.Name + ": another view is already called '" + newName + "'.");
                            else if (SetElemName(row.View, newName))
                            {
                                existing.Remove(row.Name.ToLowerInvariant());
                                existing[newName.ToLowerInvariant()] = row.IdValue;
                                log("apply: renamed '" + row.Name + "' to '" + newName + "'");
                                row.Name = newName;
                                changed++;
                            }
                            else problems.Add(row.Name + ": Revit would not take the name '" + newName + "'.");
                        }

                        // 2. parameter values
                        foreach (KeyValuePair<string, object> edit in row.Edits.ToList())
                        {
                            string key = edit.Key;
                            if (key == VtmCore.KeyName) continue;
                            if (key == VtmCore.KeyViewRange)
                            {
                                string vrMessage;
                                if (WriteViewRange(row.View, (ViewRangeData)edit.Value, model, out vrMessage))
                                {
                                    changed++;
                                    log("apply: " + row.Name + " view range -> " + VtmCore.ViewRangeText((ViewRangeData)edit.Value, model.LevelLabels, model.LevelSpecial));
                                    if (VtmCore.IncludeState(row, VtmCore.IncludeKey(model, key)) == false)
                                        problems.Add(row.Name + ": the view range was written, but the template does not include it, so no view will pick it up.");
                                }
                                else problems.Add(row.Name + ": view range - " + vrMessage);
                                continue;
                            }
                            ColumnDef column;
                            model.Columns.TryGetValue(key, out column);
                            string label = column != null ? column.Label : key;
                            Parameter param;
                            if (!parameters.TryGetValue(key, out param))
                            {
                                problems.Add(row.Name + ": '" + label + "' is not on this template.");
                                continue;
                            }
                            string message;
                            if (WriteParam(param, column, edit.Value, out message))
                            {
                                changed++;
                                log("apply: " + row.Name + " '" + label + "' -> " + Convert.ToString(edit.Value, CultureInfo.InvariantCulture));
                                if (row.Controllable.Contains(key) && !row.Controlled.Contains(key) && !row.FlagEdits.ContainsKey(key))
                                    problems.Add(row.Name + ": '" + label + "' was written, but the template does not control it, so no view will pick it up.");
                            }
                            else
                            {
                                problems.Add(row.Name + ": '" + label + "' - " + message);
                                log("apply: " + row.Name + " '" + label + "' FAILED - " + message);
                            }
                        }

                        // 3. the controlled / not-controlled flags
                        if (row.FlagEdits.Count > 0)
                        {
                            var wantedOff = new HashSet<string>();
                            foreach (string key in row.Controllable)
                            {
                                bool state;
                                if (!row.FlagEdits.TryGetValue(key, out state)) state = row.Controlled.Contains(key);
                                if (!state) wantedOff.Add(key);
                            }
                            var lookup = new Dictionary<string, ElementId>();
                            try
                            {
                                foreach (ElementId pid in row.View.GetTemplateParameterIds()) lookup[Key(pid)] = pid;
                            }
                            catch (Exception)
                            {
                                lookup.Clear();
                            }
                            var ids = new List<ElementId>();
                            foreach (string key in wantedOff)
                            {
                                ElementId pid;
                                if (lookup.TryGetValue(key, out pid)) ids.Add(pid);
                            }
                            try
                            {
                                row.View.SetNonControlledTemplateParameterIds(ids);
                                changed += row.FlagEdits.Count;
                                log("apply: " + row.Name + " include ticks: " + row.FlagEdits.Count + " changed, " + ids.Count + " now not included");
                                row.Controlled = new HashSet<string>(row.Controllable.Where(k => !wantedOff.Contains(k)));
                            }
                            catch (Exception err)
                            {
                                problems.Add(row.Name + ": the include tick boxes would not save - " + err.Message);
                            }
                        }
                    }

                    TransactionStatus status = transaction.Commit();
                    log("apply: commit " + status);
                    if (status != TransactionStatus.Committed)
                    {
                        problems.Add("Revit rolled the whole change back (" + status + "). Nothing was written.");
                        return 0;
                    }
                }
                catch (Exception err)
                {
                    try
                    {
                        if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    problems.Add("Nothing was written - " + err.Message);
                    log("apply: rolled back - " + err);
                    return 0;
                }
            }

            foreach (TemplateRow row in rows) row.ClearEdits();
            return changed;
        }

        private static bool WriteParam(Parameter param, ColumnDef column, object value, out string message)
        {
            message = "";
            try
            {
                if (param.IsReadOnly)
                {
                    message = "read only on this template.";
                    return false;
                }
            }
            catch (Exception)
            {
            }
            string kind = column != null ? column.Kind : VtmCore.KindText;
            bool accepted;
            object expected;
            try
            {
                if (kind == VtmCore.KindText)
                {
                    string text = value as string ?? "";
                    accepted = param.Set(text);
                    expected = text;
                }
                else if (kind == VtmCore.KindYesNo || kind == VtmCore.KindChoice || kind == VtmCore.KindInt)
                {
                    int number = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                    accepted = param.Set(number);
                    expected = (long)number;
                }
                else if (kind == VtmCore.KindDouble)
                {
                    // A unit value goes in as text, read in project units. Proved by the number changing.
                    string text = Convert.ToString(value, CultureInfo.InvariantCulture);
                    double before = param.AsDouble();
                    if (!param.SetValueString(text))
                    {
                        message = "'" + text + "' is not a value Revit accepts here.";
                        return false;
                    }
                    if (param.AsDouble() == before)
                    {
                        message = "Revit read '" + text + "' as the value it already had.";
                        return false;
                    }
                    return true;
                }
                else if (kind == VtmCore.KindElement)
                {
                    long number = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                    expected = number;
                    if (number <= 0) accepted = param.Set(ElementId.InvalidElementId);
                    else
                    {
                        ElementId target;
                        if (column == null || !column.ElementIds.TryGetValue(number, out target))
                        {
                            message = "that element is no longer in the model - refresh.";
                            return false;
                        }
                        accepted = param.Set(target);
                    }
                }
                else
                {
                    message = "this parameter cannot be edited from here.";
                    return false;
                }
            }
            catch (Exception err)
            {
                message = err.Message;
                return false;
            }
            // Revit does not reliably raise when a write does not take: believe the value read back.
            if (!accepted || !ReadsBack(param, kind, expected))
            {
                message = "Revit did not keep the value.";
                return false;
            }
            return true;
        }

        private static bool ReadsBack(Parameter param, string kind, object expected)
        {
            try
            {
                if (kind == VtmCore.KindText) return (param.AsString() ?? "") == ((string)expected ?? "");
                if (kind == VtmCore.KindYesNo || kind == VtmCore.KindChoice || kind == VtmCore.KindInt) return param.AsInteger() == (long)expected;
                if (kind == VtmCore.KindElement)
                {
                    long got = param.AsElementId().Value;
                    long want = (long)expected;
                    return got == want || (want <= 0 && got <= 0);
                }
            }
            catch (Exception)
            {
                return false;
            }
            return true;
        }

        /// <summary>Delete the given rows in one transaction. Returns the count deleted.</summary>
        public static int DeleteTemplates(Document doc, List<TemplateRow> rows, List<string> problems, Action<string> log)
        {
            int deleted = 0;
            if (rows == null || rows.Count == 0) return 0;
            rows = Borrow(doc, rows, problems);
            if (rows.Count == 0) return 0;
            using (var transaction = new Transaction(doc, "RevoBIM: delete view templates"))
            {
                transaction.Start();
                Quiet(transaction, false);
                try
                {
                    foreach (TemplateRow row in rows)
                    {
                        try
                        {
                            doc.Delete(row.Id);
                            deleted++;
                            log("delete: " + row.Name + " (" + row.IdValue + ")");
                        }
                        catch (Exception err)
                        {
                            problems.Add(row.Name + " could not be deleted - " + err.Message);
                        }
                    }
                    TransactionStatus status = transaction.Commit();
                    log("delete: commit " + status);
                    if (status != TransactionStatus.Committed)
                    {
                        problems.Add("Revit rolled the delete back (" + status + "). Nothing was deleted.");
                        return 0;
                    }
                }
                catch (Exception err)
                {
                    try
                    {
                        if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    problems.Clear();
                    problems.Add("Nothing was deleted - " + err.Message);
                    return 0;
                }
            }
            return deleted;
        }

        /// <summary>
        /// Whether a DocumentChanged touched anything this table shows: a view or view type added or changed, or an element
        /// it knows deleted. Asked of the event with a class filter - the model itself is not read.
        /// </summary>
        public static bool ModelChangeMatters(DocumentChangedEventArgs args, VtmModel model)
        {
            try
            {
                var filter = new LogicalOrFilter(new ElementClassFilter(typeof(View)), new ElementClassFilter(typeof(ViewFamilyType)));
                if (args.GetAddedElementIds(filter).Count > 0) return true;
                if (args.GetModifiedElementIds(filter).Count > 0) return true;
                if (model == null) return false;
                foreach (ElementId id in args.GetDeletedElementIds())
                    if (model.KnownIds.Contains(id.Value)) return true;
                return false;
            }
            catch (Exception)
            {
                return true;
            }
        }
    }
}
