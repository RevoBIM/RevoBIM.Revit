using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.IfcExport;
using RevoBIM.Tools.ProSheets;

namespace RevoBIM.Tools.NightShift
{
    /// <summary>
    /// The routines, each on an open model with nobody there. They use the engines of the tools themselves (PsExport, IfcSetups), so a
    /// file made at night is the one the tool would make by day.
    /// </summary>
    internal static class NsRoutines
    {
        internal static NsOutcome Run(UIApplication uiapp, Document doc, NsRoutine routine, Action<int, int, string, string> progress, Func<bool> stop)
        {
            string problem = routine.Problem();
            if (problem.Length > 0) return new NsOutcome { Message = problem };
            switch (routine.Kind)
            {
                case NsRoutine.Ifc:
                case NsRoutine.Nwc: return Views(uiapp, doc, routine, progress, stop);
                case NsRoutine.Health: return NsHealth.Run(doc);
                default: return ProSheets(uiapp, doc, routine, progress, stop);
            }
        }

        // ============================================================
        // Pro Sheets: what its window does between Export and the report
        // ============================================================

        private static NsOutcome ProSheets(UIApplication uiapp, Document doc, NsRoutine routine, Action<int, int, string, string> progress, Func<bool> stop)
        {
            Dictionary<string, string> profile = Template(doc, routine);
            var settings = new PsConfig.Settings();
            var report = new PsExport.Report();
            string mode = PsConfig.GetText(profile, "mode", "sheets") == "views" ? "views" : "sheets";

            string root = routine.Folder.Trim().Length > 0 ? routine.Folder.Trim() : PsConfig.GetText(profile, "out.root").Trim();
            if (root.Length == 0) root = settings.Text("default_root", "");
            if (root.Length == 0) return new NsOutcome { Message = "The template has no root folder. Set one in Pro Sheets, or a folder on the routine." };
            var (writable, why) = PsPaths.Writable(root);
            if (!writable) return new NsOutcome { Message = root + " cannot be written to: " + why };

            List<string> formats = PsConfig.GetList(profile, "formats").Where(format => format.Length > 0).ToList();
            if (mode == "sheets" && formats.RemoveAll(format => format == "nwc" || format == "ifc") > 0) report.Note("NWC and IFC are made from 3D views, so they were left out of a template for sheets.");
            if (formats.Count == 0) return new NsOutcome { Message = "The template has no format ticked." };

            List<PsModel.Row> rows = Pick(uiapp, doc, mode, routine, out int all);
            if (PsConfig.GetBool(profile, "filter.active_only")) rows = rows.Where(row => row.OnSheetList).ToList();
            if (rows.Count == 0) return new NsOutcome { Message = "None of the " + Ns.Plural(all, mode == "views" ? "view" : "sheet") + " in the model " + (routine.Sets.Count > 0 || routine.Published ? "is in the chosen sheet sets and matches the rules." : "matches the rules.") };

            // A print driver can sit waiting on a window of its own, so at night it is always Revit's own PDF export.
            string printer = PsConfig.GetText(profile, "pdf.printer").Trim();
            if (printer.Length > 0 && formats.Contains("pdf")) report.Note("The template prints with \"" + printer + "\". At night Revit's own PDF export is used.");
            profile["pdf.printer"] = profile["pdf.staging"] = "";
            SetPhase(doc, profile);

            string tokens = PsConfig.GetText(profile, "out.tokens");
            bool perFormat = PsConfig.GetBool(profile, "out.folder_per_format", true);
            List<PsExport.Job> jobs = Jobs(uiapp, doc, rows, PsNaming.RulesByMode(profile)[mode], (lookup, format) => PsPaths.FullFolder(root, tokens, lookup, perFormat ? format.ToUpperInvariant() : null), formats, report);

            if (formats.Contains("pdf"))
            {
                if (PsConfig.GetBool(profile, "pdf.combine"))
                {
                    List<string> order = PsConfig.GetList(profile, "pdf.order");
                    List<PsExport.Job> ordered = jobs.OrderBy(one => { int at = order.IndexOf(one.Key.ToString(Ns.Inv)); return at < 0 ? int.MaxValue : at; }).ToList();
                    string stem = doc.PathName.Length > 0 ? PsPaths.OsPathSplitExt(PsPaths.OsPathBaseName(doc.PathName)).Root : doc.Title;
                    PsExport.ExportPdfCombined(doc, ordered, profile, PsNaming.Sanitise(stem + " - " + ordered.Count + " sheets"), progress, report);
                }
                else PsExport.ExportPdfNative(doc, jobs, profile, progress, stop, report);
            }
            if (formats.Contains("dwg") && !report.Cancelled) PsExport.ExportDwg(doc, jobs, profile, progress, stop, report);
            if (!report.Cancelled && (formats.Contains("nwc") || formats.Contains("ifc")))
            {
                var solid = new HashSet<long>(rows.Where(PsModel.IsThreeD).Select(row => row.Key));
                List<PsExport.Job> views = jobs.Where(one => solid.Contains(one.Key)).ToList();
                if (views.Count < jobs.Count) report.Note(Ns.Plural(jobs.Count - views.Count, "view") + " left out of NWC and IFC, being no 3D view.");
                if (formats.Contains("nwc")) PsExport.ExportNwc(doc, views, profile, progress, stop, report);
                if (formats.Contains("ifc") && !report.Cancelled) PsExport.ExportIfc(doc, views, profile, progress, stop, report);
            }
            if (settings.Flag("reg_add_to_export")) report.Note("The Document Register is not written at night yet. Export it from Pro Sheets.");
            return Result(report);
        }

