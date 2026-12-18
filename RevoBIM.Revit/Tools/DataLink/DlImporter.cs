using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Tools.ExcelForRevit;

namespace RevoBIM.Tools.DataLink
{
    /// <summary>
    /// What a workbook would change, worked out against the model before anything is written. Rows are matched on
    /// Revit ID, columns on the map (or the heading). A cell is a change only where it differs from what the model holds
    /// now and the parameter can be written. A type value is one change per type: rows of one type that disagree are
    /// reported and the first value is kept. A row whose Revit ID is NEW, on a sheet of sheets, rooms or spaces, becomes
    /// a new element: one "(create)" change, then one per editable value typed in the row.
    /// </summary>
    public static class DlImporter
    {
        public static DlImport Compare(Document doc, string path)
        {
            var res = new DlImport();
            List<DlExcel.SheetIn> sheets;
            try
            {

                sheets = DlExcel.Read(path, res.Notes);
            }
            catch (Exception ex)
            {
                res.Errors.Add("The workbook could not be read: " + ex.Message);
                return res;
            }
            if (sheets.Count == 0)
            {
                res.Errors.Add("No sheet in this workbook has a \"" + DlCore.KeyHeader + "\" column. Export from Data Link " +
                               "(or Excel for Revit's round trip) and edit that file.");
                return res;
            }

            var cache = new Dictionary<long, Dictionary<long, Parameter>>();
            // (owner id, param id) -> the change already taken, so a type is written once
            var taken = new Dictionary<string, DlChange>();
            var conflicts = new List<string>();
            foreach (DlExcel.SheetIn s in sheets)
            {
                res.Sheets++;
                var unmatchedCols = new HashSet<string>();
                var seen = new HashSet<long>();
                int newRows = 0, newIgnored = 0;
                foreach (List<string> row in s.Rows)
                {
                    string idText = s.KeyCol < row.Count ? (row[s.KeyCol] ?? "").Trim() : "";
                    long id;
                    if (idText.Length == 0) continue;
                    res.Rows++;
                    if (string.Equals(idText, "NEW", StringComparison.OrdinalIgnoreCase))
                    {
                        if (DlRevit.CanCreate(s.Kind)) AddNew(res, s, row, ++newRows);
                        else newIgnored++;
                        continue;
                    }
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
                        if (norm.Length == 0 || norm == ExcelBridge.NormHeader(DlCore.RowHeader)) continue;
                        string key;
                        if (!s.Keys.TryGetValue(c, out key))
                        {
                            key = DlRevit.KeyByName(doc, e, heading);
                            if (key == null)
                            {
                                unmatchedCols.Add(heading);
                                continue;
                            }
                        }
                        if (key.StartsWith("X:", StringComparison.Ordinal)) continue;
                        Element owner;
                        Parameter p = DlRevit.Find(doc, e, key, cache, out owner);
                        if (p == null) continue;
                        string now = Efr.ReadParam(doc, p);
                        string wanted = row[c] ?? "";
                        if (string.Equals(now, wanted, StringComparison.Ordinal) || (now.Trim() == wanted.Trim()))
                        {
                            res.Unchanged++;
                            continue;
                        }
                        if (!DlRevit.Writable(p))
                        {
                            res.ReadOnlyIgnored++;
                            continue;
                        }
                        string tkey = owner.Id.Value.ToString(CultureInfo.InvariantCulture) + "|" + p.Id.Value.ToString(CultureInfo.InvariantCulture);
                        DlChange first;
                        if (taken.TryGetValue(tkey, out first))
                        {
                            if (first.New != wanted)
                                conflicts.Add(DlRevit.Label(owner) + ", " + heading + ": \"" + first.New + "\" kept, \"" + wanted + "\" (sheet " + s.Name + ") ignored");
                            continue;
                        }
                        var ch = new DlChange
                        {
                            Sheet = s.Name, Id = owner.Id.Value, Element = DlRevit.Label(owner), Column = heading,
                            // Id is the owner (the type for a type value), so Apply finds the parameter on it directly
                            Key = "I:" + p.Id.Value.ToString(CultureInfo.InvariantCulture),
                            Old = now, New = wanted,
                        };
                        taken[tkey] = ch;
                        res.Changes.Add(ch);
                    }
                }
                if (newRows > 0)
                    res.Notes.Add("Sheet \"" + s.Name + "\": " + newRows + " row" + (newRows == 1 ? "" : "s") + " marked NEW will create " +
                                  (newRows == 1 ? "a " + DlRevit.CreateNoun(s.Kind) : newRows + " " + DlRevit.CreateNoun(s.Kind) + "s") + ".");
                if (newIgnored > 0)
                    res.Notes.Add("Sheet \"" + s.Name + "\": " + newIgnored + " row" + (newIgnored == 1 ? "" : "s") + " marked NEW ignored. NEW rows create " +
                                  "sheets, rooms and spaces only, on a sheet exported for them by Data Link 2.1 or later.");
                if (unmatchedCols.Count > 0)
                    res.Notes.Add("Sheet \"" + s.Name + "\": no parameter found for " + string.Join(", ", unmatchedCols.Take(10)) +
                                  (unmatchedCols.Count > 10 ? " ..." : "") + ".");
            }
            if (conflicts.Count > 0)
                res.Notes.Add(conflicts.Count + " type value" + (conflicts.Count == 1 ? "" : "s") + " differed between rows of the same type:\n  " +
                              string.Join("\n  ", conflicts.Take(10)) + (conflicts.Count > 10 ? "\n  ..." : ""));
            return res;
        }

        /// <summary>A row marked NEW: the element to create, then every editable value typed in the row.</summary>
        private static void AddNew(DlImport res, DlExcel.SheetIn s, List<string> row, int n)
        {
            var nr = new DlNewRow { Kind = s.Kind, Sheet = s.Name };
            string noun = DlRevit.CreateNoun(s.Kind);
            string label = "NEW " + noun + " " + n.ToString(CultureInfo.InvariantCulture);
            var values = new List<DlChange>();
            for (int c = 0; c < s.Header.Count && c < row.Count; c++)
            {
                string key;
                if (c == s.KeyCol || !s.Keys.TryGetValue(c, out key)) continue;
                string value = row[c] ?? "";
                if (value.Trim().Length == 0) continue;
                if (key == DlRevit.TitleBlockKey) nr.TitleBlock = value.Trim();
                else if (key == DlRevit.PhaseKey) nr.Phase = value.Trim();
                else if (key.StartsWith("I:", StringComparison.Ordinal) && s.EditableCols.Contains(c))
                    values.Add(new DlChange { Sheet = s.Name, Element = label, Column = s.Header[c] ?? "", Key = key, Old = "", New = value, Create = nr });
            }
            string how = nr.Kind == "sheets"
                ? (nr.TitleBlock.Length > 0 ? ", title block " + nr.TitleBlock : ", the usual title block")
                : (nr.Phase.Length > 0 ? ", phase " + nr.Phase : ", last phase");
            res.Changes.Add(new DlChange { Sheet = s.Name, Element = label, Column = "(create)", Key = "", Old = "", New = "new " + noun + how, Create = nr });
            res.Changes.AddRange(values);
            res.NewRows++;
        }
    }
}
