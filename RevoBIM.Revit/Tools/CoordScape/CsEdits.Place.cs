using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace RevoBIM.Tools.CoordScape
{
    /// <summary>
    /// The viewer's family panel (CoordScape 1.5): the project's loadable families listed with how they place, their pictures, and placing one
    /// where the viewer worked out: free at a point (turned to face away from a wall when one was clicked), on the face of a host (wall devices
    /// on a wall, aligned with it), or broken into a duct or pipe as an accessory, as Revit does it.
    /// </summary>
    internal static partial class CsEdits
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // ============================================================ the list

        /// <summary>The categories whose families go on walls (sockets, switches, data outlets and other devices).</summary>
        private static readonly HashSet<BuiltInCategory> WallKinds = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_ElectricalFixtures, BuiltInCategory.OST_DataDevices, BuiltInCategory.OST_CommunicationDevices, BuiltInCategory.OST_FireAlarmDevices,
            BuiltInCategory.OST_LightingDevices, BuiltInCategory.OST_NurseCallDevices, BuiltInCategory.OST_SecurityDevices, BuiltInCategory.OST_TelephoneDevices,
            BuiltInCategory.OST_MechanicalControlDevices, BuiltInCategory.OST_AudioVisualDevices,
        };
        private static readonly HashSet<BuiltInCategory> CeilingKinds = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_LightingFixtures, BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_Sprinklers,
        };
        private static readonly HashSet<BuiltInCategory> FloorKinds = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_ElectricalEquipment, BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_PlumbingFixtures, BuiltInCategory.OST_Furniture,
            BuiltInCategory.OST_FurnitureSystems, BuiltInCategory.OST_Casework, BuiltInCategory.OST_SpecialityEquipment, BuiltInCategory.OST_GenericModel,
            BuiltInCategory.OST_Entourage, BuiltInCategory.OST_Planting,
        };
        private static readonly HashSet<BuiltInCategory> Skipped = new HashSet<BuiltInCategory>
        {
            BuiltInCategory.OST_CurtainWallPanels, BuiltInCategory.OST_CurtainWallMullions, BuiltInCategory.OST_ProfileFamilies, BuiltInCategory.OST_DetailComponents,
            BuiltInCategory.OST_StairsRailingBaluster, BuiltInCategory.OST_RailingSupport, BuiltInCategory.OST_RailingTermination, BuiltInCategory.OST_Mass,
        };

        /// <summary>
        /// Every type of the project's loadable model families that can be placed at a point, one a line: id, family, type, category, how it
        /// places (level, hosted, face, column), what it usually goes on (wall, ceiling, floor, break), how many there are, and from one
        /// placed already its box about its insertion point and the way it faces, in its own frame (feet).
        /// </summary>
        private static void Families(Document doc, CsAnswer answer)
        {
            var counts = new Dictionary<long, int>();
            var sample = new Dictionary<long, FamilyInstance>();
            var disciplines = new Dictionary<string, KeyValuePair<string, string>>();
            var symbols = new Dictionary<string, string>();
            foreach (FamilyInstance one in new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>())
            {
                long type = one.GetTypeId().Value;
                counts[type] = counts.TryGetValue(type, out int n) ? n + 1 : 1;
                if (!sample.ContainsKey(type) && one.SuperComponent == null && one.Location is LocationPoint) sample[type] = one;
            }
            foreach (FamilySymbol symbol in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
            {
                Category category = symbol.Category;
                Family family = symbol.Family;
                if (category == null || family == null || category.CategoryType != CategoryType.Model || category.IsTagCategory) continue;
                BuiltInCategory kind = category.BuiltInCategory;
                if (Skipped.Contains(kind)) continue;
                string places;
                switch (family.FamilyPlacementType)
                {
                    case FamilyPlacementType.OneLevelBased: places = "level"; break;
                    case FamilyPlacementType.OneLevelBasedHosted: places = "hosted"; break;
                    case FamilyPlacementType.WorkPlaneBased: places = "face"; break;
                    case FamilyPlacementType.TwoLevelsBased: places = "column"; break;
                    default: continue; // line based, adaptive, view based: not placed at one point
                }
                string usual = kind == BuiltInCategory.OST_DuctAccessory || kind == BuiltInCategory.OST_PipeAccessory ? "break"
                    : WallKinds.Contains(kind) ? "wall" : CeilingKinds.Contains(kind) ? "ceiling" : FloorKinds.Contains(kind) ? "floor" : "";
                string box = "", facing = "";
                long id = symbol.Id.Value;
                if (sample.TryGetValue(id, out FamilyInstance placed)) Frame(placed, out box, out facing);
                // Filed as the Family Catalogue files them: discipline (Transfer Single's headings), then category, with the catalogue's symbols.
                string discipline = RevoBIM.Tools.TransferSingle.TsCore.DisciplinesOf(category).FirstOrDefault() ?? "Misc";
                if (!disciplines.ContainsKey(discipline)) disciplines[discipline] = RevoBIM.UI.FamilyCatalogue.FcIcons.Discipline(discipline);
                if (!symbols.ContainsKey(category.Name)) symbols[category.Name] = RevoBIM.UI.FamilyCatalogue.FcIcons.Category(category.Name);
                answer.Lines.Add(string.Join("\t", id.ToString(Inv), Clean(symbol.FamilyName), Clean(symbol.Name), Clean(category.Name), places, usual,
                    (counts.TryGetValue(id, out int count) ? count : 0).ToString(Inv), box, facing, kind == BuiltInCategory.OST_DuctAccessory ? "duct" : kind == BuiltInCategory.OST_PipeAccessory ? "pipe" : "", Clean(discipline),
                    DefaultElevation(symbol).ToString("0.####", Inv)));
            }
            // The levels (CoordScape 1.9), for the elevation a placement is locked at: "#level", name, height from the internal origin (feet).
            foreach (Level level in new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(one => one.ProjectElevation))
                answer.Lines.Add("#level\t" + Clean(level.Name) + "\t" + level.ProjectElevation.ToString("R", Inv));
            // The symbols, once each: "#disc", its name, its path (16 x 16), its colour; "#cat", its name, its path.
            int order = 0;
            foreach (var d in disciplines.OrderBy(pair => Array.IndexOf(RevoBIM.Tools.TransferSingle.TsCore.Disciplines, pair.Key) is int at && at >= 0 ? at : 99))
                answer.Lines.Add("#disc\t" + Clean(d.Key) + "\t" + Clean(d.Value.Key ?? "") + "\t" + Clean(d.Value.Value ?? "") + "\t" + (order++).ToString(Inv));
            foreach (var c in symbols) answer.Lines.Add("#cat\t" + Clean(c.Key) + "\t" + Clean(c.Value ?? ""));
            answer.Ok = true;
            answer.Text = answer.Lines.Count(line => !line.StartsWith("#", StringComparison.Ordinal)) + " family types can be placed.";
            TidyPreviews();
        }

        /// <summary>The family type's Default Elevation (feet), as Revit places it at first; 0 where it has none.</summary>
        private static double DefaultElevation(FamilySymbol symbol)
        {
            try
            {
                Parameter p = symbol.get_Parameter(BuiltInParameter.FAMILY_FREEINST_DEFAULT_ELEVATION);
                if (p == null || !p.HasValue || p.StorageType != StorageType.Double) p = symbol.Family.get_Parameter(BuiltInParameter.FAMILY_FREEINST_DEFAULT_ELEVATION);
                return p != null && p.HasValue && p.StorageType == StorageType.Double ? p.AsDouble() : 0;
            }
            catch (Exception) { return 0; }
        }

        /// <summary>A placed instance's box about its insertion point, and the way it faces, in its own frame.</summary>
        private static void Frame(FamilyInstance one, out string box, out string facing)
        {
            box = facing = "";
            try
            {
                BoundingBoxXYZ b = one.get_BoundingBox(null);
                if (b == null) return;
                Transform back = one.GetTransform().Inverse;
                XYZ low = null, high = null;
                foreach (XYZ corner in new[] { b.Min, b.Max }.SelectMany(x => new[] { b.Min, b.Max }.SelectMany(y => new[] { b.Min, b.Max }.Select(z => new XYZ(x.X, y.Y, z.Z)))))
                {
                    XYZ p = back.OfPoint(corner);
                    low = low == null ? p : new XYZ(Math.Min(low.X, p.X), Math.Min(low.Y, p.Y), Math.Min(low.Z, p.Z));
                    high = high == null ? p : new XYZ(Math.Max(high.X, p.X), Math.Max(high.Y, p.Y), Math.Max(high.Z, p.Z));
                }
                box = string.Join(",", new[] { low.X, low.Y, low.Z, high.X, high.Y, high.Z }.Select(v => v.ToString("0.####", Inv)));
                XYZ f = back.OfVector(one.FacingOrientation);
                facing = string.Join(",", new[] { f.X, f.Y, f.Z }.Select(v => v.ToString("0.####", Inv)));
            }
            catch (Exception) { box = facing = ""; }
        }

        private static string Clean(string text) { return (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }

        // ============================================================ the pictures

        private static string PreviewFolder { get { return Path.Combine(CsLive.Folder, "coordscape_families"); } }

        /// <summary>Types' pictures as Revit draws them, as PNG files the viewer's page can read: id, then the file beside the live file, or nothing.</summary>
        private static void Previews(Document doc, CsAsk ask, CsAnswer answer)
        {
            Directory.CreateDirectory(PreviewFolder);
            string key = Key(doc.PathName.Length > 0 ? doc.PathName : doc.Title);
            foreach (long id in ask.Ids.Take(48))
            {
                string name = key + "_" + id.ToString(Inv) + ".png", path = Path.Combine(PreviewFolder, name);
                if (!File.Exists(path))
                {
                    try
                    {
                        if (!(doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(id)) is ElementType type)) { answer.Lines.Add(id.ToString(Inv) + "\t"); continue; }
                        using (System.Drawing.Bitmap picture = type.GetPreviewImage(new System.Drawing.Size(96, 96)))
                        {
                            if (picture == null) { answer.Lines.Add(id.ToString(Inv) + "\t"); continue; }
                            picture.Save(path + ".new", System.Drawing.Imaging.ImageFormat.Png);
                        }
                        if (File.Exists(path)) File.Delete(path);
                        File.Move(path + ".new", path);
                    }
                    catch (Exception error) { Log("no picture for " + id + ": " + error.Message); answer.Lines.Add(id.ToString(Inv) + "\t"); continue; }
                }
                answer.Lines.Add(id.ToString(Inv) + "\tcoordscape_families/" + name);
            }
            answer.Ok = true;
        }

        /// <summary>Pictures not used for a week go: a family reloaded since has a new one.</summary>
        private static void TidyPreviews()
        {
            try
            {
                if (!Directory.Exists(PreviewFolder)) return;
                foreach (string file in Directory.GetFiles(PreviewFolder))
                    if ((DateTime.Now - File.GetLastWriteTime(file)).TotalDays > 7) File.Delete(file);
            }
            catch (Exception) { /* next time */ }
        }

        private static string Key(string text)
        {
            uint hash = 2166136261;
            foreach (char c in text.ToLowerInvariant()) { hash ^= c; hash *= 16777619; }
            return hash.ToString("x8", Inv);
        }

        private static void Log(string text) { CsSession.Log(text); }

        // ============================================================ placing

        /// <summary>
        /// Ids: the type, then the element it goes on (none: free). Numbers: the point, a point the face's normal away from it (or the run's
        /// way, for "break"), the turn in radians. Text: free, face or break.
        /// </summary>
        private static void Place(Document doc, CsAsk ask, CsAnswer answer)
        {
            if (ask.Ids.Count < 1 || ask.Numbers.Length < 7) throw new ArgumentException("a type and a point are needed");
            if (doc.IsFamilyDocument) { answer.Text = "Families are placed in a project."; return; }
            if (!(doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(ask.Ids[0])) is FamilySymbol symbol)) { answer.Text = "That type is no longer in the project. Refresh the list."; return; }
            Element host = ask.Ids.Count > 1 ? doc.GetElement(RevoBIM.Helpers.RevitCompat.Id(ask.Ids[1])) : null;
            var point = new XYZ(ask.Numbers[0], ask.Numbers[1], ask.Numbers[2]);
            XYZ normal = new XYZ(ask.Numbers[3], ask.Numbers[4], ask.Numbers[5]) - point;
            normal = normal.GetLength() > 1e-9 ? normal.Normalize() : null;
            double angle = ask.Numbers[6];
            string how = (ask.Text ?? "").Trim();
            Level level = LevelBelow(doc, point.Z);
            // Locked at an elevation (CoordScape 1.9): that far above the level below the point, whatever was clicked; a run broken into keeps its own.
            bool locked = ask.Numbers.Length >= 8 && ask.Numbers[7] > -1e8 && how != "break";
            if (locked)
            {
                Level below = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(one => one.ProjectElevation).LastOrDefault(one => one.ProjectElevation <= point.Z + 1e-3) ?? level;
                if (below != null) { level = below; point = new XYZ(point.X, point.Y, below.ProjectElevation + ask.Numbers[7]); }
            }
            string name = symbol.FamilyName + " : " + symbol.Name;
            using (var t = new Transaction(doc, "CoordScape place " + symbol.FamilyName))
            {
                t.Start();
                Quiet(t);
                if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
                FamilyInstance placed = null;
                string said = "", why = "";
                if (how == "break" && host is MEPCurve run) placed = Try(doc, () => BreakIn(doc, run, symbol, point, level, angle), ref why, out said, "broken into the " + Name(run));
                else if (how == "face" && host != null && normal != null) placed = Try(doc, () => OnFace(doc, host, symbol, point, normal, angle, level), ref why, out said, "on the " + Name(host));
                if (placed == null)
                {
                    if (symbol.Family.FamilyPlacementType == FamilyPlacementType.OneLevelBasedHosted)
                    {
                        answer.Text = name + " needs a host: click a wall (or the ceiling or floor it is made for) of this model." + (why.Length > 0 ? " " + why : "");
                        return;
                    }
                    placed = Free(doc, symbol, point, normal, angle, level);
                    said = (level != null ? "on " + level.Name : "") + (why.Length > 0 ? " (" + why + ")" : "");
                }
                Commit(t);
                answer.Ok = true;
                answer.Can = "made:" + placed.Id.Value;
                answer.Text = "Placed " + name + " (" + placed.Id.Value + ")" + (said.Length > 0 ? " " + said : "") + (locked ? ", " + Mm(ask.Numbers[7]) + " mm above " + (level?.Name ?? "the level") : "") + ".";
            }
        }

        private static string Name(Element element) { return (element.Category?.Name ?? "element").ToLowerInvariant(); }

        /// <summary>One way of placing, tried apart: when it fails nothing of it is kept, and why is told.</summary>
        private static FamilyInstance Try(Document doc, Func<FamilyInstance> place, ref string why, out string said, string where)
        {
            said = "";
            using (var sub = new SubTransaction(doc))
            {
                sub.Start();
                try
                {
                    FamilyInstance one = place();
                    if (one == null) { sub.RollBack(); return null; }
                    doc.Regenerate();
                    sub.Commit();
                    said = where;
                    return one;
                }
                catch (Exception error)
                {
                    sub.RollBack();
                    why = error.Message;
                    Log("place: " + where + " failed: " + error.Message);
                    return null;
                }
            }
        }

        private static Level LevelBelow(Document doc, double z)
        {
            List<Level> levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(one => one.Elevation).ToList();
            return levels.LastOrDefault(one => one.Elevation <= z + 1e-6) ?? levels.FirstOrDefault();
        }

        /// <summary>
        /// At the point on the level below, turned the user's quarter turns, and to face away from a wall clicked (the normal, when it is level).
        /// Where Revit put it is checked: a level based family can take the level's height and not the point's.
        /// </summary>
        private static FamilyInstance Free(Document doc, FamilySymbol symbol, XYZ point, XYZ normal, double angle, Level level)
        {
            FamilyPlacementType kind = symbol.Family.FamilyPlacementType;
            StructuralType structural = kind == FamilyPlacementType.TwoLevelsBased ? StructuralType.Column : StructuralType.NonStructural;
            FamilyInstance placed = null;
            Exception trouble = null;
            if (level != null) { try { placed = doc.Create.NewFamilyInstance(point, symbol, level, structural); } catch (Exception error) { trouble = error; } }
            if (placed == null && level != null && kind == FamilyPlacementType.WorkPlaneBased)
            {
                // On the level's plane, then up to the point.
                try { placed = doc.Create.NewFamilyInstance(level.GetPlaneReference(), new XYZ(point.X, point.Y, level.ProjectElevation), XYZ.BasisX, symbol); }
                catch (Exception error) { trouble = error; }
            }
            if (placed == null) { try { placed = doc.Create.NewFamilyInstance(point, symbol, structural); } catch (Exception error) { trouble = error; } }
            if (placed == null) throw new InvalidOperationException("Revit placed nothing: " + trouble?.Message);
            doc.Regenerate();
            if (placed.Location is LocationPoint at && at.Point.DistanceTo(point) > 1e-3) { ElementTransformUtils.MoveElement(doc, placed.Id, point - at.Point); doc.Regenerate(); }
            double turn = angle;
            if (normal != null && Math.Abs(normal.Z) < 0.5)
            {
                XYZ want = new XYZ(normal.X, normal.Y, 0).Normalize(), now = placed.FacingOrientation;
                now = new XYZ(now.X, now.Y, 0);
                if (now.GetLength() > 1e-6) turn += Math.Atan2(want.Y, want.X) - Math.Atan2(now.Y, now.X);
            }
            turn = Math.IEEERemainder(turn, 2 * Math.PI);
            if (Math.Abs(turn) > 1e-6 && placed.Location is LocationPoint middle)
                ElementTransformUtils.RotateElement(doc, placed.Id, Line.CreateUnbound(middle.Point, XYZ.BasisZ), turn);
            return placed;
        }

        /// <summary>
        /// On the face of the host that holds the point: a face based family on the face itself (turned in the face by the quarter turns), one
        /// hosted by a wall on the wall, facing out. Null when the family is placed some other way.
        /// </summary>
        private static FamilyInstance OnFace(Document doc, Element host, FamilySymbol symbol, XYZ point, XYZ normal, double angle, Level level)
        {
            FamilyPlacementType kind = symbol.Family.FamilyPlacementType;
            if (kind == FamilyPlacementType.OneLevelBasedHosted)
            {
                FamilyInstance placed = level != null ? doc.Create.NewFamilyInstance(point, symbol, host, level, StructuralType.NonStructural) : doc.Create.NewFamilyInstance(point, symbol, host, StructuralType.NonStructural);
                doc.Regenerate();
                if (placed.FacingOrientation.DotProduct(normal) < -0.1 && placed.CanFlipFacing) { placed.flipFacing(); doc.Regenerate(); }
                if (placed.Location is LocationPoint at && Math.Abs(at.Point.Z - point.Z) > 1e-3) { ElementTransformUtils.MoveElement(doc, placed.Id, new XYZ(0, 0, point.Z - at.Point.Z)); doc.Regenerate(); }
                return placed;
            }
            if (kind != FamilyPlacementType.WorkPlaneBased) return null;
            Reference face = FaceAt(host, point, normal, out XYZ on);
            if (face == null) throw new InvalidOperationException("no face of the " + Name(host) + " was found there");
            XYZ along = Math.Abs(normal.Z) < 0.9 ? XYZ.BasisZ.CrossProduct(normal).Normalize() : XYZ.BasisX;
            if (Math.Abs(angle) > 1e-9) along = Transform.CreateRotation(normal, angle).OfVector(along);
            return doc.Create.NewFamilyInstance(face, on, along, symbol);
        }

        /// <summary>The flat face of the element that the point is on, facing the normal's way; the point on it.</summary>
        private static Reference FaceAt(Element host, XYZ point, XYZ normal, out XYZ on)
        {
            on = point;
            var options = new Options { ComputeReferences = true, DetailLevel = ViewDetailLevel.Fine };
            GeometryElement shape = host.get_Geometry(options);
            if (shape == null) return null;
            Reference best = null;
            double nearest = 0.5; // feet: the page's point is on what it drew, which can be a little off Revit's face
            foreach (Solid solid in Solids(shape))
                foreach (Face one in solid.Faces)
                {
                    if (!(one is PlanarFace flat) || flat.Reference == null || flat.FaceNormal.DotProduct(normal) < 0.8) continue;
                    IntersectionResult hit = flat.Project(point);
                    if (hit == null || hit.Distance >= nearest) continue;
                    nearest = hit.Distance; best = flat.Reference; on = hit.XYZPoint;
                }
            return best;
        }

        private static IEnumerable<Solid> Solids(GeometryElement shape)
        {
            foreach (GeometryObject one in shape)
            {
                if (one is Solid solid && solid.Faces.Size > 0) yield return solid;
                else if (one is GeometryInstance inner) foreach (Solid deeper in Solids(inner.GetInstanceGeometry())) yield return deeper;
            }
        }

        /// <summary>
        /// A duct or pipe accessory broken into the run, as Revit does when one is placed on a duct: first Revit's own way (the run as the
        /// host), else by hand: placed, turned along the run, sized to it, and the run cut either side of it and joined to its two ends.
        /// </summary>
        private static FamilyInstance BreakIn(Document doc, MEPCurve run, FamilySymbol symbol, XYZ point, Level level, double angle)
        {
            if (!(run.Location is LocationCurve curve) || !(curve.Curve is Line line)) throw new InvalidOperationException("only a straight " + Name(run) + " is broken into");
            XYZ a = line.GetEndPoint(0), b = line.GetEndPoint(1), way = (b - a).Normalize();
            double length = line.Length, along = Math.Max(0, Math.Min(length, (point - a).DotProduct(way)));
            XYZ on = a + way * along;
            Domain domain = Nearest(run.ConnectorManager, a)?.Domain ?? Domain.DomainUndefined;

            using (var sub = new SubTransaction(doc))
            {
                sub.Start();
                try
                {
                    FamilyInstance own = doc.Create.NewFamilyInstance(on, symbol, run, StructuralType.NonStructural);
                    doc.Regenerate();
                    List<Connector> made = Ends(own, domain);
                    if (made.Count >= 2 && made.All(one => one.IsConnected))
                    {
                        if (Math.Abs(angle) > 1e-9) { XYZ mid = (made[0].Origin + made[1].Origin) / 2; ElementTransformUtils.RotateElement(doc, own.Id, Line.CreateUnbound(mid, way), angle); }
                        sub.Commit();
                        return own;
                    }
                    sub.RollBack();
                }
                catch (Exception error) { sub.RollBack(); Log("place: Revit's own break in failed: " + error.Message); }
            }

            FamilyInstance placed = level != null ? doc.Create.NewFamilyInstance(on, symbol, level, StructuralType.NonStructural) : doc.Create.NewFamilyInstance(on, symbol, StructuralType.NonStructural);
            doc.Regenerate();
            List<Connector> ends = Ends(placed, domain);
            if (ends.Count < 2) throw new InvalidOperationException(symbol.FamilyName + " has no two " + (domain == Domain.DomainHvac ? "duct" : domain == Domain.DomainPiping ? "pipe" : "") + " connectors to break in with");
            XYZ d = ends[1].Origin - ends[0].Origin;
            if (d.GetLength() < 1e-6) throw new InvalidOperationException(symbol.FamilyName + "'s connectors are in one place");
            d = d.Normalize();
            double turn = d.AngleTo(way);
            if (turn > 1e-6 && turn < Math.PI - 1e-6)
            {
                ElementTransformUtils.RotateElement(doc, placed.Id, Line.CreateUnbound(ends[0].Origin, d.CrossProduct(way).Normalize()), turn);
                doc.Regenerate();
            }
            Connector sample = Nearest(run.ConnectorManager, a);
            foreach (Connector end in Ends(placed, domain).Take(2))
            {
                try
                {
                    if (sample.Shape == ConnectorProfileType.Round) end.Radius = sample.Radius;
                    else { end.Width = sample.Width; end.Height = sample.Height; }
                }
                catch (Exception) { /* its size is the family's own */ }
            }
            doc.Regenerate();
            ends = Ends(placed, domain);
            XYZ middle = (ends[0].Origin + ends[1].Origin) / 2;
            if (Math.Abs(angle) > 1e-9) { ElementTransformUtils.RotateElement(doc, placed.Id, Line.CreateUnbound(middle, way), angle); doc.Regenerate(); }
            ElementTransformUtils.MoveElement(doc, placed.Id, on - middle);
            doc.Regenerate();
            ends = Ends(placed, domain).OrderBy(one => (one.Origin - a).DotProduct(way)).ToList();
            double s0 = (ends[0].Origin - a).DotProduct(way), s1 = (ends[1].Origin - a).DotProduct(way);
            const double least = 1.0 / 12;
            if (s0 < least || s1 > length - least) throw new InvalidOperationException("that is too near an end of the " + Name(run) + " for " + symbol.FamilyName);

            // The run is cut either side: what is joined at its far end goes to the second piece, as Split does.
            Connector endOld = Nearest(run.ConnectorManager, b);
            List<Connector> joined = endOld != null && endOld.IsConnected ? endOld.AllRefs.Cast<Connector>().Where(c => c.Owner.Id != run.Id && c.ConnectorType != ConnectorType.Logical).ToList() : new List<Connector>();
            foreach (Connector other in joined) endOld.DisconnectFrom(other);
            ElementId copyId = ElementTransformUtils.CopyElement(doc, run.Id, XYZ.Zero).First();
            var copy = (MEPCurve)doc.GetElement(copyId);
            curve.Curve = Line.CreateBound(a, ends[0].Origin);
            ((LocationCurve)copy.Location).Curve = Line.CreateBound(ends[1].Origin, b);
            doc.Regenerate();
            foreach (Connector other in joined) { try { Nearest(copy.ConnectorManager, b).ConnectTo(other); } catch (Exception) { /* left apart */ } }
            ends = Ends(placed, domain).OrderBy(one => (one.Origin - a).DotProduct(way)).ToList();
            Nearest(run.ConnectorManager, ends[0].Origin).ConnectTo(ends[0]);
            Nearest(copy.ConnectorManager, ends[1].Origin).ConnectTo(ends[1]);
            return placed;
        }

        /// <summary>A family instance's end connectors of the run's kind (all its ends when the kind is not known).</summary>
        private static List<Connector> Ends(FamilyInstance one, Domain domain)
        {
            ConnectorManager manager = one.MEPModel?.ConnectorManager;
            if (manager == null) return new List<Connector>();
            return manager.Connectors.Cast<Connector>().Where(c => c.ConnectorType == ConnectorType.End && (domain == Domain.DomainUndefined || c.Domain == domain)).ToList();
        }
    }
}
