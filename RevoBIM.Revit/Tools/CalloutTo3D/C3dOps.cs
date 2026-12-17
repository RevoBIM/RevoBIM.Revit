using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.CalloutTo3D
{
    /// <summary>Deletes warnings so a run cannot stop on a dialog.</summary>
    internal sealed class WarningSwallower : IFailuresPreprocessor
    {
        public int Deleted;

        public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
        {
            try
            {
                foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
                {
                    if (failure.GetSeverity() != FailureSeverity.Warning) continue;
                    accessor.DeleteWarning(failure);
                    Deleted += 1;
                }
            }
            catch (Exception)
            {
            }
            return FailureProcessingResult.Continue;
        }
    }

    /// <summary>What the run did: failures, warnings and notes, each logged as it is said. Port of c3d_ops.Results.</summary>
    public sealed class C3dResults
    {
        public List<string> Failures = new List<string>();
        public List<string> Warnings = new List<string>();
        public List<string> Notes = new List<string>();
        /// <summary>(number, name, views placed)</summary>
        public List<Tuple<string, string, int>> Sheets = new List<Tuple<string, string, int>>();
        public List<ElementId> SheetIds = new List<ElementId>();
        public List<string> Review = new List<string>();
        public double? LearnedSign;
        public int Views;

        public void Fail(string text)
        {
            Failures.Add(text);
            C3dCore.Log("FAIL  " + text);
        }

        public void Warn(string text)
        {
            Warnings.Add(text);
            C3dCore.Log("WARN  " + text);
        }

        public void Note(string text)
        {
            Notes.Add(text);
            C3dCore.Log("      " + text);
        }

        public bool NeedsALook { get { return Failures.Count > 0 || Warnings.Count > 0; } }

        public List<string> Lines()
        {
            var output = new List<string>();
            if (Sheets.Count > 0)
            {
                output.Add("Sheets created");
                foreach (var sheet in Sheets)
                    output.Add("    " + sheet.Item1 + "   " + sheet.Item2 + "   (" + sheet.Item3 + " views placed)" +
                               (Review.Contains(sheet.Item1) ? "   *** NEEDS A MANUAL REVIEW ***" : ""));
                output.Add("");
            }
            if (Review.Count > 0)
            {
                output.Add("These sheets have sections below their bottom edge and need a look by hand:");
                foreach (string number in Review) output.Add("    " + number);
                output.Add("");
            }
            output.Add(Views + " views created on " + Sheets.Count + " sheet(s)");
            if (Failures.Count > 0)
            {
                output.Add("");
                output.Add("Not done");
                output.AddRange(Failures.Select(line => "    " + line));
            }
            if (Warnings.Count > 0)
            {
                output.Add("");
                output.Add("Worth a look");
                output.AddRange(Warnings.Select(line => "    " + line));
            }
            if (Notes.Count > 0)
            {
                output.Add("");
                output.Add("Notes");
                output.AddRange(Notes.Select(line => "    " + line));
            }
            List<string> seen = C3dOps.SuppressedDialogs();
            if (seen.Count > 0)
            {
                output.Add("");
                output.Add("Revit dialogs answered during the run: " + string.Join(", ", seen));
            }
            return output;
        }
    }

    /// <summary>
    /// Callout to 3D - every write to the model. Port of c3d_ops.py. One TransactionGroup covers the run; each sheet
    /// takes two transactions inside it (make, then place), so a group Revit refuses is rolled back and named.
    /// </summary>
    public static class C3dOps
    {
        // ------------------------------------------------------------------ noise suppression

        private static bool _dialogHooked;
        private static bool _dialogActive;
        private static readonly List<string> DialogSeen = new List<string>();

        private static void OnDialog(object sender, DialogBoxShowingEventArgs args)
        {
            if (!_dialogActive) return;
            try
            {
                DialogSeen.Add(args.DialogId ?? "");
            }
            catch (Exception)
            {
            }
            try
            {
                args.OverrideResult(1);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Hooked once and switched with a flag.</summary>
        public static void HookDialogs(UIApplication uiapp)
        {
            if (_dialogHooked) return;
            try
            {
                uiapp.DialogBoxShowing += OnDialog;
                _dialogHooked = true;
            }
            catch (Exception err)
            {
                C3dCore.Log("dialog hook failed: " + err.Message);
            }
        }

        public static void Dialogs(bool active)
        {
            _dialogActive = active;
            if (active) DialogSeen.Clear();
        }

        public static List<string> SuppressedDialogs() { return new List<string>(DialogSeen); }

        // ------------------------------------------------------------------ the plan

        /// <summary>The view template on the callout - the discipline the sheet is named after; else the parent view's name.</summary>
        public static string CalloutTemplateName(Document doc, C3dRow row)
        {
            if (row.View != null)
            {
                try
                {
                    ElementId tid = row.View.ViewTemplateId;
                    if (tid != null && tid.Value > 0) return C3dModel.NameOf(doc.GetElement(tid));
                }
                catch (Exception)
                {
                }
            }
            return row.ParentName ?? "";
        }

        /// <summary>A view range checked before it is trusted: between 100 mm and 30 m tall.</summary>
        public static bool SaneBand(double[] band, double mostMm = 30000.0, double leastMm = 100.0)
        {
            if (band == null || band.Length < 2) return false;
            double span = band[1] - band[0];
            return leastMm <= span && span <= mostMm;
        }

        /// <summary>The bottom and top of everything made for one callout, in mm: the 3D section box and every section share it.</summary>
        public static double[] BandFor(C3dRow row, Dictionary<string, string> settings)
        {
            double level = row.LevelMm;
            string rule = C3dCore.Get(settings, "3d_top_rule", "view_range");
            if (C3dCore.Get(settings, "sec_top_rule", "match_3d") != "match_3d") rule = C3dCore.Get(settings, "sec_top_rule", rule);

            double below = C3dCore.GetFloat(settings, "3d_bottom_offset_mm", 50.0);
            double topOffset = C3dCore.GetFloat(settings, "3d_top_offset_mm", -200.0);
            if (rule.Trim().ToLowerInvariant() == "view_range")
            {
                double[] found = row.RangeMm;
                if (found != null && SaneBand(found)) return OffsetBand(found[0], found[1], below, topOffset);
                rule = "next_level";
            }

            double baseMm = level - C3dCore.GetFloat(settings, "3d_bottom_offset_mm", 50.0);
            double top = C3dGeom.TopZMm(rule, level, row.NextLevelMm, C3dCore.GetFloat(settings, "3d_top_fixed_mm", 4000.0),
                                        C3dCore.GetFloat(settings, "3d_top_offset_mm", -300.0));
            return new[] { baseMm, top };
        }

        /// <summary>The band the sections cut over: the 3D's, opened up by the section offsets; never less than 100 mm.</summary>
        public static double[] SectionBand(C3dRow row, Dictionary<string, string> settings, double[] band = null)
        {
            double[] b = band ?? BandFor(row, settings);
            double below = C3dCore.GetFloat(settings, "sec_below_mm", 0.0);
            double above = C3dCore.GetFloat(settings, "sec_above_mm", 0.0);
            double low = b[0] - below, high = b[1] + above;
            if (high - low < 100.0)
            {
                double middle = (b[0] + b[1]) / 2.0;
                low = middle - 50.0;
                high = middle + 50.0;
            }
            return new[] { low, high };
        }

        private static double[] OffsetBand(double baseMm, double top, double below, double topOffset)
        {
            double low = baseMm - below, high = top + topOffset;
            if (high - low < 100.0) return new[] { baseMm, top };
            return new[] { low, high };
        }

        /// <summary>Exactly what the run will create, worked out before anything is written.</summary>
        public static List<PlanGroup> BuildPlan(Document doc, IList<C3dRow> rows, Dictionary<string, string> settings)
        {
            HashSet<string> takenViews, takenSheets, takenNumbers;
            C3dModel.ExistingNames(doc, out takenViews, out takenSheets, out takenNumbers);
            var detailCounts = new Dictionary<string, int>();
            var groups = new List<PlanGroup>();
            string groupRule = C3dCore.Get(settings, "sheet_group_rule", "per_callout").ToLowerInvariant();

            var ordered = new Dictionary<string, List<C3dRow>>();
            foreach (C3dRow row in rows)
            {
                string key = groupRule == "per_level" ? row.LevelName : (!string.IsNullOrEmpty(row.Group) ? row.Group : row.Name);
                key = key ?? "";
                List<C3dRow> list;
                if (!ordered.TryGetValue(key, out list))
                {
                    list = new List<C3dRow>();
                    ordered[key] = list;
                }
                list.Add(row);
            }

            string kind3d = Or(C3dCore.Get(settings, "kind_token_3d"), "3D");
            string kindSection = Or(C3dCore.Get(settings, "kind_token_section"), "Section");
            string viewPattern = Or(C3dCore.Get(settings, "view_name_pattern"), C3dCore.Defaults["view_name_pattern"]);
            string abbrevSource = C3dCore.Get(settings, "abbrev_source", "callout").ToLowerInvariant();

            foreach (string key in ordered.Keys.OrderBy(text => text.ToLowerInvariant(), StringComparer.Ordinal))
            {
                List<C3dRow> members = ordered[key];
                C3dRow first = members[0];
                string levelName = C3dCore.LevelToken(first.LevelName, settings);

                string templateName = CalloutTemplateName(doc, first);
                if (abbrevSource != "callout" || string.IsNullOrEmpty(templateName))
                    templateName = Or(C3dCore.Get(settings, "3d_template"), templateName);
                string abbrev = C3dCore.AbbreviateTemplate(templateName, settings);

                var entry = new PlanGroup
                {
                    Key = key,
                    Rows = members,
                    LevelName = levelName,
                    Abbrev = abbrev,
                    TemplateName = templateName,
                    Size = Or(first.Size, C3dCore.Get(settings, "sheet_size_default", "A1")),
                };

                foreach (C3dRow row in members)
                {
                    var tokens = new Dictionary<string, string> { { "level", levelName }, { "abbrev", abbrev }, { "callout", row.Name }, { "kind", kind3d } };
                    string name3d = C3dCore.UniqueName(viewPattern, tokens, takenViews);
                    entry.Views.Add(new PlanView { Kind = "3d", Row = row, Name = name3d });

                    row.Band = BandFor(row, settings);
                    double[] cut = SectionBand(row, settings, row.Band);
                    row.SectionBand = cut;

                    List<SectionSpec> frames = C3dGeom.SectionFrames(
                        C3dGeom.ExtentsMm(row.Frame, 0.0) ?? new[] { 0.0, 0.0, 0.0, 0.0 },
                        row.XCount, row.YCount, cut[0], cut[1],
                        C3dCore.GetFloat(settings, "sec_side_margin_mm", 250.0),
                        row.FlipX, row.FlipY, row.Flips, row.Cuts);
                    foreach (SectionSpec spec in frames)
                    {
                        var tokensSection = new Dictionary<string, string>(tokens);
                        tokensSection["kind"] = kindSection + " " + spec.Label;
                        tokensSection["axis"] = spec.Axis;
                        string name = C3dCore.UniqueName(viewPattern, tokensSection, takenViews);
                        entry.Views.Add(new PlanView { Kind = "section", Row = row, Name = name, Spec = spec });
                    }

                    if (C3dCore.GetBool(settings, "rename_callouts", true))
                    {
                        bool changed;
                        string newName = C3dCore.CalloutNewName(row.Name, levelName, settings, takenViews, out changed);
                        if (changed) entry.Renames.Add(new KeyValuePair<string, string>(row.Key.ToString(C3dCore.Inv), newName));
                    }
                }

                var sheetTokens = new Dictionary<string, string> { { "level", levelName }, { "abbrev", abbrev }, { "callout", first.Name } };
                entry.SheetNumber = C3dCore.SheetNumberFor(Or(C3dCore.Get(settings, "sheet_number_pattern"), C3dCore.Defaults["sheet_number_pattern"]),
                                                           sheetTokens, takenNumbers, C3dCore.GetInt(settings, "sheet_number_start", 1));
                entry.SheetName = C3dCore.SheetNameFor(Or(C3dCore.Get(settings, "sheet_name_pattern"), C3dCore.Defaults["sheet_name_pattern"]),
                                                       sheetTokens, detailCounts);
                if (takenSheets.Contains(entry.SheetName.Trim().ToLowerInvariant())) entry.Notes.Add("a sheet is already called " + entry.SheetName);
                takenSheets.Add(entry.SheetName.Trim().ToLowerInvariant());

                groups.Add(entry);
            }
            return groups;
        }

        private static string Or(string value, string fallback) { return string.IsNullOrEmpty(value) ? fallback : value; }

        private static C3dRow RowOf(PlanGroup entry, string key)
        {
            return entry.Rows.FirstOrDefault(r => r.Key.ToString(C3dCore.Inv) == key);
        }

        /// <summary>The 'here is what Apply will do' list.</summary>
        public static List<string> PlanLines(IList<PlanGroup> groups)
        {
            var lines = new List<string>();
            var none = new Dictionary<string, string>();
            foreach (PlanGroup entry in groups)
            {
                lines.Add("Sheet  " + entry.SheetNumber + "  -  " + entry.SheetName + "   (" + entry.Size + ")");
                foreach (C3dRow row in entry.Rows)
                {
                    CropFrame frame = row.Frame;
                    double[] band = row.Band ?? BandFor(row, none);
                    double baseMm = band[0], top = band[1];
                    if (frame != null)
                    {
                        double[] centre = frame.Centre ?? new[] { 0.0, 0.0 };
                        lines.Add("    " + row.Name);
                        lines.Add("        level        " + (string.IsNullOrEmpty(row.LevelName) ? "NONE FOUND" : row.LevelName) + " at " + C3dCore.F0(row.LevelMm) + "mm");
                        lines.Add("        callout      " + C3dCore.F0(frame.HalfX * 2.0) + " x " + C3dCore.F0(frame.HalfY * 2.0) + "mm, centred at " +
                                  C3dCore.F0(centre[0]) + ", " + C3dCore.F0(centre[1]) + (frame.Rotated ? ", rotated" : "") + "   (read from the " +
                                  (frame.Source ?? "crop box") + ")");
                        double[] cut = row.SectionBand ?? new[] { baseMm, top };
                        string range = row.RangeMm != null ? "   (the callout's view range)" : "";
                        if (Math.Round(cut[0]) == Math.Round(baseMm) && Math.Round(cut[1]) == Math.Round(top))
                        {
                            lines.Add("        box and cuts " + C3dCore.F0(baseMm) + "mm to " + C3dCore.F0(top) + "mm" + range);
                        }
                        else
                        {
                            lines.Add("        3D box       " + C3dCore.F0(baseMm) + "mm to " + C3dCore.F0(top) + "mm" + range);
                            lines.Add("        sections     " + C3dCore.F0(cut[0]) + "mm to " + C3dCore.F0(cut[1]) + "mm   (" + C3dCore.F0(baseMm - cut[0]) +
                                      " below, " + C3dCore.F0(cut[1] - top) + " above)");
                        }
                    }
                    else
                    {
                        lines.Add("    " + row.Name + "   NO CROP BOX - nothing can be built from it");
                    }
                }
                foreach (var rename in entry.Renames)
                {
                    C3dRow row = RowOf(entry, rename.Key);
                    lines.Add("    rename callout   " + (row != null ? row.Name : "") + "  ->  " + rename.Value);
                }
                foreach (PlanView item in entry.Views)
                {
                    if (item.Kind == "3d") lines.Add("    new 3D           " + item.Name);
                    else lines.Add("    new section      " + item.Name + "   (" + item.Spec.Axis + " axis, depth " + C3dCore.F0(item.Row.DepthMm) + "mm)");
                }
                foreach (string note in entry.Notes) lines.Add("    note             " + note);
            }
            return lines;
        }

        // ------------------------------------------------------------------ the writes

        /// <summary>The run's shared state. Port of the ctx dict of c3d_ops.run.</summary>
        internal sealed class RunContext
        {
            public Dictionary<string, string> Settings;
            public C3dResults Results;
            public double SectionSign = -1.0;
            public bool SectionChecked;
            public Dictionary<string, string> TitleBlocks;
            public ViewFamilyType Vft3D;
            public ViewFamilyType VftSection;
            public ElementId Template3D;
            public ElementId TemplateSection;
            public Element VpCallout;
            public Element Vp3D;
            public Element VpSection;
            public HashSet<string> ScaleHeld = new HashSet<string>();
            public bool RoomTagRead;
            public ElementId RoomTagType;
            public List<Room> Rooms;
            public bool RoomTagSaid;
        }

        /// <summary>A view made by the run, and how to find it again after the commit.</summary>
        internal sealed class MadeView
        {
            public PlanView Item;
            public View View;
            public ElementId ViewId;
        }

        private static bool SetTemplate(View view, ElementId templateId, C3dResults results, string what)
        {
            if (templateId == null || templateId.Value <= 0) return false;
            try
            {
                view.ViewTemplateId = templateId;
                bool landed;
                try
                {
                    landed = view.ViewTemplateId.Value == templateId.Value;
                }
                catch (Exception)
                {
                    landed = true;
                }
                if (!landed) results.Warn(what + ": the view template would not take");
                return landed;
            }
            catch (Exception err)
            {
                results.Warn(what + ": view template refused - " + err.Message);
                return false;
            }
        }

        /// <summary>Set a view's scale and prove it landed; a template holding it is named.</summary>
        private static void SetScale(View view, int wanted, C3dResults results, string what)
        {
            if (wanted <= 0) return;
            try
            {
                view.Scale = wanted;
            }
            catch (Exception err)
            {
                results.Warn(what + ": the scale would not go to 1:" + wanted + " - " + err.Message);
                return;
            }
            int landed;
            try
            {
                landed = view.Scale;
            }
            catch (Exception)
            {
                return;
            }
            if (landed == wanted) return;
            string holder = "";
            try
            {
                Element template = view.Document.GetElement(view.ViewTemplateId);
                if (template != null) holder = ", which its template '" + C3dModel.NameOf(template) + "' is holding";
            }
            catch (Exception)
            {
                holder = "";
            }
            results.Warn(what + ": asked for 1:" + wanted + " and it came back 1:" + landed + holder);
        }

        /// <summary>The scale asked for under `key`, unless the template holds it (then said once per run per kind).</summary>
        private static bool ScaleWhereFree(Document doc, RunContext ctx, View view, string key, int fallback, string name)
        {
            C3dResults results = ctx.Results;
            int own = C3dCore.ParseScale(C3dCore.Get(ctx.Settings, key));
            if (own > 0 && C3dModel.TemplateControlsScale(doc, view))
            {
                if (ctx.ScaleHeld.Add(key))
                {
                    Element template = doc.GetElement(view.ViewTemplateId);
                    results.Note("the " + C3dCore.ScaleKind(key) + " views kept their template's scale rather than " + C3dCore.ScaleText(own) + " - '" +
                                 C3dModel.NameOf(template) + "' holds the scale");
                }
                return false;
            }
            int wanted = own > 0 ? own : fallback;
            if (wanted > 0) SetScale(view, wanted, results, name);
            return own > 0;
        }

        private static int RuleScale(Dictionary<string, string> settings, C3dRow row)
        {
            if (C3dCore.Get(settings, "view_scale_rule", "match_callout").ToLowerInvariant() == "fixed") return C3dCore.GetInt(settings, "view_scale_fixed", 50);
            return row.Scale;
        }

        private static void Rename(View view, string name, C3dResults results)
        {
            try
            {
                view.Name = C3dCore.CleanName(name);
            }
            catch (Exception err)
            {
                results.Warn(name + ": could not be named - " + err.Message);
            }
        }

        internal static View Make3D(Document doc, RunContext ctx, C3dRow row, string name)
        {
            Dictionary<string, string> settings = ctx.Settings;
            C3dResults results = ctx.Results;
            CropFrame frame = row.Frame;
            if (frame == null)
            {
                results.Fail(row.Name + ": the callout has no crop box to read");
                return null;
            }
            ViewFamilyType vft = ctx.Vft3D;
            if (vft == null)
            {
                results.Fail("no 3D view family type in the project");
                return null;
            }

            View3D view = View3D.CreateIsometric(doc, vft.Id);
            Rename(view, name, results);
            SetTemplate(view, ctx.Template3D, results, name);

            double[] band = row.Band ?? BandFor(row, settings);
            double baseMm = band[0], top = band[1];

            double cropZ = frame.Z;
            if (!(baseMm - 1.0 <= cropZ && cropZ <= top + 1.0))
            {
                results.Fail(name + ": the band is " + C3dCore.F0(baseMm) + "mm to " + C3dCore.F0(top) + "mm but the callout's own crop plane is at " +
                             C3dCore.F0(cropZ) + "mm, so they are not measured from the same datum. Nothing was built for it - see the debug panel");
                try { doc.Delete(view.Id); } catch (Exception) { }
                return null;
            }
            if (top <= baseMm + 1.0)
            {
                results.Fail(name + ": the box would be " + C3dCore.F0(baseMm) + "mm to " + C3dCore.F0(top) + "mm, which is inside out - check the callout's view range");
                try { doc.Delete(view.Id); } catch (Exception) { }
                return null;
            }
            if (string.IsNullOrEmpty(row.LevelName))
                results.Warn(name + ": no level was found for the callout, so the box is measured from datum");
            double[] extents = C3dGeom.ExtentsMm(frame, C3dCore.GetFloat(settings, "3d_xy_margin_mm", 0.0));
            BoundingBoxXYZ box = C3dGeom.SectionBox(frame, extents, baseMm, top);

            try
            {
                view.IsSectionBoxActive = true;
                view.SetSectionBox(box);
            }
            catch (Exception err)
            {
                results.Fail(name + ": the section box would not set - " + err.Message);
            }

            try
            {
                BoundingBoxXYZ read = view.GetSectionBox();
                if (read == null)
                {
                    results.Warn(name + ": the section box read back empty");
                }
                else
                {
                    double originZ = 0.0;
                    try
                    {
                        originZ = read.Transform.Origin.Z;
                    }
                    catch (Exception)
                    {
                    }
                    double[] centre = frame.Centre ?? new[] { 0.0, 0.0 };
                    results.Note(name + ": box centred at " + C3dCore.F0(centre[0]) + ", " + C3dCore.F0(centre[1]) + ", " + C3dCore.F0(baseMm) + "mm to " +
                                 C3dCore.F0(top) + "mm, from the " + (frame.Source ?? "crop box"));
                    double got = C3dCore.FtToMm(read.Min.Z + originZ);
                    if (Math.Abs(got - baseMm) > 25.0)
                        results.Warn(name + ": the box bottom read back " + C3dCore.F0(got) + "mm, wanted " + C3dCore.F0(baseMm) + "mm");
                    try
                    {
                        XYZ middle = read.Transform.OfPoint(new XYZ((read.Min.X + read.Max.X) / 2.0, (read.Min.Y + read.Max.Y) / 2.0, 0.0));
                        double off = Math.Max(Math.Abs(C3dCore.FtToMm(middle.X) - centre[0]), Math.Abs(C3dCore.FtToMm(middle.Y) - centre[1]));
                        if (off > 50.0) results.Warn(name + ": the box centre read back " + C3dCore.F0(off) + "mm off the callout");
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }

            C3dGeom.Orient3D(view, C3dCore.Get(settings, "3d_orientation", "se_iso"), C3dGeom.BoxCentre(box), 30000.0,
                             C3dCore.GetFloat(settings, "3d_pitch_degrees", C3dGeom.IsometricPitch));

            if (C3dCore.GetBool(settings, "3d_crop_tight", true))
            {
                doc.Regenerate();
                try
                {
                    view.CropBoxActive = true;
                }
                catch (Exception err)
                {
                    results.Warn(name + ": the crop would not switch on - " + err.Message);
                }
                double[] size = C3dGeom.Tighten3DCrop(view, box, C3dCore.GetFloat(settings, "3d_crop_margin_mm", 150.0));
                if (size == null) results.Warn(name + ": the crop region could not be pulled in round the section box");
                else C3dCore.Log(name + ": cropped to " + C3dCore.F0(size[0]) + " x " + C3dCore.F0(size[1]) + "mm");
            }
            try
            {
                view.CropBoxActive = C3dCore.GetBool(settings, "3d_crop_active", true);
                view.CropBoxVisible = C3dCore.GetBool(settings, "3d_crop_visible", true);
            }
            catch (Exception err)
            {
                results.Warn(name + ": the crop settings would not take - " + err.Message);
            }

            if (!C3dCore.GetBool(settings, "3d_section_box_visible", true))
            {
                try
                {
                    view.SetCategoryHidden(doc.Settings.Categories.get_Item(BuiltInCategory.OST_SectionBox).Id, true);
                }
                catch (Exception)
                {
                }
            }

            ScaleWhereFree(doc, ctx, view, "3d_scale", RuleScale(settings, row), name);
            return view;
        }

        internal static View MakeSection(Document doc, RunContext ctx, C3dRow row, string name, SectionSpec spec)
        {
            Dictionary<string, string> settings = ctx.Settings;
            C3dResults results = ctx.Results;
            CropFrame frame = row.Frame;
            ViewFamilyType vft = ctx.VftSection;
            if (vft == null)
            {
                results.Fail("no section view family type in the project");
                return null;
            }
            if (frame == null)
            {
                results.Fail(row.Name + ": the callout has no crop box to read");
                return null;
            }

            double depth = row.DepthMm;
            XYZ look;
            BoundingBoxXYZ box = C3dGeom.SectionCreationBox(frame, spec, depth, ctx.SectionSign, out look);
            View view;
            try
            {
                view = ViewSection.CreateSection(doc, vft.Id, box);
            }
            catch (Exception err)
            {
                results.Fail(name + ": Revit refused the section - " + err.Message);
                return null;
            }

            if (!ctx.SectionChecked)
            {
                ctx.SectionChecked = true;
                if (C3dGeom.ViewLooksTheWrongWay(view, look))
                {
                    ctx.SectionSign = -ctx.SectionSign;
                    try
                    {
                        doc.Delete(view.Id);
                    }
                    catch (Exception)
                    {
                    }
                    box = C3dGeom.SectionCreationBox(frame, spec, depth, ctx.SectionSign, out look);
                    try
                    {
                        view = ViewSection.CreateSection(doc, vft.Id, box);
                        results.Note("sections turned round to face the way they were asked to");
                    }
                    catch (Exception err)
                    {
                        results.Fail(name + ": Revit refused the section - " + err.Message);
                        return null;
                    }
                }
            }

            Rename(view, name, results);
            SetTemplate(view, ctx.TemplateSection, results, name);

            string label = spec.Label;
            if (!string.IsNullOrEmpty(label) && C3dCore.GetBool(settings, "sec_title_on_sheet", true))
            {
                string pattern = C3dCore.Get(settings, "sec_title_pattern", "Section {label}");
                try
                {
                    Parameter param = view.get_Parameter(BuiltInParameter.VIEW_DESCRIPTION);
                    if (param != null && !param.IsReadOnly)
                        param.Set(C3dCore.Expand(pattern, new Dictionary<string, string> { { "label", label }, { "axis", spec.Axis ?? "" }, { "callout", row.Name ?? "" } }));
                }
                catch (Exception err)
                {
                    results.Warn(name + ": the title on sheet would not set - " + err.Message);
                }
            }

            if (C3dCore.GetBool(settings, "sec_far_clip_active", true))
            {
                if (!C3dGeom.SetFarClip(view, depth)) results.Warn(name + ": the far clip would not set to " + C3dCore.F0(depth) + "mm");
            }

            ScaleWhereFree(doc, ctx, view, "sec_scale", RuleScale(settings, row), name);
            return view;
        }

        internal static bool RenameCallout(Document doc, RunContext ctx, C3dRow row, string newName)
        {
            C3dResults results = ctx.Results;
            View view = row.View;
            string old = row.Name;
            bool ok = false;
            try
            {
                view.Name = C3dCore.CleanName(newName);
                ok = true;
            }
            catch (Exception err)
            {
                results.Warn(old + ": rename refused - " + err.Message);
            }
            if (ok)
            {
                bool landed;
                try
                {
                    landed = C3dModel.NameOf(view).Trim().ToLowerInvariant() == C3dCore.CleanName(newName).Trim().ToLowerInvariant();
                }
                catch (Exception)
                {
                    landed = true;
                }
                if (!landed)
                {
                    results.Warn(old + ": the rename did not take");
                    return false;
                }
                row.Name = C3dCore.CleanName(newName);
                results.Note("callout renamed  " + old + "  ->  " + row.Name);
            }
            return ok;
        }

        internal static ViewSheet MakeSheet(Document doc, RunContext ctx, PlanGroup entry)
        {
            C3dResults results = ctx.Results;
            NamedItem block = C3dModel.TitleBlockForSize(doc, entry.Size, ctx.TitleBlocks);
            if (block == null)
            {
                results.Fail("no title block family is loaded, so no sheet could be made");
                return null;
            }
            try
            {
                var symbol = block.Element as FamilySymbol;
                if (symbol != null && !symbol.IsActive)
                {
                    symbol.Activate();
                    doc.Regenerate();
                }
            }
            catch (Exception)
            {
            }
            ViewSheet sheet;
            try
            {
                sheet = ViewSheet.Create(doc, block.Id);
            }
            catch (Exception err)
            {
                results.Fail("the sheet would not be created - " + err.Message);
                return null;
            }
            try
            {
                sheet.SheetNumber = entry.SheetNumber;
            }
            catch (Exception err)
            {
                results.Warn("sheet number " + entry.SheetNumber + " refused - " + err.Message);
            }
            try
            {
                sheet.Name = entry.SheetName;
            }
            catch (Exception err)
            {
                results.Warn("sheet name refused - " + err.Message);
            }
            return sheet;
        }

        private static string ViewKind(View view)
        {
            try
            {
                return view.ViewType.ToString();
            }
            catch (Exception)
            {
                return "view";
            }
        }

        /// <summary>Put one view on the sheet at a rough spot, with its viewport type. One more try after a regenerate.</summary>
        internal static Viewport CreateViewport(Document doc, RunContext ctx, ViewSheet sheet, View view, Element vpType, double[] whereMm)
        {
            C3dResults results = ctx.Results;
            if (view == null) return null;
            bool allowed;
            try
            {
                allowed = Viewport.CanAddViewToSheet(doc, sheet.Id, view.Id);
            }
            catch (Exception)
            {
                allowed = true;
            }

            var point = new XYZ(C3dCore.MmToFt(whereMm[0]), C3dCore.MmToFt(whereMm[1]), 0.0);
            Viewport viewport = null;
            var trouble = new List<string>();
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                try
                {
                    if (attempt == 2) doc.Regenerate();
                    viewport = Viewport.Create(doc, sheet.Id, view.Id, point);
                }
                catch (Exception err)
                {
                    trouble.Add(err.Message);
                    viewport = null;
                }
                if (viewport != null) break;
            }

            if (viewport == null)
            {
                var facts = new List<string> { "CanAddViewToSheet=" + (allowed ? "True" : "False") };
                var getters = new List<KeyValuePair<string, Func<object>>>
                {
                    new KeyValuePair<string, Func<object>>("id", () => view.Id.Value),
                    new KeyValuePair<string, Func<object>>("type", () => view.ViewType),
                    new KeyValuePair<string, Func<object>>("template", () => view.ViewTemplateId.Value),
                    new KeyValuePair<string, Func<object>>("canBePrinted", () => view.CanBePrinted),
                    new KeyValuePair<string, Func<object>>("scale", () => view.Scale),
                };
                foreach (var getter in getters)
                {
                    try
                    {
                        facts.Add(getter.Key + "=" + getter.Value());
                    }
                    catch (Exception)
                    {
                        facts.Add(getter.Key + "=?");
                    }
                }
                string line = string.Join(", ", facts);
                results.Warn(C3dModel.NameOf(view) + " (" + ViewKind(view) + "): Revit refused the viewport - " +
                             (trouble.Count > 0 ? string.Join(" / ", trouble) : "it returned nothing and raised nothing") + "   [" + line + "]");
                C3dCore.Log("viewport refused: " + line);
                return null;
            }
            if (!allowed) results.Note(C3dModel.NameOf(view) + ": Revit said the view could not go on a sheet, but it took it");
            if (vpType != null)
            {
                try
                {
                    viewport.ChangeTypeId(vpType.Id);
                }
                catch (Exception err)
                {
                    results.Warn(C3dModel.NameOf(view) + ": viewport type refused - " + err.Message);
                }
            }
            return viewport;
        }

        private static double[][] Pair(Outline outline)
        {
            if (outline == null) return null;
            return new[]
            {
                new[] { C3dCore.FtToMm(outline.MinimumPoint.X), C3dCore.FtToMm(outline.MinimumPoint.Y) },
                new[] { C3dCore.FtToMm(outline.MaximumPoint.X), C3dCore.FtToMm(outline.MaximumPoint.Y) },
            };
        }

        /// <summary>A placed viewport's footprint, title and all. Needs a regenerate first.</summary>
        internal static C3dGeom.Footprint MeasureViewport(Viewport viewport, double padMm)
        {
            Outline box;
            XYZ centre;
            try
            {
                box = viewport.GetBoxOutline();
                centre = viewport.GetBoxCenter();
            }
            catch (Exception)
            {
                return null;
            }
            Outline label = null;
            try
            {
                label = viewport.GetLabelOutline();
            }
            catch (Exception)
            {
            }
            double[][] boxPair = Pair(box);
            if (boxPair == null) return null;
            return C3dGeom.FootprintMm(boxPair, Pair(label), new[] { C3dCore.FtToMm(centre.X), C3dCore.FtToMm(centre.Y) }, padMm);
        }

        internal static bool MoveViewport(Viewport viewport, double[] cell, C3dResults results, string what, double offsetX, double offsetY)
        {
            double[] centre = C3dGeom.CellCentre(cell);
            try
            {
                viewport.SetBoxCenter(new XYZ(C3dCore.MmToFt(centre[0] - offsetX), C3dCore.MmToFt(centre[1] - offsetY), 0.0));
                return true;
            }
            catch (Exception err)
            {
                results.Warn(what + ": would not move into place - " + err.Message);
                return false;
            }
        }

        private sealed class PlaceItem
        {
            public string Kind;
            public View View;
            public Element Vp;
            public string Axis = "X";
            public string Name;
            public Viewport Viewport;
            public C3dGeom.Footprint Foot;
        }

        /// <summary>Everything that goes onto the sheet: drop every viewport, regenerate once, measure, lay out and move.</summary>
        internal static void PlaceGroup(Document doc, RunContext ctx, PlanGroup entry, ElementId sheetId, List<MadeView> made, List<string> needsReview)
        {
            Dictionary<string, string> settings = ctx.Settings;
            C3dResults results = ctx.Results;

            ViewSheet sheet = sheetId != null ? doc.GetElement(sheetId) as ViewSheet : null;
            if (sheet == null)
            {
                results.Fail(entry.SheetNumber + ": the sheet could not be found again after it was made");
                return;
            }

            Func<MadeView, View> viewOf = item =>
            {
                View found = null;
                try
                {
                    found = doc.GetElement(item.ViewId) as View;
                }
                catch (Exception)
                {
                }
                return found ?? item.View;
            };

            C3dRow firstRow = entry.Rows[0];
            View calloutView = firstRow.View;
            if (firstRow.Sheet != null)
            {
                if (C3dCore.Get(settings, "callout_on_sheet", "report").ToLowerInvariant() == "duplicate")
                {
                    try
                    {
                        calloutView = doc.GetElement(calloutView.Duplicate(ViewDuplicateOption.WithDetailing)) as View;
                        results.Note(firstRow.Name + " was already on a sheet, so a duplicate was placed");
                    }
                    catch (Exception err)
                    {
                        results.Warn(firstRow.Name + ": could not be duplicated - " + err.Message);
                        calloutView = null;
                    }
                }
                else
                {
                    results.Warn(firstRow.Name + " is already on sheet " + (firstRow.SheetNumber ?? "") + ", so it was left there");
                    calloutView = null;
                }
            }

            if (calloutView != null) ScaleWhereFree(doc, ctx, calloutView, "callout_scale", 0, firstRow.Name);

            // pass 1: drop
            var wanted = new List<PlaceItem>();
            if (calloutView != null) wanted.Add(new PlaceItem { Kind = "callout", View = calloutView, Vp = ctx.VpCallout });
            MadeView threeD = made.FirstOrDefault(item => item.Item.Kind == "3d");
            if (threeD != null) wanted.Add(new PlaceItem { Kind = "3d", View = viewOf(threeD), Vp = ctx.Vp3D });
            else results.Warn(entry.SheetNumber + ": no 3D view was made, so nothing was placed in its cell - see the failures above");
            foreach (MadeView item in made)
                if (item.Item.Kind == "section")
                    wanted.Add(new PlaceItem { Kind = "section", View = viewOf(item), Axis = item.Item.Spec != null ? item.Item.Spec.Axis : "X", Vp = ctx.VpSection });

            var placedItems = new List<PlaceItem>();
            var missed = new List<string>();
            for (int slot = 0; slot < wanted.Count; slot++)
            {
                PlaceItem item = wanted[slot];
                item.Name = C3dModel.NameOf(item.View);
                item.Viewport = CreateViewport(doc, ctx, sheet, item.View, item.Vp, new[] { slot * 10.0, 0.0 });
                if (item.Viewport == null)
                {
                    if (item.Kind == "section") missed.Add(item.Name);
                    continue;
                }
                placedItems.Add(item);
            }
            if (missed.Count > 0)
                results.Warn(entry.SheetNumber + ": " + missed.Count + " section(s) would not go on the sheet at all - " + string.Join(", ", missed));

            // pass 2: one regenerate, then measure everything
            try
            {
                doc.Regenerate();
            }
            catch (Exception)
            {
            }
            string gap = C3dCore.Get(settings, "title_gap_mm", "2");
            if ((gap ?? "").Trim().Length > 0)
            {
                double gapMm = C3dCore.GetFloat(settings, "title_gap_mm", 2.0);
                int movedTitles = placedItems.Count(item => TidyLabel(item.Viewport, gapMm, results, item.Name));
                if (movedTitles > 0)
                {
                    try
                    {
                        doc.Regenerate();
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            double pad = C3dCore.GetFloat(settings, "layout_pad_mm", 4.0);
            foreach (PlaceItem item in placedItems)
            {
                item.Foot = MeasureViewport(item.Viewport, pad);
                if (item.Foot == null) results.Warn(item.Name + ": its size could not be read, so it was left where it landed");
            }
            List<PlaceItem> sized = placedItems.Where(item => item.Foot != null).ToList();

            // pass 3: lay out and move
            Func<PlaceItem, double[]> size = item => new[] { item.Foot.Width, item.Foot.Height };
            PlaceItem callout = sized.FirstOrDefault(item => item.Kind == "callout");
            PlaceItem three = sized.FirstOrDefault(item => item.Kind == "3d");
            List<PlaceItem> xRun = sized.Where(item => item.Kind == "section" && item.Axis != "Y").ToList();
            List<PlaceItem> yRun = sized.Where(item => item.Kind == "section" && item.Axis == "Y").ToList();

            double[] paper = C3dModel.SheetFrameMm(doc, sheet);
            double originX = paper[0], originY = paper[1], width = paper[2], height = paper[3];
            C3dCore.Log(entry.SheetNumber + ": the title block runs from " + C3dCore.F0(originX) + ", " + C3dCore.F0(originY) + " and is " + C3dCore.F0(width) +
                        " x " + C3dCore.F0(height) + "mm");
            double left = C3dCore.GetFloat(settings, "sheet_margin_left_mm", 15.0);
            double right = C3dCore.GetFloat(settings, "sheet_margin_right_mm", 120.0);
            double top = C3dCore.GetFloat(settings, "sheet_margin_top_mm", 15.0);
            double bottom = C3dCore.GetFloat(settings, "sheet_margin_bottom_mm", 15.0);
            Dictionary<string, double[]> dragged;
            string preset = C3dCore.ResolveLayout(settings, C3dGeom.PresetKeys(), out dragged);
            dragged = C3dGeom.ShiftMoves(dragged, originX, originY);
            var usable = new[] { originX + left, originY + bottom, width - left - right, height - top - bottom };
            SheetLayout layout = C3dGeom.LayoutFor(preset, usable, callout != null ? size(callout) : null, three != null ? size(three) : null,
                                                   xRun.Select(size).ToList(), yRun.Select(size).ToList(),
                                                   C3dCore.GetFloat(settings, "sheet_gap_mm", 12.0), C3dCore.GetFloat(settings, "section_gap_mm", 6.0),
                                                   C3dCore.GetFloat(settings, "section_min_gap_mm", 2.0));
            if (dragged.Count > 0)
            {
                layout = C3dGeom.RecheckFit(C3dGeom.ApplyMoves(layout, dragged), usable);
                results.Note(entry.SheetNumber + ": laid out to the custom setout");
            }

            var moves = new List<KeyValuePair<PlaceItem, double[]>>
            {
                new KeyValuePair<PlaceItem, double[]>(callout, layout.Callout),
                new KeyValuePair<PlaceItem, double[]>(three, layout.ThreeD),
            };
            for (int i = 0; i < Math.Min(xRun.Count, layout.X.Count); i++) moves.Add(new KeyValuePair<PlaceItem, double[]>(xRun[i], layout.X[i]));
            for (int i = 0; i < Math.Min(yRun.Count, layout.Y.Count); i++) moves.Add(new KeyValuePair<PlaceItem, double[]>(yRun[i], layout.Y[i]));
            int placed = 0;
            foreach (var move in moves)
            {
                if (move.Key == null || move.Value == null) continue;
                if (MoveViewport(move.Key.Viewport, move.Value, results, move.Key.Name, move.Key.Foot.OffsetX, move.Key.Foot.OffsetY)) placed += 1;
            }

            if (layout.TooWide)
                results.Warn(entry.SheetNumber + ": the two columns together are wider than the sheet, so the right hand one runs past the title strip");
            if (layout.Overflow)
            {
                needsReview.Add(entry.SheetNumber);
                results.Warn(entry.SheetNumber + ": MANUAL REVIEW - there are more sections than the sheet has room for, so the last of them sit below its bottom edge");
            }
            PushSheetName(doc, ctx, sheet);
            results.Sheets.Add(Tuple.Create(sheet.SheetNumber, C3dModel.NameOf(sheet), placed));
            try
            {
                results.SheetIds.Add(sheet.Id);
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Cut every grid in each new section down to the section crop's top and bottom, view specific, each end keeping its side.</summary>
        internal static int CropGrids(Document doc, RunContext ctx, List<MadeView> made)
        {
            Dictionary<string, string> settings = ctx.Settings;
            C3dResults results = ctx.Results;
            if (!C3dCore.GetBool(settings, "sec_crop_grids", true)) return 0;
            List<MadeView> sections = (made ?? new List<MadeView>()).Where(item => item.Item.Kind == "section").ToList();
            if (sections.Count == 0) return 0;
            double inset = C3dCore.MmToFt(C3dCore.GetFloat(settings, "sec_grid_inset_mm", 0.0));
            int done = 0, failed = 0;
            foreach (MadeView item in sections)
            {
                View view = item.ViewId != null ? doc.GetElement(item.ViewId) as View : null;
                if (view == null) continue;
                double low, high;
                try
                {
                    BoundingBoxXYZ crop = view.CropBox;
                    low = crop.Transform.OfPoint(new XYZ(0.0, crop.Min.Y, 0.0)).Z + inset;
                    high = crop.Transform.OfPoint(new XYZ(0.0, crop.Max.Y, 0.0)).Z - inset;
                }
                catch (Exception)
                {
                    continue;
                }
                if (high - low < C3dCore.MmToFt(100.0)) continue;
                List<Grid> grids;
                try
                {
                    grids = new FilteredElementCollector(doc, view.Id).OfClass(typeof(Grid)).Cast<Grid>().ToList();
                }
                catch (Exception)
                {
                    grids = new List<Grid>();
                }
                foreach (Grid grid in grids)
                {
                    try
                    {
                        foreach (DatumEnds end in new[] { DatumEnds.End0, DatumEnds.End1 }) grid.SetDatumExtentType(end, view, DatumExtentType.ViewSpecific);
                        IList<Curve> curves = grid.GetCurvesInView(DatumExtentType.ViewSpecific, view);
                        if (curves == null || curves.Count == 0) continue;
                        Curve curve = curves[0];
                        XYZ start = curve.GetEndPoint(0), finish = curve.GetEndPoint(1);
                        if (Math.Abs(start.Z - finish.Z) < 1e-6) continue;
                        double[][] ends = C3dGeom.GridEnds(new[] { start.X, start.Y, start.Z }, new[] { finish.X, finish.Y, finish.Z }, low, high);
                        grid.SetCurveInView(DatumExtentType.ViewSpecific, view,
                                            Line.CreateBound(new XYZ(ends[0][0], ends[0][1], ends[0][2]), new XYZ(ends[1][0], ends[1][1], ends[1][2])));
                        done += 1;
                    }
                    catch (Exception err)
                    {
                        failed += 1;
                        C3dCore.Log("grid " + C3dModel.NameOf(grid) + " could not be cropped in " + (item.Item.Name ?? "") + ": " + err.Message);
                    }
                }
            }
            if (done > 0) results.Note(done + " grid end(s) cut down to the section crop");
            if (failed > 0) results.Warn(failed + " grid(s) could not be cut down in the sections - a pinned or scope boxed grid will not take a 2D extent");
            return done;
        }

        /// <summary>Move a viewport's title up to `gapMm` under the view, its left edge level with the view's.</summary>
        internal static bool TidyLabel(Viewport viewport, double gapMm, C3dResults results = null, string what = "")
        {
            Outline box, label;
            XYZ offset;
            try
            {
                box = viewport.GetBoxOutline();
                label = viewport.GetLabelOutline();
                offset = viewport.LabelOffset;
            }
            catch (Exception)
            {
                return false;
            }
            if (box == null || label == null) return false;
            try
            {
                if (label.MaximumPoint.X - label.MinimumPoint.X <= 1e-6) return false;
                double[] shift = C3dGeom.LabelShift(
                    new[] { new[] { box.MinimumPoint.X, box.MinimumPoint.Y }, new[] { box.MaximumPoint.X, box.MaximumPoint.Y } },
                    new[] { new[] { label.MinimumPoint.X, label.MinimumPoint.Y }, new[] { label.MaximumPoint.X, label.MaximumPoint.Y } },
                    C3dCore.MmToFt(gapMm));
                viewport.LabelOffset = new XYZ(offset.X + shift[0], offset.Y + shift[1], 0.0);
                return true;
            }
            catch (Exception err)
            {
                if (results != null) results.Warn(what + ": its title would not move - " + err.Message);
                return false;
            }
        }

        /// <summary>Tag every room each new section cuts that is not tagged there yet, 1200 mm up from its floor.</summary>
        internal static int TagRooms(Document doc, RunContext ctx, List<MadeView> made)
        {
            Dictionary<string, string> settings = ctx.Settings;
            C3dResults results = ctx.Results;
            if (!C3dCore.GetBool(settings, "sec_tag_rooms", true)) return 0;
            List<MadeView> sections = (made ?? new List<MadeView>()).Where(item => item.Item.Kind == "section").ToList();
            if (sections.Count == 0) return 0;
            if (!ctx.RoomTagRead)
            {
                ctx.RoomTagRead = true;
                ctx.RoomTagType = C3dModel.RoomTagTypeId(doc, C3dCore.Get(settings, "sec_room_tag_type", ""));
                ctx.Rooms = C3dModel.PlacedRooms(doc);
            }
            ElementId tagType = ctx.RoomTagType;
            if (tagType == null)
            {
                if (!ctx.RoomTagSaid)
                {
                    ctx.RoomTagSaid = true;
                    results.Warn("no room tag family is loaded, so the rooms in the sections were not tagged");
                }
                return 0;
            }

            double lift = C3dCore.MmToFt(C3dCore.GetFloat(settings, "sec_room_tag_lift_mm", 1200.0));
            double inset = C3dCore.MmToFt(150.0);
            int count = 0, failed = 0;
            foreach (MadeView item in sections)
            {
                View view = item.ViewId != null ? doc.GetElement(item.ViewId) as View : null;
                if (view == null) continue;
                BoundingBoxXYZ crop;
                Transform inverse;
                try
                {
                    crop = view.CropBox;
                    inverse = crop.Transform.Inverse;
                }
                catch (Exception)
                {
                    continue;
                }
                HashSet<long> done = C3dModel.TaggedRoomKeys(doc, view);
                foreach (Room room in ctx.Rooms)
                {
                    long key = room.Id.Value;
                    if (done.Contains(key)) continue;
                    BoundingBoxXYZ box;
                    try
                    {
                        box = room.get_BoundingBox(null);
                    }
                    catch (Exception)
                    {
                        box = null;
                    }
                    if (box == null) continue;
                    var corners = new List<double[]>();
                    foreach (double[] corner in C3dGeom.BoxCorners(new[] { box.Min.X, box.Min.Y, box.Min.Z }, new[] { box.Max.X, box.Max.Y, box.Max.Z }))
                    {
                        XYZ local = inverse.OfPoint(new XYZ(corner[0], corner[1], corner[2]));
                        corners.Add(new[] { local.X, local.Y, local.Z });
                    }
                    double[] spot = C3dGeom.RoomTagSpot(corners, new[] { crop.Min.X, crop.Min.Y, crop.Min.Z }, new[] { crop.Max.X, crop.Max.Y, crop.Max.Z }, lift, inset);
                    if (spot == null) continue;
                    XYZ head = crop.Transform.OfPoint(new XYZ(spot[0], spot[1], 0.0));
                    RoomTag tag;
                    try
                    {
                        tag = doc.Create.NewRoomTag(new LinkElementId(room.Id), new UV(head.X, head.Y), view.Id);
                    }
                    catch (Exception err)
                    {
                        C3dCore.Log("room " + key + " could not be tagged in " + (item.Item.Name ?? "") + ": " + err.Message);
                        tag = null;
                    }
                    if (tag == null)
                    {
                        failed += 1;
                        continue;
                    }
                    try
                    {
                        if (tag.GetTypeId().Value != tagType.Value) tag.ChangeTypeId(tagType);
                    }
                    catch (Exception)
                    {
                    }
                    try
                    {
                        tag.TagHeadPosition = head;
                    }
                    catch (Exception)
                    {
                        try
                        {
                            var location = tag.Location as LocationPoint;
                            if (location != null) location.Point = head;
                        }
                        catch (Exception)
                        {
                        }
                    }
                    done.Add(key);
                    count += 1;
                }
            }
            if (count > 0) results.Note(count + " room(s) tagged in the new sections");
            if (failed > 0) results.Warn(failed + " room(s) cut by a section could not be tagged - Revit only tags rooms a section shows, so check the template shows Rooms");
            return count;
        }

        /// <summary>The sheet name push: split the name on the separator, write the pieces into the sheet parameters, read them back.</summary>
        internal static void PushSheetName(Document doc, RunContext ctx, ViewSheet sheet)
        {
            Dictionary<string, string> settings = ctx.Settings;
            C3dResults results = ctx.Results;
            if (!C3dCore.GetBool(settings, "push_enabled", true)) return;
            List<string> parameters = C3dCore.GetList(settings, "push_params");
            if (parameters.Count == 0) return;
            List<string> spare;
            List<KeyValuePair<string, string>> pairs = C3dCore.SplitForPush(C3dModel.NameOf(sheet), C3dCore.Get(settings, "push_separator", "_"), parameters, out spare);
            bool overwrite = C3dCore.GetBool(settings, "push_overwrite", true);
            bool prove = C3dCore.GetBool(settings, "push_prove", true);

            foreach (var pair in pairs)
            {
                string name = pair.Key, value = pair.Value;
                Parameter target = null;
                IList<Parameter> candidates;
                try
                {
                    candidates = sheet.GetParameters(name);
                }
                catch (Exception)
                {
                    candidates = new List<Parameter>();
                }
                if (candidates == null || candidates.Count == 0)
                {
                    try
                    {
                        Parameter found = sheet.LookupParameter(name);
                        candidates = found != null ? new List<Parameter> { found } : new List<Parameter>();
                    }
                    catch (Exception)
                    {
                        candidates = new List<Parameter>();
                    }
                }
                foreach (Parameter candidate in candidates)
                {
                    try
                    {
                        if (candidate != null && !candidate.IsReadOnly)
                        {
                            target = candidate;
                            break;
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
                if (target == null)
                {
                    results.Warn(sheet.SheetNumber + ": the sheet has no writable parameter called " + name);
                    continue;
                }
                string current;
                try
                {
                    current = target.AsString() ?? "";
                }
                catch (Exception)
                {
                    current = "";
                }
                if (current.Length > 0 && !overwrite) continue;
                try
                {
                    target.Set(value);
                }
                catch (Exception err)
                {
                    results.Warn(sheet.SheetNumber + ": " + name + " would not take '" + value + "' - " + err.Message);
                    continue;
                }
                if (prove)
                {
                    string back;
                    try
                    {
                        Parameter read = sheet.LookupParameter(name);
                        back = (read != null ? read.AsString() : "") ?? "";
                    }
                    catch (Exception)
                    {
                        back = "";
                    }
                    if (back != value) results.Warn(sheet.SheetNumber + ": " + name + " read back as '" + back + "' rather than '" + value + "'");
                }
            }
            if (spare.Count > 0) results.Note(sheet.SheetNumber + ": " + spare.Count + " spare name piece(s) with no parameter to go in");
        }

        // ------------------------------------------------------------------ the run

        private static void Arm(Transaction transaction, WarningSwallower swallower)
        {
            FailureHandlingOptions options = transaction.GetFailureHandlingOptions();
            options.SetFailuresPreprocessor(swallower);
            options.SetClearAfterRollback(true);
            transaction.SetFailureHandlingOptions(options);
        }

        /// <summary>Create everything the plan describes. progress is called between transactions, never inside one.</summary>
        public static C3dResults Run(Document doc, IList<PlanGroup> groups, Dictionary<string, string> settings, Action<int, int, string> progress = null)
        {
            var results = new C3dResults();
            int total = groups.Count;
            Action<int, string> say = (done, message) =>
            {
                if (progress == null) return;
                try
                {
                    progress(done, total, message);
                }
                catch (Exception)
                {
                    C3dCore.Log("progress report failed");
                }
            };

            var ctx = new RunContext
            {
                Settings = settings,
                Results = results,
                SectionSign = C3dCore.GetFloat(settings, "sec_sign", -1.0) > 0 ? 1.0 : -1.0,
                SectionChecked = false,
                TitleBlocks = C3dCore.GetMap(settings, "sheet_titleblocks"),
            };
            ctx.Vft3D = C3dModel.PickViewFamilyType(doc, ViewFamily.ThreeDimensional, C3dCore.Get(settings, "3d_view_family_type", ""));
            ctx.VftSection = C3dModel.PickViewFamilyType(doc, ViewFamily.Section, C3dCore.Get(settings, "sec_view_family_type", ""));

            View template3D = C3dModel.TemplateByName(doc, C3dCore.Get(settings, "3d_template", ""), "3d");
            ctx.Template3D = template3D != null ? template3D.Id : C3dModel.DefaultTemplateId(doc, ViewFamily.ThreeDimensional, ctx.Vft3D);
            View templateSection = C3dModel.TemplateByName(doc, C3dCore.Get(settings, "sec_template", ""), "section");
            ctx.TemplateSection = templateSection != null ? templateSection.Id : C3dModel.DefaultTemplateId(doc, ViewFamily.Section, ctx.VftSection);

            ctx.VpCallout = C3dModel.ViewportTypeByName(doc, C3dCore.Get(settings, "vp_type_callout", ""));
            ctx.Vp3D = C3dModel.ViewportTypeByName(doc, C3dCore.Get(settings, "vp_type_3d", ""));
            ctx.VpSection = C3dModel.ViewportTypeByName(doc, C3dCore.Get(settings, "vp_type_section", ""));

            var swallower = new WarningSwallower();
            Dialogs(true);

            using (var groupTransaction = new TransactionGroup(doc, "RevoBIM Callout to 3D"))
            {
                try
                {
                    groupTransaction.Start();
                }
                catch (Exception err)
                {
                    results.Fail("could not start the transaction group - " + err.Message);
                    Dialogs(false);
                    return results;
                }

                try
                {
                    for (int index = 0; index < groups.Count; index++)
                    {
                        PlanGroup entry = groups[index];
                        say(index, "sheet " + (index + 1) + " of " + total + " - " + entry.SheetNumber);
                        List<MadeView> made = null;
                        ElementId sheetId = null;
                        using (var transaction = new Transaction(doc, "Callout to 3D - " + entry.SheetNumber))
                        {
                            bool started = false;
                            try
                            {
                                transaction.Start();
                                started = true;
                                Arm(transaction, swallower);
                            }
                            catch (Exception err)
                            {
                                results.Fail(entry.SheetNumber + ": transaction refused - " + err.Message);
                                if (started)
                                {
                                    try
                                    {
                                        transaction.RollBack();
                                    }
                                    catch (Exception)
                                    {
                                    }
                                }
                                continue;
                            }

                            try
                            {
                                made = MakeGroup(doc, ctx, entry, out sheetId);
                                TransactionStatus status = transaction.Commit();
                                if (status != TransactionStatus.Committed)
                                {
                                    results.Fail(entry.SheetNumber + ": Revit did not commit (" + status + ")");
                                    made = null;
                                }
                            }
                            catch (Exception err)
                            {
                                C3dCore.Log(err.ToString());
                                try
                                {
                                    if (transaction.HasStarted() && !transaction.HasEnded()) transaction.RollBack();
                                }
                                catch (Exception)
                                {
                                }
                                results.Fail(entry.SheetNumber + ": rolled back - " + err.Message);
                                made = null;
                            }
                        }

                        // the viewports go in a second transaction: a view made in the same transaction is not one Viewport.Create will take
                        if (made != null)
                        {
                            using (var placing = new Transaction(doc, "Callout to 3D - place " + entry.SheetNumber))
                            {
                                try
                                {
                                    placing.Start();
                                    Arm(placing, swallower);
                                    TagRooms(doc, ctx, made);
                                    CropGrids(doc, ctx, made);
                                    PlaceGroup(doc, ctx, entry, sheetId, made, results.Review);
                                    TransactionStatus status = placing.Commit();
                                    if (status != TransactionStatus.Committed) results.Fail(entry.SheetNumber + ": the viewports did not commit (" + status + ")");
                                }
                                catch (Exception err)
                                {
                                    C3dCore.Log(err.ToString());
                                    try
                                    {
                                        if (placing.HasStarted() && !placing.HasEnded()) placing.RollBack();
                                    }
                                    catch (Exception)
                                    {
                                    }
                                    results.Fail(entry.SheetNumber + ": the viewports rolled back - " + err.Message);
                                }
                            }
                        }

                        say(index + 1, (index + 1) + " of " + total + " done");
                    }
                    groupTransaction.Assimilate();
                }
                catch (Exception err)
                {
                    C3dCore.Log(err.ToString());
                    try
                    {
                        if (groupTransaction.HasStarted() && !groupTransaction.HasEnded()) groupTransaction.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    results.Fail("the run stopped - " + err.Message);
                }
                finally
                {
                    Dialogs(false);
                }
            }

            if (swallower.Deleted > 0) results.Note(swallower.Deleted + " Revit warning(s) cleared during the run");
            results.LearnedSign = ctx.SectionSign;
            return results;
        }

        /// <summary>The renames, the views and the sheet. Returns the views actually made, for the placing pass.</summary>
        private static List<MadeView> MakeGroup(Document doc, RunContext ctx, PlanGroup entry, out ElementId sheetId)
        {
            sheetId = null;
            C3dResults results = ctx.Results;
            foreach (var rename in entry.Renames)
            {
                C3dRow row = RowOf(entry, rename.Key);
                if (row != null) RenameCallout(doc, ctx, row, rename.Value);
            }

            var made = new List<MadeView>();
            foreach (PlanView item in entry.Views)
            {
                View view = item.Kind == "3d" ? Make3D(doc, ctx, item.Row, item.Name) : MakeSection(doc, ctx, item.Row, item.Name, item.Spec);
                if (view != null)
                {
                    made.Add(new MadeView { Item = item, View = view, ViewId = view.Id });
                    results.Views += 1;
                }
            }
            doc.Regenerate();

            ViewSheet sheet = MakeSheet(doc, ctx, entry);
            if (sheet == null) return null;
            sheetId = sheet.Id;
            return made;
        }
    }

    /// <summary>A modeless window cannot start a transaction, so every write leaves through here.</summary>
    public sealed class C3dRunHandler : IExternalEventHandler
    {
        public List<PlanGroup> Groups = new List<PlanGroup>();
        public Document Doc;   // the model the plan was made for
        public Dictionary<string, string> Settings = new Dictionary<string, string>();
        public Action<C3dResults> OnDone;
        public Action<int, int, string> OnProgress;

        public void Execute(UIApplication uiapp)
        {
            C3dResults results;
            try
            {
                Document doc = uiapp.ActiveUIDocument.Document;
                ModelGuard.RequireSame(Doc, doc);
                C3dOps.HookDialogs(uiapp);
                results = C3dOps.Run(doc, Groups, Settings, OnProgress);
            }
            catch (Exception err)
            {
                C3dCore.Log(err.ToString());
                results = new C3dResults();
                results.Fail(err.Message);
            }
            try
            {
                if (OnDone != null) OnDone(results);
            }
            catch (Exception err)
            {
                C3dCore.Log(err.ToString());
            }
        }

        public string GetName() { return "RevoBIM Callout to 3D"; }
    }

    /// <summary>Opening a view is a UI action: one view uses RequestViewChange; several are made active one by one.</summary>
    public sealed class C3dOpenViewHandler : IExternalEventHandler
    {
        public ElementId ViewId;
        public List<ElementId> ViewIds = new List<ElementId>();

        public void Execute(UIApplication uiapp)
        {
            try
            {
                UIDocument uidoc = uiapp.ActiveUIDocument;
                if (uidoc == null) return;
                Document doc = uidoc.Document;

                var wanted = new List<ElementId>(ViewIds ?? new List<ElementId>());
                if (wanted.Count == 0 && ViewId != null) wanted.Add(ViewId);
                ViewIds = new List<ElementId>();
                ViewId = null;
                if (wanted.Count == 0) return;

                if (wanted.Count == 1)
                {
                    var one = doc.GetElement(wanted[0]) as View;
                    if (one != null) uidoc.RequestViewChange(one);
                    return;
                }

                int opened = 0;
                View last = null;
                foreach (ElementId viewId in wanted)
                {
                    var view = doc.GetElement(viewId) as View;
                    if (view == null) continue;
                    try
                    {
                        uidoc.ActiveView = view;
                        opened += 1;
                        last = view;
                    }
                    catch (Exception err)
                    {
                        C3dCore.Log("could not open " + C3dModel.NameOf(view) + ": " + err.Message);
                    }
                }
                if (opened == 0)
                {
                    var view = doc.GetElement(wanted[wanted.Count - 1]) as View;
                    if (view != null) uidoc.RequestViewChange(view);
                }
                else if (last != null)
                {
                    C3dCore.Log("opened " + opened + " of " + wanted.Count + " sheet(s)");
                }
            }
            catch (Exception err)
            {
                C3dCore.Log(err.ToString());
            }
        }

        public string GetName() { return "RevoBIM Callout to 3D - open view"; }
    }
}
