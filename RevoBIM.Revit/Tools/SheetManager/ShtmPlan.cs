using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RevoBIM.Tools.SheetManager
{
    /// <summary>A view in the project (shtm_model.read_views' record).</summary>
    public sealed class ShtmView
    {
        public long Id;
        public string Name = "", Kind = "model", Type = "View";
        public long Primary;
    }

    /// <summary>A view or schedule placed on a sheet.</summary>
    public sealed class ShtmPlacement
    {
        public long Sheet, View, Src;
        public string Kind = "viewport";
    }

    /// <summary>One view the duplicate makes (or places again).</summary>
    public sealed class ShtmJob
    {
        public long OldId;
        public string Action = "duplicate", Kind = "model", Type = "View", Name = "";
        public long ParentOld;
        public bool IsPrimary;
        public int Order;
        public string NewName = "";
        public bool Renamed;
    }

    public sealed class ShtmDupPlan
    {
        public List<ShtmJob> Jobs = new List<ShtmJob>();
        public List<ShtmPlacement> Placements = new List<ShtmPlacement>();
        public List<ShtmJob> Unplaced = new List<ShtmJob>();
        public List<string> Notes = new List<string>();
    }

    /// <summary>The duplicate options (the Python options dict, with its .get defaults).</summary>
    public sealed class ShtmDupOptions
    {
        public bool MatchCase, ViewMatchCase;
        public bool WithDetailing = true, RetainRoomNames = true, GridExtents = true, Parents = true;
        public string NameDelimiter = ShtmCore.DefaultDelimiter;
        public bool IncludeLegends = true, StripAnnotation, StripLines, TagRooms, AllDependents = true, PlaceNewParent = true;
        public bool WriteNameParams = true, CopySheetParams = true, CopyTitleblockParams = true, CopyRevisions;
        public string Legends = "reuse", Schedules = "reuse", Drafting = "duplicate";
        /// <summary>view type name -> template id (a negative id takes the template off).</summary>
        public Dictionary<string, long> Templates = new Dictionary<string, long>(StringComparer.Ordinal);

        public ShtmDupOptions Copy()
        {
            var copy = (ShtmDupOptions)MemberwiseClone();
            copy.Templates = new Dictionary<string, long>(Templates, StringComparer.Ordinal);
            return copy;
        }

        /// <summary>For the debug report: every option, sorted, key=value.</summary>
        public string Settled()
        {
            var values = new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                { "all_dependents", Py(AllDependents) }, { "copy_revisions", Py(CopyRevisions) }, { "copy_sheet_params", Py(CopySheetParams) },
                { "copy_titleblock_params", Py(CopyTitleblockParams) }, { "drafting", Drafting }, { "grid_extents", Py(GridExtents) },
                { "include_legends", Py(IncludeLegends) }, { "legends", Legends }, { "match_case", Py(MatchCase) },
                { "name_delimiter", NameDelimiter }, { "parents", Py(Parents) }, { "place_new_parent", Py(PlaceNewParent) },
                { "retain_room_names", Py(RetainRoomNames) }, { "schedules", Schedules }, { "strip_annotation", Py(StripAnnotation) },
                { "strip_lines", Py(StripLines) }, { "tag_rooms", Py(TagRooms) }, { "view_match_case", Py(ViewMatchCase) },
                { "with_detailing", Py(WithDetailing) }, { "write_name_params", Py(WriteNameParams) },
                { "templates", "{" + string.Join(", ", Templates.Select(p => "'" + p.Key + "': " + p.Value)) + "}" },
            };
            return string.Join("; ", values.Select(p => p.Key + "=" + p.Value));
        }

        private static string Py(bool value)
        {
            return value ? "True" : "False";
        }
    }

    /// <summary>What the duplicate is going to do, worked out before anything is written (port of shtm_plan.py).</summary>
    public static class ShtmPlan
    {
        public const string Reuse = "reuse";
        public const string Duplicate = "duplicate";
        public const string Parent = "parent";
        public const string Dependent = "dependent";
        public const string Skip = "skip";

        /// <summary>What happens to one view placed on a sheet being duplicated.</summary>
        public static string Classify(ShtmView view, ShtmDupOptions options)
        {
            string kind = view.Kind ?? "model";
            if (kind == "legend")
            {
                if (!options.IncludeLegends) return Skip;
                return options.Legends == "reuse" ? Reuse : Duplicate;
            }
            if (kind == "schedule") return options.Schedules == "reuse" ? Reuse : Duplicate;
            if (kind == "drafting") return options.Drafting == "reuse" ? Reuse : Duplicate;
            if (view.Primary != 0) return Dependent;
            return Duplicate;
        }

        /// <summary>Every view job (parents before their dependents) and every placement that can be made.</summary>
        public static ShtmDupPlan BuildPlan(IList<long> selectedSheets, IList<ShtmPlacement> placements, Dictionary<long, ShtmView> views,
                                            ShtmDupOptions options)
        {
            var selected = new HashSet<long>(selectedSheets);
            var jobs = new List<ShtmJob>();
            var jobIndex = new Dictionary<long, int>();
            var plan = new ShtmDupPlan();

            var viewSheet = new Dictionary<long, List<long>>();
            foreach (ShtmPlacement placement in placements)
            {
                List<long> list;
                if (!viewSheet.TryGetValue(placement.View, out list)) viewSheet[placement.View] = list = new List<long>();
                list.Add(placement.Sheet);
            }

            Func<long, string, long, ShtmJob> addJob = (viewId, action, parentOld) =>
            {
                int existing;
                if (jobIndex.TryGetValue(viewId, out existing)) return jobs[existing];
                ShtmView view;
                if (!views.TryGetValue(viewId, out view)) return null;
                var job = new ShtmJob
                {
                    OldId = viewId, Action = action, Kind = view.Kind ?? "model", Type = view.Type ?? "View", Name = view.Name ?? "",
                    ParentOld = parentOld, IsPrimary = action == Parent,
                };
                jobIndex[viewId] = jobs.Count;
                jobs.Add(job);
                return job;
            };

            var parentsWanted = new Dictionary<long, HashSet<long>>();
            foreach (ShtmPlacement placement in placements)
            {
                if (!selected.Contains(placement.Sheet)) continue;
                ShtmView view;
                if (!views.TryGetValue(placement.View, out view))
                {
                    plan.Notes.Add("a view placed on a sheet could not be read and was skipped");
                    continue;
                }
                string action = Classify(view, options);
                if (action == Skip) continue;
                if (action == Dependent)
                {
                    HashSet<long> set;
                    if (!parentsWanted.TryGetValue(view.Primary, out set)) parentsWanted[view.Primary] = set = new HashSet<long>();
                    set.Add(placement.View);
                }
                else
                {
                    addJob(placement.View, action, 0);
                }
            }

            foreach (long primaryId in parentsWanted.Keys.OrderBy(k => k))
            {
                ShtmView primary;
                if (!views.TryGetValue(primaryId, out primary))
                {
                    foreach (long viewId in parentsWanted[primaryId].OrderBy(k => k))
                    {
                        addJob(viewId, Duplicate, 0);
                        plan.Notes.Add("the parent of a dependent view could not be read, so it was duplicated on its own");
                    }
                    continue;
                }
                ShtmJob parentJob = addJob(primaryId, Parent, 0);
                if (parentJob != null) parentJob.IsPrimary = true;
                var family = views.Values.Where(v => v.Primary == primaryId).Select(v => v.Id).ToList();
                if (!options.AllDependents)
                    family = family.Where(v =>
                    {
                        List<long> on;
                        return viewSheet.TryGetValue(v, out on) && on.Any(selected.Contains);
                    }).ToList();
                foreach (long viewId in family.OrderBy(k => k)) addJob(viewId, Dependent, primaryId);
            }

            var ordered = jobs.Where(j => j.Action != Dependent).Concat(jobs.Where(j => j.Action == Dependent)).ToList();
            for (int i = 0; i < ordered.Count; i++) ordered[i].Order = i;
            var byId = ordered.ToDictionary(j => j.OldId);

            foreach (ShtmPlacement placement in placements)
            {
                if (!selected.Contains(placement.Sheet)) continue;
                ShtmJob job;
                if (!byId.TryGetValue(placement.View, out job)) continue;
                if (job.IsPrimary && !options.PlaceNewParent) continue;
                plan.Placements.Add(new ShtmPlacement { Sheet = placement.Sheet, View = placement.View, Kind = placement.Kind ?? "viewport", Src = placement.Src });
            }
            var placed = new HashSet<long>(plan.Placements.Select(p => p.View));
            foreach (ShtmJob job in ordered)
                if (!placed.Contains(job.OldId)) plan.Unplaced.Add(job);
            if (plan.Unplaced.Count > 0)
                plan.Notes.Add(plan.Unplaced.Count + " view(s) are created but land on no new sheet - a parent view, or a dependent whose own " +
                               "sheet is not in the selection");
            plan.Jobs = ordered;
            return plan;
        }

        /// <summary>Every job its new name; anything that had to be stepped is marked.</summary>
        public static void NameThePlan(ShtmDupPlan plan, string find, string replace, string prefix, bool matchCase, IEnumerable<string> existingNames)
        {
            var taken = new HashSet<string>(existingNames.Select(n => (n ?? "").Trim().ToLowerInvariant()), StringComparer.Ordinal);
            foreach (ShtmJob job in plan.Jobs)
            {
                if (job.Action == Reuse)
                {
                    job.NewName = job.Name;
                    job.Renamed = false;
                    continue;
                }
                string wanted = ShtmCore.ApplyRule(job.Name, find, replace, prefix, matchCase);
                string final = ShtmCore.UniqueName(wanted, taken);
                job.NewName = final;
                job.Renamed = final != wanted;
            }
        }
    }

    /// <summary>A view template, with the family and readable type the Duplicate window lists it under.</summary>
    public sealed class ShtmTemplate
    {
        public long Id;
        public string Name = "", ViewType = "", Family = "", Type = "";
    }

    /// <summary>One set in the Duplicate window's table: a full copy of the sources with this template and these values.</summary>
    public sealed class ShtmSetRow
    {
        public int Uid;
        public long TemplateId;
        public string TemplateName = "", ViewType = "", Type = "";
        public string Number = "", Name = "", View = "";
        public Dictionary<string, string> Params = new Dictionary<string, string>(StringComparer.Ordinal);
        public bool FromPreset;
    }

    /// <summary>What a view template brings with it when it is added to the table of sets.</summary>
    public sealed class ShtmPreset
    {
        public string Number = "", Name = "", View = "";
        public Dictionary<string, string> Params = new Dictionary<string, string>(StringComparer.Ordinal);

        public string Fixed(string key)
        {
            return key == "number" ? Number : key == "name" ? Name : key == "view" ? View : "";
        }

        public void SetFixed(string key, string value)
        {
            if (key == "number") Number = value ?? "";
            else if (key == "name") Name = value ?? "";
            else if (key == "view") View = value ?? "";
        }

        public bool SameAs(ShtmPreset other)
        {
            if (other == null) return false;
            if (Number != other.Number || Name != other.Name || View != other.View) return false;
            if (Params.Count != other.Params.Count) return false;
            foreach (var pair in Params)
            {
                string value;
                if (!other.Params.TryGetValue(pair.Key, out value) || value != pair.Value) return false;
            }
            return true;
        }
    }

    public sealed class ShtmFinds
    {
        public string Number = "", Name = "", View = "";
        public bool MatchCase;

        public string Get(string key)
        {
            return key == "number" ? Number : key == "name" ? Name : key == "view" ? View : "";
        }
    }

    /// <summary>One set to make: what the engine runs.</summary>
    public sealed class ShtmBatch
    {
        public int Index;
        public ShtmDupPlan Plan;
        public List<ShtmCore.SheetPreview> SheetRows;
        public ShtmDupOptions Options;
        public Dictionary<string, string> Grouping;
        public string Template = "";
    }

    /// <summary>A line of the source list under a sheet: one view on it and what the run will do to it.</summary>
    public sealed class ShtmSourceLine
    {
        public string Name = "", Action = "", Note = "";
        public List<KeyValuePair<string, bool>> Spans;
    }

    /// <summary>Template-driven duplication: the rules, with no Revit and no WPF (port of shtm_batch.py).</summary>
    public static class ShtmBatchRules
    {
        private static readonly Dictionary<string, string[]> ViewTypes = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "FloorPlan", new[] { "Plans", "Floor Plan" } },
            { "CeilingPlan", new[] { "Plans", "Ceiling Plan" } },
            { "EngineeringPlan", new[] { "Plans", "Structural Plan" } },
            { "AreaPlan", new[] { "Plans", "Area Plan" } },
            { "Section", new[] { "Sections", "Section" } },
            { "Detail", new[] { "Sections", "Detail View" } },
            { "Elevation", new[] { "Elevations", "Elevation" } },
            { "ThreeD", new[] { "3D Views", "3D View" } },
            { "Walkthrough", new[] { "3D Views", "Walkthrough" } },
            { "Rendering", new[] { "3D Views", "Rendering" } },
            { "DraftingView", new[] { "Drafting", "Drafting View" } },
            { "Legend", new[] { "Legends", "Legend" } },
            { "Schedule", new[] { "Schedules", "Schedule" } },
            { "PanelSchedule", new[] { "Schedules", "Panel Schedule" } },
            { "ColumnSchedule", new[] { "Schedules", "Graphical Column Schedule" } },
            { "Report", new[] { "Schedules", "Report" } },
            { "CostReport", new[] { "Schedules", "Cost Report" } },
            { "LoadsReport", new[] { "Schedules", "Loads Report" } },
            { "PresureLossReport", new[] { "Schedules", "Pressure Loss Report" } },
            { "SystemsAnalysisReport", new[] { "Schedules", "Systems Analysis Report" } },
        };

        public const string All = "(all)";
        public const string Leave = "(leave each sheet's own)";
        public const string DefaultFamily = "Plans";
        public static readonly string[] FixedKeys = { "number", "name", "view" };

        public const string ColNumber = "Sheet Number";
        public const string ColName = "Sheet Name";
        public const string ColViews = "Views on sheet";
        public const string ColTemplate = "View Template";
        public const string ColSource = "From sheet";
        public const string ColStatus = "Status";

        private static int uid;

        public static string FamilyOf(string viewType)
        {
            string[] pair;
            return ViewTypes.TryGetValue(viewType ?? "", out pair) ? pair[0] : "Other";
        }

        public static string TypeLabel(string viewType)
        {
            string[] pair;
            return ViewTypes.TryGetValue(viewType ?? "", out pair) ? pair[1] : viewType;
        }

        /// <summary>{view type: [templates]} as one list with family and readable type, by name.</summary>
        public static List<ShtmTemplate> TemplateRecords(Dictionary<string, List<KeyValuePair<long, string>>> grouped)
        {
            var output = new List<ShtmTemplate>();
            foreach (var pair in grouped)
                foreach (var template in pair.Value)
                    output.Add(new ShtmTemplate
                    {
                        Id = template.Key, Name = template.Value, ViewType = pair.Key, Family = FamilyOf(pair.Key), Type = TypeLabel(pair.Key),
                    });
            return output.OrderBy(t => t.Name, ShtmCore.Natural).ThenBy(t => t.Id).ToList();
        }

        public static string DefaultFamilyOf(IEnumerable<ShtmTemplate> templates)
        {
            return templates.Any(t => t.Family == DefaultFamily) ? DefaultFamily : All;
        }

        public static List<ShtmTemplate> FilterTemplates(IEnumerable<ShtmTemplate> templates, string family, string typeName, string needle)
        {
            string[] words = (needle ?? "").Trim().ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var output = new List<ShtmTemplate>();
            foreach (ShtmTemplate template in templates)
            {
                if (!string.IsNullOrEmpty(family) && family != All && template.Family != family) continue;
                if (!string.IsNullOrEmpty(typeName) && typeName != All && template.Type != typeName) continue;
                string text = template.Name.ToLowerInvariant();
                if (words.Any(w => text.IndexOf(w, StringComparison.Ordinal) < 0)) continue;
                output.Add(template);
            }
            return output;
        }

        public static List<string> Families(IEnumerable<ShtmTemplate> templates)
        {
            var output = new List<string> { All };
            output.AddRange(templates.Select(t => t.Family).Distinct().OrderBy(f => f, StringComparer.Ordinal));
            return output;
        }

        public static List<string> TypesIn(IEnumerable<ShtmTemplate> templates, string family)
        {
            var output = new List<string> { All };
            output.AddRange(templates.Where(t => family == null || family == All || t.Family == family).Select(t => t.Type).Distinct()
                                     .OrderBy(f => f, StringComparer.Ordinal));
            return output;
        }

        /// <summary>For every template at once: how many of the (parent) views on the ticked source sheets it would go on.</summary>
        public static Dictionary<long, int> AppliesCounts(IEnumerable<ShtmTemplate> templates, IEnumerable<ShtmSheet> sources,
                                                          IEnumerable<ShtmPlacement> placements, Dictionary<long, ShtmView> views)
        {
            var sourceIds = new HashSet<long>(sources.Select(s => s.Id));
            var seen = new HashSet<long>();
            var perType = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (ShtmPlacement placement in placements)
            {
                if (!sourceIds.Contains(placement.Sheet)) continue;
                ShtmView view;
                if (!views.TryGetValue(placement.View, out view)) continue;
                ShtmView target = view;
                ShtmView parent;
                if (view.Primary != 0 && views.TryGetValue(view.Primary, out parent)) target = parent;
                if (!seen.Add(target.Id)) continue;
                int count;
                perType.TryGetValue(target.Type ?? "", out count);
                perType[target.Type ?? ""] = count + 1;
            }
            var output = new Dictionary<long, int>();
            foreach (ShtmTemplate template in templates)
            {
                int count;
                perType.TryGetValue(template.ViewType, out count);
                output[template.Id] = count;
            }
            return output;
        }

        /// <summary>The value every source sheet has for a parameter, or "" when they differ.</summary>
        public static string SharedValue(IEnumerable<ShtmSheet> sources, string parameter)
        {
            var values = new HashSet<string>(sources.Select(s => s.Value(parameter)), StringComparer.Ordinal);
            return values.Count == 1 ? values.First() : "";
        }

        public static int NextUid()
        {
            return ++uid;
        }

        public static ShtmSetRow NewRow(ShtmTemplate template, IList<ShtmSheet> sources, IEnumerable<string> parameters, ShtmPreset preset)
        {
            var row = new ShtmSetRow
            {
                Uid = NextUid(), TemplateId = template.Id, TemplateName = template.Name, ViewType = template.ViewType, Type = template.Type,
            };
            foreach (string parameter in parameters) row.Params[parameter] = SharedValue(sources, parameter);
            if (preset != null)
            {
                ApplyPreset(row, preset);
                row.FromPreset = true;
            }
            return row;
        }

        public static ShtmSetRow CopyRow(ShtmSetRow row)
        {
            return new ShtmSetRow
            {
                Uid = NextUid(), TemplateId = row.TemplateId, TemplateName = row.TemplateName, ViewType = row.ViewType, Type = row.Type,
                Number = row.Number, Name = row.Name, View = row.View, Params = new Dictionary<string, string>(row.Params, StringComparer.Ordinal),
                FromPreset = row.FromPreset,
            };
        }

        /// <summary>The parameter the preview sorts and groups by first: the one whose name says Series, else the first.</summary>
        public static string SeriesParameter(IList<string> parameters)
        {
            foreach (string name in parameters)
                if (name.ToLowerInvariant().Contains("series")) return name;
            return parameters.Count > 0 ? parameters[0] : "Sheet Number";
        }

        public static List<string> PushColumns(IList<string> parameters, IList<string> nameParams)
        {
            var output = new List<string>();
            foreach (string name in nameParams ?? new List<string>())
                if (!string.IsNullOrEmpty(name) && !parameters.Contains(name) && !output.Contains(name)) output.Add(name);
            return output;
        }

        public static List<string> PreviewColumns(IList<string> parameters, IList<string> nameParams)
        {
            var columns = new List<string> { ColNumber, ColName, ColViews, ColTemplate };
            columns.AddRange(parameters);
            columns.AddRange(PushColumns(parameters, nameParams));
            columns.Add(ColSource);
            columns.Add(ColStatus);
            return columns;
        }

        public static Dictionary<string, string> NamePushValues(string name, IList<string> nameParams, IEnumerable<string> reserved, string delimiter)
        {
            var output = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in ShtmCore.NamePushPlan(name, nameParams, reserved, delimiter)) output[pair.Key] = pair.Value;
            return output;
        }

        public static bool Contains(string text, string find, bool matchCase)
        {
            text = text ?? "";
            find = find ?? "";
            if (find.Length == 0) return false;
            if (matchCase) return text.Contains(find);
            return text.ToLowerInvariant().Contains(find.ToLowerInvariant());
        }

        /// <summary>No find text at all for a set whose replacement is blank, so a blank cell keeps every name as it is.</summary>
        private static string Kept(string find, string replacement)
        {
            return (replacement ?? "").Trim().Length == 0 ? "" : find;
        }

        /// <summary>
        /// Every set to make and every sheet it will make. Sheet numbers and view names are reserved set by set, so they are unique
        /// across every set.
        /// </summary>
        public static List<ShtmBatch> Build(IList<ShtmSheet> sources, IList<ShtmSetRow> rows, ShtmFinds finds, IList<ShtmPlacement> placements,
                                            Dictionary<long, ShtmView> views, ShtmDupOptions options, IList<string> parameters,
                                            IEnumerable<string> existingNumbers, IEnumerable<string> existingViewNames, IList<string> nameParams,
                                            out List<ShtmSheet> records)
        {
            var takenNumbers = new List<string>(existingNumbers ?? Enumerable.Empty<string>());
            var takenViews = new List<string>(existingViewNames ?? Enumerable.Empty<string>());
            bool matchCase = finds.MatchCase;
            var sourceIds = sources.Select(s => s.Id).ToList();
            var byId = new Dictionary<long, ShtmSheet>();
            foreach (ShtmSheet sheet in sources) byId[sheet.Id] = sheet;
            var batches = new List<ShtmBatch>();
            records = new List<ShtmSheet>();

            for (int index = 0; index < rows.Count; index++)
            {
                ShtmSetRow row = rows[index];
                ShtmDupOptions batchOptions = options.Copy();
                batchOptions.Templates = new Dictionary<string, long>(StringComparer.Ordinal) { { row.ViewType, row.TemplateId } };
                batchOptions.ViewMatchCase = matchCase;

                ShtmDupPlan plan = ShtmPlan.BuildPlan(sourceIds, placements, views, batchOptions);
                ShtmPlan.NameThePlan(plan, Kept(finds.View, row.View), row.View, "", matchCase, takenViews);
                foreach (ShtmJob job in plan.Jobs)
                    if (job.Action != ShtmPlan.Reuse) takenViews.Add(job.NewName);

                var rules = new ShtmCore.SheetRules
                {
                    NumberFind = finds.Number, NumberReplace = row.Number, NumberPrefix = "", NameFind = Kept(finds.Name, row.Name),
                    NameReplace = row.Name, NamePrefix = "", MatchCase = matchCase,
                };
                List<ShtmCore.SheetPreview> sheetRows = ShtmCore.PreviewSheets(sources, rules, takenNumbers);
                foreach (ShtmCore.SheetPreview sheetRow in sheetRows)
                {
                    sheetRow.Key = index.ToString(CultureInfo.InvariantCulture) + ":" + sheetRow.Id.ToString(CultureInfo.InvariantCulture);
                    if (!Contains(sheetRow.OldNumber, finds.Number, matchCase))
                    {
                        sheetRow.Status = "bad";
                        sheetRow.Note = "the sheet number find text is not in " + sheetRow.OldNumber;
                    }
                    if ((row.Number ?? "").Trim().Length == 0)
                    {
                        sheetRow.Status = "bad";
                        sheetRow.Note = "this row has no sheet number to replace with";
                    }
                    if (sheetRow.Status != "bad") takenNumbers.Add(sheetRow.NewNumber);
                }

                var grouping = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (string parameter in parameters)
                {
                    string value;
                    row.Params.TryGetValue(parameter, out value);
                    value = value ?? "";
                    if (value.Trim().Length > 0 && value != Leave) grouping[parameter] = value;
                }

                var names = plan.Jobs.ToDictionary(j => j.OldId, j => j.NewName);
                foreach (ShtmCore.SheetPreview sheetRow in sheetRows)
                {
                    ShtmSheet source;
                    if (!byId.TryGetValue(sheetRow.Id, out source)) source = new ShtmSheet();
                    var onSheet = plan.Placements.Where(p => p.Sheet == sheetRow.Id).Select(p =>
                    {
                        string name;
                        return names.TryGetValue(p.View, out name) ? name : "";
                    }).Where(n => !string.IsNullOrEmpty(n)).ToList();
                    var values = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        { ColNumber, sheetRow.NewNumber },
                        { ColName, sheetRow.NewName },
                        { ColViews, onSheet.Count > 0 ? string.Join(", ", onSheet) : "(no views)" },
                        { ColTemplate, row.TemplateName },
                        { ColSource, sheetRow.OldNumber },
                        { ColStatus, sheetRow.Status == "ok" ? "ready" : (!string.IsNullOrEmpty(sheetRow.Note) ? sheetRow.Note : sheetRow.Status) },
                    };
                    Dictionary<string, string> pushed = nameParams != null && nameParams.Count > 0
                        ? NamePushValues(sheetRow.NewName, nameParams, grouping.Keys.ToList(), batchOptions.NameDelimiter)
                        : new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (string parameter in parameters)
                    {
                        string value;
                        if (grouping.TryGetValue(parameter, out value)) values[parameter] = value;
                        else if (pushed.TryGetValue(parameter, out value)) values[parameter] = value;
                        else values[parameter] = source.Value(parameter);
                    }
                    foreach (string parameter in PushColumns(parameters, nameParams))
                    {
                        string value;
                        values[parameter] = pushed.TryGetValue(parameter, out value) ? value : "";
                    }
                    records.Add(new ShtmSheet { Key = sheetRow.Key, Values = values, Status = sheetRow.Status, Batch = index });
                }
                batches.Add(new ShtmBatch
                {
                    Index = index, Plan = plan, SheetRows = sheetRows, Options = batchOptions, Grouping = grouping, Template = row.TemplateName,
                });
            }
            return batches;
        }

        // ====================== cells in the table of sets ======================

        public static List<double> FitWidths(IList<double> defaults, IList<double?> wanted)
        {
            var output = new List<double>();
            for (int i = 0; i < defaults.Count; i++)
            {
                double? need = i < wanted.Count ? wanted[i] : null;
                double width = need == null ? defaults[i] : Math.Max(defaults[i], need.Value);
                output.Add(Math.Truncate(width) + (width == Math.Truncate(width) ? 0 : 1));
            }
            return output;
        }

        public static List<string> CellKeys(IEnumerable<string> parameters)
        {
            var keys = new List<string>(FixedKeys);
            keys.AddRange(parameters);
            return keys;
        }

        public static string CellLabel(string key)
        {
            return key == "number" ? "Sheet number" : key == "name" ? "Sheet name" : key == "view" ? "View name" : key;
        }

        public static bool IsFixed(string key)
        {
            return key == "number" || key == "name" || key == "view";
        }

        public static string CellValue(ShtmSetRow row, string key)
        {
            if (key == "number") return row.Number ?? "";
            if (key == "name") return row.Name ?? "";
            if (key == "view") return row.View ?? "";
            string value;
            return row.Params.TryGetValue(key, out value) ? value ?? "" : "";
        }

        /// <summary>Write one cell. Returns what it held before.</summary>
        public static string SetCell(ShtmSetRow row, string key, string value)
        {
            string old = CellValue(row, key);
            value = value ?? "";
            if (key == "number") row.Number = value;
            else if (key == "name") row.Name = value;
            else if (key == "view") row.View = value;
            else row.Params[key] = value;
            return old;
        }

        /// <summary>Every cell in the rectangle between two cells, row by row - what a shift-click picks.</summary>
        public static List<KeyValuePair<int, string>> CellRange(KeyValuePair<int, string> anchor, KeyValuePair<int, string> target, IList<string> keys)
        {
            if (!keys.Contains(anchor.Value) || !keys.Contains(target.Value)) return new List<KeyValuePair<int, string>> { target };
            int a = keys.IndexOf(anchor.Value), b = keys.IndexOf(target.Value);
            int first = Math.Min(a, b), last = Math.Max(a, b);
            var output = new List<KeyValuePair<int, string>>();
            for (int row = Math.Min(anchor.Key, target.Key); row <= Math.Max(anchor.Key, target.Key); row++)
                for (int k = first; k <= last; k++) output.Add(new KeyValuePair<int, string>(row, keys[k]));
            return output;
        }

        public sealed class Undo
        {
            public int Row;
            public string Key, Old;
        }

        public static List<Undo> ApplyValue(IList<ShtmSetRow> rows, IEnumerable<KeyValuePair<int, string>> cells, string value)
        {
            var undo = new List<Undo>();
            foreach (var cell in cells)
            {
                if (cell.Key < 0 || cell.Key >= rows.Count) continue;
                if (CellValue(rows[cell.Key], cell.Value) == value) continue;
                undo.Add(new Undo { Row = cell.Key, Key = cell.Value, Old = SetCell(rows[cell.Key], cell.Value, value) });
            }
            return undo;
        }

        /// <summary>Each picked column filled down from its top picked cell as a series, the way Ctrl+E does.</summary>
        public static List<Undo> FillSeriesCells(IList<ShtmSetRow> rows, IEnumerable<KeyValuePair<int, string>> cells)
        {
            var undo = new List<Undo>();
            var byKey = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            var order = new List<string>();
            foreach (var cell in cells)
            {
                if (cell.Key < 0 || cell.Key >= rows.Count) continue;
                List<int> list;
                if (!byKey.TryGetValue(cell.Value, out list))
                {
                    byKey[cell.Value] = list = new List<int>();
                    order.Add(cell.Value);
                }
                list.Add(cell.Key);
            }
            foreach (string key in order)
            {
                var indexes = byKey[key].Distinct().OrderBy(i => i).ToList();
                if (indexes.Count < 2) continue;
                string seed = CellValue(rows[indexes[0]], key);
                List<string> plan = ShtmFill.FillSeries(new[] { seed }, indexes.Count - 1, true);
                for (int offset = 0; offset < indexes.Count - 1; offset++)
                {
                    int rowIndex = indexes[offset + 1];
                    if (CellValue(rows[rowIndex], key) == plan[offset]) continue;
                    undo.Add(new Undo { Row = rowIndex, Key = key, Old = SetCell(rows[rowIndex], key, plan[offset]) });
                }
            }
            return undo;
        }

        public static string SelectionLabel(IList<KeyValuePair<int, string>> cells)
        {
            if (cells.Count == 0) return "";
            var keys = cells.Select(c => c.Value).Distinct().ToList();
            string count = ShtmCore.Plural(cells.Count, "cell");
            if (keys.Count == 1) return count + " in " + CellLabel(keys[0]);
            return count + " across " + ShtmCore.Plural(keys.Count, "column");
        }

        // ====================== view template presets ======================

        public static ShtmPreset PresetFromRow(ShtmSetRow row, IEnumerable<string> parameters)
        {
            var preset = new ShtmPreset();
            foreach (string key in FixedKeys) preset.SetFixed(key, CellValue(row, key).Trim());
            foreach (string parameter in parameters)
            {
                string value;
                row.Params.TryGetValue(parameter, out value);
                value = (value ?? "").Trim();
                if (value.Length > 0 && value != Leave) preset.Params[parameter] = value;
            }
            return preset;
        }

        /// <summary>
        /// Update a preset with what this project shows of it - and only that: values for parameters this project does not have are
        /// kept from the old one.
        /// </summary>
        public static ShtmPreset MergePreset(ShtmPreset old, ShtmPreset fresh, IEnumerable<string> parameters)
        {
            var merged = new ShtmPreset();
            foreach (string key in FixedKeys)
            {
                string value = (fresh != null ? fresh.Fixed(key) : "").Trim();
                if (value.Length > 0) merged.SetFixed(key, value);
            }
            var managed = new HashSet<string>(parameters ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            if (old != null)
                foreach (var pair in old.Params)
                    if (!managed.Contains(pair.Key) && (pair.Value ?? "").Trim().Length > 0) merged.Params[pair.Key] = pair.Value;
            if (fresh != null)
                foreach (var pair in fresh.Params)
                    if (managed.Contains(pair.Key) && (pair.Value ?? "").Trim().Length > 0) merged.Params[pair.Key] = pair.Value.Trim();
            return merged;
        }

        public static bool PresetIsEmpty(ShtmPreset preset)
        {
            if (preset == null) return true;
            if (FixedKeys.Any(k => preset.Fixed(k).Trim().Length > 0)) return false;
            return !preset.Params.Values.Any(v => (v ?? "").Trim().Length > 0);
        }

        /// <summary>Fill a row from a preset: only what the preset holds, and only parameters the row has.</summary>
        public static void ApplyPreset(ShtmSetRow row, ShtmPreset preset)
        {
            foreach (string key in FixedKeys)
            {
                string value = preset.Fixed(key).Trim();
                if (value.Length > 0) SetCell(row, key, value);
            }
            foreach (var pair in preset.Params)
            {
                string value = (pair.Value ?? "").Trim();
                if (value.Length > 0 && row.Params.ContainsKey(pair.Key)) row.Params[pair.Key] = value;
            }
        }

        public static string PresetSummary(ShtmPreset preset, IList<string> parameters)
        {
            if (PresetIsEmpty(preset)) return "(empty)";
            var parts = new List<string>();
            foreach (string key in FixedKeys)
            {
                string value = preset.Fixed(key).Trim();
                if (value.Length > 0) parts.Add(CellLabel(key) + " \u2192 " + value);
            }
            var order = new List<string>(parameters ?? new List<string>());
            order.AddRange(preset.Params.Keys.Where(p => !order.Contains(p)).OrderBy(p => p, StringComparer.Ordinal));
            foreach (string parameter in order)
            {
                string value;
                preset.Params.TryGetValue(parameter, out value);
                value = (value ?? "").Trim();
                if (value.Length > 0) parts.Add(ShtmCore.ShortName(parameter) + ": " + value);
            }
            return string.Join("   \u00B7   ", parts);
        }

        /// <summary>The settings value back into {template name: preset}; anything that does not read is dropped.</summary>
        public static Dictionary<string, ShtmPreset> PresetsFromText(string text)
        {
            var output = new Dictionary<string, ShtmPreset>(StringComparer.Ordinal);
            object raw;
            try
            {
                string body = (text ?? "").Trim();
                raw = ShtmJson.Parse(body.Length > 0 ? body : "{}");
            }
            catch (Exception)
            {
                return output;
            }
            var map = raw as Dictionary<string, object>;
            if (map == null) return output;
            foreach (var pair in map)
            {
                var entry = pair.Value as Dictionary<string, object>;
                if (entry == null) continue;
                var preset = new ShtmPreset();
                foreach (string key in FixedKeys)
                {
                    object value;
                    if (entry.TryGetValue(key, out value) && ShtmJson.Truthy(value)) preset.SetFixed(key, ShtmJson.Text(value));
                }
                object parameters;
                var paramMap = entry.TryGetValue("params", out parameters) ? parameters as Dictionary<string, object> : null;
                if (paramMap != null)
                    foreach (var p in paramMap)
                        if (ShtmJson.Truthy(p.Value)) preset.Params[p.Key] = ShtmJson.Text(p.Value);
                if (!PresetIsEmpty(preset)) output[pair.Key] = preset;
            }
            return output;
        }

        public static string PresetsToText(Dictionary<string, ShtmPreset> presets)
        {
            var clean = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in presets ?? new Dictionary<string, ShtmPreset>())
            {
                if (PresetIsEmpty(pair.Value)) continue;
                var entry = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (string key in FixedKeys)
                    if (pair.Value.Fixed(key).Length > 0) entry[key] = pair.Value.Fixed(key);
                entry["params"] = pair.Value.Params.ToDictionary(p => p.Key, p => (object)p.Value, StringComparer.Ordinal);
                clean[pair.Key] = entry;
            }
            return ShtmJson.Write(clean);
        }

        // ====================== each row's own status ======================

        /// <summary>For every row: ("ok" | "todo" | "bad", the one line to show under it).</summary>
        public static List<KeyValuePair<string, string>> RowStates(IList<ShtmSetRow> rows, IList<ShtmSheet> records, ShtmFinds finds)
        {
            var output = new List<KeyValuePair<string, string>>();
            for (int index = 0; index < rows.Count; index++)
            {
                ShtmSetRow row = rows[index];
                var mine = records.Where(r => r.Batch == index).ToList();
                if ((row.Number ?? "").Trim().Length == 0)
                {
                    output.Add(new KeyValuePair<string, string>("todo", "type what the sheet numbers' find text becomes"));
                    continue;
                }
                if ((finds.Number ?? "").Trim().Length == 0)
                {
                    output.Add(new KeyValuePair<string, string>("todo", "set the sheet number find text on the left"));
                    continue;
                }
                var bad = mine.Where(r => r.Status == "bad").ToList();
                if (bad.Count > 0)
                {
                    output.Add(new KeyValuePair<string, string>("bad", ShtmCore.Plural(bad.Count, "sheet") + " - " + bad[0].Value(ColStatus)));
                    continue;
                }
                if (mine.Count == 0)
                {
                    output.Add(new KeyValuePair<string, string>("todo", "tick some source sheets"));
                    continue;
                }
                ShtmSheet first = mine[0];
                output.Add(new KeyValuePair<string, string>("ok", first.Value(ColSource) + "  \u2192  " + first.Value(ColNumber) + "     " +
                                                                   first.Value(ColName)));
            }
            return output;
        }

        /// <summary>Why Next should stay dark, or nothing when it can light up.</summary>
        public static List<string> Readiness(IList<ShtmSheet> sources, IList<ShtmSetRow> rows, ShtmFinds finds, IList<ShtmSheet> records)
        {
            var reasons = new List<string>();
            if (sources.Count == 0) reasons.Add("tick at least one source sheet");
            if ((finds.Number ?? "").Trim().Length == 0) reasons.Add("say what text to find in the sheet numbers");
            if (rows.Count == 0) reasons.Add("add at least one view template to Sets to create");
            var empty = rows.Where(r => (r.Number ?? "").Trim().Length == 0).Select(r => r.TemplateName).ToList();
            if (empty.Count > 0)
                reasons.Add("give " + string.Join(", ", empty.Take(3)) + (empty.Count > 3 ? "..." : "") + " a sheet number to replace with");
            var bad = records.Where(r => r.Status == "bad").ToList();
            if (bad.Count > 0 && empty.Count == 0)
                reasons.Add(ShtmCore.Plural(bad.Count, "sheet") + " would clash or not change - " + bad[0].Value(ColStatus));
            return reasons;
        }

        /// <summary>The first source sheet run through the first row: one worked example under the find boxes.</summary>
        public static string Example(IList<ShtmSheet> sources, IList<ShtmSetRow> rows, ShtmFinds finds)
        {
            if (sources.Count == 0 || rows.Count == 0) return "";
            ShtmSheet source = sources[0];
            ShtmSetRow row = rows[0];
            string number = ShtmCore.ApplyFindReplace(source.Number, finds.Number, row.Number, finds.MatchCase);
            string name = ShtmCore.ApplyFindReplace(source.Name, Kept(finds.Name, row.Name), row.Name, finds.MatchCase);
            return "e.g.  " + source.Number + "  \u2192  " + number + "\n       " + source.Name + "  \u2192  " + name;
        }

        private static readonly Dictionary<string, string> KindWords = new Dictionary<string, string>
        {
            { "legend", "legend" }, { "schedule", "schedule" }, { "drafting", "drafting view" },
        };

        /// <summary>Every view on a source sheet, in name order, with what the run will do to it (the first `most`, and how many more).</summary>
        public static List<ShtmSourceLine> SourceViewLines(long sheetId, IEnumerable<ShtmPlacement> placements, Dictionary<long, ShtmView> views,
                                                           ShtmDupOptions options, string find, bool matchCase, out int more, int most = 6)
        {
            var onSheet = new List<ShtmView>();
            foreach (ShtmPlacement placed in placements)
            {
                if (placed.Sheet != sheetId) continue;
                ShtmView view;
                if (views.TryGetValue(placed.View, out view)) onSheet.Add(view);
            }
            onSheet = onSheet.OrderBy(v => v.Name ?? "", ShtmCore.Natural).ToList();
            var lines = new List<ShtmSourceLine>();
            foreach (ShtmView view in onSheet)
            {
                string action = ShtmPlan.Classify(view, options);
                string name = view.Name ?? "";
                string kind;
                if (!KindWords.TryGetValue(view.Kind ?? "", out kind)) kind = "";
                var line = new ShtmSourceLine { Name = name, Action = action };
                if (action == ShtmPlan.Skip)
                {
                    line.Note = (kind.Length > 0 ? kind : "view") + " - left off";
                    line.Spans = new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(name, false) };
                }
                else if (action == ShtmPlan.Reuse)
                {
                    line.Note = (kind.Length > 0 ? kind : "view") + " - placed again as it is";
                    line.Spans = new List<KeyValuePair<string, bool>> { new KeyValuePair<string, bool>(name, false) };
                }
                else
                {
                    if (action == ShtmPlan.Dependent)
                    {
                        ShtmView parent;
                        line.Note = "dependent - a copy of " + (views.TryGetValue(view.Primary, out parent) ? parent.Name : "its parent") + " comes too";
                    }
                    else
                    {
                        line.Note = kind;
                    }
                    line.Spans = ShtmCore.HighlightSpans(name, find, matchCase);
                }
                lines.Add(line);
            }
            more = Math.Max(0, lines.Count - most);
            return lines.Take(most).ToList();
        }

        /// <summary>For every set: the first view whose name changes, before and after, and how many more change.</summary>
        public static List<string> ViewExamples(IList<ShtmSetRow> rows, IList<ShtmBatch> batches)
        {
            var byIndex = new Dictionary<int, ShtmBatch>();
            foreach (ShtmBatch batch in batches) byIndex[batch.Index] = batch;
            var output = new List<string>();
            for (int index = 0; index < rows.Count; index++)
            {
                ShtmBatch batch;
                if (!byIndex.TryGetValue(index, out batch))
                {
                    output.Add("");
                    continue;
                }
                var changed = batch.Plan.Jobs.Where(j => j.Action != ShtmPlan.Reuse && !string.IsNullOrEmpty(j.NewName) && j.NewName != j.Name).ToList();
                if (changed.Count == 0)
                {
                    output.Add("views keep their names");
                    continue;
                }
                string text = "view  " + changed[0].Name + "  \u2192  " + changed[0].NewName;
                if (changed.Count > 1) text += "     +" + (changed.Count - 1) + " more";
                output.Add(text);
            }
            return output;
        }

        // ====================== saved text to find ======================

        public static Dictionary<string, ShtmFinds> FindPresetsFromText(string text)
        {
            var output = new Dictionary<string, ShtmFinds>(StringComparer.Ordinal);
            object raw;
            try
            {
                string body = (text ?? "").Trim();
                raw = ShtmJson.Parse(body.Length > 0 ? body : "{}");
            }
            catch (Exception)
            {
                return output;
            }
            var map = raw as Dictionary<string, object>;
            if (map == null) return output;
            foreach (var pair in map)
            {
                var entry = pair.Value as Dictionary<string, object>;
                if (entry == null || pair.Key.Trim().Length == 0) continue;
                Func<string, string> get = key =>
                {
                    object value;
                    return entry.TryGetValue(key, out value) && ShtmJson.Truthy(value) ? ShtmJson.Text(value) : "";
                };
                object matchCase;
                var preset = new ShtmFinds
                {
                    Number = get("number"), Name = get("name"), View = get("view"),
                    MatchCase = entry.TryGetValue("match_case", out matchCase) && ShtmJson.Truthy(matchCase),
                };
                if (preset.Number.Length > 0 || preset.Name.Length > 0 || preset.View.Length > 0) output[pair.Key.Trim()] = preset;
            }
            return output;
        }

        public static string FindPresetsToText(Dictionary<string, ShtmFinds> presets)
        {
            var clean = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in presets)
            {
                ShtmFinds entry = pair.Value;
                if (entry.Number.Length == 0 && entry.Name.Length == 0 && entry.View.Length == 0) continue;
                clean[pair.Key] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "match_case", entry.MatchCase }, { "name", entry.Name }, { "number", entry.Number }, { "view", entry.View },
                };
            }
            return ShtmJson.Write(clean);
        }
    }
}
