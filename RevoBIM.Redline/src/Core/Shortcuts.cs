using System;
using System.Collections.Generic;
using System.Linq;

namespace RevoBIM.Redline.Core
{
    /// <param name="Keys">The two letters it starts with, unless Settings says otherwise. Empty for none.</param>
    /// <param name="Also">A key that always works and can't be changed.</param>
    public sealed record Command(string Id, string Name, string Keys, string Tip, string Also = "");

    /// <summary>Everything that can be started with two letters, as in Revit. The letters are Revit's own where it has the same tool.</summary>
    public static class Commands
    {
        public static readonly Command[] All =
        [
            new("select", "Select", "MD", "Click picks, drag moves, the round handles change the shape. Ctrl-click adds, Shift-drag boxes.", "Esc"),
            new("cloud", "Rev cloud", "RC", "Drag a box, or click two corners. Set the arc radius in the bar above the drawing."),
            new("cloudline", "Polyline cloud", "PC", "A rev cloud of any shape. Click each corner, then double-click or press Enter to finish."),
            new("arrow", "Arrow", "AR", "Drag, or click where it starts and then what it points at."),
            new("callout", "Callout", "CL", "Press on what it is about, drag to where the words go, then type."),
            new("text", "Text", "TX", "Click, or drag a box, then type."),
            new("line", "Line", "LI", "Drag, or click both ends. A length can be typed after the first."),
            new("rectangle", "Rectangle", "RT", "Drag, or click two corners. Hold Shift for a square."),
            new("ellipse", "Ellipse", "EL", "Drag, or click two corners. Hold Shift for a circle."),
            new("polyline", "Polyline", "PL", "Click each point, then double-click or press Enter to finish."),
            new("polygon", "Polygon", "PG", "Click each corner, then double-click or press Enter to finish."),
            new("pen", "Pen", "PN", "Draw freehand."),
            new("highlight", "Highlight", "HL", "Drag a box over what matters."),
            new("move", "Move", "MV", "Pick markups, then a base point, then where it goes. A distance can be typed."),
            new("copy", "Copy", "CC", "Pick markups, then a base point, then each place. Escape ends."),
            new("rotate", "Rotate markup", "RO", "Pick markups, then the centre, then click or type the angle."),
            new("scale", "Scale", "RE", "Pick markups, then a base point, then type a scale such as 2."),
            new("mirror", "Mirror", "MM", "Pick markups, then two points of the mirror line. Hold Ctrl to take the original away."),
            new("offset", "Offset", "OF", "Click a markup, then where the copy goes, or type mm on paper."),
            new("trim", "Trim", "TR", "Click the part to take out, between markups that cross it."),
            new("extend", "Extend", "EX", "Click near an end to lengthen it to the next markup."),
            new("join", "Join", "JO", "Makes one polyline of picked lines whose ends touch."),
            new("delete", "Delete", "DE", "Takes off the picked markups.", "Del"),
            new("snip", "Snip", "SN", "Take a picture of part of the screen, then mark it up here, copy it or save it."),
            new("canvas", "Canvas dark or light", "CA", "Changes the drawing between its own paper and dark paper. Only the screen changes, never the file."),
            new("fit", "Fit page", "ZF", "Shows the whole page. Double-clicking the wheel does the same.", "Ctrl+0"),
            new("width", "Fit width", "ZW", "Fills the width of the window.", "Ctrl+2"),
            new("zoom", "Zoom window", "ZR", "Drag a box to zoom to it."),
            new("turn", "Rotate view", "RV", "Turns the view a quarter turn. The file isn't changed.", "Ctrl+R"),
            new("side", "Side panel", "SB", "Folds the panel on the left away, or brings it back."),
            new("info", "Info", "PP", "Properties of the drawing, and anything to be warned about."),
            new("open", "Open", "", "Open PDFs or pictures. They can be dropped on the window too.", "Ctrl+O"),
            new("print", "Print", "", "Print to scale, with the markups that are showing.", "Ctrl+P"),
            new("save", "Save", "", "Save the markups into this PDF. The file as it was is kept in the backups.", "Ctrl+S"),
            new("saveas", "Save as", "", "Save a copy with the markups.", "Ctrl+Shift+S"),
            new("undo", "Undo", "", "Takes back the last change.", "Ctrl+Z"),
            new("redo", "Redo", "", "Does it again.", "Ctrl+Y"),
        ];
    }

    /// <summary>Which letters start which command, and the letters typed so far.</summary>
    public sealed class Shortcuts
    {
        static readonly TimeSpan Wait = TimeSpan.FromSeconds(2);
        readonly Settings _settings; readonly Dictionary<string, string> _keys = []; char? _first; DateTime _when;
        public event Action? Changed;

