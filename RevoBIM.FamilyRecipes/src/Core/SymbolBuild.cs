using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;

namespace RevoBIM.FamilyRecipes.Core
{
    /// <summary>
    /// What a drawn symbol becomes in Revit. A generic annotation is drawn in paper millimetres and keeps its size on the sheet.
    /// Everything else is drawn at real size and scales with the view, so it can stretch with the family's parameters.
    /// </summary>
    public static class SymbolUse
    {
        public const string Annotation = "annotation", Detail = "detail";
        public static readonly string[] Keys = { Annotation, Detail, "plan", "front", "side" };
        public static readonly string[] Names = { "Generic annotation", "Detail item", "Symbol lines, plan", "Symbol lines, front", "Symbol lines, side" };

        static readonly HashSet<string> FixedSize = new HashSet<string> {
            "OST_ElectricalFixtures", "OST_LightingDevices", "OST_FireAlarmDevices", "OST_DataDevices", "OST_CommunicationDevices", "OST_TelephoneDevices", "OST_NurseCallDevices",
            "OST_SecurityDevices", "OST_AudioVisualDevices", "OST_MechanicalControlDevices", "OST_Sprinklers", "OST_FireProtection", "OST_PipeAccessory" };

        /// <summary>The usual choice for a category, and why. It is only a starting point.</summary>
        public static string Suggest(string category, string name, out string why)
        {
            if (category == "OST_GenericAnnotation") { why = "This family is itself a generic annotation."; return Annotation; }
            if (category == "OST_DetailComponents") { why = "This family is itself a detail item."; return Detail; }
            if (string.IsNullOrEmpty(category)) { why = "Choose the family's category first for a suggestion."; return Annotation; }
            if (FixedSize.Contains(category)) { why = "Suggested for " + name + ": small items are normally shown by a symbol that stays the same size on paper."; return Annotation; }
            why = "Suggested for " + name + ": the symbol can match the real size and stretch with the family's parameters."; return Detail;
        }

        /// <summary>Changes the use and keeps the drawing looking the same on paper.</summary>
        public static void Change(SymbolSketch s, string use)
        {
            var before = s.Factor; s.View = use; var by = s.Factor / before; if (Math.Abs(by - 1) < 1e-9) return;
            var m = Matrix.Identity; m.Scale(by, by);
            foreach (var i in s.Items) { var wrap = i.WrapWidth; i.Transform(m); i.WrapWidth = wrap; }
            if (s.Underlay != null) { s.Underlay.X *= by; s.Underlay.Y *= by; s.Underlay.Scale *= by; }
            s.GridMm = s.Items.Count == 0 && s.Underlay == null ? s.RealSize ? 50 : 2.5 : s.GridMm * by;
        }
    }

    /// <summary>Sizes: a reference plane, the parameter that drives it, and the linework that sits on it.</summary>
    public static class Flex
    {
        const double On = 0.01;
        public static double At(SketchItem plane) { return plane.Upright ? plane.Points[0].X : plane.Points[0].Y; }
        /// <summary>The value the parameter would have for the plane to be where it is.</summary>
        public static double Size(SketchItem plane) { return Math.Abs(At(plane)) * (plane.BothSides ? 2 : 1); }
        static double Along(Point p, bool upright) { return upright ? p.X : p.Y; }
        static Point Set(Point p, bool upright, double v) { return upright ? new Point(v, p.Y) : new Point(p.X, v); }

        static double? Moved(double at, double from, double to, bool both)
        {
            if (Math.Abs(at - from) < On) return to;
            if (both && Math.Abs(at + from) < On) return -to;
            return null;
        }

        /// <summary>The plane an item follows as one piece in this direction, or null. Side is -1 for the twin plane.</summary>
        public static SketchItem Follows(SymbolSketch s, SketchItem i, bool upright, out int side)
        {
            side = 1; var f = upright ? i.FollowX : i.FollowY; if (i.Kind == ItemKind.Plane || string.IsNullOrEmpty(f)) return null;
            side = f.EndsWith("-") ? -1 : 1; var id = f.Substring(0, f.Length - 1); var p = s.Items.FirstOrDefault(x => x.Kind == ItemKind.Plane && x.Id == id && x.Upright == upright);
            return p != null && (side > 0 || p.BothSides) ? p : null;
        }

        /// <summary>Moves a plane to a new size and takes the linework on it along, as the built family will.</summary>
        public static void To(SymbolSketch s, SketchItem plane, double size)
        {
            double from = At(plane), to = (from < 0 ? -1 : 1) * size / (plane.BothSides ? 2 : 1); var up = plane.Upright;
            foreach (var i in s.Items.Where(i => i.Kind != ItemKind.Plane))
            {
                int side; var with = Follows(s, i, up, out side);
                if (with != null) { if (with == plane || Math.Abs(At(with) - from) < On) for (var k = 0; k < i.Points.Count; k++) i.Points[k] = Set(i.Points[k], up, Along(i.Points[k], up) + side * (to - from)); continue; }
                var moved = i.Points.Select(p => Moved(Along(p, up), from, to, plane.BothSides)).ToList();
                if (i.Kind == ItemKind.Arc && !moved[1].HasValue)
                {   // the middle of an arc keeps its place between the ends
                    double a = moved[0].HasValue ? moved[0].Value - Along(i.Points[0], up) : 0, b = moved[2].HasValue ? moved[2].Value - Along(i.Points[2], up) : 0;
                    moved[1] = Along(i.Points[1], up) + (a + b) / 2;
                }
                for (var k = 0; k < i.Points.Count; k++) if (moved[k].HasValue) i.Points[k] = Set(i.Points[k], up, moved[k].Value);
            }
            // Other planes for the same parameter and side of the drawing go with it.
            foreach (var p in s.Items.Where(p => p.Kind == ItemKind.Plane && p != plane && p.Upright == up && Math.Abs(At(p) - from) < On)) p.Points[0] = Set(p.Points[0], up, to);
            plane.Points[0] = Set(plane.Points[0], up, to);
        }

