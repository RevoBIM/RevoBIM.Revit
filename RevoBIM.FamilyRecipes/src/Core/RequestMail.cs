using System;
using System.IO;
using System.Linq;
using System.Text;

namespace RevoBIM.FamilyRecipes.Core
{
    /// <summary>
    /// Writes an unsent email (.eml) that opens as a draft in the user's own mail program. No sign-in, and
    /// nothing is sent until the person presses Send.
    /// </summary>
    public static class RequestMail
    {
        /// <summary>Most mail systems refuse bigger attachments.</summary>
        public const long MaxAttachment = 20L * 1024 * 1024;

        public static string Draft(string folder, string to, FamilyJob job, string package, bool attach)
        {
            var mark = "=_revobim_" + Guid.NewGuid().ToString("N"); var name = Path.GetFileName(package); var b = new StringBuilder();
            b.Append("X-Unsent: 1\r\nTo: ").Append(Line(to)).Append("\r\nSubject: ").Append(Word("Family request: " + job.Name)).Append("\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=\"").Append(mark).Append("\"\r\n\r\n");
            var body = job.RequestedBy + " has requested a Revit family.\r\n\r\nFamily: " + job.Name + "\r\nCategory: " + job.Discipline + " / " + job.Category + "\r\nDescription: " + job.Description.Trim() + "\r\n" +
                (job.WebLink.Length > 0 ? "Web page: " + job.WebLink + "\r\n" : "") + "Family basis: " + Files(job.Basis) + "\r\nSymbols: " + Files(job.Symbols) + "\r\n" +
                (job.SymbolNotes.Trim().Length > 0 ? "Symbol description: " + job.SymbolNotes.Trim() + "\r\n" : "") + "Contact: " + job.RequestedBy + ", " + job.RequestEmail + "\r\n\r\n" +
                (attach ? "The request file is attached. Import it into Revit Family Recipes." : "The request file is saved here:\r\n" + package) + "\r\n";
            b.Append("--").Append(mark).Append("\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Transfer-Encoding: base64\r\n\r\n").Append(Base64(Encoding.UTF8.GetBytes(body))).Append("\r\n");
            if (attach) b.Append("--").Append(mark).Append("\r\nContent-Type: application/octet-stream; name=\"").Append(Word(name)).Append("\"\r\nContent-Transfer-Encoding: base64\r\nContent-Disposition: attachment; filename=\"").Append(Word(name)).Append("\"\r\n\r\n").Append(Base64(File.ReadAllBytes(package))).Append("\r\n");
            b.Append("--").Append(mark).Append("--\r\n");
            Directory.CreateDirectory(folder); var path = Path.Combine(folder, Path.GetFileNameWithoutExtension(package) + ".eml");
            File.WriteAllText(path, b.ToString(), new UTF8Encoding(false)); return path;
        }

        static string Files(System.Collections.Generic.List<Attachment> list) { return list.Count == 0 ? "none" : string.Join(", ", list.Select(a => a.Original ?? a.File)); }
        static string Base64(byte[] data) { return Convert.ToBase64String(data, Base64FormattingOptions.InsertLineBreaks); }
        /// <summary>A line break in a header would let typed text add headers of its own.</summary>
        static string Line(string s) { return new string((s ?? "").Where(c => c >= ' ' && c < 127).ToArray()).Trim(); }
        static string Word(string s)
        {
            s = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray());
            return s.All(c => c < 127 && c != '"') && s.Length < 70 ? s : "=?utf-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(s.Length > 40 ? s.Substring(0, 40) : s)) + "?=";
        }
    }
}
