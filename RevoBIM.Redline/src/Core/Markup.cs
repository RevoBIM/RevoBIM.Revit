using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;

namespace RevoBIM.Redline.Core
{
    public enum MarkKind { Cloud, Arrow, Line, Rectangle, Ellipse, Polyline, Polygon, Pen, Highlight, Text, Callout }

    /// <summary>
    /// One markup. Never changed once made: an edit is a new one with the same Id, which is what makes undo simple. Points are in page coordinates, so they mean the same whatever the zoom or rotation.
    /// Rectangle, Ellipse, Highlight and Text have two opposite corners. Callout has what it points at, then two corners. The others have their points in order.
    /// </summary>
    public sealed record Markup
    {
        public string Id { get; init; } = Guid.NewGuid().ToString(); public MarkKind Kind { get; init; } public int Page { get; init; } public Point[] Points { get; init; } = [];
        public Rgb Colour { get; init; } = new(0.86, 0.12, 0.12); public double Width { get; init; } = 2; public Rgb? Fill { get; init; } public double Opacity { get; init; } = 1;
        /// <summary>What Text and Callout say.</summary>
        public string Words { get; init; } = "";
        /// <summary>Letter height for words, and the size of a cloud's bumps. Points.</summary>
        public double Size { get; init; } = 14;
        public string Comment { get; init; } = ""; public string Author { get; init; } = ""; public DateTime Made { get; init; } = DateTime.UtcNow;
        public bool Wordy => Kind is MarkKind.Text or MarkKind.Callout;
        /// <summary>Set by two corners, the last two points.</summary>
        public bool Boxed => Kind is MarkKind.Rectangle or MarkKind.Ellipse or MarkKind.Highlight || Wordy;
        public bool Fillable => Kind is MarkKind.Rectangle or MarkKind.Ellipse or MarkKind.Polygon or MarkKind.Cloud || Wordy;
    }

    /// <param name="Index">Its place in the page's list, for switching it off.</param>
    /// <summary>A markup some other program put in the file. Shown as the file draws it, and left alone.</summary>
    public sealed record OtherMark(int Page, int Index, string Kind, string Author, string Comment, Rect Box, DateTime? When, string Status, List<Reply> Replies);

    public sealed record MarksRead(List<Markup> Ours, List<OtherMark> Others, Dictionary<string, List<Reply>> Replies);

    public interface IMarkupStore
    {
        /// <summary>Reads the markups in the file and takes Redline's own out of the picture, since the window draws those itself. Not on the UI thread.</summary>
        MarksRead ReadMarkups();
        /// <summary>Checks the new file before it takes the old one's place, and keeps the old one. The drawing is then the file at that path.</summary>
        void SaveMarkups(IReadOnlyList<Markup> marks, string path);
        /// <summary>Leaves these markups of other programs out of the picture, and out of prints. The file is not changed.</summary>
        void HideOthers(IReadOnlyCollection<(int Page, int Index)> which);
        /// <summary>A copy in memory with the markups in it, for printing, without the ones that are hidden.</summary>
        IReviewDocument With(IReadOnlyList<Markup> marks);
    }

    /// <summary>A drawing's markups, with undo. Dirty is worked out from the list itself, so undoing back to what was saved counts as saved.</summary>
    public sealed class MarkList
    {
        readonly List<(IReadOnlyList<Markup> List, string Name, Rect? Space)> _past = [], _future = []; IReadOnlyList<Markup> _saved = []; Rect? _savedSpace;
        /// <summary>The page's box, for a snip whose page can be made bigger. Undone and saved with the markups.</summary>
        public Rect? Space { get; private set; }
        public IReadOnlyList<Markup> Now { get; private set; }
        public MarkList() => Now = _saved;
        public bool Dirty => !ReferenceEquals(Now, _saved) || Space != _savedSpace; public string? CanUndo => _past.Count > 0 ? _past[^1].Name : null; public string? CanRedo => _future.Count > 0 ? _future[^1].Name : null;

