using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace RevoBIM.FamilyRecipes.Core
{
    /// <summary>
    /// recipe.json, held as JSON so anything this version does not know about survives an edit.
    /// </summary>
    public sealed class Recipe
    {
        public JsonObject Root { get; private set; }
        static readonly JsonSerializerOptions Pretty = new JsonSerializerOptions
        { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        static readonly string[] Sections = { "parameters", "planes", "solids", "connectors", "symbols", "labels", "types", "questions" };

        /// <summary>Takes Claude's reply, with or without text or code fences round the JSON.</summary>
        public static Recipe Parse(string text)
        {
            int a = text.IndexOf('{'), b = text.LastIndexOf('}');
            if (a < 0 || b < a) throw new InvalidDataException("Claude did not return a recipe.");
            JsonNode node;
            try { node = JsonNode.Parse(text.Substring(a, b - a + 1)); }
            catch (JsonException ex) { throw new InvalidDataException("The recipe is not valid JSON: " + ex.Message); }
            var root = node as JsonObject;
            if (root == null || !(root["family"] is JsonObject)) throw new InvalidDataException("The recipe has no family section.");
            foreach (var s in Sections)
            {
                if (root[s] == null) root[s] = new JsonArray();
                if (!(root[s] is JsonArray)) throw new InvalidDataException("The recipe's " + s + " section is not a list.");
                if (((JsonArray)root[s]).Any(n => !(n is JsonObject))) throw new InvalidDataException("The recipe's " + s + " section holds something that is not an item.");
            }
            return new Recipe { Root = root };
        }

        public static Recipe Load(string path) { return Parse(File.ReadAllText(path)); }
        public void Save(string path) { JobStore.WriteSafely(path, Root.ToJsonString(Pretty)); }

        public IEnumerable<JsonObject> Items(string section) { return ((JsonArray)Root[section]).OfType<JsonObject>(); }

        public static string Text(JsonNode node)
        {
            if (node == null) return "";
            var v = node as JsonValue;
            if (v == null) return node.ToJsonString();
            string s; if (v.TryGetValue(out s)) return s;
            return v.ToJsonString();
        }

        /// <summary>Sets a parameter's value from what was typed. Returns what is wrong, or null.</summary>
        public static string SetValue(JsonObject p, string typed)
        {
            typed = (typed ?? "").Trim();
            var kind = Text(p["kind"]);
            if (typed.Length == 0) { p["value"] = null; p["evidence"] = null; return null; }
            JsonNode value;
            if (kind == "length" || kind == "number" || kind == "integer" || kind == "angle")
            {
                var plain = typed.EndsWith("mm", StringComparison.OrdinalIgnoreCase) ? typed.Substring(0, typed.Length - 2).Trim() : typed;
                double d;
                if (!double.TryParse(plain, NumberStyles.Float, CultureInfo.InvariantCulture, out d) || double.IsNaN(d) || double.IsInfinity(d)) return "Type a number" + (kind == "length" ? " in mm" : "") + ".";
                if (kind == "integer" && d != Math.Floor(d)) return "Type a whole number.";
                value = JsonValue.Create(d);
            }
            else if (kind == "yesno")
            {
                var t = typed.ToLowerInvariant();
                if (t == "yes" || t == "true" || t == "1") value = JsonValue.Create(true);
                else if (t == "no" || t == "false" || t == "0") value = JsonValue.Create(false);
                else return "Type Yes or No.";
            }
            else value = JsonValue.Create(typed);
            if (Text(p["value"]) == Text(value)) return null;
            p["value"] = value;
            p["evidence"] = new JsonObject { ["file"] = null, ["page"] = null, ["text"] = "Set by hand", ["basis"] = "user" };
            return null;
        }

        /// <summary>Everything that stops this recipe being approved.</summary>
        public List<string> Problems()
        {
            var list = new List<string>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Items("parameters"))
            {
                var name = Text(p["name"]);
                if (name.Length == 0) list.Add("A parameter has no name.");
                else if (!names.Add(name)) list.Add("Two parameters are called " + name + ".");
                if (p["value"] == null && Text(p["formula"]).Length == 0) list.Add(name + " has no value.");
                double d;
                if (Text(p["kind"]) == "length" && p["value"] != null && double.TryParse(Text(p["value"]), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && d < 0)
                    list.Add(name + " is negative.");
            }
            var planes = new HashSet<string> { "level", "centreLR", "centreFB" };
            foreach (var p in Items("planes"))
            {
                planes.Add(Text(p["id"]));
                if (Text(p["centredPairWith"]).Length > 0) planes.Add(Text(p["centredPairWith"]));
            }
            foreach (var p in Items("planes")) Known(list, names, Text(p["parameter"]), "Plane " + Text(p["id"]), "parameter");
            var solids = new HashSet<string>(Items("solids").Select(s => Text(s["id"])));
            foreach (var s in Items("solids"))
            {
                var who = "Solid " + Text(s["id"]);
                if (Text(s["type"]) == "unsupported") list.Add(who + " cannot be built from a recipe yet: " + Text(s["note"]));
                foreach (var axis in new[] { "x", "y", "z" })
                    if (s[axis] is JsonArray)
                        foreach (var id in (JsonArray)s[axis]) Known(list, planes, Text(id), who, "plane");
                Known(list, names, Text(s["diameter"]), who, "parameter");
                Known(list, names, Text(s["length"]), who, "parameter");
            }
            foreach (var c in Items("connectors"))
            {
                var who = "Connector " + Text(c["id"]);
                Known(list, solids, Text(c["hostSolid"]), who, "solid");
                foreach (var key in new[] { "diameter", "width", "height" }) Known(list, names, Text(c[key]), who, "parameter");
            }
            foreach (var y in Items("symbols")) if (y["sketch"] is JsonObject)
                    foreach (var i in ((JsonArray)y["sketch"]["Items"]).OfType<JsonObject>().Where(i => Text(i["Kind"]) == "Label"))
                    {
                        var p = Text(i["Parameter"]); var who = "A label in " + Text(y["id"]);
                        if (p.Length == 0) list.Add(who + " has no parameter: " + Text(i["Description"])); else Known(list, names, p, who, "parameter");
                    }
            foreach (var y in Items("symbols")) if (y["sizes"] is JsonArray)
                    foreach (var z in ((JsonArray)y["sizes"]).OfType<JsonObject>())
                    {
                        var p = Text(z["parameter"]); var who = "A size in " + Text(y["id"]);
                        if (p.Length == 0) { list.Add(who + " has no parameter (drawn at " + Text(z["drawnSize"]) + " mm)."); continue; }
                        Known(list, names, p, who, "parameter");
                        var found = Items("parameters").FirstOrDefault(q => string.Equals(Text(q["name"]), p, StringComparison.OrdinalIgnoreCase));
                        if (found != null && Text(found["kind"]) != "length") list.Add(who + " is driven by " + p + ", which is not a length.");
                    }
            foreach (var q in Items("questions"))
                if (!Answered(q)) list.Add("Unanswered: " + Text(q["ask"]));
            return list;
        }

        static void Known(List<string> list, HashSet<string> set, string id, string who, string what)
        {
            if (id.Length > 0 && !set.Contains(id)) list.Add(who + " refers to a " + what + " that is not in the recipe: " + id);
        }

        /// <summary>A question tied to a parameter is answered by giving it a value; others need typed text.</summary>
        public bool Answered(JsonObject q)
        {
            var p = ParameterFor(q);
            return p != null ? p["value"] != null : Text(q["answer"]).Trim().Length > 0;
        }

        public JsonObject ParameterFor(JsonObject q)
        {
            var field = Text(q["field"]);
            return field.Length == 0 ? null : Items("parameters").FirstOrDefault(p => string.Equals(Text(p["name"]), field, StringComparison.OrdinalIgnoreCase));
        }
    }
}
