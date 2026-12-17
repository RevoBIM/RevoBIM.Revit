using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Tools.ExcelForRevit;

namespace RevoBIM.Tools.ScheduleExporter
{
    /// <summary>
    /// What a workbook would change, worked out against the model before anything is written. Rows are matched on
    /// Revit ID, columns on the map (or the heading). A cell is a change only where it differs from what the model holds
    /// now and the parameter can be written. A type value is one change per type: rows of one type that disagree are
    /// reported and the first value is kept.
    /// </summary>
    public static class SxImporter
    {
        public static SxImport Compare(Document doc, string path)
        {
            var res = new SxImport();
            List<SxExcel.SheetIn> sheets;
            try
            {
                SxExcel.ForgetCache();
                sheets = SxExcel.Read(path, res.Notes);
            }
            catch (Exception ex)
            {
                res.Errors.Add("The workbook could not be read: " + ex.Message);
                return res;
            }
            if (sheets.Count == 0)
            {
                res.Errors.Add("No sheet in this workbook has a \"" + SxCore.KeyHeader + "\" column. Export from Schedule Exporter " +
                               "(or Excel for Revit's round trip) and edit that file.");
                return res;
            }

            var cache = new Dictionary<long, Dictionary<long, Parameter>>();
            // (owner id, param id) -> the change already taken, so a type is written once
            var taken = new Dictionary<string, SxChange>();
            var conflicts = new List<string>();
            foreach (SxExcel.SheetIn s in sheets)
            {
                res.Sheets++;
                var unmatchedCols = new HashSet<string>();
                var seen = new HashSet<long>();
                foreach (List<string> row in s.Rows)
                {
                    string idText = s.KeyCol < row.Count ? (row[s.KeyCol] ?? "").Trim() : "";
                    long id;
                    if (idText.Length == 0) continue;
                    res.Rows++;
                    if (!long.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out id) || !seen.Add(id))
                    {
                        res.UnmatchedRows++;
                        continue;
                    }
                    Element e = doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(id));
                    if (e == null)
                    {
                        res.UnmatchedRows++;
                        continue;
                    }
                    for (int c = 0; c < s.Header.Count && c < row.Count; c++)
                    {
                        if (c == s.KeyCol) continue;
                        string heading = s.Header[c] ?? "";
                        string norm = ExcelBridge.NormHeader(heading);
                        if (norm.Length == 0 || norm == ExcelBridge.NormHeader(SxCore.RowHeader)) continue;
                        string key;
                        if (!s.Keys.TryGetValue(c, out key))
                        {
                            key = SxRevit.KeyByName(doc, e, heading);
                            if (key == null)
                            {
                                unmatchedCols.Add(heading);
                                continue;
                            }
                        }
                        if (key.StartsWith("X:", StringComparison.Ordinal)) continue;
                        Element owner;
                        Parameter p = SxRevit.Find(doc, e, key, cache, out owner);
                        if (p == null) continue;
                        string now = Efr.ReadParam(doc, p);
                        string wanted = row[c] ?? "";
                        if (string.Equals(now, wanted, StringComparison.Ordinal) || (now.Trim() == wanted.Trim()))
                        {
                            res.Unchanged++;
                            continue;
                        }
                        if (!SxRevit.Writable(p))
                        {
                            res.ReadOnlyIgnored++;
                            continue;
                        }
                        string tkey = owner.Id.Value.ToString(CultureInfo.InvariantCulture) + "|" + p.Id.Value.ToString(CultureInfo.InvariantCulture);
                        SxChange first;
                        if (taken.TryGetValue(tkey, out first))
                        {
                            if (first.New != wanted)
                                conflicts.Add(SxRevit.Label(owner) + ", " + heading + ": \"" + first.New + "\" kept, \"" + wanted + "\" (sheet " + s.Name + ") ignored");
                            continue;
                        }
                        var ch = new SxChange
                        {
                            Sheet = s.Name, Id = owner.Id.Value, Element = SxRevit.Label(owner), Column = heading,
                            // Id is the owner (the type for a type value), so Apply finds the parameter on it directly
                            Key = "I:" + p.Id.Value.ToString(CultureInfo.InvariantCulture),
                            Old = now, New = wanted,
                        };
                        taken[tkey] = ch;
                        res.Changes.Add(ch);
                    }
                }
                if (unmatchedCols.Count > 0)
                    res.Notes.Add("Sheet \"" + s.Name + "\": no parameter found for " + string.Join(", ", unmatchedCols.Take(10)) +
                                  (unmatchedCols.Count > 10 ? " ..." : "") + ".");
            }
            if (conflicts.Count > 0)
                res.Notes.Add(conflicts.Count + " type value" + (conflicts.Count == 1 ? "" : "s") + " differed between rows of the same type:\n  " +
                              string.Join("\n  ", conflicts.Take(10)) + (conflicts.Count > 10 ? "\n  ..." : ""));
            return res;
        }
    }
}