        /// <summary>The template as it is now: its file on this computer, or the one of that name kept in the model.</summary>
        private static Dictionary<string, string> Template(Document doc, NsRoutine routine)
        {
            Dictionary<string, string> profile = PsConfig.Defaults(), found = null;
            if (routine.TemplateFile.Length > 0) found = PsConfig.ReadStore(routine.TemplateFile);
            if (found == null || found.Count == 0)
                if (!PsProjectTemplates.Read(doc).Templates.TryGetValue(routine.Template, out found) || found.Count == 0)
                    throw new InvalidOperationException("The Pro Sheets template \"" + routine.Template + "\" is no longer on this computer or in the model.");
            foreach (var pair in found) profile[pair.Key] = pair.Value;
            return profile;
        }

        // ============================================================
        // IFC and NWC of 3D views
        // ============================================================

        private static NsOutcome Views(UIApplication uiapp, Document doc, NsRoutine routine, Action<int, int, string, string> progress, Func<bool> stop)
        {
            bool ifc = routine.Kind == NsRoutine.Ifc;
            Dictionary<string, string> profile;
            if (ifc)
            {
                profile = IfcSetups.Values(doc, routine.Setup.Length > 0 ? routine.Setup : IfcSetups.Recommended);
                if (profile == null) return new NsOutcome { Message = "There is no IFC setup called \"" + routine.Setup + "\" on this computer or in the model." };
            }
            else profile = routine.Template.Length > 0 ? Template(doc, routine) : PsConfig.Defaults();
            profile["out.overwrite"] = "1";
            SetPhase(doc, profile);

            List<PsModel.Row> rows = Pick(uiapp, doc, "views", routine, out int all);
            int flat = rows.RemoveAll(row => !PsModel.IsThreeD(row));
            if (rows.Count == 0) return new NsOutcome { Message = "No 3D view matches the rules" + (flat > 0 ? " (" + Ns.Plural(flat, "other view") + " did)." : ".") };

            // Everything before the first {token} is the folder that has to be there.
            string folder = routine.Folder.Trim(), root = folder, tokens = "";
            int brace = folder.IndexOf('{');
            if (brace >= 0)
            {
                int cut = folder.LastIndexOf('\\', brace);
                root = cut > 0 ? folder.Substring(0, cut) : "";
                tokens = folder.Substring(cut + 1);
            }
            if (root.Length == 0) return new NsOutcome { Message = "The folder has to begin with a full path: " + folder };
            var (writable, why) = PsPaths.Writable(root);
            if (!writable) return new NsOutcome { Message = root + " cannot be written to: " + why };

            var report = new PsExport.Report();
            List<PsNaming.Rule> naming = Naming(routine.FileName);
            List<PsExport.Job> jobs = Jobs(uiapp, doc, rows, naming, (lookup, format) => PsPaths.FullFolder(root, tokens, lookup), new List<string> { routine.Kind }, report);
            if (ifc)
            {
                PsExport.ExportIfc(doc, jobs, profile, progress, stop, report);
                foreach (PsExport.Outcome written in report.Written())
                {
                    string broken = IfxWorker.Whole(written.Path);
                    if (broken.Length == 0) continue;
                    written.Ok = false;
                    written.Message = broken;
                }
            }
            else PsExport.ExportNwc(doc, jobs, profile, progress, stop, report);
            return Result(report);
        }

