using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace RevoBIM.Tools.TableGen
{
    /// <summary>A problem the user can fix (a missing file, sheet or range): shown as it is, with no stack trace.</summary>
    public sealed class TgException : Exception
    {
        public TgException(string message) : base(message)
        {
        }
    }

    /// <summary>A cell range, zero-based and inclusive. A whole-column or whole-row reference runs to the sheet's edge.</summary>
    public struct TgRef
    {
        public const int MaxRow = 1048575, MaxCol = 16383;
        public int R1, C1, R2, C2;

        public TgRef(int r1, int c1, int r2, int c2)
        {
            R1 = Math.Min(r1, r2);
            R2 = Math.Max(r1, r2);
            C1 = Math.Min(c1, c2);
            C2 = Math.Max(c1, c2);
        }

        public int Rows { get { return R2 - R1 + 1; } }
        public int Cols { get { return C2 - C1 + 1; } }

        public static string ColName(int index)
        {
            string name = "";
            int n = index + 1;
            while (n > 0)
            {
                int rem = (n - 1) % 26;
                name = (char)('A' + rem) + name;
                n = (n - 1) / 26;
            }
            return name;
        }

        public static int ColIndex(string letters)
        {
            int n = 0;
            foreach (char ch in letters.ToUpperInvariant())
            {
                if (ch < 'A' || ch > 'Z') return -1;
                n = n * 26 + (ch - 'A' + 1);
            }
            return n - 1;
        }

        public override string ToString()
        {
            if (R1 == 0 && R2 >= MaxRow) return ColName(C1) + ":" + ColName(C2);
            if (C1 == 0 && C2 >= MaxCol) return (R1 + 1).ToString(CultureInfo.InvariantCulture) + ":" + (R2 + 1).ToString(CultureInfo.InvariantCulture);
            string a = ColName(C1) + (R1 + 1).ToString(CultureInfo.InvariantCulture);
            string b = ColName(C2) + (R2 + 1).ToString(CultureInfo.InvariantCulture);
            return a == b ? a : a + ":" + b;
        }

        /// <summary>"B2:F20", "$B$2:$F$20", "B2", "A:C" or "3:9".</summary>
        public static bool TryParse(string text, out TgRef result)
        {
            result = new TgRef();
            string t = (text ?? "").Replace("$", "").Replace(" ", "").ToUpperInvariant();
            if (t.Length == 0) return false;
            string[] parts = t.Split(':');
            if (parts.Length > 2) return false;
            int r1, c1, r2, c2;
            if (!Corner(parts[0], false, out r1, out c1)) return false;
            if (!Corner(parts.Length == 2 ? parts[1] : parts[0], true, out r2, out c2)) return false;
            if (parts.Length == 1 && (r1 != r2 || c1 != c2)) return false;   // "A" or "5" alone is not a range
            result = new TgRef(r1, c1, r2, c2);
            return true;
        }

        private static bool Corner(string part, bool far, out int row, out int col)
        {
            row = col = 0;
            int i = 0;
            while (i < part.Length && part[i] >= 'A' && part[i] <= 'Z') i++;
            string letters = part.Substring(0, i), digits = part.Substring(i);
            if (letters.Length == 0 && digits.Length == 0) return false;
            if (letters.Length > 3 || digits.Length > 7) return false;
            foreach (char ch in digits)
                if (ch < '0' || ch > '9') return false;
            col = letters.Length == 0 ? (far ? MaxCol : 0) : ColIndex(letters);
            row = digits.Length == 0 ? (far ? MaxRow : 0) : int.Parse(digits, CultureInfo.InvariantCulture) - 1;
            return col >= 0 && col <= MaxCol && row >= 0 && row <= MaxRow;
        }

        public bool Intersects(TgRef o)
        {
            return R1 <= o.R2 && R2 >= o.R1 && C1 <= o.C2 && C2 >= o.C1;
        }

        public TgRef Clip(TgRef b)
        {
            return new TgRef(Math.Max(R1, b.R1), Math.Max(C1, b.C1), Math.Min(R2, b.R2), Math.Min(C2, b.C2));
        }
    }

    public sealed class TgSheetInfo
    {
        public string Name = "";
        public string Part = "";
        public bool Hidden;
    }

    /// <summary>Something in the workbook that names a range: a defined name, an Excel table or a print area.</summary>
    public sealed class TgRange
    {
        public const string Used = "used", Print = "print", Name = "name", Table = "table", Custom = "custom";

        public string Kind = Name;
        public string Title = "";
        public string Sheet = "";
        public TgRef Ref;
    }

    /// <summary>A cell format as Revit needs it: font, colours, alignment and the four borders.</summary>
    public sealed class TgXf
    {
        public string Font = "Arial";
        public double SizePt = 11;
        public bool Bold, Italic, Underline, Wrap;
        public string Color = "#000000";
        /// <summary>Fill colour, or null for no fill.</summary>
        public string Fill;
        /// <summary>left, center, right or "" (general: text left, numbers right).</summary>
        public string HAlign = "";
        /// <summary>top, center or bottom (Excel's default).</summary>
        public string VAlign = "bottom";
        /// <summary>Left, top, right, bottom: 0 none, 1 thin, 2 medium, 3 thick.</summary>
        public int[] BorderW = new int[4];
        public string[] BorderC = { "#000000", "#000000", "#000000", "#000000" };
        public int NumFmtId;
        public string Format;

        public bool Decorated
        {
            get { return Fill != null || BorderW[0] + BorderW[1] + BorderW[2] + BorderW[3] > 0; }
        }

        public string Signature()
        {
            return Font + "|" + SizePt.ToString("0.##", CultureInfo.InvariantCulture) + "|" + (Bold ? "b" : "") + (Italic ? "i" : "") +
                   (Underline ? "u" : "") + (Wrap ? "w" : "") + "|" + Color + "|" + (Fill ?? "-") + "|" + HAlign + "|" + VAlign + "|" +
                   string.Join(",", BorderW) + "|" + string.Join(",", BorderC);
        }
    }

    public struct TgRawCell
    {
        public int Col;
        public int Style;
        public string Text;
        public bool Number;
        /// <summary>Excel's value-metadata index (1-based): a "Place in Cell" picture when it points at a rich value.</summary>
        public int Vm;
    }

    /// <summary>A picture on a worksheet, where Excel anchors it: a cell (zero-based) and an offset into it, and its size.</summary>
    public sealed class TgPicture
    {
        public int Row, Col;
        /// <summary>The cell its bottom right corner is in, or -1 when Excel did not say (one-cell anchors).</summary>
        public int ToRow = -1, ToCol = -1;
        public double XOffMm, YOffMm, WMm, HMm;
        /// <summary>Excel's "Place in Cell": the picture fills its cell, keeping its proportions.</summary>
        public bool InCell;
        public byte[] Bytes;
        /// <summary>The file type as stored in the workbook, lower case with the dot (".png").</summary>
        public string Ext = "";
        public string Name = "";
        public string Hash = "";
    }

    /// <summary>A picture inside the range to draw, in millimetres from the range's top left corner (at 100%).</summary>
    public sealed class TgImage
    {
        /// <summary>The table cell its top left corner is in, and how many rows and columns it covers.</summary>
        public int R, C, SpanR = 1, SpanC = 1;
        public double XMm, YMm, WMm, HMm;
        public bool InCell;
        public byte[] Bytes;
        public string Ext = "";
        public string Name = "";
        public string Hash = "";
    }

    public sealed class TgColSpec
    {
        public int Min, Max, Style = -1;
        public double Px;
        public bool Hidden;
    }

    /// <summary>One worksheet as read: its cells (formatted as Excel shows them), sizes, hidden rows and columns, merges.</summary>
    public sealed class TgSheet
    {
        public string Name = "";
        public readonly Dictionary<int, List<TgRawCell>> Rows = new Dictionary<int, List<TgRawCell>>();
        public readonly Dictionary<int, double> RowPt = new Dictionary<int, double>();
        public readonly Dictionary<int, int> RowStyle = new Dictionary<int, int>();
        public readonly HashSet<int> HiddenRows = new HashSet<int>();
        public readonly List<TgColSpec> ColSpecs = new List<TgColSpec>();
        public readonly List<TgRef> Merges = new List<TgRef>();
        public readonly List<TgPicture> Pictures = new List<TgPicture>();
        /// <summary>Pictures that are in the workbook but could not be read (a linked file, a missing part).</summary>
        public readonly List<string> PictureNotes = new List<string>();
        public double DefaultRowPt = 15, DefaultColPx = 64;
        public List<TgXf> Styles = new List<TgXf>();
        /// <summary>The cells holding a value, a fill or a border; null on an empty sheet.</summary>
        public TgRef? Used;

        public TgColSpec Col(int c)
        {
            foreach (TgColSpec s in ColSpecs)
                if (c >= s.Min && c <= s.Max) return s;
            return null;
        }

        public TgXf Xf(int style)
        {
            if (style >= 0 && style < Styles.Count) return Styles[style];
            return Styles.Count > 0 ? Styles[0] : new TgXf();
        }

        public bool Find(int row, int col, out TgRawCell cell)
        {
            cell = new TgRawCell();
            List<TgRawCell> list;
            if (!Rows.TryGetValue(row, out list)) return false;
            foreach (TgRawCell c in list)
                if (c.Col == col)
                {
                    cell = c;
                    return true;
                }
            return false;
        }
    }

    public sealed class TgCell
    {
        public string Text = "";
        public TgXf Xf;
        public bool Number;
        public int SpanR = 1, SpanC = 1;
        /// <summary>Inside a merged block but not its top left cell.</summary>
        public bool Covered;
        /// <summary>Row and column of the merged block's top left cell (its own when not merged).</summary>
        public int OwnerR, OwnerC;

        public string HAlign
        {
            get { return Xf.HAlign.Length > 0 ? Xf.HAlign : (Number ? "right" : "left"); }
        }
    }

    /// <summary>The range to draw: visible rows and columns only, sizes in millimetres as Excel prints them at 100%.</summary>
    public sealed class TgTable
    {
        public const int MaxCells = 20000;

        public string Sheet = "";
        public TgRef Ref;
        public int Rows, Cols;
        public TgCell[,] Cells;
        public double[] ColMm, RowMm;
        public string Hash = "";
        public readonly List<TgImage> Images = new List<TgImage>();
        public readonly List<string> ImageNotes = new List<string>();

        public double WidthMm { get { return ColMm.Sum(); } }
        public double HeightMm { get { return RowMm.Sum(); } }
    }

    /// <summary>
    /// Reads .xlsx / .xlsm workbooks straight from the file: no Excel, no COM, and it works while the workbook is open in
    /// Excel. Worksheets, defined names, Excel tables and print areas for picking a range; cell text formatted as Excel
    /// shows it (number, date and percentage formats), fonts, fills, borders, alignment, merged cells, column widths and
    /// row heights for drawing it. Formula cells give the value Excel last calculated. No Revit in this file.
    /// </summary>
    public sealed class TgBook
    {
        private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace Draw = "http://schemas.openxmlformats.org/drawingml/2006/main";

        public string Path = "";
        public DateTime ModifiedUtc;
        public readonly List<TgSheetInfo> Sheets = new List<TgSheetInfo>();
        public readonly List<TgRange> Ranges = new List<TgRange>();
        public bool Date1904;

        private byte[] bytes;
        private List<string> shared;
        private List<TgXf> styles;

        public static bool Supported(string path)
        {
            string ext = (System.IO.Path.GetExtension(path) ?? "").ToLowerInvariant();
            return ext == ".xlsx" || ext == ".xlsm" || ext == ".xltx" || ext == ".xltm";
        }

        public static TgBook Open(string path)
        {
            if (!File.Exists(path)) throw new TgException("The workbook was not found:\n" + path);
            if (!Supported(path))
                throw new TgException("Only .xlsx and .xlsm workbooks can be linked. Open this one in Excel and save it as .xlsx:\n" + path);
            var book = new TgBook { Path = path, ModifiedUtc = File.GetLastWriteTimeUtc(path) };
            try
            {
                // Excel holds an open workbook for reading by others, so share everything
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var ms = new MemoryStream())
                {
                    fs.CopyTo(ms);
                    book.bytes = ms.ToArray();
                }
            }
            catch (IOException err)
            {
                throw new TgException("The workbook could not be read (" + err.Message.Trim() + "):\n" + path);
            }
            catch (UnauthorizedAccessException)
            {
                throw new TgException("You do not have permission to read the workbook:\n" + path);
            }
            try
            {
                using (ZipArchive zip = book.Zip())
                    book.ReadWorkbook(zip);
            }
            catch (InvalidDataException)
            {
                throw new TgException("This file is not a readable Excel workbook (it may be password protected, or an old .xls renamed):\n" + path);
            }
            catch (XmlException err)
            {
                throw new TgException("The workbook is damaged (" + err.Message + "):\n" + path);
            }
            return book;
        }

        private ZipArchive Zip()
        {
            return new ZipArchive(new MemoryStream(bytes, false), ZipArchiveMode.Read);
        }

        private static ZipArchiveEntry Entry(ZipArchive zip, string name)
        {
            name = name.TrimStart('/');
            foreach (ZipArchiveEntry e in zip.Entries)
                if (string.Equals(e.FullName.Replace('\\', '/').TrimStart('/'), name, StringComparison.OrdinalIgnoreCase)) return e;
            return null;
        }

        private static XDocument Xml(ZipArchive zip, string name)
        {
            ZipArchiveEntry e = Entry(zip, name);
            if (e == null) return null;
            using (Stream s = e.Open()) return XDocument.Load(s);
        }

        /// <summary>A relationship target against the folder of the part that holds it.</summary>
        private static string Target(string folder, string target)
        {
            if (target.StartsWith("/", StringComparison.Ordinal)) return target.TrimStart('/');
            var stack = new List<string>(folder.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries));
            foreach (string piece in target.Split('/'))
            {
                if (piece == "..")
                {
                    if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
                }
                else if (piece != "." && piece.Length > 0) stack.Add(piece);
            }
            return string.Join("/", stack);
        }

        private static Dictionary<string, KeyValuePair<string, string>> Rels(ZipArchive zip, string part)
        {
            var map = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.Ordinal);
            int slash = part.LastIndexOf('/');
            string folder = slash < 0 ? "" : part.Substring(0, slash);
            string file = slash < 0 ? part : part.Substring(slash + 1);
            XDocument doc = Xml(zip, (folder.Length > 0 ? folder + "/" : "") + "_rels/" + file + ".rels");
            if (doc == null || doc.Root == null) return map;
            foreach (XElement r in doc.Root.Elements())
            {
                string id = (string)r.Attribute("Id"), target = (string)r.Attribute("Target"), type = (string)r.Attribute("Type") ?? "";
                if (id == null || target == null || (string)r.Attribute("TargetMode") == "External") continue;
                map[id] = new KeyValuePair<string, string>(type, Target(folder, target));
            }
            return map;
        }

        private void ReadWorkbook(ZipArchive zip)
        {
            XDocument wb = Xml(zip, "xl/workbook.xml");
            if (wb == null || wb.Root == null) throw new InvalidDataException("no workbook part");
            var rels = Rels(zip, "xl/workbook.xml");

            XElement pr = wb.Root.Element(Main + "workbookPr");
            Date1904 = pr != null && IsTrue((string)pr.Attribute("date1904"));

            XElement sheets = wb.Root.Element(Main + "sheets");
            if (sheets != null)
            {
                foreach (XElement s in sheets.Elements(Main + "sheet"))
                {
                    string rid = (string)s.Attribute(Rel + "id");
                    KeyValuePair<string, string> rel;
                    if (rid == null || !rels.TryGetValue(rid, out rel)) continue;
                    if (rel.Key.IndexOf("/worksheet", StringComparison.OrdinalIgnoreCase) < 0) continue;   // chart sheets have no cells
                    string state = (string)s.Attribute("state") ?? "";
                    Sheets.Add(new TgSheetInfo { Name = (string)s.Attribute("name") ?? "", Part = rel.Value, Hidden = state.Length > 0 && state != "visible" });
                }
            }

            // defined names and print areas
            XElement names = wb.Root.Element(Main + "definedNames");
            if (names != null)
            {
                foreach (XElement n in names.Elements(Main + "definedName"))
                {
                    string name = (string)n.Attribute("name") ?? "";
                    bool print = name == "_xlnm.Print_Area";
                    if (name.StartsWith("_xlnm.", StringComparison.Ordinal) && !print) continue;
                    if (!print && IsTrue((string)n.Attribute("hidden"))) continue;
                    string sheet;
                    TgRef r;
                    if (!ParseArea(n.Value, out sheet, out r)) continue;
                    if (sheet.Length == 0)
                    {
                        int local;
                        if (!int.TryParse((string)n.Attribute("localSheetId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out local)) continue;
                        if (local < 0 || local >= Sheets.Count) continue;
                        sheet = Sheets[local].Name;
                    }
                    if (!Sheets.Any(s => string.Equals(s.Name, sheet, StringComparison.OrdinalIgnoreCase))) continue;
                    Ranges.Add(new TgRange { Kind = print ? TgRange.Print : TgRange.Name, Title = print ? "Print area" : name, Sheet = sheet, Ref = r });
                }
            }

            // Excel tables (Insert > Table): they grow with the data, so they are the best thing to link to
            foreach (TgSheetInfo s in Sheets)
            {
                foreach (var rel in Rels(zip, s.Part).Values)
                {
                    if (rel.Key.IndexOf("/table", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    XDocument t = Xml(zip, rel.Value);
                    if (t == null || t.Root == null) continue;
                    TgRef r;
                    if (!TgRef.TryParse((string)t.Root.Attribute("ref"), out r)) continue;
                    string name = (string)t.Root.Attribute("displayName") ?? (string)t.Root.Attribute("name") ?? "Table";
                    Ranges.Add(new TgRange { Kind = TgRange.Table, Title = name, Sheet = s.Name, Ref = r });
                }
            }
        }

        private static bool IsTrue(string v)
        {
            return v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>"Sheet1!$B$2:$F$20" or "'My Sheet'!$A:$C"; the first area of a multi-area name. Formulas are refused.</summary>
        private static bool ParseArea(string text, out string sheet, out TgRef r)
        {
            sheet = "";
            r = new TgRef();
            text = (text ?? "").Trim();
            if (text.Length == 0) return false;
            // first area only: split on a comma outside quotes
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\'') quoted = !quoted;
                else if (text[i] == ',' && !quoted)
                {
                    text = text.Substring(0, i);
                    break;
                }
            }
            int bang = text.LastIndexOf('!');
            string area = bang < 0 ? text : text.Substring(bang + 1);
            if (bang >= 0)
            {
                sheet = text.Substring(0, bang).Trim();
                if (sheet.Length >= 2 && sheet[0] == '\'' && sheet[sheet.Length - 1] == '\'')
                    sheet = sheet.Substring(1, sheet.Length - 2).Replace("''", "'");
                if (sheet.IndexOf('[') >= 0) return false;   // another workbook
            }
            return TgRef.TryParse(area, out r);
        }

        public TgSheetInfo Sheet(string name)
        {
            return Sheets.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The ranges on one sheet, in the order offered: used range first when asked for, print area, tables, names.</summary>
        public List<TgRange> RangesOn(string sheet)
        {
            var list = Ranges.Where(r => string.Equals(r.Sheet, sheet, StringComparison.OrdinalIgnoreCase)).ToList();
            Func<TgRange, int> order = r => r.Kind == TgRange.Print ? 0 : r.Kind == TgRange.Table ? 1 : 2;
            return list.OrderBy(order).ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ------------------------------------------------------------------ shared strings and styles

        private void LoadShared(ZipArchive zip)
        {
            if (shared != null) return;
            shared = new List<string>();
            ZipArchiveEntry e = Entry(zip, "xl/sharedStrings.xml");
            if (e == null) return;
            using (Stream s = e.Open())
            using (XmlReader reader = XmlReader.Create(s))
            {
                reader.MoveToContent();
                while (!reader.EOF)
                {
                    if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "si")
                        shared.Add(RichText((XElement)XNode.ReadFrom(reader)));
                    else reader.Read();
                }
            }
        }

        /// <summary>The text of a string item: its t elements, without the phonetic guide runs.</summary>
        private static string RichText(XElement item)
        {
            var sb = new StringBuilder();
            foreach (XElement t in item.Descendants(Main + "t"))
            {
                if (t.Ancestors(Main + "rPh").Any()) continue;
                sb.Append(t.Value);
            }
            return Unescape(sb.ToString());
        }

        /// <summary>Excel writes control characters as _xHHHH_ (a carriage return is _x000D_).</summary>
        private static string Unescape(string text)
        {
            if (text.IndexOf("_x", StringComparison.Ordinal) < 0) return text;
            var sb = new StringBuilder();
            int i = 0;
            while (i < text.Length)
            {
                if (text[i] == '_' && i + 6 < text.Length && text[i + 1] == 'x' && text[i + 6] == '_')
                {
                    int code;
                    if (int.TryParse(text.Substring(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                    {
                        if (code != 13) sb.Append((char)code);
                        i += 7;
                        continue;
                    }
                }
                sb.Append(text[i]);
                i++;
            }
            return sb.ToString();
        }

        private static readonly string[] Indexed =
        {
            "000000", "FFFFFF", "FF0000", "00FF00", "0000FF", "FFFF00", "FF00FF", "00FFFF",
            "000000", "FFFFFF", "FF0000", "00FF00", "0000FF", "FFFF00", "FF00FF", "00FFFF",
            "800000", "008000", "000080", "808000", "800080", "008080", "C0C0C0", "808080",
            "9999FF", "993366", "FFFFCC", "CCFFFF", "660066", "FF8080", "0066CC", "CCCCFF",
            "000080", "FF00FF", "FFFF00", "00FFFF", "800080", "800000", "008080", "0000FF",
            "00CCFF", "CCFFFF", "CCFFCC", "FFFF99", "99CCFF", "FF99CC", "CC99FF", "FFCC99",
            "3366FF", "33CCCC", "99CC00", "FFCC00", "FF9900", "FF6600", "666699", "969696",
            "003366", "339966", "003300", "333300", "993300", "993366", "333399", "333333",
        };

        private static readonly string[] DefaultTheme =
        {
            "FFFFFF", "000000", "E7E6E6", "44546A", "4472C4", "ED7D31", "A5A5A5", "FFC000", "5B9BD5", "70AD47", "0563C1", "954F72",
        };

        private List<string> ReadTheme(ZipArchive zip)
        {
            var colours = new List<string>(DefaultTheme);
            try
            {
                XDocument doc = null;
                foreach (var rel in Rels(zip, "xl/workbook.xml").Values)
                    if (rel.Key.IndexOf("/theme", StringComparison.OrdinalIgnoreCase) >= 0) doc = Xml(zip, rel.Value);
                if (doc == null) doc = Xml(zip, "xl/theme/theme1.xml");
                XElement scheme = doc == null ? null : doc.Descendants(Draw + "clrScheme").FirstOrDefault();
                if (scheme == null) return colours;
                var byName = new Dictionary<string, string>();
                foreach (XElement c in scheme.Elements())
                {
                    XElement v = c.Elements().FirstOrDefault();
                    if (v == null) continue;
                    string hex = (string)v.Attribute("lastClr") ?? (string)v.Attribute("val");
                    if (hex != null && hex.Length == 6) byName[c.Name.LocalName] = hex.ToUpperInvariant();
                }
                // the theme index order swaps the first two pairs: lt1, dk1, lt2, dk2, then the accents
                string[] order = { "lt1", "dk1", "lt2", "dk2", "accent1", "accent2", "accent3", "accent4", "accent5", "accent6", "hlink", "folHlink" };
                for (int i = 0; i < order.Length; i++)
                {
                    string hex;
                    if (byName.TryGetValue(order[i], out hex)) colours[i] = hex;
                }
            }
            catch (Exception)
            {
            }
            return colours;
        }

        /// <summary>A colour element (rgb, theme + tint, or indexed) as #RRGGBB; null when it says nothing ("auto").</summary>
        private static string Colour(XElement c, List<string> theme)
        {
            if (c == null) return null;
            string hex = null;
            string rgb = (string)c.Attribute("rgb");
            if (rgb != null)
            {
                hex = rgb.Length == 8 ? rgb.Substring(2) : rgb;
            }
            else if (c.Attribute("theme") != null)
            {
                int t;
                if (int.TryParse((string)c.Attribute("theme"), NumberStyles.Integer, CultureInfo.InvariantCulture, out t) && t >= 0 && t < theme.Count) hex = theme[t];
            }
            else if (c.Attribute("indexed") != null)
            {
                int ix;
                if (int.TryParse((string)c.Attribute("indexed"), NumberStyles.Integer, CultureInfo.InvariantCulture, out ix) && ix >= 0 && ix < Indexed.Length) hex = Indexed[ix];
                else return null;   // 64 / 65: the system text and window colours
            }
            if (hex == null || hex.Length != 6) return null;
            double tint;
            if (double.TryParse((string)c.Attribute("tint"), NumberStyles.Float, CultureInfo.InvariantCulture, out tint) && Math.Abs(tint) > 1e-9)
                hex = Tint(hex, tint);
            return "#" + hex.ToUpperInvariant();
        }

        /// <summary>Excel's tint: lightness scaled down (negative) or pushed towards white (positive), hue and saturation kept.</summary>
        private static string Tint(string hex, double tint)
        {
            int ri, gi, bi;
            if (!int.TryParse(hex.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ri) ||
                !int.TryParse(hex.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out gi) ||
                !int.TryParse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bi)) return hex;
            double r = ri / 255.0, g = gi / 255.0, b = bi / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            double h = 0, s = 0, l = (max + min) / 2;
            if (max - min > 1e-9)
            {
                double d = max - min;
                s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
                if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
                else if (max == g) h = (b - r) / d + 2;
                else h = (r - g) / d + 4;
                h /= 6;
            }
            l = tint < 0 ? l * (1 + tint) : l * (1 - tint) + tint;
            l = Math.Max(0, Math.Min(1, l));
            double q = l < 0.5 ? l * (1 + s) : l + s - l * s, p = 2 * l - q;
            Func<double, double> ch = t =>
            {
                if (t < 0) t += 1;
                if (t > 1) t -= 1;
                if (t < 1.0 / 6) return p + (q - p) * 6 * t;
                if (t < 0.5) return q;
                if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
                return p;
            };
            if (s < 1e-9) r = g = b = l;
            else
            {
                r = ch(h + 1.0 / 3);
                g = ch(h);
                b = ch(h - 1.0 / 3);
            }
            return ((int)Math.Round(r * 255)).ToString("X2") + ((int)Math.Round(g * 255)).ToString("X2") + ((int)Math.Round(b * 255)).ToString("X2");
        }

        private static int BorderWeight(string style)
        {
            switch (style ?? "")
            {
                case "":
                case "none": return 0;
                case "thick": return 3;
                case "medium":
                case "mediumDashed":
                case "mediumDashDot":
                case "mediumDashDotDot":
                case "slantDashDot":
                case "double": return 2;
                default: return 1;
            }
        }

        private void LoadStyles(ZipArchive zip)
        {
            if (styles != null) return;
            styles = new List<TgXf>();
            XDocument doc = Xml(zip, "xl/styles.xml");
            if (doc == null || doc.Root == null)
            {
                styles.Add(new TgXf());
                return;
            }
            List<string> theme = ReadTheme(zip);
            XElement root = doc.Root;

            var formats = new Dictionary<int, string>();
            XElement numFmts = root.Element(Main + "numFmts");
            if (numFmts != null)
                foreach (XElement f in numFmts.Elements(Main + "numFmt"))
                {
                    int id;
                    if (int.TryParse((string)f.Attribute("numFmtId"), NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                        formats[id] = (string)f.Attribute("formatCode") ?? "";
                }

            var fonts = new List<XElement>();
            XElement fontsEl = root.Element(Main + "fonts");
            if (fontsEl != null) fonts.AddRange(fontsEl.Elements(Main + "font"));
            var fills = new List<XElement>();
            XElement fillsEl = root.Element(Main + "fills");
            if (fillsEl != null) fills.AddRange(fillsEl.Elements(Main + "fill"));
            var borders = new List<XElement>();
            XElement bordersEl = root.Element(Main + "borders");
            if (bordersEl != null) borders.AddRange(bordersEl.Elements(Main + "border"));

            XElement xfs = root.Element(Main + "cellXfs");
            if (xfs != null)
            {
                foreach (XElement x in xfs.Elements(Main + "xf"))
                {
                    var xf = new TgXf();
                    int fontId = Int(x, "fontId"), fillId = Int(x, "fillId"), borderId = Int(x, "borderId");
                    xf.NumFmtId = Int(x, "numFmtId");
                    string code;
                    xf.Format = formats.TryGetValue(xf.NumFmtId, out code) ? code : null;

                    if (fontId >= 0 && fontId < fonts.Count)
                    {
                        XElement f = fonts[fontId];
                        XElement name = f.Element(Main + "name"), size = f.Element(Main + "sz");
                        if (name != null && (string)name.Attribute("val") != null) xf.Font = (string)name.Attribute("val");
                        double pt;
                        if (size != null && double.TryParse((string)size.Attribute("val"), NumberStyles.Float, CultureInfo.InvariantCulture, out pt) && pt > 0) xf.SizePt = pt;
                        xf.Bold = Flag(f.Element(Main + "b"));
                        xf.Italic = Flag(f.Element(Main + "i"));
                        XElement u = f.Element(Main + "u");
                        xf.Underline = u != null && (string)u.Attribute("val") != "none";
                        xf.Color = Colour(f.Element(Main + "color"), theme) ?? "#000000";
                    }
                    if (fillId >= 0 && fillId < fills.Count)
                    {
                        XElement pattern = fills[fillId].Element(Main + "patternFill");
                        if (pattern != null && (string)pattern.Attribute("patternType") == "solid")
                            xf.Fill = Colour(pattern.Element(Main + "fgColor"), theme);
                    }
                    if (borderId >= 0 && borderId < borders.Count)
                    {
                        XElement b = borders[borderId];
                        string[] sides = { "left", "top", "right", "bottom" };
                        // older files name the sides start / end
                        string[] alt = { "start", "top", "end", "bottom" };
                        for (int i = 0; i < 4; i++)
                        {
                            XElement side = b.Element(Main + sides[i]) ?? b.Element(Main + alt[i]);
                            if (side == null) continue;
                            xf.BorderW[i] = BorderWeight((string)side.Attribute("style"));
                            if (xf.BorderW[i] > 0) xf.BorderC[i] = Colour(side.Element(Main + "color"), theme) ?? "#000000";
                        }
                    }
                    XElement al = x.Element(Main + "alignment");
                    if (al != null)
                    {
                        string hz = (string)al.Attribute("horizontal") ?? "", vt = (string)al.Attribute("vertical") ?? "";
                        if (hz == "left" || hz == "right") xf.HAlign = hz;
                        else if (hz == "center" || hz == "centerContinuous" || hz == "distributed" || hz == "justify") xf.HAlign = hz == "justify" ? "left" : "center";
                        if (vt == "top") xf.VAlign = "top";
                        else if (vt == "center" || vt == "distributed" || vt == "justify") xf.VAlign = "center";
                        xf.Wrap = IsTrue((string)al.Attribute("wrapText"));
                    }
                    styles.Add(xf);
                }
            }
            if (styles.Count == 0) styles.Add(new TgXf());
        }

        private static int Int(XElement e, string attribute)
        {
            int v;
            return int.TryParse((string)e.Attribute(attribute), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        private static bool Flag(XElement e)
        {
            if (e == null) return false;
            string v = (string)e.Attribute("val");
            return v == null || IsTrue(v);
        }

        // ------------------------------------------------------------------ a worksheet

        /// <summary>Reads one worksheet. With <paramref name="only"/>, cells outside that range are not kept (a sync of a fixed range).</summary>
        public TgSheet ReadSheet(string sheetName, TgRef? only = null)
        {
            TgSheetInfo info = Sheet(sheetName);
            if (info == null) throw new TgException("The workbook has no worksheet named \"" + sheetName + "\".");
            var sheet = new TgSheet { Name = info.Name };
            try
            {
                using (ZipArchive zip = Zip())
                {
                    LoadShared(zip);
                    LoadStyles(zip);
                    sheet.Styles = styles;
                    ZipArchiveEntry e = Entry(zip, info.Part);
                    if (e == null) throw new TgException("The worksheet \"" + sheetName + "\" could not be read.");
                    using (Stream s = e.Open())
                    using (XmlReader reader = XmlReader.Create(s))
                        ReadSheetXml(reader, sheet, only);
                    try
                    {
                        ReadPictures(zip, info.Part, sheet);
                        ReadCellPictures(zip, sheet);
                    }
                    catch (Exception err)
                    {
                        // a picture never stops the table: it is drawn without them
                        sheet.PictureNotes.Add("The pictures could not be read (" + err.Message + ").");
                    }
                }
            }
            catch (XmlException err)
            {
                throw new TgException("The worksheet \"" + sheetName + "\" is damaged (" + err.Message + ").");
            }
            return sheet;
        }

        private void ReadSheetXml(XmlReader reader, TgSheet sheet, TgRef? only)
        {
            int r1 = int.MaxValue, c1 = int.MaxValue, r2 = -1, c2 = -1;
            int nextRow = 0;
            reader.MoveToContent();
            while (!reader.EOF)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    reader.Read();
                    continue;
                }
                switch (reader.LocalName)
                {
                    case "sheetFormatPr":
                    {
                        double v;
                        if (double.TryParse(reader.GetAttribute("defaultRowHeight"), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0) sheet.DefaultRowPt = v;
                        if (double.TryParse(reader.GetAttribute("defaultColWidth"), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0) sheet.DefaultColPx = WidthPx(v);
                        reader.Read();
                        break;
                    }
                    case "col":
                    {
                        int min, max;
                        if (int.TryParse(reader.GetAttribute("min"), NumberStyles.Integer, CultureInfo.InvariantCulture, out min) &&
                            int.TryParse(reader.GetAttribute("max"), NumberStyles.Integer, CultureInfo.InvariantCulture, out max))
                        {
                            var spec = new TgColSpec { Min = min - 1, Max = max - 1, Px = sheet.DefaultColPx, Hidden = IsTrue(reader.GetAttribute("hidden")) };
                            double w;
                            if (double.TryParse(reader.GetAttribute("width"), NumberStyles.Float, CultureInfo.InvariantCulture, out w)) spec.Px = WidthPx(w);
                            int st;
                            if (int.TryParse(reader.GetAttribute("style"), NumberStyles.Integer, CultureInfo.InvariantCulture, out st)) spec.Style = st;
                            if (spec.Px <= 0) spec.Hidden = true;
                            sheet.ColSpecs.Add(spec);
                        }
                        reader.Read();
                        break;
                    }
                    case "row":
                    {
                        var row = (XElement)XNode.ReadFrom(reader);
                        int r;
                        if (int.TryParse((string)row.Attribute("r"), NumberStyles.Integer, CultureInfo.InvariantCulture, out r)) r -= 1;
                        else r = nextRow;
                        nextRow = r + 1;
                        if (only != null && (r < only.Value.R1 || r > only.Value.R2)) break;
                        double ht;
                        if (double.TryParse((string)row.Attribute("ht"), NumberStyles.Float, CultureInfo.InvariantCulture, out ht)) sheet.RowPt[r] = ht;
                        if (IsTrue((string)row.Attribute("hidden")) || (sheet.RowPt.ContainsKey(r) && sheet.RowPt[r] <= 0)) sheet.HiddenRows.Add(r);
                        int rs;
                        if (IsTrue((string)row.Attribute("customFormat")) &&
                            int.TryParse((string)row.Attribute("s"), NumberStyles.Integer, CultureInfo.InvariantCulture, out rs)) sheet.RowStyle[r] = rs;

                        List<TgRawCell> cells = null;
                        int nextCol = 0;
                        foreach (XElement c in row.Elements(Main + "c"))
                        {
                            int col = nextCol;
                            string reference = (string)c.Attribute("r");
                            if (!string.IsNullOrEmpty(reference))
                            {
                                int i = 0;
                                while (i < reference.Length && char.IsLetter(reference[i])) i++;
                                int parsed = TgRef.ColIndex(reference.Substring(0, i));
                                if (parsed >= 0) col = parsed;
                            }
                            nextCol = col + 1;
                            if (only != null && (col < only.Value.C1 || col > only.Value.C2)) continue;
                            int style = Int(c, "s");
                            int vm = Int(c, "vm");
                            bool number;
                            string text = CellText(c, style, out number);
                            bool decorated = sheet.Xf(style).Decorated;
                            if (text.Length == 0 && !decorated && style == 0 && vm == 0) continue;
                            if (cells == null) cells = new List<TgRawCell>();
                            cells.Add(new TgRawCell { Col = col, Style = style, Text = text, Number = number, Vm = vm });
                            if (text.Length > 0 || decorated || vm > 0)
                            {
                                r1 = Math.Min(r1, r);
                                r2 = Math.Max(r2, r);
                                c1 = Math.Min(c1, col);
                                c2 = Math.Max(c2, col);
                            }
                        }
                        if (cells != null) sheet.Rows[r] = cells;
                        break;
                    }
                    case "mergeCell":
                    {
                        TgRef m;
                        if (TgRef.TryParse(reader.GetAttribute("ref"), out m)) sheet.Merges.Add(m);
                        reader.Read();
                        break;
                    }
                    default:
                        reader.Read();
                        break;
                }
            }
            if (r2 >= 0)
            {
                var used = new TgRef(r1, c1, r2, c2);
                // a merged block that starts inside the used cells belongs to them whole
                foreach (TgRef m in sheet.Merges)
                    if (m.R1 >= used.R1 && m.R1 <= used.R2 && m.C1 >= used.C1 && m.C1 <= used.C2)
                        used = new TgRef(used.R1, used.C1, Math.Max(used.R2, Math.Min(m.R2, TgRef.MaxRow)), Math.Max(used.C2, Math.Min(m.C2, TgRef.MaxCol)));
                sheet.Used = used;
            }
        }

        /// <summary>A stored column width (in characters of the default font) as pixels at 100%.</summary>
        private static double WidthPx(double width)
        {
            return Math.Truncate((256 * width + Math.Truncate(128 / 7.0)) / 256 * 7);
        }

        private string CellText(XElement c, int style, out bool number)
        {
            number = false;
            string type = (string)c.Attribute("t") ?? "n";
            if (type == "inlineStr")
            {
                XElement inline = c.Element(Main + "is");
                return inline == null ? "" : RichText(inline);
            }
            XElement v = c.Element(Main + "v");
            string raw = v == null ? "" : v.Value;
            if (raw.Length == 0) return "";
            switch (type)
            {
                case "s":
                {
                    int ix;
                    return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out ix) && ix >= 0 && ix < shared.Count ? shared[ix] : "";
                }
                case "str":
                    return Unescape(raw);
                case "b":
                    return raw.Trim() == "1" ? "TRUE" : "FALSE";
                case "e":
                    return raw;
                case "d":
                    return raw;
            }
            double value;
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return raw;
            number = true;
            TgXf xf = style >= 0 && style < styles.Count ? styles[style] : styles[0];
            try
            {
                return TgFormat.Number(value, xf.NumFmtId, xf.Format, Date1904);
            }
            catch (Exception)
            {
                return TgFormat.General(value, CultureInfo.CurrentCulture);
            }
        }

        // ------------------------------------------------------------------ pictures

        private static readonly XNamespace Xdr = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
        private const double EmuPerMm = 36000.0;

        private static byte[] Bytes(ZipArchive zip, string part)
        {
            ZipArchiveEntry e = Entry(zip, part);
            if (e == null) return null;
            using (Stream s = e.Open())
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        private static TgPicture Picture(ZipArchive zip, string mediaPart)
        {
            byte[] data = Bytes(zip, mediaPart);
            if (data == null || data.Length == 0) return null;
            var p = new TgPicture
            {
                Bytes = data,
                Ext = (System.IO.Path.GetExtension(mediaPart) ?? "").ToLowerInvariant(),
                Name = System.IO.Path.GetFileName(mediaPart) ?? "",
            };
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(data);
                var hex = new StringBuilder();
                for (int i = 0; i < 8; i++) hex.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                p.Hash = hex.ToString();
            }
            return p;
        }

        private static long Long(XElement parent, XNamespace ns, string name)
        {
            XElement e = parent == null ? null : parent.Element(ns + name);
            long v;
            return e != null && long.TryParse(e.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        /// <summary>
        /// Pictures floating over the cells (Insert > Pictures): the sheet's drawing part, each picture where its top left
        /// corner is anchored and at its own size. Shapes, charts and text boxes are not pictures and are left out.
        /// </summary>
        private void ReadPictures(ZipArchive zip, string sheetPart, TgSheet sheet)
        {
            foreach (KeyValuePair<string, string> rel in Rels(zip, sheetPart).Values)
            {
                if (!rel.Key.EndsWith("/drawing", StringComparison.OrdinalIgnoreCase)) continue;
                XDocument drawing = Xml(zip, rel.Value);
                if (drawing == null || drawing.Root == null) continue;
                Dictionary<string, KeyValuePair<string, string>> media = Rels(zip, rel.Value);
                foreach (XElement anchor in drawing.Root.Elements())
                {
                    string kind = anchor.Name.LocalName;
                    if (kind != "twoCellAnchor" && kind != "oneCellAnchor") continue;
                    XElement from = anchor.Element(Xdr + "from");
                    if (from == null) continue;
                    foreach (XElement pic in anchor.Descendants(Xdr + "pic"))
                    {
                        XElement nv = pic.Descendants(Xdr + "cNvPr").FirstOrDefault();
                        if (nv != null && IsTrue((string)nv.Attribute("hidden"))) continue;
                        XElement blip = pic.Descendants(Draw + "blip").FirstOrDefault();
                        string embed = blip == null ? null : (string)blip.Attribute(Rel + "embed");
                        KeyValuePair<string, string> target;
                        if (embed == null || !media.TryGetValue(embed, out target))
                        {
                            string name = nv == null ? "" : (string)nv.Attribute("name") ?? "";
                            sheet.PictureNotes.Add("Picture \"" + name + "\" is linked to a file rather than saved in the workbook, so it is left out.");
                            continue;
                        }
                        TgPicture p = Picture(zip, target.Value);
                        if (p == null) continue;
                        p.Col = (int)Long(from, Xdr, "col");
                        p.Row = (int)Long(from, Xdr, "row");
                        p.XOffMm = Long(from, Xdr, "colOff") / EmuPerMm;
                        p.YOffMm = Long(from, Xdr, "rowOff") / EmuPerMm;
                        XElement to = anchor.Element(Xdr + "to");
                        if (to != null)
                        {
                            p.ToCol = (int)Long(to, Xdr, "col");
                            p.ToRow = (int)Long(to, Xdr, "row");
                        }
                        // the picture's own size; in a group its frame is the group's, so the anchor's size is used
                        XElement ext = pic.Ancestors(Xdr + "grpSp").Any() ? null
                            : pic.Elements(Xdr + "spPr").Elements(Draw + "xfrm").Elements(Draw + "ext").FirstOrDefault();
                        if (ext == null) ext = anchor.Element(Xdr + "ext");
                        if (ext != null)
                        {
                            long cx, cy;
                            long.TryParse((string)ext.Attribute("cx"), NumberStyles.Integer, CultureInfo.InvariantCulture, out cx);
                            long.TryParse((string)ext.Attribute("cy"), NumberStyles.Integer, CultureInfo.InvariantCulture, out cy);
                            p.WMm = cx / EmuPerMm;
                            p.HMm = cy / EmuPerMm;
                        }
                        if ((p.WMm <= 0 || p.HMm <= 0) && to != null)
                        {
                            // no size given: from the anchor's two corners and the sheet's column widths and row heights
                            p.WMm = SpanMm(sheet, true, p.Col, p.ToCol) - p.XOffMm + Long(to, Xdr, "colOff") / EmuPerMm;
                            p.HMm = SpanMm(sheet, false, p.Row, p.ToRow) - p.YOffMm + Long(to, Xdr, "rowOff") / EmuPerMm;
                        }
                        if (p.WMm <= 0 || p.HMm <= 0) continue;
                        sheet.Pictures.Add(p);
                        Grow(sheet, p.Row, p.Col, p.ToRow < 0 ? p.Row : p.ToRow, p.ToCol < 0 ? p.Col : p.ToCol);
                    }
                }
            }
        }

        /// <summary>Millimetres from the start of column (or row) a to the start of b, at 100%.</summary>
        private static double SpanMm(TgSheet sheet, bool columns, int a, int b)
        {
            double mm = 0;
            for (int i = a; i < b; i++)
            {
                if (columns)
                {
                    TgColSpec spec = sheet.Col(i);
                    if (spec != null && spec.Hidden) continue;
                    mm += (spec == null ? sheet.DefaultColPx : spec.Px) * 25.4 / 96.0;
                }
                else
                {
                    if (sheet.HiddenRows.Contains(i)) continue;
                    double pt;
                    mm += (sheet.RowPt.TryGetValue(i, out pt) ? pt : sheet.DefaultRowPt) * 25.4 / 72.0;
                }
            }
            return mm;
        }

        /// <summary>The used range takes in a picture, so "used range" links show it.</summary>
        private static void Grow(TgSheet sheet, int r1, int c1, int r2, int c2)
        {
            var p = new TgRef(r1, c1, r2, c2);
            sheet.Used = sheet.Used == null ? p
                : new TgRef(Math.Min(sheet.Used.Value.R1, p.R1), Math.Min(sheet.Used.Value.C1, p.C1),
                            Math.Max(sheet.Used.Value.R2, p.R2), Math.Max(sheet.Used.Value.C2, p.C2));
        }

        /// <summary>
        /// Excel's "Place in Cell" pictures: the cell holds #VALUE! and a value-metadata index; that leads through
        /// metadata.xml and the rich value parts to a picture in xl/media. The cell's text is cleared for them.
        /// </summary>
        private void ReadCellPictures(ZipArchive zip, TgSheet sheet)
        {
            bool any = sheet.Rows.Values.Any(list => list.Any(c => c.Vm > 0));
            if (!any) return;
            XDocument meta = Xml(zip, "xl/metadata.xml");
            XDocument values = Xml(zip, "xl/richData/rdrichvalue.xml");
            XDocument structures = Xml(zip, "xl/richData/rdrichvaluestructure.xml");
            XDocument relList = Xml(zip, "xl/richData/richValueRel.xml");
            if (meta == null || meta.Root == null || values == null || values.Root == null || relList == null || relList.Root == null) return;

            // futureMetadata XLRICHVALUE: block k -> rich value index
            var future = new List<int>();
            XElement fm = meta.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "futureMetadata" && (string)e.Attribute("name") == "XLRICHVALUE");
            if (fm != null)
                foreach (XElement bk in fm.Elements().Where(e => e.Name.LocalName == "bk"))
                {
                    XElement rvb = bk.Descendants().FirstOrDefault(e => e.Name.LocalName == "rvb");
                    int i;
                    future.Add(rvb != null && int.TryParse((string)rvb.Attribute("i"), NumberStyles.Integer, CultureInfo.InvariantCulture, out i) ? i : -1);
                }
            // valueMetadata: vm (1-based) -> futureMetadata block
            var valueBlocks = new List<int>();
            XElement vmeta = meta.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "valueMetadata");
            if (vmeta != null)
                foreach (XElement bk in vmeta.Elements().Where(e => e.Name.LocalName == "bk"))
                {
                    XElement rc = bk.Elements().FirstOrDefault(e => e.Name.LocalName == "rc");
                    int v;
                    valueBlocks.Add(rc != null && int.TryParse((string)rc.Attribute("v"), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : -1);
                }
            // which position in each structure holds the picture's index
            var keyAt = new List<int>();
            if (structures != null && structures.Root != null)
                foreach (XElement s in structures.Root.Elements().Where(e => e.Name.LocalName == "s"))
                {
                    List<XElement> keys = s.Elements().Where(e => e.Name.LocalName == "k").ToList();
                    keyAt.Add(keys.FindIndex(k => ((string)k.Attribute("n") ?? "") == "_rvRel:LocalImageIdentifier"));
                }
            List<XElement> rvs = values.Root.Elements().Where(e => e.Name.LocalName == "rv").ToList();
            List<string> relIds = relList.Root.Elements().Where(e => e.Name.LocalName == "rel")
                .Select(e => (string)e.Attribute(Rel + "id") ?? "").ToList();
            Dictionary<string, KeyValuePair<string, string>> media = Rels(zip, "xl/richData/richValueRel.xml");

            var cache = new Dictionary<int, TgPicture>();
            foreach (KeyValuePair<int, List<TgRawCell>> row in sheet.Rows)
            {
                List<TgRawCell> list = row.Value;
                for (int n = 0; n < list.Count; n++)
                {
                    TgRawCell cell = list[n];
                    if (cell.Vm <= 0 || cell.Vm > valueBlocks.Count) continue;
                    int block = valueBlocks[cell.Vm - 1];
                    if (block < 0 || block >= future.Count) continue;
                    int rvIndex = future[block];
                    if (rvIndex < 0 || rvIndex >= rvs.Count) continue;
                    XElement rv = rvs[rvIndex];
                    int s;
                    if (!int.TryParse((string)rv.Attribute("s"), NumberStyles.Integer, CultureInfo.InvariantCulture, out s)) s = 0;
                    int at = s >= 0 && s < keyAt.Count ? keyAt[s] : 0;
                    if (at < 0) continue;                                        // a rich value that is not a picture (stocks, geography)
                    List<XElement> vs = rv.Elements().Where(e => e.Name.LocalName == "v").ToList();
                    int relIndex;
                    if (at >= vs.Count || !int.TryParse(vs[at].Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out relIndex)) continue;
                    if (relIndex < 0 || relIndex >= relIds.Count) continue;
                    KeyValuePair<string, string> target;
                    if (!media.TryGetValue(relIds[relIndex], out target)) continue;
                    TgPicture source;
                    if (!cache.TryGetValue(relIndex, out source))
                    {
                        source = Picture(zip, target.Value);
                        cache[relIndex] = source;
                    }
                    if (source == null) continue;
                    sheet.Pictures.Add(new TgPicture
                    {
                        Row = row.Key, Col = cell.Col, InCell = true, Bytes = source.Bytes, Ext = source.Ext, Name = source.Name, Hash = source.Hash,
                    });
                    cell.Text = "";                                              // Excel stores #VALUE! under the picture
                    cell.Number = false;
                    list[n] = cell;
                }
            }
        }

        // ------------------------------------------------------------------ the range to draw

        /// <summary>
        /// The range a link points at, as it is in the workbook now: a table or name that has grown is followed, the used
        /// range and print area are read again, a custom range is fixed.
        /// </summary>
        public TgRef Resolve(string sheetName, string kind, string name, string customRef, TgSheet sheet)
        {
            switch (kind ?? "")
            {
                case TgRange.Used:
                    if (sheet.Used == null) throw new TgException("The worksheet \"" + sheetName + "\" is empty.");
                    return sheet.Used.Value;
                case TgRange.Print:
                case TgRange.Table:
                case TgRange.Name:
                {
                    TgRange found = Ranges.FirstOrDefault(r => r.Kind == kind && string.Equals(r.Sheet, sheetName, StringComparison.OrdinalIgnoreCase) &&
                                                               (kind == TgRange.Print || string.Equals(r.Title, name, StringComparison.OrdinalIgnoreCase)));
                    if (found == null)
                        throw new TgException(kind == TgRange.Print
                            ? "The worksheet \"" + sheetName + "\" no longer has a print area."
                            : "\"" + name + "\" is no longer in the worksheet \"" + sheetName + "\" (" + (kind == TgRange.Table ? "Excel table" : "named range") + ").");
                    return found.Ref;
                }
                default:
                {
                    TgRef r;
                    if (!TgRef.TryParse(customRef, out r)) throw new TgException("\"" + customRef + "\" is not a cell range. Use the form B2:F20.");
                    return r;
                }
            }
        }

        private static TgBook held;

        /// <summary>
        /// The workbook, kept from the call before when it is the same file with the same modified time: a model often has
        /// many tables from one workbook, and a check or a sync reads them one after another. <see cref="Release"/> lets
        /// it go when the run is over.
        /// </summary>
        private static TgBook OpenShared(string path)
        {
            TgBook book = held;
            try
            {
                if (book != null && string.Equals(book.Path, path, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(path) && File.GetLastWriteTimeUtc(path) == book.ModifiedUtc) return book;
            }
            catch (Exception)
            {
            }
            book = Open(path);
            held = book;
            return book;
        }

        /// <summary>Drops the workbook kept by <see cref="Load"/> (its bytes are held in memory until then).</summary>
        public static void Release()
        {
            held = null;
        }

        /// <summary>Opens the workbook and reads the range a link points at. One call for a sync.</summary>
        public static TgTable Load(string path, string sheetName, string kind, string name, string customRef)
        {
            TgBook book = OpenShared(path);
            TgRef? only = null;
            if (kind != TgRange.Used)
            {
                // the range is known before the cells are read, so only its cells are kept
                TgRef fixedRef = book.Resolve(sheetName, kind, name, customRef, new TgSheet());
                only = fixedRef;
            }
            TgSheet sheet = book.ReadSheet(sheetName, only);
            return Extract(sheet, book.Resolve(sheetName, kind, name, customRef, sheet));
        }

        /// <summary>The cells of a range ready to draw: hidden rows and columns dropped, merged blocks mapped, sizes in mm.</summary>
        public static TgTable Extract(TgSheet sheet, TgRef range)
        {
            // a whole-column or whole-row range stops where the sheet's content stops
            TgRef bounds = sheet.Used ?? new TgRef(0, 0, 0, 0);
            if (range.R2 >= TgRef.MaxRow) range.R2 = Math.Max(range.R1, bounds.R2);
            if (range.C2 >= TgRef.MaxCol) range.C2 = Math.Max(range.C1, bounds.C2);

            var rows = new List<int>();
            for (int r = range.R1; r <= range.R2; r++)
                if (!sheet.HiddenRows.Contains(r)) rows.Add(r);
            var cols = new List<int>();
            for (int c = range.C1; c <= range.C2; c++)
            {
                TgColSpec spec = sheet.Col(c);
                if (spec == null || !spec.Hidden) cols.Add(c);
            }
            if (rows.Count == 0 || cols.Count == 0) throw new TgException("Every row or column of " + range + " is hidden: there is nothing to show.");
            if ((long)rows.Count * cols.Count > TgTable.MaxCells)
                throw new TgException(range + " is " + rows.Count + " rows by " + cols.Count + " columns. The limit is " +
                                      TgTable.MaxCells.ToString("#,##0", CultureInfo.InvariantCulture) + " cells: link a smaller range.");

            var table = new TgTable
            {
                Sheet = sheet.Name, Ref = range, Rows = rows.Count, Cols = cols.Count,
                Cells = new TgCell[rows.Count, cols.Count], ColMm = new double[cols.Count], RowMm = new double[rows.Count],
            };
            for (int j = 0; j < cols.Count; j++)
            {
                TgColSpec spec = sheet.Col(cols[j]);
                table.ColMm[j] = (spec == null ? sheet.DefaultColPx : spec.Px) * 25.4 / 96.0;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                double pt;
                table.RowMm[i] = (sheet.RowPt.TryGetValue(rows[i], out pt) ? pt : sheet.DefaultRowPt) * 25.4 / 72.0;
            }

            for (int i = 0; i < rows.Count; i++)
            {
                var byCol = new Dictionary<int, TgRawCell>();
                List<TgRawCell> list;
                if (sheet.Rows.TryGetValue(rows[i], out list))
                    foreach (TgRawCell c in list) byCol[c.Col] = c;
                for (int j = 0; j < cols.Count; j++)
                {
                    var cell = new TgCell { OwnerR = i, OwnerC = j };
                    TgRawCell raw;
                    if (byCol.TryGetValue(cols[j], out raw))
                    {
                        cell.Text = raw.Text ?? "";
                        cell.Number = raw.Number;
                        cell.Xf = sheet.Xf(raw.Style);
                    }
                    else
                    {
                        // a cell that was never touched takes the row's format, then the column's
                        int style;
                        TgColSpec spec = sheet.Col(cols[j]);
                        if (!sheet.RowStyle.TryGetValue(rows[i], out style)) style = spec != null && spec.Style >= 0 ? spec.Style : 0;
                        cell.Xf = sheet.Xf(style);
                    }
                    table.Cells[i, j] = cell;
                }
            }

            foreach (TgRef merge in sheet.Merges)
            {
                if (!merge.Intersects(range)) continue;
                var mr = new List<int>();
                var mc = new List<int>();
                for (int i = 0; i < rows.Count; i++)
                    if (rows[i] >= merge.R1 && rows[i] <= merge.R2) mr.Add(i);
                for (int j = 0; j < cols.Count; j++)
                    if (cols[j] >= merge.C1 && cols[j] <= merge.C2) mc.Add(j);
                if (mr.Count == 0 || mc.Count == 0 || (mr.Count == 1 && mc.Count == 1)) continue;
                TgCell anchor = table.Cells[mr[0], mc[0]];
                // the block's text lives in its real top left cell, which may be hidden or outside the range
                TgRawCell top;
                if ((rows[mr[0]] != merge.R1 || cols[mc[0]] != merge.C1) && sheet.Find(merge.R1, merge.C1, out top))
                {
                    anchor.Text = top.Text ?? "";
                    anchor.Number = top.Number;
                    TgXf own = anchor.Xf;
                    TgXf from = sheet.Xf(top.Style);
                    anchor.Xf = new TgXf
                    {
                        Font = from.Font, SizePt = from.SizePt, Bold = from.Bold, Italic = from.Italic, Underline = from.Underline, Wrap = from.Wrap,
                        Color = from.Color, Fill = from.Fill, HAlign = from.HAlign, VAlign = from.VAlign, BorderW = own.BorderW, BorderC = own.BorderC,
                    };
                }
                anchor.SpanR = mr.Count;
                anchor.SpanC = mc.Count;
                foreach (int i in mr)
                    foreach (int j in mc)
                    {
                        TgCell c = table.Cells[i, j];
                        c.OwnerR = mr[0];
                        c.OwnerC = mc[0];
                        if (i != mr[0] || j != mc[0])
                        {
                            c.Covered = true;
                            c.Text = "";
                        }
                    }
            }

            MapPictures(sheet, table, rows, cols);
            table.Hash = HashOf(table);
            return table;
        }

        /// <summary>The sheet's pictures whose top left corner is in the range, placed against the range's own rows and columns.</summary>
        private static void MapPictures(TgSheet sheet, TgTable t, List<int> rows, List<int> cols)
        {
            t.ImageNotes.AddRange(sheet.PictureNotes);
            if (sheet.Pictures.Count == 0) return;
            var xs = new double[t.Cols + 1];
            var ys = new double[t.Rows + 1];
            for (int j = 0; j < t.Cols; j++) xs[j + 1] = xs[j] + t.ColMm[j];
            for (int i = 0; i < t.Rows; i++) ys[i + 1] = ys[i] + t.RowMm[i];
            foreach (TgPicture p in sheet.Pictures)
            {
                int i = rows.IndexOf(p.Row), j = cols.IndexOf(p.Col);
                if (i < 0 || j < 0) continue;                                    // outside the range, or in a hidden row or column
                var img = new TgImage { InCell = p.InCell, Bytes = p.Bytes, Ext = p.Ext, Name = p.Name, Hash = p.Hash };
                if (p.InCell)
                {
                    TgCell owner = t.Cells[t.Cells[i, j].OwnerR, t.Cells[i, j].OwnerC];
                    img.R = t.Cells[i, j].OwnerR;
                    img.C = t.Cells[i, j].OwnerC;
                    img.SpanR = owner.SpanR;
                    img.SpanC = owner.SpanC;
                    img.XMm = xs[img.C];
                    img.YMm = ys[img.R];
                    img.WMm = xs[img.C + img.SpanC] - img.XMm;
                    img.HMm = ys[img.R + img.SpanR] - img.YMm;
                }
                else
                {
                    img.R = i;
                    img.C = j;
                    img.XMm = xs[j] + Math.Min(p.XOffMm, t.ColMm[j]);
                    img.YMm = ys[i] + Math.Min(p.YOffMm, t.RowMm[i]);
                    img.WMm = p.WMm;
                    img.HMm = p.HMm;
                    // the cells it covers (a sliver under half a millimetre does not count)
                    int c2 = j;
                    while (c2 + 1 < t.Cols && xs[c2 + 1] < img.XMm + img.WMm - 0.5) c2++;
                    int r2 = i;
                    while (r2 + 1 < t.Rows && ys[r2 + 1] < img.YMm + img.HMm - 0.5) r2++;
                    img.SpanC = c2 - j + 1;
                    img.SpanR = r2 - i + 1;
                }
                if (img.WMm <= 0 || img.HMm <= 0) continue;
                t.Images.Add(img);
            }
        }

        /// <summary>A fingerprint of everything that is drawn: when it matches the last sync, the view is already right.</summary>
        private static string HashOf(TgTable t)
        {
            var sb = new StringBuilder();
            sb.Append(t.Rows).Append('x').Append(t.Cols).Append('\n');
            foreach (double w in t.ColMm) sb.Append(w.ToString("0.##", CultureInfo.InvariantCulture)).Append(',');
            sb.Append('\n');
            foreach (double h in t.RowMm) sb.Append(h.ToString("0.##", CultureInfo.InvariantCulture)).Append(',');
            sb.Append('\n');
            for (int i = 0; i < t.Rows; i++)
                for (int j = 0; j < t.Cols; j++)
                {
                    TgCell c = t.Cells[i, j];
                    sb.Append(c.Covered ? "~" : c.Text).Append('\u0001').Append(c.SpanR).Append('.').Append(c.SpanC).Append('\u0001')
                      .Append(c.Number ? "n" : "t").Append(c.Xf.Signature()).Append('\u0002');
                }
            // pictures: which one, where and how big (only when there are any, so older links keep their fingerprint)
            foreach (TgImage img in t.Images)
                sb.Append("\nimg ").Append(img.Hash).Append(' ').Append(img.InCell ? "cell " : "")
                  .Append(img.XMm.ToString("0.#", CultureInfo.InvariantCulture)).Append(',').Append(img.YMm.ToString("0.#", CultureInfo.InvariantCulture)).Append(' ')
                  .Append(img.WMm.ToString("0.#", CultureInfo.InvariantCulture)).Append('x').Append(img.HMm.ToString("0.#", CultureInfo.InvariantCulture));
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
                var hex = new StringBuilder();
                for (int i = 0; i < 16; i++) hex.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return hex.ToString();
            }
        }
    }

    /// <summary>
    /// Excel number formats: a stored number as the text Excel shows. General, the built-in formats, and custom codes
    /// (decimals, thousands, percent, scaling commas, scientific, literals, currency, the positive;negative;zero sections)
    /// and date and time codes. Colours and conditions in a code are ignored; fraction formats fall back to General.
    /// </summary>
    public static class TgFormat
    {
        private static string BuiltIn(int id, CultureInfo ci)
        {
            string cur = ci.NumberFormat.CurrencySymbol;
            switch (id)
            {
                case 0: return "General";
                case 1: return "0";
                case 2: return "0.00";
                case 3: return "#,##0";
                case 4: return "#,##0.00";
                case 5:
                case 6: return "\"" + cur + "\"#,##0;-\"" + cur + "\"#,##0";
                case 7:
                case 8: return "\"" + cur + "\"#,##0.00;-\"" + cur + "\"#,##0.00";
                case 9: return "0%";
                case 10: return "0.00%";
                case 11: return "0.00E+00";
                case 12: return "# ?/?";
                case 13: return "# ??/??";
                case 15: return "d-mmm-yy";
                case 16: return "d-mmm";
                case 17: return "mmm-yy";
                case 18: return "h:mm AM/PM";
                case 19: return "h:mm:ss AM/PM";
                case 20: return "h:mm";
                case 21: return "h:mm:ss";
                case 37:
                case 38: return "#,##0;(#,##0)";
                case 39:
                case 40: return "#,##0.00;(#,##0.00)";
                case 41: return "#,##0;-#,##0";
                case 42: return "\"" + cur + "\"#,##0;-\"" + cur + "\"#,##0";
                case 43: return "#,##0.00;-#,##0.00";
                case 44: return "\"" + cur + "\"#,##0.00;-\"" + cur + "\"#,##0.00";
                case 45: return "mm:ss";
                case 46: return "[h]:mm:ss";
                case 47: return "mm:ss.0";
                case 48: return "##0.0E+0";
                case 49: return "@";
                default: return null;
            }
        }

        public static string Number(double value, int formatId, string code, bool date1904)
        {
            CultureInfo ci = CultureInfo.CurrentCulture;
            // the two formats Excel writes in the reader's own regional style
            if (code == null && formatId == 14) return Date(value, date1904).ToString("d", ci);
            if (code == null && formatId == 22) return Date(value, date1904).ToString("g", ci);
            if (code == null) code = BuiltIn(formatId, ci) ?? "General";
            if (code.Length == 0 || string.Equals(code, "General", StringComparison.OrdinalIgnoreCase)) return General(value, ci);

            List<string> sections = Sections(code);
            string section;
            bool explicitNegative = false;
            if (sections.Count == 1) section = sections[0];
            else if (sections.Count == 2)
            {
                section = value < 0 ? sections[1] : sections[0];
                explicitNegative = value < 0;
            }
            else
            {
                section = value > 0 ? sections[0] : value < 0 ? sections[1] : sections[2];
                explicitNegative = value < 0;
            }
            if (IsDate(section)) return FormatDate(value, section, date1904, ci);
            return FormatNumeric(value, section, explicitNegative, ci);
        }

        public static string General(double v, CultureInfo ci)
        {
            if (v == Math.Floor(v) && Math.Abs(v) < 1e11) return v.ToString("0", ci);
            double a = Math.Abs(v);
            if (a >= 1e11 || a < 1e-9) return v.ToString("0.#####E+00", ci);
            int whole = a >= 1 ? (int)Math.Floor(Math.Log10(a)) + 1 : 1;
            int dec = Math.Max(0, 10 - whole);
            return Math.Round(v, Math.Min(15, dec)).ToString("0." + new string('#', dec), ci);
        }

        private static List<string> Sections(string code)
        {
            var list = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false, bracket = false;
            for (int i = 0; i < code.Length; i++)
            {
                char ch = code[i];
                if (ch == '\\' && !quoted && i + 1 < code.Length)
                {
                    sb.Append(ch).Append(code[++i]);
                    continue;
                }
                if (ch == '"') quoted = !quoted;
                else if (!quoted && ch == '[') bracket = true;
                else if (!quoted && ch == ']') bracket = false;
                if (ch == ';' && !quoted && !bracket)
                {
                    list.Add(sb.ToString());
                    sb.Clear();
                    continue;
                }
                sb.Append(ch);
            }
            list.Add(sb.ToString());
            return list;
        }

        /// <summary>The section with its quoted text, escapes and [brackets] taken out: what is left decides date or number.</summary>
        private static string Bare(string section)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < section.Length; i++)
            {
                char ch = section[i];
                if (ch == '"')
                {
                    int end = section.IndexOf('"', i + 1);
                    i = end < 0 ? section.Length : end;
                }
                else if (ch == '\\' || ch == '_' || ch == '*') i++;
                else if (ch == '[')
                {
                    int end = section.IndexOf(']', i + 1);
                    string inner = end < 0 ? "" : section.Substring(i + 1, end - i - 1).ToLowerInvariant();
                    if (inner == "h" || inner == "hh" || inner == "m" || inner == "mm" || inner == "s" || inner == "ss") sb.Append(inner);
                    i = end < 0 ? section.Length : end;
                }
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        private static bool IsDate(string section)
        {
            string bare = Bare(section).ToLowerInvariant();
            if (bare.IndexOf("general", StringComparison.Ordinal) >= 0) return false;
            foreach (char ch in bare)
                if (ch == 'y' || ch == 'd' || ch == 'h' || ch == 's' || ch == 'm') return true;
            return false;
        }

        public static DateTime Date(double serial, bool date1904)
        {
            if (date1904) return new DateTime(1904, 1, 1).AddDays(serial);
            // Excel counts a 29 February 1900 that never existed
            return (serial < 60 ? new DateTime(1899, 12, 31) : new DateTime(1899, 12, 30)).AddDays(serial);
        }

        private sealed class Tok
        {
            public char Kind;      // y m d h s : date parts, n minutes, L literal, A am/pm, E elapsed, F fraction of a second
            public int Count;
            public string Text;
        }

        private static string FormatDate(double serial, string section, bool date1904, CultureInfo ci)
        {
            var toks = new List<Tok>();
            bool ampm = false;
            for (int i = 0; i < section.Length; i++)
            {
                char ch = section[i];
                char lower = char.ToLowerInvariant(ch);
                if (ch == '"')
                {
                    int end = section.IndexOf('"', i + 1);
                    if (end < 0) end = section.Length;
                    toks.Add(new Tok { Kind = 'L', Text = section.Substring(i + 1, end - i - 1) });
                    i = end;
                }
                else if (ch == '\\' && i + 1 < section.Length) toks.Add(new Tok { Kind = 'L', Text = section[++i].ToString() });
                else if (ch == '_' && i + 1 < section.Length)
                {
                    i++;
                    toks.Add(new Tok { Kind = 'L', Text = " " });
                }
                else if (ch == '*' && i + 1 < section.Length) i++;
                else if (ch == '[')
                {
                    int end = section.IndexOf(']', i + 1);
                    if (end < 0) break;
                    string inner = section.Substring(i + 1, end - i - 1);
                    string low = inner.ToLowerInvariant();
                    if (low == "h" || low == "hh" || low == "m" || low == "mm" || low == "s" || low == "ss")
                        toks.Add(new Tok { Kind = 'E', Text = low.Substring(0, 1), Count = low.Length });
                    else if (inner.StartsWith("$", StringComparison.Ordinal))
                    {
                        int dash = inner.IndexOf('-');
                        string sym = dash < 0 ? inner.Substring(1) : inner.Substring(1, dash - 1);
                        if (sym.Length > 0) toks.Add(new Tok { Kind = 'L', Text = sym });
                    }
                    i = end;
                }
                else if (string.Compare(section, i, "AM/PM", 0, 5, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    toks.Add(new Tok { Kind = 'A', Count = 2 });
                    ampm = true;
                    i += 4;
                }
                else if (string.Compare(section, i, "A/P", 0, 3, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    toks.Add(new Tok { Kind = 'A', Count = 1 });
                    ampm = true;
                    i += 2;
                }
                else if (lower == 'y' || lower == 'm' || lower == 'd' || lower == 'h' || lower == 's')
                {
                    int n = 1;
                    while (i + 1 < section.Length && char.ToLowerInvariant(section[i + 1]) == lower)
                    {
                        n++;
                        i++;
                    }
                    toks.Add(new Tok { Kind = lower, Count = n });
                }
                else if (ch == '.' && i + 1 < section.Length && section[i + 1] == '0' && toks.Count > 0 && toks[toks.Count - 1].Kind == 's')
                {
                    int n = 0;
                    while (i + 1 < section.Length && section[i + 1] == '0')
                    {
                        n++;
                        i++;
                    }
                    toks.Add(new Tok { Kind = 'F', Count = n });
                }
                else toks.Add(new Tok { Kind = 'L', Text = ch.ToString() });
            }

            // m is minutes straight after hours or straight before seconds, month otherwise
            var parts = toks.Where(t => t.Kind != 'L' && t.Kind != 'A').ToList();
            for (int i = 0; i < parts.Count; i++)
            {
                if (parts[i].Kind != 'm' || parts[i].Count > 2) continue;
                bool afterHour = i > 0 && (parts[i - 1].Kind == 'h' || (parts[i - 1].Kind == 'E' && parts[i - 1].Text == "h"));
                bool beforeSecond = i + 1 < parts.Count && parts[i + 1].Kind == 's';
                if (afterHour || beforeSecond) parts[i].Kind = 'n';
            }

            bool fraction = toks.Any(t => t.Kind == 'F');
            DateTime dt = Date(serial, date1904);
            if (!fraction) dt = new DateTime(dt.Ticks - dt.Ticks % TimeSpan.TicksPerSecond).AddSeconds(dt.Millisecond >= 500 ? 1 : 0);
            double totalSeconds = Math.Round(serial * 86400.0, fraction ? 3 : 0);

            var sb = new StringBuilder();
            foreach (Tok t in toks)
            {
                switch (t.Kind)
                {
                    case 'L': sb.Append(t.Text); break;
                    case 'y': sb.Append(t.Count <= 2 ? (dt.Year % 100).ToString("00", ci) : dt.Year.ToString("0000", ci)); break;
                    case 'm':
                        if (t.Count == 1) sb.Append(dt.Month.ToString(ci));
                        else if (t.Count == 2) sb.Append(dt.Month.ToString("00", ci));
                        else if (t.Count == 3) sb.Append(ci.DateTimeFormat.GetAbbreviatedMonthName(dt.Month));
                        else if (t.Count == 4) sb.Append(ci.DateTimeFormat.GetMonthName(dt.Month));
                        else sb.Append(ci.DateTimeFormat.GetMonthName(dt.Month).Substring(0, 1));
                        break;
                    case 'd':
                        if (t.Count == 1) sb.Append(dt.Day.ToString(ci));
                        else if (t.Count == 2) sb.Append(dt.Day.ToString("00", ci));
                        else if (t.Count == 3) sb.Append(ci.DateTimeFormat.GetAbbreviatedDayName(dt.DayOfWeek));
                        else sb.Append(ci.DateTimeFormat.GetDayName(dt.DayOfWeek));
                        break;
                    case 'h':
                    {
                        int hour = ampm ? (dt.Hour % 12 == 0 ? 12 : dt.Hour % 12) : dt.Hour;
                        sb.Append(hour.ToString(t.Count >= 2 ? "00" : "0", ci));
                        break;
                    }
                    case 'n': sb.Append(dt.Minute.ToString(t.Count >= 2 ? "00" : "0", ci)); break;
                    case 's': sb.Append(dt.Second.ToString(t.Count >= 2 ? "00" : "0", ci)); break;
                    case 'F':
                        sb.Append(ci.NumberFormat.NumberDecimalSeparator)
                          .Append(((int)(dt.Millisecond / Math.Pow(10, Math.Max(0, 3 - t.Count)))).ToString(new string('0', Math.Min(3, t.Count)), ci));
                        break;
                    case 'A':
                        sb.Append(t.Count == 2 ? (dt.Hour < 12 ? "AM" : "PM") : (dt.Hour < 12 ? "A" : "P"));
                        break;
                    case 'E':
                    {
                        double total = t.Text == "h" ? Math.Floor(totalSeconds / 3600) : t.Text == "m" ? Math.Floor(totalSeconds / 60) : totalSeconds;
                        sb.Append(total.ToString(t.Count >= 2 ? "00" : "0", ci));
                        break;
                    }
                }
            }
            return sb.ToString();
        }

        private static string FormatNumeric(double value, string section, bool explicitNegative, CultureInfo ci)
        {
            var before = new StringBuilder();
            var after = new StringBuilder();
            var slot = new StringBuilder();
            bool seen = false, closed = false, fraction = false, textOnly = false;
            int percent = 0, scale = 0;

            Action<string> literal = s =>
            {
                if (seen)
                {
                    after.Append(s);
                    closed = true;
                }
                else before.Append(s);
            };

            for (int i = 0; i < section.Length; i++)
            {
                char ch = section[i];
                if (ch == '"')
                {
                    int end = section.IndexOf('"', i + 1);
                    if (end < 0) end = section.Length;
                    literal(section.Substring(i + 1, end - i - 1));
                    i = end;
                }
                else if (ch == '\\' && i + 1 < section.Length) literal(section[++i].ToString());
                else if (ch == '_' && i + 1 < section.Length)
                {
                    i++;
                    // a space the width of the next character: kept only between the number and what follows
                    if (seen && i + 1 < section.Length) literal(" ");
                }
                else if (ch == '*' && i + 1 < section.Length) i++;
                else if (ch == '[')
                {
                    int end = section.IndexOf(']', i + 1);
                    if (end < 0) break;
                    string inner = section.Substring(i + 1, end - i - 1);
                    if (inner.StartsWith("$", StringComparison.Ordinal))
                    {
                        int dash = inner.IndexOf('-');
                        string sym = dash < 0 ? inner.Substring(1) : inner.Substring(1, dash - 1);
                        if (sym.Length > 0) literal(sym);
                    }
                    i = end;
                }
                else if (ch == '0' || ch == '#' || ch == '?')
                {
                    if (closed) continue;
                    slot.Append(ch == '?' ? '#' : ch);
                    seen = true;
                }
                else if (ch == '.')
                {
                    bool digitNext = i + 1 < section.Length && (section[i + 1] == '0' || section[i + 1] == '#' || section[i + 1] == '?');
                    if (!closed && (seen || digitNext))
                    {
                        slot.Append('.');
                        seen = true;
                    }
                    else literal(".");
                }
                else if (ch == ',')
                {
                    if (seen && !closed)
                    {
                        bool digitNext = i + 1 < section.Length && (section[i + 1] == '0' || section[i + 1] == '#' || section[i + 1] == '?');
                        if (digitNext) slot.Append(',');
                        else scale++;
                    }
                    else literal(",");
                }
                else if (ch == '%')
                {
                    percent++;
                    literal("%");
                }
                else if ((ch == 'E' || ch == 'e') && i + 1 < section.Length && (section[i + 1] == '+' || section[i + 1] == '-') && seen && !closed)
                {
                    slot.Append('E').Append(section[i + 1]);
                    i++;
                    while (i + 1 < section.Length && (section[i + 1] == '0' || section[i + 1] == '#' || section[i + 1] == '?'))
                    {
                        slot.Append('0');
                        i++;
                    }
                }
                else if (ch == '/')
                {
                    if (seen) fraction = true;
                    else literal("/");
                }
                else if (ch == '@') textOnly = true;
                else if (string.Compare(section, i, "General", 0, 7, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    literal(General(explicitNegative ? Math.Abs(value) : value, ci));
                    i += 6;
                }
                else literal(ch.ToString());
            }

            if (fraction || textOnly) return General(value, ci);
            if (slot.Length == 0) return before.ToString() + after;

            double x = Math.Abs(value) * Math.Pow(100, percent) / Math.Pow(1000, scale);
            string digits = x.ToString(slot.ToString(), ci);
            bool nonZero = digits.Any(c => c >= '1' && c <= '9');
            string sign = value < 0 && !explicitNegative && nonZero ? "-" : "";
            return sign + before + digits + after;
        }
    }
}
