using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RevoBIM.FamilyRecipes.Core
{
    public sealed class ReadResult { public Recipe Recipe; public double? CostUsd; }

    /// <summary>Turns a job into a recipe. Swap this to use an API key or another route later.</summary>
    public interface IRecipeProvider
    {
        Task<ReadResult> ReadAsync(FamilyJob job, CancellationToken cancel);
    }

    /// <summary>
    /// Runs the Claude Code already installed and signed in on this PC (claude -p).
    /// This tool never sees, stores or asks for the login. Claude gets the Read tool only.
    /// </summary>
    public sealed class ClaudeReader : IRecipeProvider
    {
        readonly JobStore _store; readonly Settings _settings;
        public ClaudeReader(JobStore store, Settings settings) { _store = store; _settings = settings; }

        public static string Find(Settings settings)
        {
            var set = settings["claude_path"];
            if (set.Length > 0) return File.Exists(set) ? set : null;
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')
                .Concat(new[] { Path.Combine(profile, ".local", "bin"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm") });
            foreach (var dir in dirs)
                foreach (var name in new[] { "claude.exe", "claude.cmd" })
                    try
                    {
                        if (dir.Trim().Length == 0) continue;
                        var path = Path.Combine(dir.Trim().Trim('"'), name);
                        if (File.Exists(path)) return path;
                    }
                    catch (ArgumentException) { }
            return null;
        }

        public static string BuildPrompt(FamilyJob job, string sketches = "(none)")
        {
            Func<System.Collections.Generic.List<Attachment>, string, string> files = (list, dir) =>
                list.All(a => a.File.EndsWith(SymbolSketch.Extension)) ? "(none)" : string.Join("\n", list.Where(a => !a.File.EndsWith(SymbolSketch.Extension))
                    .Select(a => DwgImport.Handles(a.File) ? "- " + dir + "/" + a.File + ".png (a picture of the drawing " + a.File + ")" : "- " + dir + "/" + a.File));
            // One pass over the template, so text the user typed is never treated as a placeholder.
            return System.Text.RegularExpressions.Regex.Replace(AppInfo.Resource("prompt.md"), @"\{\{([A-Z]+)\}\}", m =>
            {
                switch (m.Groups[1].Value)
                {
                    case "NAME": return job.Name;
                    case "DISCIPLINE": return job.Discipline;
                    case "CATEGORY": return job.Category;
                    case "BIC": return job.BuiltInCategory;
                    case "DESCRIPTION": return Or(job.Description);
                    case "BASIS": return files(job.Basis, "basis");
                    case "SYMBOLS": return files(job.Symbols, "symbols");
                    case "SKETCHES": return sketches;
                    case "SYMBOLNOTES": return Or(job.SymbolNotes);
                    case "SCHEMA": return AppInfo.Resource("recipe.schema.json");
                    default: return m.Value;
                }
            });
        }
        static string Or(string s) { return string.IsNullOrWhiteSpace(s) ? "(none given)" : s.Trim(); }

        public async Task<ReadResult> ReadAsync(FamilyJob job, CancellationToken cancel)
        {
            var exe = Find(_settings);
            if (exe == null) throw new InvalidOperationException("Claude Code was not found on this PC.");
            var isExe = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            var args = new System.Collections.Generic.List<string>
            { "-p", "--output-format", "json", "--allowedTools", "Read", "--disallowedTools", "Bash,Edit,Write,WebFetch,WebSearch" };
            if (_settings["claude_model"].Length > 0) { args.Add("--model"); args.Add(_settings["claude_model"]); }
            // The schema goes through cmd.exe badly, so .cmd installs rely on the copy in the prompt.
            if (isExe)
            {
                args.Add("--json-schema");
                using (var d = JsonDocument.Parse(AppInfo.Resource("recipe.schema.json"))) args.Add(JsonSerializer.Serialize(d.RootElement));
            }
            var output = await Run(exe, isExe, args, _store.Folder(job), BuildPrompt(job, Sketches.Describe(job, _store)), cancel);
            var result = Unwrap(output);
            Sketches.Into(result.Recipe, job, _store);
            result.Recipe.Save(Path.Combine(_store.Folder(job), "recipe.claude.json"));
            result.Recipe.Save(_store.RecipePath(job));
            return result;
        }

        async Task<string> Run(string exe, bool isExe, System.Collections.Generic.List<string> args, string folder, string prompt, CancellationToken cancel)
        {
            var info = new ProcessStartInfo
            {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            if (isExe) { info.FileName = exe; foreach (var a in args) info.ArgumentList.Add(a); }
            else { info.FileName = "cmd.exe"; info.Arguments = "/d /s /c \"\"" + exe + "\" " + string.Join(" ", args) + "\""; }

            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel))
            using (var p = Process.Start(info))
            {
                limit.CancelAfter(TimeSpan.FromMinutes(_settings.Int("read_timeout_minutes", 15, 1, 120)));
                using (limit.Token.Register(() => { try { p.Kill(true); } catch { } }))
                {
                    var stdout = p.StandardOutput.ReadToEndAsync();
                    var stderr = p.StandardError.ReadToEndAsync();
                    try { await p.StandardInput.WriteAsync(prompt); p.StandardInput.Close(); }
                    catch (IOException) { /* it exited early; the reason is in its output */ }
                    var text = await stdout; var errors = await stderr;
                    await p.WaitForExitAsync();
                    cancel.ThrowIfCancellationRequested();
                    if (limit.IsCancellationRequested) throw new TimeoutException("Claude took too long and was stopped.");
                    if (text.Trim().Length == 0)
                        throw new InvalidOperationException("Claude Code stopped without an answer. " + Short(errors.Trim().Length > 0 ? errors : "Exit code " + p.ExitCode + "."));
                    return text;
                }
            }
        }

        /// <summary>Reads claude's result envelope and the recipe inside it.</summary>
        public static ReadResult Unwrap(string output)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(output); }
            catch (JsonException) { throw new InvalidOperationException("Claude Code said: " + Short(output)); }
            using (doc)
            {
                var e = doc.RootElement;
                if (e.ValueKind == JsonValueKind.Array)
                    e = e.EnumerateArray().LastOrDefault(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("type", out var t) && t.GetString() == "result");
                if (e.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("Claude Code returned no result.");
                JsonElement v;
                var text = e.TryGetProperty("result", out v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
                if (e.TryGetProperty("is_error", out v) && v.ValueKind == JsonValueKind.True)
                    throw new InvalidOperationException("Claude Code reported a problem: " + Short(text));
                var r = new ReadResult();
                if (e.TryGetProperty("total_cost_usd", out v) && v.ValueKind == JsonValueKind.Number) r.CostUsd = v.GetDouble();
                r.Recipe = Recipe.Parse(e.TryGetProperty("structured_output", out v) && v.ValueKind == JsonValueKind.Object ? v.GetRawText() : text);
                return r;
            }
        }

        static string Short(string s) { s = (s ?? "").Trim().Replace("\r", "").Replace("\n", " "); return s.Length > 300 ? s.Substring(0, 300) + "..." : s; }
    }
}
