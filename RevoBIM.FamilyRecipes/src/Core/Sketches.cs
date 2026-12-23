using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace RevoBIM.FamilyRecipes.Core
{
    /// <summary>
    /// Carries drawn symbols past Claude. The linework goes into the recipe exactly as drawn;
    /// Claude only decides which parameter each label shows.
    /// </summary>
    public static class Sketches
    {
        static IEnumerable<Attachment> Of(FamilyJob job) { return job.Symbols.Where(a => a.File.EndsWith(SymbolSketch.Extension, StringComparison.OrdinalIgnoreCase)); }

        public static string Describe(FamilyJob job, JobStore store)
        {
            var b = new StringBuilder();
            foreach (var a in Of(job))
            {
                var s = SymbolSketch.Load(store.PathOf(job, Slot.Symbols, a));
                b.Append("- ").Append(a.File).Append(": picture at symbols/").Append(a.File).Append(".png, drawn as: ").Append(SymbolUse.Names[Array.IndexOf(SymbolUse.Keys, s.View)].ToLowerInvariant()).Append('\n');
                if (!string.IsNullOrWhiteSpace(s.Notes)) b.Append("  Notes: ").Append(One(s.Notes)).Append('\n');
                foreach (var l in s.Items.Where(i => i.Kind == ItemKind.Label))
                    b.Append("  Label ").Append(l.Id).Append(": sample \"").Append(One(l.Shown)).Append("\", parameter asked for: ").Append(string.IsNullOrWhiteSpace(l.Parameter) ? "(choose one)" : l.Parameter)
                        .Append(", ").Append(l.Instance ? "instance" : "type").Append(", purpose: ").Append(string.IsNullOrWhiteSpace(l.Description) ? "(none given)" : One(l.Description)).Append('\n');
                if (!s.RealSize) continue;
                foreach (var p in s.Items.Where(i => i.Kind == ItemKind.Plane || i.Kind == ItemKind.Circle && !string.IsNullOrWhiteSpace(i.Parameter)))
                    b.Append("  Size ").Append(p.Id).Append(": ").Append(p.Kind == ItemKind.Circle ? "diameter of a circle" : (p.Upright ? "left to right" : "front to back or up the drawing") + (p.BothSides ? ", across the centre" : ", from the centre line to one side"))
                        .Append(", drawn at ").Append(Math.Round(p.Kind == ItemKind.Circle ? p.Radius * 2 : Flex.Size(p), 2).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(" mm, parameter asked for: ").Append(string.IsNullOrWhiteSpace(p.Parameter) ? "(choose one)" : One(p.Parameter))
                        .Append(", ").Append(p.Instance ? "instance" : "type").Append(", purpose: ").Append(string.IsNullOrWhiteSpace(p.Description) ? "(none given)" : One(p.Description)).Append('\n');
            }
            return b.Length == 0 ? "(none)" : b.ToString().TrimEnd();
        }
        static string One(string s) { return (s ?? "").Replace("\r", "").Replace("\n", " ").Trim(); }

        public static void Into(Recipe recipe, FamilyJob job, JobStore store)
        {
            var symbols = (JsonArray)recipe.Root["symbols"]; var parameters = (JsonArray)recipe.Root["parameters"];
            foreach (var a in Of(job))
            {
                var s = SymbolSketch.Load(store.PathOf(job, Slot.Symbols, a)); s.Underlay = null;
                if (!s.RealSize) s.Items.RemoveAll(i => i.Kind == ItemKind.Plane); // a generic annotation is not stretched
                int side; foreach (var i in s.Items) { if (Flex.Follows(s, i, true, out side) == null) i.FollowX = null; if (Flex.Follows(s, i, false, out side) == null) i.FollowY = null; }
                foreach (var l in s.Items.Where(i => i.Kind == ItemKind.Label || i.Kind == ItemKind.Plane || i.Kind == ItemKind.Circle && s.RealSize && !string.IsNullOrWhiteSpace(i.Parameter)))
                {
                    var bound = recipe.Items("labels").FirstOrDefault(x => Recipe.Text(x["label"]) == l.Id && Same(Recipe.Text(x["symbol"]), a.File));
                    // The name typed in the sketch wins. Claude fills the ones left open.
                    var name = !string.IsNullOrWhiteSpace(l.Parameter) ? l.Parameter.Trim() : bound == null ? "" : Recipe.Text(bound["parameter"]).Trim();
                    l.Parameter = name;
                    if (name.Length == 0 || recipe.Items("parameters").Any(p => string.Equals(Recipe.Text(p["name"]), name, StringComparison.OrdinalIgnoreCase))) continue;
                    if (l.Kind != ItemKind.Label)
                    {
                        parameters.Add(new JsonObject
                        {
                            ["name"] = name, ["kind"] = "length", ["instance"] = l.Instance, ["value"] = Math.Round(l.Kind == ItemKind.Circle ? l.Radius * 2 : Flex.Size(l), 4),
                            ["evidence"] = new JsonObject { ["file"] = a.File, ["page"] = null, ["text"] = "Size drawn in the sketch", ["basis"] = "sketch" }
                        });
                        continue;
                    }
                    parameters.Add(new JsonObject
                    {
                        ["name"] = name, ["kind"] = "text", ["instance"] = l.Instance, ["value"] = string.IsNullOrEmpty(l.Text) ? "-" : l.Text,
                        ["evidence"] = new JsonObject { ["file"] = a.File, ["page"] = null, ["text"] = "Label in the sketch", ["basis"] = "sketch" }
                    });
                }
                // Claude was told to leave these out; drop any it added anyway.
                foreach (var extra in symbols.OfType<JsonObject>().Where(y => Same(Recipe.Text(y["file"]), a.File)).ToList()) symbols.Remove(extra);
                var build = SymbolExport.Build(s, job.BuiltInCategory); var styles = SymbolExport.ObjectStyles(s, (string)build["category"]); var sizes = SymbolExport.Sizes(s);
                s.LineStyles.RemoveAll(l => styles.All(o => (string)o["style"] != l.Name)); s.TextTypes.RemoveAll(t => s.TextTypes.Count > 1 && !s.Items.Any(i => i.IsText && s.TypeOf(i) == t));
                symbols.Add(new JsonObject { ["id"] = Path.GetFileNameWithoutExtension(a.File), ["view"] = s.View, ["file"] = a.File, ["note"] = s.Notes, ["items"] = new JsonArray(), ["build"] = build, ["objectStyles"] = styles, ["sizes"] = sizes, ["sketch"] = JsonNode.Parse(s.ToJson()) });
            }
        }
        static bool Same(string a, string b) { return string.Equals(Path.GetFileName(a.Replace('\\', '/')), b, StringComparison.OrdinalIgnoreCase); }
    }
}
