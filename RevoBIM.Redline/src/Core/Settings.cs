using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace RevoBIM.Redline.Core
{
    public static class AppInfo
    {
        public const string Name = "RevoBIM Redline";
        public static string Version { get; } = typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        /// <summary>REDLINE_HOME lets the bench keep away from the real settings.</summary>
        public static string Home { get; } = Environment.GetEnvironmentVariable("REDLINE_HOME") is { Length: > 0 } h ? h : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM");
    }

    /// <summary>Plain key=value, split on the first =. A line that makes no sense is passed over and that key keeps its default.</summary>
    public sealed class Settings
    {
        const int Now = 1;
        static readonly Dictionary<string, (string Default, Func<string, bool> Good)> Known = new()
        {
            ["theme"] = ("follow", v => v is "follow" or "dark" or "light"), ["paper"] = ("follow", v => v is "original" or "dark" or "follow"), ["invert"] = ("0", v => v is "0" or "1"),
            ["info"] = ("0", v => v is "0" or "1"), ["printer"] = ("", v => true), ["print_paper"] = ("", v => true), ["print_size"] = ("fit", v => v == "fit" || double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 1000),
            ["debug"] = ("1", v => v is "0" or "1"), ["window"] = ("", v => v == "" || v.Split(',') is { Length: 4 } p && p.All(n => double.TryParse(n, System.Globalization.CultureInfo.InvariantCulture, out _))),
            ["panel"] = ("210", v => int.TryParse(v, out var n) && n is >= 0 and <= 800), ["cache_mb"] = ("1024", v => int.TryParse(v, out var n) && n is >= 64 and <= 16384), ["paper_level"] = ("18", v => int.TryParse(v, out var n) && n is >= 0 and <= 80),
            ["ortho"] = ("0", v => v is "0" or "1"), ["polar"] = ("0", v => v is "0" or "1"), ["polar_step"] = ("45", v => v is "90" or "45" or "30" or "22.5" or "15" or "10" or "5"), ["comments_by"] = ("person", v => v is "person" or "date" or "page" or "kind" or "status"), ["comments_order"] = ("new", v => v is "new" or "old" or "page"), ["side_width"] = ("300", v => In(v, 170, 600)), ["panel_open"] = ("1", v => v is "0" or "1"),
            ["keys"] = ("", v => v.Length < 2000), ["cloud_radius"] = ("3", v => In(v, 0.5, 100)), ["snip"] = ("1", v => v is "0" or "1"), ["snip_key"] = ("Ctrl+Shift+F", v => HotKey.Read(v) != null),
            ["author"] = ("", v => v.Length <= 80), ["keep_tool"] = ("0", v => v is "0" or "1"), ["mark_colour"] = ("DC1F1F", Hex), ["mark_light"] = ("FFD400", Hex), ["mark_fill"] = ("0", v => v is "0" or "1"),
            ["mark_width"] = ("2", v => In(v, 0.1, 50)), ["mark_size"] = ("14", v => In(v, 2, 300)), ["mark_solid"] = ("1", v => In(v, 0.05, 1)),
        };
        static bool Hex(string v) => v.Length == 6 && v.All(char.IsAsciiHexDigit);
        static bool In(string v, double least, double most) => double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= least && n <= most;
        readonly Dictionary<string, string> _values = []; readonly List<string> _others = []; readonly string _path;
        public List<string> Recent { get; } = [];

        public Settings(string path)
        {
            _path = path; string[] lines = []; try { if (File.Exists(path)) lines = File.ReadAllLines(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("settings", ex); }
            foreach (var line in lines)
            {
                var at = line.IndexOf('='); if (at < 1) continue; string key = line[..at].Trim(), value = line[(at + 1)..].Trim();
                if (key == "version") continue;
                if (key == "recent") { if (value != "" && Recent.Count < 12) Recent.Add(value); }
                else if (Known.TryGetValue(key, out var k)) { if (k.Good(value)) _values[key] = value; }
                else _others.Add(line); // from a newer version: kept, so going back and forth loses nothing
            }
        }

        /// <summary>The same file read again, for the part of the app that has no window.</summary>
        public static Settings Again(Settings s) => new(s._path);

        public string this[string key] { get => _values.TryGetValue(key, out var v) ? v : Known[key].Default; set { if (Known[key].Good(value)) _values[key] = value; } }

        public void Used(string file) { Recent.RemoveAll(r => string.Equals(r, file, StringComparison.OrdinalIgnoreCase)); Recent.Insert(0, file); if (Recent.Count > 12) Recent.RemoveRange(12, Recent.Count - 12); }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!); var temp = _path + ".part";
                File.WriteAllLines(temp, new[] { "version=" + Now }.Concat(Known.Keys.Select(k => k + "=" + this[k])).Concat(Recent.Select(r => "recent=" + r)).Concat(_others)); File.Move(temp, _path, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("settings", ex); }
        }
    }

    /// <summary>redline_debug.txt. Never throws.</summary>
    public static class Log
    {
        static readonly object Gate = new();
        public static bool On { get; set; } = true;
        public static string FilePath => Path.Combine(AppInfo.Home, "redline_debug.txt");

        public static void Start()
        {
            try { if (new FileInfo(FilePath) is { Exists: true, Length: > 2_000_000 }) File.Move(FilePath, FilePath + ".old", true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Write($"==== {AppInfo.Name} {AppInfo.Version}, {Environment.OSVersion.VersionString}, .NET {Environment.Version}, {Environment.ProcessorCount} processors ====");
        }

        public static void Write(string text) { if (On) Put(text); }
        /// <summary>Errors are written even with Debug off.</summary>
        public static void Error(string where, Exception ex) => Put("ERROR " + where + ": " + ex);

        static void Put(string text)
        {
            try { lock (Gate) { Directory.CreateDirectory(AppInfo.Home); File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ") + text + Environment.NewLine); } }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
