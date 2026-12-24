using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt.Core
{
    /// <summary>What a comment can ask for.</summary>
    internal static class Act
    {
        internal const string Question = "question", None = "none";
        internal static readonly string[] Names = { "remove", "move", "flip", "resize", "height", "swap", "tag", "look", "add", "check", Question, None };
        internal static readonly string[] Labels = { "Remove", "Move", "Flip", "Change size", "Change height", "Change type or family", "Change tag or text", "Change colour or how it shows", "Add", "Check in the model", "Question", "Not for the model" };
        internal static string Label(string name) { int n = Array.IndexOf(Names, name); return n < 0 ? "" : Labels[n]; }
    }

    /// <summary>What a comment, or a part of one, is taken to mean.</summary>
    [DataContract]
    internal sealed class Proposal
    {
        internal const string Open = "", Accepted = "accepted", Rejected = "rejected";
        [DataMember(Name = "action")] internal string Action = Act.Question;
        [DataMember(Name = "say")] internal string Say = "";
        /// <summary>The Revit elements it is about, by id.</summary>
        [DataMember(Name = "elements")] internal List<long> Elements = new List<long>();
        /// <summary>It is about everything of its kind on the plan, not one place.</summary>
        [DataMember(Name = "everywhere")] internal bool Everywhere;
        [DataMember(Name = "sure")] internal string Sure = "";
        [DataMember(Name = "ask")] internal string Ask = "";
        [DataMember(Name = "state")] internal string State = Open;
        /// <summary>Changed or written by hand: Claude's reading never replaces it.</summary>
        [DataMember(Name = "mine")] internal bool Mine;

        [OnDeserialized]
        private void Filled(StreamingContext context) { Action = Act.Names.Contains(Action) ? Action : Act.Question; Say = Say ?? ""; Elements = Elements ?? new List<long>(); Sure = Sure ?? ""; Ask = Ask ?? ""; State = State ?? Open; }
    }

    /// <summary>What was decided about one comment, as it is saved.</summary>
    [DataContract]
    internal sealed class Decision
    {
        [DataMember(Name = "key")] internal string Key = "";
        [DataMember(Name = "done")] internal bool Done;
        [DataMember(Name = "proposals")] internal List<Proposal> Proposals = new List<Proposal>();

        [OnDeserialized]
        private void Filled(StreamingContext context) { Key = Key ?? ""; Proposals = Proposals ?? new List<Proposal>(); }

        /// <summary>Drew has had a say in it: a new reading leaves it alone.</summary>
        internal bool Locked { get { return Done || Proposals.Any(one => one.Mine || one.State != Proposal.Open); } }
    }

    [DataContract]
    internal sealed class DecisionList
    {
        [DataMember(Name = "comments")] internal List<Decision> Comments = new List<Decision>();
        /// <summary>The wide red strokes mean what they cross is done.</summary>
        [DataMember(Name = "strokes")] internal bool Strokes;
        [OnDeserialized] private void Filled(StreamingContext context) { Comments = Comments ?? new List<Decision>(); }
    }

    /// <summary>One comment on a drawing, in millimetres on the sheet. A list of numbered points in one box is as many comments.</summary>
    internal sealed class Comment
    {
        internal int Number;
        internal string Kind = "", Text = "";
        /// <summary>Its words, or its shape: left, low, right, high.</summary>
        internal double[] Box;
        /// <summary>Where a callout's arrow ends; null for the others.</summary>
        internal double[] Tip;
        internal float[] Xy = new float[0];
        /// <summary>A wide see-through pencil stroke runs through it.</summary>
        internal bool Crossed;
        internal Decision Decision = new Decision();

        internal double[] Middle { get { return new[] { (Box[0] + Box[2]) / 2, (Box[1] + Box[3]) / 2 }; } }
        /// <summary>What it is about is here.</summary>
        internal double[] About { get { return Tip == null ? Box : new[] { Tip[0], Tip[1], Tip[0], Tip[1] }; } }
        internal string Words { get { return Text.Length > 0 ? Text : "(no words)"; } }
        /// <summary>Everything of it: words, shape and arrow.</summary>
        internal double[] Whole { get { return Tip == null ? Box : new[] { Math.Min(Box[0], Tip[0]), Math.Min(Box[1], Tip[1]), Math.Max(Box[2], Tip[0]), Math.Max(Box[3], Tip[1]) }; } }
    }

    internal static class Comments
    {
        private static readonly Regex Point = new Regex(@"(?m)^[ \t]*(\d{1,2})[.)][ \t]+");

        internal static string FileOf(string folder, string key, Linked one) { return Path.Combine(MrJob.ViewOf(folder, key), "source", one.Id, "comments_page" + one.Page + ".json"); }

        /// <summary>The comments of a sheet, from the top left, each with what was decided about it before.</summary>
        internal static List<Comment> Of(Sheet sheet, DecisionList saved)
        {
            var found = new List<Comment>();
            foreach (SheetMark mark in sheet.Marks.Where(one => !one.Wide)) found.AddRange(Points(mark, sheet));
            found = found.OrderByDescending(one => Math.Round(one.Middle[1] / 20)).ThenBy(one => one.Middle[0]).ToList();
            List<SheetMark> strokes = sheet.Marks.Where(one => one.Wide).ToList();
            var before = saved.Comments.GroupBy(one => one.Key).ToDictionary(group => group.Key, group => group.First());
            var used = new HashSet<string>();
            for (int n = 0; n < found.Count; n++)
            {
                Comment one = found[n];
                one.Number = n + 1;
                one.Crossed = strokes.Any(stroke => Through(stroke, one.Box));
                string stem = MrJob.Hash(one.Kind + "\n" + one.Text + "\n" + string.Join(",", one.Box.Select(v => Math.Round(v)))), key = stem;
                for (int again = 2; !used.Add(key); again++) key = stem + "-" + again;
                one.Decision = before.TryGetValue(key, out Decision was) ? was : new Decision { Key = key };
            }
            return found;
        }

        private static IEnumerable<Comment> Points(SheetMark mark, Sheet sheet)
        {
            string text = (mark.Text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            List<Match> starts = Point.Matches(text).Cast<Match>().ToList();
            if (starts.Count < 2) { yield return new Comment { Kind = mark.Kind, Text = Flat(text), Box = mark.Box, Tip = mark.Tip, Xy = mark.Xy }; yield break; }

            // Where each point is written, from the words on the sheet: its number starts a line.
            List<SheetText> lines = sheet.Texts.Where(one => one.Comment && one.MiddleX > mark.Box[0] && one.MiddleX < mark.Box[2] && one.MiddleY > mark.Box[1] && one.MiddleY < mark.Box[3]).ToList();
            double left = mark.Box[0], right = mark.Box[2], high = mark.Box[3], low = mark.Box[1];
            var tops = starts.Select(start =>
            {
                SheetText line = lines.FirstOrDefault(one => Regex.IsMatch(one.Text, @"^\s*" + start.Groups[1].Value + @"[.)]"));
                return line == null ? (double?)null : line.Y + line.Height * 1.4;
            }).ToList();
            bool placed = tops.All(one => one != null);
            for (int n = 0; n < starts.Count; n++)
            {
                int from = starts[n].Index + starts[n].Length, to = n + 1 < starts.Count ? starts[n + 1].Index : text.Length;
                double step = (high - low) / starts.Count, top = placed ? tops[n].Value : high - n * step, foot = placed ? (n + 1 < starts.Count ? tops[n + 1].Value : low) : top - step;
                if (foot > top) { double swap = foot; foot = top; top = swap; }
                yield return new Comment { Kind = mark.Kind, Text = Flat(text.Substring(from, to - from)), Box = new[] { left, foot, right, top }, Tip = mark.Tip };
            }
        }

        private static string Flat(string text) { return Regex.Replace(text, @"\s+", " ").Trim(); }

        /// <summary>The stroke runs along or through the box, and does not only touch its corner.</summary>
        internal static bool Through(SheetMark stroke, double[] box)
        {
            double inside = 0;
            for (int n = 0; n + 3 < stroke.Xy.Length; n += 4)
            {
                double x1 = stroke.Xy[n], y1 = stroke.Xy[n + 1], x2 = stroke.Xy[n + 2], y2 = stroke.Xy[n + 3];
                if (SheetMaker.Clip(box, ref x1, ref y1, ref x2, ref y2)) inside += Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
            }
            return inside > Math.Max(1.5, 0.35 * Math.Min(box[2] - box[0], box[3] - box[1])) && inside > 0.12 * (box[2] - box[0]);
        }

        /// <summary>What of the plan a comment may be about, nearest first, with how far in mm. Needs the drawing lined up.</summary>
        internal static List<KeyValuePair<MrElement, double>> Near(Comment one, Fit fit, IList<MrElement> elements, double reach, int most)
        {
            double[] about = one.About;
            // In the sheet's own space, where the comment's box is square.
            double[] middle = { (about[0] + about[2]) / 2, (about[1] + about[3]) / 2 };
            return elements.Select(element =>
            {
                double least = double.MaxValue, centre = double.MaxValue;
                foreach (double[] at in Along(element))
                {
                    double[] p = fit.Back(at[0], at[1]);
                    double dx = Math.Max(0, Math.Max(about[0] - p[0], p[0] - about[2])), dy = Math.Max(0, Math.Max(about[1] - p[1], p[1] - about[3]));
                    least = Math.Min(least, Math.Sqrt(dx * dx + dy * dy) * fit.Scale);
                    centre = Math.Min(centre, Math.Sqrt((p[0] - middle[0]) * (p[0] - middle[0]) + (p[1] - middle[1]) * (p[1] - middle[1])));
                }
                return new { element, least, centre };
            }).Where(found => found.least <= reach).OrderBy(found => Math.Round(found.least / 50)).ThenBy(found => found.centre).Take(most).Select(found => new KeyValuePair<MrElement, double>(found.element, found.least)).ToList();
        }

        /// <summary>Points all over an element, in the model's millimetres: along a duct, over the box of anything else.</summary>
        internal static IEnumerable<double[]> Along(MrElement element)
        {
            if (element.Line != null && element.Line.Length == 4)
            {
                double dx = element.Line[2] - element.Line[0], dy = element.Line[3] - element.Line[1];
                int pieces = Math.Max(1, Math.Min(200, (int)(Math.Sqrt(dx * dx + dy * dy) / 150)));
                for (int n = 0; n <= pieces; n++) yield return new[] { element.Line[0] + dx * n / pieces, element.Line[1] + dy * n / pieces };
                yield break;
            }
            for (int a = 0; a <= 4; a++) for (int b = 0; b <= 4; b++) yield return new[] { element.Box[0] + (element.Box[2] - element.Box[0]) * a / 4, element.Box[1] + (element.Box[3] - element.Box[1]) * b / 4 };
        }

        /// <summary>The element at a point of the plan, or null when none is near.</summary>
        internal static MrElement At(double x, double y, IList<MrElement> elements, double reach)
        {
            var best = elements.Select(one => new { one, far = Along(one).Min(p => Math.Sqrt((p[0] - x) * (p[0] - x) + (p[1] - y) * (p[1] - y))) }).OrderBy(one => one.far).FirstOrDefault();
            return best == null || best.far > reach ? null : best.one;
        }
    }
}
