using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace RevoBIM.Tools.MepSystemManager
{
    /// <summary>The Excel export, built as Office Open XML text (port of msm_xlsx.py) and zipped to disk (write_xlsx in msm_ui).</summary>
    public static class MsmXlsx
    {
        public const int SDefault = 0, SHead = 1, SText = 2, SInt = 3, SDec = 4, SFText = 5, SFInt = 6, SFDec = 7, SFCheck = 8, STText = 9, STInt = 10, STDec = 11;

        private static readonly Regex BadSheet = new Regex("[\\[\\]:*?/\\\\]");
        private static readonly Regex BadXml = new Regex("[\\x00-\\x08\\x0b\\x0c\\x0e-\\x1f]");

        public static string ColLetter(int number)
        {
            string output = "";
            while (number > 0)
            {
                int rest = (number - 1) % 26;
                number = (number - 1) / 26;
                output = "ABCDEFGHIJKLMNOPQRSTUVWXYZ"[rest] + output;
            }
            return output;
        }

        public static string Esc(object value)
        {
            string text = BadXml.Replace(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "", "");
            return text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        public static List<string> SheetNames(IEnumerable<string> names)
        {
            var output = new List<string>();
            var seen = new HashSet<string>();
            foreach (string name in names)
            {
                string b = BadSheet.Replace(name ?? "", " ").Trim().Trim('\'');
                if (b.Length == 0) b = "Sheet";
                string candidate = b.Length > 31 ? b.Substring(0, 31) : b;
                int number = 2;
                while (seen.Contains(candidate.ToLowerInvariant()))
                {
                    string suffix = " (" + number + ")";
                    candidate = (b.Length > 31 - suffix.Length ? b.Substring(0, 31 - suffix.Length) : b) + suffix;
                    number++;
                }
                seen.Add(candidate.ToLowerInvariant());
                output.Add(candidate);
            }
            return output;
        }

        public sealed class Sheet
        {
            public string Name;
            public List<KeyValuePair<string, double>> Columns;
            public List<List<KeyValuePair<object, int>>> Rows;
            public bool Freeze = true;
            public bool Autofilter = true;
        }

        private static string Cell(string reference, object value, int style)
        {
            if (value == null || (value is string && (string)value == ""))
                return "<c r=\"" + reference + "\" s=\"" + style + "\"/>";
            if (value is bool) value = (bool)value ? "Yes" : "No";
            if (value is int || value is long)
                return "<c r=\"" + reference + "\" s=\"" + style + "\"><v>" + Convert.ToString(value, CultureInfo.InvariantCulture) + "</v></c>";
            if (value is double)
            {
                double d = (double)value;
                if (double.IsNaN(d)) return "<c r=\"" + reference + "\" s=\"" + style + "\"/>";
                return "<c r=\"" + reference + "\" s=\"" + style + "\"><v>" + d.ToString("R", CultureInfo.InvariantCulture) + "</v></c>";
            }
            return "<c r=\"" + reference + "\" s=\"" + style + "\" t=\"inlineStr\"><is><t xml:space=\"preserve\">" + Esc(value) + "</t></is></c>";
        }

        public static string SheetXml(Sheet sheet, bool selected)
        {
            int width = Math.Max(1, sheet.Columns.Count);
            int height = 1 + sheet.Rows.Count;
            string last = ColLetter(width) + height;
            var parts = new StringBuilder();
            parts.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            parts.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
                         "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
            parts.Append("<sheetPr><pageSetUpPr fitToPage=\"1\"/></sheetPr>");
            parts.Append("<dimension ref=\"A1:" + last + "\"/>");
            string view = "<sheetView workbookViewId=\"0\"" + (selected ? " tabSelected=\"1\"" : "") + ">";
            if (sheet.Freeze && sheet.Rows.Count > 0)
                view += "<pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/>" +
                        "<selection pane=\"bottomLeft\" activeCell=\"A2\" sqref=\"A2\"/>";
            view += "</sheetView>";
            parts.Append("<sheetViews>" + view + "</sheetViews>");
            parts.Append("<sheetFormatPr defaultRowHeight=\"15\"/>");
            if (sheet.Columns.Count > 0)
            {
                parts.Append("<cols>");
                for (int i = 0; i < sheet.Columns.Count; i++)
                    parts.Append("<col min=\"" + (i + 1) + "\" max=\"" + (i + 1) + "\" width=\"" +
                                 sheet.Columns[i].Value.ToString(CultureInfo.InvariantCulture) + "\" customWidth=\"1\"/>");
                parts.Append("</cols>");
            }
            parts.Append("<sheetData><row r=\"1\">");
            for (int i = 0; i < sheet.Columns.Count; i++) parts.Append(Cell(ColLetter(i + 1) + "1", sheet.Columns[i].Key, SHead));
            parts.Append("</row>");
            for (int r = 0; r < sheet.Rows.Count; r++)
            {
                int number = r + 2;
                parts.Append("<row r=\"" + number + "\">");
                for (int i = 0; i < sheet.Rows[r].Count; i++)
                    parts.Append(Cell(ColLetter(i + 1) + number, sheet.Rows[r][i].Key, sheet.Rows[r][i].Value));
                parts.Append("</row>");
            }
            parts.Append("</sheetData>");
            if (sheet.Autofilter && sheet.Rows.Count > 0) parts.Append("<autoFilter ref=\"A1:" + last + "\"/>");
            parts.Append("<pageMargins left=\"0.5\" right=\"0.5\" top=\"0.6\" bottom=\"0.6\" header=\"0.3\" footer=\"0.3\"/>");
            parts.Append("<pageSetup paperSize=\"9\" orientation=\"landscape\" fitToWidth=\"1\" fitToHeight=\"0\"/>");
            parts.Append("</worksheet>");
            return parts.ToString();
        }

        private const string Styles =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
            "<numFmts count=\"1\"><numFmt numFmtId=\"164\" formatCode=\"0.0\"/></numFmts>" +
            "<fonts count=\"4\">" +
            "<font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
            "<font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font>" +
            "<font><b/><sz val=\"11\"/><color rgb=\"FFC0392B\"/><name val=\"Calibri\"/></font>" +
            "<font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
            "</fonts>" +
            "<fills count=\"5\">" +
            "<fill><patternFill patternType=\"none\"/></fill>" +
            "<fill><patternFill patternType=\"gray125\"/></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1B72BE\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFFBE4E2\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFE8EEF4\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
            "</fills>" +
            "<borders count=\"2\">" +
            "<border><left/><right/><top/><bottom/><diagonal/></border>" +
            "<border><left style=\"thin\"><color rgb=\"FFD0D0D0\"/></left><right style=\"thin\"><color rgb=\"FFD0D0D0\"/></right>" +
            "<top style=\"thin\"><color rgb=\"FFD0D0D0\"/></top><bottom style=\"thin\"><color rgb=\"FFD0D0D0\"/></bottom><diagonal/></border>" +
            "</borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"12\">" +
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
            "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyBorder=\"1\"/>" +
            "<xf numFmtId=\"1\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyBorder=\"1\"/>" +
            "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"0\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyBorder=\"1\"/>" +
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"3\" borderId=\"1\" xfId=\"0\" applyFill=\"1\" applyBorder=\"1\"/>" +
            "<xf numFmtId=\"1\" fontId=\"0\" fillId=\"3\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
            "<xf numFmtId=\"164\" fontId=\"0\" fillId=\"3\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
            "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"3\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
            "<xf numFmtId=\"0\" fontId=\"3\" fillId=\"4\" borderId=\"1\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
            "<xf numFmtId=\"1\" fontId=\"3\" fillId=\"4\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
            "<xf numFmtId=\"164\" fontId=\"3\" fillId=\"4\" borderId=\"1\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\"/>" +
            "</cellXfs>" +
            "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
            "</styleSheet>";

        public static List<KeyValuePair<string, string>> BuildParts(IList<Sheet> sheets)
        {
            List<string> names = SheetNames(sheets.Select(s => s.Name));
            int count = sheets.Count;
            var content = new StringBuilder();
            content.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            content.Append("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
            content.Append("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
            content.Append("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
            content.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
            content.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
            for (int i = 0; i < count; i++)
                content.Append("<Override PartName=\"/xl/worksheets/sheet" + (i + 1) + ".xml\" ContentType=" +
                               "\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            content.Append("</Types>");
            string rootRels = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                              "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
                              "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/" +
                              "relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>";
            var book = new StringBuilder();
            book.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            book.Append("<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
                        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">");
            book.Append("<bookViews><workbookView activeTab=\"0\"/></bookViews><sheets>");
            for (int i = 0; i < names.Count; i++)
                book.Append("<sheet name=\"" + Esc(names[i]) + "\" sheetId=\"" + (i + 1) + "\" r:id=\"rId" + (i + 1) + "\"/>");
            book.Append("</sheets>");
            var defined = new StringBuilder();
            for (int i = 0; i < sheets.Count; i++)
            {
                Sheet sheet = sheets[i];
                if (!sheet.Autofilter || sheet.Rows.Count == 0) continue;
                defined.Append("<definedName name=\"_xlnm._FilterDatabase\" localSheetId=\"" + i + "\" hidden=\"1\">'" +
                               Esc(names[i]).Replace("'", "''") + "'!$A$1:$" + ColLetter(Math.Max(1, sheet.Columns.Count)) + "$" +
                               (1 + sheet.Rows.Count) + "</definedName>");
            }
            if (defined.Length > 0) book.Append("<definedNames>" + defined + "</definedNames>");
            book.Append("</workbook>");
            var rels = new StringBuilder();
            rels.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            rels.Append("<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">");
            for (int i = 0; i < count; i++)
                rels.Append("<Relationship Id=\"rId" + (i + 1) + "\" Type=\"http://schemas.openxmlformats.org/" +
                            "officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet" + (i + 1) + ".xml\"/>");
            rels.Append("<Relationship Id=\"rId" + (count + 1) + "\" Type=\"http://schemas.openxmlformats.org/" +
                        "officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>");
            rels.Append("</Relationships>");
            var parts = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("[Content_Types].xml", content.ToString()),
                new KeyValuePair<string, string>("_rels/.rels", rootRels),
                new KeyValuePair<string, string>("xl/workbook.xml", book.ToString()),
                new KeyValuePair<string, string>("xl/_rels/workbook.xml.rels", rels.ToString()),
                new KeyValuePair<string, string>("xl/styles.xml", Styles),
            };
            for (int i = 0; i < sheets.Count; i++)
                parts.Add(new KeyValuePair<string, string>("xl/worksheets/sheet" + (i + 1) + ".xml", SheetXml(sheets[i], i == 0)));
            return parts;
        }

        private static double? Num(string value)
        {
            double d;
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : (double?)null;
        }

        private static KeyValuePair<object, int> C(object value, int style)
        {
            return new KeyValuePair<object, int>(value, style);
        }

        /// <summary>[(service, rows as shown)] -> the rows sheet, then a summary per service with a total line.</summary>
        public static List<Sheet> SystemSheets(IList<KeyValuePair<string, List<MsmRow>>> groups, bool checks, string domain)
        {
            Dictionary<string, string> titles = MsmCore.FieldTitles(domain);
            var columns = new List<KeyValuePair<string, double>>
            {
                new KeyValuePair<string, double>("Service", 26), new KeyValuePair<string, double>(titles["system"], 22),
                new KeyValuePair<string, double>(titles["ptype"], 30), new KeyValuePair<string, double>(titles["size"], 11),
                new KeyValuePair<string, double>(titles["count"], 9), new KeyValuePair<string, double>(titles["length"], 11),
                new KeyValuePair<string, double>(titles["fittings"], 10),
            };
            if (checks) columns.Add(new KeyValuePair<string, double>(titles["check"], 52));
            var rows = new List<List<KeyValuePair<object, int>>>();
            foreach (var group in groups)
                foreach (MsmRow row in group.Value)
                {
                    bool flag = row.Flag && checks;
                    int text = flag ? SFText : SText, whole = flag ? SFInt : SInt, dec = flag ? SFDec : SDec;
                    double? size = Num(row.Size);
                    object sizeValue;
                    int sizeStyle;
                    if (size != null)
                    {
                        bool integral = size.Value == Math.Floor(size.Value) && !double.IsInfinity(size.Value);
                        sizeValue = integral ? (object)(long)size.Value : size.Value;
                        sizeStyle = integral ? whole : dec;
                    }
                    else
                    {
                        sizeValue = row.Size ?? "";
                        sizeStyle = text;
                    }
                    double? length = Num(row.Length);
                    var line = new List<KeyValuePair<object, int>>
                    {
                        C(group.Key, text), C(row.System ?? "", text), C(row.Ptype ?? "", text), C(sizeValue, sizeStyle), C(row.Count, whole),
                        C(length.HasValue ? (object)length.Value : null, dec), C(row.Fittings, whole),
                    };
                    if (checks) line.Add(C(row.Check ?? "", flag ? SFCheck : text));
                    rows.Add(line);
                }
            var detail = new Sheet { Name = MsmCore.Info(domain).Export, Columns = columns, Rows = rows };

            string plural = MsmCore.Info(domain).Plural;
            var summaryCols = new List<KeyValuePair<string, double>>
            {
                new KeyValuePair<string, double>("Service", 26), new KeyValuePair<string, double>("Rows", 8),
                new KeyValuePair<string, double>(char.ToUpperInvariant(plural[0]) + plural.Substring(1).ToLowerInvariant(), 11),
                new KeyValuePair<string, double>("Length (m)", 11), new KeyValuePair<string, double>(domain == "cont" ? "Runs" : "Systems", 9),
                new KeyValuePair<string, double>("Fittings", 10),
            };
            if (checks) summaryCols.Add(new KeyValuePair<string, double>("Rows needing a look", 20));
            List<MsmCore.ExportSummary> lines = MsmCore.ExportSummaryOf(groups);
            var summaryRows = new List<List<KeyValuePair<object, int>>>();
            foreach (MsmCore.ExportSummary line in lines)
            {
                int flagged = checks ? line.Flagged : 0;
                int text = flagged > 0 ? SFText : SText, whole = flagged > 0 ? SFInt : SInt, dec = flagged > 0 ? SFDec : SDec;
                var cells = new List<KeyValuePair<object, int>>
                {
                    C(line.Service, text), C(line.Rows, whole), C(line.Pipes, whole), C(line.LengthM, dec), C(line.Systems, whole), C(line.Fittings, whole),
                };
                if (checks) cells.Add(C(flagged, whole));
                summaryRows.Add(cells);
            }
            if (lines.Count > 0)
            {
                var all = groups.SelectMany(g => g.Value).ToList();
                MsmCore.ExportSummary total = MsmCore.ExportSummaryOf(new[] { new KeyValuePair<string, List<MsmRow>>("Total", all) })[0];
                var cells = new List<KeyValuePair<object, int>>
                {
                    C("Total", STText), C(total.Rows, STInt), C(total.Pipes, STInt), C(total.LengthM, STDec), C(total.Systems, STInt), C(total.Fittings, STInt),
                };
                if (checks) cells.Add(C(total.Flagged, STInt));
                summaryRows.Add(cells);
            }
            var summary = new Sheet { Name = "Summary", Columns = summaryCols, Rows = summaryRows, Autofilter = false };
            return new List<Sheet> { detail, summary };
        }

        /// <summary>Zip the parts to path, UTF-8 without a BOM. A file open in Excel throws here and the caller says so.</summary>
        public static void Write(string path, IList<KeyValuePair<string, string>> parts)
        {
            using (var stream = new FileStream(path, FileMode.Create))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var part in parts)
                {
                    ZipArchiveEntry entry = archive.CreateEntry(part.Key, CompressionLevel.Optimal);
                    using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false))) writer.Write(part.Value);
                }
            }
        }
    }
}
