using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RevoBIM.Tools.ParaManager
{
    /// <summary>A small .xlsx writer and reader (port of pm_xlsx.py). Excel need not be installed.</summary>
    public static class PmXlsx
    {
        private const string Content = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
            "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
            "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
            "</Types>";

        private const string Rels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>";

        private const string Workbook = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            "<sheets><sheet name=\"Parameters\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>";

        private const string WorkbookRels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
            "</Relationships>";

        private const string Styles = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
            "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
            "<font><b/><color rgb=\"FFFFFFFF\"/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
            "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill>" +
            "<fill><patternFill patternType=\"gray125\"/></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF3C4454\"/></patternFill></fill></fills>" +
            "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
            "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/></cellXfs>" +
            "</styleSheet>";

        public static string Escape(string text)
        {
            return (text ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        public static string Unescape(string text)
        {
            return text.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&apos;", "'").Replace("&amp;", "&");
        }

        public static string ColumnName(int index)
        {
            string name = "";
            index += 1;
            while (index > 0)
            {
                int rest = (index - 1) % 26;
                index = (index - 1) / 26;
                name = (char)(65 + rest) + name;
            }
            return name;
        }

        public static int ColumnIndex(string reference)
        {
            int total = 0;
            foreach (char ch in Regex.Match(reference, "[A-Z]+").Value) total = total * 26 + ch - 64;
            return total - 1;
        }

        public static string SheetXml(IList<List<string>> rows)
        {
            int width = rows.Count == 0 ? 1 : Math.Max(1, rows.Max(r => r.Count));
            var output = new StringBuilder();
            output.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                          "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
                          "<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" " +
                          "activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>" +
                          "<cols><col min=\"1\" max=\"" + width + "\" width=\"30\" customWidth=\"1\"/></cols><sheetData>");
            for (int r = 0; r < rows.Count; r++)
            {
                output.Append("<row r=\"" + (r + 1) + "\">");
                string style = r == 0 ? " s=\"1\"" : "";
                for (int c = 0; c < rows[r].Count; c++)
                    output.Append("<c r=\"" + ColumnName(c) + (r + 1) + "\"" + style + " t=\"inlineStr\"><is><t xml:space=\"preserve\">" +
                                  Escape(rows[r][c]) + "</t></is></c>");
                output.Append("</row>");
            }
            output.Append("</sheetData><autoFilter ref=\"A1:" + ColumnName(width - 1) + Math.Max(1, rows.Count) + "\"/></worksheet>");
            return output.ToString();
        }

        public static Dictionary<string, string> BuildParts(IList<List<string>> rows)
        {
            return new Dictionary<string, string>
            {
                { "[Content_Types].xml", Content }, { "_rels/.rels", Rels }, { "xl/workbook.xml", Workbook },
                { "xl/_rels/workbook.xml.rels", WorkbookRels }, { "xl/styles.xml", Styles }, { "xl/worksheets/sheet1.xml", SheetXml(rows) },
            };
        }

        private static readonly Regex SiRe = new Regex("<si>(.*?)</si>|<si/>", RegexOptions.Singleline);
        private static readonly Regex TRe = new Regex("<t[^>]*>(.*?)</t>", RegexOptions.Singleline);
        private static readonly Regex RowRe = new Regex("<row\\b[^>]*?(?:/>|>(.*?)</row>)", RegexOptions.Singleline);
        private static readonly Regex CellRe = new Regex("<c\\b([^>]*?)(?:/>|>(.*?)</c>)", RegexOptions.Singleline);
        private static readonly Regex RefRe = new Regex("r=\"([A-Z]+)\\d+\"");
        private static readonly Regex KindRe = new Regex("t=\"(\\w+)\"");
        private static readonly Regex VRe = new Regex("<v>(.*?)</v>", RegexOptions.Singleline);

        private static string JoinT(string xml)
        {
            return string.Concat(TRe.Matches(xml).Cast<Match>().Select(m => m.Groups[1].Value));
        }

        public static List<string> ReadSharedStrings(string xml)
        {
            var output = new List<string>();
            foreach (Match m in SiRe.Matches(xml ?? "")) output.Add(Unescape(JoinT(m.Groups[1].Value)));
            return output;
        }

        /// <summary>Rows of the first sheet, from this tool's inline text or Excel's shared strings.</summary>
        public static List<List<string>> RowsFromParts(Dictionary<string, string> parts)
        {
            string sharedXml, sheet;
            parts.TryGetValue("xl/sharedStrings.xml", out sharedXml);
            List<string> shared = ReadSharedStrings(sharedXml);
            if (!parts.TryGetValue("xl/worksheets/sheet1.xml", out sheet)) sheet = "";
            var rows = new List<List<string>>();
            foreach (Match rowMatch in RowRe.Matches(sheet))
            {
                string body = rowMatch.Groups[1].Value;
                var cells = new Dictionary<int, string>();
                foreach (Match cell in CellRe.Matches(body))
                {
                    string attrs = cell.Groups[1].Value, inner = cell.Groups[2].Value;
                    Match reference = RefRe.Match(attrs);
                    if (!reference.Success) continue;
                    Match kindMatch = KindRe.Match(attrs);
                    string kind = kindMatch.Success ? kindMatch.Groups[1].Value : "n";
                    string value;
                    if (kind == "inlineStr")
                    {
                        value = Unescape(JoinT(inner));
                    }
                    else
                    {
                        Match found = VRe.Match(inner);
                        string raw = found.Success ? found.Groups[1].Value : "";
                        value = kind == "s" && raw.Length > 0 ? shared[int.Parse(raw)] : Unescape(raw);
                    }
                    cells[ColumnIndex(reference.Groups[1].Value)] = value;
                }
                var row = new List<string>();
                if (cells.Count > 0)
                {
                    int max = cells.Keys.Max();
                    for (int i = 0; i <= max; i++)
                    {
                        string v;
                        row.Add(cells.TryGetValue(i, out v) ? v : "");
                    }
                }
                rows.Add(row);
            }
            return rows;
        }

        public static void WriteFile(string path, IList<List<string>> rows)
        {
            if (File.Exists(path)) File.Delete(path);
            using (var stream = new FileStream(path, FileMode.Create))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                Dictionary<string, string> parts = BuildParts(rows);
                foreach (string name in parts.Keys.OrderBy(k => k, StringComparer.Ordinal))
                {
                    using (var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false)))
                        writer.Write(parts[name]);
                }
            }
        }

        public static List<List<string>> ReadFile(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var parts = new Dictionary<string, string>();
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (!entry.FullName.EndsWith(".xml", StringComparison.Ordinal)) continue;
                    using (var reader = new StreamReader(entry.Open())) parts[entry.FullName] = reader.ReadToEnd();
                }
                return RowsFromParts(parts);
            }
        }
    }
}
