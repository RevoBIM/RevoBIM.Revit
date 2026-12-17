using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.Revit.DB;

namespace RevoBIM.Tools.CoordScape
{
    /// <summary>
    /// The colour the 3D view gives an element over its material, as a shaded view shows it: an override on the element itself, else the
    /// first of the view's filters (in the view's order, enabled and visible) that it passes and that has a surface pattern colour (cable tray
    /// and the like coloured by system), else its category's override. "#rrggbb", or "" for none. Linked elements go by the filters and
    /// the categories, as a link shown "By host view" does.
    /// </summary>
    internal sealed class CsTints
    {
        private sealed class Rule
        {
            internal FilterElement Filter;
            internal HashSet<long> Categories;
            internal HashSet<long> Ids;
            internal ElementFilter Test;
            internal string Colour;
            internal string Name;
            internal int Hits;
        }

        private readonly View view;
        private readonly Document host;
        private readonly Action<string> note;
        private readonly List<Rule> rules = new List<Rule>();
        private readonly Dictionary<long, string> categories = new Dictionary<long, string>();
        internal int ByElement, ByFilter, ByCategory;

        internal CsTints(View view, Action<string> note)
        {
            this.view = view;
            host = view.Document;
            this.note = note;
            try
            {
                foreach (ElementId id in view.GetOrderedFilters())
                {
                    if (!view.GetFilterVisibility(id) || !view.GetIsFilterEnabled(id)) continue;
                    string colour = Surface(view.GetFilterOverrides(id));
                    if (colour.Length == 0) continue;
                    var rule = new Rule { Filter = host.GetElement(id) as FilterElement, Colour = colour };
                    if (rule.Filter == null) continue;
                    rule.Name = rule.Filter.Name;
                    if (rule.Filter is ParameterFilterElement parameters)
                    {
                        rule.Categories = new HashSet<long>();
                        foreach (ElementId category in parameters.GetCategories()) rule.Categories.Add(category.Value);
                        rule.Test = parameters.GetElementFilter();
                    }
                    else if (rule.Filter is SelectionFilterElement chosen)
                    {
                        rule.Ids = new HashSet<long>();
                        foreach (ElementId one in chosen.GetElementIds()) rule.Ids.Add(one.Value);
                    }
                    else continue;
                    rules.Add(rule);
                }
            }
            catch (Exception error) { note("view filters not read: " + error.Message); }
            note("filters with a surface colour in the view: " + rules.Count + (rules.Count > 0 ? " (" + string.Join(", ", rules.ConvertAll(r => r.Name + " " + r.Colour)) + ")" : ""));
        }

        /// <summary>The surface pattern's colour an override gives, or "".</summary>
        internal static string Surface(OverrideGraphicSettings o)
        {
            if (o == null) return "";
            try
            {
                if (o.SurfaceForegroundPatternId != ElementId.InvalidElementId && o.IsSurfaceForegroundPatternVisible && o.SurfaceForegroundPatternColor.IsValid) return Hex(o.SurfaceForegroundPatternColor);
                if (o.SurfaceBackgroundPatternId != ElementId.InvalidElementId && o.IsSurfaceBackgroundPatternVisible && o.SurfaceBackgroundPatternColor.IsValid) return Hex(o.SurfaceBackgroundPatternColor);
            }
            catch (Exception) { }
            return "";
        }

        private static string Hex(Color c) { return "#" + c.Red.ToString("x2", CultureInfo.InvariantCulture) + c.Green.ToString("x2", CultureInfo.InvariantCulture) + c.Blue.ToString("x2", CultureInfo.InvariantCulture); }

        /// <summary>The element's colour in the view, or "".</summary>
        internal string Of(Document doc, Element element)
        {
            if (element == null) return "";
            bool own = doc.Equals(host);
            try
            {
                if (own)
                {
                    string mine = Surface(view.GetElementOverrides(element.Id));
                    if (mine.Length > 0) { ByElement++; return mine; }
                }
                Category category = element.Category;
                long kind = category == null ? 0 : category.Id.Value;
                foreach (Rule rule in rules)
                {
                    if (rule.Ids != null) { if (own && rule.Ids.Contains(element.Id.Value)) { rule.Hits++; ByFilter++; return rule.Colour; } continue; }
                    if (category == null || !rule.Categories.Contains(kind)) continue;
                    bool passes;
                    try { passes = rule.Test == null || rule.Test.PassesFilter(element); }
                    catch (Exception) { passes = false; }
                    if (passes) { rule.Hits++; ByFilter++; return rule.Colour; }
                }
                // A link's own categories are not the host's: only Revit's built-in ones (numbered below nought) are the same.
                if (category == null || !own && kind > 0) return "";
                if (!categories.TryGetValue(kind, out string colour)) categories[kind] = colour = Surface(view.GetCategoryOverrides(category.Id));
                if (colour.Length > 0) ByCategory++;
                return colour;
            }
            catch (Exception) { return ""; }
        }

        internal void Report()
        {
            note("view colours: " + ByElement + " by element override, " + ByFilter + " by filter, " + ByCategory + " by category override" +
                 (rules.Count > 0 ? "; " + string.Join(", ", rules.ConvertAll(r => r.Name + " " + r.Hits)) : ""));
        }

        /// <summary>The view's filters as far as their colours go, for the view's fingerprint: one changed is everything drawn again.</summary>
        internal static string Print(View view)
        {
            try
            {
                var text = new System.Text.StringBuilder();
                foreach (ElementId id in view.GetOrderedFilters())
                    text.Append("|f").Append(id.Value).Append(view.GetIsFilterEnabled(id) ? '1' : '0').Append(view.GetFilterVisibility(id) ? '1' : '0').Append(Surface(view.GetFilterOverrides(id)));
                return text.ToString();
            }
            catch (Exception) { return ""; }
        }
    }
}
