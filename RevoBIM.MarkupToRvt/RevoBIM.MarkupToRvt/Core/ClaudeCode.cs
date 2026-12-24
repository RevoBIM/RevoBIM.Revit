using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

#pragma warning disable CS0649 // filled when they are read from JSON

namespace RevoBIM.MarkupToRvt.Core
{
    /// <summary>
    /// Runs the Claude Code that is installed and signed in on this computer. The app never sees, asks for or keeps the login. Claude can only
    /// read files, only in the folder it is given, and with none of the user's own settings, plugins or servers.
    /// </summary>
    internal static class ClaudeCode
    {
        /// <summary>Set by the checks: another program to run in its place, and what goes before its arguments.</summary>
        internal static string StandIn;
        internal static string[] Before = new string[0];

        internal enum Ready { Yes, Missing, SignedOut, Unknown }

        internal sealed class Trouble : Exception { internal Trouble(string text) : base(text) { } }

        [DataContract]
        private sealed class Status { [DataMember(Name = "loggedIn")] internal bool LoggedIn; }

        [DataContract]
        internal sealed class Usage
        {
            [DataMember(Name = "input_tokens")] internal long In;
            [DataMember(Name = "cache_creation_input_tokens")] internal long Kept;
            [DataMember(Name = "cache_read_input_tokens")] internal long Again;
            [DataMember(Name = "output_tokens")] internal long Out;
            internal long All { get { return In + Kept + Again + Out; } }
        }

        [DataContract]
        private sealed class Envelope<T>
        {
            [DataMember(Name = "is_error")] internal bool IsError;
            [DataMember(Name = "subtype")] internal string Subtype;
            [DataMember(Name = "result")] internal string Result;
            [DataMember(Name = "structured_output")] internal T Answer;
            [DataMember(Name = "usage")] internal Usage Usage;
        }