        /// <summary>"{Project File Name} - {View Name}" as Pro Sheets' naming rules: each token, with the text before it as its prefix.</summary>
        private static List<PsNaming.Rule> Naming(string pattern)
        {
            var rules = new List<PsNaming.Rule>();
            int from = 0;
            foreach (System.Text.RegularExpressions.Match token in PsPaths.Token.Matches(pattern))
            {
                rules.Add(new PsNaming.Rule(token.Groups[1].Value.Trim(), pattern.Substring(from, token.Index - from)));
                from = token.Index + token.Length;
            }
            if (from < pattern.Length) rules.Add(new PsNaming.Rule("", pattern.Substring(from)));
            return rules;
        }

        // ============================================================
        // shared
        // ============================================================

        private static List<PsModel.Row> Pick(UIApplication uiapp, Document doc, string mode, NsRoutine routine, out int all)
        {
            List<PsModel.Row> rows = PsModel.ReadRows(doc, mode).Where(row => !row.IsPlaceholder).ToList();
            Dictionary<string, HashSet<long>> sets = PsModel.ReadSheetSets(doc);
            PsModel.TagRowsWithSets(rows, sets);
            all = rows.Count;
            if (routine.Sets.Count > 0 || routine.Published)
            {
                var wanted = new HashSet<string>(routine.Sets);
                string missing = string.Join(", ", wanted.Where(name => !sets.ContainsKey(name)));
                if (missing.Length > 0) throw new InvalidOperationException("The model no longer has the sheet set " + missing + ".");
                if (routine.Published)
                {
                    List<string> ticked = IfcToRevit.I2rSheetReader.PublishedSets(doc, PsExport.DebugTo).Select(set => set.Name).ToList();
                    if (ticked.Count == 0) throw new InvalidOperationException("No sheet set is ticked in the model's Publish Settings.");
                    wanted.UnionWith(ticked);
                }
                rows = rows.Where(row => row.Sets.Any(wanted.Contains)).ToList();
            }
            List<NsRule> rules = routine.Rules.Where(rule => rule.Field.Trim().Length > 0).ToList();
            // A misspelt parameter would be empty on every sheet, and "is not" would then let all of them through.
            foreach (NsRule rule in rules)
                if (rule.Field.Trim() != NsRule.SheetSet && rule.Field.Trim() != "Sheet Size" && rows.Count > 0 && rows.All(row => row.Element?.LookupParameter(rule.Field.Trim()) == null))
                    throw new InvalidOperationException("No " + (mode == "views" ? "view" : "sheet") + " in the model has the parameter \"" + rule.Field.Trim() + "\" that a rule asks for.");
            // Only the sheet's own value: a file name falls back to Project Information, which would make every empty sheet match.
            bool Passes(PsModel.Row row, NsRule rule)
            {
                string field = rule.Field.Trim();
                if (field == NsRule.SheetSet) return rule.Allows(row.Sets);
                return rule.Allows(new[] { field == "Sheet Size" ? new PsModel.RowLookup(doc, row).Invoke(field) : PsModel.ParamText(row.Element, field) });
            }
            return rows.Where(row => rules.Count == 0 || (routine.AnyRule ? rules.Any(rule => Passes(row, rule)) : rules.All(rule => Passes(row, rule)))).ToList();
        }

        private static List<PsExport.Job> Jobs(UIApplication uiapp, Document doc, List<PsModel.Row> rows, List<PsNaming.Rule> naming, Func<PsModel.RowLookup, string, string> folder, List<string> formats, PsExport.Report report)
        {
            var stamp = PsModel.ExportStamp();
            string user = PsModel.CurrentUser(uiapp.Application);
            List<PsModel.RowLookup> lookups = rows.Select(row => new PsModel.RowLookup(doc, row, stamp, user)).ToList();
            List<(long Key, string Name)> names = rows.Select((row, index) =>
            {
                string first = row.IsSheet ? row.Number : row.Name, second = row.IsSheet ? row.Name : row.Number;
                string fallback = !string.IsNullOrEmpty(first) ? first : !string.IsNullOrEmpty(second) ? second : "sheet";
                return (row.Key, PsNaming.BuildName(naming, name => PsPaths.TimeToken(name) ?? lookups[index].Invoke(name), fallback));
            }).ToList();
            int clashes = PsNaming.Clashes(names).Count;
            if (clashes > 0) report.Note(Ns.Plural(clashes, "file name") + " came out the same for more than one, so a number was added.");
            Dictionary<long, string> settled = PsNaming.UniqueNames(names).ToDictionary(pair => pair.Key, pair => pair.Name);
            return rows.Select((row, index) => new PsExport.Job(row.Key, row.IsSheet ? (row.Number + " " + row.Name).Trim() : row.Name, row.ElementId, settled[row.Key],
                formats.ToDictionary(format => format, format => folder(lookups[index], format)), row.SizeInfo, row.Element as View)).ToList();
        }

