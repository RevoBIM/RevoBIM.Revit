using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace RevoBIM.Tools.IfcExport
{
    /// <summary>
    /// The top level of a JSON object, each value kept exactly as it was written. Revit's IFC setups hold things this add-in has no
    /// control for (classification, address, COBie), and they have to go back into the model untouched.
    /// </summary>
    public static class IfcJson
    {
        /// <summary>[(name, raw value)] in order. Throws FormatException on text that is not a JSON object.</summary>
        public static List<KeyValuePair<string, string>> Split(string text)
        {
            var output = new List<KeyValuePair<string, string>>();
            text = text ?? "";
            int at = Skip(text, 0);
            Expect(text, at, '{');
            at = Skip(text, at + 1);
            if (at < text.Length && text[at] == '}') return output;
            while (true)
            {
                int end = End(text, at);
                string name = Unquote(text.Substring(at, end - at));
                at = Skip(text, end);
                Expect(text, at, ':');
                at = Skip(text, at + 1);
                end = End(text, at);
                output.Add(new KeyValuePair<string, string>(name, text.Substring(at, end - at).Trim()));
                at = Skip(text, end);
                if (at < text.Length && text[at] == ',')
                {
                    at = Skip(text, at + 1);
                    continue;
                }
                Expect(text, at, '}');
                return output;
            }
        }

        public static string Join(IEnumerable<KeyValuePair<string, string>> pairs)
        {
            var text = new StringBuilder("{");
            foreach (var pair in pairs)
            {
                if (text.Length > 1) text.Append(',');
                text.Append(Quote(pair.Key)).Append(':').Append(pair.Value);
            }
            return text.Append('}').ToString();
        }

        private static int Skip(string text, int at)
        {
            while (at < text.Length && char.IsWhiteSpace(text[at])) at++;
            return at;
        }

        private static void Expect(string text, int at, char wanted)
        {
            if (at >= text.Length || text[at] != wanted) throw new FormatException("expected " + wanted + " at " + at);
        }

        /// <summary>Where the value starting at at ends.</summary>
        private static int End(string text, int at)
        {
            if (at >= text.Length) throw new FormatException("a value is missing at the end");
            if (text[at] == '"') return EndOfString(text, at);
            if (text[at] == '{' || text[at] == '[')
            {
                int depth = 0;
                while (at < text.Length)
                {
                    char ch = text[at];
                    if (ch == '"')
                    {
                        at = EndOfString(text, at);
                        continue;
                    }
                    if (ch == '{' || ch == '[') depth++;
                    if (ch == '}' || ch == ']') depth--;
                    at++;
                    if (depth == 0) return at;
                }
                throw new FormatException("a bracket is not closed");
            }
            int start = at;
            while (at < text.Length && text[at] != ',' && text[at] != '}' && text[at] != ']') at++;
            if (at == start) throw new FormatException("a value is missing at " + at);
            return at;
        }

        private static int EndOfString(string text, int at)
        {
            for (at++; at < text.Length; at++)
            {
                if (text[at] == '\\') at++;
                else if (text[at] == '"') return at + 1;
            }
            throw new FormatException("a string is not closed");
        }

        /// <summary>A raw value as plain text: a string without its quotes, null as "", anything else as it stands.</summary>
        public static string Unquote(string raw)
        {
            raw = (raw ?? "").Trim();
            if (raw == "null") return "";
            if (raw.Length < 2 || raw[0] != '"') return raw;
            var text = new StringBuilder();
            for (int at = 1; at < raw.Length - 1; at++)
            {
                char ch = raw[at];
                if (ch != '\\' || at + 1 >= raw.Length - 1)
                {
                    text.Append(ch);
                    continue;
                }
                at++;
                switch (raw[at])
                {
                    case 'n': text.Append('\n'); break;
                    case 'r': text.Append('\r'); break;
                    case 't': text.Append('\t'); break;
                    case 'b': text.Append('\b'); break;
                    case 'f': text.Append('\f'); break;
                    case 'u':
                        int code;
                        if (at + 4 < raw.Length && int.TryParse(raw.Substring(at + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                        {
                            text.Append((char)code);
                            at += 4;
                        }
                        break;
                    default: text.Append(raw[at]); break;
                }
            }
            return text.ToString();
        }

        public static string Quote(string text)
        {
            var output = new StringBuilder("\"");
            foreach (char ch in text ?? "")
            {
                if (ch == '"' || ch == '\\') output.Append('\\').Append(ch);
                else if (ch < ' ') output.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                else output.Append(ch);
            }
            return output.Append('"').ToString();
        }
    }
}
