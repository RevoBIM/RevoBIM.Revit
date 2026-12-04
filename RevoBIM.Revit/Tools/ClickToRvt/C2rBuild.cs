using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.DB.Structure;

namespace RevoBIM.Tools.ClickToRvt
{
    /// <summary>
    /// Click to RVT Element - what the project offers and how to place it. ReadCatalogue lists every type the recogniser can
    /// choose between with the sizes each allows; the creators place one recognised shape as one element and return its ids.
    /// They run inside a transaction opened by C2rJobs; none opens one of its own. Port of c2r_build.py.
    /// </summary>
    public static class C2rBuild
    {
        private const double MM = C2rCore.MmPerFt;

        private static readonly double[] FallbackRound = { 63, 80, 100, 125, 150, 160, 200, 250, 315, 355, 400, 450, 500, 560, 630, 710, 800, 900, 1000 };
        private static readonly double[] FallbackRect = { 100, 150, 200, 250, 300, 350, 400, 450, 500, 550, 600, 700, 800, 900, 1000, 1200, 1400, 1600, 1800, 2000 };
        private static readonly double[] FallbackTray = { 50, 75, 100, 150, 225, 300, 450, 600, 750, 900 };

        // =====================================================================
        // helpers
        // =====================================================================

        /// <summary>Name of an element or type.</summary>
        public static string EName(Element e)
        {
            try
            {
                string n = e.Name;
                if (!string.IsNullOrEmpty(n)) return n;
            }
            catch (Exception)
            {
            }
            foreach (BuiltInParameter bip in new[] { BuiltInParameter.SYMBOL_NAME_PARAM, BuiltInParameter.ALL_MODEL_TYPE_NAME })
            {
                try
                {
                    Parameter p = e.get_Parameter(bip);
                    if (p != null && !string.IsNullOrEmpty(p.AsString())) return p.AsString();
                }
                catch (Exception)
                {
                }
            }
            return "?";
        }

