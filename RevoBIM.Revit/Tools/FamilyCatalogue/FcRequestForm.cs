using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

// Shared with the RevoBIM Family Catalogue app (RevoBIM.Catalogue\ compiles this file too): no Revit references.
namespace RevoBIM.Tools.FamilyCatalogue
{
    /// <summary>What the request form answered.</summary>
    public sealed class FcRequestResult
    {
        /// <summary>False when the person closed the form. True once the request file has been written.</summary>
        public bool Sent;
        public string File = "", EmailDraft = "", Family = "";
    }

    /// <summary>
    /// The family request form. It is part of the Revit Family Recipes app (RevoBIM.FamilyRecipes\, opened with --request),
    /// so a request is made, checked and imported by the same code. The form does not let an incomplete request go; it
    /// writes a .familyrequest file and opens an email with it attached, for the person to send.
    /// </summary>
    public static class FcRequestForm
    {
        private static Process open;

        public static string ExePath() { return Path.Combine(FcCore.DataDir(), "FamilyRecipesApp", "RevitFamilyRecipes.exe"); }
        public static bool Installed { get { return File.Exists(ExePath()); } }
        public static bool IsOpen { get { return open != null && !open.HasExited; } }

        /// <summary>Opens the form and waits, without holding up the window, until it is closed.</summary>
        public static async Task<FcRequestResult> OpenAsync(string sendTo, string theme)
        {
            string answer = Path.Combine(Path.GetTempPath(), "RevoBIM_request_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Process form = Process.Start(new ProcessStartInfo(ExePath(), Arguments(sendTo, theme, answer)) { UseShellExecute = false });
                open = form;
                await Task.Run(() => form.WaitForExit());
                if (File.Exists(answer)) return Read(File.ReadAllText(answer));
                // The form always answers, so it never got as far as opening: most likely no .NET 8 desktop runtime.
                throw new InvalidOperationException("the form stopped before it opened (code " + form.ExitCode + ")");
            }
            finally
            {
                try { File.Delete(answer); }
                catch (IOException) { }
            }
        }

        public static string Arguments(string sendTo, string theme, string answer)
        {
            var args = new StringBuilder("--request");
            foreach (string[] pair in new[] { new[] { "--to", sendTo }, new[] { "--theme", theme }, new[] { "--result", answer } })
                if (!string.IsNullOrWhiteSpace(pair[1])) args.Append(' ').Append(pair[0]).Append(' ').Append(Quote(pair[1]));
            return args.ToString();
        }

        public static FcRequestResult Read(string json)
        {
            return new FcRequestResult
            {
                Sent = Regex.IsMatch(json, "\"Sent\"\\s*:\\s*true"), File = Text(json, "File"), EmailDraft = Text(json, "EmailDraft"), Family = Text(json, "Family")
            };
        }

        private static string Text(string json, string key)
        {
            Match m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return m.Success ? Regex.Unescape(m.Groups[1].Value) : "";
        }

        /// <summary>Quotes one argument the way Windows programs read them back.</summary>
        private static string Quote(string s) { return "\"" + Regex.Replace(Regex.Replace(s, "(\\\\*)\"", "$1$1\\\""), "(\\\\+)$", "$1$1") + "\""; }
    }
}
