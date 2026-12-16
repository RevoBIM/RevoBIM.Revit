using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.CloudView
{
    /// <summary>A plain 3D vector (feet). Kept apart from Revit's XYZ so the fits over thousands of points stay cheap.</summary>
    public struct V3
    {
        public readonly double X, Y, Z;

        public V3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double this[int i] => i == 0 ? X : (i == 1 ? Y : Z);

        public static V3 operator +(V3 a, V3 b) => new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static V3 operator -(V3 a, V3 b) => new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static V3 operator *(V3 a, double k) => new V3(a.X * k, a.Y * k, a.Z * k);

        public double Dot(V3 b) => X * b.X + Y * b.Y + Z * b.Z;
        public V3 Cross(V3 b) => new V3(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
        public double Norm() => Math.Sqrt(Dot(this));

        public V3 Unit()
        {
            double n = Norm();
            if (n < 1e-12) throw new CvUserError("zero-length vector");
            return new V3(X / n, Y / n, Z / n);
        }

        public static V3 FromArray(double[] a) => new V3(a[0], a[1], a[2]);

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:0.###}, {1:0.###}, {2:0.###})", X, Y, Z);
        }

        /// <summary>The point in millimetres, for the debug log.</summary>
        public string Mm()
        {
            return string.Format(CultureInfo.InvariantCulture, "({0:0}, {1:0}, {2:0}) mm",
                CvCore.FtToMm(X), CvCore.FtToMm(Y), CvCore.FtToMm(Z));
        }
    }

    /// <summary>An axis-aligned box in model coordinates.</summary>
    public sealed class Box
    {
        public readonly V3 Min, Max;

        public Box(V3 min, V3 max)
        {
            Min = min;
            Max = max;
        }

        public override string ToString()
        {
            return Min.Mm() + " to " + Max.Mm();
        }
    }

    /// <summary>A cut: normal pointing at what is KEPT, through Origin.</summary>
    public struct CutPlane
    {
        public readonly V3 Normal, Origin;

        public CutPlane(V3 normal, V3 origin)
        {
            Normal = normal;
            Origin = origin;
        }
    }

    /// <summary>A message for the user (pyRevit raised ValueError for these).</summary>
    public sealed class CvUserError : Exception
    {
        public CvUserError(string message) : base(message)
        {
        }
    }

    /// <summary>What a deviation fit found for one element.</summary>
    public sealed class DevResult
    {
        public string Kind;
        public int Points;
        /// <summary>"no data", "partial" or null.</summary>
        public string Hint;
        public double? P95, Coverage, Horiz, Vert, SizeDelta;
        public string Measured = "";

        public override string ToString()
        {
            Func<double?, string> mm = v => v == null ? "-" : CvCore.FtToMm(v.Value).ToString("0.0", CultureInfo.InvariantCulture);
            return "kind " + Kind + ", points " + Points + (Hint == null ? "" : ", " + Hint) + ", horiz " + mm(Horiz) + ", vert " + mm(Vert) +
                   ", size delta " + mm(SizeDelta) + ", p95 " + mm(P95) +
                   (Coverage == null ? "" : ", coverage " + Coverage.Value.ToString("0.00", CultureInfo.InvariantCulture)) +
                   (string.IsNullOrEmpty(Measured) ? "" : ", measured " + Measured);
        }
    }

    /// <summary>
    /// Pure logic shared by the nine Cloud View tools: versions, settings, debug log, palettes, colour modes,
    /// slice / clip boxes, the harvest's coordinate test and the deviation fits. No Revit API. Port of pcv_core.py.
    /// Lengths are in Revit feet unless a name ends in Mm.
    /// </summary>
    public static class CvCore
    {
        // ------------------------------------------------------------------ versions
        // One place for every tool's version (shown in each window header and log). C# port: each one patch up from pyRevit.

        public const string PulldownVersion = "1.4.0";

        public static readonly Dictionary<string, string[]> Tools = new Dictionary<string, string[]>
        {
            { "review", new[] { "Review View", "1.0.1" } },
            { "colour", new[] { "Colour Cycle", "1.0.2" } },
            { "scans", new[] { "Scan Navigator", "1.1.1" } },
            { "slice", new[] { "Cloud Slice", "1.2.1" } },
            { "clip", new[] { "Clip Cloud", "1.0.2" } },
            { "deviation", new[] { "Cloud Deviation", "1.1.1" } },
            { "settings", new[] { "Cloud View Settings", "1.0.1" } },
            { "cleaner", new[] { "Cloud Cleaner", "1.1.0" } },
            { "manager", new[] { "Cloud Manager", "1.0.0" } },
            { "select3d", new[] { "Point Cloud 3D Selection", "1.0.1" } },
        };

        public static string Title(string tool) => Tools[tool][0];
        public static string Version(string tool) => Tools[tool][1];

        public static double MmToFt(double mm) => mm / 304.8;
        public static double FtToMm(double ft) => ft * 304.8;

        // ------------------------------------------------------------------ settings

        public const int SettingsVersion = 2;

        /// <summary>{version: {tool: {key: new default}}}, applied when a file is older.</summary>
        private static readonly Dictionary<int, Dictionary<string, Dictionary<string, string>>> Migrations =
            new Dictionary<int, Dictionary<string, Dictionary<string, string>>>
            {
                {
                    2, new Dictionary<string, Dictionary<string, string>>
                    {
                        { "slice", new Dictionary<string, string> { { "below_mm", "300" }, { "above_mm", "300" } } },
                    }
                },
            };

        public static readonly Dictionary<string, Dictionary<string, string>> Defaults = new Dictionary<string, Dictionary<string, string>>
        {
            { "common", new Dictionary<string, string> { { "theme", "follow" }, { "debug", "on" } } },
            { "review", new Dictionary<string, string> { { "previous", "-1" }, { "pad_mm", "300" }, { "above_mm", "4000" } } },
            {
                "colour", new Dictionary<string, string>
                {
                    { "modes", "NoOverride,Elevation,Intensity,Normals,FixedColor" },
                    { "elev_low", "40,90,200" }, { "elev_high", "230,60,40" },
                    { "int_low", "20,20,20" }, { "int_high", "245,245,245" },
                    { "fixed", "232,145,45" },
                }
            },
            {
                "scans", new Dictionary<string, string>
                {
                    { "radius_mm", "8000" }, { "facing", "N" }, { "width", "1000" }, { "height", "640" },
                    { "fov_wide", "2.4" }, { "fov_tall", "2.2" }, { "fov_view", "-1" }, { "fov_applied", "" },
                }
            },
            {
                "slice", new Dictionary<string, string>
                {
                    { "thickness_mm", "300" }, { "below_mm", "300" }, { "above_mm", "300" },
                    { "no_level_above_mm", "4000" }, { "mode", "Intensity" },
                    { "section_type", "03. Coordination" }, { "keep_type_template", "on" }, { "orthogonal", "on" },
                }
            },
            { "settings", new Dictionary<string, string> { { "width", "860" }, { "height", "560" } } },
            { "manager", new Dictionary<string, string> { { "reapply", "on" } } },
            { "cleaner", new Dictionary<string, string> { { "width", "760" }, { "height", "520" }, { "plane_sign", "" }, { "probe_points", "400" } } },
            {
                "select3d", new Dictionary<string, string>
                {
                    { "pad_mm", "300" }, { "depth_mm", "1500" }, { "below_mm", "300" }, { "above_mm", "300" }, { "no_level_above_mm", "4000" },
                }
            },
            { "clip", new Dictionary<string, string> { { "pad_mm", "300" }, { "above_mm", "4000" } } },
            {
                "deviation", new Dictionary<string, string>
                {
                    { "ok_mm", "10" }, { "warn_mm", "25" }, { "margin_mm", "150" }, { "spacing_mm", "5" }, { "max_points", "40000" },
                    { "width", "1180" }, { "height", "680" }, { "coloured", "" },
                }
            },
        };

        public static string DataDir() => RevoBuild.DataDir();
        public static string SettingsPath(string tool) => Path.Combine(DataDir(), "cloud_" + tool + ".txt");
        public static string LogPath(string tool) => Path.Combine(DataDir(), "cloud_" + tool + "_debug.txt");
        public static string ErrorPath(string tool) => Path.Combine(DataDir(), "cloud_" + tool + "_last_error.txt");

        public static Dictionary<string, string> DefaultsFor(string tool)
        {
            var output = new Dictionary<string, string>(Defaults["common"]);
            Dictionary<string, string> own;
            if (Defaults.TryGetValue(tool, out own))
                foreach (var kv in own) output[kv.Key] = kv.Value;
            return output;
        }

        /// <summary>key=value lines, split on the first '=' only; unknown keys kept.</summary>
        public static Dictionary<string, string> ParseSettings(string text, string tool)
        {
            Dictionary<string, string> output = DefaultsFor(tool);
            int found = 0;
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.IndexOf('=') < 0) continue;
                int i = line.IndexOf('=');
                string key = line.Substring(0, i).Trim(), value = line.Substring(i + 1).Trim();
                if (key == "settings_version")
                {
                    if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out found)) found = 0;
                    continue;
                }
                output[key] = value;
            }
            foreach (int ver in Migrations.Keys.OrderBy(k => k))
            {
                if (found >= ver) continue;
                Dictionary<string, string> m;
                if (Migrations[ver].TryGetValue(tool, out m))
                    foreach (var kv in m) output[kv.Key] = kv.Value;
            }
            return output;
        }

        public static string FormatSettings(Dictionary<string, string> values)
        {
            var sb = new StringBuilder();
            sb.Append("settings_version=").Append(SettingsVersion).Append('\n');
            foreach (string key in values.Keys.OrderBy(k => k, StringComparer.Ordinal))
                sb.Append(key).Append('=').Append(values[key]).Append('\n');
            return sb.ToString();
        }

        public static Dictionary<string, string> LoadSettings(string tool)
        {
            try
            {
                return ParseSettings(File.ReadAllText(SettingsPath(tool), Encoding.UTF8), tool);
            }
            catch (Exception)
            {
                return DefaultsFor(tool);
            }
        }

        public static bool SaveSettings(string tool, Dictionary<string, string> values)
        {
            try
            {
                Directory.CreateDirectory(DataDir());
                File.WriteAllText(SettingsPath(tool), FormatSettings(values), new UTF8Encoding(false));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static string Get(Dictionary<string, string> values, string key, string fallback = "")
        {
            string v;
            return values != null && values.TryGetValue(key, out v) && v != null ? v : fallback;
        }

        /// <summary>A number setting; a bad value falls back to the default, key by key.</summary>
        public static double Number(Dictionary<string, string> values, string key, double fallback)
        {
            double v;
            if (TryNumber(Get(values, key, null), out v)) return v;
            return fallback;
        }

        public static bool TryNumber(string text, out double value)
        {
            value = 0;
            if (text == null) return false;
            return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !double.IsNaN(value);
        }

        public static int[] Rgb(string text, int[] fallback = null)
        {
            try
            {
                string[] parts = (text ?? "").Replace(" ", "").Split(',');
                if (parts.Length == 3)
                {
                    int[] v = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
                    if (v.All(p => p >= 0 && p <= 255)) return v;
                }
            }
            catch (Exception)
            {
            }
            return fallback ?? new[] { 128, 128, 128 };
        }

        // ------------------------------------------------------------------ debug log

        public const long MaxLogBytes = 200000;

        /// <summary>Append a line to the tool's debug log (when its Debug tick is on). Never throws.</summary>
        public static void Log(string tool, string message)
        {
            try
            {
                if (Get(LoadSettings(tool), "debug", "on") != "on") return;
                Directory.CreateDirectory(DataDir());
                string path = LogPath(tool);
                if (File.Exists(path) && new FileInfo(path).Length > MaxLogBytes)
                {
                    string all = File.ReadAllText(path, Encoding.UTF8);
                    File.WriteAllText(path, all.Substring(all.Length - (int)(MaxLogBytes / 2)), new UTF8Encoding(false));
                }
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  v" + Version(tool) + "  " +
                                         (message ?? "") + "\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        /// <summary>The first lines of a run: tool, versions and the add-in build, so a pasted log says which build ran.</summary>
        public static void LogStart(string tool, string detail)
        {
            Log(tool, "==== " + Title(tool) + " v" + Version(tool) + " (Cloud View " + PulldownVersion + ", C#) | " + RevoBuild.Info());
            if (!string.IsNullOrEmpty(detail)) Log(tool, "start: " + detail);
        }

        public static void WriteError(string tool, string stage, string trace)
        {
            try
            {
                Directory.CreateDirectory(DataDir());
                File.WriteAllText(ErrorPath(tool), Title(tool) + " v" + Version(tool) + " failed at stage: " + stage + "\n" + RevoBuild.Info() + "\n\n" + trace + "\n",
                    new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        // ------------------------------------------------------------------ palettes
        // Dark is Revit's own dark palette; light is not an inversion.

        public static readonly Dictionary<string, Dictionary<string, string>> Palettes = new Dictionary<string, Dictionary<string, string>>
        {
            {
                "dark", new Dictionary<string, string>
                {
                    { "Body", "#3C4454" }, { "Bar", "#222933" }, { "Field", "#2D3441" }, { "Alt", "#323A48" },
                    { "Head", "#323C48" }, { "Btn", "#465063" }, { "Hover", "#444E5E" }, { "Line", "#4E586A" },
                    { "Border", "#5A6578" }, { "Edge", "#515C6B" }, { "ThumbBrush", "#5A6476" },
                    { "Text", "#EEF0F4" }, { "SubText", "#B6BCC4" },
                    { "Blue", "#72BBF0" }, { "Orange", "#F2A65A" }, { "Green", "#6FD08A" }, { "Red", "#FF9E96" },
                    { "Select", "#3A7392" }, { "CloseHover", "#C0392B" },
                    { "OnAccent", "#10151C" }, { "OnBlue", "#0E2233" },
                }
            },
            {
                "light", new Dictionary<string, string>
                {
                    { "Body", "#E8ECF1" }, { "Bar", "#DCE1E8" }, { "Field", "#FFFFFF" }, { "Alt", "#F4F6F9" },
                    { "Head", "#E3E8EF" }, { "Btn", "#F4F6F9" }, { "Hover", "#E9EEF5" }, { "Line", "#D5DBE3" },
                    { "Border", "#C3CBD6" }, { "Edge", "#B4BDCA" }, { "ThumbBrush", "#B4BDCA" },
                    { "Text", "#1C2330" }, { "SubText", "#4F5A69" },
                    { "Blue", "#1865A9" }, { "Orange", "#8E5008" }, { "Green", "#1C6B33" }, { "Red", "#B3261E" },
                    { "Select", "#CFE2F6" }, { "CloseHover", "#E0544A" },
                    { "OnAccent", "#FFFFFF" }, { "OnBlue", "#FFFFFF" },
                }
            },
        };

        public static readonly string[] ThemeCycle = { "follow", "dark", "light" };

        public static string ThemeLabel(string mode)
        {
            if (mode == "dark") return "Dark";
            if (mode == "light") return "Light";
            return "Auto";
        }

        public static string NextTheme(string current)
        {
            int i = Array.IndexOf(ThemeCycle, current);
            return ThemeCycle[(i + 1) % ThemeCycle.Length];
        }

        /// <summary>"dark" or "light". canvasDark null: not readable (light, as pyRevit).</summary>
        public static string ResolveTheme(string mode, bool? canvasDark)
        {
            if (mode == "dark" || mode == "light") return mode;
            return canvasDark == true ? "dark" : "light";
        }

        // ------------------------------------------------------------------ colour modes

        public static readonly string[] ColourModes = { "NoOverride", "Elevation", "Intensity", "Normals", "FixedColor" };

        public static string ModeLabel(string mode)
        {
            switch (mode)
            {
                case "NoOverride": return "RGB / no override";
                case "FixedColor": return "Single colour";
                default: return mode;
            }
        }

        public static List<string> EnabledModes(string text)
        {
            List<string> picked = (text ?? "").Split(',').Select(m => m.Trim()).Where(m => ColourModes.Contains(m)).ToList();
            return picked.Count > 0 ? picked : ColourModes.ToList();
        }

        public static string NextMode(string current, List<string> modes)
        {
            int i = current == null ? -1 : modes.IndexOf(current);
            if (i < 0) return modes[0];
            return modes[(i + 1) % modes.Count];
        }

        /// <summary>(colour1, colour2) for the mode, or null when the mode takes no colours.</summary>
        public static int[][] ModeColours(string mode, Dictionary<string, string> values)
        {
            if (mode == "Elevation") return new[] { Rgb(Get(values, "elev_low")), Rgb(Get(values, "elev_high")) };
            if (mode == "Intensity") return new[] { Rgb(Get(values, "int_low")), Rgb(Get(values, "int_high")) };
            if (mode == "FixedColor")
            {
                int[] c = Rgb(Get(values, "fixed"));
                return new[] { c, c };
            }
            return null;
        }

        public static readonly int[][] ScanColours =
        {
            new[] { 232, 145, 45 }, new[] { 79, 163, 227 }, new[] { 63, 167, 90 }, new[] { 204, 82, 160 },
            new[] { 240, 200, 60 }, new[] { 120, 90, 200 }, new[] { 60, 190, 190 }, new[] { 220, 70, 70 },
        };

        public static int[] ScanColour(int index) => ScanColours[((index % ScanColours.Length) + ScanColours.Length) % ScanColours.Length];

        /// <summary>{key: visible} for isolate / hide / showall.</summary>
        public static Dictionary<string, bool> VisibilityPlan(IEnumerable<string> allScans, IEnumerable<string> selected, string action)
        {
            var chosen = new HashSet<string>(selected);
            var plan = new Dictionary<string, bool>();
            foreach (string key in allScans)
            {
                if (action == "isolate") plan[key] = chosen.Contains(key);
                else if (action == "hide")
                {
                    if (chosen.Contains(key)) plan[key] = false;
                }
                else if (action == "showall") plan[key] = true;
            }
            return plan;
        }

        // ------------------------------------------------------------------ slice / clip boxes

        /// <summary>Highest of the level heights at or below z; the lowest if none; z if no levels.</summary>
        public static double LevelAtOrBelow(IList<double> levels, double z, double? tol = null)
        {
            double t = tol ?? MmToFt(10);
            if (levels == null || levels.Count == 0) return z;
            List<double> under = levels.Where(lz => lz <= z + t).ToList();
            return under.Count > 0 ? under.Max() : levels.Min();
        }

        /// <summary>(bottom, top): below the base level to above the level above it.</summary>
        public static double[] SliceHeights(double baseZ, double? nextZ, double below, double above, double noLevelAbove)
        {
            double top = (nextZ != null && nextZ.Value > baseZ ? nextZ.Value : baseZ + noLevelAbove) + above;
            return new[] { baseZ - below, top };
        }

        /// <summary>
        /// Vertical section slice along p1-&gt;p2, from height zLo to zHi: origin, X along the line, Y up, Z the view direction,
        /// and the box in that frame. The slab is centred on the picked line, thickness deep; the clicks' own heights are not used.
        /// </summary>
        public static void SliceFrame(V3 p1, V3 p2, double thickness, double zLo, double zHi,
            out V3 origin, out V3 bx, out V3 by, out V3 bz, out V3 boxMin, out V3 boxMax)
        {
            var flat = new V3(p2.X - p1.X, p2.Y - p1.Y, 0.0);
            double length = flat.Norm();
            if (length < MmToFt(50)) throw new CvUserError("the two clicks are less than 50 mm apart in plan");
            bx = flat.Unit();
            by = new V3(0, 0, 1);
            bz = bx.Cross(by);
            if (zHi - zLo < MmToFt(100)) throw new CvUserError("the slice is less than 100 mm tall");
            origin = new V3((p1.X + p2.X) / 2.0, (p1.Y + p2.Y) / 2.0, (zLo + zHi) / 2.0);
            double half = length / 2.0;
            boxMin = new V3(-half, zLo - origin.Z, -thickness / 2.0);
            boxMax = new V3(half, zHi - origin.Z, thickness / 2.0);
        }

        /// <summary>Horizontal slab between two diagonal clicks, centred on z (else their mean height).</summary>
        public static Box SlabBox(V3 p1, V3 p2, double thickness, double? z)
        {
            if (Math.Abs(p1.X - p2.X) < MmToFt(50) || Math.Abs(p1.Y - p2.Y) < MmToFt(50))
                throw new CvUserError("pick two diagonal corners at least 50 mm apart both ways");
            double zz = z ?? (p1.Z + p2.Z) / 2.0;
            return new Box(new V3(Math.Min(p1.X, p2.X), Math.Min(p1.Y, p2.Y), zz - thickness / 2.0),
                           new V3(Math.Max(p1.X, p2.X), Math.Max(p1.Y, p2.Y), zz + thickness / 2.0));
        }

        /// <summary>Axis-aligned union of boxes, padded every way. Null if there are none.</summary>
        public static Box UnionBox(IEnumerable<Box> boxes, double pad)
        {
            List<Box> list = boxes.Where(b => b != null).ToList();
            if (list.Count == 0) return null;
            return new Box(new V3(list.Min(b => b.Min.X) - pad, list.Min(b => b.Min.Y) - pad, list.Min(b => b.Min.Z) - pad),
                           new V3(list.Max(b => b.Max.X) + pad, list.Max(b => b.Max.Y) + pad, list.Max(b => b.Max.Z) + pad));
        }

        public static List<V3> Corners(V3 min, V3 max)
        {
            var output = new List<V3>();
            foreach (double x in new[] { min.X, max.X })
            foreach (double y in new[] { min.Y, max.Y })
            foreach (double z in new[] { min.Z, max.Z })
                output.Add(new V3(x, y, z));
            return output;
        }

        public static Box LevelBox(V3 xyMin, V3 xyMax, double levelZ, double? nextZ, double above)
        {
            double top = nextZ != null && nextZ.Value > levelZ ? nextZ.Value : levelZ + above;
            return new Box(new V3(xyMin.X, xyMin.Y, levelZ), new V3(xyMax.X, xyMax.Y, top));
        }

        /// <summary>Six planes with inward normals.</summary>
        public static List<CutPlane> BoxPlanes(V3 min, V3 max)
        {
            return new List<CutPlane>
            {
                new CutPlane(new V3(1, 0, 0), min), new CutPlane(new V3(-1, 0, 0), max),
                new CutPlane(new V3(0, 1, 0), min), new CutPlane(new V3(0, -1, 0), max),
                new CutPlane(new V3(0, 0, 1), min), new CutPlane(new V3(0, 0, -1), max),
            };
        }

        public static bool Inside(V3 p, V3 min, V3 max, double tol = 1e-6)
        {
            for (int i = 0; i < 3; i++)
                if (p[i] < min[i] - tol || p[i] > max[i] + tol) return false;
            return true;
        }

        /// <summary>Which coordinate space the cloud answered in: "instance" (lifted) or "global" (raw).</summary>
        public static string PickSpace(List<V3> raw, List<V3> lifted, V3 min, V3 max, out List<V3> points, int sample = 200)
        {
            points = new List<V3>();
            if (raw.Count == 0) return "none";
            int step = Math.Max(1, raw.Count / sample);
            int inLifted = 0, inRaw = 0;
            for (int i = 0; i < raw.Count; i += step)
            {
                if (Inside(lifted[i], min, max, 0.05)) inLifted++;
                if (Inside(raw[i], min, max, 0.05)) inRaw++;
            }
            if (inLifted >= inRaw)
            {
                points = lifted;
                return "instance";
            }
            points = raw;
            return "global";
        }

        // ------------------------------------------------------------------ statistics

        public static double? Percentile(IList<double> values, double q)
        {
            if (values == null || values.Count == 0) return null;
            List<double> s = values.OrderBy(v => v).ToList();
            double k = (s.Count - 1) * q;
            int f = (int)Math.Floor(k);
            int c = Math.Min(f + 1, s.Count - 1);
            return s[f] + (s[c] - s[f]) * (k - f);
        }

        /// <summary>Kasa algebraic circle fit: (cx, cy, r) or null.</summary>
        public static double[] CircleFit(IList<double[]> xy)
        {
            int n = xy.Count;
            if (n < 5) return null;
            double mx = xy.Sum(p => p[0]) / n, my = xy.Sum(p => p[1]) / n;
            double suu = 0, svv = 0, suv = 0, suuu = 0, svvv = 0, suvv = 0, svuu = 0;
            foreach (double[] p in xy)
            {
                double u = p[0] - mx, v = p[1] - my, uu = u * u, vv = v * v;
                suu += uu;
                svv += vv;
                suv += u * v;
                suuu += uu * u;
                svvv += vv * v;
                suvv += u * vv;
                svuu += v * uu;
            }
            double det = suu * svv - suv * suv;
            if (Math.Abs(det) < 1e-18) return null;
            double b1 = 0.5 * (suuu + suvv), b2 = 0.5 * (svvv + svuu);
            double uc = (b1 * svv - b2 * suv) / det, vc = (suu * b2 - suv * b1) / det;
            double r = Math.Sqrt(uc * uc + vc * vc + (suu + svv) / n);
            return new[] { uc + mx, vc + my, r };
        }

        public static double[] TrimmedCircle(List<double[]> xy, out List<double[]> kept, int rounds = 2, double drop = 0.2)
        {
            double[] fit = CircleFit(xy);
            for (int i = 0; i < rounds; i++)
            {
                if (fit == null || xy.Count < 20) break;
                double cx = fit[0], cy = fit[1], r = fit[2];
                List<double[]> scored = xy.OrderBy(p => Math.Abs(Hypot(p[0] - cx, p[1] - cy) - r)).ToList();
                xy = scored.Take(Math.Max(10, (int)(scored.Count * (1.0 - drop)))).ToList();
                fit = CircleFit(xy);
            }
            kept = xy;
            return fit;
        }

        public static double Hypot(double a, double b) => Math.Sqrt(a * a + b * b);

        /// <summary>(u, v) across a run: u horizontal, v as near to up as the run allows.</summary>
        public static void SectionAxes(V3 direction, out V3 u, out V3 v)
        {
            V3 d = direction.Unit();
            if (Math.Abs(d.Z) > 0.95)
            {
                // riser: report X / Y
                u = new V3(1, 0, 0);
                v = new V3(0, 1, 0);
                return;
            }
            u = new V3(0, 0, 1).Cross(d).Unit();
            v = d.Cross(u).Unit();
            if (v.Z < 0) v = v * -1.0;
        }

        /// <summary>Points within the run's length, as (x, y, t) across / along it.</summary>
        public static List<double[]> ToSection(IEnumerable<V3> points, V3 start, V3 end, out V3 u, out V3 v)
        {
            V3 axis = end - start;
            double length = axis.Norm();
            V3 d = axis.Unit();
            SectionAxes(d, out u, out v);
            var output = new List<double[]>();
            foreach (V3 p in points)
            {
                V3 rel = p - start;
                double t = rel.Dot(d);
                if (t >= 0.0 && t <= length) output.Add(new[] { rel.Dot(u), rel.Dot(v), t });
            }
            return output;
        }

        public static double ArcCoverage(IEnumerable<double[]> xy, double cx, double cy, int bins = 36)
        {
            var seen = new HashSet<int>();
            foreach (double[] p in xy)
            {
                double a = Math.Atan2(p[1] - cy, p[0] - cx);
                int b = (int)((a + Math.PI) / (2 * Math.PI) * bins);
                seen.Add(((b % bins) + bins) % bins);
            }
            return seen.Count / (double)bins;
        }

        public const int MinPoints = 30;

        private static void OffsetParts(double cx, double cy, V3 u, V3 v, out double horiz, out double vert)
        {
            V3 off = u * cx + v * cy;
            horiz = Hypot(off.X, off.Y);
            vert = off.Z;
        }

        /// <summary>Cloud versus a modelled round run (pipe, round duct, conduit).</summary>
        public static DevResult RoundDeviation(List<V3> points, V3 start, V3 end, double outerDiameter, double band)
        {
            V3 u, v;
            List<double[]> sec = ToSection(points, start, end, out u, out v);
            double rModel = outerDiameter / 2.0;
            List<double[]> xy = sec.Where(p => Hypot(p[0], p[1]) <= rModel + band).Select(p => new[] { p[0], p[1] }).ToList();
            var res = new DevResult { Kind = "round", Points = xy.Count };
            if (xy.Count < MinPoints)
            {
                res.Hint = "no data";
                return res;
            }
            List<double[]> kept;
            double[] fit = TrimmedCircle(xy, out kept);
            res.P95 = Percentile(xy.Select(p => Math.Abs(Hypot(p[0], p[1]) - rModel)).ToList(), 0.95);
            if (fit == null)
            {
                res.Hint = "partial";
                return res;
            }
            double cx = fit[0], cy = fit[1], r = fit[2];
            double cover = ArcCoverage(kept, cx, cy);
            res.Coverage = cover;
            if (cover < 0.25 || r > 3 * rModel || r < rModel / 3.0)
            {
                res.Hint = "partial";
                return res;
            }
            double h, vt;
            OffsetParts(cx, cy, u, v, out h, out vt);
            res.Horiz = h;
            res.Vert = vt;
            res.SizeDelta = 2 * r - outerDiameter;
            res.Measured = "dia " + FmtMm(2 * r);
            return res;
        }

        /// <summary>Cloud versus a modelled rectangular run (duct, cable tray).</summary>
        public static DevResult RectDeviation(List<V3> points, V3 start, V3 end, double width, double height, double band)
        {
            V3 u, v;
            List<double[]> sec = ToSection(points, start, end, out u, out v);
            List<double[]> xy = sec.Where(p => Math.Abs(p[0]) <= width / 2.0 + band && Math.Abs(p[1]) <= height / 2.0 + band)
                                   .Select(p => new[] { p[0], p[1] }).ToList();
            var res = new DevResult { Kind = "rect", Points = xy.Count };
            if (xy.Count < MinPoints)
            {
                res.Hint = "no data";
                return res;
            }
            List<double> xs = xy.Select(p => p[0]).ToList(), ys = xy.Select(p => p[1]).ToList();
            double x0 = Percentile(xs, 0.02).Value, x1 = Percentile(xs, 0.98).Value;
            double y0 = Percentile(ys, 0.02).Value, y1 = Percentile(ys, 0.98).Value;
            double cx = (x0 + x1) / 2.0, cy = (y0 + y1) / 2.0;
            double h, vt;
            OffsetParts(cx, cy, u, v, out h, out vt);
            res.Horiz = h;
            res.Vert = vt;
            double dw = (x1 - x0) - width, dh = (y1 - y0) - height;
            res.SizeDelta = Math.Abs(dw) >= Math.Abs(dh) ? dw : dh;
            res.Measured = FmtMm(x1 - x0) + "x" + FmtMm(y1 - y0);
            double hw = width / 2.0, hh = height / 2.0;
            res.P95 = Percentile(xy.Select(p =>
            {
                double x = p[0], y = p[1];
                double corner = Hypot(Math.Abs(x) - hw, Math.Abs(y) - hh);
                double a = Math.Abs(y) <= hh ? Math.Abs(Math.Abs(x) - hw) : corner;
                double b = Math.Abs(x) <= hw ? Math.Abs(Math.Abs(y) - hh) : corner;
                return Math.Min(a, b);
            }).ToList(), 0.95);
            return res;
        }

        /// <summary>Any other element: how far the scan sits outside the element's box.</summary>
        public static DevResult BoxDeviation(List<V3> points, V3 min, V3 max)
        {
            var res = new DevResult { Kind = "box", Points = points.Count };
            if (points.Count < MinPoints)
            {
                res.Hint = "no data";
                return res;
            }
            var output = new List<double>(points.Count);
            foreach (V3 p in points)
            {
                double s = 0;
                for (int i = 0; i < 3; i++)
                {
                    double d = Math.Max(Math.Max(min[i] - p[i], 0.0), p[i] - max[i]);
                    s += d * d;
                }
                output.Add(Math.Sqrt(s));
            }
            res.P95 = Percentile(output, 0.95);
            return res;
        }

        /// <summary>The deviation a status is judged on (feet), or null.</summary>
        public static double? Score(DevResult res)
        {
            if (res.Hint == "no data") return null;
            if (res.Horiz != null)
                return Math.Max(res.Horiz.Value, Math.Max(Math.Abs(res.Vert.Value), Math.Abs(res.SizeDelta.Value) / 2.0));
            return res.P95;
        }

        public static string Classify(DevResult res, double okFt, double warnFt)
        {
            double? s = Score(res);
            if (s == null) return "No data";
            string status = s.Value <= okFt ? "OK" : (s.Value <= warnFt ? "Check" : "Off");
            if (res.Hint == "partial") status += " (partial)";
            return status;
        }

        public static string StatusKey(string status)
        {
            if (status.StartsWith("No")) return "No data";
            return status.Split(' ')[0];
        }

        private static readonly Dictionary<string, int[]> StatusColours = new Dictionary<string, int[]>
        {
            { "OK", new[] { 63, 167, 90 } }, { "Check", new[] { 232, 145, 45 } },
            { "Off", new[] { 214, 64, 52 } }, { "No data", new[] { 140, 140, 140 } },
        };

        public static int[] StatusColour(string status)
        {
            int[] c;
            return StatusColours.TryGetValue(StatusKey(status), out c) ? c : StatusColours["No data"];
        }

        public static string FmtMm(double? ft, bool signed = false)
        {
            if (ft == null) return "";
            int v = (int)Math.Round(FtToMm(ft.Value), MidpointRounding.AwayFromZero);
            return signed ? v.ToString("+0;-0;+0", CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture);
        }

        public static readonly string[] ReportColumns =
            { "ID", "Category", "Type", "Size", "Points", "Horiz mm", "Vert mm", "Size delta mm", "95% dev mm", "Status" };

        public static string CsvLine(IEnumerable<string> cells)
        {
            return string.Join(",", cells.Select(c =>
            {
                c = c ?? "";
                if (c.IndexOfAny(new[] { ',', '"', '\n' }) >= 0) c = "\"" + c.Replace("\"", "\"\"") + "\"";
                return c;
            }));
        }

        public static string ReviewViewName(string user) => "RevoBIM Cloud Review - " + (string.IsNullOrEmpty(user) ? "user" : user);
        public static string ScanViewName(string user) => "RevoBIM Scan View - " + (string.IsNullOrEmpty(user) ? "user" : user);
        public static string SelectViewName(string user) => "RevoBIM Cloud Selection - " + (string.IsNullOrEmpty(user) ? "user" : user);

        public static string NextName(string prefix, ICollection<string> existing)
        {
            var taken = new HashSet<string>(existing);
            for (int i = 1; ; i++)
            {
                string name = prefix + " " + i.ToString("00", CultureInfo.InvariantCulture);
                if (!taken.Contains(name)) return name;
            }
        }

        public static readonly Dictionary<string, V3> Facing = new Dictionary<string, V3>
        {
            { "N", new V3(0, 1, 0) }, { "E", new V3(1, 0, 0) }, { "S", new V3(0, -1, 0) }, { "W", new V3(-1, 0, 0) },
        };

        public static readonly string[] FacingOrder = { "N", "E", "S", "W" };

        private static readonly string[] NoCloudViewTypes =
        {
            "Schedule", "DrawingSheet", "Legend", "DraftingView", "Report", "ProjectBrowser", "SystemBrowser", "Internal",
            "PanelSchedule", "ColumnSchedule", "CostReport", "LoadsReport", "PresureLossReport", "Undefined",
        };

        public static bool CanShowView(string viewTypeName, bool isTemplate)
        {
            if (isTemplate) return false;
            return !NoCloudViewTypes.Contains(viewTypeName);
        }

        // ------------------------------------------------------------------ resize grips

        /// <summary>
        /// New (left, top, width, height) after dragging a grip ("GripL", "GripTR" ...) by (dx, dy). A left or top edge moves
        /// the window and shrinks it, clamped so the opposite edge never moves once the minimum size is reached.
        /// </summary>
        public static double[] ResizeBounds(string grip, double left, double top, double width, double height, double dx, double dy,
            double minW, double minH)
        {
            string s = grip.Substring(4);
            if (s.Contains("L"))
            {
                double nw = Math.Max(minW, width - dx);
                left += width - nw;
                width = nw;
            }
            if (s.Contains("R")) width = Math.Max(minW, width + dx);
            if (s.Contains("T"))
            {
                double nh = Math.Max(minH, height - dy);
                top += height - nh;
                height = nh;
            }
            if (s.Contains("B")) height = Math.Max(minH, height + dy);
            return new[] { left, top, width, height };
        }

        /// <summary>A camera crop box grown about its centre: wider in X, taller in Y, Z kept.</summary>
        public static Box ScaleCrop(V3 min, V3 max, double wide, double tall)
        {
            double cx = (min.X + max.X) / 2.0, cy = (min.Y + max.Y) / 2.0;
            double hx = (max.X - min.X) / 2.0 * wide, hy = (max.Y - min.Y) / 2.0 * tall;
            return new Box(new V3(cx - hx, cy - hy, min.Z), new V3(cx + hx, cy + hy, max.Z));
        }

        /// <summary>p2 moved onto whichever plan axis (the view's right or up) the line is nearer. Keeps p1.</summary>
        public static V3 SnapOrtho(V3 p1, V3 p2, V3 right)
        {
            var r = new V3(right.X, right.Y, 0.0);
            if (r.Norm() < 1e-9) r = new V3(1, 0, 0);
            r = r.Unit();
            var up = new V3(-r.Y, r.X, 0.0);
            var d = new V3(p2.X - p1.X, p2.Y - p1.Y, 0.0);
            double alongR = d.Dot(r), alongU = d.Dot(up);
            V3 axis = Math.Abs(alongR) >= Math.Abs(alongU) ? r : up;
            double length = Math.Abs(alongR) >= Math.Abs(alongU) ? alongR : alongU;
            return new V3(p1.X + axis.X * length, p1.Y + axis.Y * length, p2.Z);
        }

        /// <summary>Index of the view type to use: exact name, else the first containing it (case ignored), else 0. -1 with no types.</summary>
        public static int PickType(IList<string> names, string wanted)
        {
            if (names == null || names.Count == 0) return -1;
            string w = (wanted ?? "").Trim().ToLowerInvariant();
            if (w.Length > 0)
            {
                for (int i = 0; i < names.Count; i++)
                    if (names[i].ToLowerInvariant() == w) return i;
                for (int i = 0; i < names.Count; i++)
                    if (names[i].ToLowerInvariant().Contains(w)) return i;
            }
            return 0;
        }

        /// <summary>
        /// (sx, sy) to scale the scan camera by now, or null when it is already right. A new view gets the full factors;
        /// the same view, widened before with other factors, gets only the ratio, so changing the setting never compounds.
        /// </summary>
        public static double[] FovStep(string viewId, string storedView, string applied, double wide, double tall)
        {
            double aw = 0, at = 0;
            bool parsed = false;
            string[] parts = (applied ?? "").Split(',');
            if (parts.Length == 2 && TryNumber(parts[0], out aw) && TryNumber(parts[1], out at)) parsed = true;
            if (viewId != (storedView ?? "") || !parsed) return new[] { wide, tall };
            if (Math.Abs(aw - wide) < 1e-6 && Math.Abs(at - tall) < 1e-6) return null;
            return new[] { wide / aw, tall / at };
        }

        public static string Num(double v)
        {
            return v.ToString("R", CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------ Cloud Cleaner
        // Revit can only show the points inside one convex region per cloud (its selection filter keeps points on the inside
        // of every plane). Every step here is a plane with the normal pointing at what is KEPT.

        /// <summary>vec with its component along the view direction removed.</summary>
        public static V3 FlattenToScreen(V3 vec, V3 viewDir)
        {
            V3 d = viewDir.Unit();
            return vec - d * vec.Dot(d);
        }

        /// <summary>A cut through pKeep, square to the screen, hiding the side pHide is on.</summary>
        public static CutPlane MakeCutPlane(V3 pKeep, V3 pHide, V3 viewDir)
        {
            V3 n = FlattenToScreen(pKeep - pHide, viewDir);
            if (n.Norm() < MmToFt(20)) throw new CvUserError("the two clicks are less than 20 mm apart on screen");
            return new CutPlane(n.Unit(), pKeep);
        }

        /// <summary>Four planes keeping what is inside a screen rectangle, at any depth.</summary>
        public static List<CutPlane> BoxPlanesOnScreen(V3 pMin, V3 pMax, V3 right, V3 up)
        {
            V3 r = right.Unit(), u = up.Unit();
            double r0 = Math.Min(pMin.Dot(r), pMax.Dot(r)), r1 = Math.Max(pMin.Dot(r), pMax.Dot(r));
            double u0 = Math.Min(pMin.Dot(u), pMax.Dot(u)), u1 = Math.Max(pMin.Dot(u), pMax.Dot(u));
            if (r1 - r0 < MmToFt(50) || u1 - u0 < MmToFt(50)) throw new CvUserError("drag a box at least 50 mm both ways");
            return new List<CutPlane>
            {
                new CutPlane(r, r * r0), new CutPlane(r * -1.0, r * r1),
                new CutPlane(u, u * u0), new CutPlane(u * -1.0, u * u1),
            };
        }

        /// <summary>+1 when Revit's filter passes the side a normal points at, -1 the other side, null with nothing to judge by.</summary>
        public static int? PlaneSign(List<V3> points, CutPlane plane)
        {
            if (points == null || points.Count == 0) return null;
            int ahead = points.Count(p => plane.Normal.Dot(p - plane.Origin) >= 0);
            return ahead * 2 >= points.Count ? 1 : -1;
        }

        public static List<CutPlane> Signed(IEnumerable<CutPlane> planes, int sign)
        {
            return planes.Select(p => new CutPlane(p.Normal * sign, p.Origin)).ToList();
        }

        // ------------------------------------------------------------------ 3D Selection

        /// <summary>
        /// Section box round picked cloud points. 3D view: the points, padded. Plan: zRange (level to level) replaces the picked
        /// heights. Section / elevation: also stretched 'depth' both ways along the view direction.
        /// </summary>
        public static Box SelectionBox(List<V3> points, double pad, V3? viewDir = null, double depth = 0.0, double[] zRange = null)
        {
            if (points == null || points.Count == 0) return null;
            var pts = new List<V3>(points);
            if (viewDir != null && depth > 0)
            {
                V3 d = viewDir.Value.Unit();
                pts.AddRange(points.Select(p => p + d * depth));
                pts.AddRange(points.Select(p => p - d * depth));
            }
            Box b = UnionBox(pts.Select(p => new Box(p, p)), pad);
            if (zRange != null) b = new Box(new V3(b.Min.X, b.Min.Y, zRange[0]), new V3(b.Max.X, b.Max.Y, zRange[1]));
            return b;
        }
    }
}
