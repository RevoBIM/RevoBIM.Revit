using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.RayCast
{
    /// <summary>
    /// Ray Cast: moves elements of the categories picked onto the nearest surface along a ray cast from a point on each
    /// element - up to the underside of a ceiling, down onto a floor, across to the nearest wall, along the family's facing,
    /// or along the active view's axes - in this model and in links. Built on RushForth Tools' "Raytrace Move Down" and
    /// "Move Closest Wall", with more: every direction in one window, the categories to hit and the models to look in, the
    /// point of the element that lands (base point, leading face, centre, top, bottom), a gap and a search distance, a turn
    /// to sit back-to-the-wall, and a preview table before anything moves. This file holds the Revit-free parts: names,
    /// directions, settings and the log.
    /// </summary>
    public static class RcCore
    {
        public const string ToolName = "Ray Cast";
        public const string Version = "1.2.1";

        public const double MmPerFoot = 304.8;
        /// <summary>A move shorter than this (mm) counts as already there.</summary>
        public const double AlreadyThereMm = 0.5;

        // --- directions
        public const string DirUp = "up";
        public const string DirDown = "down";
        public const string DirWall = "wall";
        public const string DirAny = "any";
        public const string DirFacing = "facing";
        public const string DirBack = "back";
        public const string DirViewRight = "view_right";
        public const string DirViewLeft = "view_left";
        public const string DirViewUp = "view_up";
        public const string DirViewDown = "view_down";

        public static readonly string[] Directions =
        {
            DirUp, DirDown, DirWall, DirAny, DirFacing, DirBack, DirViewRight, DirViewLeft, DirViewUp, DirViewDown,
        };

        /// <summary>Casts that search round the element and may turn it to sit back-to-the-surface.</summary>
        public static bool IsHorizontal(string dir)
        {
            return dir == DirWall || dir == DirFacing || dir == DirBack || dir == DirViewRight || dir == DirViewLeft;
        }

        public static bool CanTurn(string dir)
        {
            return dir == DirWall || dir == DirAny || dir == DirFacing || dir == DirBack || dir == DirViewRight || dir == DirViewLeft
                   || dir == DirViewUp || dir == DirViewDown;
        }

        public static string DirectionLabel(string dir)
        {
            switch (dir)
            {
                case DirUp: return "up to the underside above";
                case DirDown: return "down onto the surface below";
                case DirWall: return "across to the nearest wall";
                case DirAny: return "to the nearest surface";
                case DirFacing: return "forward along its facing";
                case DirBack: return "back, behind its facing";
                case DirViewRight: return "to the right in the view";
                case DirViewLeft: return "to the left in the view";
                case DirViewUp: return "up the view";
                case DirViewDown: return "down the view";
                default: return dir;
            }
        }

        // --- the point of the element that lands on the surface
        public const string AnchorBase = "base";
        public const string AnchorLead = "lead";
        public const string AnchorCentre = "centre";
        public const string AnchorTop = "top";
        public const string AnchorBottom = "bottom";

        public static readonly string[] Anchors = { AnchorBase, AnchorLead, AnchorCentre, AnchorTop, AnchorBottom };

        public static string AnchorLabel(string anchor)
        {
            switch (anchor)
            {
                case AnchorBase: return "Base point (insertion point)";
                case AnchorLead: return "Leading face (the side facing the cast touches)";
                case AnchorCentre: return "Centre of the element";
                case AnchorTop: return "Top of the element";
                case AnchorBottom: return "Bottom of the element";
                default: return anchor;
            }
        }

        // --- scope
        public const string ScopeSelection = "selection";
        public const string ScopeView = "view";
        public const string ScopeProject = "project";

        public static readonly string[] Scopes = { ScopeSelection, ScopeView, ScopeProject };

        public static string ScopeLabel(string scope)
        {
            switch (scope)
            {
                case ScopeSelection: return "Revit selection";
                case ScopeView: return "Active view";
                default: return "Whole project";
            }
        }

        /// <summary>
        /// The categories a ray may land on, by BuiltInCategory name, in the order the window lists them. Names, so a
        /// category missing from one Revit version is simply skipped.
        /// </summary>
        public static readonly string[] TargetCategories =
        {
            "OST_Ceilings", "OST_Floors", "OST_Roofs", "OST_Walls", "OST_StructuralFraming", "OST_StructuralColumns",
            "OST_Columns", "OST_StructuralFoundation", "OST_GenericModel", "OST_Stairs", "OST_Ramps", "OST_Mass",
            "OST_DuctCurves", "OST_PipeCurves", "OST_CableTray", "OST_Conduit", "OST_MechanicalEquipment", "OST_Furniture",
            "OST_Casework", "OST_SpecialityEquipment", "OST_Toposolid", "OST_Topography",
        };

        /// <summary>What each direction lands on until the user ticks something else.</summary>
        public static string DefaultTargets(string dir)
        {
            switch (dir)
            {
                case DirUp: return "OST_Ceilings";
                case DirDown: return "OST_Floors";
                case DirAny: return "OST_Ceilings,OST_Floors,OST_Walls";
                case DirViewUp:
                case DirViewDown:
                    return "OST_Walls";
                default: return "OST_Walls";
            }
        }

        public static double ParseMm(string text, double fallback)
        {
            double value;
            string t = (text ?? "").Trim().Replace("mm", "").Trim();
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return value;
            if (double.TryParse(t, NumberStyles.Float, CultureInfo.CurrentCulture, out value)) return value;
            return fallback;
        }

        public static string Mm(double mm)
        {
            return Math.Round(mm).ToString("0", CultureInfo.InvariantCulture);
        }

        public static List<string> SplitList(string text)
        {
            return (text ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        }

        public static string JoinList(IEnumerable<string> items)
        {
            return string.Join(",", items.Where(s => !string.IsNullOrEmpty(s)).Distinct());
        }

        /// <summary>A readable category name from an OST_ name when Revit cannot give one.</summary>
        public static string Pretty(string ost)
        {
            string s = ost.StartsWith("OST_", StringComparison.Ordinal) ? ost.Substring(4) : ost;
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (i > 0 && char.IsUpper(s[i]) && !char.IsUpper(s[i - 1])) sb.Append(' ');
                sb.Append(s[i]);
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// %APPDATA%\RevoBIM\ray_cast.txt, key=value lines. A missing or damaged file falls back key by key.
    /// targets_&lt;direction&gt; keeps the categories each direction lands on, so Up remembers Ceilings while Wall remembers Walls.
    /// </summary>
    public static class RcSettings
    {
        public const string File = "ray_cast.txt";

        public static readonly Dictionary<string, string> Defaults = BuildDefaults();

        private static Dictionary<string, string> BuildDefaults()
        {
            var d = new Dictionary<string, string>
            {
                { "theme", "follow" },
                { "debug", "1" },
                { "scope", RcCore.ScopeView },
                { "direction", RcCore.DirUp },
                { "anchor", RcCore.AnchorBase },
                { "gap_mm", "0" },
                { "max_mm", "5000" },
                { "turn", "0" },
                { "host_on", "1" },
                { "links_off", "" },
                { "categories", "" },
            };
            foreach (string dir in RcCore.Directions) d["targets_" + dir] = RcCore.DefaultTargets(dir);
            return d;
        }

        public static Dictionary<string, string> Values = new Dictionary<string, string>(Defaults);

        public static string Path()
        {
            return System.IO.Path.Combine(RevoBuild.DataDir(), File);
        }

        public static void Load()
        {
            var values = new Dictionary<string, string>(Defaults);
            try
            {
                if (System.IO.File.Exists(Path()))
                {
                    foreach (string line0 in System.IO.File.ReadAllLines(Path(), Encoding.UTF8))
                    {
                        string line = line0.TrimEnd('\r', '\n');
                        int eq = line.IndexOf('=');
                        if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || eq < 0) continue;
                        string key = line.Substring(0, eq).Trim();
                        if (Defaults.ContainsKey(key)) values[key] = line.Substring(eq + 1);
                    }
                }
            }
            catch (Exception)
            {
            }
            if (!RcCore.Directions.Contains(values["direction"])) values["direction"] = Defaults["direction"];
            if (!RcCore.Anchors.Contains(values["anchor"])) values["anchor"] = Defaults["anchor"];
            if (!RcCore.Scopes.Contains(values["scope"])) values["scope"] = Defaults["scope"];
            if (values["theme"] != "dark" && values["theme"] != "light") values["theme"] = "follow";
            Values = values;
        }

        public static void Save()
        {
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                var lines = new List<string> { "# RevoBIM " + RcCore.ToolName + " v" + RcCore.Version };
                foreach (string key in Defaults.Keys.OrderBy(k => k, StringComparer.Ordinal))
                    lines.Add(key + "=" + (Get(key) ?? "").Replace("\r", " ").Replace("\n", " "));
                System.IO.File.WriteAllText(Path(), string.Join("\n", lines) + "\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        public static string Get(string key)
        {
            string value;
            if (Values.TryGetValue(key, out value)) return value ?? "";
            return Defaults.TryGetValue(key, out value) ? value : "";
        }

        public static void Set(string key, string value)
        {
            Values[key] = value ?? "";
        }

        public static bool Flag(string key)
        {
            string v = Get(key).Trim();
            return v == "1" || v == "true" || v == "True";
        }

        public static void SetFlag(string key, bool value)
        {
            Set(key, value ? "1" : "0");
        }
    }

    /// <summary>The debug log: kept in memory for Copy debug, written to %APPDATA%\RevoBIM\ray_cast_debug.txt when Debug is ticked.</summary>
    public sealed class RcLog
    {
        public const string DebugFile = "ray_cast_debug.txt";
        public const string ErrorFile = "ray_cast_last_error.txt";
        private const int MaxLines = 20000;

        public bool Enabled;
        private readonly List<string> lines = new List<string>();

        public RcLog(bool enabled)
        {
            Enabled = enabled;
        }

        public void Add(string text)
        {
            if (lines.Count >= MaxLines) lines.RemoveRange(0, 2000);
            lines.Add(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + (text ?? ""));
        }

        public void Section(string title)
        {
            lines.Add("");
            lines.Add("==== " + title + " ====");
        }

        public string Text()
        {
            return string.Join("\n", lines);
        }

        public static string FilePath()
        {
            return System.IO.Path.Combine(RevoBuild.DataDir(), DebugFile);
        }

        public static string ErrorPath()
        {
            return System.IO.Path.Combine(RevoBuild.DataDir(), ErrorFile);
        }

        public void Write()
        {
            if (!Enabled) return;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                System.IO.File.WriteAllText(FilePath(), Text() + "\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }
    }

    // ------------------------------------------------------------------ what passes between the window and Revit

    /// <summary>A family (or system type family) within a category of the scope, with its elements.</summary>
    public sealed class RcFamily
    {
        public string Name;
        public List<long> Ids = new List<long>();
    }

    public sealed class RcCategory
    {
        public long Id;
        public string Name;
        public List<RcFamily> Families = new List<RcFamily>();

        public int Count
        {
            get { return Families.Sum(f => f.Ids.Count); }
        }
    }

    public sealed class RcLink
    {
        public long Id;
        public string Name;
        public bool Loaded;
    }

    /// <summary>What the scope holds: the movable elements by category and family, the links, and which document it was read from.</summary>
    public sealed class RcScan
    {
        public string DocKey = "";
        public string DocTitle = "";
        public string ViewName = "";
        public string Scope = "";
        public List<RcCategory> Categories = new List<RcCategory>();
        public List<RcLink> Links = new List<RcLink>();
        /// <summary>Target category OST name to its display name in this Revit (missing ones left out).</summary>
        public List<KeyValuePair<string, string>> Targets = new List<KeyValuePair<string, string>>();
        public int Skipped;
        public string Note = "";
    }

    public sealed class RcRequest
    {
        public List<long> Ids = new List<long>();
        public string Direction = RcCore.DirUp;
        public string Anchor = RcCore.AnchorBase;
        public double GapMm;
        public double MaxMm = 5000;
        public bool Turn;
        public List<string> Targets = new List<string>();
        public bool HostOn = true;
        public HashSet<long> LinksOn = new HashSet<long>();
        public bool Move;
        public string DocKey = "";

        public string Describe()
        {
            return "direction=" + Direction + " anchor=" + Anchor + " gap=" + RcCore.Mm(GapMm) + "mm max=" + RcCore.Mm(MaxMm) + "mm turn=" + Turn
                   + " host=" + HostOn + " links=" + LinksOn.Count + " targets=" + string.Join("|", Targets) + " ids=" + Ids.Count + " move=" + Move;
        }
    }

    /// <summary>One element's outcome: what it hits, how far it moves and why not.</summary>
    public sealed class RcRow
    {
        public long Id;
        public string Category = "";
        public string FamilyType = "";
        public string Level = "";
        public string Hit = "";
        public double MoveMm;
        public string MoveText = "";
        public string Status = "";
        /// <summary>Row colour: green (will move), flipok (moved), orange (skipped), red (failed), "" (already there).</summary>
        public string State = "";
        /// <summary>True when the element can be moved: the tick box starts ticked.</summary>
        public bool Movable;
        public string Tip = "";
        /// <summary>The element the ray landed on (in its own model), and the link instance it is in (0: this model).</summary>
        public long HitId;
        public long HitLink;
        /// <summary>Where the ray landed, in feet; NaN when nothing was hit.</summary>
        public double HitX = double.NaN, HitY = double.NaN, HitZ = double.NaN;
    }

    /// <summary>One row as Preview in 3D needs it.</summary>
    public sealed class Rc3DItem
    {
        public long Id;
        public string State = "";
        public long HitId;
        public long HitLink;
        public double HitX = double.NaN, HitY = double.NaN, HitZ = double.NaN;
    }

    public sealed class Rc3DResult
    {
        /// <summary>Every element given an override in the preview view, so the next preview (or closing) can take it off.</summary>
        public List<long> Overridden = new List<long>();
        public long ViewId;
        public string ViewName = "";
        public bool Made;
        public int Green, Orange, Red, Targets, LinkedTargets;
        public List<string> LinkedNames = new List<string>();
        public string Note = "";
    }

    public sealed class RcResult
    {
        public List<RcRow> Rows = new List<RcRow>();
        public bool DocChanged;
        public int Moved;
        /// <summary>Moved, but not as far as planned (Revit kept it with its host).</summary>
        public int Short;
        public int Failed;
        public long Ms;
        public string Note = "";
    }
}