        private static Parameter Writable(Element e, BuiltInParameter bip)
        {
            try
            {
                Parameter p = e.get_Parameter(bip);
                return p == null || p.IsReadOnly ? null : p;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Set a built-in parameter; false when it is missing or read-only.</summary>
        public static bool SetParam(Element e, BuiltInParameter bip, double value)
        {
            Parameter p = Writable(e, bip);
            if (p == null) return false;
            try
            {
                return p.Set(value);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool SetParam(Element e, BuiltInParameter bip, string value)
        {
            Parameter p = Writable(e, bip);
            if (p == null) return false;
            try
            {
                return p.Set(value);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool SetParam(Element e, BuiltInParameter bip, ElementId value)
        {
            Parameter p = Writable(e, bip);
            if (p == null) return false;
            try
            {
                return p.Set(value);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static XYZ Xyz(Vec p) => new XYZ(p.X / MM, p.Y / MM, p.Z / MM);

        private static double? SymDim(Element sym, IEnumerable<string> names)
        {
            foreach (string n in names)
            {
                try
                {
                    Parameter p = sym.LookupParameter(n);
                    if (p != null && p.HasValue)
                    {
                        double v = p.AsDouble() * MM;
                        if (v > 1.0) return v;
                    }
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        private static double R(double v, int digits) => Math.Round(v, digits, MidpointRounding.AwayFromZero);

        // =====================================================================
        // catalogue
        // =====================================================================

        private static List<double[]> PipeSizes(Document doc, PipeType ptype)
        {
            var sizes = new SortedDictionary<double, double>();
            try
            {
                RoutingPreferenceManager rpm = ptype.RoutingPreferenceManager;
                RoutingPreferenceRuleGroupType grp = RoutingPreferenceRuleGroupType.Segments;
                for (int i = 0; i < rpm.GetNumberOfRules(grp); i++)
                {
                    var seg = doc.GetElement(rpm.GetRule(grp, i).MEPPartId) as PipeSegment;
                    if (seg == null) continue;
                    foreach (MEPSize s in seg.GetSizes())
                    {
                        double nom = R(s.NominalDiameter * MM, 2);
                        if (!sizes.ContainsKey(nom)) sizes[nom] = s.OuterDiameter * MM;
                    }
                }
            }
            catch (Exception)
            {
            }
            return sizes.Select(kv => new[] { kv.Key, kv.Value }).ToList();
        }

        private static void DuctSizesOf(Document doc, out List<double> round, out List<double> rect)
        {
            var rnd = new SortedSet<double>();
            var rc = new SortedSet<double>();
            try
            {
                DuctSizeSettings dss = DuctSizeSettings.GetDuctSizeSettings(doc);
                foreach (KeyValuePair<DuctShape, DuctSizes> kv in dss)
                {
                    string shape = kv.Key.ToString();
                    foreach (MEPSize s in kv.Value)
                    {
                        try
                        {
                            if (!s.UsedInSizeLists) continue;
                        }
                        catch (Exception)
                        {
                        }
                        double v = R(s.NominalDiameter * MM, 1);
                        if (shape.Contains("Round")) rnd.Add(v);
                        else if (shape.Contains("Rect")) rc.Add(v);
                    }
                }
            }
            catch (Exception)
            {
            }
            round = rnd.Count > 0 ? rnd.ToList() : FallbackRound.ToList();
            rect = rc.Count > 0 ? rc.ToList() : FallbackRect.ToList();
        }

        private static List<double> TrayWidths(Document doc)
        {
            var output = new SortedSet<double>();
            try
            {
                foreach (MEPSize s in CableTraySizes.GetCableTraySizes(doc)) output.Add(R(s.NominalDiameter * MM, 1));
            }
            catch (Exception)
            {
            }
            return output.Count > 0 ? output.ToList() : FallbackTray.ToList();
        }

        private static List<double[]> ConduitSizesOf(Document doc)
        {
            var output = new SortedDictionary<double, double>();
            try
            {
                foreach (KeyValuePair<string, ConduitSizes> kv in ConduitSizeSettings.GetConduitSizeSettings(doc))
                {
                    foreach (ConduitSize s in kv.Value)
                    {
                        double nom = R(s.NominalDiameter * MM, 2);
                        if (!output.ContainsKey(nom)) output[nom] = s.OuterDiameter * MM;
                    }
                }
            }
            catch (Exception)
            {
            }
            return output.Select(kv => new[] { kv.Key, kv.Value }).ToList();
        }

        private static string ShapeOf(DuctType dtype)
        {
            string s;
            try
            {
                s = dtype.Shape.ToString();
            }
            catch (Exception)
            {
                s = "";
            }
            if (s.Contains("Round")) return "round";
            if (s.Contains("Rect")) return "rect";
            if (s.Contains("Oval")) return "oval";
            string n = EName(dtype).ToLowerInvariant();
            if (n.Contains("round") || n.Contains("circ")) return "round";
            return "rect";
        }

        private static List<T> Col<T>(Document doc) where T : Element
        {
            return new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>().ToList();
        }

        public static Catalogue ReadCatalogue(Document doc, C2rSettings st)
        {
            var cat = new Catalogue();
            cat.Types["pipe"] = Col<PipeType>(doc).Select(t => new TypeInfo { Name = EName(t), Id = t.Id, Sizes = PipeSizes(doc, t) }).Where(t => t.Sizes.Count > 0).ToList();
            List<double> rnd, rect;
            DuctSizesOf(doc, out rnd, out rect);
            cat.Types["duct"] = Col<DuctType>(doc).Select(t => new TypeInfo { Name = EName(t), Id = t.Id, Shape = ShapeOf(t) }).ToList();
            cat.DuctRoundSizes = rnd;
            cat.DuctRectSizes = rect;
            cat.Types["tray"] = Col<CableTrayType>(doc).Select(t => new TypeInfo { Name = EName(t), Id = t.Id }).ToList();
            cat.TrayWidths = TrayWidths(doc);
            List<double[]> csz = ConduitSizesOf(doc);
            cat.Types["conduit"] = csz.Count > 0 ? Col<ConduitType>(doc).Select(t => new TypeInfo { Name = EName(t), Id = t.Id, Sizes = csz }).ToList() : new List<TypeInfo>();
            var walls = new List<TypeInfo>();
            foreach (WallType t in Col<WallType>(doc))
            {
                try
                {
                    if (t.Kind != WallKind.Basic) continue;
                    int layers = 1;
                    try
                    {
                        layers = t.GetCompoundStructure().LayerCount;
                    }
                    catch (Exception)
                    {
                    }
                    walls.Add(new TypeInfo { Name = EName(t), Id = t.Id, Width = R(t.Width * MM, 1), Layers = layers });
                }
                catch (Exception)
                {
                }
            }
            cat.Types["wall"] = walls;
            var floors = new List<TypeInfo>();
            foreach (FloorType t in Col<FloorType>(doc))
            {
                try
                {
                    if (t.IsFoundationSlab) continue;
                }
                catch (Exception)
                {
                }
                floors.Add(new TypeInfo { Name = EName(t), Id = t.Id });
            }
            cat.Types["floor"] = floors;
            cat.Types["ceiling"] = Col<CeilingType>(doc).Select(t => new TypeInfo { Name = EName(t), Id = t.Id }).ToList();
            foreach (var spec in new[]
            {
                Tuple.Create("column", BuiltInCategory.OST_StructuralColumns, "column_w_params", "column_d_params"),
                Tuple.Create("beam", BuiltInCategory.OST_StructuralFraming, "beam_w_params", "beam_d_params"),
            })
            {
                var lst = new List<TypeInfo>();
                List<FamilySymbol> syms;
                try
                {
                    syms = new FilteredElementCollector(doc).OfCategory(spec.Item2).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().ToList();
                }
                catch (Exception)
                {
                    syms = new List<FamilySymbol>();
                }
                foreach (FamilySymbol s in syms)
                {
                    double? w = SymDim(s, C2rCore.ParamNames(st[spec.Item3]));
                    double? d = SymDim(s, C2rCore.ParamNames(st[spec.Item4]));
                    string fam;
                    try
                    {
                        fam = s.FamilyName;
                    }
                    catch (Exception)
                    {
                        fam = "";
                    }
                    lst.Add(new TypeInfo { Name = (string.IsNullOrEmpty(fam) ? "" : fam + ": ") + EName(s), Id = s.Id, W = w, D = d });
                }
                cat.Types[spec.Item1] = lst;
            }
            cat.PipeSystems = Col<PipingSystemType>(doc).Select(t => new KeyValuePair<string, ElementId>(EName(t), t.Id)).ToList();
            cat.DuctSystems = Col<MechanicalSystemType>(doc).Select(t => new KeyValuePair<string, ElementId>(EName(t), t.Id)).ToList();
            cat.Levels = Col<Level>(doc).Select(l => new LevelInfo { Name = EName(l), Elevation = l.ProjectElevation * MM, Id = l.Id }).OrderBy(l => l.Elevation).ToList();
            foreach (string k in C2rCore.KindKeys)
            {
                List<TypeInfo> l;
                if (cat.Types.TryGetValue(k, out l)) cat.Types[k] = l.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
            }
            return cat;
        }

        // =====================================================================
        // creators - each returns the ids it created
        // =====================================================================

        /// <summary>What a creator needs beyond the shape and the type.</summary>
        public sealed class Placement
        {
            public readonly Document Doc;
            public readonly Catalogue Cat;
            public readonly Opts Opts;
            public readonly C2rSettings St;
            public readonly Action<string> Log;

            public Placement(Document doc, Catalogue cat, Opts opts, C2rSettings st, Action<string> log)
            {
                Doc = doc;
                Cat = cat;
                Opts = opts;
                St = st;
                Log = log ?? (m => { });
            }

            public LevelInfo Level(double z)
            {
                List<LevelInfo> levels = Cat.Levels;
                string want = Opts.Level ?? "";
                if (want.Length > 0)
                    foreach (LevelInfo l in levels)
                        if (l.Name == want) return l;
                return C2rCore.LevelBelow(levels, z) ?? (levels.Count > 0 ? levels[0] : null);
            }

            public Level LevelEl(LevelInfo lvl) => (Level)Doc.GetElement(lvl.Id);

            public ElementId System(bool pipe)
            {
                List<KeyValuePair<string, ElementId>> lst = pipe ? Cat.PipeSystems : Cat.DuctSystems;
                string want = (pipe ? Opts.PipeSystem : Opts.DuctSystem) ?? "";
                foreach (var kv in lst)
                    if (kv.Key == want) return kv.Value;
                if (lst.Count > 0) return lst[0].Value;
                throw new InvalidOperationException("The model has no " + (pipe ? "piping" : "duct") + " system types");
            }
        }

        private static LevelInfo NeedLevel(LevelInfo lvl)
        {
            if (lvl == null) throw new InvalidOperationException("The model has no levels");
            return lvl;
        }

        private static List<ElementId> MakePipe(Placement pl, Candidate cand, Rec rec)
        {
            LevelInfo lvl = NeedLevel(pl.Level(Math.Min(rec.P0.Z, rec.P1.Z)));
            Pipe e = Pipe.Create(pl.Doc, pl.System(true), cand.Type.Id, lvl.Id, Xyz(rec.P0), Xyz(rec.P1));
            SetParam(e, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, cand.Size.Diameter / MM);
            return new List<ElementId> { e.Id };
        }

        private static List<ElementId> MakeConduit(Placement pl, Candidate cand, Rec rec)
        {
            LevelInfo lvl = NeedLevel(pl.Level(Math.Min(rec.P0.Z, rec.P1.Z)));
            Conduit e = Conduit.Create(pl.Doc, cand.Type.Id, Xyz(rec.P0), Xyz(rec.P1), lvl.Id);
            SetParam(e, BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM, cand.Size.Diameter / MM);
            return new List<ElementId> { e.Id };
        }

        private static Vec WidthDirection(Rec rec, bool swap = false)
        {
            Vec s = rec.Frame[1], t = rec.Frame[2];
            double ang = rec.Angle + (swap ? Math.PI / 2 : 0.0);
            return s * Math.Cos(ang) + t * Math.Sin(ang);
        }

        /// <summary>A vertical rectangular run is turned about its axis to sit square to the cloud's outline.</summary>
        private static void TurnUpright(Placement pl, MEPCurve e, Rec rec, bool swap = false)
        {
            if (!rec.Vertical) return;
            try
            {
                pl.Doc.Regenerate();
                Vec want = WidthDirection(rec, swap);
                Vec? cur = null;
                foreach (Connector c in e.ConnectorManager.Connectors)
                {
                    XYZ bx = c.CoordinateSystem.BasisX;
                    cur = new Vec(bx.X, bx.Y, 0.0);
                    break;
                }
                if (cur == null) return;
                double ang = Math.Atan2(want.Y, want.X) - Math.Atan2(cur.Value.Y, cur.Value.X);
                while (ang > Math.PI / 2) ang -= Math.PI;
                while (ang < -Math.PI / 2) ang += Math.PI;
                if (Math.Abs(ang) > 0.5 * Math.PI / 180.0)
                {
                    XYZ p = Xyz(rec.P0);
                    ElementTransformUtils.RotateElement(pl.Doc, e.Id, Line.CreateBound(p, p + XYZ.BasisZ), ang);
                }
            }
            catch (Exception ex)
            {
                pl.Log("rotate: " + ex.Message);
            }
        }

        private static List<ElementId> MakeDuct(Placement pl, Candidate cand, Rec rec)
        {
            LevelInfo lvl = NeedLevel(pl.Level(Math.Min(rec.P0.Z, rec.P1.Z)));
            Duct e = Duct.Create(pl.Doc, pl.System(false), cand.Type.Id, lvl.Id, Xyz(rec.P0), Xyz(rec.P1));
            CandSize sz = cand.Size;
            if (sz.Shape == "round")
            {
                SetParam(e, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, sz.Diameter / MM);
            }
            else
            {
                SetParam(e, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, sz.Width / MM);
                SetParam(e, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM, sz.Height / MM);
                TurnUpright(pl, e, rec);
            }
            return new List<ElementId> { e.Id };
        }

        private static List<ElementId> MakeTray(Placement pl, Candidate cand, Rec rec)
        {
            LevelInfo lvl = NeedLevel(pl.Level(Math.Min(rec.P0.Z, rec.P1.Z)));
            CableTray e = CableTray.Create(pl.Doc, cand.Type.Id, Xyz(rec.P0), Xyz(rec.P1), lvl.Id);
            SetParam(e, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, cand.Size.Width / MM);
            SetParam(e, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM, cand.Size.Height / MM);
            return new List<ElementId> { e.Id };
        }

        /// <summary>
        /// The id of the wall type to place with. When the project had no type of the measured width the candidate names one
        /// to make: a type already in the project is duplicated under the new name and set to the width through its layers.
        /// Runs inside the placement transaction.
        /// </summary>
        public static ElementId EnsureWallType(Placement pl, Candidate cand)
        {
            TypeInfo ty = cand.Type;
            Document doc = pl.Doc;
            if (ty.Id != null)
            {
                if (doc.GetElement(ty.Id) != null) return ty.Id;
                // made by a placement that was since undone: make it again
                if (ty.Source == null) throw new InvalidOperationException("wall type " + ty.Name + " is no longer in the project");
                ty.Id = null;
            }
            string name = ty.Name;
            double width = ty.Width;
            foreach (WallType t in Col<WallType>(doc))
            {
                if (EName(t) == name)
                {
                    ty.Id = t.Id;   // made by an earlier selection
                    return t.Id;
                }
            }
            var source = (WallType)doc.GetElement(ty.Source.Id);
            var nw = (WallType)source.Duplicate(name);
            CompoundStructure cs = nw.GetCompoundStructure();
            if (cs != null && cs.LayerCount == 1)
            {
                cs.SetLayerWidth(0, width / MM);
            }
            else
            {
                // a built-up wall cannot simply be stretched: the new type is one plain layer of the width
                ElementId material = ElementId.InvalidElementId;
                try
                {
                    material = cs.GetMaterialId(cs.GetFirstCoreLayerIndex());
                }
                catch (Exception)
                {
                }
                cs = CompoundStructure.CreateSingleLayerCompoundStructure(MaterialFunctionAssignment.Structure, width / MM, material);
            }
            nw.SetCompoundStructure(cs);
            double got = nw.GetCompoundStructure().GetWidth() * MM;   // read back from the type itself, not taken on trust
            if (Math.Abs(got - width) > 0.5)
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "the new wall type {0} came out {1:0.0} mm wide, not {2:0.0}", name, got, width));
            SetParam(nw, BuiltInParameter.ALL_MODEL_TYPE_COMMENTS, "WIP - made by Click to RVT Element from a point cloud");
            ty.Id = nw.Id;
            pl.Cat.Get("wall").Add(new TypeInfo { Name = name, Id = nw.Id, Width = R(got, 1), Layers = 1 });
            pl.Log(string.Format(CultureInfo.InvariantCulture, "build: wall type {0} made from {1} ({2:0} mm), {3:0} mm wide", name, ty.Source.Name, ty.Source.Width, got));
            return nw.Id;
        }

        private static List<ElementId> MakeWall(Placement pl, Candidate cand, Rec rec)
        {
            ElementId typeId = EnsureWallType(pl, cand);
            double width = cand.Size.Width;
            Vec off = rec.Body * (width / 2.0);
            Vec a = rec.FaceA + off, b = rec.FaceB + off;
            double bas = rec.BaseZ;
            LevelInfo lvl = NeedLevel(pl.Level(bas + 300.0));
            double offset = bas - lvl.Elevation;
            if (Math.Abs(offset) < 150.0) offset = 0.0;
            double z = lvl.Elevation + offset;
            double height = Math.Max(300.0, rec.TopZ - z);
            Line line = Line.CreateBound(Xyz(new Vec(a.X, a.Y, lvl.Elevation)), Xyz(new Vec(b.X, b.Y, lvl.Elevation)));
            Wall e = Wall.Create(pl.Doc, line, typeId, lvl.Id, height / MM, offset / MM, false, false);
            if (pl.St["wall_height"] == "levels")
            {
                LevelInfo above = C2rCore.LevelAbove(pl.Cat.Levels, lvl.Elevation);
                if (above != null)
                {
                    SetParam(e, BuiltInParameter.WALL_HEIGHT_TYPE, above.Id);
                    SetParam(e, BuiltInParameter.WALL_TOP_OFFSET, 0.0);
                }
            }
            return new List<ElementId> { e.Id };
        }

        private static CurveLoop LoopAt(IList<double[]> points, double z)
        {
            var cl = new CurveLoop();
            int n = points.Count;
            for (int k = 0; k < n; k++)
            {
                double[] p = points[k], q = points[(k + 1) % n];
                cl.Append(Line.CreateBound(Xyz(new Vec(p[0], p[1], z)), Xyz(new Vec(q[0], q[1], z))));
            }
            return cl;
        }

        private static List<double[]> Ccw(List<double[]> points)
        {
            if (C2rCore.PolygonArea(points) >= 0) return points;
            var r = new List<double[]>(points);
            r.Reverse();
            return r;
        }

        private static List<ElementId> MakeSlab(Placement pl, Candidate cand, Rec rec)
        {
            string kind = cand.Kind;
            double z = rec.Z;
            LevelInfo lvl = NeedLevel(pl.Level(z + 50.0));
            var loops = new List<List<double[]>>();
            if (pl.St["floor_outline"] == "traced" && rec.Loop.Count >= 4) loops.Add(Ccw(rec.Loop));
            loops.Add(Ccw(rec.RectLoop));
            Exception last = null;
            for (int k = 0; k < loops.Count; k++)
            {
                try
                {
                    var lst = new List<CurveLoop> { LoopAt(loops[k], lvl.Elevation) };
                    Element e;
                    if (kind == "floor")
                    {
                        e = Floor.Create(pl.Doc, lst, cand.Type.Id, lvl.Id);
                        SetParam(e, BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM, (z - lvl.Elevation) / MM);
                    }
                    else
                    {
                        e = Ceiling.Create(pl.Doc, lst, cand.Type.Id, lvl.Id);
                        SetParam(e, BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM, (z - lvl.Elevation) / MM);
                    }
                    if (k == loops.Count - 1) pl.Log("slab: placed with the rectangle outline");
                    return new List<ElementId> { e.Id };
                }
                catch (Exception ex)
                {
                    last = ex;
                    pl.Log("slab: outline refused (" + ex.Message + "), trying the rectangle");
                }
            }
            throw last;
        }

        private static FamilySymbol Active(Placement pl, ElementId id)
        {
            var sym = (FamilySymbol)pl.Doc.GetElement(id);
            if (!sym.IsActive)
            {
                sym.Activate();
                pl.Doc.Regenerate();
            }
            return sym;
        }

        private static List<ElementId> MakeColumn(Placement pl, Candidate cand, Rec rec)
        {
            FamilySymbol sym = Active(pl, cand.Type.Id);
            double zlo = Math.Min(rec.P0.Z, rec.P1.Z);
            LevelInfo lvl = NeedLevel(pl.Level(zlo + 300.0));
            Vec centre = rec.C;
            XYZ p = Xyz(new Vec(centre.X, centre.Y, lvl.Elevation));
            FamilyInstance e = pl.Doc.Create.NewFamilyInstance(p, sym, pl.LevelEl(lvl), StructuralType.Column);
            LevelInfo above = C2rCore.LevelAbove(pl.Cat.Levels, lvl.Elevation);
            if (above != null)
            {
                SetParam(e, BuiltInParameter.FAMILY_TOP_LEVEL_PARAM, above.Id);
                SetParam(e, BuiltInParameter.FAMILY_TOP_LEVEL_OFFSET_PARAM, 0.0);
            }
            SetParam(e, BuiltInParameter.FAMILY_BASE_LEVEL_OFFSET_PARAM, 0.0);
            Vec want = WidthDirection(rec, cand.Size.Swap);
            double ang = Math.Atan2(want.Y, want.X);
            if (Math.Abs(ang) > 0.5 * Math.PI / 180.0) ElementTransformUtils.RotateElement(pl.Doc, e.Id, Line.CreateBound(p, p + XYZ.BasisZ), ang);
            return new List<ElementId> { e.Id };
        }

        private static List<ElementId> MakeBeam(Placement pl, Candidate cand, Rec rec)
        {
            FamilySymbol sym = Active(pl, cand.Type.Id);
            Vec t = rec.Frame[2];
            Vec up = t * (rec.H / 2.0);
            Vec p0 = rec.P0 + up, p1 = rec.P1 + up;
            LevelInfo lvl = NeedLevel(pl.Level(p0.Z));
            FamilyInstance e = pl.Doc.Create.NewFamilyInstance(Line.CreateBound(Xyz(p0), Xyz(p1)), sym, pl.LevelEl(lvl), StructuralType.Beam);
            return new List<ElementId> { e.Id };
        }

        public static List<ElementId> Create(Placement pl, Candidate cand, Rec rec)
        {
            switch (cand.Kind)
            {
                case "pipe": return MakePipe(pl, cand, rec);
                case "conduit": return MakeConduit(pl, cand, rec);
                case "duct": return MakeDuct(pl, cand, rec);
                case "tray": return MakeTray(pl, cand, rec);
                case "wall": return MakeWall(pl, cand, rec);
                case "floor":
                case "ceiling": return MakeSlab(pl, cand, rec);
                case "column": return MakeColumn(pl, cand, rec);
                case "beam": return MakeBeam(pl, cand, rec);
                default: throw new InvalidOperationException("No creator for " + cand.Kind);
            }
        }
    }
}
