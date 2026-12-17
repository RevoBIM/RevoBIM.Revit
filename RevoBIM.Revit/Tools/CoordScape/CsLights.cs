using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Lighting;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.Tools.CoordScape
{
    /// <summary>
    /// The light sources of light fittings, as Revit renders them: the type's light (photometric web, spot, hemisphere or all round, its
    /// lumens with the light loss factor, its colour temperature and filter), and where the source is in the fitting, from the family's
    /// Light Source subcategory. The IES file of a web is looked for on this computer, as Revit itself does.
    /// </summary>
    internal sealed class CsLights
    {
        private readonly Dictionary<string, I2rLight> types = new Dictionary<string, I2rLight>();
        private readonly Dictionary<string, string> found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> folders = new List<string>();
        private readonly Action<string> note;
        private bool looked;
        internal int Fittings, Webs, Placed, Under;

        internal CsLights(Document host, Action<string> note)
        {
            this.note = note;
            try
            {
                if (!string.IsNullOrEmpty(host.PathName) && Path.IsPathRooted(host.PathName)) folders.Add(Path.GetDirectoryName(host.PathName));
            }
            catch (ArgumentException) { }
            string data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            folders.Add(Path.Combine(data, "Autodesk", "RVT " + host.Application.VersionNumber));
            try
            {
                // Options > Rendering: the folders Revit looks in for pictures and webs.
                string ini = Path.Combine(host.Application.CurrentUsersDataFolderPath, "Revit.ini");
                if (File.Exists(ini))
                    foreach (string line in File.ReadAllLines(ini).Where(line => line.StartsWith("AdditionalRenderAppearancePath", StringComparison.OrdinalIgnoreCase) && line.Contains("=")))
                        folders.AddRange(line.Substring(line.IndexOf('=') + 1).Split('|', ';').Select(one => Environment.ExpandEnvironmentVariables(one.Trim())).Where(one => one.Length > 0));
            }
            catch (Exception error) { note("lights: the folders in Revit.ini could not be read: " + error.Message); }
        }

        internal static bool IsFitting(Element element)
        {
            return element is FamilyInstance && element.Category != null && element.Category.Id.Value == (long)BuiltInCategory.OST_LightingFixtures;
        }

        /// <summary>The fitting's light, placed: its source where the family has it, shining down the fitting's own -Z. Null for none.</summary>
        internal I2rLight Of(Document doc, FamilyInstance fitting, Transform link)
        {
            I2rLight kind = TypeLight(doc, fitting);
            if (kind == null) return null;
            Fittings++;
            Transform own = fitting.GetTransform();
            Transform whole = link.Multiply(own);
            var one = new I2rLight
            {
                Kind = kind.Kind, Lumens = kind.Lumens, Colour = kind.Colour, Hotspot = kind.Hotspot, Spill = kind.Spill, Web = kind.Web,
                Down = Array(whole.OfVector(-XYZ.BasisZ).Normalize()), Across = Array(whole.OfVector(XYZ.BasisX).Normalize()),
            };
            XYZ at = Source(doc, fitting);
            if (at != null) { one.At = Array(link.OfPoint(at)); Placed++; }
            else { one.At = null; Under++; }
            return one;
        }

        private static double[] Array(XYZ p) { return new[] { p.X, p.Y, p.Z }; }

        /// <summary>The middle of what the family draws in its Light Source subcategory, in the model; null when it draws nothing there.</summary>
        private static XYZ Source(Document doc, FamilyInstance fitting)
        {
            GeometryElement shape = fitting.get_Geometry(new Options { IncludeNonVisibleObjects = true, ComputeReferences = false, DetailLevel = ViewDetailLevel.Fine });
            if (shape == null) return null;
            var points = new List<XYZ>();
            var styles = new Dictionary<long, bool>();
            bool IsSource(ElementId id)
            {
                if (id == null || id == ElementId.InvalidElementId) return false;
                if (styles.TryGetValue(id.Value, out bool known)) return known;
                Category category = (doc.GetElement(id) as GraphicsStyle)?.GraphicsStyleCategory;
                bool source = category != null && (category.Id.Value == (long)BuiltInCategory.OST_LightingFixtureSource ||
                                                   string.Equals(category.Name, "Light Source", StringComparison.OrdinalIgnoreCase));
                return styles[id.Value] = source;
            }
            void Look(GeometryElement within, int depth)
            {
                foreach (GeometryObject one in within)
                {
                    if (one is GeometryInstance inside) { if (depth < 3) Look(inside.GetInstanceGeometry(), depth + 1); continue; }
                    if (!IsSource(one.GraphicsStyleId)) continue;
                    if (one is Curve curve) points.AddRange(curve.Tessellate());
                    else if (one is Point point) points.Add(point.Coord);
                    else if (one is Solid solid && solid.Volume > 0) points.Add(solid.ComputeCentroid());
                }
            }
            Look(shape, 0);
            if (points.Count == 0) return null;
            double Mid(Func<XYZ, double> of) { return (points.Min(of) + points.Max(of)) / 2; }
            return new XYZ(Mid(p => p.X), Mid(p => p.Y), Mid(p => p.Z));
        }

        /// <summary>The light of the fitting's type, worked out once a type.</summary>
        private I2rLight TypeLight(Document doc, FamilyInstance fitting)
        {
            string key = doc.GetHashCode() + ":" + fitting.GetTypeId().Value;
            if (types.TryGetValue(key, out I2rLight known)) return known;
            I2rLight one = null;
            try
            {
                LightType light = LightType.GetLightTypeFromInstance(doc, fitting.Id);
                if (light != null)
                {
                    one = new I2rLight();
                    LightDistribution spread = light.GetLightDistribution();
                    if (spread is PhotometricWebLightDistribution web) { one.Kind = 3; one.Web = Web(web.PhotometricWebFile); }
                    else if (spread is SpotLightDistribution spot) { one.Kind = 2; one.Hotspot = spot.SpotBeamAngle * 180 / Math.PI; one.Spill = Math.Max(one.Hotspot + 1, spot.SpotFieldAngle * 180 / Math.PI); }
                    else if (spread is HemisphericalLightDistribution) one.Kind = 1;
                    else one.Kind = 0;
                    // Lumens: from candelas, all round or down only as the light spreads.
                    double round = one.Kind == 0 ? 4 * Math.PI : one.Kind == 2 ? 2 * Math.PI * (1 - Math.Cos(one.Spill * Math.PI / 360)) : Math.PI;
                    InitialIntensity strength = light.GetInitialIntensity();
                    if (strength is InitialFluxIntensity flux) one.Lumens = flux.Flux;
                    else if (strength is InitialWattageIntensity watts) one.Lumens = watts.Wattage * watts.Efficacy;
                    else if (strength is InitialLuminousIntensity candelas) one.Lumens = candelas.Luminosity * round;
                    else if (strength is InitialIlluminanceIntensity lux) { double metres = lux.Distance * 0.3048; one.Lumens = lux.Illuminance * metres * metres * round; }
                    try { one.Lumens *= Math.Max(0, light.GetLossFactor().LossFactorValue); } catch (Exception) { }
                    double kelvin = 3000;
                    try { kelvin = light.GetInitialColor().TemperatureValue; } catch (Exception) { }
                    double[] colour = I2rFinishes.Kelvin(kelvin > 500 ? kelvin : 3000);
                    Color filter = light.ColorFilter;
                    if (filter != null && filter.IsValid) colour = new[] { colour[0] * filter.Red / 255.0, colour[1] * filter.Green / 255.0, colour[2] * filter.Blue / 255.0 };
                    one.Colour = colour;
                    if (one.Kind == 3) Webs++;
                }
            }
            catch (Exception error)
            {
                // Not a light: a fitting family without a light source.
                if (types.Count < 3) note("lights: " + fitting.Name + " has no light Revit can read: " + error.Message);
                one = null;
            }
            types[key] = one;
            return one;
        }

        /// <summary>An IES file by the name the family gives it: as it is, beside the model, in Revit's libraries or the rendering folders. "" when not here.</summary>
        private string Web(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            if (found.TryGetValue(name, out string known)) return known;
            string file = "";
            try
            {
                if (Path.IsPathRooted(name) && File.Exists(name)) file = name;
                else
                {
                    if (!looked)
                    {
                        looked = true;
                        foreach (string folder in folders.Where(Directory.Exists))
                        {
                            try
                            {
                                foreach (string one in Directory.EnumerateFiles(folder, "*.ies", SearchOption.AllDirectories).Take(20000))
                                    if (!found.ContainsKey("\\" + Path.GetFileName(one))) found["\\" + Path.GetFileName(one)] = one;
                            }
                            catch (Exception) { /* a folder that cannot be read */ }
                        }
                    }
                    found.TryGetValue("\\" + Path.GetFileName(name), out file);
                }
            }
            catch (ArgumentException) { file = ""; }
            file = file ?? "";
            if (file.Length == 0) missing.Add(name);
            found[name] = file;
            return file;
        }

        internal void Report()
        {
            if (Fittings == 0) return;
            note("lights: " + Fittings + " light fittings, " + Placed + " at their light source, " + Under + " under the fitting (no Light Source drawn); " + Webs + " types with a photometric web" +
                 (missing.Count > 0 ? "; IES files not on this computer (shone as a hemisphere): " + string.Join("; ", missing.Take(8)) : "") + "; looked in " + string.Join("; ", folders));
        }
    }
}
