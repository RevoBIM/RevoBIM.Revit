using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RevoBIM.FamilyRecipes.Core
{
    public static class SketchImport
    {
        /// <summary>
        /// Text from a drawing arrives with its height in Radius. Gives each piece a text type of that size,
        /// making one when needed, so nothing is left with a size Revit could not hold.
        /// </summary>
        public static void GiveTypes(IEnumerable<SketchItem> items, SymbolSketch sketch)
        {
            foreach (var i in items.Where(i => i.Kind == ItemKind.Text && i.Radius > 0))
            {
                var size = Math.Max(0.5, Math.Round(i.Radius / sketch.Factor, 1)); i.Radius = 0;
                var type = sketch.TextTypes.FirstOrDefault(t => Math.Abs(t.SizeMm - size) < 0.051 && !t.Bold && !t.Italic && t.WidthFactor == 1);
                if (type == null) { type = new TextStyle { SizeMm = size, Name = size.ToString("0.#", CultureInfo.InvariantCulture) + "mm Arial" }; type.Name = Free(sketch, type.Name); sketch.TextTypes.Add(type); }
                i.TextType = type.Name;
                if (!i.OnBaseline) continue;
                // Revit places bottom text by the foot of its box, which is below the baseline.
                i.OnBaseline = false; if (i.V != VAlign.Bottom) continue;
                var drop = SketchDraw.BelowBaseline(i, type) * sketch.Factor; var a = i.Rotation * Math.PI / 180;
                i.Points[0] = new System.Windows.Point(i.Points[0].X + drop * Math.Sin(a), i.Points[0].Y - drop * Math.Cos(a));
            }
        }

        public static string Free(SymbolSketch s, string name)
        {
            if (s.TextTypes.All(t => t.Name != name)) return name;
            for (var n = 2; ; n++) if (s.TextTypes.All(t => t.Name != name + " " + n)) return name + " " + n;
        }
    }
}
