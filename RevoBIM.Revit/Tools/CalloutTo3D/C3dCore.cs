using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.CalloutTo3D
{
    /// <summary>
    /// Callout to 3D - version, settings, naming rules, logging. Port of c3d_core.py: nothing in here touches the
    /// Revit API. Settings are the same plain key=value file the pyRevit tool keeps (%APPDATA%\RevoBIM\callout_to_3d.txt).
    /// </summary>
    public static class C3dCore
    {
        public const string Version = "2.7.3";
        public const string ToolName = "Callout to 3D";
        public const int SettingsVersion = 5;
        public const double MmPerFt = 304.8;

        public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ------------------------------------------------------------------ paths and the log

        public static string AppDataDir()
        {
            string path = RevoBuild.DataDir();
            try
            {
                Directory.CreateDirectory(path);
            }
            catch (Exception)
            {
            }
            return path;
        }

        public static string SettingsPath() { return Path.Combine(AppDataDir(), "callout_to_3d.txt"); }
        public static string LogPath() { return Path.Combine(AppDataDir(), "callout_to_3d.log"); }
        public static string ErrorPath() { return Path.Combine(AppDataDir(), "callout_to_3d_last_error.txt"); }

        /// <summary>The build line every session of the log opens with, so a pasted log says which build ran.</summary>
        public static string BuildInfo()
        {
            return "Callout to 3D " + Version + " | " + RevoBuild.Info();
        }

        /// <summary>Append one stamped line. Never raises - logging must not take a run down.</summary>
        public static void Log(string message)
        {
            try
            {
                string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", Inv);
                File.AppendAllText(LogPath(), stamp + "  " + message + "\n", new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
        }

        // ------------------------------------------------------------------ number formatting, Python style

        public static string F0(double v) { return v.ToString("F0", Inv); }
        public static string F1(double v) { return v.ToString("F1", Inv); }
        public static string F2(double v) { return v.ToString("F2", Inv); }

        /// <summary>Python's float() on text: invariant, surrounding spaces allowed.</summary>
        public static bool TryDouble(string text, out double value)
        {
            return double.TryParse((text ?? "").Trim(), NumberStyles.Float, Inv, out value);
        }

        // ------------------------------------------------------------------ units

        public static double MmToFt(double value) { return value / MmPerFt; }
        public static double FtToMm(double value) { return value * MmPerFt; }

        // ------------------------------------------------------------------ the drawer and the folds

        public const int DrawerStepMs = 15;
        public const double DrawerLengthMs = 280.0;
        public const double DrawerMargin = 4.0;
        public const double DrawerGap = 8.0;

        /// <summary>1-(1-p)^3, clamped, so a late tick can never overshoot.</summary>
        public static double EaseOut(double progress)
        {
            if (double.IsNaN(progress)) return 1.0;
            double p = Math.Max(0.0, Math.Min(1.0, progress));
            return 1.0 - Math.Pow(1.0 - p, 3);
        }

        public static readonly string[] GroupKeys = { "selection", "array", "sheet" };
        public const double FoldLengthMs = 220.0;

        public static double FoldHeight(double start, double end, double progress)
        {
            return start + (end - start) * EaseOut(progress);
        }

        public static double ClampHeight(double value, double low, double high)
        {
            if (double.IsNaN(value)) value = low;
            return Math.Max(low, Math.Min(high, value));
        }

        public static readonly Dictionary<string, double> GroupHeights = new Dictionary<string, double>
        {
            { "selection", 300.0 }, { "array", 300.0 }, { "sheet", 340.0 },
        };

        public static double GroupHeight(Dictionary<string, string> settings, string key)
        {
            Dictionary<string, string> saved = GetMap(settings, "group_heights");
            double fallback = GroupHeights.ContainsKey(key) ? GroupHeights[key] : 300.0;
            double value = fallback;
            string text;
            if (saved.TryGetValue(key, out text))
            {
                double parsed;
                value = TryDouble(text, out parsed) ? parsed : 160.0;
            }
            return ClampHeight(value, 160.0, 1400.0);
        }

        public static double BarHeight(double headerHeight, double edge = 1.0)
        {
            return Math.Max(24.0, headerHeight + 2.0 * edge);
        }

        /// <summary>area = (left, top, width, height). Where a bar parks, above any bars already parked there.</summary>
        public static double ParkedTop(double[] area, double bar, int below = 0)
        {
            double top = area[1] + area[3] - DrawerMargin - bar;
            return top - below * (bar + DrawerGap);
        }

        /// <summary>Left where it parked it goes back; carried elsewhere it opens upward from the bar, held in the working area.</summary>
        public static double ReopenTop(double savedTop, double savedHeight, double parked, double barTop, double bar, double[] area)
        {
            double top = Math.Abs(barTop - parked) < 1.0 ? savedTop : barTop + bar - savedHeight;
            double areaTop = area[1];
            double areaBottom = areaTop + area[3];
            if (top + savedHeight > areaBottom) top = areaBottom - savedHeight;
            return Math.Max(areaTop, top);
        }

        /// <summary>For each group header: "top" when scrolled up out of sight, "bottom" when below what is on show, else null.</summary>
        public static List<string> DockSides(IList<double> headerTops, double headerHeight, double viewportHeight)
        {
            var output = new List<string>();
            foreach (double top in headerTops)
            {
                if (top < 0.0) output.Add("top");
                else if (top + headerHeight > viewportHeight) output.Add("bottom");
                else output.Add(null);
            }
            return output;
        }

        public static double FillHeight(double viewport, double groupHeight, double panelHeight, double low = 160.0, double high = 1400.0)
        {
            double around = groupHeight - panelHeight;
            return ClampHeight(viewport - around - 4.0, low, high);
        }

        // ------------------------------------------------------------------ scales

        public static readonly int[] Scales = { 1, 2, 5, 10, 20, 25, 50, 75, 100, 200, 250, 500 };

        public static string ScaleText(double scale) { return "1:" + ((int)scale).ToString(Inv); }

        /// <summary>'1:50', '50' or '1 : 50' to 50; anything else to 0 (not set).</summary>
        public static int ParseScale(string text)
        {
            string raw = (text ?? "").Replace(" ", "");
            int colon = raw.IndexOf(':');
            if (colon >= 0) raw = raw.Substring(colon + 1);
            double value;
            if (!TryDouble(raw, out value)) return 0;
            int whole = (int)value;
            return whole > 0 ? whole : 0;
        }

        public static readonly string[][] ScaleKeys =
        {
            new[] { "callout_scale", "callout" }, new[] { "3d_scale", "3D" }, new[] { "sec_scale", "section" },
        };

        public static string ScaleKind(string key)
        {
            foreach (string[] pair in ScaleKeys) if (pair[0] == key) return pair[1];
            return "view";
        }

        public static double ViewScaleFor(C3dRow row, Dictionary<string, string> settings)
        {
            if (Get(settings, "view_scale_rule", "match_callout").Trim().ToLowerInvariant() == "fixed")
                return Math.Max(1.0, GetFloat(settings, "view_scale_fixed", 50.0));
            return Math.Max(1.0, row.Scale > 0 ? row.Scale : 50);
        }

        public static double ThreeDScaleFor(C3dRow row, Dictionary<string, string> settings)
        {
            int own = ParseScale(Get(settings, "3d_scale"));
            return own > 0 ? own : ViewScaleFor(row, settings);
        }

        public static double CalloutScaleFor(C3dRow row, Dictionary<string, string> settings)
        {
            int own = ParseScale(Get(settings, "callout_scale"));
            if (own > 0) return own;
            return Math.Max(1.0, row.Scale > 0 ? row.Scale : 50);
        }

        public static double SectionScaleFor(C3dRow row, Dictionary<string, string> settings)
        {
            int own = ParseScale(Get(settings, "sec_scale"));
            return own > 0 ? own : ViewScaleFor(row, settings);
        }

        // ------------------------------------------------------------------ the band written through to the rows

        /// <summary>Write the band's values onto the rows it applies to; how many rows actually moved.</summary>
        public static int ApplyCounts(IEnumerable<C3dRow> rows, int xCount, int yCount, double depthMm, string size)
        {
            int changed = 0;
            foreach (C3dRow row in rows ?? new List<C3dRow>())
            {
                if (row.XCount == xCount && row.YCount == yCount && row.DepthMm == depthMm && row.Size == size) continue;
                row.XCount = xCount;
                row.YCount = yCount;
                row.DepthMm = depthMm;
                row.Size = size;
                changed++;
            }
            return changed;
        }

        // ------------------------------------------------------------------ the custom setout

        public const string Custom = "custom";

        /// <summary>role -> (x, y) on the sheet, from layout_custom.</summary>
        public static Dictionary<string, double[]> CustomMoves(Dictionary<string, string> settings)
        {
            var output = new Dictionary<string, double[]>();
            foreach (var entry in GetMap(settings, "layout_custom"))
            {
                string[] parts = entry.Value.Split(new[] { ',' }, 2);
                double x, y;
                if (parts.Length != 2 || !TryDouble(parts[0], out x) || !TryDouble(parts[1], out y)) continue;
                output[entry.Key] = new[] { x, y };
            }
            return output;
        }

        public static void SetCustomMoves(Dictionary<string, string> settings, Dictionary<string, double[]> moves)
        {
            var map = new Dictionary<string, string>();
            foreach (var entry in moves) map[entry.Key] = F0(entry.Value[0]) + "," + F0(entry.Value[1]);
            SetMap(settings, "layout_custom", map);
        }

        /// <summary>The layout to lay a sheet out with and the moves on top of it.</summary>
        public static string ResolveLayout(Dictionary<string, string> settings, IList<string> presets, out Dictionary<string, double[]> moves)
        {
            string chosen = Get(settings, "layout_preset", "columns");
            if (chosen == Custom)
            {
                string baseKey = Get(settings, "layout_custom_base", "columns");
                moves = CustomMoves(settings);
                return presets.Contains(baseKey) ? baseKey : presets[0];
            }
            moves = new Dictionary<string, double[]>();
            return presets.Contains(chosen) ? chosen : presets[0];
        }

        /// <summary>Double click on the top or bottom edge: the screen's full height, or back. area = (left, top, width, height).</summary>
        public static double[] TallToggle(double[] area, double top, double height, double[] saved, out double[] newSaved)
        {
            if (saved != null)
            {
                newSaved = null;
                return new[] { saved[0], saved[1] };
            }
            newSaved = new[] { top, height };
            return new[] { area[1], area[3] };
        }

        /// <summary>The callout rows Revit had selected when the tool opened - by view id, or by name.</summary>
        public static List<C3dRow> MatchSelection(IEnumerable<C3dRow> rows, ICollection<long> keys, IEnumerable<string> names)
        {
            var keySet = new HashSet<long>(keys ?? Array.Empty<long>());
            var nameSet = new HashSet<string>((names ?? Array.Empty<string>()).Where(n => !string.IsNullOrEmpty(n)).Select(n => n.Trim().ToLowerInvariant()));
            var output = new List<C3dRow>();
            foreach (C3dRow row in rows)
                if (keySet.Contains(row.Key) || nameSet.Contains((row.Name ?? "").Trim().ToLowerInvariant())) output.Add(row);
            return output;
        }

        public static readonly string[][] ViewFilters =
        {
            new[] { "callouts", "Callouts only" }, new[] { "both", "Callouts and floor plans" }, new[] { "plans", "Floor plans only" },
        };

        public static string ViewFilter(Dictionary<string, string> settings)
        {
            string wanted = Get(settings, "view_filter", "callouts").Trim().ToLowerInvariant();
            return ViewFilters.Any(p => p[0] == wanted) ? wanted : "callouts";
        }

        public static string ViewFilterLabel(string key)
        {
            foreach (string[] pair in ViewFilters) if (pair[0] == key) return pair[1];
            return ViewFilters[0][1];
        }

        public static string ViewFilterKey(string label)
        {
            foreach (string[] pair in ViewFilters) if (pair[1] == label) return pair[0];
            return "callouts";
        }

        public static bool KeepsView(C3dRow row, string mode)
        {
            bool callout = row.IsCallout;
            if (mode == "plans") return !callout;
            if (mode == "both") return true;
            return callout;
        }

        public static List<string> OpenGroups(Dictionary<string, string> settings)
        {
            string raw = settings.ContainsKey("groups_open") ? settings["groups_open"] : Defaults["groups_open"];
            var named = (raw ?? "").Split('|').Select(p => p.Trim().ToLowerInvariant()).ToList();
            return GroupKeys.Where(named.Contains).ToList();
        }

        public static string GroupsText(IEnumerable<string> openKeys)
        {
            var open = new HashSet<string>(openKeys);
            return string.Join("|", GroupKeys.Where(open.Contains));
        }

        public static readonly Dictionary<string, string> NamingTokens = new Dictionary<string, string>
        {
            { "number", "{level} {abbrev} {callout}  {n} {nn} {nnn} count up until the number is free" },
            { "name", "{level} {abbrev} {callout}  {d} {dd} count the details on a level" },
        };

        /// <summary>What one sheet would be numbered and called, for the live example under each rule.</summary>
        public static string[] NamingExample(string numberPattern, string namePattern, Dictionary<string, string> tokens, int start = 1)
        {
            string number = SheetNumberFor(string.IsNullOrEmpty(numberPattern) ? Defaults["sheet_number_pattern"] : numberPattern,
                                           tokens, new HashSet<string>(), start);
            string name = SheetNameFor(string.IsNullOrEmpty(namePattern) ? Defaults["sheet_name_pattern"] : namePattern,
                                       tokens, new Dictionary<string, int>());
            return new[] { number, name };
        }

        /// <summary>Placeholders in a rule that nothing will fill.</summary>
        public static List<string> UnknownTokens(string pattern, IEnumerable<string> allowed)
        {
            var allow = new HashSet<string>(allowed);
            var output = new List<string>();
            foreach (Match m in Regex.Matches(pattern ?? "", @"\{([^{}]*)\}"))
                if (!allow.Contains(m.Groups[1].Value)) output.Add(m.Groups[1].Value);
            return output;
        }

        public static readonly string[] SheetNumberTokens = { "level", "abbrev", "callout", "n", "nn", "nnn" };
        public static readonly string[] SheetNameTokens = { "level", "abbrev", "callout", "d", "dd" };

        // ------------------------------------------------------------------ settings

        public static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>
        {
            { "settings_version", SettingsVersion.ToString(Inv) },
            // appearance
            { "theme", "auto" },
            { "results", "needed" },
            { "view_filter", "callouts" },
            { "route_viewer", "1" },
            { "scan_scope", "plans" },
            { "route_reference", "1" },
            { "route_marker", "1" },
            { "route_type", "1" },
            { "route_reference_always", "0" },
            { "type_contains", "Callout" },
            { "debug_report", "0" },
            { "after_run", "ask" },
            { "hide_on_sheet", "1" },
            { "remember_size", "1" },
            { "window_w", "1380" },
            { "window_h", "840" },
            // 3D view
            { "3d_view_family_type", "" },
            { "3d_template", "" },
            { "3d_bottom_offset_mm", "50" },
            { "3d_top_rule", "view_range" },
            { "3d_top_fixed_mm", "4000" },
            { "3d_top_offset_mm", "-200" },
            { "3d_xy_margin_mm", "0" },
            { "3d_orientation", "se_iso" },
            { "3d_pitch_degrees", "35" },
            { "3d_section_box_visible", "1" },
            { "3d_crop_tight", "1" },
            { "3d_crop_margin_mm", "150" },
            { "3d_crop_active", "1" },
            { "3d_crop_visible", "1" },
            // sections
            { "sec_view_family_type", "" },
            { "sec_template", "" },
            { "template_follows_type", "1" },
            { "template_list_all", "0" },
            { "sec_x_count", "1" },
            { "sec_y_count", "1" },
            { "sec_depth_mm", "500" },
            { "sec_top_rule", "match_3d" },
            { "sec_side_margin_mm", "250" },
            { "sec_below_mm", "0" },
            { "sec_above_mm", "0" },
            { "sec_tag_rooms", "1" },
            { "sec_crop_grids", "1" },
            { "sec_grid_inset_mm", "0" },
            { "title_gap_mm", "2" },
            { "sec_room_tag_type", "" },
            { "sec_room_tag_lift_mm", "1200" },
            { "sec_title_on_sheet", "1" },
            { "sec_title_pattern", "Section {label}" },
            { "sec_sign", "-1" },
            { "sec_flip_x", "0" },
            { "sec_flip_y", "0" },
            { "sec_far_clip_active", "1" },
            // naming
            { "view_name_pattern", "CO_{kind}_{level}_{abbrev}_{n}" },
            { "kind_token_3d", "3D" },
            { "kind_token_section", "Section" },
            { "rename_callouts", "1" },
            { "callout_rename_pattern", "CO_{callout}_{level}_{n}" },
            { "abbrev_stopwords", "documentation,floorplan,floor plan,plan,plans,section,sections,elevation," +
                                  "3d,three dimensional,view,views,template,templates,coordination,coord," +
                                  "wip,working,issue,model,revit,master,default,standard" },
            { "abbrev_drop_numeric", "1" },
            { "abbrev_case", "camel" },
            { "abbrev_max_tokens", "3" },
            { "abbrev_source", "callout" },
            { "level_token", "name" },
            // sheets
            { "sheet_size_default", "A1" },
            { "sheet_sizes", "A0|A1|A2|A3" },
            { "sheet_titleblocks", "" },
            { "sheet_number_pattern", "CO_{level}_{nn}" },
            { "sheet_number_start", "1" },
            { "sheet_name_pattern", "Callout_{abbrev}_{level} Detail {d}" },
            { "sheet_group_rule", "per_callout" },
            { "callout_on_sheet", "report" },
            // layout
            { "sheet_margin_left_mm", "15" },
            { "sheet_margin_right_mm", "120" },
            { "sheet_margin_top_mm", "15" },
            { "sheet_margin_bottom_mm", "15" },
            { "sheet_gap_mm", "12" },
            { "section_gap_mm", "6" },
            { "layout_preset", "columns" },
            { "groups_open", "selection" },
            { "sec_scale", "" },
            { "3d_scale", "" },
            { "callout_scale", "" },
            { "layout_custom", "" },
            { "layout_custom_base", "columns" },
            { "group_heights", "" },
            { "section_min_gap_mm", "2" },
            { "layout_pad_mm", "4" },
            { "view_scale_rule", "match_callout" },
            { "view_scale_fixed", "50" },
            // viewports
            { "vp_type_callout", "" },
            { "vp_type_3d", "" },
            { "vp_type_section", "" },
            // sheet name push
            { "push_enabled", "1" },
            { "push_separator", "_" },
            { "push_params", "BGL_Sheet Discipline|BGL_Sheet Series|BGL_Sheet Stage" },
            { "push_overwrite", "1" },
            { "push_prove", "1" },
        };

        /// <summary>Keys whose meaning changed in a given settings version are reset on load.</summary>
        private static readonly SortedDictionary<int, string[]> Migrations = new SortedDictionary<int, string[]>
        {
            { 2, new[] { "3d_top_offset_mm" } },
            { 3, Array.Empty<string>() },
            { 4, new[] { "groups_open" } },
            { 5, new[] { "3d_top_offset_mm" } },
        };

        /// <summary>Plain key=value text. A missing or damaged file falls back to the defaults key by key.</summary>
        public static Dictionary<string, string> LoadSettings(string path = null)
        {
            var values = new Dictionary<string, string>(Defaults);
            string target = path ?? SettingsPath();
            var raw = new Dictionary<string, string>();
            try
            {
                if (File.Exists(target))
                {
                    foreach (string lineRaw in File.ReadAllText(target, Encoding.UTF8).Replace("\r\n", "\n").Split('\n'))
                    {
                        string line = lineRaw.Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        int eq = line.IndexOf('=');
                        if (eq < 0) continue;
                        raw[line.Substring(0, eq).Trim()] = line.Substring(eq + 1);
                    }
                }
            }
            catch (Exception err)
            {
                Log("settings load failed: " + err.Message);
                raw = new Dictionary<string, string>();
            }

            int found = 0;
            string versionText;
            if (raw.TryGetValue("settings_version", out versionText))
            {
                double parsed;
                if (TryDouble(versionText, out parsed)) found = (int)parsed;
            }
            var stale = new HashSet<string>();
            foreach (var entry in Migrations)
                if (found < entry.Key)
                    foreach (string key in entry.Value) stale.Add(key);

            foreach (string key in Defaults.Keys)
            {
                string value;
                if (raw.TryGetValue(key, out value) && !stale.Contains(key)) values[key] = value ?? "";
            }
            values["settings_version"] = SettingsVersion.ToString(Inv);
            return values;
        }

        public static bool SaveSettings(Dictionary<string, string> values, string path = null)
        {
            string target = path ?? SettingsPath();
            var lines = new List<string>
            {
                "# RevoBIM PY - Callout to 3D settings",
                "# plain key=value; the loader splits on the first '=' only",
            };
            foreach (string key in values.Keys.OrderBy(k => k, StringComparer.Ordinal)) lines.Add(key + "=" + values[key]);
            try
            {
                File.WriteAllText(target, string.Join("\n", lines), new UTF8Encoding(false));
                return true;
            }
            catch (Exception err)
            {
                Log("settings save failed: " + err.Message);
                return false;
            }
        }

        public static string Get(Dictionary<string, string> values, string key, string fallback = "")
        {
            string value;
            if (values != null && values.TryGetValue(key, out value) && value != null) return value;
            return fallback;
        }

        public static int GetInt(Dictionary<string, string> values, string key, int fallback = 0)
        {
            string text = Get(values, key, fallback.ToString(Inv)).Trim();
            int whole;
            if (int.TryParse(text, NumberStyles.Integer, Inv, out whole)) return whole;
            double value;
            if (TryDouble(text, out value)) return (int)value;
            return fallback;
        }

        public static double GetFloat(Dictionary<string, string> values, string key, double fallback = 0.0)
        {
            double value;
            return TryDouble(Get(values, key, fallback.ToString("R", Inv)), out value) ? value : fallback;
        }

        public static bool GetBool(Dictionary<string, string> values, string key, bool fallback = false)
        {
            string raw = Get(values, key, fallback ? "1" : "0").Trim().ToLowerInvariant();
            return raw == "1" || raw == "true" || raw == "yes" || raw == "on";
        }

        public static List<string> GetList(Dictionary<string, string> values, string key)
        {
            return Get(values, key).Split('|').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        }

        /// <summary>A pipe separated list of name=value pairs, split on the first '='.</summary>
        public static Dictionary<string, string> GetMap(Dictionary<string, string> values, string key)
        {
            var result = new Dictionary<string, string>();
            foreach (string part in GetList(values, key))
            {
                int eq = part.IndexOf('=');
                if (eq < 0) continue;
                result[part.Substring(0, eq).Trim()] = part.Substring(eq + 1).Trim();
            }
            return result;
        }

        public static void SetMap(Dictionary<string, string> values, string key, Dictionary<string, string> mapping)
        {
            values[key] = string.Join("|", mapping.Keys.OrderBy(k => k, StringComparer.Ordinal).Select(k => k + "=" + mapping[k]));
        }

        // ------------------------------------------------------------------ view template abbreviation

        private static readonly Regex TokenSplit = new Regex(@"[_\-/\\|\.\s]+");

        private static bool IsNumericToken(string token)
        {
            return Regex.IsMatch(token ?? "", "^[0-9]+[a-zA-Z]?$");
        }

        /// <summary>Title-case a token, but an acronym or an already mixed-case word is left alone.</summary>
        public static string Camel(string token)
        {
            if (string.IsNullOrEmpty(token)) return "";
            if (token.ToUpperInvariant() == token && token.Length <= 4) return token;
            string rest = token.Substring(1);
            if (char.IsUpper(token[0]) && rest != rest.ToLowerInvariant()) return token;
            return token.Substring(0, 1).ToUpperInvariant() + rest.ToLowerInvariant();
        }

        /// <summary>04_Documentation_Floorplan_Drainage -> Drainage.</summary>
        public static string AbbreviateTemplate(string name, Dictionary<string, string> settings = null)
        {
            settings = settings ?? Defaults;
            if (string.IsNullOrEmpty(name)) return "";
            string stopRaw = Get(settings, "abbrev_stopwords", Defaults["abbrev_stopwords"]);
            var stops = new HashSet<string>(stopRaw.Split(',').Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0));
            string drop = Get(settings, "abbrev_drop_numeric", "1").Trim();
            bool dropNumeric = drop == "1" || drop == "true" || drop == "yes" || drop == "on";
            int maxTokens;
            if (!int.TryParse(Get(settings, "abbrev_max_tokens", "3").Trim(), NumberStyles.Integer, Inv, out maxTokens)) maxTokens = 3;
            string style = Get(settings, "abbrev_case", "camel").Trim().ToLowerInvariant();

            List<string> tokens = TokenSplit.Split(name).Where(t => t.Length > 0).ToList();
            var kept = new List<string>();
            int index = 0;
            while (index < tokens.Count)
            {
                string pair = index + 1 < tokens.Count ? (tokens[index] + " " + tokens[index + 1]).ToLowerInvariant() : null;
                if (pair != null && stops.Contains(pair))
                {
                    index += 2;
                    continue;
                }
                string token = tokens[index];
                index++;
                if (dropNumeric && IsNumericToken(token)) continue;
                if (stops.Contains(token.ToLowerInvariant())) continue;
                kept.Add(token);
            }
            if (kept.Count == 0 && tokens.Count > 0) kept = new List<string> { tokens[tokens.Count - 1] };
            if (maxTokens > 0 && kept.Count > maxTokens) kept = kept.Skip(kept.Count - maxTokens).ToList();

            if (style == "as_is") return string.Concat(kept);
            if (style == "upper") return string.Concat(kept.Select(t => t.ToUpperInvariant()));
            return string.Concat(kept.Select(Camel));
        }

        // ------------------------------------------------------------------ name patterns

        /// <summary>Replace {token} placeholders; an unknown token is left alone so a typo is visible.</summary>
        public static string Expand(string pattern, Dictionary<string, string> tokens)
        {
            string result = pattern ?? "";
            foreach (string key in tokens.Keys.OrderByDescending(k => k.Length))
                result = result.Replace("{" + key + "}", tokens[key] ?? "");
            return result;
        }

        /// <summary>Revit will not accept these characters in a view or sheet name.</summary>
        public static string CleanName(string name)
        {
            const string bad = "\\:{}[]|;<>?`~";
            var sb = new StringBuilder();
            foreach (char c in name ?? "") sb.Append(bad.IndexOf(c) >= 0 ? ' ' : c);
            string text = sb.ToString();
            while (text.Contains("  ")) text = text.Replace("  ", " ");
            return text.Trim();
        }

        private static Dictionary<string, string> With(Dictionary<string, string> tokens, params string[] pairs)
        {
            var local = new Dictionary<string, string>(tokens);
            for (int i = 0; i + 1 < pairs.Length; i += 2) local[pairs[i]] = pairs[i + 1];
            return local;
        }

        /// <summary>Expand with {n} counting up until the name is free; the chosen name joins `taken`.</summary>
        public static string UniqueName(string basePattern, Dictionary<string, string> tokens, HashSet<string> taken, int start = 1, int limit = 999)
        {
            int number = Math.Max(1, start);
            while (number <= limit)
            {
                string candidate = CleanName(Expand(basePattern, With(tokens, "n", number.ToString(Inv), "nn", number.ToString("00", Inv))));
                if (candidate.Length > 0 && !taken.Contains(candidate.ToLowerInvariant()))
                {
                    taken.Add(candidate.ToLowerInvariant());
                    return candidate;
                }
                number++;
            }
            string fallback = CleanName(Expand(basePattern, With(tokens, "n", (limit + 1).ToString(Inv))));
            taken.Add(fallback.ToLowerInvariant());
            return fallback;
        }

        /// <summary>CO_&lt;Callout&gt;_&lt;Level&gt;_1, without stacking the prefix twice. changed is false when it already is.</summary>
        public static string CalloutNewName(string currentName, string levelName, Dictionary<string, string> settings, HashSet<string> taken, out bool changed)
        {
            string pattern = Get(settings, "callout_rename_pattern");
            if (pattern.Length == 0) pattern = Defaults["callout_rename_pattern"];
            string current = currentName ?? "";
            string stripped = current;
            Match match = Regex.Match(current, "^CO_(.+?)_[^_]*_[0-9]+$");
            if (match.Success) stripped = match.Groups[1].Value;
            else if (current.ToUpperInvariant().StartsWith("CO_")) stripped = current.Substring(3);
            var tokens = new Dictionary<string, string> { { "callout", stripped }, { "level", levelName ?? "" } };
            string proposed = CleanName(Expand(pattern, With(tokens, "n", "1")));
            if (proposed.ToLowerInvariant() == current.ToLowerInvariant())
            {
                changed = false;
                return currentName;
            }
            changed = true;
            return UniqueName(pattern, tokens, taken);
        }

        public static string SheetNumberFor(string pattern, Dictionary<string, string> tokens, HashSet<string> taken, int start = 1, int limit = 999)
        {
            int number = Math.Max(1, start);
            while (number <= limit)
            {
                string candidate = CleanName(Expand(pattern, With(tokens, "n", number.ToString(Inv), "nn", number.ToString("00", Inv),
                                                                  "nnn", number.ToString("000", Inv))));
                if (candidate.Length > 0 && !taken.Contains(candidate.ToLowerInvariant()))
                {
                    taken.Add(candidate.ToLowerInvariant());
                    return candidate;
                }
                number++;
            }
            return CleanName(Expand(pattern, With(tokens, "n", (limit + 1).ToString(Inv))));
        }

        /// <summary>{d} counts details within one level+abbreviation group.</summary>
        public static string SheetNameFor(string pattern, Dictionary<string, string> tokens, Dictionary<string, int> detailCounts)
        {
            string level, abbrev;
            tokens.TryGetValue("level", out level);
            tokens.TryGetValue("abbrev", out abbrev);
            string key = (level ?? "") + "|" + (abbrev ?? "");
            int count;
            detailCounts.TryGetValue(key, out count);
            count++;
            detailCounts[key] = count;
            return CleanName(Expand(pattern, With(tokens, "d", count.ToString(Inv), "dd", count.ToString("00", Inv))));
        }

        /// <summary>The sheet name push: the pieces paired with the parameters in order, and the spare pieces.</summary>
        public static List<KeyValuePair<string, string>> SplitForPush(string sheetName, string separator, IList<string> parameters, out List<string> spare)
        {
            string sep = string.IsNullOrEmpty(separator) ? "_" : separator;
            string[] pieces = (sheetName ?? "").Split(new[] { sep }, StringSplitOptions.None).Select(p => p.Trim()).ToArray();
            var pairs = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < parameters.Count; i++)
                if (i < pieces.Length) pairs.Add(new KeyValuePair<string, string>(parameters[i], pieces[i]));
            spare = pieces.Length > parameters.Count ? pieces.Skip(parameters.Count).ToList() : new List<string>();
            return pairs;
        }

        /// <summary>A level name reduced to its most useful token, for {level} in short mode.</summary>
        public static string ShortLevel(string name)
        {
            List<string> tokens = TokenSplit.Split(name ?? "").Where(t => t.Length > 0).ToList();
            if (tokens.Count == 0) return name ?? "";
            foreach (string token in tokens)
                if (Regex.IsMatch(token, "[0-9]")) return token;
            return tokens[tokens.Count - 1];
        }

        public static string LevelToken(string name, Dictionary<string, string> settings)
        {
            if (Get(settings, "level_token", "name").Trim().ToLowerInvariant() == "short") return ShortLevel(name);
            return name ?? "";
        }
    }
}
