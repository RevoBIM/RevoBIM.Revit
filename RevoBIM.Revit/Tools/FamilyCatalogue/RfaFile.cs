using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RevoBIM.Tools.FamilyCatalogue
{
    /// <summary>
    /// Reads two things out of a Revit family file without Revit: the preview image Revit stores in it (the clean thumbnail
    /// the Harvester saved) and the Revit version it was saved in. An .rfa is an OLE compound file; the image is the PNG in
    /// its "RevitPreview4.0" stream and the version is text in "BasicFileInfo". No Revit references.
    /// </summary>
    public static class RfaFile
    {
        private const uint EndOfChain = 0xFFFFFFFE;
        private const uint MaxRegular = 0xFFFFFFFA;
        private static readonly byte[] Magic = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
        private static readonly byte[] PngStart = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly byte[] PngEnd = { 0x49, 0x45, 0x4E, 0x44 }; // IEND

        /// <summary>The preview as PNG bytes; null when the file has none or is not a family file.</summary>
        public static byte[] ReadPreviewPng(string path)
        {
            byte[] stream = new Compound(ReadAll(path)).Stream("RevitPreview4.0");
            if (stream == null) return null;
            int start = IndexOf(stream, PngStart, 0);
            if (start < 0) return null;
            int end = IndexOf(stream, PngEnd, start);
            int length = end < 0 ? stream.Length - start : Math.Min(stream.Length, end + 8) - start; // IEND + its CRC
            var png = new byte[length];
            Buffer.BlockCopy(stream, start, png, 0, length);
            return png;
        }

        /// <summary>The Revit version the file was saved in (2024); 0 when it cannot be told.</summary>
        public static int ReadRevitYear(string path)
        {
            byte[] stream = new Compound(ReadAll(path)).Stream("BasicFileInfo");
            if (stream == null) return 0;
            foreach (Encoding encoding in new[] { Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF8 })
            {
                string text = encoding.GetString(stream);
                Match m = Regex.Match(text, @"Format:\s*(\d{4})");
                if (!m.Success) m = Regex.Match(text, @"Autodesk Revit (\d{4})");
                int year;
                if (m.Success && int.TryParse(m.Groups[1].Value, out year)) return year;
            }
            return 0;
        }

        /// <summary>
        /// The "PartAtom" stream: the XML Revit writes into every family file, with the family's own parameters and each
        /// type's parameters and values as text. Null when the file has none.
        /// </summary>
        public static string ReadPartAtom(string path)
        {
            byte[] stream = new Compound(ReadAll(path)).Stream("PartAtom");
            if (stream == null) return null;
            string text = Encoding.UTF8.GetString(stream);
            int start = text.IndexOf("<entry", StringComparison.Ordinal);
            int end = text.LastIndexOf("</entry>", StringComparison.Ordinal);
            return start < 0 || end < start ? null : text.Substring(start, end + 8 - start);
        }

        /// <summary>
        /// The preview from the per-user cache, read out of the family and cached on the first call. The cache key is the
        /// path, size and date of the file, so a republished family gets a new image. Null when there is none.
        /// </summary>
        public static byte[] CachedPreview(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;

            string key;
            using (SHA1 sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(path.ToLowerInvariant() + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks));
                var sb = new StringBuilder(40);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                key = sb.ToString();
            }

            string cached = Path.Combine(FcCore.ThumbDir(), key + ".png");
            string none = Path.Combine(FcCore.ThumbDir(), key + ".none");
            try
            {
                if (File.Exists(cached)) return File.ReadAllBytes(cached);
                if (File.Exists(none)) return null;
            }
            catch (Exception)
            {
                // a locked cache file: read the family instead
            }

            byte[] png = ReadPreviewPng(path);
            try
            {
                Directory.CreateDirectory(FcCore.ThumbDir());
                if (png != null) File.WriteAllBytes(cached, png);
                else File.WriteAllBytes(none, new byte[0]);
            }
            catch (Exception)
            {
                // no cache this time
            }
            return png;
        }

        private static byte[] ReadAll(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var data = new byte[fs.Length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = fs.Read(data, read, data.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                return data;
            }
        }

        private static int IndexOf(byte[] data, byte[] pattern, int from)
        {
            for (int i = from; i <= data.Length - pattern.Length; i++)
            {
                int k = 0;
                while (k < pattern.Length && data[i + k] == pattern[k]) k++;
                if (k == pattern.Length) return i;
            }
            return -1;
        }

        /// <summary>Just enough of the compound file format (MS-CFB) to read a named stream.</summary>
        private sealed class Compound
        {
            private readonly byte[] data;
            private readonly bool valid;
            private readonly int sectorSize;
            private readonly int miniSize;
            private readonly uint miniCutoff;
            private readonly uint[] fat;
            private readonly uint[] miniFat;
            private readonly byte[] directory;
            private byte[] miniStream;

            public Compound(byte[] data)
            {
                this.data = data;
                if (data.Length < 512) return;
                for (int i = 0; i < Magic.Length; i++)
                    if (data[i] != Magic[i]) return;

                sectorSize = 1 << U16(0x1E);
                miniSize = 1 << U16(0x20);
                if (sectorSize < 512 || sectorSize > 65536 || miniSize < 8 || miniSize > sectorSize) return;
                uint firstDir = U32(0x30);
                miniCutoff = U32(0x38);
                uint firstMiniFat = U32(0x3C);
                uint firstDifat = U32(0x44);

                // the FAT's own sectors: 109 in the header, the rest chained through DIFAT sectors
                var fatSectors = new List<uint>();
                for (int i = 0; i < 109; i++)
                {
                    uint s = U32(0x4C + i * 4);
                    if (s <= MaxRegular) fatSectors.Add(s);
                }
                uint difat = firstDifat;
                int guard = 0;
                while (difat <= MaxRegular && guard++ < 4096)
                {
                    long at = Offset(difat);
                    if (at + sectorSize > data.Length) break;
                    int perSector = sectorSize / 4 - 1;
                    for (int i = 0; i < perSector; i++)
                    {
                        uint s = U32((int)at + i * 4);
                        if (s <= MaxRegular) fatSectors.Add(s);
                    }
                    difat = U32((int)at + perSector * 4);
                }

                var entries = new List<uint>();
                foreach (uint s in fatSectors)
                {
                    long at = Offset(s);
                    if (at + sectorSize > data.Length) continue;
                    for (int i = 0; i < sectorSize / 4; i++) entries.Add(U32((int)at + i * 4));
                }
                fat = entries.ToArray();

                directory = Chain(firstDir, long.MaxValue);
                byte[] mf = Chain(firstMiniFat, long.MaxValue);
                miniFat = new uint[mf.Length / 4];
                for (int i = 0; i < miniFat.Length; i++) miniFat[i] = BitConverter.ToUInt32(mf, i * 4);
                valid = directory.Length >= 128;
            }

            private int U16(int at) { return BitConverter.ToUInt16(data, at); }
            private uint U32(int at) { return BitConverter.ToUInt32(data, at); }
            private long Offset(uint sector) { return ((long)sector + 1) * sectorSize; }

            /// <summary>The sectors of a chain, joined and cut to size.</summary>
            private byte[] Chain(uint start, long size)
            {
                using (var ms = new MemoryStream())
                {
                    uint s = start;
                    int guard = 0;
                    while (s <= MaxRegular && s < fat.Length && guard++ <= fat.Length && ms.Length < size)
                    {
                        long at = Offset(s);
                        if (at >= data.Length) break;
                        ms.Write(data, (int)at, (int)Math.Min(sectorSize, data.Length - at));
                        s = fat[s];
                    }
                    byte[] all = ms.ToArray();
                    if (all.Length <= size) return all;
                    var cut = new byte[size];
                    Buffer.BlockCopy(all, 0, cut, 0, (int)size);
                    return cut;
                }
            }

            private byte[] MiniChain(uint start, long size)
            {
                using (var ms = new MemoryStream())
                {
                    uint s = start;
                    int guard = 0;
                    while (s <= MaxRegular && s < miniFat.Length && guard++ <= miniFat.Length && ms.Length < size)
                    {
                        long at = (long)s * miniSize;
                        if (at >= miniStream.Length) break;
                        ms.Write(miniStream, (int)at, (int)Math.Min(miniSize, miniStream.Length - at));
                        s = miniFat[s];
                    }
                    byte[] all = ms.ToArray();
                    if (all.Length <= size) return all;
                    var cut = new byte[size];
                    Buffer.BlockCopy(all, 0, cut, 0, (int)size);
                    return cut;
                }
            }

            /// <summary>A stream by name, wherever it sits in the file; null when there is none.</summary>
            public byte[] Stream(string name)
            {
                if (!valid) return null;
                for (int e = 0; e + 128 <= directory.Length; e += 128)
                {
                    int nameBytes = BitConverter.ToUInt16(directory, e + 0x40);
                    byte type = directory[e + 0x42];
                    if (type != 2 || nameBytes < 2 || nameBytes > 64) continue;
                    string entry = Encoding.Unicode.GetString(directory, e, nameBytes - 2);
                    if (!string.Equals(entry, name, StringComparison.OrdinalIgnoreCase)) continue;

                    uint start = BitConverter.ToUInt32(directory, e + 0x74);
                    long size = (long)(BitConverter.ToUInt64(directory, e + 0x78) & 0x7FFFFFFF);
                    if (size >= miniCutoff) return Chain(start, size);

                    if (miniStream == null)
                    {
                        // the root entry (the first) holds the mini stream that small streams are packed into
                        uint rootStart = BitConverter.ToUInt32(directory, 0x74);
                        long rootSize = (long)(BitConverter.ToUInt64(directory, 0x78) & 0x7FFFFFFF);
                        miniStream = Chain(rootStart, rootSize);
                    }
                    return MiniChain(start, size);
                }
                return null;
            }
        }
    }

    /// <summary>One parameter as a family file states it: its name, its value as text, and the units when it has them.</summary>
    public sealed class RfaParam
    {
        public string Group { get; set; }
        public string Name { get; set; }
        public string Value { get; set; }
        public string Units { get; set; }
        /// <summary>Length, Text, Yes/No, Material ...; empty when the file does not say.</summary>
        public string Kind { get; set; }
        /// <summary>system, shared or custom (a family parameter).</summary>
        public string Source { get; set; }

        /// <summary>The value as it is shown: with its units, and a dash for nothing.</summary>
        public string Shown
        {
            get
            {
                string v = (Value ?? "").Trim();
                if (v.Length == 0) return "-";
                return string.IsNullOrEmpty(Units) ? v : v + " " + Units;
            }
        }
    }

    public sealed class RfaType
    {
        public string Name { get; set; }
        public List<RfaParam> Parameters { get; } = new List<RfaParam>();
    }

    /// <summary>What a family file says about itself without Revit: its types with their parameters, and the family's own.</summary>
    public sealed class RfaFacts
    {
        public List<RfaType> Types { get; } = new List<RfaType>();
        public List<RfaParam> Family { get; } = new List<RfaParam>();

        public RfaType Find(string type)
        {
            foreach (RfaType t in Types)
                if (string.Equals(t.Name, (type ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return t;
            return null;
        }
    }

    public static class RfaTypes
    {
        private const string Atom = "urn:schemas-autodesk-com:partatom";

        /// <summary>The types and parameters in a family file; empty when it has no part atom or it cannot be read.</summary>
        public static RfaFacts Read(string path)
        {
            try
            {
                return Parse(RfaFile.ReadPartAtom(path));
            }
            catch (Exception err)
            {
                FcCore.Log("part atom '" + path + "': " + err.Message);
                return new RfaFacts();
            }
        }

        public static RfaFacts Parse(string xml)
        {
            var facts = new RfaFacts();
            if (string.IsNullOrWhiteSpace(xml)) return facts;
            XElement root = XDocument.Parse(xml).Root;
            if (root == null) return facts;

            // the family's own parameters: features / feature / group / <parameter>
            foreach (XElement group in root.Descendants(XName.Get("group", Atom)))
            {
                string title = (string)group.Element(XName.Get("title", Atom)) ?? "";
                foreach (XElement p in group.Elements())
                    if (p.Name.NamespaceName != Atom) facts.Family.Add(Param(p, title));
            }

            // each type: family / part, its name in <title>, then one element per parameter
            foreach (XElement part in root.Descendants(XName.Get("part", Atom)))
            {
                var type = new RfaType();
                foreach (XElement p in part.Elements())
                {
                    if (p.Name.LocalName == "title" && type.Name == null) { type.Name = (p.Value ?? "").Trim(); continue; }
                    if (p.Name.NamespaceName == Atom) continue;
                    type.Parameters.Add(Param(p, ""));
                }
                if (!string.IsNullOrEmpty(type.Name)) facts.Types.Add(type);
            }
            return facts;
        }

        private static RfaParam Param(XElement p, string group)
        {
            // the element is named after the parameter; when the name has characters XML cannot carry, displayName has the real one
            string name = (string)p.Attribute("displayName");
            if (string.IsNullOrEmpty(name)) name = p.Name.LocalName;
            return new RfaParam
            {
                Group = group,
                Name = name,
                Value = p.Value,
                Units = (string)p.Attribute("units") ?? "",
                Kind = (string)p.Attribute("typeOfParameter") ?? "",
                Source = (string)p.Attribute("type") ?? "",
            };
        }
    }
}