        public Shortcuts(Settings settings) { _settings = settings; Read(); }

        public string this[string id] => _keys[id];

        /// <summary>Only what differs from the usual is kept. Letters two commands ended up with stay with the first.</summary>
        void Read()
        {
            var own = new Dictionary<string, string>(); foreach (var part in _settings["keys"].Split(',')) if (part.Split(':') is [var id, var keys] && (keys == "" || Good(keys))) own[id] = keys;
            _keys.Clear(); var used = new HashSet<string>(); foreach (var c in Commands.All.OrderBy(c => own.ContainsKey(c.Id) ? 0 : 1)) { var k = own.GetValueOrDefault(c.Id, c.Keys); _keys[c.Id] = k == "" || used.Add(k) ? k : ""; }
        }

        static bool Good(string s) => s.Length == 2 && s.All(char.IsAsciiLetterUpper);

        /// <summary>Changes one. What is wrong with it, or null when it was taken.</summary>
        public string? Set(string id, string keys)
        {
            keys = keys.Trim().ToUpperInvariant(); if (keys != "" && !Good(keys)) return "Type two letters, or leave it empty for no shortcut.";
            if (keys != "" && Commands.All.FirstOrDefault(c => c.Id != id && _keys[c.Id] == keys) is { } other) return $"{keys} is already {other.Name}."; if (_keys[id] == keys) return null; _keys[id] = keys; Keep(); return null;
        }

        public void Usual() { _settings["keys"] = ""; _settings.Save(); Read(); Changed?.Invoke(); }

        void Keep() { _settings["keys"] = string.Join(",", Commands.All.Where(c => _keys[c.Id] != c.Keys).Select(c => c.Id + ":" + _keys[c.Id])); _settings.Save(); Changed?.Invoke(); }

        /// <summary>The first letter, while the second is waited for.</summary>
        public string Typed(DateTime now) => _first is { } c && now - _when < Wait ? c.ToString() : "";

        public void Forget() => _first = null;

        /// <summary>A letter was pressed. Gives the command it completes. Used is false when the letter means nothing here.</summary>
        public (string? Id, bool Used) Press(char letter, DateTime now)
        {
            if (Typed(now) is { Length: 1 } had && _keys.FirstOrDefault(k => k.Value == had + letter) is { Key: { } id }) { _first = null; return (id, true); }
            _first = null; if (!_keys.Values.Any(k => k != "" && k[0] == letter)) return (null, false); _first = letter; _when = now; return (null, true);
        }
    }

    /// <summary>A key that works anywhere in Windows, written as Ctrl+Shift+F.</summary>
    public readonly record struct HotKey(bool Ctrl, bool Shift, bool Alt, bool Win, string Key)
    {
        /// <summary>Null when it isn't one, or is a plain letter, which would stop that letter being typed anywhere.</summary>
        public static HotKey? Read(string text)
        {
            var parts = text.Split('+', StringSplitOptions.TrimEntries); if (parts.Length == 0) return null; bool Has(string s) => parts[..^1].Contains(s, StringComparer.OrdinalIgnoreCase);
            var k = new HotKey(Has("Ctrl"), Has("Shift"), Has("Alt"), Has("Win"), parts[^1].ToUpperInvariant()); if (parts[..^1].Any(p => p.ToLowerInvariant() is not ("ctrl" or "shift" or "alt" or "win")) || k.Code == 0) return null;
            return k.Ctrl || k.Alt || k.Win || k.Key == "PRTSC" || k.Key.Length > 1 && k.Key[0] == 'F' ? k : null;
        }

        /// <summary>Windows' number for the key. 0 for one that isn't known.</summary>
        public int Code => Key.Length == 1 && (Key[0] is >= 'A' and <= 'Z' or >= '0' and <= '9') ? Key[0] : Key == "PRTSC" ? 0x2C : Key.Length > 1 && Key[0] == 'F' && int.TryParse(Key[1..], out var n) && n is >= 1 and <= 24 ? 0x6F + n : 0;
        public int Modifiers => (Alt ? 1 : 0) | (Ctrl ? 2 : 0) | (Shift ? 4 : 0) | (Win ? 8 : 0);
        public override string ToString() => (Ctrl ? "Ctrl+" : "") + (Shift ? "Shift+" : "") + (Alt ? "Alt+" : "") + (Win ? "Win+" : "") + (Key == "PRTSC" ? "PrtSc" : Key);
    }
}
