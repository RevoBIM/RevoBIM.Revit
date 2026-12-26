using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace RevoBIM.Redline.Pdf
{
    /// <summary>One drawing instruction: its operands exactly as written, then the operator. An inline image is one instruction, "BI".</summary>
    public readonly record struct PdfOp(string Name, IReadOnlyList<string> Args, string Raw)
    {
        public double Number(int i) => double.Parse(Args[i], NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Splits a content stream into instructions and keeps every byte of the operands, so anything not understood is written back untouched.
    /// Latin-1 throughout: one char is one byte. Throws InvalidDataException on anything malformed; the caller falls back.
    /// </summary>
    public static class ContentReader
    {
        const string Space = "\0\t\n\f\r ", Delimiter = "()<>[]{}/%";
        static bool IsSpace(char c) => Space.Contains(c);
        static bool IsRegular(char c) => !IsSpace(c) && !Delimiter.Contains(c);

        public static List<PdfOp> Read(byte[] content)
        {
            var s = Encoding.Latin1.GetString(content); var ops = new List<PdfOp>(); var args = new List<string>(); var i = 0;
            while (true)
            {
                i = Skip(s, i); if (i >= s.Length) break;
                var start = i; var c = s[i];
                if (c is '/' or '(' or '<' or '[' || char.IsAsciiDigit(c) || c is '+' or '-' or '.') { i = Operand(s, i, 0); args.Add(s[start..i]); continue; }
                if (!IsRegular(c)) throw new InvalidDataException("Unexpected '" + c + "' in the page's drawing instructions.");
                while (i < s.Length && IsRegular(s[i])) i++;
                var word = s[start..i];
                if (word is "true" or "false" or "null") { args.Add(word); continue; }
                if (word == "BI") { var end = InlineEnd(s, i); ops.Add(new PdfOp("BI", [], s[start..end])); i = end; args.Clear(); continue; }
                ops.Add(new PdfOp(word, args.ToArray(), args.Count == 0 ? word : string.Join(' ', args) + " " + word)); args.Clear();
            }
            if (args.Count > 0) throw new InvalidDataException("The page's drawing instructions end part way through.");
            return ops;
        }

        static int Skip(string s, int i)
        {
            while (i < s.Length)
            {
                if (IsSpace(s[i])) i++;
                else if (s[i] == '%') while (i < s.Length && s[i] != '\n' && s[i] != '\r') i++;
                else break;
            }
            return i;
        }

        static int Operand(string s, int i, int depth)
        {
            if (depth > 64) throw new InvalidDataException("Instructions nested too deeply.");
            switch (s[i])
            {
                case '/': i++; while (i < s.Length && IsRegular(s[i])) i++; return i;
                case '(':
                    for (var open = 0; i < s.Length; i++)
                    {
                        if (s[i] == '\\') { i++; continue; }
                        if (s[i] == '(') open++; else if (s[i] == ')' && --open == 0) return i + 1;
                    }
                    break;
                case '<' when i + 1 < s.Length && s[i + 1] == '<':
                    for (i = Skip(s, i + 2); i < s.Length; i = Skip(s, i)) { if (s[i] == '>' && i + 1 < s.Length && s[i + 1] == '>') return i + 2; i = Operand(s, i, depth + 1); }
                    break;
                case '<': i = s.IndexOf('>', i); if (i > 0) return i + 1; break;
                case '[':
                    for (i = Skip(s, i + 1); i < s.Length; i = Skip(s, i)) { if (s[i] == ']') return i + 1; i = Operand(s, i, depth + 1); }
                    break;
                default:
                    if (!IsRegular(s[i])) break;
                    while (i < s.Length && IsRegular(s[i])) i++;
                    return i;
            }
            throw new InvalidDataException("The page's drawing instructions are damaged.");
        }

        /// <summary>The end is an EI between white space, followed by things that read as instructions again.</summary>
        static int InlineEnd(string s, int i)
        {
            var data = s.IndexOf("ID", i, StringComparison.Ordinal); if (data < 0) throw new InvalidDataException("An inline picture has no data.");
            for (var e = data + 3; (e = s.IndexOf("EI", e, StringComparison.Ordinal)) > 0; e += 2)
            {
                if (!IsSpace(s[e - 1]) || (e + 2 < s.Length && !IsSpace(s[e + 2]))) continue;
                var plain = true; for (var k = e + 2; k < Math.Min(s.Length, e + 14); k++) if (s[k] > 126 || (s[k] < 32 && !IsSpace(s[k]))) plain = false;
                if (plain) return e + 2;
            }
            throw new InvalidDataException("An inline picture has no end.");
        }
    }
}
