using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using RevoBIM.Tools.TransferSingle;

namespace RevoBIM.Tools.MarkupToRvt
{
    /// <summary>Reads everything the project has to model with, in every category, for the app. Changes nothing.</summary>
    internal static class MrStockReader
    {
        private const double Mm = 304.8;

        // Parts of other elements, or shapes to make them with: never placed by themselves.
        private static readonly HashSet<BuiltInCategory> Parts = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_CurtainWallPanels, BuiltInCategory.OST_CurtainWallMullions, BuiltInCategory.OST_ProfileFamilies, BuiltInCategory.OST_StairsRailingBaluster,
            BuiltInCategory.OST_RailingSupport, BuiltInCategory.OST_RailingTermination, BuiltInCategory.OST_Mass,
        };

        internal static MrStock Read(Document doc)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var stock = new MrStock { Read = MrJob.Now() };
            // One group that cannot be read never stops the others, and is said.
            Part(stock, "Systems", () => Systems(doc, stock));
            Part(stock, "Duct types", () => Curves<DuctType>(doc, stock, "Duct", type => type.Shape.ToString()));
            Part(stock, "Flex duct types", () => Curves<FlexDuctType>(doc, stock, "Flex duct", type => type.Shape.ToString()));
            Part(stock, "Pipe types", () => Curves<PipeType>(doc, stock, "Pipe", null));
            Part(stock, "Flex pipe types", () => Curves<FlexPipeType>(doc, stock, "Flex pipe", null));
            Part(stock, "Cable tray types", () => Curves<CableTrayType>(doc, stock, "Cable tray", null));
            Part(stock, "Conduit types", () => Curves<ConduitType>(doc, stock, "Conduit", null));
            Part(stock, "Insulation and lining", () => { Plain<DuctInsulationType>(doc, stock, "Duct insulation"); Plain<PipeInsulationType>(doc, stock, "Pipe insulation"); Plain<DuctLiningType>(doc, stock, "Duct lining"); });
            Part(stock, "Sizes", () => Sizes(doc, stock));
            Part(stock, "Families", () => Families(doc, stock));
            Part(stock, "Levels", () => stock.Levels = Of<Level>(doc).OrderBy(one => one.ProjectElevation).Select(one => new MrLevel { Id = one.Id.Value, Name = one.Name, Mm = Math.Round(one.ProjectElevation * Mm, 3) }).ToList());
            Part(stock, "Worksets", () => { if (doc.IsWorkshared) stock.Worksets = new FilteredWorksetCollector(doc).OfKind(WorksetKind.UserWorkset).Select(one => one.Name).OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList(); });
            Part(stock, "Phases", () => stock.Phases = doc.Phases.Cast<Phase>().Select(one => one.Name).ToList());
            Part(stock, "Materials", () => stock.Materials = Of<Material>(doc).Select(one => one.Name).OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList());
            MrLog.Write("catalogue read: " + stock.Systems.Count + " system types, " + stock.Types.Count + " MEP types, " + stock.Families.Count + " family types" + (stock.Left.Count > 0 ? " (left out: " + string.Join("; ", stock.Left) + ")" : "") +
                        ", " + stock.Levels.Count + " levels | " + clock.ElapsedMilliseconds + " ms" + string.Concat(stock.Notes.Select(note => " | " + note)));
            return stock;
        }

        private static void Part(MrStock stock, string what, Action read)
        {
            try { read(); }
            catch (Exception error) { stock.Notes.Add(what + " could not all be read: " + error.Message); MrLog.Write(what + ": " + error); }
        }

        private static List<T> Of<T>(Document doc) where T : Element { return new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>().ToList(); }

        private static void Systems(Document doc, MrStock stock)
        {
            Dictionary<long, int> used = Of<MEPSystem>(doc).GroupBy(one => one.GetTypeId().Value).ToDictionary(group => group.Key, group => group.Count());
            void Add(MEPSystemType type, string kind)
            {
                Color colour = type.LineColor;
                stock.Systems.Add(new MrSystem
                {
                    Id = type.Id.Value, Name = type.Name, For = kind, Classification = Words(type.SystemClassification.ToString()), Abbreviation = type.Abbreviation ?? "",
                    Colour = colour != null && colour.IsValid ? colour.Red << 16 | colour.Green << 8 | colour.Blue : -1, Used = used.TryGetValue(type.Id.Value, out int n) ? n : 0,
                });
            }
            foreach (MechanicalSystemType type in Of<MechanicalSystemType>(doc).OrderBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase)) Add(type, "Duct");
            foreach (PipingSystemType type in Of<PipingSystemType>(doc).OrderBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase)) Add(type, "Pipe");
        }

        /// <summary>"SupplyAir" as "Supply Air".</summary>
        private static string Words(string text) { return System.Text.RegularExpressions.Regex.Replace(text, "(?<=[a-z])(?=[A-Z])", " "); }

        private static void Plain<T>(Document doc, MrStock stock, string kind) where T : ElementType
        {
            foreach (T type in Of<T>(doc).OrderBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase)) stock.Types.Add(new MrType { Id = type.Id.Value, Kind = kind, Family = type.FamilyName, Name = type.Name });
        }

        private static void Curves<T>(Document doc, MrStock stock, string kind, Func<T, string> shape) where T : MEPCurveType
        {
            foreach (T type in Of<T>(doc).OrderBy(one => one.FamilyName, StringComparer.CurrentCultureIgnoreCase).ThenBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var one = new MrType { Id = type.Id.Value, Kind = kind, Family = type.FamilyName, Name = type.Name, Shape = shape?.Invoke(type) };
                try
                {
                    RoutingPreferenceManager manager = type.RoutingPreferenceManager;
                    if (manager != null)
                    {
                        one.Junction = manager.PreferredJunctionType.ToString();
                        one.Routes = new List<MrRoute>();
                        foreach (RoutingPreferenceRuleGroupType group in Enum.GetValues(typeof(RoutingPreferenceRuleGroupType)))
                        {
                            if (group == RoutingPreferenceRuleGroupType.Undefined) continue;
                            var route = new MrRoute { Group = Words(group.ToString()) };
                            for (int n = 0; n < manager.GetNumberOfRules(group); n++)
                            {
                                Element part = doc.GetElement(manager.GetRule(group, n).MEPPartId);
                                string name = part is FamilySymbol symbol ? symbol.FamilyName + " : " + symbol.Name : part?.Name;
                                if (name != null && !route.Parts.Contains(name)) route.Parts.Add(name);
                            }
                            if (route.Parts.Count > 0) one.Routes.Add(route);
                        }
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException error) { one.Note = "Its routing preferences could not be read: " + error.Message; }
                stock.Types.Add(one);
            }
        }

        private static List<double> Nominal(IEnumerable<MEPSize> sizes) { return sizes.Select(size => Math.Round(size.NominalDiameter * Mm, 1)).Distinct().OrderBy(mm => mm).ToList(); }

        private static void Sizes(Document doc, MrStock stock)
        {
            foreach (KeyValuePair<DuctShape, DuctSizes> shape in DuctSizeSettings.GetDuctSizeSettings(doc)) stock.Sizes.Add(new MrSizes { Of = "Duct, " + shape.Key.ToString().ToLowerInvariant(), Mm = Nominal(shape.Value) });
            foreach (Segment segment in Of<Segment>(doc)) stock.Sizes.Add(new MrSizes { Of = "Pipe, " + segment.Name, Mm = Nominal(segment.GetSizes()) });
            stock.Sizes.Add(new MrSizes { Of = "Cable tray", Mm = Nominal(CableTraySizes.GetCableTraySizes(doc)) });
        }

        // ============================================================ families

        private static void Families(Document doc, MrStock stock)
        {
            var used = new Dictionary<long, int>();
            var placed = new Dictionary<long, FamilyInstance>();
            foreach (FamilyInstance one in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                long type = one.GetTypeId().Value;
                used[type] = used.TryGetValue(type, out int n) ? n + 1 : 1;
                if (!placed.ContainsKey(type)) placed[type] = one;
            }
            var left = new Dictionary<string, int>();
            void Leave(string why) { left[why] = left.TryGetValue(why, out int n) ? n + 1 : 1; }
            var disciplines = new Dictionary<long, string>();
            foreach (FamilySymbol symbol in Of<FamilySymbol>(doc))
            {
                Category category = symbol.Category;
                Family family = symbol.Family;
                if (category == null || family == null) { Leave("no category"); continue; }
                if (category.CategoryType != CategoryType.Model || category.IsTagCategory || category.BuiltInCategory == BuiltInCategory.OST_DetailComponents) { Leave("tags, annotation and detail items"); continue; }
                if (family.IsInPlace) { Leave("in-place families"); continue; }
                if (Parts.Contains(category.BuiltInCategory)) { Leave("profiles, masses and parts of curtain walls and railings"); continue; }
                string places = Places(family.FamilyPlacementType);
                if (places == null) { Leave("placed only in a view"); continue; }
                long id = symbol.Id.Value;
                if (!disciplines.TryGetValue(category.Id.Value, out string discipline)) disciplines[category.Id.Value] = discipline = TsCore.DisciplinesOf(category).FirstOrDefault() ?? "Misc";
                var item = new MrFamily { Id = id, Family = symbol.FamilyName, Name = symbol.Name, Category = category.Name, Discipline = discipline, Places = places, Used = used.TryGetValue(id, out int count) ? count : 0 };
                if (placed.TryGetValue(id, out FamilyInstance sample)) Look(sample, item);
                stock.Families.Add(item);
            }
            stock.Families = stock.Families.OrderBy(one => one.Category, StringComparer.CurrentCultureIgnoreCase).ThenBy(one => one.Family, StringComparer.CurrentCultureIgnoreCase).ThenBy(one => one.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            stock.Left = left.OrderByDescending(pair => pair.Value).Select(pair => pair.Value + " " + pair.Key).ToList();
        }

        private static string Places(FamilyPlacementType type)
        {
            switch (type)
            {
                case FamilyPlacementType.OneLevelBased: return "On a level";
                case FamilyPlacementType.OneLevelBasedHosted: return "Needs a host";
                case FamilyPlacementType.WorkPlaneBased: return "On a face or plane";
                case FamilyPlacementType.TwoLevelsBased: return "Between two levels";
                case FamilyPlacementType.CurveBased: case FamilyPlacementType.CurveDrivenStructural: return "Along a line";
                case FamilyPlacementType.Adaptive: return "Adaptive";
                default: return null;
            }
        }

        /// <summary>What only one that is placed can tell without opening the family: its size and its connectors.</summary>
        private static void Look(FamilyInstance sample, MrFamily item)
        {
            try
            {
                BoundingBoxXYZ box = sample.Symbol.get_BoundingBox(null) ?? sample.get_BoundingBox(null);
                if (box != null) item.Size = new[] { box.Max.X - box.Min.X, box.Max.Y - box.Min.Y, box.Max.Z - box.Min.Z }.Select(feet => Math.Round(feet * Mm)).ToArray();
                ConnectorSet connectors = sample.MEPModel?.ConnectorManager?.Connectors;
                if (connectors == null || connectors.Size == 0) return;
                item.Connectors = string.Join(", ", connectors.Cast<Connector>().Select(Say).GroupBy(text => text).Select(group => (group.Count() > 1 ? group.Count() + " x " : "") + group.Key));
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException) { /* told without them */ }
        }

        private static string Say(Connector one)
        {
            switch (one.Domain)
            {
                case Domain.DomainElectrical: return "electrical";
                case Domain.DomainCableTrayConduit: return "cable tray or conduit";
                case Domain.DomainHvac: case Domain.DomainPiping:
                    string kind = one.Domain == Domain.DomainHvac ? "duct " : "pipe ";
                    return one.Shape == ConnectorProfileType.Round ? kind + "\u00D8" + Math.Round(one.Radius * 2 * Mm) : kind + Math.Round(one.Width * Mm) + "x" + Math.Round(one.Height * Mm);
                default: return "other";
            }
        }

        // ============================================================ pictures

        /// <summary>A family type's picture as Revit draws it. False when it has none.</summary>
        internal static bool Picture(Document doc, long id, string path)
        {
            if (!(doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(id)) is ElementType type)) return false;
            using (System.Drawing.Bitmap picture = type.GetPreviewImage(new System.Drawing.Size(128, 128)))
            {
                if (picture == null) return false;
                MrFile.Whole(path, fresh => picture.Save(fresh, System.Drawing.Imaging.ImageFormat.Png));
                return true;
            }
        }
    }
}
