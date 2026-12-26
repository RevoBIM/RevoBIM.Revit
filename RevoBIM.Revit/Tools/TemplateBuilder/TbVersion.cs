using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace RevoBIM.Tools.TemplateBuilder
{
    /// <summary>
    /// The version number: the last number in the text goes up by one and everything round it stays as typed. A year on its
    /// own ("2024 ver6.3") is never taken for the version. No Revit in here.
    /// </summary>
    public static class TbVersion
    {
        /// <summary>The number the version is in: 6.3 in "ver6.3-Template". Null when there is none.</summary>
        private static Match Number(string text)
        {
            return Regex.Matches(text ?? "", @"[0-9]+(?:\.[0-9]+)*").Cast<Match>().LastOrDefault(m => !IsYear(m.Value.Split('.').Last()));
        }

        private static bool IsYear(string digits)
        {
            return digits.Length == 4 && digits.StartsWith("20", StringComparison.Ordinal);
        }

        /// <summary>One more, keeping the width: 07 gives 08, 9 gives 10. Done on the digits, so no number is too long.</summary>
        private static string Up(string digits)
        {
            char[] c = digits.ToCharArray();
            for (int i = c.Length - 1; i >= 0; i--)
            {
                if (c[i] != '9')
                {
                    c[i]++;
                    return new string(c);
                }
                c[i] = '0';
            }
            return "1" + new string(c);
        }

        private static string Put(string text, Match at, string number)
        {
            return text.Substring(0, at.Index) + number + text.Substring(at.Index + at.Length);
        }

        /// <summary>The next version, or null when there is no number to raise and the user has to type one.</summary>
        public static string Next(string now)
        {
            Match at = Number(now);
            if (at == null) return null;
            string[] parts = at.Value.Split('.');
            parts[parts.Length - 1] = Up(parts[parts.Length - 1]);
            return Put(now, at, string.Join(".", parts));
        }

        /// <summary>The next main version (6.3 gives 7.0), or null when the number has only one part.</summary>
        public static string NextMain(string now)
        {
            Match at = Number(now);
            if (at == null) return null;
            string[] parts = at.Value.Split('.');
            if (parts.Length < 2 || IsYear(parts[0])) return null;
            parts[0] = Up(parts[0]);
            for (int i = 1; i < parts.Length; i++) parts[i] = "0";
            return Put(now, at, string.Join(".", parts));
        }

        /// <summary>For a whole number parameter.</summary>
        public static string NextWhole(string now)
        {
            int value;
            return int.TryParse(now, out value) && value < int.MaxValue ? (value + 1).ToString() : null;
        }

        /// <summary>What {version} is in a file name: the whole value, or only its number part when the value has letters in it.</summary>
        public static string ForName(string version)
        {
            string text = (version ?? "").Trim();
            if (!text.Any(char.IsLetter) && !text.Any(char.IsWhiteSpace)) return text;
            Match at = Number(text);
            return at == null ? text : at.Value;
        }

        /// <summary>Below zero when a is the lower version. Null when either has no number, so they cannot be put in order.</summary>
        public static int? Compare(string a, string b)
        {
            Match left = Number(a), right = Number(b);
            if (left == null || right == null) return null;
            List<string> x = left.Value.Split('.').ToList(), y = right.Value.Split('.').ToList();
            while (x.Count < y.Count) x.Add("0");
            while (y.Count < x.Count) y.Add("0");
            for (int i = 0; i < x.Count; i++)
            {
                string p = x[i].TrimStart('0'), q = y[i].TrimStart('0');
                int result = p.Length != q.Length ? p.Length.CompareTo(q.Length) : string.CompareOrdinal(p, q);
                if (result != 0) return result < 0 ? -1 : 1;
            }
            return 0;
        }
    }
}