        /// <summary>Linework in the plane's direction that sits on no plane and not on the reference line, so it will not follow any size.</summary>
        public static List<SketchItem> Loose(SymbolSketch s, bool upright)
        {
            var at = new List<double> { 0 }; foreach (var p in s.Items.Where(p => p.Kind == ItemKind.Plane && p.Upright == upright)) { at.Add(At(p)); if (p.BothSides) at.Add(-At(p)); }
            int side; return s.Items.Where(i => Follows(s, i, upright, out side) == null).Where(i => i.Kind == ItemKind.Line || i.Kind == ItemKind.Filled || i.Kind == ItemKind.Arc)
                .Where(i => i.Points.Where((p, k) => i.Kind != ItemKind.Arc || k != 1).Any(p => at.All(a => Math.Abs(Along(p, upright) - a) >= On))).ToList();
        }
    }

    /// <summary>Writes what the Revit builder needs, so it never has to work anything out from the drawing.</summary>
    public static class SymbolExport
    {
        public static JsonObject Build(SymbolSketch s, string familyCategory)
        {
            var annotation = s.View == SymbolUse.Annotation; var detail = s.View == SymbolUse.Detail;
            return new JsonObject
            {
                ["familyType"] = annotation ? "generic annotation" : detail ? "detail item" : "symbolic lines",
                ["category"] = annotation ? "OST_GenericAnnotation" : detail ? "OST_DetailComponents" : familyCategory,
                ["units"] = annotation ? "paper mm" : "real mm", ["drawnAtScale"] = annotation ? 1 : s.ViewScale,
                ["insideFamily"] = Inside(s, familyCategory), ["hostView"] = annotation || detail ? s.HostView : s.View,
                ["coarse"] = s.Coarse, ["medium"] = s.Medium, ["fine"] = s.Fine
            };
        }
        /// <summary>Symbolic lines are always part of the family. An annotation or detail family is the symbol itself.</summary>
        public static bool Inside(SymbolSketch s, string familyCategory)
        { return s.View != SymbolUse.Annotation && s.View != SymbolUse.Detail || s.Attach && familyCategory != "OST_GenericAnnotation" && familyCategory != "OST_DetailComponents"; }

        public static JsonArray ObjectStyles(SymbolSketch s, string category)
        {
            var list = new JsonArray();
            foreach (var l in s.LineStyles.Where(l => l.Name == LineStyle.Default || s.Items.Any(i => i.Drawn && s.StyleOf(i) == l)))
            {
                if (l.Invisible) { list.Add(new JsonObject { ["style"] = l.Name, ["builtIn"] = "OST_InvisibleLines" }); continue; }
                var c = LineStyle.Rgb(l.Colour); var segments = new JsonArray(); var d = l.Dashes;
                for (var i = 0; i < d.Length; i++) segments.Add(new JsonObject { ["type"] = i % 2 == 1 ? "space" : d[i] == 0 ? "dot" : "dash", ["mm"] = d[i] });
                list.Add(new JsonObject
                {
                    ["style"] = l.Name, ["shownAs"] = s.Shown(l), ["category"] = category, ["subcategory"] = l.Name == LineStyle.Default ? null : l.Name, ["lineWeight"] = l.Weight,
                    ["colour"] = new JsonArray(c.R, c.G, c.B), ["linePattern"] = l.PatternName, ["patternSegments"] = segments
                });
            }
            return list;
        }

        public static JsonArray Sizes(SymbolSketch s)
        {
            var list = new JsonArray(); if (!s.RealSize) return list;
            foreach (var p in s.Items.Where(i => i.Kind == ItemKind.Plane)) list.Add(new JsonObject { ["plane"] = p.Id, ["parameter"] = p.Parameter, ["axis"] = p.Upright ? "x" : "y", ["bothSides"] = p.BothSides, ["at"] = Math.Round(Flex.At(p), 4), ["drawnSize"] = Math.Round(Flex.Size(p), 4) });
            foreach (var c in s.Items.Where(i => i.Kind == ItemKind.Circle && !string.IsNullOrWhiteSpace(i.Parameter))) list.Add(new JsonObject { ["circle"] = c.Id, ["parameter"] = c.Parameter, ["measures"] = "diameter", ["drawnSize"] = Math.Round(c.Radius * 2, 4) });
            return list;
        }
    }
}
