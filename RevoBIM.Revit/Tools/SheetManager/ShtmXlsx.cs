using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace RevoBIM.Tools.SheetManager
{
    /// <summary>
    /// A minimal .xlsx writer and reader (port of shtm_xlsx.py): Office Open XML straight into a zip - no Excel needed - and back as
    /// plain rows of text from whatever Excel saves (shared strings, inline strings, numbers).
    /// </summary>
    public static class ShtmXlsx
    {
        private const string NsMain = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string NsRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string NsPkg = "http://schemas.openxmlformats.org/package/2006/relationships";

        /// <summary>rows: lists of text, header first.</summary>
        public static string Write(string path, IList<List<string>> rows, string sheetName = "Sheets")
        {
            if (File.Exists(path)) File.Delete(path);
            using (FileStream stream = File.Open(path, FileMode.Create))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                Put(archive, "[Content_Types].xml", ContentTypes());
                Put(archive, "_rels/.rels", RootRels());
                Put(archive, "xl/workbook.xml", Workbook(sheetName));
                Put(archive, "xl/_rels/workbook.xml.rels", WorkbookRels());
                Put(archive, "xl/styles.xml", Styles());
                Put(archive, "xl/worksheets/sheet1.xml", Sheet(rows));
            }
            return path;
        }

        private static void Put(ZipArchive archive, string name, string text)
        {
            ZipArchiveEntry entry = archive.CreateEntry(name);
            using (Stream output = entry.Open())
            {
                byte[] data = new UTF8Encoding(false).GetBytes(text);
                output.Write(data, 0, data.Length);
            }
        }

        private static string Esc(string text)
        {
            return (text ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        /// <summary>0 -> A, 25 -> Z, 26 -> AA.</summary>
        public static string ColumnLetter(int index)
        {
            string letters = "";
            index += 1;
            while (index > 0)
            {
                int remainder = (index - 1) % 26;
                index = (index - 1) / 26;
                letters = (char)(65 + remainder) + letters;
            }
            return letters;
        }

        private static string Sheet(IList<List<string>> rows)
        {
            int width = rows.Count > 0 ? rows.Max(r => r.Count) : 1;
            var parts = new StringBuilder();
            parts.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            parts.Append("<worksheet xmlns=\"" + NsMain + "\" xmlns:r=\"" + NsRel + "\">");
            parts.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/>" +
                         "</sheetView></sheetViews>");
            parts.Append("<cols>");
            for (int index = 0; index < width; index++)
            {
                int longest = 8;
                foreach (List<string> row in rows.Take(200))
                    if (index < row.Count) longest = Math.Max(longest, (row[index] ?? "").Length);
                parts.Append("<col min=\"" + (index + 1) + "\" max=\"" + (index + 1) + "\" width=\"" + Math.Min(60, longest + 2) + "\" customWidth=\"1\"/>");
            }
            parts.Append("</cols><sheetData>");
            for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
            {
                parts.Append("<row r=\"" + (rowIndex + 1) + "\">");
                string style = rowIndex == 0 ? " s=\"1\"" : "";
                List<string> row = rows[rowIndex];
                for (int colIndex = 0; colIndex < row.Count; colIndex++)
                {
                    string reference = ColumnLetter(colIndex) + (rowIndex + 1);
                    parts.Append("<c r=\"" + reference + "\" t=\"inlineStr\"" + style + "><is><t xml:space=\"preserve\">" + Esc(row[colIndex]) + "</t></is></c>");
                }
                parts.Append("</row>");
            }
            parts.Append("</sheetData>");
            if (rows.Count > 0) parts.Append("<autoFilter ref=\"A1:" + ColumnLetter(width - 1) + rows.Count + "\"/>");
            parts.Append("</worksheet>");
            return parts.ToString();
        }

        private static string ContentTypes()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
                   "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
                   "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
                   "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                   "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
                   "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
                   "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
                   "</Types>";
        }

        private static string RootRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"" + NsPkg + "\">" +
                   "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
                   "</Relationships>";
        }

        private static string Workbook(string sheetName)
        {
            string name = sheetName.Length > 31 ? sheetName.Substring(0, 31) : sheetName;
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"" + NsMain + "\" xmlns:r=\"" + NsRel + "\">" +
                   "<sheets><sheet name=\"" + Esc(name) + "\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>";
        }

        private static string WorkbookRels()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"" + NsPkg + "\">" +
                   "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
                   "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
                   "</Relationships>";
        }

        private static string Styles()
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"" + NsMain + "\">" +
                   "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
                   "<fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills>" +
                   "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
                   "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                   "<cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
                   "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/></cellXfs></styleSheet>";
        }

        // ====================== reading ======================

        /// <summary>The first worksheet as rows of text; blank cells come back empty so a row is as wide as its widest cell.</summary>
        public static List<List<string>> Read(string path)
        {
            using (FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                List<string> shared = SharedStrings(archive);
                string text = EntryText(archive, FirstSheetTarget(archive));
                if (text == null) return new List<List<string>>();
                return ParseSheet(text, shared);
            }
        }

        private static string EntryText(ZipArchive archive, string name)
        {
            ZipArchiveEntry entry = archive.GetEntry(name);
            if (entry == null) return null;
            using (Stream stream = entry.Open())
            using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
        }

        private static XmlNamespaceManager Manager(XmlDocument document)
        {
            var manager = new XmlNamespaceManager(document.NameTable);
            manager.AddNamespace("m", NsMain);
            manager.AddNamespace("r", NsRel);
            manager.AddNamespace("p", NsPkg);
            return manager;
        }

        private static List<string> SharedStrings(ZipArchive archive)
        {
            var output = new List<string>();
            string text = EntryText(archive, "xl/sharedStrings.xml");
            if (string.IsNullOrEmpty(text)) return output;
            var document = new XmlDocument();
            document.LoadXml(text);
            XmlNamespaceManager manager = Manager(document);
            foreach (XmlNode item in document.SelectNodes("//m:sst/m:si", manager))
            {
                var pieces = new StringBuilder();
                foreach (XmlNode node in item.SelectNodes(".//m:t", manager)) pieces.Append(node.InnerText ?? "");
                output.Add(pieces.ToString());
            }
            return output;
        }

        private static string FirstSheetTarget(ZipArchive archive)
        {
            try
            {
                var workbook = new XmlDocument();
                workbook.LoadXml(EntryText(archive, "xl/workbook.xml") ?? "");
                var sheet = (XmlElement)workbook.SelectSingleNode("//m:sheets/m:sheet", Manager(workbook));
                string relId = sheet.GetAttribute("id", NsRel);
                var rels = new XmlDocument();
                rels.LoadXml(EntryText(archive, "xl/_rels/workbook.xml.rels") ?? "");
                foreach (XmlElement rel in rels.SelectNodes("//p:Relationship", Manager(rels)))
                {
                    if (rel.GetAttribute("Id") != relId) continue;
                    string target = rel.GetAttribute("Target");
                    return target.StartsWith("/", StringComparison.Ordinal) ? target.Substring(1) : "xl/" + target;
                }
            }
            catch (Exception)
            {
            }
            return "xl/worksheets/sheet1.xml";
        }

        /// <summary>'C7' -> 2.</summary>
        public static int ColumnIndex(string reference)
        {
            Match letters = Regex.Match(reference ?? "", "^[A-Z]+");
            if (!letters.Success) return 0;
            int index = 0;
            foreach (char c in letters.Value) index = index * 26 + (c - 64);
            return index - 1;
        }

        private static List<List<string>> ParseSheet(string text, List<string> shared)
        {
            var document = new XmlDocument();
            document.LoadXml(text);
            XmlNamespaceManager manager = Manager(document);
            var rows = new List<List<string>>();
            foreach (XmlNode row in document.SelectNodes("//m:sheetData/m:row", manager))
            {
                var cells = new List<string>();
                foreach (XmlElement cell in row.SelectNodes("m:c", manager))
                {
                    int index = ColumnIndex(cell.GetAttribute("r"));
                    while (cells.Count <= index) cells.Add("");
                    cells[index] = CellText(cell, manager, shared);
                }
                rows.Add(cells);
            }
            return rows;
        }

        private static string CellText(XmlElement cell, XmlNamespaceManager manager, List<string> shared)
        {
            string kind = cell.GetAttribute("t") ?? "";
            if (kind == "inlineStr")
            {
                var pieces = new StringBuilder();
                foreach (XmlNode node in cell.SelectNodes(".//m:t", manager)) pieces.Append(node.InnerText ?? "");
                return pieces.ToString();
            }
            XmlNode value = cell.SelectSingleNode("m:v", manager);
            if (value == null) return "";
            string raw = value.InnerText ?? "";
            if (kind == "s")
            {
                int at;
                return int.TryParse(raw, out at) && at >= 0 && at < shared.Count ? shared[at] : "";
            }
            if (kind == "b") return raw.Trim() == "1" ? "TRUE" : "FALSE";
            // a number Excel stored as 2100.0 is the drawing number 2100
            if (Regex.IsMatch(raw, @"^-?\d+\.0+$")) return raw.Split('.')[0];
            return raw;
        }
    }
}
