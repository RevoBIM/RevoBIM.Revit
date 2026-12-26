using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace RevoBIM.Tools.TemplateBuilder
{
    /// <summary>The masters' file names, from a pattern with {year}, {version}, {project} and {date} in it. No Revit in here.</summary>
    public static class TbNames
    {
        public const string Start = "BGL_MEP_{year}_ver{version}-Template.rte";

        private static readonly string[] Reserved =
        {
            "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        /// <summary>One year's file name, always ending in .rte. The project's name is cleaned; what the user typed is not, so it can be reported.</summary>
        public static string Make(string pattern, int year, string version, string project, DateTime date)
        {
            string name = (pattern ?? "").Trim();
            if (name.EndsWith(".rte", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            name = Part(name, "year", year.ToString());
            name = Part(name, "version", TbVersion.ForName(version));
            name = Part(name, "project", new string((project ?? "").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray()));
            name = Part(name, "date", date.ToString("yyyy-MM-dd"));
            return name + ".rte";
        }

        private static string Part(string text, string key, string value)
        {
            return Regex.Replace(text, @"\{" + key + @"\}", m => value ?? "", RegexOptions.IgnoreCase);
        }

        /// <summary>What is wrong with the names these years would get, or "".</summary>
        public static string Problem(string pattern, IEnumerable<int> years, string version, string project, DateTime date)
        {
            List<int> all = years.ToList();
            if (string.IsNullOrWhiteSpace(pattern)) return "Give a file name";
            Match odd = Regex.Match(pattern, @"\{[^}]*\}");
            for (; odd.Success; odd = odd.NextMatch())
                if (!new[] { "{year}", "{version}", "{project}", "{date}" }.Contains(odd.Value.ToLowerInvariant()))
                    return odd.Value + " is not one of {year}, {version}, {project} and {date}";
            if (all.Count > 1 && pattern.IndexOf("{year}", StringComparison.OrdinalIgnoreCase) < 0)
                return "The name needs {year} in it, or every year would be the same file";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int year in all)
            {
                string name = Make(pattern, year, version, project, date), stem = name.Substring(0, name.Length - 4);
                char[] bad = stem.Where(c => Path.GetInvalidFileNameChars().Contains(c)).Distinct().ToArray();
                if (bad.Length > 0) return "Windows does not allow " + string.Join(" ", bad.Select(c => char.IsControl(c) ? "a control character" : c.ToString())) + " in a file name";
                if (stem.Trim().Length == 0) return "Give a file name";
                if (stem != stem.TrimStart() || stem.EndsWith(" ", StringComparison.Ordinal) || stem.EndsWith(".", StringComparison.Ordinal)) return "The name cannot start with a space, or end with a space or a dot";
                if (Reserved.Contains(stem.Split('.')[0].Trim().ToUpperInvariant())) return stem + " is a name Windows keeps for itself";
                if (name.Length > 200) return "The name is too long";
                if (!seen.Add(name)) return "Two years would both be called " + name;
            }
            return "";
        }
    }
}
