using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.DataLink
{
    /// <summary>One column of a schedule being edited: a field it has (Field = its place among the visible fields), or a
    /// parameter to add (New).</summary>
    public sealed class DlEditCol
    {
        public int Field = -1;
        public SchedulableField New;
        public string Name = "";
        /// <summary>For a parameter to add: Instance, Type, Count...</summary>
        public string Kind = "";
        public bool Removed;
    }

    /// <summary>A parameter that can be added to a schedule.</summary>
    public sealed class DlFieldChoice
    {
        public SchedulableField Field;
        public string Name = "";
        public string Kind = "";
    }

    /// <summary>A field of the schedule (visible or hidden), for the filter and sorting lists.</summary>
    public sealed class DlFieldRef
    {
        public ScheduleFieldId Id;
        public string Name = "";
        public bool Hidden;
    }

    /// <summary>One filter of a schedule. Original is the filter it was read from: kept as it is while the row is unchanged.</summary>
    public sealed class DlFilterRow
    {
        public ScheduleFilter Original;
        public string OriginalKey = "";
        public ScheduleFieldId Field;
        /// <summary>The ScheduleFilterType's name.</summary>
        public string Op = "Equal";
        public string Value = "";
    }

    /// <summary>One sorting / grouping level of a schedule.</summary>
    public sealed class DlSortRow
    {
        public ScheduleFieldId Field;
        public bool Descending, Header, Footer, BlankLine;
    }

    /// <summary>A schedule's filters, sorting and grouping.</summary>
    public sealed class DlFilterSort
    {
        public readonly List<DlFilterRow> Filters = new List<DlFilterRow>();
        public readonly List<DlSortRow> Sorts = new List<DlSortRow>();
        public bool Itemized = true, GrandTotal;
    }

    /// <summary>What is staged for one schedule and not yet in Revit: its columns in their new order (some removed, some
    /// added) and, when changed, its filters and sorting.</summary>
    public sealed class DlScheduleEdit
    {
        public readonly List<DlEditCol> Cols = new List<DlEditCol>();
        public DlFilterSort FilterSort;

        public int Added { get { return Cols.Count(c => c.New != null); } }
        public int Removed { get { return Cols.Count(c => c.New == null && c.Removed); } }
        /// <summary>True when the schedule's own columns are no longer in the order they have in Revit.</summary>
        public bool Reordered
        {
            get
            {
                int last = -1;
                foreach (DlEditCol c in Cols)
                {
                    if (c.New != null) continue;
                    if (c.Field < last) return true;
                    last = c.Field;
                }
                return false;
            }
        }
        public bool Dirty { get { return Added > 0 || Removed > 0 || Reordered || FilterSort != null; } }
    }

    /// <summary>
    /// Data Link's schedule editing: the parameters a schedule can take, its filters and sorting, and writing a staged
    /// edit (fields added after the heading they were asked for, fields removed, filters, sorting) in one transaction.
    /// </summary>
    public static class DlSchedule
    {
        /// <summary>The filter rules offered, by ScheduleFilterType name, with the words shown for each.</summary>
        public static readonly KeyValuePair<string, string>[] Operators =
        {
            new KeyValuePair<string, string>("Equal", "equals"),
            new KeyValuePair<string, string>("NotEqual", "does not equal"),
            new KeyValuePair<string, string>("GreaterThan", "is greater than"),
            new KeyValuePair<string, string>("GreaterThanOrEqual", "is greater than or equal to"),
            new KeyValuePair<string, string>("LessThan", "is less than"),
            new KeyValuePair<string, string>("LessThanOrEqual", "is less than or equal to"),
            new KeyValuePair<string, string>("Contains", "contains"),
            new KeyValuePair<string, string>("NotContains", "does not contain"),
            new KeyValuePair<string, string>("BeginsWith", "begins with"),
            new KeyValuePair<string, string>("NotBeginsWith", "does not begin with"),
            new KeyValuePair<string, string>("EndsWith", "ends with"),
            new KeyValuePair<string, string>("NotEndsWith", "does not end with"),
            new KeyValuePair<string, string>("HasParameter", "has the parameter"),
            new KeyValuePair<string, string>("HasValue", "has a value"),
            new KeyValuePair<string, string>("HasNoValue", "has no value"),
        };

        /// <summary>The rules this Revit version knows (HasValue and HasNoValue are newer than the rest).</summary>
        public static List<KeyValuePair<string, string>> KnownOperators()
        {
            var names = new HashSet<string>(Enum.GetNames(typeof(ScheduleFilterType)), StringComparer.Ordinal);
            return Operators.Where(o => names.Contains(o.Key)).ToList();
        }

        public static bool NeedsValue(string op)
        {
            return !(op == "HasParameter" || op == "HasValue" || op == "HasNoValue" || op.IndexOf("GlobalParameter", StringComparison.Ordinal) >= 0);
        }

        private static bool Substring(string op)
        {
            return op.EndsWith("Contains", StringComparison.Ordinal) || op.EndsWith("BeginsWith", StringComparison.Ordinal) || op.EndsWith("EndsWith", StringComparison.Ordinal);
        }

        public static int Fid(ScheduleFieldId id)
        {
            return id.IntegerValue;
        }

        private static List<ScheduleFieldId> Order(ScheduleDefinition d)
        {
            try
            {
                return new List<ScheduleFieldId>(d.GetFieldOrder());
            }
            catch (Exception)
            {
                var order = new List<ScheduleFieldId>();
                for (int i = 0; i < d.GetFieldCount(); i++) order.Add(d.GetFieldId(i));
                return order;
            }
        }

        /// <summary>The ids of the visible fields, in the order (and by the rules) Excel for Revit's schedule reader lists them.</summary>
        public static List<ScheduleFieldId> VisibleFieldIds(ViewSchedule vs)
        {
            var list = new List<ScheduleFieldId>();
            ScheduleDefinition d = vs.Definition;
            foreach (ScheduleFieldId fid in Order(d))
            {
                ScheduleField f;
                try { f = d.GetField(fid); } catch (Exception) { continue; }
                try { if (f.IsHidden) continue; } catch (Exception) { }
                list.Add(fid);
            }
            return list;
        }

        /// <summary>Every field of the schedule, hidden ones too: what a filter or a sorting level can use.</summary>
        public static List<DlFieldRef> AllFields(ViewSchedule vs)
        {
            var list = new List<DlFieldRef>();
            ScheduleDefinition d = vs.Definition;
            foreach (ScheduleFieldId fid in Order(d))
            {
                try
                {
                    ScheduleField f = d.GetField(fid);
                    string heading = f.ColumnHeading;
                    list.Add(new DlFieldRef { Id = fid, Name = !string.IsNullOrEmpty(heading) ? heading : f.GetName(), Hidden = f.IsHidden });
                }
                catch (Exception)
                {
                }
            }
            return list;
        }

        private static string ChoiceKey(ScheduleFieldType type, ElementId paramId)
        {
            return type + "|" + (paramId != null ? paramId.Value.ToString(CultureInfo.InvariantCulture) : "");
        }

        /// <summary>The parameters Revit offers for this schedule (its "Available fields") that it does not have yet.</summary>
        public static List<DlFieldChoice> Choices(Document doc, ViewSchedule vs)
        {
            ScheduleDefinition d = vs.Definition;
            var have = new HashSet<string>();
            foreach (ScheduleFieldId fid in Order(d))
            {
                try
                {
                    ScheduleField f = d.GetField(fid);
                    have.Add(ChoiceKey(f.FieldType, f.ParameterId));
                }
                catch (Exception)
                {
                }
            }
            var list = new List<DlFieldChoice>();
            foreach (SchedulableField sf in d.GetSchedulableFields())
            {
                try
                {
                    if (have.Contains(ChoiceKey(sf.FieldType, sf.ParameterId))) continue;
                    string name = sf.GetName(doc);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    list.Add(new DlFieldChoice { Field = sf, Name = name, Kind = KindOf(sf.FieldType) });
                }
                catch (Exception)
                {
                }
            }
            return list.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Kind, StringComparer.Ordinal).ToList();
        }

        /// <summary>Instance, Type, Count, or the field type's own name in words ("From Room", "Project Information"...).</summary>
        private static string KindOf(ScheduleFieldType type)
        {
            if (type == ScheduleFieldType.Instance) return "Instance";
            if (type == ScheduleFieldType.ElementType) return "Type";
            return Regex.Replace(type.ToString(), "(?<=[a-z])(?=[A-Z])", " ");
        }

        // ----------------------------------------------------------------- filters and sorting

        public static DlFilterSort ReadFilterSort(Document doc, ViewSchedule vs)
        {
            ScheduleDefinition d = vs.Definition;
            var fs = new DlFilterSort();
            foreach (ScheduleFilter f in d.GetFilters())
            {
                var row = new DlFilterRow { Original = f, Field = f.FieldId, Op = f.FilterType.ToString(), Value = ValueText(doc, d, f) };
                row.OriginalKey = Key(row);
                fs.Filters.Add(row);
            }
            foreach (ScheduleSortGroupField s in d.GetSortGroupFields())
                fs.Sorts.Add(new DlSortRow
                {
                    Field = s.FieldId, Descending = s.SortOrder == ScheduleSortOrder.Descending,
                    Header = s.ShowHeader, Footer = s.ShowFooter, BlankLine = s.ShowBlankLine,
                });
            fs.Itemized = d.IsItemized;
            fs.GrandTotal = d.ShowGrandTotal;
            return fs;
        }

        private static string Key(DlFilterRow r)
        {
            return (r.Field != null ? Fid(r.Field).ToString(CultureInfo.InvariantCulture) : "") + "|" + r.Op + "|" + (NeedsValue(r.Op) ? r.Value : "");
        }

        /// <summary>Everything in a filter and sorting set as one text, to tell whether it was changed.</summary>
        public static string Signature(DlFilterSort fs)
        {
            return string.Join(";", fs.Filters.Select(Key)) + "#" +
                   string.Join(";", fs.Sorts.Select(s => Fid(s.Field) + (s.Descending ? "d" : "a") + (s.Header ? "h" : "") + (s.Footer ? "f" : "") + (s.BlankLine ? "b" : ""))) +
                   "#" + (fs.Itemized ? "i" : "") + (fs.GrandTotal ? "g" : "");
        }

        private static ForgeTypeId SpecOf(ScheduleDefinition d, ScheduleFieldId id)
        {
            try { return d.GetField(id).GetSpecTypeId(); } catch (Exception) { return null; }
        }

        private static string ValueText(Document doc, ScheduleDefinition d, ScheduleFilter f)
        {
            try
            {
                if (f.IsStringValue) return f.GetStringValue() ?? "";
                if (f.IsIntegerValue) return f.GetIntegerValue().ToString(CultureInfo.CurrentCulture);
                if (f.IsDoubleValue)
                {
                    double v = f.GetDoubleValue();
                    ForgeTypeId spec = SpecOf(d, f.FieldId);
                    try
                    {
                        if (spec != null && UnitUtils.IsMeasurableSpec(spec)) return UnitFormatUtils.Format(doc.GetUnits(), spec, v, false);
                    }
                    catch (Exception)
                    {
                    }
                    return v.ToString("0.######", CultureInfo.CurrentCulture);
                }
                if (f.IsElementIdValue)
                {
                    Element e = doc.GetElement(f.GetElementIdValue());
                    return e != null ? e.Name : f.GetElementIdValue().Value.ToString(CultureInfo.InvariantCulture);
                }
            }
            catch (Exception)
            {
            }
            return "";
        }

        /// <summary>
        /// The Revit filter for a row. An unchanged row keeps the filter it was read from. A changed one takes the same
        /// kind of value as before when the field is the same, else the kind the field's data calls for: text, a whole
        /// number (or yes / no), a number in the project's units, or an element named (a level, a phase, a type...).
        /// </summary>
        private static ScheduleFilter Build(Document doc, ScheduleDefinition d, DlFilterRow r)
        {
            if (r.Original != null && Key(r) == r.OriginalKey) return r.Original;
            var type = (ScheduleFilterType)Enum.Parse(typeof(ScheduleFilterType), r.Op);
            if (!NeedsValue(r.Op)) return new ScheduleFilter(r.Field, type);
            string text = (r.Value ?? "").Trim();
            if (Substring(r.Op)) return new ScheduleFilter(r.Field, type, text);

            ForgeTypeId spec = SpecOf(d, r.Field);
            string kind = "";
            if (r.Original != null && Fid(r.Original.FieldId) == Fid(r.Field))
                kind = r.Original.IsStringValue ? "s" : r.Original.IsIntegerValue ? "i" : r.Original.IsDoubleValue ? "d" : r.Original.IsElementIdValue ? "e" : "";
            if (kind.Length == 0 && spec != null)
            {
                try
                {
                    if (spec == SpecTypeId.String.Text || spec == SpecTypeId.String.MultilineText) kind = "s";
                    else if (spec == SpecTypeId.Int.Integer || spec == SpecTypeId.Boolean.YesNo) kind = "i";
                    else if (UnitUtils.IsMeasurableSpec(spec)) kind = "d";
                }
                catch (Exception)
                {
                }
            }
            if (kind == "i")
            {
                string low = text.ToLowerInvariant();
                int n;
                if (low == "yes" || low == "true") n = 1;
                else if (low == "no" || low == "false") n = 0;
                else if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out n))
                    throw new InvalidOperationException("\"" + text + "\" is not a whole number (or yes / no)");
                return new ScheduleFilter(r.Field, type, n);
            }
            if (kind == "d")
            {
                double v = 0;
                bool ok = false;
                try { ok = spec != null && UnitFormatUtils.TryParse(doc.GetUnits(), spec, text, out v); } catch (Exception) { v = 0; }
                if (!ok && !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out v) &&
                    !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                    throw new InvalidOperationException("\"" + text + "\" is not a number");
                return new ScheduleFilter(r.Field, type, v);
            }
            if (kind == "e" || kind.Length == 0)
            {
                ElementId id = FindByName(doc, text);
                if (id != null) return new ScheduleFilter(r.Field, type, id);
                if (kind == "e") throw new InvalidOperationException("no level, phase, material or type is named \"" + text + "\"");
            }
            return new ScheduleFilter(r.Field, type, text);
        }

        /// <summary>The element a filter value names: a level, a phase, a material, else a type.</summary>
        private static ElementId FindByName(Document doc, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            foreach (Type t in new[] { typeof(Level), typeof(Phase), typeof(Material) })
                foreach (Element e in new FilteredElementCollector(doc).OfClass(t))
                    if (string.Equals(e.Name, name, StringComparison.CurrentCultureIgnoreCase)) return e.Id;
            foreach (Element e in new FilteredElementCollector(doc).WhereElementIsElementType())
            {
                try
                {
                    if (string.Equals(e.Name, name, StringComparison.CurrentCultureIgnoreCase)) return e.Id;
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        // ----------------------------------------------------------------- apply

        /// <summary>
        /// Writes a staged edit to the schedule in one transaction: the new fields, the filters and sorting, the removals,
        /// then the field order (hidden fields stay behind the visible field they followed). All or nothing: returns
        /// null when it is in, else what stopped it, with the schedule left as it was.
        /// </summary>
        public static string Apply(Document doc, ViewSchedule vs, IList<ScheduleFieldId> visible, DlScheduleEdit edit)
        {
            string stage = "starting";
            using (Transaction t = RevoTransaction.Start(doc, "Data Link: edit schedule " + vs.Name))
            {
                try
                {
                    ScheduleDefinition d = vs.Definition;
                    List<ScheduleFieldId> original = Order(d);
                    var isVisible = new HashSet<int>(visible.Select(Fid));

                    var newIds = new Dictionary<DlEditCol, ScheduleFieldId>();
                    foreach (DlEditCol col in edit.Cols.Where(c => c.New != null))
                    {
                        stage = "adding " + col.Name;
                        newIds[col] = d.AddField(col.New).FieldId;
                    }

                    if (edit.FilterSort != null)
                    {
                        DlFilterSort fs = edit.FilterSort;
                        stage = "clearing the filters";
                        d.ClearFilters();
                        for (int i = 0; i < fs.Filters.Count; i++)
                        {
                            stage = "setting filter " + (i + 1);
                            d.AddFilter(Build(doc, d, fs.Filters[i]));
                        }
                        stage = "setting the sorting";
                        var sorts = new List<ScheduleSortGroupField>();
                        foreach (DlSortRow r in fs.Sorts)
                        {
                            var s = new ScheduleSortGroupField(r.Field, r.Descending ? ScheduleSortOrder.Descending : ScheduleSortOrder.Ascending);
                            s.ShowHeader = r.Header;
                            s.ShowFooter = r.Footer;
                            s.ShowBlankLine = r.BlankLine;
                            sorts.Add(s);
                        }
                        d.SetSortGroupFields(sorts);
                        stage = "setting itemize and grand totals";
                        if (d.IsItemized != fs.Itemized) d.IsItemized = fs.Itemized;
                        if (d.ShowGrandTotal != fs.GrandTotal) d.ShowGrandTotal = fs.GrandTotal;
                    }

                    foreach (DlEditCol col in edit.Cols.Where(c => c.New == null && c.Removed))
                    {
                        stage = "removing " + col.Name;
                        d.RemoveField(visible[col.Field]);
                    }

                    stage = "ordering the fields";
                    var removed = new HashSet<int>(edit.Cols.Where(c => c.New == null && c.Removed).Select(c => Fid(visible[c.Field])));
                    var lead = new List<ScheduleFieldId>();
                    var after = new Dictionary<int, List<ScheduleFieldId>>();
                    int last = int.MinValue;
                    foreach (ScheduleFieldId id in original)
                    {
                        if (isVisible.Contains(Fid(id)))
                        {
                            last = Fid(id);
                            continue;
                        }
                        if (last == int.MinValue) lead.Add(id);
                        else
                        {
                            List<ScheduleFieldId> run;
                            if (!after.TryGetValue(last, out run)) after[last] = run = new List<ScheduleFieldId>();
                            run.Add(id);
                        }
                    }
                    var order = new List<ScheduleFieldId>(lead);
                    foreach (DlEditCol col in edit.Cols)
                    {
                        if (col.New != null)
                        {
                            order.Add(newIds[col]);
                            continue;
                        }
                        ScheduleFieldId id = visible[col.Field];
                        if (!removed.Contains(Fid(id))) order.Add(id);
                        List<ScheduleFieldId> run;
                        if (after.TryGetValue(Fid(id), out run)) order.AddRange(run);
                    }
                    d.SetFieldOrder(order);

                    stage = "committing";
                    if (t.Commit() != TransactionStatus.Committed) return "Revit rolled the change back.";
                    return null;
                }
                catch (Exception ex)
                {
                    DlCore.Log("schedule edit failed while " + stage + ": " + ex);
                    try
                    {
                        if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    return "It stopped while " + stage + ":\n" + ex.Message;
                }
            }
        }
    }
}
