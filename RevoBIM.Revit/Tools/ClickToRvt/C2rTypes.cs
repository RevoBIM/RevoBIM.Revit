using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevoBIM.Tools.ClickToRvt
{
    /// <summary>The view a selection was made in: right, up and into-the-screen; a perspective view's eye too (mm).</summary>
    public sealed class ViewInfo
    {
        public Vec Right, Up, Dir;
        public Vec? Eye;
        public bool Perspective;

        public ViewInfo Copy()
        {
            return (ViewInfo)MemberwiseClone();
        }
    }

    /// <summary>A level: name, elevation in mm, id.</summary>
    public sealed class LevelInfo
    {
        public string Name;
        public double Elevation;
        public ElementId Id;
    }

    /// <summary>What the preview canvas draws: dots and outlines in section / plan millimetres.</summary>
    public sealed class Preview
    {
        public List<double[]> Pts = new List<double[]>();
        public List<List<double[]>> Shapes = new List<List<double[]>>();
        public string Caption = "";
    }

    /// <summary>One recognised shape: a straight run (round / rect), a wall or a slab. Port of c2r_fit's record dicts.</summary>
    public sealed class Rec
    {
        public string Shape;
        public double Rms;
        public int Npts;
        public int SelPts;
        public Preview Preview;

        // runs
        public Vec Axis;
        public Vec[] Frame;
        public Vec C, P0, P1;
        public bool Vertical;
        public double OffCentre;
        public bool KeptSurfaces;
        public int[] Voted;
        public int LeftOut;
        public double D, Cov;
        public double W, H, Angle;
        public bool SlabAbove, SlabBelow, WallSide, OneFace;
        public int NFaces;
        public double? Squared;

        // walls
        public Vec FaceA, FaceB, Body;
        public double? Thickness;
        public double BaseZ, TopZ, Length;
        public bool BothFaces;

        // slabs
        public string Which;
        public double Z;
        public List<double[]> Loop, RectLoop;
        public double AreaM2;

        public Rec Copy()
        {
            var r = (Rec)MemberwiseClone();
            if (Frame != null) r.Frame = (Vec[])Frame.Clone();
            return r;
        }
    }

    /// <summary>A type the recogniser can choose: pipe / duct / tray / conduit / wall / floor / ceiling / column / beam.</summary>
    public sealed class TypeInfo
    {
        public string Name;
        public ElementId Id;
        /// <summary>Pipe and conduit: (nominal, outside diameter) mm.</summary>
        public List<double[]> Sizes = new List<double[]>();
        /// <summary>Duct: round, rect or oval.</summary>
        public string Shape;
        /// <summary>Column / beam: width and depth mm when the family says.</summary>
        public double? W, D;
        /// <summary>Wall: width mm and layer count.</summary>
        public double Width;
        public int Layers = 1;
        /// <summary>A wall type to be made: the type it is duplicated from.</summary>
        public TypeInfo Source;
    }

    /// <summary>Everything the project offers to place with. Port of c2r_build.read_catalogue's dict.</summary>
    public sealed class Catalogue
    {
        public readonly Dictionary<string, List<TypeInfo>> Types = new Dictionary<string, List<TypeInfo>>();
        public List<double> DuctRoundSizes = new List<double>();
        public List<double> DuctRectSizes = new List<double>();
        public List<double> TrayWidths = new List<double>();
        public List<KeyValuePair<string, ElementId>> PipeSystems = new List<KeyValuePair<string, ElementId>>();
        public List<KeyValuePair<string, ElementId>> DuctSystems = new List<KeyValuePair<string, ElementId>>();
        public List<LevelInfo> Levels = new List<LevelInfo>();
        public int Clouds;

        public List<TypeInfo> Get(string kind)
        {
            List<TypeInfo> l;
            return Types.TryGetValue(kind, out l) && l != null ? l : new List<TypeInfo>();
        }

        public bool Has(string kind) => Get(kind).Count > 0;
    }

    /// <summary>The size a candidate places at.</summary>
    public sealed class CandSize
    {
        public double Diameter, Width, Height;
        public string Shape;
        public bool Swap, Create;
    }

    /// <summary>One way of placing a recognised shape. Port of c2r_core.candidates' dicts.</summary>
    public sealed class Candidate
    {
        public string Kind;
        public TypeInfo Type;
        public double Err, Score;
        public CandSize Size = new CandSize();
        public string Text, Measure, Conf;
        public Rec Rec;
        public int OrderRec;
    }

    /// <summary>What the window asks for. Port of MainWindow.read_opts' dict plus fit_opts' enabled / told.</summary>
    public sealed class Opts
    {
        public string Kind = "auto";
        public Dictionary<string, string> Types = new Dictionary<string, string>();
        public string PipeSystem = "", DuctSystem = "", Level = "";
        public bool Follow, AutoPlace, Continuous, Square, Connect;
        public double Insulation;
        public List<string> Enabled;
        public bool Told;

        public Opts Copy()
        {
            var o = (Opts)MemberwiseClone();
            o.Types = new Dictionary<string, string>(Types);
            if (Enabled != null) o.Enabled = new List<string>(Enabled);
            return o;
        }

        public string TypeFor(string kind)
        {
            string v;
            return Types.TryGetValue(kind, out v) && v != null ? v : "";
        }
    }

    /// <summary>What a box job hands back to the window.</summary>
    public sealed class RunResult
    {
        /// <summary>The model it was read from: its ids are only used there.</summary>
        public Document Doc;
        public List<Rec> Recs;
        public List<Candidate> Cands;
        public Catalogue Cat;
        public int? Placed;
        public List<ElementId> Ids = new List<ElementId>();
        /// <summary>What the placed run was joined to (elbow, tee, ...) and what was refused.</summary>
        public List<string> Notes = new List<string>();
        public int Npts;
        public string Error;
        public bool Retry;
        public bool Cancelled;
    }

    /// <summary>The settings as strings, with number reads. Port of the settings dict.</summary>
    public sealed class C2rSettings
    {
        public readonly Dictionary<string, string> Values;

        public C2rSettings(Dictionary<string, string> values)
        {
            Values = values;
        }

        public string this[string key]
        {
            get
            {
                string v;
                if (Values.TryGetValue(key, out v)) return v;
                return C2rCore.Defaults.TryGetValue(key, out v) ? v : "";
            }
            set { Values[key] = value; }
        }

        public double Num(string key)
        {
            double v;
            if (double.TryParse(this[key], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
            string d;
            if (C2rCore.Defaults.TryGetValue(key, out d) && double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return v;
            return 0.0;
        }

        public C2rSettings Copy()
        {
            return new C2rSettings(new Dictionary<string, string>(Values));
        }
    }

    /// <summary>
    /// harvest(region, spacing) over one cloud. A subclass supplies Query(region, spacing, variant) returning raw points;
    /// everything that decides where those points are in the model is here. Port of c2r_core.CloudReader.
    /// </summary>
    public abstract class CloudReader
    {
        /// <summary>How each cloud answers, found on its first harvest: key -> (variant, mapping).</summary>
        public static readonly Dictionary<string, Tuple<string, C2rCore.Mapping>> Seen = new Dictionary<string, Tuple<string, C2rCore.Mapping>>();

        public string Key, Name;
        public Vec[] T;
        public double Scale;
        public Vec? Lo, Hi;
        public int MaxPoints;
        public Action<string> Log;
        public int Calls, Total;
        public bool Capped, Retried;
        private Tuple<string, C2rCore.Mapping> cal;

        protected void Setup(string key, string name, Vec[] t, double scale, Vec? lo, Vec? hi, int maxPoints, Action<string> log)
        {
            Key = key;
            Name = name;
            T = t;
            Scale = scale;
            Lo = lo;
            Hi = hi;
            MaxPoints = maxPoints;
            Log = log ?? (m => { });
            Calls = 0;
            Total = 0;
            Capped = false;
            Retried = false;
            Seen.TryGetValue(key, out cal);
        }

        protected abstract List<Vec> Query(Region region, double spacingMm, string variant);

        /// <summary>True when the region cannot touch this cloud at all.</summary>
        public bool Misses(Region region)
        {
            if (Lo == null) return false;
            Vec lo, hi;
            C2rCore.BoxBounds(region, out lo, out hi);
            for (int k = 0; k < 3; k++)
                if (hi[k] < Lo.Value[k] - 500.0 || lo[k] > Hi.Value[k] + 500.0) return true;
            return false;
        }

        public List<Vec> Harvest(Region region, double spacingMm)
        {
            Calls++;
            Capped = false;
            if (Misses(region)) return new List<Vec>();
            List<Vec> raw;
            if (cal == null)
            {
                var answers = new Dictionary<string, List<Vec>>();
                Tuple<string, C2rCore.Mapping, double> found = C2rCore.Calibrate(variant =>
                {
                    answers[variant] = Query(region, spacingMm, variant);
                    return answers[variant];
                }, region, T, Scale, Log);
                if (found == null) return new List<Vec>();
                cal = Tuple.Create(found.Item1, found.Item2);
                Seen[Key] = cal;
                Log(string.Format(CultureInfo.InvariantCulture,
                    "cloud \"{0}\": type scale {1}, filter posed in {2} coordinates, points mapped by {3} ({4:0}% land in the selection)",
                    Name, double.IsNaN(Scale) ? "None" : Scale.ToString("R", CultureInfo.InvariantCulture), found.Item1, found.Item2.Label, found.Item3 * 100.0));
                raw = answers[found.Item1];
            }
            else
            {
                raw = Query(region, spacingMm, cal.Item1);
            }
            Capped = raw.Count >= 0.97 * MaxPoints;
            List<Vec> pts = C2rCore.MapPoints(raw, cal.Item2, T);
            List<Vec> output = pts.Where(p => C2rCore.InBox(region, p, 2.0)).ToList();
            if (raw.Count >= 20 && output.Count < 0.5 * raw.Count && !Retried)
            {
                // the cloud stopped answering the way it did: look again, once
                Log(string.Format(CultureInfo.InvariantCulture, "cloud \"{0}\": only {1} of {2} points landed in the selection - working out the mapping again",
                    Name, output.Count, raw.Count));
                Retried = true;
                cal = null;
                Seen.Remove(Key);
                return Harvest(region, spacingMm);
            }
            Total += output.Count;
            return output;
        }
    }

    public static partial class C2rCore
    {
        /// <summary>
        /// Read a selection from every cloud. When it holds more points than Revit gives in one go the answer is no longer an
        /// even sample, so it is read again more coarsely until it is. Returns (points, spacing used).
        /// </summary>
        public static Tuple<List<Vec>, double> ReadFence(IList<CloudReader> readers, Region region, double spacingMm, Action<string> log = null)
        {
            Action<string> L = log ?? (m => { });
            double sp = spacingMm;
            var pts = new List<Vec>();
            for (int attempt = 0; attempt < 7; attempt++)
            {
                pts = new List<Vec>();
                foreach (CloudReader r in readers) pts.AddRange(r.Harvest(region, sp));
                if (!readers.Any(r => r.Capped)) break;
                L(string.Format(CultureInfo.InvariantCulture, "selection: more points than one read gives at {0:0} mm - reading it at {1:0} mm", sp, sp * 2.0));
                sp *= 2.0;
            }
            return Tuple.Create(pts, sp);
        }

        // =====================================================================
        // sizes and types
        // =====================================================================

        /// <summary>(size, error) of the closest entry; null when there are none.</summary>
        public static double[] Nearest(double value, IEnumerable<double> sizes)
        {
            double[] best = null;
            foreach (double s in sizes)
            {
                double e = Math.Abs(s - value);
                if (best == null || e < best[1]) best = new[] { s, e };
            }
            return best;
        }

        /// <summary>IronPython 2's round(): halves away from zero.</summary>
        public static double PyRound(double v)
        {
            return Math.Round(v, MidpointRounding.AwayFromZero);
        }

        public static double RoundTo(double value, double step, double? minimum = null)
        {
            double v = PyRound(value / step) * step;
            if (minimum != null && v < minimum.Value) v = minimum.Value;
            return v;
        }

        private static List<TypeInfo> TypesFor(Catalogue cat, string kind, Opts opts)
        {
            List<TypeInfo> lst = cat.Get(kind);
            string want = opts.TypeFor(kind);
            if (want.Length > 0)
            {
                List<TypeInfo> chosen = lst.Where(t => t.Name == want).ToList();
                if (chosen.Count > 0) return chosen;
            }
            return lst;
        }

        private static string Conf(double err, double size, double rms, double tol)
        {
            if (size <= 0) return "Low";
            if (err <= Math.Max(3.0, 0.05 * size) && rms <= tol * 1.5) return "High";
            if (err <= Math.Max(6.0, 0.15 * size)) return "Medium";
            return "Low";
        }

        private static string F0(double v) => v.ToString("0", CultureInfo.InvariantCulture);
        private static string F1(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);
        private static string F2(double v) => v.ToString("0.00", CultureInfo.InvariantCulture);

        /// <summary>The name a wall type made for a width gets, e.g. WIP_Wall_150mm.</summary>
        public static string WallTypeName(C2rSettings st, double width)
        {
            string pattern = st["wall_wip_name"];
            if (string.IsNullOrEmpty(pattern)) pattern = "WIP_Wall_{w}mm";
            string w = Math.Round(width, 1).ToString("0.#####", CultureInfo.InvariantCulture);
            if (!pattern.Contains("{w}")) pattern = pattern + "_{w}mm";
            return pattern.Replace("{w}", w);
        }

        /// <summary>Every way the recognised shape could be placed, best first.</summary>
        public static List<Candidate> Candidates(Rec rec, Catalogue cat, Opts opts, C2rSettings st)
        {
            var enabled = new HashSet<string>(opts.Enabled ?? KindKeys);
            bool told = opts.Told;
            double tol = st.Num("noise_mm");
            var output = new List<Candidate>();
            string shape = rec.Shape;
            if (shape == "round")
            {
                double D = rec.D;
                double ins = opts.Insulation;
                double Dp = Math.Max(1.0, D - 2.0 * ins);
                if (enabled.Contains("pipe"))
                {
                    Tuple<double, TypeInfo, double, double> best = null;
                    foreach (TypeInfo ty in TypesFor(cat, "pipe", opts))
                    foreach (double[] s in ty.Sizes)
                    {
                        double e = Math.Abs(s[1] - Dp);
                        if (best == null || e < best.Item1) best = Tuple.Create(e, ty, s[0], s[1]);
                    }
                    if (best != null)
                    {
                        double prior = Dp <= 170 ? 0.0 : (Dp - 170) * 0.15;
                        output.Add(new Candidate
                        {
                            Kind = "pipe", Type = best.Item2, Err = best.Item1, Score = best.Item1 + prior,
                            Size = new CandSize { Diameter = best.Item3 },
                            Text = "Pipe " + F0(best.Item3) + " mm (OD " + F1(best.Item4) + ")",
                            Measure = "cloud OD " + F0(D) + " mm" + (ins != 0 ? " less " + F0(ins) + " insulation" : ""),
                            Conf = Conf(best.Item1, best.Item4, rec.Rms, tol),
                        });
                    }
                }
                if (enabled.Contains("conduit"))
                {
                    Tuple<double, TypeInfo, double, double> best = null;
                    foreach (TypeInfo ty in TypesFor(cat, "conduit", opts))
                    foreach (double[] s in ty.Sizes)
                    {
                        double e = Math.Abs(s[1] - D);
                        if (best == null || e < best.Item1) best = Tuple.Create(e, ty, s[0], s[1]);
                    }
                    if (best != null && (told || D <= st.Num("conduit_max_mm") + 15))
                    {
                        output.Add(new Candidate
                        {
                            Kind = "conduit", Type = best.Item2, Err = best.Item1, Score = best.Item1 + 3.0,
                            Size = new CandSize { Diameter = best.Item3 },
                            Text = "Conduit " + F0(best.Item3) + " mm (OD " + F1(best.Item4) + ")",
                            Measure = "cloud OD " + F0(D) + " mm", Conf = Conf(best.Item1, best.Item4, rec.Rms, tol),
                        });
                    }
                }
                if (enabled.Contains("duct"))
                {
                    List<TypeInfo> types = TypesFor(cat, "duct", opts).Where(t => t.Shape == "round").ToList();
                    if (types.Count == 0) types = cat.Get("duct").Where(t => t.Shape == "round").ToList();
                    if (types.Count > 0 && (told || D >= 70))
                    {
                        List<double> sizes = cat.DuctRoundSizes;
                        double size, e;
                        if (sizes.Count > 0)
                        {
                            double[] n = Nearest(Dp, sizes);
                            size = n[0];
                            e = n[1];
                        }
                        else
                        {
                            size = RoundTo(Dp, 25, 50);
                            e = Math.Abs(size - Dp);
                        }
                        double prior = Dp < 180 ? 15.0 : 0.0;
                        output.Add(new Candidate
                        {
                            Kind = "duct", Type = types[0], Err = e, Score = e + prior,
                            Size = new CandSize { Diameter = size, Shape = "round" },
                            Text = "Round duct " + F0(size) + " mm", Measure = "cloud " + F0(D) + " mm", Conf = Conf(e, size, rec.Rms, tol),
                        });
                    }
                }
            }
            else if (shape == "rect")
            {
                double W = rec.W, H = rec.H;
                bool vert = rec.Vertical;
                double length = rec.P0.Dist(rec.P1);
                if (enabled.Contains("duct"))
                {
                    List<TypeInfo> types = TypesFor(cat, "duct", opts).Where(t => t.Shape == "rect").ToList();
                    if (types.Count == 0) types = cat.Get("duct").Where(t => t.Shape == "rect").ToList();
                    if (types.Count > 0)
                    {
                        List<double> sizes = cat.DuctRectSizes;
                        double w = sizes.Count > 0 ? Nearest(W, sizes)[0] : RoundTo(W, 50, 100);
                        double h = sizes.Count > 0 ? Nearest(H, sizes)[0] : RoundTo(H, 50, 100);
                        double ew = Math.Abs(w - W), eh = Math.Abs(h - H);
                        double prior = 0.0;
                        if (!vert && H <= 160 && W >= 1.4 * H) prior += 25.0;
                        if (rec.SlabAbove && H >= 200 && !vert) prior += 30.0;
                        if (vert && length >= 2000 && Math.Min(W, H) >= 150) prior += 30.0;
                        output.Add(new Candidate
                        {
                            Kind = "duct", Type = types[0], Err = Math.Max(ew, eh), Score = Math.Max(ew, eh) + prior,
                            Size = new CandSize { Width = w, Height = h, Shape = "rect" },
                            Text = "Duct " + F0(w) + " x " + F0(h),
                            Measure = "cloud " + F0(W) + " x " + F0(H) + " mm" + (rec.OneFace ? " (one face scanned - the other size is a guess)" : ""),
                            Conf = rec.OneFace ? "Low" : Conf(Math.Max(ew, eh), Math.Min(w, h), rec.Rms, tol),
                        });
                    }
                }
                if (enabled.Contains("tray") && (told || !vert) && cat.Has("tray"))
                {
                    List<double> widths = cat.TrayWidths;
                    double w = widths.Count > 0 ? Nearest(W, widths)[0] : RoundTo(W, 50, 50);
                    double ew = Math.Abs(w - W);
                    double h = RoundTo(H, 25.0, 25.0);
                    double prior = (H <= 160 && W >= 1.4 * H) ? 0.0 : 40.0;
                    output.Add(new Candidate
                    {
                        Kind = "tray", Type = TypesFor(cat, "tray", opts)[0], Err = ew, Score = ew + prior,
                        Size = new CandSize { Width = w, Height = h },
                        Text = "Cable tray " + F0(w) + " x " + F0(h), Measure = "cloud " + F0(W) + " x " + F0(H) + " mm",
                        Conf = Conf(ew, w, rec.Rms, tol),
                    });
                }
                string strct = vert ? "column" : "beam";
                if (told && !enabled.Contains(strct)) strct = enabled.Contains("beam") ? "beam" : "column";
                if (enabled.Contains(strct) && cat.Has(strct))
                {
                    Tuple<double, TypeInfo, bool> best = null;
                    foreach (TypeInfo ty in TypesFor(cat, strct, opts))
                    {
                        if (ty.W == null || ty.D == null || ty.W.Value == 0 || ty.D.Value == 0) continue;
                        double tw = ty.W.Value, td = ty.D.Value;
                        foreach (var trial in new[] { Tuple.Create(tw, td, false), Tuple.Create(td, tw, true) })
                        {
                            double e = Math.Max(Math.Abs(trial.Item1 - W), Math.Abs(trial.Item2 - H));
                            if (best == null || e < best.Item1) best = Tuple.Create(e, ty, trial.Item3);
                        }
                    }
                    if (best != null)
                    {
                        double prior = 60.0;
                        if (vert && length >= 2000 && Math.Min(W, H) >= 150) prior = 0.0;
                        if (!vert && rec.SlabAbove && H >= 150) prior = 0.0;
                        output.Add(new Candidate
                        {
                            Kind = strct, Type = best.Item2, Err = best.Item1, Score = best.Item1 + prior,
                            Size = new CandSize { Swap = best.Item3 },
                            Text = KindLabel(strct) + " " + best.Item2.Name, Measure = "cloud " + F0(W) + " x " + F0(H) + " mm",
                            Conf = Conf(best.Item1, Math.Min(W, H), rec.Rms, tol),
                        });
                    }
                }
            }
            else if (shape == "wall" && enabled.Contains("wall"))
            {
                double? th = rec.Thickness;
                double target = th ?? st.Num("wall_fallback_mm");
                string chosen = opts.TypeFor("wall");
                List<TypeInfo> types = TypesFor(cat, "wall", opts).Where(t => t.Width != 0).OrderBy(t => Math.Abs(t.Width - target)).ToList();
                Candidate made = null;
                if (th != null && th.Value != 0 && chosen.Length == 0 && st["wall_make_type"] == "1" && cat.Has("wall"))
                {
                    // no type of this thickness in the project: a new one is made for it
                    if (types.Count == 0 || Math.Abs(types[0].Width - th.Value) > st.Num("wall_match_mm"))
                    {
                        double step = Math.Max(1.0, st.Num("wall_round_mm"));
                        double width = Math.Max(step, PyRound(th.Value / step) * step);
                        string name = WallTypeName(st, width);
                        TypeInfo source = cat.Get("wall").OrderBy(t => t.Layers != 1 ? 1 : 0).ThenBy(t => Math.Abs(t.Width - width)).First();
                        made = new Candidate
                        {
                            Kind = "wall", Err = Math.Abs(width - th.Value), Score = Math.Abs(width - th.Value) - 1.0,
                            Type = new TypeInfo { Name = name, Id = null, Width = width, Source = source },
                            Size = new CandSize { Width = width, Create = true },
                            Text = "Wall " + name + " (new type)",
                            Measure = "cloud thickness " + F0(th.Value) + " mm - no wall type within " + F0(st.Num("wall_match_mm")) + " mm of it",
                            Conf = rec.Rms <= tol * 1.5 ? "High" : "Medium",
                        };
                        TypeInfo existing = cat.Get("wall").FirstOrDefault(t => t.Name == name);
                        if (existing != null)
                        {
                            made.Type = existing;
                            made.Size = new CandSize { Width = existing.Width };
                            made.Text = "Wall " + name + " (" + F0(existing.Width) + " mm)";
                        }
                        output.Add(made);
                    }
                }
                var seen = new HashSet<double>();
                foreach (TypeInfo ty in types)
                {
                    if (seen.Contains(ty.Width) && output.Count >= 1) continue;
                    seen.Add(ty.Width);
                    double e = Math.Abs(ty.Width - target);
                    bool hasTh = th != null && th.Value != 0;
                    output.Add(new Candidate
                    {
                        Kind = "wall", Type = ty, Err = e, Score = e + (hasTh ? 0.0 : 5.0), Size = new CandSize { Width = ty.Width },
                        Text = "Wall " + ty.Name + " (" + F0(ty.Width) + " mm)",
                        Measure = hasTh ? "cloud thickness " + F0(th.Value) + " mm" : "other face not scanned - nearest to " + F0(target) + " mm",
                        Conf = hasTh ? Conf(e, ty.Width, rec.Rms, tol) : "Medium",
                    });
                    if (output.Count >= (made != null ? 5 : 4)) break;
                }
            }
            else if (shape == "slab")
            {
                foreach (string kind in new[] { rec.Which, rec.Which == "floor" ? "ceiling" : "floor" })
                {
                    if (!enabled.Contains(kind) || !cat.Has(kind)) continue;
                    TypeInfo ty = TypesFor(cat, kind, opts)[0];
                    bool first = kind == rec.Which;
                    output.Add(new Candidate
                    {
                        Kind = kind, Type = ty, Err = 0.0, Score = first ? 0.0 : 50.0, Size = new CandSize(),
                        Text = KindLabel(kind) + " " + ty.Name,
                        Measure = F1(rec.AreaM2) + " m2 at " + F0(rec.Z) + " mm", Conf = first ? "High" : "Low",
                    });
                }
            }
            return output.OrderBy(c => c.Score).ToList();
        }

        public static string Describe(Rec rec)
        {
            switch (rec.Shape)
            {
                case "round":
                    return "Round, " + F0(rec.D) + " mm across, " + F2(rec.P0.Dist(rec.P1) / 1000.0) + " m run" + (rec.Vertical ? " (vertical)" : "");
                case "rect":
                    return "Rectangular, " + F0(rec.W) + " x " + F0(rec.H) + " mm, " + F2(rec.P0.Dist(rec.P1) / 1000.0) + " m run" + (rec.Vertical ? " (vertical)" : "");
                case "wall":
                    return "Wall, " + F2(rec.Length / 1000.0) + " m long, " + F2((rec.TopZ - rec.BaseZ) / 1000.0) + " m high" +
                           (rec.Thickness != null && rec.Thickness.Value != 0 ? ", " + F0(rec.Thickness.Value) + " mm thick" : "");
                case "slab":
                    return KindLabel(rec.Which) + ", " + F1(rec.AreaM2) + " m2";
                default:
                    return rec.Shape;
            }
        }

        // =====================================================================
        // settings
        // =====================================================================

        public const int SettingsVersion = 3;

        public static readonly Dictionary<string, string> Defaults = MakeDefaults();

        private static Dictionary<string, string> MakeDefaults()
        {
            var d = new Dictionary<string, string>
            {
                { "settings_version", "2" }, { "theme", "follow" }, { "spacing_mm", "5" }, { "max_points", "40000" },
                { "noise_mm", "6" }, { "max_rms_mm", "20" }, { "plan_depth", "cut" }, { "trace_step_mm", "500" },
                { "trace_gap_mm", "200" }, { "trace_max_m", "15" }, { "slab_cell_mm", "150" }, { "floor_outline", "traced" },
                { "wall_height", "cloud" }, { "wall_fallback_mm", "100" }, { "wall_make_type", "1" }, { "wall_match_mm", "10" },
                { "wall_round_mm", "5" }, { "wall_wip_name", "WIP_Wall_{w}mm" }, { "snap_axis_deg", "3" }, { "conduit_max_mm", "60" },
                { "column_w_params", "b,Width,BGL_Width,w" }, { "column_d_params", "h,Depth,BGL_Depth,d" },
                { "beam_w_params", "b,Width,BGL_Width,w" }, { "beam_d_params", "h,Depth,BGL_Depth,d" },
                { "kind", "auto" }, { "pipe_system", "" }, { "duct_system", "" }, { "level", "" }, { "insulation_mm", "0" },
                { "connect", "1" }, { "connect_reach_mm", "300" }, { "connect_square_deg", "5" },
                { "follow", "0" }, { "square", "1" }, { "majority", "1" }, { "auto_place", "1" }, { "continuous", "1" }, { "debug", "1" },
            };
            foreach (string[] k in Kinds) d["type_" + k[0]] = "";
            return d;
        }

        public static readonly Dictionary<string, double[]> Numeric = new Dictionary<string, double[]>
        {
            { "spacing_mm", new[] { 1.0, 50.0 } }, { "max_points", new[] { 1000.0, 500000.0 } }, { "noise_mm", new[] { 1.0, 40.0 } },
            { "max_rms_mm", new[] { 1.0, 200.0 } }, { "trace_step_mm", new[] { 100.0, 2000.0 } }, { "trace_gap_mm", new[] { 50.0, 1000.0 } },
            { "trace_max_m", new[] { 0.5, 100.0 } }, { "slab_cell_mm", new[] { 50.0, 500.0 } }, { "wall_fallback_mm", new[] { 25.0, 1000.0 } },
            { "snap_axis_deg", new[] { 0.0, 15.0 } }, { "conduit_max_mm", new[] { 10.0, 200.0 } }, { "insulation_mm", new[] { 0.0, 200.0 } },
            { "wall_match_mm", new[] { 0.0, 200.0 } }, { "wall_round_mm", new[] { 1.0, 100.0 } },
            { "connect_reach_mm", new[] { 10.0, 2000.0 } }, { "connect_square_deg", new[] { 0.0, 15.0 } },
        };

        public static readonly Dictionary<string, string[]> Choices = new Dictionary<string, string[]>
        {
            { "theme", new[] { "follow", "dark", "light" } }, { "floor_outline", new[] { "traced", "rectangle" } },
            { "wall_height", new[] { "cloud", "levels" } }, { "plan_depth", new[] { "cut", "top", "all" } },
            { "kind", new[] { "auto" }.Concat(Kinds.Select(k => k[0])).ToArray() },
            { "connect", new[] { "0", "1" } },
            { "follow", new[] { "0", "1" } }, { "square", new[] { "0", "1" } }, { "wall_make_type", new[] { "0", "1" } },
            { "majority", new[] { "0", "1" } }, { "auto_place", new[] { "0", "1" } }, { "continuous", new[] { "0", "1" } },
            { "debug", new[] { "0", "1" } },
        };

        private static Dictionary<string, string> Migrate(int from, Dictionary<string, string> d)
        {
            d = new Dictionary<string, string>(d);
            if (from == 1)
            {
                // 2.0.0 selects a box of points instead of clicking one: the click settings go, the debug log goes back on
                foreach (string k in new[] { "click_box_mm", "section_half_mm", "wall_search_m", "floor_search_m", "run_mode", "kinds" }) d.Remove(k);
                d["debug"] = "1";
            }
            else if (from == 2)
            {
                // 2.1.0 selects in perspective views, squares runs and makes wall types: the debug log goes back on
                d["debug"] = "1";
            }
            return d;
        }

        public static C2rSettings LoadSettings(string text)
        {
            var d = new Dictionary<string, string>(Defaults);
            var raw = new Dictionary<string, string>();
            foreach (string line0 in (text ?? "").Split('\n'))
            {
                string line = line0.Trim();
                if (line.Length == 0 || line.StartsWith("#") || !line.Contains("=")) continue;
                int i = line.IndexOf('=');
                raw[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
            int ver;
            string sv;
            if (!raw.TryGetValue("settings_version", out sv) || !int.TryParse(sv, NumberStyles.Integer, CultureInfo.InvariantCulture, out ver)) ver = 0;
            while (ver < SettingsVersion)
            {
                raw = Migrate(ver, raw);
                ver++;
            }
            foreach (var kv in raw)
            {
                string k = kv.Key, v = kv.Value;
                if (!Defaults.ContainsKey(k) || k == "settings_version") continue;
                double[] range;
                string[] choice;
                if (Numeric.TryGetValue(k, out range))
                {
                    double f;
                    if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && range[0] <= f && f <= range[1]) d[k] = v;
                }
                else if (Choices.TryGetValue(k, out choice))
                {
                    if (choice.Contains(v)) d[k] = v;
                }
                else
                {
                    d[k] = v;
                }
            }
            d["settings_version"] = SettingsVersion.ToString(CultureInfo.InvariantCulture);
            return new C2rSettings(d);
        }

        public static string DumpSettings(C2rSettings st)
        {
            var lines = new List<string> { "# RevoBIM Click to RVT Element settings" };
            foreach (string k in st.Values.Keys.OrderBy(k => k, StringComparer.Ordinal))
                if (Defaults.ContainsKey(k)) lines.Add(k + "=" + st.Values[k]);
            return string.Join("\n", lines) + "\n";
        }

        public static List<string> ParamNames(string text)
        {
            return (text ?? "").Split(',').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        }

        // =====================================================================
        // palettes
        // =====================================================================

        public static readonly Dictionary<string, Dictionary<string, string>> Palettes = new Dictionary<string, Dictionary<string, string>>
        {
            {
                "dark", new Dictionary<string, string>
                {
                    { "Bg", "#3C4454" }, { "Bar", "#222933" }, { "Field", "#2D3441" }, { "Card", "#343C4A" },
                    { "Head", "#323C48" }, { "Hover", "#444E5E" }, { "Sel", "#3A7392" }, { "Edge", "#515C6B" },
                    { "Text", "#EEF0F4" }, { "Muted", "#BCC2CA" }, { "Blue", "#7CC0F2" }, { "Orange", "#F2A65A" },
                    { "Green", "#2E7D46" }, { "GreenHover", "#2A7240" }, { "GreenGlyph", "#6FD08C" },
                    { "Red", "#E06C66" }, { "OnAccent", "#FFFFFF" }, { "Dot", "#7CC0F2" }, { "Fit", "#F2A65A" },
                }
            },
            {
                "light", new Dictionary<string, string>
                {
                    { "Bg", "#F3F4F6" }, { "Bar", "#E2E5EA" }, { "Field", "#FFFFFF" }, { "Card", "#FFFFFF" },
                    { "Head", "#E8EBEF" }, { "Hover", "#DDE3EA" }, { "Sel", "#BFD9EE" }, { "Edge", "#B8C0CA" },
                    { "Text", "#1E232A" }, { "Muted", "#505862" }, { "Blue", "#1865A9" }, { "Orange", "#945409" },
                    { "Green", "#2E7D46" }, { "GreenHover", "#276B3C" }, { "GreenGlyph", "#2E7D46" },
                    { "Red", "#B3261E" }, { "OnAccent", "#FFFFFF" }, { "Dot", "#1865A9" }, { "Fit", "#945409" },
                }
            },
        };

        public static string NextTheme(string cur)
        {
            string[] order = { "follow", "dark", "light" };
            int i = Array.IndexOf(order, cur);
            if (i < 0) i = 0;
            return order[(i + 1) % 3];
        }

        public static string ResolveTheme(string setting, bool canvasDark)
        {
            if (setting == "dark") return "dark";
            if (setting == "light") return "light";
            return canvasDark ? "dark" : "light";
        }

        public static string ThemeLabel(string setting)
        {
            switch (setting)
            {
                case "dark": return "Dark";
                case "light": return "Light";
                default: return "Auto";
            }
        }
    }
}
