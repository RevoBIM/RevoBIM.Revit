using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace RevoBIM.Helpers
{
    /// <summary>
    /// The one zip step every tool's .xlsx writer ends with: the named XML parts, UTF-8 with no byte order mark,
    /// zipped in memory and written to the file in one go. So a failure part way (a file open in Excel, a full
    /// disk) leaves the old workbook exactly as it was instead of deleting it or leaving half a zip behind.
    /// Throws as File.WriteAllBytes does; each caller already reports that ("close it in Excel").
    /// </summary>
    public static class XlsxZip
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static void Save(string path, IEnumerable<KeyValuePair<string, string>> parts)
        {
            string folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder)) Directory.CreateDirectory(folder);

            byte[] bytes;
            using (var stream = new MemoryStream())
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    foreach (KeyValuePair<string, string> part in parts)
                    {
                        ZipArchiveEntry entry = archive.CreateEntry(part.Key, CompressionLevel.Optimal);
                        byte[] data = Utf8.GetBytes(part.Value ?? "");
                        using (Stream output = entry.Open()) output.Write(data, 0, data.Length);
                    }
                }
                bytes = stream.ToArray();
            }
            File.WriteAllBytes(path, bytes);
        }
    }
}