        // A phase's id belongs to one model, so it is found again by its name.
        private static void SetPhase(Document doc, Dictionary<string, string> profile)
        {
            profile["ifc.phase_id"] = PsModel.ReadPhases(doc).TryGetValue(PsConfig.GetText(profile, "ifc.phase"), out string id) ? id : "";
        }

        private static NsOutcome Result(PsExport.Report report)
        {
            List<PsExport.Outcome> written = report.Written(), failed = report.Failed();
            string text = Ns.Plural(written.Count, "file") + " written";
            if (failed.Count > 0) text += ", " + failed.Count + " not: " + string.Join("; ", failed.Take(5).Select(one => one.Label + " [" + one.Fmt + "] " + one.Message)) + (failed.Count > 5 ? "; and " + (failed.Count - 5) + " more" : "");
            if (report.Cancelled) text += ", stopped before the end";
            // Options this Revit does not have are for the log, not the report.
            return new NsOutcome
            {
                Ok = failed.Count == 0 && written.Count > 0 && !report.Cancelled, Message = text, Files = written.Select(one => one.Path).ToList(),
                Notes = report.Notes.Where(note => !note.StartsWith("not available on this release", StringComparison.Ordinal)).ToList(),
            };
        }
    }

    /// <summary>Counts that say how a model is doing. The app keeps them from night to night and shows what changed.</summary>
    internal static class NsHealth
    {
        internal static NsOutcome Run(Document doc)
        {
            var outcome = new NsOutcome { Ok = true };
            void Count(string name, Func<double> read)
            {
                try { outcome.Facts.Add(new KeyValuePair<string, double>(name, read())); }
                catch (Exception error) { outcome.Notes.Add(name + " could not be counted: " + error.Message); }
            }
            List<View> views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>().Where(view => !view.IsTemplate && !(view is ViewSheet) && view.ViewType != ViewType.ProjectBrowser && view.ViewType != ViewType.SystemBrowser && view.ViewType != ViewType.Internal).ToList();
            Count("Warnings", () => doc.GetWarnings().Count);
            Count("File size, MB", () => Math.Round(new FileInfo(doc.PathName).Length / 1048576.0, 1));
            Count("Elements", () => new FilteredElementCollector(doc).WhereElementIsNotElementType().GetElementCount());
            Count("Sheets", () => new FilteredElementCollector(doc).OfClass(typeof(ViewSheet)).GetElementCount());
            Count("Views", () => views.Count);
            Count("Views not on a sheet", () => { HashSet<ElementId> placed = OnSheet(doc); return views.Count(view => !placed.Contains(view.Id)); });
            Count("In-place families", () => new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>().Count(family => family.IsInPlace));
            Count("Rooms not placed", () => new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_Rooms).WhereElementIsNotElementType().Cast<SpatialElement>().Count(room => room.Location == null));
            Count("Spaces not placed", () => new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_MEPSpaces).WhereElementIsNotElementType().Cast<SpatialElement>().Count(space => space.Location == null));
            Count("Revit links", () => Links(doc).Count);
            Count("Revit links not loaded", () => Links(doc).Count(link => !RevitLinkType.IsLoaded(doc, link.Id)));
            Count("Imported CAD", () => new FilteredElementCollector(doc).OfClass(typeof(ImportInstance)).Cast<ImportInstance>().Count(cad => !cad.IsLinked));
            Count("Groups", () => new FilteredElementCollector(doc).OfClass(typeof(Group)).GetElementCount());
            outcome.Ok = outcome.Facts.Count > 0;
            outcome.Message = outcome.Facts.Count == 0 ? "Nothing could be counted" : string.Join(", ", outcome.Facts.Take(3).Select(fact => fact.Key.ToLowerInvariant() + " " + fact.Value.ToString("N0", Ns.Inv)));
            return outcome;
        }

        private static List<RevitLinkType> Links(Document doc) { return new FilteredElementCollector(doc).OfClass(typeof(RevitLinkType)).Cast<RevitLinkType>().Where(link => !link.IsNestedLink).ToList(); }

        // read fresh for each model: a wake-up runs this on several models in one Revit, and a static cache
        // kept the first model's sheets for every model after it
        private static HashSet<ElementId> OnSheet(Document doc)
        {
            var placed = new HashSet<ElementId>(new FilteredElementCollector(doc).OfClass(typeof(Viewport)).Cast<Viewport>().Select(port => port.ViewId));
            placed.UnionWith(new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance)).Cast<ScheduleSheetInstance>().Select(schedule => schedule.ScheduleId));
            return placed;
        }
    }
}