        internal static string Find()
        {
            if (StandIn != null) return StandIn.Length > 0 ? StandIn : null;
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (string folder in new[] { Path.Combine(home, ".local", "bin") }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';')))
            {
                string at = folder.Trim().Trim('"');
                if (at.Length == 0 || at.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathRooted(at)) continue;
                string file = Path.Combine(at, "claude.exe");
                if (File.Exists(file)) return file;
            }
            return null;
        }

        /// <summary>Is it there, and signed in? Asks Claude Code itself; nothing of the account is kept.</summary>
        internal static async Task<Ready> Look()
        {
            string exe = Find();
            if (exe == null) return Ready.Missing;
            try
            {
                using (var stop = new CancellationTokenSource(30000))
                {
                    Said said = await Run(exe, new[] { "auth", "status" }, Path.GetTempPath(), "", stop.Token);
                    Status status = Json<Status>(said.Out);
                    return status == null ? Ready.Unknown : status.LoggedIn ? Ready.Yes : Ready.SignedOut;
                }
            }
            catch (Exception error) when (error is OperationCanceledException || error is System.ComponentModel.Win32Exception || error is IOException) { return Ready.Unknown; }
        }

        /// <summary>Opens Claude Code's own sign-in, in a window of its own.</summary>
        internal static void SignIn() { using (Process.Start(new ProcessStartInfo(Find(), "auth login") { UseShellExecute = true })) { } }

        /// <summary>Asks one thing about the pictures in a folder, and gets an answer of the given shape.</summary>
        internal static async Task<KeyValuePair<T, Usage>> Ask<T>(string folder, string system, string prompt, string schema, string model, CancellationToken stop) where T : class
        {
            string exe = Find();
            if (exe == null) throw new Trouble("Claude Code is not installed on this computer.");
            var words = new List<string>
            {
                "-p", "--output-format", "json", "--json-schema", schema, "--system-prompt", system, "--tools", "Read", "--restricted", "--permission-mode", "dontAsk",
                "--strict-mcp-config", "--disable-slash-commands", "--no-session-persistence",
            };
            if (!string.IsNullOrEmpty(model)) { words.Add("--model"); words.Add(model); }
            Said said;
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                limit.CancelAfter(TimeSpan.FromMinutes(10));
                try { said = await Run(exe, words, folder, prompt, limit.Token); }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new Trouble("Claude took more than ten minutes, so it was stopped."); }
                catch (System.ComponentModel.Win32Exception error) { throw new Trouble("Claude Code could not be started: " + error.Message); }
            }
            Envelope<T> envelope = Json<Envelope<T>>(said.Out);
            if (envelope == null)
            {
                string why = Short(said.Error.Trim().Length > 0 ? said.Error : said.Out);
                if (why.IndexOf("unknown option", StringComparison.OrdinalIgnoreCase) >= 0) throw new Trouble("This Claude Code is too old for the app. Run \"claude update\" in a terminal, then try again.");
                throw new Trouble("Claude Code gave no answer. " + why);
            }
            if (envelope.IsError || envelope.Subtype != null && envelope.Subtype != "success") throw new Trouble("Claude Code could not do it: " + Short(string.IsNullOrWhiteSpace(envelope.Result) ? envelope.Subtype : envelope.Result));
            T answer = envelope.Answer ?? Json<T>(Inner(envelope.Result));
            if (answer == null) throw new Trouble("Claude's answer was not in the form that was asked for. Try again.");
            return new KeyValuePair<T, Usage>(answer, envelope.Usage ?? new Usage());
        }

        /// <summary>The answer when it came as words round some JSON.</summary>
        private static string Inner(string text)
        {
            int from = (text ?? "").IndexOf('{'), to = (text ?? "").LastIndexOf('}');
            return from < 0 || to < from ? "" : text.Substring(from, to - from + 1);
        }

        private static string Short(string text) { text = (text ?? "").Replace("\r", "").Replace("\n", " ").Trim(); return text.Length > 300 ? text.Substring(0, 300) + "..." : text; }

        private static T Json<T>(string text) where T : class
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try { using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(text.Trim()))) return new DataContractJsonSerializer(typeof(T)).ReadObject(stream) as T; }
            catch (SerializationException) { return null; }
        }

        private struct Said { internal string Out, Error; }

        private static async Task<Said> Run(string exe, IEnumerable<string> arguments, string folder, string input, CancellationToken stop)
        {
            var start = new ProcessStartInfo(exe, string.Join(" ", Before.Concat(arguments).Select(Quote)))
            {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            // The plan that is signed in is what is used, never a key that happens to be set. The rest is what a Claude Code this app was started from leaves behind.
            foreach (string name in new[] { "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_CHILD_SESSION", "CLAUDE_CODE_SESSION_ID", "CLAUDE_CODE_SIMPLE" }) start.EnvironmentVariables.Remove(name);
            start.EnvironmentVariables["CLAUDE_CODE_DISABLE_CLAUDE_MDS"] = "1";
            stop.ThrowIfCancellationRequested();
            using (Process process = Process.Start(start))
            using (stop.Register(() => { try { process.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }))
            {
                Task<string> said = process.StandardOutput.ReadToEndAsync(), wrong = process.StandardError.ReadToEndAsync();
                try
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(input);
                    await process.StandardInput.BaseStream.WriteAsync(bytes, 0, bytes.Length);
                    process.StandardInput.Close();
                }
                catch (IOException) { } // it stopped early: what it said tells why
                var result = new Said { Out = await said, Error = await wrong };
                await Task.Run(() => process.WaitForExit());
                stop.ThrowIfCancellationRequested();
                return result;
            }
        }

        /// <summary>One argument as Windows programs read them.</summary>
        internal static string Quote(string text)
        {
            if (text.Length > 0 && text.IndexOfAny(new[] { ' ', '\t', '\n', '"' }) < 0) return text;
            var made = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in text)
            {
                if (c == '\\') { slashes++; continue; }
                made.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
                slashes = 0;
            }
            return made.Append('\\', slashes * 2).Append('"').ToString();
        }
    }
}