        public void Begin(IReadOnlyList<Markup> list, Rect? space = null) { Now = _saved = list; Space = _savedSpace = space; _past.Clear(); _future.Clear(); }
        public void Do(string name, IEnumerable<Markup> next) => Do(name, next.ToList(), Space);
        public void Grow(string name, Rect space) => Do(name, Now, space);
        void Do(string name, IReadOnlyList<Markup> list, Rect? space) { _past.Add((Now, name, Space)); Space = space; if (_past.Count > 300) _past.RemoveAt(0); _future.Clear(); Now = list; }
        public string? Undo() => Step(_past, _future);
        public string? Redo() => Step(_future, _past);
        string? Step(List<(IReadOnlyList<Markup> List, string Name, Rect? Space)> from, List<(IReadOnlyList<Markup> List, string Name, Rect? Space)> to) { if (from.Count == 0) return null; var (list, name, space) = from[^1]; from.RemoveAt(from.Count - 1); to.Add((Now, name, Space)); Now = list; Space = space; return name; }
        public void Saved(IReadOnlyList<Markup> list, Rect? space = null) { _saved = list; _savedSpace = space; }

        public void Add(Markup m) => Do("Draw " + m.Kind.ToString().ToLowerInvariant(), Now.Append(m));
        public void Swap(string name, IReadOnlyCollection<Markup> changed) { var by = changed.ToDictionary(m => m.Id); Do(name, Now.Select(m => by.GetValueOrDefault(m.Id, m))); }
        public void Remove(IReadOnlyCollection<string> ids) => Do("Delete", Now.Where(m => !ids.Contains(m.Id)));
    }

    /// <summary>A markup as a line of text, for inside the PDF and for the recovery file. What is read is not trusted: anything odd gives nothing.</summary>
    public static class MarkJson
    {
        sealed record Kept(int V, string Id, string K, int G, double[] P, double[] C, double W, double[]? F, double O, string T, double S, string N, string A, DateTime D);
        static double[] Of(Rgb c) => [c.R, c.G, c.B];

        public static string Write(Markup m) => JsonSerializer.Serialize(new Kept(1, m.Id, m.Kind.ToString(), m.Page, m.Points.SelectMany(p => new[] { p.X, p.Y }).ToArray(), Of(m.Colour), m.Width, m.Fill is { } f ? Of(f) : null, m.Opacity, m.Words, m.Size, m.Comment, m.Author, m.Made));

        public static Markup? Read(string text)
        {
            Kept? k; try { k = JsonSerializer.Deserialize<Kept>(text); } catch (JsonException) { return null; }
            if (k is not { V: 1, P: not null, C.Length: 3, Id.Length: > 0 and < 200, F: null or { Length: 3 } } || !Enum.TryParse<MarkKind>(k.K, out var kind) || !Enum.IsDefined(kind)) return null;
            if (k.P.Length % 2 != 0 || k.P.Length > 400000 || k.P.Any(n => !double.IsFinite(n) || Math.Abs(n) > 1e6)) return null;
            var points = Enumerable.Range(0, k.P.Length / 2).Select(i => new Point(k.P[i * 2], k.P[i * 2 + 1])).ToArray(); var m = new Markup { Kind = kind }; var least = kind is MarkKind.Callout or MarkKind.Polygon or MarkKind.Cloud ? 3 : 2;
            if (points.Length < least || (m.Boxed || kind is MarkKind.Line or MarkKind.Arrow) && points.Length != least) return null;
            if (!(k.W is >= 0 and <= 200) || !(k.S is >= 1 and <= 1000) || !(k.O is > 0 and <= 1) || k.G < 0 || k.C.Concat(k.F ?? []).Any(c => !(c is >= 0 and <= 1))) return null;
            return m with { Id = k.Id, Page = k.G, Points = points, Colour = new Rgb(k.C[0], k.C[1], k.C[2]), Width = k.W, Fill = k.F is { } f ? new Rgb(f[0], f[1], f[2]) : null, Opacity = k.O, Words = k.T ?? "", Size = k.S, Comment = k.N ?? "", Author = k.A ?? "", Made = k.D };
        }
    }

    /// <summary>Unsaved markups, kept beside the settings while there are any, so a crash loses little.</summary>
    public static class Recovery
    {
        static string FileFor(string drawing) => Path.Combine(AppInfo.Home, "Redline", "Recovery", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(drawing.ToLowerInvariant())))[..24] + ".txt");

        public static void Write(string drawing, IReadOnlyList<Markup> marks) { var f = FileFor(drawing); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllLines(f + ".part", new[] { drawing }.Concat(marks.Select(MarkJson.Write))); File.Move(f + ".part", f, true); }
        public static List<Markup>? Read(string drawing) { var f = FileFor(drawing); return File.Exists(f) ? File.ReadLines(f).Skip(1).Select(MarkJson.Read).OfType<Markup>().ToList() : null; }
        public static void Forget(string drawing) { try { File.Delete(FileFor(drawing)); } catch (DirectoryNotFoundException) { } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("recovery", ex); } }
    }
}
