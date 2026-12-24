using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt.Core
{
    // What a PDF page or a DWG becomes, the same for both: its lines (an MrLines file) and this beside it. In millimetres: on the paper for a
    // PDF, from its bottom left corner; in the drawing's own space for a DWG. Compiled into the DWG reader too, so no window and no Revit.

    [DataContract]
    public sealed class SheetText
    {
        [DataMember(Name = "t")] public string Text = "";
        /// <summary>Where it starts, on its baseline.</summary>
        [DataMember(Name = "x")] public double X;
        [DataMember(Name = "y")] public double Y;
        /// <summary>Its middle.</summary>
        [DataMember(Name = "cx")] public double MiddleX;
        [DataMember(Name = "cy")] public double MiddleY;
        /// <summary>Height of a capital.</summary>
        [DataMember(Name = "h")] public double Height;
        /// <summary>Degrees, anticlockwise.</summary>
        [DataMember(Name = "a")] public double Angle;
        [DataMember(Name = "c")] public int Colour = -1;
        /// <summary>Written on the drawing as a comment, not part of it.</summary>
        [DataMember(Name = "m", EmitDefaultValue = false)] public bool Comment;
    }

    [DataContract]
    public sealed class SheetCircle
    {
        [DataMember(Name = "x")] public double X;
        [DataMember(Name = "y")] public double Y;
        [DataMember(Name = "r")] public double R;
    }

    /// <summary>One comment put on a PDF: a text box, a callout, a cloud, a pencil stroke.</summary>
    [DataContract]
    public sealed class SheetMark
    {
        [DataMember(Name = "kind")] public string Kind = "";
        [DataMember(Name = "text")] public string Text = "";
        /// <summary>Its words, or its shape when it has none: left, low, right, high.</summary>
        [DataMember(Name = "box")] public double[] Box;
        /// <summary>Where a callout's arrow ends.</summary>
        [DataMember(Name = "tip", EmitDefaultValue = false)] public double[] Tip;
        [DataMember(Name = "colour")] public int Colour;
        /// <summary>A wide see-through pencil stroke, as over something dealt with.</summary>
        [DataMember(Name = "wide", EmitDefaultValue = false)] public bool Wide;
        /// <summary>Its lines, x1 y1 x2 y2 each.</summary>
        [DataMember(Name = "xy")] public float[] Xy = new float[0];
    }

    [DataContract]
    public sealed class Sheet
    {
        internal const string Comments = "Comments";

        [DataMember(Name = "width")] public double Width;
        [DataMember(Name = "height")] public double Height;
        [DataMember(Name = "pages")] public int Pages = 1;
        /// <summary>Only a picture: nothing on it can be snapped to or read as lines.</summary>
        [DataMember(Name = "scan")] public bool Scan;
        [DataMember(Name = "texts")] public List<SheetText> Texts = new List<SheetText>();
        [DataMember(Name = "circles")] public List<SheetCircle> Circles = new List<SheetCircle>();
        [DataMember(Name = "marks")] public List<SheetMark> Marks = new List<SheetMark>();
        [DataMember(Name = "notes")] public List<string> Notes = new List<string>();
        [OnDeserialized] private void Filled(StreamingContext context) { Marks = Marks ?? new List<SheetMark>(); }
    }

    /// <summary>Gathers a sheet's lines by layer and colour.</summary>
    internal sealed class SheetMaker
    {
        private sealed class Pen { internal MrLayer Layer; internal readonly List<float> Xy = new List<float>(); }

        internal const int Most = 3000000;
        internal readonly Sheet Sheet = new Sheet();
        private readonly Dictionary<string, Pen> pens = new Dictionary<string, Pen>();
        private double originX, originY;
        internal int Count { get; private set; }
        /// <summary>Hears every line as it is added, while a comment is being read.</summary>
        internal Action<double, double, double, double> Heard;

        internal void Line(string layer, string from, int colour, double x1, double y1, double x2, double y2)
        {
            if (Count >= Most || double.IsNaN(x1 + y1 + x2 + y2) || double.IsInfinity(x1 + y1 + x2 + y2)) return;
            Heard?.Invoke(x1, y1, x2, y2);
            if (Count == 0) { originX = Math.Round(x1); originY = Math.Round(y1); }
            string key = from + "\n" + layer + "\n" + colour;
            if (!pens.TryGetValue(key, out Pen pen)) pens[key] = pen = new Pen { Layer = new MrLayer { Name = layer, From = from, Colour = colour } };
            pen.Xy.Add((float)(x1 - originX)); pen.Xy.Add((float)(y1 - originY)); pen.Xy.Add((float)(x2 - originX)); pen.Xy.Add((float)(y2 - originY));
            Count++;
        }

        /// <summary>A closed run that is round is kept as a circle: a grid bubble is one with a name in it.</summary>
        internal void Round(List<double[]> run)
        {
            if (run.Count < 9) return;
            double left = run.Min(p => p[0]), right = run.Max(p => p[0]), low = run.Min(p => p[1]), high = run.Max(p => p[1]);
            double r = (right - left + high - low) / 4, x = (left + right) / 2, y = (low + high) / 2;
            double[] first = run[0], last = run[run.Count - 1];
            if (r < 1e-6 || Math.Abs(first[0] - last[0]) + Math.Abs(first[1] - last[1]) > r * 0.05) return;
            if (run.All(p => Math.Abs(Math.Sqrt((p[0] - x) * (p[0] - x) + (p[1] - y) * (p[1] - y)) - r) < r * 0.04)) Sheet.Circles.Add(new SheetCircle { X = x, Y = y, R = r });
        }

        internal MrLines Lines()
        {
            var lines = new MrLines { OriginX = originX, OriginY = originY };
            foreach (Pen pen in pens.Values) { pen.Layer.Xy = pen.Xy.ToArray(); lines.Layers.Add(pen.Layer); }
            if (Count >= Most) Sheet.Notes.Add("This drawing has more lines than can be shown. Some are left out.");
            return lines;
        }

        /// <summary>What of a line is inside a box (left, low, right, high). False when none is.</summary>
        internal static bool Clip(double[] box, ref double x1, ref double y1, ref double x2, ref double y2)
        {
            double dx = x2 - x1, dy = y2 - y1, from = 0, to = 1;
            bool Side(double p, double q)
            {
                if (Math.Abs(p) < 1e-12) return q >= 0;
                double r = q / p;
                if (p < 0) { if (r > to) return false; if (r > from) from = r; }
                else { if (r < from) return false; if (r < to) to = r; }
                return true;
            }
            if (!Side(-dx, x1 - box[0]) || !Side(dx, box[2] - x1) || !Side(-dy, y1 - box[1]) || !Side(dy, box[3] - y1)) return false;
            x2 = x1 + dx * to; y2 = y1 + dy * to; x1 += dx * from; y1 += dy * from;
            return true;
        }

        /// <summary>Only what is inside the box drawn round the plan.</summary>
        internal static MrLines Inside(MrLines lines, double[] box)
        {
            var cut = new MrLines { OriginX = lines.OriginX, OriginY = lines.OriginY };
            double[] near = { box[0] - lines.OriginX, box[1] - lines.OriginY, box[2] - lines.OriginX, box[3] - lines.OriginY };
            foreach (MrLayer layer in lines.Layers)
            {
                var kept = new List<float>();
                for (int n = 0; n + 3 < layer.Xy.Length; n += 4)
                {
                    double x1 = layer.Xy[n], y1 = layer.Xy[n + 1], x2 = layer.Xy[n + 2], y2 = layer.Xy[n + 3];
                    if (Clip(near, ref x1, ref y1, ref x2, ref y2)) { kept.Add((float)x1); kept.Add((float)y1); kept.Add((float)x2); kept.Add((float)y2); }
                }
                if (kept.Count > 0) cut.Layers.Add(new MrLayer { Name = layer.Name, From = layer.From, Colour = layer.Colour, Xy = kept.ToArray() });
            }
            return cut;
        }
    }
}
