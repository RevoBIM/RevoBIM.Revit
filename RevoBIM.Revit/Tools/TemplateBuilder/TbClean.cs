using System;
using System.Collections.Generic;
using System.Linq;

namespace RevoBIM.Tools.TemplateBuilder
{
    /// <summary>One tick of the Clean up list: the categories it speaks for, and the mode it puts them in. Unticked is Keep all.</summary>
    public sealed class TbCleanLine
    {
        public string Text = "", Tip = "", Mode = TbMode.RemoveAll;
        public Func<string, bool> Holds;
        /// <summary>What its categories start as when one turns up later.</summary>
        public bool Starts;
    }

    /// <summary>Model Cleanup's ticks laid over the categories and their modes, which stay the only record of what goes. No Revit in here.</summary>
    public static class TbClean
    {
        private static readonly string[] Schedules = { "view:Schedule", "view:PanelSchedule", "view:ColumnSchedule" };

        public static bool IsView(string key) { return key.StartsWith("view:", StringComparison.Ordinal); }

        private static Func<string, bool> Any(params string[] keys) { return key => keys.Contains(key); }

        public static readonly TbCleanLine[] Lines =
        {
            new TbCleanLine { Text = "Delete sheets not retained", Starts = true, Mode = TbMode.KeepTicked, Holds = Any("sheets"), Tip = "Pick the sheets to keep on the Sheets to retain tab" },
            new TbCleanLine { Text = "Delete views not retained or placed", Starts = true, Mode = TbMode.KeepTicked, Holds = key => IsView(key) && key != "view:Legend" && !Schedules.Contains(key), Tip = "Pick the views to keep on the Views to retain tab. A view on a sheet that stays is always kept" },
            new TbCleanLine { Text = "Delete schedules not retained or placed", Starts = true, Mode = TbMode.KeepTicked, Holds = Any(Schedules), Tip = "Pick the schedules to keep on the Views to retain tab" },
            new TbCleanLine { Text = "Delete legends not retained or placed", Starts = true, Mode = TbMode.KeepTicked, Holds = Any("view:Legend"), Tip = "Pick the legends to keep on the Views to retain tab" },
            new TbCleanLine { Text = "Delete modelled elements", Starts = true, Holds = key => key.StartsWith("model:", StringComparison.Ordinal), Tip = "Ducts, pipes, equipment and everything else modelled. Their families and types stay" },
            new TbCleanLine { Text = "Delete groups", Holds = Any("groups"), Tip = "Placed groups and their group types" },
            new TbCleanLine { Text = "Delete rooms, spaces, areas and zones", Holds = Any("rooms", "areas", "spaces", "zones") },
            new TbCleanLine { Text = "Delete revisions and clouds", Holds = Any("revisions", "clouds"), Tip = "Revit always keeps at least one revision" },
            new TbCleanLine { Text = "Remove Revit and IFC links", Starts = true, Holds = Any("links_revit", "links_ifc", "links_coordination"), Tip = "Coordination models too" },
            new TbCleanLine { Text = "Remove CAD links and imports", Starts = true, Holds = Any("links_cad", "imports_cad") },
            new TbCleanLine { Text = "Remove point clouds", Starts = true, Holds = Any("links_cloud") },
            new TbCleanLine { Text = "Remove images and PDFs not needed", Starts = true, Holds = Any("images", "links_pdf"), Tip = "A picture on a sheet, view or family type that stays is kept" },
            new TbCleanLine { Text = "Delete unused view templates", Mode = TbMode.RemoveUnused, Holds = Any("view_templates") },
            new TbCleanLine { Text = "Delete unused view filters", Mode = TbMode.RemoveUnused, Holds = Any("view_filters") },
        };

        public static List<TbCategory> Of(TbProject project, TbCleanLine line) { return project.Categories.Where(c => line.Holds(c.Key)).ToList(); }

        /// <summary>Ticked, not ticked, or null when its categories are set in another way on the Item by item tab.</summary>
        public static bool? State(TbProject project, TbCleanLine line)
        {
            List<TbCategory> held = Of(project, line);
            if (held.Count == 0) return line.Starts;
            return held.All(c => c.Mode == TbMode.KeepAll) ? false : held.All(c => c.Mode == line.Mode) ? true : (bool?)null;
        }

        public static void Set(TbProject project, TbCleanLine line, bool on)
        {
            foreach (TbCategory category in Of(project, line)) TbPlan.SetMode(category, on ? line.Mode : TbMode.KeepAll);
        }

        /// <summary>Whether a view or sheet is ticked to retain, however its category is set.</summary>
        public static bool Retained(TbCategory category, TbItem item)
        {
            return category.Mode == TbMode.KeepAll || category.Mode == TbMode.KeepTicked ? item.Ticked : !TbPlan.Removes(category.Mode, item);
        }

        public static void Retain(IEnumerable<KeyValuePair<TbCategory, TbItem>> items, bool on)
        {
            foreach (IGrouping<TbCategory, KeyValuePair<TbCategory, TbItem>> group in items.GroupBy(i => i.Key).ToList())
            {
                TbCategory category = group.Key;
                if (category.Mode != TbMode.KeepAll && category.Mode != TbMode.KeepTicked)
                {
                    // Its ticks meant remove. Turned round first, so only what was asked for changes.
                    foreach (TbItem item in category.Items) item.Ticked = !TbPlan.Removes(category.Mode, item);
                    category.Mode = TbMode.KeepTicked;
                }
                foreach (KeyValuePair<TbCategory, TbItem> one in group) one.Value.Ticked = on;
            }
        }

        /// <summary>A category of the Categories to purge list. View templates and filters have ticks of their own.</summary>
        public static bool CanPurge(TbCategory category) { return category.CanBeUnused && category.Key != "view_templates" && category.Key != "view_filters"; }

        public static bool? PurgeState(TbCategory category)
        {
            return category.Mode == TbMode.RemoveUnused ? true : category.Mode == TbMode.KeepAll ? false : (bool?)null;
        }
    }
}
