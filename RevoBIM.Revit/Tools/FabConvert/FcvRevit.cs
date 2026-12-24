using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Fabrication;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using RevoBIM.Helpers;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Tools.FabConvert
{
    /// <summary>Names, version and files of FAB Convert (new, not in pyRevit).</summary>
    public static class FcvCore
    {
        public const string Version = "1.0.0";
        public const string Tool = "FAB Convert";
        public const string DebugFile = "fab_convert_debug.txt";
        public const string ErrorFile = "fab_convert_last_error.txt";

        public static string Folder() { return Path.Combine(RevoBuild.DataDir(), "fab_convert"); }
        public static string RulesPath() { return Path.Combine(Folder(), "dw144.txt"); }
    }

    /// <summary>What to read: the active view, the entire project or the selection; ducts, pipes; a node per system type or per system.</summary>
    public sealed class FcvScope
    {
        public Fab.Scope Scope = Fab.Scope.ActiveView;
        public bool Ducts = true, Pipes;
        public bool PerSystem;
    }

    /// <summary>
    /// FAB Convert's Revit side. Read lists the design systems and the loaded fabrication services. Run does the conversion
    /// with Revit's own Design to Fabrication converter, one system at a time, in a transaction group: a trial run is the
    /// real thing with the group rolled back at the end, so what it reports is Revit's answer and not a guess.
    /// In-line items (dampers, valves, caps...) are matched with the converter's family-to-part map. Other fittings cannot be
    /// mapped that way; for those the parts not chosen are excluded from Design to Fabrication while the system converts
    /// (OverrideServiceButtonExclusion, this Revit session only) and put back straight after.
    /// </summary>
    public static class FcvRevit
    {
        private static readonly BuiltInCategory[] DuctCats =
            { BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting, BuiltInCategory.OST_DuctAccessory, BuiltInCategory.OST_FlexDuctCurves };
        private static readonly BuiltInCategory[] PipeCats =
            { BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_FlexPipeCurves };

        // ------------------------------------------------------------------ reading

        public static FcvSnapshot Read(Document doc, View view, ICollection<ElementId> selection, FcvScope o, FabLog log)
        {
            var sw = Stopwatch.StartNew();
            var snap = new FcvSnapshot
            {
                Project = doc.Title,
                ViewOnly = o.Scope != Fab.Scope.Project,
                Scope = o.Scope == Fab.Scope.Project ? "the whole project" : o.Scope == Fab.Scope.Selection ? "the selection" : "view '" + view.Name + "'",
            };
            var cats = new List<BuiltInCategory>();
            if (o.Ducts) cats.AddRange(DuctCats);
            if (o.Pipes) cats.AddRange(PipeCats);
            var elements = new List<Element>();
            if (cats.Count > 0 && !(o.Scope == Fab.Scope.Selection && (selection == null || selection.Count == 0)))
            {
                FilteredElementCollector col = o.Scope == Fab.Scope.Selection ? new FilteredElementCollector(doc, selection)
                    : o.Scope == Fab.Scope.ActiveView ? new FilteredElementCollector(doc, view.Id) : new FilteredElementCollector(doc);
                elements = col.WherePasses(new ElementMulticategoryFilter(cats)).WhereElementIsNotElementType().ToElements().ToList();
            }

            var inScope = new HashSet<ElementId>(elements.Select(e => e.Id));
            var systems = new Dictionary<string, FcvSystem>();
            foreach (Element e in elements)
            {
                try { AddElement(doc, e, o, inScope, systems); }
                catch (Exception err) { log.Write("read: " + e.Id + " skipped: " + err.Message.Trim()); }
            }
            foreach (FcvSystem s in systems.Values)
                s.Rows = s.Rows.OrderBy(r => r.Kind).ThenByDescending(r => r.Count).ToList();
            snap.Systems = systems.Values.OrderBy(s => s.Pipe).ThenBy(s => s.Name).ToList();
            if (o.Ducts) Pressures(doc, snap, o, log);
            log.Write("read: " + snap.Scope + ", " + elements.Count + " element(s), " + snap.Systems.Count + " system(s), " + sw.ElapsedMilliseconds + " ms");

            FabricationConfiguration cfg = Fab.Config(doc);
            snap.HasConfiguration = cfg != null;
            using (var probe = new FcvProbe(doc))
            {
                foreach (FabricationService s in Fab.Services(doc)) snap.Services.Add(ReadService(s, probe));
                log.Write("probe: " + probe.Tell());
            }
            log.Write("services: " + (cfg == null ? "no configuration" : snap.Services.Count + " loaded, " + snap.Services.Sum(s => s.Buttons.Count) + " part button(s)") + ", " + sw.ElapsedMilliseconds + " ms");
            foreach (FcvSystem s in snap.Systems)
                log.Write("system: " + s.Name + ", " + s.Elements.Count + " element(s), " + FcvText.F(s.PressurePa, "0") + " Pa, " + FcvText.F(s.MaxVelocity) + " m/s, held " + s.Elements.Count(e => e.Hold.Length > 0));
            return snap;
        }

        private static void AddElement(Document doc, Element e, FcvScope o, HashSet<ElementId> inScope, Dictionary<string, FcvSystem> systems)
        {
            BuiltInCategory cat = e.Category.BuiltInCategory;
            bool pipe = PipeCats.Contains(cat);
            string name = SystemName(doc, e, pipe, o.PerSystem);
            string key = (pipe ? "Pipe|" : "Duct|") + name;
            FcvSystem s;
            if (!systems.TryGetValue(key, out s)) systems[key] = s = new FcvSystem { Key = key, Name = name, Pipe = pipe };

            var x = new FcvElement { Id = e.Id.Value, SystemKey = key };
            Element type = doc.GetElement(e.GetTypeId());
            string family = type is ElementType ? ((ElementType)type).FamilyName : "";
            x.FamilyKey = family + "|" + (type == null ? e.Name : type.Name);
            x.Kind = KindOf(e, cat, type);
            bool inline = e is FamilyInstance && (cat == BuiltInCategory.OST_DuctAccessory || cat == BuiltInCategory.OST_PipeAccessory ||
                                                  x.Kind == FcvKind.Cap || x.Kind == FcvKind.Damper || x.Kind == FcvKind.Valve);
            Geometry(e, x, inScope);
            if (x.Kind == FcvKind.Straight)
            {
                Parameter len = e.get_Parameter(BuiltInParameter.CURVE_ELEM_LENGTH);
                x.LengthMm = len == null ? 0 : Fab.Mm(len.AsDouble());
                Parameter v = e.get_Parameter(BuiltInParameter.RBS_VELOCITY);
                if (!pipe && v != null && v.HasValue) x.VelocityMs = UnitUtils.ConvertFromInternalUnits(v.AsDouble(), UnitTypeId.MetersPerSecond);
            }
            x.Hold = Hold(doc, e);
            try { x.Insulated = InsulationLiningBase.GetInsulationIds(doc, e.Id).Count > 0 || InsulationLiningBase.GetLiningIds(doc, e.Id).Count > 0; } catch (Exception) { }
            x.HasText = HasText(e, BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS) || (e is FamilyInstance && inline && HasText(e, BuiltInParameter.ALL_MODEL_MARK));
            s.Elements.Add(x);

            FcvRow row = s.Rows.FirstOrDefault(r => r.FamilyKey == x.FamilyKey);
            if (row == null)
                s.Rows.Add(row = new FcvRow
                {
                    FamilyKey = x.FamilyKey, Label = family + ": " + (type == null ? e.Name : type.Name), Kind = x.Kind, Shape = x.Shape, Inline = inline,
                    SymbolId = e.GetTypeId().Value,
                });
            else if (row.Shape != x.Shape) row.Shape = FcvShape.Any;
            row.Count++;
        }

        private static bool HasText(Element e, BuiltInParameter id)
        {
            Parameter p = e.get_Parameter(id);
            return p != null && !string.IsNullOrWhiteSpace(p.AsString());
        }

        private static string Hold(Document doc, Element e)
        {
            if (e.GroupId != null && e.GroupId != ElementId.InvalidElementId) return "in a model group";
            if (e.DesignOption != null) return "in a design option";
            if (e.Pinned) return "pinned";
            if (doc.IsWorkshared)
            {
                try { if (WorksharingUtils.GetCheckoutStatus(doc, e.Id) == CheckoutStatus.OwnedByOtherUser) return "being edited by someone else"; }
                catch (Exception) { }
            }
            return "";
        }

        private static string SystemName(Document doc, Element e, bool pipe, bool perSystem)
        {
            if (perSystem)
            {
                Parameter n = e.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM);
                string v = n == null ? null : n.AsString();
                if (!string.IsNullOrWhiteSpace(v)) return v;
            }
            Parameter p = e.get_Parameter(pipe ? BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM : BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM);
            Element t = p == null || p.StorageType != StorageType.ElementId ? null : doc.GetElement(p.AsElementId());
            if (t != null) return t.Name;
            ConnectorManager cm = Fab.Manager(e);
            if (cm != null)
                foreach (Connector c in cm.Connectors)
                {
                    MEPSystem ms = null;
                    try { ms = c.MEPSystem; } catch (Exception) { }
                    Element mt = ms == null ? null : doc.GetElement(ms.GetTypeId());
                    if (mt != null) return perSystem ? ms.Name : mt.Name;
                }
            return "(no system)";
        }

        private static FcvKind KindOf(Element e, BuiltInCategory cat, Element type)
        {
            if (cat == BuiltInCategory.OST_FlexDuctCurves || cat == BuiltInCategory.OST_FlexPipeCurves) return FcvKind.Flex;
            if (e is MEPCurve) return FcvKind.Straight;
            PartType pt = PartType.Undefined;
            var fs = type as FamilySymbol;
            Parameter p = fs == null ? null : fs.Family.get_Parameter(BuiltInParameter.FAMILY_CONTENT_PART_TYPE);
            if (p != null) pt = (PartType)p.AsInteger();
            switch (pt)
            {
                case PartType.Elbow: return FcvKind.Bend;
                case PartType.Tee: case PartType.LateralTee: case PartType.Wye: case PartType.Pants: return FcvKind.Tee;
                case PartType.Cross: case PartType.LateralCross: return FcvKind.Cross;
                case PartType.Transition: return FcvKind.Transition;
                case PartType.Offset: return FcvKind.Offset;
                case PartType.TapAdjustable: case PartType.TapPerpendicular: case PartType.SpudAdjustable: case PartType.SpudPerpendicular: return FcvKind.Tap;
                case PartType.Cap: case PartType.EndCap: return FcvKind.Cap;
                case PartType.Union: case PartType.PipeFlange: case PartType.PipeMechanicalCoupling: return FcvKind.Union;
                case PartType.Damper: return FcvKind.Damper;
                case PartType.ValveNormal: case PartType.ValveBreaksInto: return FcvKind.Valve;
            }
            FcvKind named = fs == null ? FcvKind.Other : FcvMatch.KindOf(fs.FamilyName + " " + fs.Name);
            bool accessory = cat == BuiltInCategory.OST_DuctAccessory || cat == BuiltInCategory.OST_PipeAccessory;
            if (accessory) return named == FcvKind.Damper || named == FcvKind.Valve ? named : FcvKind.Accessory;
            return named;
        }

        private static List<Connector> Ends(Element e)
        {
            var l = new List<Connector>();
            ConnectorManager cm = Fab.Manager(e);
            if (cm == null) return l;
            foreach (Connector c in cm.Connectors)
                if (c.ConnectorType == ConnectorType.End && (c.Domain == Domain.DomainHvac || c.Domain == Domain.DomainPiping)) l.Add(c);
            return l;
        }

        private static double[] V(XYZ p) { return new[] { p.X, p.Y, p.Z }; }

        private static FcvShape ShapeOf(Connector c)
        {
            return c.Shape == ConnectorProfileType.Round ? FcvShape.Round : c.Shape == ConnectorProfileType.Oval ? FcvShape.Oval
                 : c.Shape == ConnectorProfileType.Rectangular ? FcvShape.Rect : FcvShape.Any;
        }

        private static void Geometry(Element e, FcvElement x, HashSet<ElementId> inScope)
        {
            List<Connector> ends = Ends(e);
            if (ends.Count == 0) return;
            foreach (Connector c in ends)
            {
                if (!c.IsConnected) { x.OpenEnds++; continue; }
                foreach (Connector r in c.AllRefs)
                {
                    Element n = r.Owner;
                    if (n == null || n is MEPSystem || n.Id == e.Id || inScope.Contains(n.Id) || n.Category == null) continue;
                    if (DuctCats.Contains(n.Category.BuiltInCategory) || PipeCats.Contains(n.Category.BuiltInCategory)) x.OutsideScope = true;
                }
            }
            double w, h;
            Connector big = ends[0];
            double best = -1;
            foreach (Connector c in ends)
            {
                Fab.EndSize(c, out w, out h);
                if (w * h > best) { best = w * h; big = c; x.W = Fab.Mm(w); x.H = Fab.Mm(h); }
            }
            x.Shape = ends.Select(ShapeOf).Distinct().Count() == 1 ? ShapeOf(big) : FcvShape.Any;
            if (ends.Count != 2) return;
            Connector a = ends[0], b = ends[1];
            double w1, h1, w2, h2;
            Fab.EndSize(a, out w1, out h1);
            Fab.EndSize(b, out w2, out h2);
            x.W2 = Fab.Mm(ReferenceEquals(big, a) ? w2 : w1);
            x.H2 = Fab.Mm(ReferenceEquals(big, a) ? h2 : h1);
            Transform ta = a.CoordinateSystem, tb = b.CoordinateSystem;
            if (x.Kind == FcvKind.Bend)
            {
                double plane;
                double t = FcvGeom.Throat(V(a.Origin), V(ta.BasisZ), V(ta.BasisX), w1, h1, V(b.Origin), V(tb.BasisZ), out plane);
                x.ThroatMm = double.IsNaN(t) ? t : Fab.Mm(t);
                x.BendWidthMm = Fab.Mm(plane);
            }
            else if (x.Kind == FcvKind.Transition)
                x.TaperDeg = FcvGeom.Taper(V(a.Origin), V(ta.BasisZ), V(ta.BasisX), w1, h1, V(b.Origin), V(tb.BasisZ), V(tb.BasisX), w2, h2);
        }

        /// <summary>The highest static pressure of each node's Revit systems. Zero where Revit cannot work it out.</summary>
        private static void Pressures(Document doc, FcvSnapshot snap, FcvScope o, FabLog log)
        {
            foreach (MechanicalSystem ms in new FilteredElementCollector(doc).OfClass(typeof(MechanicalSystem)).Cast<MechanicalSystem>())
            {
                try
                {
                    Element t = doc.GetElement(ms.GetTypeId());
                    string name = o.PerSystem ? ms.Name : t == null ? "" : t.Name;
                    FcvSystem s = snap.Systems.FirstOrDefault(x => !x.Pipe && x.Name == name);
                    if (s == null || !ms.IsWellConnected) continue;
                    double pa = UnitUtils.ConvertFromInternalUnits(ms.GetStaticPressure(), UnitTypeId.Pascals);
                    if (Math.Abs(pa) > Math.Abs(s.PressurePa)) s.PressurePa = pa;
                }
                catch (Exception) { }
            }
        }

        private static FcvService ReadService(FabricationService s, FcvProbe probe)
        {
            var x = new FcvService { Id = s.ServiceId, Name = s.Name };
            int other = 0;   // cable containment, which this tool does not convert to
            foreach (FabricationServiceButton b in Fab.Buttons(s))
            {
                try
                {
                    if (b.IsAHanger) continue;
                    var y = new FcvButton
                    {
                        ServiceId = x.Id, ServiceName = x.Name, Palette = b.PaletteIndex, Index = b.ButtonIndex, Name = b.Name,
                        PaletteName = Fab.PaletteName(s, b.PaletteIndex), Excluded = b.IsExcluded(),
                    };
                    y.Kind = b.IsStraight ? FcvKind.Straight : FcvMatch.KindOf(b.Name);
                    FcvProbe.Facts facts = probe.Look(s, b);
                    y.Shape = facts.Shape != FcvShape.Any ? facts.Shape : FcvMatch.ShapeIn(y.PaletteName + " " + b.Name);
                    if (facts.Kind != FcvKind.Other && y.Kind == FcvKind.Other) y.Kind = facts.Kind;
                    if (facts.Duct) x.Duct = true;
                    if (facts.Pipe) x.Pipe = true;
                    if (facts.Other) { other++; continue; }
                    x.Buttons.Add(y);
                }
                catch (Exception) { }
            }
            if (!x.Duct && !x.Pipe && other == 0 && x.Buttons.Count > 0) x.Duct = x.Pipe = true;   // Revit would not say: let the user decide
            return x;
        }

        internal static FabricationServiceButton Live(Document doc, FcvButton b)
        {
            FabricationConfiguration cfg = Fab.Config(doc);
            FabricationService s = cfg == null ? null : cfg.GetService(b.ServiceId);
            if (s == null || !s.IsValidButtonIndex(b.Palette, b.Index)) return null;
            FabricationServiceButton live = s.GetButton(b.Palette, b.Index);
            return live != null && live.Name == b.Name ? live : null;
        }

        public static byte[] Image(Document doc, FcvButton b)
        {
            try
            {
                FabricationServiceButton live = Live(doc, b);
                using (System.Drawing.Bitmap bmp = live == null ? null : live.GetImage())
                {
                    if (bmp == null) return null;
                    using (var ms = new MemoryStream())
                    {
                        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                        return ms.ToArray();
                    }
                }
            }
            catch (Exception) { return null; }
        }

        // ------------------------------------------------------------------ converting

        /// <summary>The preflight, with sizes answered by making each part at that size and undoing it.</summary>
        public static List<FcvIssue> Check(Document doc, FcvGraph g, FcvRules rules, List<FcvDisconnect> gaps, FabLog log)
        {
            using (var probe = new FcvProbe(doc))
            {
                List<FcvIssue> l = rules.Preflight(g, probe.SizeOk, gaps);
                log.Write("preflight probe: " + probe.Tell());
                foreach (FcvIssue i in l) log.Write("check: " + i.Level + " | " + i.Check + " | " + i.System + " | " + i.Detail);
                return l;
            }
        }

        public static FcvRunResult Run(Document doc, FcvGraph g, FcvRules rules, bool trial, double nearMm, FabLog log)
        {
            var sw = Stopwatch.StartNew();
            var result = new FcvRunResult { Trial = trial };
            List<ElementId> all = g.Model.Systems.SelectMany(s => s.Elements).Select(e => RevitCompat.Id(e.Id)).ToList();
            result.Preflight = Check(doc, g, rules, FcvJoin.Find(doc, all, nearMm, log), log);
            log.Write((trial ? "TRIAL RUN" : "CONVERT") + ": preflight " + result.Preflight.Count(i => i.Level == FcvLevel.Blocker) + " blocker(s), " +
                      result.Preflight.Count(i => i.Level == FcvLevel.Warning) + " warning(s)");
            var blocked = new HashSet<string>(result.Preflight.Where(i => i.Level == FcvLevel.Blocker && i.SystemKey.Length > 0).Select(i => i.SystemKey));

            var made = new List<ElementId>();
            var left = new List<ElementId>();
            using (var tg = new TransactionGroup(doc, trial ? "RevoBIM FAB Convert: trial run" : "RevoBIM FAB Convert"))
            {
                tg.Start();
                bool keep = false;
                try
                {
                    foreach (FcvSystem s in g.Model.Systems)
                    {
                        FcvService service = g.ServiceOf(s);
                        if (service == null || g.SystemOff.Contains(s.Key)) continue;
                        if (blocked.Contains(s.Key))
                        {
                            result.Systems.Add(new FcvSystemResult { System = s.Name, SystemKey = s.Key, Service = service.Name, Outcome = "Skipped", Bad = true, Detail = "The preflight check has a blocker for it." });
                            continue;
                        }
                        FcvSystemResult r = ConvertSystem(doc, g, s, service, log);
                        result.Systems.Add(r);
                        made.AddRange(r.PartIds.Select(RevitCompat.Id));
                        left.AddRange(r.LeftIds.Select(RevitCompat.Id));
                    }
                    result.Disconnects = FcvJoin.Find(doc, made.Concat(left).Where(id => doc.GetElement(id) != null).ToList(), nearMm, log);
                    keep = !trial && made.Count > 0;
                }
                finally
                {
                    if (keep)
                    {
                        TransactionStatus st = tg.Assimilate();
                        log.Write("group: " + st);
                    }
                    else log.Write("group: " + tg.RollBack());
                }
            }
            if (trial)
            {
                foreach (FcvDisconnect d in result.Disconnects) d.Stale = true;
                foreach (FcvSystemResult r in result.Systems) r.PartIds.Clear();
                int gone = all.Count(id => doc.GetElement(id) == null);
                log.Write("after trial: " + (gone == 0 ? "every design element is back" : gone + " DESIGN ELEMENT(S) MISSING"));
                if (gone > 0) throw new InvalidOperationException("the trial run did not undo cleanly: " + gone + " element(s) are missing. Use Undo in Revit, or close without saving.");
            }
            result.Seconds = sw.Elapsed.TotalSeconds;
            log.Write("done: " + FcvText.F(result.Seconds) + " s, " + result.Disconnects.Count + " disconnect(s)");
            return result;
        }

        private static FcvSystemResult ConvertSystem(Document doc, FcvGraph g, FcvSystem s, FcvService service, FabLog log)
        {
            var r = new FcvSystemResult { System = s.Name, SystemKey = s.Key, Service = service.Name };
            List<FcvElement> asked = s.Elements.Where(e => e.Hold.Length == 0 && e.Kind != FcvKind.Flex && doc.GetElement(RevitCompat.Id(e.Id)) != null).ToList();
            r.Asked = asked.Count;
            log.Write("system: '" + s.Name + "' -> '" + service.Name + "' (id " + service.Id + "), " + asked.Count + " element(s)");
            if (asked.Count == 0) { r.Outcome = "Nothing to do"; r.Detail = "No element of it can be converted."; return r; }

            var notes = new List<string>();
            FabricationService live = Fab.Config(doc).GetService(service.Id);
            Dictionary<string, bool> want = g.Exclusions(s);
            var restore = new List<FcvButton>();
            try
            {
                foreach (var kv in want)
                {
                    FcvButton b = g.Button(kv.Key);
                    try { live.OverrideServiceButtonExclusion(b.Palette, b.Index, kv.Value); restore.Add(b); }
                    catch (Exception err) { notes.Add("could not set which parts are allowed (" + b.Name + ")"); log.Write("exclude: '" + b.Name + "' failed: " + err.Message.Trim()); }
                }
                if (want.Count > 0) log.Write("exclude: " + restore.Count(b => !b.Excluded) + " part(s) off, " + restore.Count(b => b.Excluded) + " on, for the matched kinds");

                using (Transaction t = RevoTransaction.Start(doc, "Convert " + s.Name, new RevoWarningsDeleted(m => log.Write("revit: " + m))))
                {
                    {
                        Dictionary<ElementId, ElementId> map = Map(doc, g, s, notes, log);
                        List<FcvElement> set = asked;
                        string why;
                        DesignToFabricationConverter conv = Try(doc, set, map, service.Id, r, log, out why);
                        if (conv == null)
                        {
                            // Something in the set is not convertible at all: the unmatched in-line items are the likely ones.
                            var mapped = new HashSet<long>(map.Keys.Select(k => k.Value));
                            var plain = asked.Where(e => { FcvRow row = s.Rows.First(x => x.FamilyKey == e.FamilyKey); return !row.Inline || mapped.Contains(row.SymbolId); }).ToList();
                            if (plain.Count > 0 && plain.Count < asked.Count)
                            {
                                notes.Add("tried again without the unmatched in-line items");
                                conv = Try(doc, plain, map, service.Id, r, log, out why);
                            }
                        }
                        if (conv == null)
                        {
                            t.RollBack();
                            r.Outcome = "Failed"; r.Bad = true; r.Left = asked.Count; r.LeftIds = asked.Select(e => e.Id).ToList();
                            r.Detail = "Revit would not convert it: " + why;
                            return r;
                        }
                        r.PartIds = conv.GetConvertedFabricationParts().Select(id => id.Value).ToList();
                        Reasons(conv, notes, log);
                        PartUse(doc, g, s, r, notes, log);
                        TransactionStatus st = t.Commit();
                        log.Write("commit: " + st);
                        if (st != TransactionStatus.Committed)
                        {
                            r.Outcome = "Failed"; r.Bad = true; r.PartIds.Clear(); r.Left = asked.Count; r.LeftIds = asked.Select(e => e.Id).ToList();
                            r.Detail = "Revit undid the conversion (" + st + "); see the debug file.";
                            return r;
                        }
                    }
                }
            }
            finally
            {
                foreach (FcvButton b in restore)
                {
                    try { live.OverrideServiceButtonExclusion(b.Palette, b.Index, b.Excluded); }
                    catch (Exception err) { log.Write("exclude: COULD NOT RESTORE '" + b.Name + "': " + err.Message.Trim()); }
                }
            }

            r.PartIds = r.PartIds.Where(id => doc.GetElement(RevitCompat.Id(id)) != null).ToList();
            r.Parts = r.PartIds.Count;
            List<FcvElement> remain = asked.Where(e => doc.GetElement(RevitCompat.Id(e.Id)) != null).ToList();
            r.LeftIds = remain.Select(e => e.Id).ToList();
            r.Left = remain.Count;
            r.Converted = r.Asked - r.Left;
            r.Bad = r.Left > 0;
            r.Outcome = r.Left == 0 ? "Converted" : r.Converted == 0 ? "Nothing converted" : "Partly converted";
            if (remain.Count > 0)
                notes.Insert(0, "left as design: " + string.Join(", ", remain.GroupBy(e => e.Kind).Select(k => k.Count() + " " + FcvText.Kind(k.Key).ToLowerInvariant())));
            r.Detail = string.Join("; ", notes.Distinct());
            log.Write("result: " + r.Outcome + ", " + r.Converted + "/" + r.Asked + " converted into " + r.Parts + " part(s); " + r.Detail);
            foreach (var k in remain.GroupBy(e => e.FamilyKey + " " + e.Size).OrderByDescending(k => k.Count()).Take(40))
                log.Write("left: " + k.Count() + " x " + k.Key + " e.g. " + k.First().Id);
            return r;
        }

        private static DesignToFabricationConverter Try(Document doc, List<FcvElement> set, Dictionary<ElementId, ElementId> map, int serviceId, FcvSystemResult r, FabLog log, out string why)
        {
            why = "";
            using (var st = new SubTransaction(doc))
            {
                st.Start();
                try
                {
                    var conv = new DesignToFabricationConverter(doc);
                    if (map.Count > 0) log.Write("map: " + map.Count + " family type(s): " + conv.SetMapForFamilySymbolToFabricationPartType(map));
                    var ids = new HashSet<ElementId>(set.Select(e => RevitCompat.Id(e.Id)));
                    var res = conv.Convert(ids, serviceId);
                    log.Write("convert: " + ids.Count + " element(s): " + res);
                    st.Commit();
                    return conv;
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException err)
                {
                    why = err.Message.Trim().Replace("\r", "").Replace("\n", " ");
                    log.Write("convert: refused: " + why);
                    st.RollBack();
                    return null;
                }
            }
        }

        /// <summary>Family type to part type, for the matched in-line items. Each pair is tried on its own first, so one bad match does not lose the rest.</summary>
        private static Dictionary<ElementId, ElementId> Map(Document doc, FcvGraph g, FcvSystem s, List<string> notes, FabLog log)
        {
            var map = new Dictionary<ElementId, ElementId>();
            foreach (FcvRow row in s.Rows.Where(x => x.Inline))
            {
                FcvButton b = g.ButtonsOf(s, row).FirstOrDefault();
                if (b == null) continue;
                try
                {
                    FabricationServiceButton live = Live(doc, b);
                    if (live == null) { notes.Add("'" + b.Name + "' is no longer in its service"); continue; }
                    FcvElement most = s.Elements.Where(e => e.FamilyKey == row.FamilyKey).GroupBy(e => e.Size).OrderByDescending(x => x.Count()).First().First();
                    ElementId type = TypeAt(doc, live, most, log);
                    var one = new Dictionary<ElementId, ElementId> { { RevitCompat.Id(row.SymbolId), type } };
                    DesignToFabricationMappingResult answer = new DesignToFabricationConverter(doc).SetMapForFamilySymbolToFabricationPartType(one);
                    log.Write("map: '" + row.Label + "' -> '" + b.Name + "' (" + most.Size + "): " + answer);
                    if (answer == DesignToFabricationMappingResult.Success) map[RevitCompat.Id(row.SymbolId)] = type;
                    else notes.Add("Revit does not accept '" + row.Label + "' as '" + b.Name + "' (" + answer + "), so it stays a family");
                }
                catch (Exception err)
                {
                    notes.Add("'" + row.Label + "' could not be matched to '" + b.Name + "'");
                    log.Write("map: '" + row.Label + "' failed: " + err.Message.Trim());
                }
            }
            return map;
        }

        /// <summary>The part type a button gives at a size: a part is made there for its type and deleted. Else its first condition.</summary>
        private static ElementId TypeAt(Document doc, FabricationServiceButton b, FcvElement at, FabLog log)
        {
            using (var st = new SubTransaction(doc))
            {
                st.Start();
                try
                {
                    FabricationPart p = FabricationPart.Create(doc, b, Fab.Ft(at.W), Fab.Ft(at.Shape == FcvShape.Round ? at.W : at.H), Fab.Levels(doc)[0].Id);
                    ElementId type = p.GetTypeId();
                    doc.Delete(p.Id);
                    if (doc.GetElement(type) != null) { st.Commit(); return type; }
                }
                catch (Exception err) { log.Write("map: no part of '" + b.Name + "' at " + at.Size + ": " + err.Message.Trim()); }
                st.RollBack();
            }
            ElementId found = FabricationPartType.Lookup(doc, b, 0);
            return found != null && found != ElementId.InvalidElementId ? found : FabricationPartType.Create(doc, b, 0).Id;
        }

        private static void Reasons(DesignToFabricationConverter conv, List<string> notes, FabLog log)
        {
            try
            {
                foreach (PartialFailureResults f in conv.GetPartialConvertFailureResults())
                {
                    log.Write("reason: " + f);
                    switch (f)
                    {
                        case PartialFailureResults.NoMatchingSize: notes.Add("some sizes are not in the service"); break;
                        case PartialFailureResults.HaveDifferentOffsets: notes.Add("some parts sit at a different offset"); break;
                        case PartialFailureResults.HaveOpenConnectors: notes.Add("some ends are open"); break;
                        case PartialFailureResults.InvalidConnections: notes.Add("some connections are not valid"); break;
                    }
                }
            }
            catch (Exception err) { log.Write("reason: not given (" + err.Message.Trim() + ")"); }
            try { int n = conv.GetConvertedFabricationPartsWithInvalidConnections().Count; if (n > 0) notes.Add(n + " part(s) with an invalid connection"); } catch (Exception) { }
            try { int n = conv.GetDesignElementAndFabricationPartsWithDifferentOffsets().Count; if (n > 0) notes.Add(n + " place(s) with an offset difference"); } catch (Exception) { }
        }

        /// <summary>Checks that the parts asked for were the ones Revit used, since the exclusions are only a steer.</summary>
        private static void PartUse(Document doc, FcvGraph g, FcvSystem s, FcvSystemResult r, List<string> notes, FabLog log)
        {
            var wired = s.Rows.Where(x => !x.Inline).SelectMany(x => g.ButtonsOf(s, x)).Where(b => b.ServiceId == g.ServiceOf(s).Id).GroupBy(b => b.Key).Select(x => x.First()).ToList();
            if (wired.Count == 0) return;
            var types = r.PartIds.Select(id => doc.GetElement(RevitCompat.Id(id))).Where(e => e != null).GroupBy(e => e.GetTypeId())
                         .Select(k => new { Type = doc.GetElement(k.Key) as FabricationPartType, Count = k.Count() }).Where(x => x.Type != null).ToList();
            foreach (FcvButton b in wired)
            {
                FabricationServiceButton live = Live(doc, b);
                if (live == null) continue;
                int n = 0;
                foreach (var t in types)
                {
                    try { if (live.ContainsFabricationPartType(t.Type)) n += t.Count; } catch (Exception) { }
                }
                log.Write("used: '" + b.Name + "' x" + n);
                notes.Add(n == 0 ? "'" + b.Name + "' was not used" : "'" + b.Name + "' used " + n + " time(s)");
            }
        }

        /// <summary>Ids to show for a place found in a trial run: the design elements at it.</summary>
        public static List<ElementId> At(Document doc, double x, double y, double z)
        {
            double g = Fab.Ft(150);
            var box = new Outline(new XYZ(x - g, y - g, z - g), new XYZ(x + g, y + g, z + g));
            return new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(DuctCats.Concat(PipeCats).ToList()))
                .WhereElementIsNotElementType().WherePasses(new BoundingBoxIntersectsFilter(box)).ToElementIds().ToList();
        }
    }
}
