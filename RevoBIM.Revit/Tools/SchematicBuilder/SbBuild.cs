using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.SchematicBuilder
{
    /// <summary>What the window hands to the ExternalEvent: a schematic to build, or templates to run on married items.</summary>
    public sealed class SbJob
    {
        public string Tab = "", DocTitle = "";
        public SbSettings Settings;
        public SbSnapshot Model;
        public List<SbLogic.Batch> Batches = new List<SbLogic.Batch>();
        public List<long> Orphans = new List<long>();
    }

    public sealed class SbResult
    {
        public bool Ok;
        public string Summary = "", Detail = "", Kind = "";
        public List<string> Lines = new List<string>();
        public int Issues;

        public static SbResult Fail(string message)
        {
            return new SbResult { Ok = false, Summary = message };
        }
    }

    /// <summary>
    /// Every write to the model. Port of sb_ops.py: one TransactionGroup wraps a build so Revit's undo sees a single
    /// step, and the view is created in its own transaction so a failed layout never costs the view's name.
    /// </summary>
    public static class SbBuild
    {
        public static SbResult RunJob(UIApplication uiapp, SbJob job)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            if (uidoc == null) return SbResult.Fail("No document is open.");
            Document doc = uidoc.Document;
            if ((doc.Title ?? "") != job.DocTitle)
                return SbResult.Fail("Make '" + job.DocTitle + "' the active document, then press Create again.");
            try
            {
                if (job.Tab == "married") return RunTemplate(doc, job);
                SbTab tab = SbLogic.Tab(job.Tab);
                if (tab == null) return SbResult.Fail("Unknown schematic type '" + job.Tab + "'.");
                return BuildSchematic(uidoc, doc, job, tab);
            }
            catch (Exception err)
            {
                string body = SbLogic.WriteError("run_job", err.ToString());
                return new SbResult { Ok = false, Summary = "The build failed - nothing was changed.", Lines = { SbCore.LastLine(err) }, Detail = body };
            }
        }

        // ------------------------------------------------------------------ helpers

        private static double PaperToFt(double paperMm, int scale) { return SbCore.MmToFt(paperMm * scale); }
        private static double FtToPaper(double ft, int scale) { return SbCore.FtToMm(ft) / scale; }

        private static XYZ At(double xMm, double yMm, int scale)
        {
            return new XYZ(PaperToFt(xMm, scale), PaperToFt(yMm, scale), 0.0);
        }

        /// <summary>Places a detail item, coping with point and line based families.</summary>
        private static FamilyInstance PlaceDetail(Document doc, View view, FamilySymbol symbol, XYZ point, double lengthFt)
        {
            bool curveBased = false;
            try
            {
                curveBased = symbol.Family.FamilyPlacementType == FamilyPlacementType.CurveBasedDetail
                             || symbol.Family.FamilyPlacementType == FamilyPlacementType.CurveBased;
            }
            catch (Exception)
            {
            }
            Line line = Line.CreateBound(point, new XYZ(point.X + lengthFt, point.Y, 0.0));
            if (curveBased) return doc.Create.NewFamilyInstance(line, symbol, view);
            try
            {
                return doc.Create.NewFamilyInstance(point, symbol, view);
            }
            catch (Exception)
            {
                return doc.Create.NewFamilyInstance(line, symbol, view);
            }
        }

        /// <summary>Sets a line based detail item's length; false if it is point based.</summary>
        private static bool StretchAcross(FamilyInstance instance, double x0Mm, double x1Mm, int scale)
        {
            try
            {
                var location = instance.Location as LocationCurve;
                if (location == null) return false;
                double y = location.Curve.GetEndPoint(0).Y;
                location.Curve = Line.CreateBound(new XYZ(PaperToFt(x0Mm, scale), y, 0.0), new XYZ(PaperToFt(x1Mm, scale), y, 0.0));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool DetailLine(Document doc, View view, XYZ p0, XYZ p1, GraphicsStyle style)
        {
            if (p0.DistanceTo(p1) < doc.Application.ShortCurveTolerance) return false;
            DetailCurve curve = doc.Create.NewDetailCurve(view, Line.CreateBound(p0, p1));
            if (style != null)
            {
                try
                {
                    curve.LineStyle = style;
                }
                catch (Exception)
                {
                }
            }
            return true;
        }

        /// <summary>A text note placed by its top left corner; upright, or written upwards from its bottom left corner.</summary>
        private static void TextNoteAt(Document doc, View view, XYZ point, string text, ElementId typeId, bool upwards = false)
        {
            var options = new TextNoteOptions(typeId)
            {
                HorizontalAlignment = HorizontalTextAlignment.Left,
                VerticalAlignment = upwards ? VerticalTextAlignment.Bottom : VerticalTextAlignment.Top,
            };
            if (upwards) options.Rotation = Math.PI / 2.0;
            TextNote.Create(doc, view.Id, point, text ?? "", options);
        }

        /// <summary>A transfer source: a {token} or a parameter on the model element (instance, then type).</summary>
        private static string ResolveSource(SbRecord rec, string source, string equipment, out bool found)
        {
            string token = source.ToLowerInvariant();
            found = true;
            switch (token)
            {
                case "{level}": return rec.LevelName;
                case "{level_abbr}": return rec.LevelAbbr;
                case "{room}": return rec.RoomLabel;
                case "{mark}": return rec.Mark;
                case "{type_mark}":
                case "{type mark}": return rec.TypeMark;
                case "{equipment}": return equipment;
                case "{family}": return rec.Family;
                case "{type}": return rec.Type;
                case "{panel}": return SbModel.PanelLabel(rec.Element);
            }
            if (SbLogic.Tokens.Contains(token))
            {
                string extra;
                return rec.Extra.TryGetValue(token, out extra) ? extra : "";
            }
            string value = SbCore.ParamText(SbCore.FindParam(rec.Element, source, true));
            found = value != null;
            return value ?? "";
        }

        private static void Bump(Dictionary<string, int> map, string key)
        {
            int n;
            map.TryGetValue(key, out n);
            map[key] = n + 1;
        }

        // ------------------------------------------------------------------ build a schematic

        private static SbResult BuildSchematic(UIDocument uidoc, Document doc, SbJob job, SbTab tab)
        {
            SbSettings settings = job.Settings;
            int scale = Math.Max(1, SbLogic.ToInt(settings.Get("scale"), 1));
            var issues = new List<string>();
            var lines = new List<string>();
            bool isLv = tab.Kind == "lv";
            bool connect = !isLv && settings.On("connect_" + tab.Key);

            List<string[]> equipmentRows = SbLogic.DecodeRows(settings.Get("equipment_" + tab.Key), SbLogic.RowWidth)
                .Where(r => SbLogic.RowFamilies(r).Count > 0 && r[3].Length > 0).ToList();
            List<string[]> browserRows = SbLogic.DecodeRows(settings.Get("browser_" + tab.Key), 2).Where(r => r[0].Length > 0).ToList();

            // ---- levels
            List<SbLevelInfo> allLevels = SbModel.ReadLevels(doc);
            var include = new Dictionary<string, bool>();
            var abbrOf = new Dictionary<string, string>();
            foreach (SbLogic.LevelRow row in SbLogic.LevelRows(settings, allLevels.Select(l => l.Name)))
            {
                include[row.Name] = row.Include;
                abbrOf[row.Name] = row.Abbr;
            }
            foreach (SbLevelInfo level in allLevels)
            {
                level.Abbr = abbrOf.ContainsKey(level.Name) ? abbrOf[level.Name] : "";
                level.Label = SbLogic.FormatLevelLabel(settings.Get("level_label"), level.Name, level.Abbr);
            }
            List<SbLevelInfo> levels = allLevels.Where(l => !include.ContainsKey(l.Name) || include[l.Name]).ToList();
            if (levels.Count == 0) return SbResult.Fail("No levels are ticked in Settings, so there is nothing to draw.");
            Dictionary<long, SbLevelInfo> levelById = levels.ToDictionary(l => l.Id);
            Dictionary<long, SbLevelInfo> allLevelById = allLevels.ToDictionary(l => l.Id);

            // ---- styles and types
            Dictionary<string, GraphicsStyle> lineStyles = SbModel.ReadLineStyles(doc);
            Dictionary<string, TextNoteType> textTypes = SbModel.ReadTextTypes(doc);
            Func<string, string, GraphicsStyle> styleOf = (key, what) =>
            {
                string name = settings.Get(key);
                GraphicsStyle style;
                if (name.Length == 0) return null;
                if (lineStyles.TryGetValue(name, out style)) return style;
                issues.Add(what + " line style '" + name + "' not found - " + (what == "Level" || what == "Room" ? "default used." : "the level line style is used."));
                return null;
            };
            GraphicsStyle levelStyle = styleOf("level_line_style", "Level");
            GraphicsStyle roomStyle = styleOf("room_line_style", "Room");
            GraphicsStyle lineStyle = (isLv ? styleOf("lv_circuit_line_style", "Circuit") : styleOf("net_line_style_" + tab.Key, tab.Label)) ?? levelStyle;

            TextNoteType fallbackText = textTypes.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => t.Value).FirstOrDefault();
            if (fallbackText == null) return SbResult.Fail("No text note types exist in this project.");
            Func<string, string, TextNoteType, TextNoteType> textOf = (key, what, fallback) =>
            {
                string name = settings.Get(key);
                TextNoteType type;
                if (name.Length > 0 && textTypes.TryGetValue(name, out type)) return type;
                if (name.Length > 0 || what != null && fallback == fallbackText)
                    issues.Add((what ?? "Line label") + " text type '" + name + "' not found - '" + SbCore.ElName(fallback) + "' used.");
                return fallback;
            };
            TextNoteType levelText = textOf("level_text_type", "Level", fallbackText);
            TextNoteType roomText = textOf("room_text_type", "Room", fallbackText);
            TextNoteType lineText = textOf("line_text_type", null, roomText);
            double levelSize = SbModel.TextSizeMm(levelText), levelWf = SbModel.TextWidthFactor(levelText);
            double roomSize = SbModel.TextSizeMm(roomText), roomWf = SbModel.TextWidthFactor(roomText);

            ElementId vftId = SbModel.DraftingViewTypeId(doc);
            if (vftId == null) return SbResult.Fail("No drafting view type exists in this project.");

            // ---- equipment records
            List<SbModel.LinkInfo> links = SbModel.ReadLinks(doc);
            Phase phase = SbModel.LastPhase(doc);
            string roomParam = settings.Get("room_name_param", "Name");
            string roomSource = settings.Get("room_source") == "element" ? "element" : "room";
            string elementRoomParam = settings.Get("room_element_param").Trim();
            if (roomSource == "element" && elementRoomParam.Length == 0)
                return SbResult.Fail("Rooms are set to come from a parameter on the element, but no parameter is named in Settings.");
            var detailSymbols = new Dictionary<string, long>();
            foreach (SbFamilyRow row in SbModel.ReadDetailItems(doc)) detailSymbols[row.Family + "\n" + row.Type] = row.TypeId;

            var records = new List<SbRecord>();
            var seenElements = new HashSet<long>();
            var unreadable = new List<string>();
            var skippedLevels = new Dictionary<string, int>();
            HashSet<long> panels = isLv && settings.On("lv_panels_only") ? SbModel.PanelIds(doc) : null;
            int noSchedule = 0;
            foreach (string[] row in equipmentRows)
            {
                long symbolId;
                if (!detailSymbols.TryGetValue(row[3] + "\n" + row[4], out symbolId))
                {
                    issues.Add(row[0] + ": detail item '" + row[3] + " : " + row[4] + "' is no longer loaded - skipped.");
                    continue;
                }
                var instances = new List<FamilyInstance>();
                foreach (KeyValuePair<string, string> pair in SbLogic.RowFamilies(row))
                {
                    List<FamilyInstance> found = SbModel.CollectInstances(doc, pair.Key, pair.Value);
                    if (found.Count == 0) issues.Add(row[0] + ": no placed instances of '" + SbLogic.PairText(pair.Key, pair.Value) + "'.");
                    foreach (FamilyInstance inst in found)
                    {
                        long key = inst.Id.Value;
                        if (seenElements.Contains(key)) continue;        // a whole family and one of its types must not draw twice
                        if (panels != null && !panels.Contains(key))
                        {
                            noSchedule++;
                            continue;                                     // LV: only equipment that has a panel schedule
                        }
                        seenElements.Add(key);
                        instances.Add(inst);
                    }
                }
                foreach (FamilyInstance inst in instances)
                {
                    // identified against EVERY level, so an element on an unticked level is recognised as such
                    SbRecord rec = SbModel.InstanceRecord(doc, inst, allLevels, links, phase, roomParam, roomSource, elementRoomParam);
                    foreach (string problem in rec.Problems)
                        unreadable.Add("Element " + rec.Id + " (" + (rec.Family.Length > 0 ? rec.Family : "?") + "): could not read " + problem);
                    rec.Equipment = row;
                    rec.SymbolId = symbolId;
                    if (!levelById.ContainsKey(rec.LevelId))
                    {
                        if (allLevelById.ContainsKey(rec.LevelId))
                        {
                            Bump(skippedLevels, allLevelById[rec.LevelId].Name);   // a real level the user has switched off
                            continue;
                        }
                        rec.LevelId = levels[0].Id;
                        rec.NoLevel = true;
                    }
                    rec.LevelName = levelById[rec.LevelId].Name;
                    rec.LevelAbbr = levelById[rec.LevelId].Abbr;
                    records.Add(rec);
                }
            }
            if (noSchedule > 0)
                issues.Add(noSchedule + " element(s) of the paired families have no panel schedule and are left out (untick 'only equipment " +
                           "that has a panel schedule' on the LV tab to draw them).");

            // ---- LV: the circuits between the boards
            var edges = new List<SbEdge>();
            long? mainId = null;
            bool mainNominated = false;
            string circuitNote = "";
            if (isLv)
            {
                var notes = new SbModel.CircuitNotes();
                edges = SbModel.CircuitEdges(doc, records, settings.Get("lv_feeder_label"), notes);
                circuitNote = "Circuits: " + notes.Circuits + " in the project, " + notes.WithBase + " with a supplying panel, " + notes.BasePlaced +
                              " of those supplied by a placed board, " + notes.Edges + " drawn";
                if (records.Count > 0 && edges.Count == 0)
                {
                    if (notes.Circuits == 0)
                        issues.Add("No electrical circuits exist in this project at all, so there is nothing to draw between the boards.");
                    else if (notes.WithBase == 0)
                        issues.Add(notes.Circuits + " circuit(s) exist but none has a supplying panel set, so no feeder can be worked out.");
                    else if (notes.BasePlaced == 0)
                        issues.Add(notes.WithBase + " circuit(s) have a supplying panel, but none of those panels is on this drawing - pair its " +
                                   "family in Equipment, and check the 'only equipment with a panel schedule' setting.");
                    else
                        issues.Add("Circuits were found, but none runs between two boards that are both on the drawing - the loads are equipment " +
                                   "that is not placed here.");
                }
                string wantedMain = settings.Get("lv_main_panel").Trim();
                if (wantedMain.Length > 0)
                {
                    SbRecord main = records.FirstOrDefault(r => SbModel.PanelLabel(r.Element) == wantedMain);
                    if (main != null)
                    {
                        mainId = main.Id;
                        mainNominated = true;
                    }
                    else issues.Add("The Main LV board '" + wantedMain + "' is not on this drawing - it is treated like any other board.");
                }
                // nothing nominated: the origin of the network is the unfed board with the most boards downstream of it
                var downstream = new Dictionary<long, HashSet<long>>();
                Func<long, HashSet<long>> reach = start =>
                {
                    var seen = new HashSet<long> { start };
                    var queue = new Queue<long>();
                    queue.Enqueue(start);
                    while (queue.Count > 0)
                    {
                        long at = queue.Dequeue();
                        foreach (SbEdge e in edges) if (e.Src == at && seen.Add(e.Dst)) queue.Enqueue(e.Dst);
                    }
                    return seen;
                };
                if (mainId == null && edges.Count > 0)
                {
                    var fed = new HashSet<long>(edges.Select(e => e.Dst));
                    SbRecord origin = records.Where(r => !fed.Contains(r.Id) && edges.Any(e => e.Src == r.Id))
                        .OrderByDescending(r => reach(r.Id).Count).FirstOrDefault();
                    if (origin != null)
                    {
                        mainId = origin.Id;
                        lines.Add("Origin of the network: '" + SbModel.PanelLabel(origin.Element) + "' (no Main LV board is nominated, so the unfed " +
                                  "board with the most boards downstream is taken).");
                    }
                }
                if (settings.Get("lv_scope") == "downstream" && mainId != null)
                {
                    HashSet<long> keep = reach(mainId.Value);
                    int before = records.Count;
                    records = records.Where(r => keep.Contains(r.Id)).ToList();
                    edges = edges.Where(e => keep.Contains(e.Src) && keep.Contains(e.Dst)).ToList();
                    if (before > records.Count)
                        lines.Add((before - records.Count) + " board(s) are not fed from the origin and are left out (LV tab: only boards downstream).");
                }
                if (edges.Count > 0)
                {
                    var linked = new HashSet<long>(edges.SelectMany(e => new[] { e.Src, e.Dst }));
                    List<string> loose = records.Where(r => !linked.Contains(r.Id)).Select(r => SbModel.PanelLabel(r.Element)).ToList();
                    if (loose.Count > 0)
                        issues.Add(loose.Count + " board(s) on the drawing have no circuit to or from another board on it: " +
                                   string.Join(", ", loose.Take(8)) + (loose.Count > 8 ? ", ..." : "") + ".");
                }
            }

            // ---- ducts and pipes: the networks joining the placed items
            var nets = new List<SbNet>();
            string netNote = "";
            if (connect)
            {
                var notes = new SbModel.NetNotes();
                nets = SbModel.ReadNets(doc, records, tab.Kind == "duct", settings.Get("systems_" + tab.Key), settings.Get("net_label"), notes);
                string what = tab.Kind == "duct" ? "duct" : "pipe";
                netNote = "Systems: " + notes.Connected + " of " + records.Count + " item(s) have a connected " + what + " connector, " +
                          notes.Networks + " network(s) join two or more items";
                if (notes.Filtered > 0) netNote += ", " + notes.Filtered + " left out by the system keywords";
                if (records.Count > 0 && nets.Count == 0)
                {
                    if (notes.Connected == 0)
                        issues.Add("None of the placed items has a connected " + what + " connector, so no system lines can be drawn.");
                    else if (notes.Filtered > 0)
                        issues.Add("Every connected network was left out by the system keywords '" + settings.Get("systems_" + tab.Key) +
                                   "' on the " + tab.Label + " tab - clear the box to draw every system.");
                    else
                        issues.Add("The placed items are connected, but no network reaches a second item on the drawing.");
                }
                if (notes.OneEnded > 0)
                    lines.Add(notes.OneEnded + " connection(s) lead to nothing else on the drawing and are not drawn.");
                if (notes.Capped) issues.Add("The network walk was stopped at 400,000 elements - some system lines may be missing.");
            }

            foreach (string name in skippedLevels.Keys.OrderBy(n => n, StringComparer.Ordinal))
                issues.Add(skippedLevels[name] + " element(s) are on '" + name + "', which is unticked in Settings - left out.");
            issues.AddRange(unreadable.Take(12));
            if (unreadable.Count > 12) issues.Add("...and " + (unreadable.Count - 12) + " more elements with the same kind of problem.");
            int noLevel = records.Count(r => r.NoLevel);
            if (noLevel > 0) issues.Add(noLevel + " element(s) have no usable level - placed on " + levels[0].Name + ".");
            int noRoom = records.Count(r => r.RoomKey == null);
            if (noRoom > 0 && roomSource == "element")
                issues.Add(noRoom + " element(s) have nothing in '" + elementRoomParam + "', so they are drawn without a room box.");

            // ---- build
            double[] frame = SbLogic.SheetFrame(settings.Get("sheet_size", "A1"), settings.Num("margin_mm", 20.0));
            SbParams basis = SbLogic.LayoutParams(settings);
            View view = null;
            string viewName = "";
            var placed = new Dictionary<long, FamilyInstance>();
            SbLayout layout = null;
            int transferred = 0, linkedCount = 0, stretched = 0, routesDrawn = 0, labelsDrawn = 0;
            string linkParam = settings.Get("link_param").Trim();
            using (var group = new TransactionGroup(doc, "RevoBIM Schematic Builder"))
            {
                group.Start();
                try
                {
                    using (var trans = new Transaction(doc, "Create schematic view"))
                    {
                        SbCore.QuietTransaction(trans);
                        trans.Start();
                        view = ViewDrafting.Create(doc, vftId);
                        viewName = SbLogic.NextViewName(settings.Get("name_" + tab.Key), SbModel.ReadViewNames(doc));
                        try
                        {
                            view.Name = viewName;
                        }
                        catch (Exception)
                        {
                        }
                        if (SbCore.ElName(view) != viewName)
                        {
                            issues.Add("Revit would not accept the view name '" + viewName + "' - left as '" + SbCore.ElName(view) + "'.");
                            viewName = SbCore.ElName(view);
                        }
                        view.Scale = scale;
                        foreach (string[] row in browserRows)
                        {
                            if (row[1].Length == 0) continue;
                            Parameter param = SbCore.FindParam(view, row[0], false);
                            if (param == null)
                            {
                                issues.Add("View parameter '" + row[0] + "' does not exist on drafting views.");
                                continue;
                            }
                            string outcome = SbCore.SetParam(param, row[1]);
                            if (outcome != "ok") issues.Add("View parameter '" + row[0] + "' could not be set (" + outcome + ").");
                        }
                        trans.Commit();
                    }
                    SbLogic.Log("Created '" + viewName + "' at 1:" + scale);

                    using (var trans = new Transaction(doc, "Draw " + tab.Label + " schematic"))
                    {
                        SbCore.QuietTransaction(trans);
                        trans.Start();

                        // place every detail item at the origin first, so its size can be read
                        foreach (SbRecord rec in records)
                        {
                            try
                            {
                                var symbol = doc.GetElement(RevitCompat.Id(rec.SymbolId)) as FamilySymbol;
                                if (!symbol.IsActive) symbol.Activate();
                                placed[rec.Id] = PlaceDetail(doc, view, symbol, XYZ.Zero, PaperToFt(20.0, scale));
                            }
                            catch (Exception err)
                            {
                                issues.Add(rec.Equipment[0] + " " + (rec.Mark.Length > 0 ? rec.Mark : rec.Id.ToString(CultureInfo.InvariantCulture)) +
                                           ": detail item could not be placed (" + SbCore.LastLine(err) + ").");
                            }
                        }
                        doc.Regenerate();

                        // measure
                        var layoutRecords = new List<SbLogic.LayoutRecord>();
                        foreach (SbRecord rec in records)
                        {
                            FamilyInstance inst;
                            if (!placed.TryGetValue(rec.Id, out inst)) continue;
                            BoundingBoxXYZ box = null;
                            try
                            {
                                box = inst.get_BoundingBox(view);
                            }
                            catch (Exception)
                            {
                            }
                            rec.W = 20.0;
                            rec.H = 10.0;
                            if (box != null)
                            {
                                rec.W = Math.Max(FtToPaper(box.Max.X - box.Min.X, scale), 1.0);
                                rec.H = Math.Max(FtToPaper(box.Max.Y - box.Min.Y, scale), 1.0);
                                rec.MinX = box.Min.X;
                                rec.MinY = box.Min.Y;
                            }
                            layoutRecords.Add(new SbLogic.LayoutRecord
                            {
                                Id = rec.Id, LevelKey = rec.LevelId, RoomKey = rec.RoomKey, RoomLabel = rec.RoomLabel,
                                Sort = rec.Mark.Length > 0 ? rec.Mark : rec.TypeMark, W = rec.W, H = rec.H,
                            });
                        }

                        // lay out
                        List<SbLevelRow> levelRows = levels.Select(l => new SbLevelRow
                        {
                            Key = l.Id, Label = l.Label, LabelW = SbLogic.TextWidth(l.Label, levelSize, levelWf), LabelH = SbLogic.TextHeight(levelSize),
                        }).ToList();
                        Dictionary<long, List<SbGroup>> groups = SbLogic.BuildGroups(layoutRecords, roomSize, roomWf);
                        if (isLv) layout = SbPlan.PlanLv(levelRows, groups, edges, frame, SbPlan.LvParams(settings, basis), mainId);
                        else if (nets.Count > 0) layout = SbPlan.PlanRisers(levelRows, groups, nets, frame, SbPlan.NetParams(settings, basis));
                        else layout = SbLogic.LayoutSchematic(levelRows, groups, frame, basis);

                        // move the detail items into place
                        Dictionary<long, SbRecord> recById = records.ToDictionary(r => r.Id);
                        foreach (KeyValuePair<long, double[]> item in layout.Items)
                        {
                            FamilyInstance inst;
                            if (!placed.TryGetValue(item.Key, out inst)) continue;
                            SbRecord rec = recById[item.Key];
                            double pad;
                            layout.Pads.TryGetValue(item.Key, out pad);     // centred in a slot wide enough for its lines
                            try
                            {
                                ElementTransformUtils.MoveElement(doc, inst.Id,
                                    new XYZ(PaperToFt(item.Value[0] + pad, scale) - rec.MinX, PaperToFt(item.Value[1], scale) - rec.MinY, 0.0));
                            }
                            catch (Exception)
                            {
                                issues.Add("Element " + item.Key + ": detail item could not be moved.");
                            }
                        }

                        // level lines and labels, room boxes and labels
                        foreach (double[] line in layout.Lines) DetailLine(doc, view, At(line[0], line[1], scale), At(line[2], line[1], scale), levelStyle);
                        foreach (SbLabel label in layout.LevelLabels) TextNoteAt(doc, view, At(label.X, label.Y, scale), label.Text, levelText.Id);
                        foreach (double[] box in layout.Boxes)
                        {
                            double[][] corners = { new[] { box[0], box[1] }, new[] { box[2], box[1] }, new[] { box[2], box[3] }, new[] { box[0], box[3] } };
                            for (int i = 0; i < 4; i++)
                                DetailLine(doc, view, At(corners[i][0], corners[i][1], scale), At(corners[(i + 1) % 4][0], corners[(i + 1) % 4][1], scale), roomStyle);
                        }
                        foreach (SbLabel label in layout.Labels)
                            if (!string.IsNullOrEmpty(label.Text)) TextNoteAt(doc, view, At(label.X, label.Y, scale), label.Text, roomText.Id);

                        // the married model element's id, so the pair can be found again later
                        int linkMissing = 0;
                        if (linkParam.Length > 0)
                        {
                            foreach (SbRecord rec in records)
                            {
                                FamilyInstance inst;
                                if (!placed.TryGetValue(rec.Id, out inst)) continue;
                                Parameter param = SbCore.FindParam(inst, linkParam, false);
                                if (param == null) linkMissing++;
                                else if (SbCore.SetParam(param, rec.Id.ToString(CultureInfo.InvariantCulture)) == "ok") linkedCount++;
                            }
                            if (linkMissing > 0)
                                issues.Add("'" + linkParam + "' is not on " + linkMissing + " of the detail items, so they cannot be found again from the " +
                                           "Married Element List - add it to those families as a text instance parameter.");
                        }
                        else
                            issues.Add("No linked element ID parameter is named in Settings, so the detail items are not married to their model elements.");

                        // a board with several lines leaving it is stretched to span them, through the parameter named on its row
                        var stretchFailed = new Dictionary<string, int>();
                        if (isLv)
                        {
                            double over = settings.Num("lv_stretch_over_mm", 9.0);
                            foreach (SbRecord rec in records)
                            {
                                FamilyInstance inst;
                                string paramName = SbLogic.RowStretchParam(rec.Equipment);
                                double want;
                                if (paramName.Length == 0 || !placed.TryGetValue(rec.Id, out inst) || !layout.Widths.TryGetValue(rec.Id, out want) || want <= 0) continue;
                                Parameter param = SbCore.FindParam(inst, paramName, false);
                                try
                                {
                                    if (param == null) throw new InvalidOperationException("missing");
                                    param.Set(PaperToFt(want + 2.0 * over, scale));      // a little past the last circuit each end
                                    stretched++;
                                }
                                catch (Exception)
                                {
                                    Bump(stretchFailed, paramName);
                                }
                            }
                            foreach (string name in stretchFailed.Keys.OrderBy(n => n, StringComparer.Ordinal))
                                issues.Add("'" + name + "' could not be set on " + stretchFailed[name] + " detail item(s) - it has to be a length INSTANCE " +
                                           "parameter on the detail item family.");

                            // the nominated Main LV board spans its outgoing ways, where its family is line based
                            double width;
                            if (mainNominated && placed.ContainsKey(mainId.Value) && settings.On("lv_stretch_main") &&
                                layout.Widths.TryGetValue(mainId.Value, out width) && width > 0 && layout.Items.ContainsKey(mainId.Value))
                            {
                                double x0 = layout.Items[mainId.Value][0];
                                if (StretchAcross(placed[mainId.Value], x0, x0 + width, scale))
                                    lines.Add("The Main LV board was stretched across its " + width.ToString("0", CultureInfo.InvariantCulture) + "mm of outgoing ways.");
                                else
                                    issues.Add("The Main LV board's detail item is not line based, so it could not be stretched across its ways - it is " +
                                               "drawn at its own size.");
                            }
                        }

                        // LV: the feeders, one orthogonal dog leg per circuit, with the circuit's data written up its last run
                        double textOffset = 1.0;
                        foreach (SbRoute route in layout.Routes)
                        {
                            for (int i = 0; i + 1 < route.Points.Count; i++)
                            {
                                try
                                {
                                    DetailLine(doc, view, At(route.Points[i][0], route.Points[i][1], scale),
                                        At(route.Points[i + 1][0], route.Points[i + 1][1], scale), lineStyle);
                                }
                                catch (Exception)
                                {
                                    issues.Add("Circuit " + (route.Label.Length > 0 ? route.Label : "?") + ": a segment could not be drawn.");
                                }
                            }
                            routesDrawn++;
                            var edge = route.Tag as SbEdge;
                            if (edge == null || edge.Text.Length == 0 || route.Points.Count < 2) continue;
                            double[] a = route.Points[route.Points.Count - 2], b = route.Points[route.Points.Count - 1];
                            try
                            {
                                TextNoteAt(doc, view, At(b[0] - textOffset, Math.Min(a[1], b[1]) + textOffset, scale), edge.Text, lineText.Id, true);
                                labelsDrawn++;
                            }
                            catch (Exception)
                            {
                            }
                        }

                        // ducts and pipes: the risers, their branches and the drops into each item
                        foreach (double[] seg in layout.Segments)
                        {
                            try
                            {
                                if (DetailLine(doc, view, At(seg[0], seg[1], scale), At(seg[2], seg[3], scale), lineStyle)) routesDrawn++;
                            }
                            catch (Exception)
                            {
                            }
                        }
                        foreach (SbLabel label in layout.LineLabels)
                        {
                            try
                            {
                                TextNoteAt(doc, view, At(label.X - textOffset, label.Y + textOffset, scale), label.Text, lineText.Id, true);
                                labelsDrawn++;
                            }
                            catch (Exception)
                            {
                            }
                        }

                        // parameter transfer: the shared list, or whatever the row overrides it with
                        List<KeyValuePair<string, string>> shared = SbLogic.ParseTransfer(settings.Get("transfer"));
                        List<SbLogic.Template> templates = SbLogic.DecodeTemplates(settings.Get("templates"));
                        var pairsFor = new Dictionary<string[], List<KeyValuePair<string, string>>>();
                        foreach (string[] row in equipmentRows) pairsFor[row] = SbLogic.EffectiveTransfer(row, shared, templates);
                        List<string> skippedRows = equipmentRows.Where(r => pairsFor[r].Count == 0).Select(r => r[0].Length > 0 ? r[0] : "(unnamed)").ToList();
                        var missingTarget = new Dictionary<string, int>();
                        var typeTarget = new Dictionary<string, int>();
                        var missingSource = new Dictionary<string, int>();
                        foreach (SbRecord rec in records)
                        {
                            FamilyInstance inst;
                            if (!placed.TryGetValue(rec.Id, out inst)) continue;
                            foreach (KeyValuePair<string, string> pair in pairsFor[rec.Equipment])
                            {
                                bool found;
                                string value = ResolveSource(rec, pair.Key, rec.Equipment[0], out found);
                                if (!found)
                                {
                                    Bump(missingSource, pair.Key);
                                    continue;
                                }
                                Parameter param = SbCore.FindParam(inst, pair.Value, false);
                                if (param == null)
                                {
                                    Bump(SbCore.FindParam(inst, pair.Value, true) != null ? typeTarget : missingTarget, pair.Value);
                                    continue;
                                }
                                if (SbCore.SetParam(param, value) == "ok") transferred++;
                            }
                        }
                        foreach (string target in missingTarget.Keys.OrderBy(n => n, StringComparer.Ordinal))
                            issues.Add("Detail items carry no parameter '" + target + "' - add it to the detail item family as an instance parameter, " +
                                       "or take that line out of the transfer list (" + missingTarget[target] + " skipped).");
                        foreach (string target in typeTarget.Keys.OrderBy(n => n, StringComparer.Ordinal))
                            issues.Add("'" + target + "' is a TYPE parameter on the detail item, so writing it would change every item of that type - " +
                                       "skipped (" + typeTarget[target] + "). Use an instance parameter instead.");
                        if (skippedRows.Count > 0)
                            issues.Add("No parameters written for: " + string.Join(", ", skippedRows) + " (set to skip in the Equipment table).");
                        foreach (string source in missingSource.Keys.OrderBy(n => n, StringComparer.Ordinal))
                            issues.Add("Model elements carry no parameter '" + source + "' on the instance or its type (" + missingSource[source] + " skipped).");

                        trans.Commit();
                    }
                    group.Assimilate();
                }
                catch (Exception)
                {
                    try
                    {
                        group.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    throw;
                }
            }

            string sheet = settings.Get("sheet_size", "A1");
            double sheetH = frame[3] - frame[1];
            if (!layout.Fits)
                issues.Add("The schematic is " + layout.Height.ToString("0", CultureInfo.InvariantCulture) + "mm tall against " +
                           sheetH.ToString("0", CultureInfo.InvariantCulture) + "mm of " + sheet + " - it is drawn in full and nothing overlaps, but it " +
                           "runs past the sheet. A bigger sheet size in Settings, or a tighter room gap, will bring it back in.");
            var wrapped = new List<string>();
            foreach (SbLevelInfo level in levels)
            {
                int rows;
                if (layout.Rows.TryGetValue(level.Id, out rows) && rows > 1) wrapped.Add(level.Name + " (" + rows + " rows)");
            }
            if (settings.On("open_view") && view != null)
            {
                try
                {
                    uidoc.ActiveView = view;
                    foreach (UIView uiview in uidoc.GetOpenUIViews())
                        if (uiview.ViewId.Value == view.Id.Value) uiview.ZoomToFit();
                }
                catch (Exception)
                {
                }
            }

            lines.Add("View: " + viewName + " (1:" + scale + ", " + sheet + ")");
            lines.Add("Levels drawn: " + levels.Count + " of " + allLevels.Count + " in the project");
            lines.Add("Equipment placed: " + placed.Count + " of " + records.Count);
            lines.Add("Rooms boxed: " + layout.Boxes.Count + "   Items with no room: " + noRoom);
            if (isLv)
            {
                lines.Add(circuitNote);
                if (stretched > 0) lines.Add("Boards stretched to span their circuits: " + stretched);
                lines.Add("Feeders drawn: " + routesDrawn + " of " + edges.Count + " circuit(s) between the placed equipment, " + labelsDrawn + " labelled");
                if (layout.Clashes.Count > 0)
                    issues.Add(layout.Clashes.Count + " feeder run(s) pass through a panel they do not serve - these are the feeders that go down or " +
                               "sideways, which are routed but not kept clear of yet.");
            }
            else if (connect)
            {
                lines.Add(netNote);
                lines.Add("Risers drawn: " + layout.Risers + " (" + routesDrawn + " line(s), " + labelsDrawn + " labelled)");
            }
            if (layout.Right > frame[2] + 0.001)
                lines.Add("The drawing was widened to " + (layout.Right - frame[0]).ToString("0", CultureInfo.InvariantCulture) +
                          "mm to keep the lines clear of the equipment");
            lines.Add("Drawing height: " + layout.Height.ToString("0", CultureInfo.InvariantCulture) + "mm of the " +
                      sheetH.ToString("0", CultureInfo.InvariantCulture) + "mm available on " + sheet);
            if (wrapped.Count > 0) lines.Add("Levels given extra room: " + string.Join(", ", wrapped));
            lines.Add("Parameter values transferred: " + transferred);
            if (linkParam.Length > 0) lines.Add("Married to their model elements via '" + linkParam + "': " + linkedCount);
            if (browserRows.Count > 0) lines.Add("Browser parameters written: " + browserRows.Count(r => r[1].Length > 0));
            if (issues.Count > 0)
            {
                lines.Add("");
                lines.Add("Needs a look:");
                lines.AddRange(issues.Select(i => "  - " + i));
            }
            string summary = viewName + ": " + placed.Count + " equipment across " + levels.Count + " level(s)";
            if (issues.Count > 0) summary += "  |  " + issues.Count + " item(s) need a look";
            SbLogic.Log(summary);
            return new SbResult { Ok = true, Summary = summary, Lines = lines, Issues = issues.Count };
        }

        // ------------------------------------------------------------------ Married Element List: run parameter templates

        private static SbResult RunTemplate(Document doc, SbJob job)
        {
            SbSettings settings = job.Settings;
            if (job.Batches.Count == 0) return SbResult.Fail("Nothing ticked has a template to run.");
            string linkParam = settings.Get("link_param").Trim();
            if (linkParam.Length == 0) return SbResult.Fail("No linked element ID parameter is named in Settings.");

            List<SbLevelInfo> allLevels = SbModel.ReadLevels(doc);
            var abbrOf = new Dictionary<string, string>();
            foreach (SbLogic.LevelRow row in SbLogic.LevelRows(settings, allLevels.Select(l => l.Name))) abbrOf[row.Name] = row.Abbr;
            Dictionary<long, SbLevelInfo> levelById = allLevels.ToDictionary(l => l.Id);
            List<SbModel.LinkInfo> links = SbModel.ReadLinks(doc);
            Phase phase = SbModel.LastPhase(doc);
            string roomParam = settings.Get("room_name_param", "Name");
            string roomSource = settings.Get("room_source") == "element" ? "element" : "room";
            string elementRoomParam = settings.Get("room_element_param").Trim();

            int written = 0, unchanged = 0, touched = 0;
            var issues = new List<string>();
            var lines = new List<string>();
            var missingModel = new List<string>();
            var missingTarget = new Dictionary<string, int>();
            var typeTarget = new Dictionary<string, int>();
            var missingSource = new Dictionary<string, int>();
            var perTemplate = new List<string>();
            int totalTicked = job.Batches.Sum(b => b.DetailIds.Count);

            using (var trans = new Transaction(doc, "RevoBIM apply template(s) " + string.Join(", ", job.Batches.Take(3).Select(b => b.Template))))
            {
                SbCore.QuietTransaction(trans);
                trans.Start();
                try
                {
                    foreach (SbLogic.Batch batch in job.Batches)
                    {
                        int writtenBefore = written, touchedBefore = touched;
                        foreach (long detailId in batch.DetailIds)
                        {
                            Element detail = doc.GetElement(RevitCompat.Id(detailId));
                            if (detail == null)
                            {
                                missingModel.Add("detail item " + detailId + " no longer exists");
                                continue;
                            }
                            long? linkId = SbLogic.LinkIdOf(SbCore.ParamText(SbCore.FindParam(detail, linkParam, false)));
                            Element model = linkId.HasValue ? doc.GetElement(RevitCompat.Id(linkId.Value)) : null;
                            if (model == null)
                            {
                                missingModel.Add("detail item " + detailId + ": model element " + (linkId.HasValue ? linkId.Value.ToString(CultureInfo.InvariantCulture) : "?") + " not found");
                                continue;
                            }
                            SbRecord rec = SbModel.InstanceRecord(doc, model, allLevels, links, phase, roomParam, roomSource, elementRoomParam);
                            SbLevelInfo level;
                            rec.LevelName = levelById.TryGetValue(rec.LevelId, out level) ? level.Name : "";
                            rec.LevelAbbr = abbrOf.ContainsKey(rec.LevelName) ? abbrOf[rec.LevelName] : "";
                            touched++;
                            foreach (KeyValuePair<string, string> pair in batch.Pairs)
                            {
                                bool found;
                                string value = ResolveSource(rec, pair.Key, "", out found);
                                if (!found)
                                {
                                    Bump(missingSource, pair.Key);
                                    continue;
                                }
                                Parameter param = SbCore.FindParam(detail, pair.Value, false);
                                if (param == null)
                                {
                                    Bump(SbCore.FindParam(detail, pair.Value, true) != null ? typeTarget : missingTarget, pair.Value);
                                    continue;
                                }
                                if ((SbCore.ParamText(param) ?? "") == value)
                                {
                                    unchanged++;
                                    continue;
                                }
                                if (SbCore.SetParam(param, value) == "ok") written++;
                                else issues.Add("Detail item " + detailId + ": '" + pair.Value + "' would not take '" + value + "'.");
                            }
                        }
                        perTemplate.Add("Template '" + batch.Template + "': " + (touched - touchedBefore) + " detail item(s), " + (written - writtenBefore) + " value(s) written");
                    }
                    trans.Commit();
                }
                catch (Exception)
                {
                    try
                    {
                        trans.RollBack();
                    }
                    catch (Exception)
                    {
                    }
                    throw;
                }
            }

            issues.InsertRange(0, missingModel.Take(12));
            if (missingModel.Count > 12) issues.Add("...and " + (missingModel.Count - 12) + " more with no model element.");
            foreach (string target in missingTarget.Keys.OrderBy(n => n, StringComparer.Ordinal))
                issues.Add("Detail items carry no parameter '" + target + "' (" + missingTarget[target] + " skipped).");
            foreach (string target in typeTarget.Keys.OrderBy(n => n, StringComparer.Ordinal))
                issues.Add("'" + target + "' is a TYPE parameter on the detail item - skipped (" + typeTarget[target] + ").");
            foreach (string source in missingSource.Keys.OrderBy(n => n, StringComparer.Ordinal))
                issues.Add("Model elements carry no parameter '" + source + "' (" + missingSource[source] + " skipped).");

            lines.AddRange(perTemplate);
            lines.Add("Detail items run: " + touched + " of " + totalTicked + " ticked");
            lines.Add("Values written: " + written + "   already correct: " + unchanged);
            if (job.Orphans.Count > 0) lines.Add("Left out with no template assigned: " + job.Orphans.Count);
            if (issues.Count > 0)
            {
                lines.Add("");
                lines.Add("Needs a look:");
                lines.AddRange(issues.Select(i => "  - " + i));
            }
            string summary = job.Batches.Count == 1
                ? job.Batches[0].Template + ": " + written + " value(s) written onto " + touched + " detail item(s)"
                : job.Batches.Count + " templates: " + written + " value(s) written onto " + touched + " detail item(s)";
            if (issues.Count > 0) summary += "  |  " + issues.Count + " item(s) need a look";
            SbLogic.Log(summary);
            return new SbResult { Ok = true, Kind = "template", Summary = summary, Lines = lines, Issues = issues.Count };
        }
    }
}
