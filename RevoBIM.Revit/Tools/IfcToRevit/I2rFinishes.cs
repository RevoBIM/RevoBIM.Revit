using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Visual;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>
    /// What Revit's materials look like when rendered, for the Revit Viewer's Textured and Realistic displays: the picture and its size, how smooth
    /// the surface is and whether it is a metal. Each kind of appearance names its properties its own way, so they are looked for by what the names say.
    /// </summary>
    internal sealed class I2rFinishes
    {
        private const string Shared = @"Autodesk Shared\Materials\Textures";
        private static readonly Regex Colour = new Regex("diffuse|albedo|metal_f0|_color$", RegexOptions.IgnoreCase);
        private static readonly Regex NotColour = new Regex("tint|bump|normal|cutout|illum|emission|luminance|by_object|transmi|reflect|opaque_f0|bottom", RegexOptions.IgnoreCase);

        private readonly Document doc;
        private readonly Action<string> note;
        private readonly List<string> roots = new List<string>();
        private Dictionary<string, Asset> library;
        private readonly HashSet<string> missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private int pictured, plain, failed;

        internal I2rFinishes(Document doc, Action<string> note)
        {
            this.doc = doc;
            this.note = note;
            foreach (Environment.SpecialFolder folder in new[] { Environment.SpecialFolder.CommonProgramFilesX86, Environment.SpecialFolder.CommonProgramFiles })
                roots.Add(Path.Combine(Environment.GetFolderPath(folder), Shared));
            try
            {
                // Options > Rendering: more folders to look for pictures in.
                string ini = Path.Combine(doc.Application.CurrentUsersDataFolderPath, "Revit.ini");
                if (File.Exists(ini))
                    foreach (string line in File.ReadAllLines(ini).Where(line => line.StartsWith("AdditionalRenderAppearancePath", StringComparison.OrdinalIgnoreCase) && line.Contains("=")))
                        roots.AddRange(line.Substring(line.IndexOf('=') + 1).Split('|', ';').Select(one => Environment.ExpandEnvironmentVariables(one.Trim())).Where(one => one.Length > 0));
            }
            catch (Exception error) { note("3D review, the picture folders in Revit.ini could not be read: " + error.Message); }
            roots.RemoveAll(one => !Directory.Exists(one));
        }

        /// <summary>Null when the material says nothing of its own.</summary>
        internal I2rFinish Of(Material material)
        {
            if (material == null) return null;
            var finish = new I2rFinish { Gloss = Math.Max(0, Math.Min(1, material.Smoothness / 100.0)) };
            try
            {
                Asset asset = Look(material);
                if (asset != null) Read(asset, finish);
            }
            catch (Exception error)
            {
                if (failed++ < 5) note("3D review, the appearance of " + material.Name + " could not be read: " + error.Message);
            }
            if (finish.Picture.Length > 0) pictured++; else plain++;
            return finish;
        }

        internal void Report()
        {
            note("3D review, materials: " + pictured + " with a picture, " + plain + " without, " + failed + " whose appearance could not be read" +
                 (missing.Count > 0 ? "; " + missing.Count + " pictures not on this computer: " + string.Join("; ", missing.Take(8)) : "") + "; looked in " + string.Join("; ", roots));
        }

        private Asset Look(Material material)
        {
            if (material.AppearanceAssetId == null || material.AppearanceAssetId == ElementId.InvalidElementId) return null;
            Asset asset = (doc.GetElement(material.AppearanceAssetId) as AppearanceAssetElement)?.GetRenderingAsset();
            if (asset == null || asset.Size > 0) return asset;
            // One straight from Autodesk's library is empty here, and has to be had from there by its name.
            if (library == null)
            {
                library = new Dictionary<string, Asset>();
                foreach (Asset one in doc.Application.GetAssets(AssetType.Appearance)) library[one.Name] = one;
            }
            return library.TryGetValue(asset.Name, out Asset found) ? found : null;
        }

        private void Read(Asset asset, I2rFinish finish)
        {
            var all = new List<AssetProperty>();
            for (int index = 0; index < asset.Size; index++) if (asset[index] != null) all.Add(asset[index]);
            AssetProperty Find(string end) { return all.FirstOrDefault(one => (one.Name ?? "").EndsWith(end, StringComparison.OrdinalIgnoreCase)); }
            bool Has(string start) { return all.Any(one => (one.Name ?? "").StartsWith(start, StringComparison.OrdinalIgnoreCase)); }

            double? gloss = Number(Find("generic_glossiness")), rough = Number(Find("surface_roughness")), steps = Number(Find("_finish")) ?? Number(Find("_application"));
            if (gloss != null) finish.Gloss = gloss.Value > 1 ? gloss.Value / 100 : gloss.Value;
            else if (rough != null) finish.Gloss = 1 - rough.Value;
            else if (Has("glazing_") || Has("solidglass_") || Has("water_") || Has("mirror_")) finish.Gloss = 0.95;
            else if (Has("metallicpaint_")) finish.Gloss = 0.75;
            else if (Has("wallpaint_")) finish.Gloss = 0.1 + 0.12 * (steps ?? 0);    // flat first, gloss last
            else if (steps != null && !Has("concrete_")) finish.Gloss = 0.85 - 0.22 * steps.Value; // the other way round
            else if (Has("concrete_") || Has("masonrycmu_")) finish.Gloss = 0.15;
            finish.Gloss = Math.Max(0, Math.Min(1, finish.Gloss));
            finish.Metal = Flag(Find("generic_is_metal")) || Has("metal_") || Has("mirror_");

            // The main colour, and the picture in its place. A coating's comes after what it lies on.
            foreach (AssetProperty one in all.Where(one => Colour.IsMatch(one.Name ?? "") && !NotColour.IsMatch(one.Name ?? "")).OrderBy(one => one.Name.StartsWith("surface_") ? 1 : 0))
            {
                if (one.NumberOfConnectedProperties > 0 && one.GetSingleConnectedAsset() is Asset map && map.FindByName("unifiedbitmap_Bitmap") is AssetPropertyString path)
                {
                    string file = Picture(path.Value);
                    if (file.Length == 0) continue;
                    finish.Picture = file;
                    finish.Wide = Metres(map.FindByName("texture_RealWorldScaleX"));
                    finish.High = Metres(map.FindByName("texture_RealWorldScaleY"));
                    finish.Turn = Number(map.FindByName("texture_WAngle")) ?? 0;
                    double bright = Number(map.FindByName("unifiedbitmap_RGBAmount")) ?? 1;
                    finish.Tint = new[] { bright, bright, bright };
                    break;
                }
            }
            if (finish.Picture.Length > 0)
            {
                double? fade = Number(Find("generic_diffuse_image_fade"));
                if (fade != null) finish.Fade = Math.Max(0, Math.Min(1, fade.Value > 1 ? fade.Value / 100 : fade.Value));
                if (Flag(Find("common_Tint_toggle")) && Paint(Find("common_Tint_color")) is double[] tint) finish.Tint = finish.Tint.Zip(tint, (a, b) => a * b).ToArray();
            }
            if (!Flag(Find("color_by_object")))
                finish.Paint = new[] { "generic_diffuse", "opaque_albedo", "metal_f0", "layered_diffuse", "wallpaint_color", "metallicpaint_base_color", "concrete_color", "plasticvinyl_color", "ceramic_color" }
                    .Select(name => Paint(Find(name))).FirstOrDefault(one => one != null);

            // The bump map: Generic's, or the relief of a ceramic, stone, masonry, metal or concrete pattern, or an advanced material's normal.
            // Only a picture of heights is taken; a normal map, a noise or a checker is left out.
            foreach (AssetProperty one in all.Where(one => Relief.IsMatch(one.Name ?? "")))
            {
                if (one.NumberOfConnectedProperties == 0 || !(one.GetSingleConnectedAsset() is Asset map)) continue;
                if (!((map.FindByName("bumpmap_Bitmap") ?? map.FindByName("unifiedbitmap_Bitmap")) is AssetPropertyString bitmap)) continue;
                if ((Number(map.FindByName("bumpmap_Type")) ?? 0) == 1) continue;
                string file = Picture(bitmap.Value);
                if (file.Length == 0) continue;
                finish.Bump = file;
                finish.BumpWide = Metres(map.FindByName("texture_RealWorldScaleX"));
                finish.BumpHigh = Metres(map.FindByName("texture_RealWorldScaleY"));
                finish.BumpTurn = Number(map.FindByName("texture_WAngle")) ?? 0;
                // How deep: the map's own depth, else the amount beside it (Generic's goes about -2 to 2), a millimetre and a half each.
                string stem = one.Name.Substring(0, one.Name.LastIndexOf('_') + 1);
                double? amount = Number(all.FirstOrDefault(other => other.Name.StartsWith(stem, StringComparison.OrdinalIgnoreCase) && Depth.IsMatch(other.Name.Substring(stem.Length))));
                double deep = map.FindByName("bumpmap_Depth") is AssetPropertyDistance depth ? UnitUtils.Convert(depth.Value, depth.GetUnitTypeId(), UnitTypeId.Meters) : 0;
                finish.BumpDepth = Math.Abs(deep) > 1e-6 ? deep * (amount ?? 1) : 0.0015 * (amount ?? 1);
                finish.BumpDepth = Math.Max(-0.02, Math.Min(0.02, finish.BumpDepth));
                break;
            }

            // How much it reflects, straight on and from the side (Generic's reflectivity).
            double? straight = Number(Find("_reflectivity_at_0deg")), side = Number(Find("_reflectivity_at_90deg"));
            if (straight != null) finish.Reflect0 = Share(straight.Value);
            if (side != null) finish.Reflect90 = Share(side.Value);
            if (finish.Reflect0 >= 0 && finish.Reflect90 < 0) finish.Reflect90 = Math.Max(finish.Reflect0, 0.5);

            // Self illumination: Generic's luminance, its filter colour and its colour temperature; an advanced material's emission.
            double? glow = Number(Find("_self_illum_luminance")) ?? Number(Find("opaque_luminance")) ?? Number(Find("_luminance"));
            if (glow != null && glow.Value > 0)
            {
                finish.Glow = glow.Value;
                double[] colour = Paint(Find("_self_illum_filter_map")) ?? Paint(Find("opaque_luminance_color")) ?? Paint(Find("opaque_emission")) ?? new double[] { 1, 1, 1 };
                double? kelvin = Number(Find("_self_illum_color_temperature"));
                if (kelvin != null && kelvin.Value > 500) colour = colour.Zip(Kelvin(kelvin.Value), (a, b) => a * b).ToArray();
                finish.GlowColour = colour;
            }
        }

        private static readonly Regex Relief = new Regex("bump_map$|_bm_map$|pattern_map$|^surface_normal$|relief_pattern_map$", RegexOptions.IgnoreCase);
        private static readonly Regex Depth = new Regex("^(bump_amount|bm_amount|pattern_amount|pattern_height|pattern_depth|relief_amount|amount|depth|height)$", RegexOptions.IgnoreCase);

        private static double Share(double value) { return Math.Max(0, Math.Min(1, value > 1 ? value / 100 : value)); }

        /// <summary>The colour of light of a temperature in kelvins, red, green, blue to 1 (Tanner Helland's fit of the black body).</summary>
        internal static double[] Kelvin(double kelvin)
        {
            double t = Math.Max(1000, Math.Min(40000, kelvin)) / 100, r, g, b;
            if (t <= 66) { r = 255; g = 99.4708025861 * Math.Log(t) - 161.1195681661; b = t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307; }
            else { r = 329.698727446 * Math.Pow(t - 60, -0.1332047592); g = 288.1221695283 * Math.Pow(t - 60, -0.0755148492); b = 255; }
            return new[] { r, g, b }.Select(one => Math.Max(0, Math.Min(255, one)) / 255).ToArray();
        }

        /// <summary>The path in a material can be whole, from one of the folders on, or several with a bar between.</summary>
        private string Picture(string value)
        {
            foreach (string one in (value ?? "").Split('|').Select(part => part.Trim().Replace('/', '\\')).Where(part => part.Length > 0))
            {
                try
                {
                    if (Path.IsPathRooted(one) && File.Exists(one)) return one;
                    foreach (string root in roots)
                    {
                        if (!Path.IsPathRooted(one) && File.Exists(Path.Combine(root, one))) return Path.Combine(root, one);
                        string name = Path.GetFileName(one);
                        foreach (string inner in new[] { "", @"1\Mats", @"2\Mats", @"3\Mats" })
                            if (File.Exists(Path.Combine(root, inner, name))) return Path.Combine(root, inner, name);
                    }
                }
                catch (ArgumentException) { /* not a path */ }
                missing.Add(one);
            }
            return "";
        }

        private static double? Number(AssetProperty one)
        {
            if (one is AssetPropertyDouble real) return real.Value;
            if (one is AssetPropertyFloat single) return single.Value;
            if (one is AssetPropertyInteger whole) return whole.Value;
            if (one is AssetPropertyEnum choice) return choice.Value;
            return null;
        }

        private static bool Flag(AssetProperty one) { return one is AssetPropertyBoolean flag && flag.Value; }

        private static double[] Paint(AssetProperty one)
        {
            if (!(one is AssetPropertyDoubleArray4d four)) return null;
            Autodesk.Revit.DB.Color colour = four.GetValueAsColor();
            return colour == null || !colour.IsValid ? null : new[] { colour.Red / 255.0, colour.Green / 255.0, colour.Blue / 255.0 };
        }

        private static double Metres(AssetProperty one)
        {
            double size = one is AssetPropertyDistance length ? UnitUtils.Convert(length.Value, length.GetUnitTypeId(), UnitTypeId.Meters) : 0;
            return size > 0.0005 ? size : 1;
        }

        /// <summary>A copy no bigger than the viewer can use, as the page cannot read every kind of picture Revit can. "" when it cannot be read.</summary>
        internal string Copy(string from, string to)
        {
            const double most = 1024;
            try
            {
                using (FileStream stream = File.OpenRead(from))
                {
                    BitmapSource picture = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
                    double scale = most / Math.Max(picture.PixelWidth, picture.PixelHeight);
                    if (scale < 1) picture = new TransformedBitmap(picture, new ScaleTransform(scale, scale));
                    var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
                    encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(picture, PixelFormats.Bgr24, null, 0)));
                    using (FileStream file = File.Create(to + ".jpg")) encoder.Save(file);
                }
                return Path.GetFileName(to) + ".jpg";
            }
            catch (Exception error)
            {
                note("3D review, the picture " + from + " could not be read: " + error.Message);
                return "";
            }
        }
    }
}
