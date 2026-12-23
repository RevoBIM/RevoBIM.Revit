// Drop this file into the Family Catalogue project. It has no other dependencies and works on
// .NET Framework 4.8 and later. It opens the request form that ships with Revit Family Recipes.
//
//   var hook = new FamilyRequestHook { ExePath = @"...\RevitFamilyRecipes.exe", SendTo = "you@company.com" };
//   var result = await hook.OpenAsync(this, userName, userEmail);
//   if (result.Sent) StatusText.Text = result.Family + " requested.";
//
// Copy the whole App folder of Revit Family Recipes beside the Catalogue, for example into a "Request" subfolder.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;

namespace RevoBIM.Catalogue
{
    public sealed class FamilyRequestResult
    {
        /// <summary>False when the person closed the form. True once the request file has been written.</summary>
        public bool Sent;
        public string File = "", EmailDraft = "", Family = "";
    }

    public sealed class FamilyRequestHook
    {
        /// <summary>Defaults to Request\RevitFamilyRecipes.exe beside the Catalogue.</summary>
        public string ExePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Request", "RevitFamilyRecipes.exe");
        /// <summary>Who requests go to. An email draft opens for the person to send. Empty means no email.</summary>
        public string SendTo = "";
        /// <summary>A shared folder, such as one in Desktop Connector. When set, the file goes there and the email says so. When empty, the file is attached to the email.</summary>
        public string SharedFolder = "";
        /// <summary>dark, light or auto.</summary>
        public string Theme = "auto";

        Process _open;

        public async Task<FamilyRequestResult> OpenAsync(Window owner, string userName, string userEmail)
        {
            if (_open != null && !_open.HasExited) return new FamilyRequestResult(); // one form at a time
            if (!File.Exists(ExePath)) throw new FileNotFoundException("The family request form was not found.", ExePath);
            var answer = Path.Combine(Path.GetTempPath(), "RevoBIM_request_" + Guid.NewGuid().ToString("N") + ".json");
            var args = new StringBuilder("--request");
            foreach (var p in new[] { new[] { "--name", userName }, new[] { "--email", userEmail }, new[] { "--to", SendTo }, new[] { "--folder", SharedFolder }, new[] { "--theme", Theme }, new[] { "--result", answer } })
                if (!string.IsNullOrWhiteSpace(p[1])) args.Append(' ').Append(p[0]).Append(' ').Append(Quote(p[1]));
            try
            {
                _open = Process.Start(new ProcessStartInfo(ExePath, args.ToString()) { UseShellExecute = false });
                await Task.Run(() => _open.WaitForExit());
                if (owner != null) owner.Activate();
                return File.Exists(answer) ? Read(File.ReadAllText(answer)) : new FamilyRequestResult();
            }
            finally { try { File.Delete(answer); } catch (IOException) { } }
        }

        static FamilyRequestResult Read(string json)
        {
            return new FamilyRequestResult { Sent = Regex.IsMatch(json, "\"Sent\"\\s*:\\s*true"), File = Text(json, "File"), EmailDraft = Text(json, "EmailDraft"), Family = Text(json, "Family") };
        }
        static string Text(string json, string key)
        {
            var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return m.Success ? Regex.Unescape(m.Groups[1].Value) : "";
        }
        /// <summary>Quotes one argument the way Windows programs read them back.</summary>
        static string Quote(string s) { return "\"" + Regex.Replace(Regex.Replace(s, "(\\\\*)\"", "$1$1\\\""), "(\\\\+)$", "$1$1") + "\""; }
    }
}
