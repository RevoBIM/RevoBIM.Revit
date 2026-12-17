using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;

namespace RevoBIM.Helpers
{
    /// <summary>
    /// The values Revit shows in a schedule's calculated (formula / percentage) columns, per element.
    ///
    /// A calculated field has no parameter behind it and the API gives no way to ask an element for
    /// its value, so the only place the result exists is the schedule's own table. Rows of that table
    /// cannot be tied to elements directly either, so inside a transaction that is always rolled back:
    /// the schedule is itemized with no grouping, sorting, headers or totals, each element's Comments
    /// is stamped with its own id, and a Comments column is shown. Each body row is then read: the
    /// stamp says which element it is, and the calculated cells give the value Revit worked out.
    /// Nothing of this is kept. Used by Excel for Revit and Schedule Exporter.
    /// </summary>
    public static class ScheduleCalcValues
    {
        /// <summary>What the last Read did, for the debug log ("calc: ...").</summary>
        public static string LastNote = "";

        /// <summary>
        /// For each visible field position asked for (its index among the schedule's visible fields, the
        /// way the tools number their columns): element id -> the text Revit shows. Empty when the
        /// schedule cannot be read this way (a transaction already open, a read-only document, a key
        /// schedule or material takeoff, no element with Comments). Must be called in an API context.
        /// </summary>
        public static Dictionary<int, Dictionary<long, string>> Read(Document doc, ViewSchedule sched, ICollection<int> visibleIndexes)
        {
            var result = new Dictionary<int, Dictionary<long, string>>();
            LastNote = "";
            if (doc == null || sched == null || visibleIndexes == null || visibleIndexes.Count == 0)
                return result;
            try
            {
                if (doc.IsReadOnly || doc.IsModifiable)
                {
                    LastNote = "skipped (document read only or a transaction is open)";
                    return result;
                }
                ScheduleDefinition d0 = sched.Definition;
                if (d0.IsMaterialTakeoff || d0.IsKeySchedule)
                {
                    LastNote = "skipped (key schedule or material takeoff)";
                    return result;
                }
            }
            catch (Exception ex)
            {
                LastNote = "skipped: " + ex.Message;
                return result;
            }

            // the visible fields now, in order: position k is the tools' column k
            List<ScheduleFieldId> visibleBefore = VisibleFieldIds(sched.Definition);
            var wanted = new Dictionary<int, ScheduleFieldId>();
            foreach (int k in visibleIndexes)
            {
                if (k >= 0 && k < visibleBefore.Count)
                    wanted[k] = visibleBefore[k];
            }
            if (wanted.Count == 0)
                return result;

            var elements = new List<Element>();
            try
            {
                foreach (Element e in new FilteredElementCollector(doc, sched.Id).WhereElementIsNotElementType().ToElements())
                    elements.Add(e);
            }
            catch (Exception) { }
            if (elements.Count == 0)
            {
                LastNote = "no elements";
                return result;
            }

            var stampParam = new ElementId(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
            int stamped = 0, rowsRead = 0;
            using (var t = new Transaction(doc, "RevoBIM read calculated values"))
            {
                try
                {
                    FailureHandlingOptions fho = t.GetFailureHandlingOptions();
                    fho.SetClearAfterRollback(true);
                    fho.SetForcedModalHandling(false);
                    t.SetFailureHandlingOptions(fho);
                    if (t.Start() != TransactionStatus.Started)
                    {
                        LastNote = "could not start the read transaction";
                        return result;
                    }

                    ScheduleDefinition defn = sched.Definition;
                    try { defn.IsItemized = true; } catch (Exception) { }
                    try { defn.ClearSortGroupFields(); } catch (Exception) { }
                    try { defn.ShowGrandTotal = false; } catch (Exception) { }
                    try { defn.ShowHeaders = true; } catch (Exception) { }

                    // a Comments column: the one already in the schedule (shown), or a new one
                    ScheduleFieldId stampField = null;
                    for (int i = 0; i < defn.GetFieldCount(); i++)
                    {
                        ScheduleField f = defn.GetField(i);
                        if (f.ParameterId == stampParam && f.FieldType == ScheduleFieldType.Instance)
                        {
                            stampField = f.FieldId;
                            f.IsHidden = false;
                            break;
                        }
                    }
                    if (stampField == null)
                    {
                        foreach (SchedulableField sf in defn.GetSchedulableFields())
                        {
                            if (sf.ParameterId == stampParam && sf.FieldType == ScheduleFieldType.Instance)
                            {
                                stampField = defn.AddField(sf).FieldId;
                                break;
                            }
                        }
                    }
                    if (stampField == null)
                    {
                        LastNote = "this schedule's category has no Comments to tell rows apart";
                        t.RollBack();
                        return result;
                    }

                    // a filter on Comments would hide stamped rows
                    try
                    {
                        for (int i = defn.GetFilterCount() - 1; i >= 0; i--)
                        {
                            if (defn.GetFilter(i).FieldId == stampField)
                                defn.RemoveFilter(i);
                        }
                    }
                    catch (Exception) { }

                    foreach (Element e in elements)
                    {
                        try
                        {
                            Parameter p = e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                            if (p != null && !p.IsReadOnly && p.Set("§" + e.Id.Value.ToString(CultureInfo.InvariantCulture)))
                                stamped++;
                        }
                        catch (Exception) { }
                    }
                    doc.Regenerate();

                    List<ScheduleFieldId> visibleAfter = VisibleFieldIds(sched.Definition);
                    int stampCol = visibleAfter.IndexOf(stampField);
                    var cols = new Dictionary<int, int>();
                    foreach (var pair in wanted)
                    {
                        int c = visibleAfter.IndexOf(pair.Value);
                        if (c >= 0)
                            cols[pair.Key] = c;
                    }

                    TableSectionData body = sched.GetTableData().GetSectionData(SectionType.Body);
                    int c0 = body.FirstColumnNumber;
                    foreach (int k in cols.Keys)
                        result[k] = new Dictionary<long, string>();
                    for (int r = body.FirstRowNumber; r <= body.LastRowNumber; r++)
                    {
                        string stamp = sched.GetCellText(SectionType.Body, r, c0 + stampCol) ?? "";
                        if (!stamp.StartsWith("§", StringComparison.Ordinal))
                            continue;
                        long id;
                        if (!long.TryParse(stamp.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                            continue;
                        rowsRead++;
                        foreach (var pair in cols)
                            result[pair.Key][id] = sched.GetCellText(SectionType.Body, r, c0 + pair.Value) ?? "";
                    }
                }
                catch (Exception ex)
                {
                    LastNote = "failed: " + ex.Message;
                }
                finally
                {
                    if (t.HasStarted() && !t.HasEnded())
                        t.RollBack();
                }
            }
            if (LastNote.Length == 0)
                LastNote = string.Format(CultureInfo.InvariantCulture, "{0} column(s), {1} of {2} elements stamped, {3} rows read",
                                         result.Count, stamped, elements.Count, rowsRead);
            return result;
        }

        static List<ScheduleFieldId> VisibleFieldIds(ScheduleDefinition defn)
        {
            var list = new List<ScheduleFieldId>();
            foreach (ScheduleFieldId fid in defn.GetFieldOrder())
            {
                try
                {
                    if (!defn.GetField(fid).IsHidden)
                        list.Add(fid);
                }
                catch (Exception) { }
            }
            return list;
        }

        /// <summary>True for a field whose value Revit calculates (formula, percentage).</summary>
        public static bool IsCalculated(ScheduleField f)
        {
            try
            {
                return f.FieldType == ScheduleFieldType.Formula || f.FieldType == ScheduleFieldType.Percentage;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
