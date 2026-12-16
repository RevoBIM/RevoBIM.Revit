using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Autodesk.Navisworks.Api;
using Autodesk.Navisworks.Api.ComApi;
using Autodesk.Navisworks.Api.Controls;
using Autodesk.Navisworks.Api.Interop.ComApi;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.RevitViewer
{
    /// <summary>
    /// Reads an NWC with the Navisworks on this computer. Only Autodesk's own code can read one, and Navisworks Manage and Simulate (not Freedom) lend
    /// theirs to other programs, with no window. It is done by a second copy of this app (--navisworks), so that nothing of Navisworks is ever
    /// loaded beside the viewer, and Stop can simply end it. Built against one year's API, but any year's is taken that is installed.
    /// </summary>
    internal static class NavisReader
    {
        private const double Foot = 0.3048;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetDllDirectory(string path);

        /// <summary>The folder of the newest Navisworks that can do it, or "".</summary>
        internal static string Home()
        {
            string root = Path.Combine(Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Autodesk");
            if (!Directory.Exists(root)) return "";
            return Directory.GetDirectories(root, "Navisworks *").Where(folder => Path.GetFileName(folder).StartsWith("Navisworks Manage ") || Path.GetFileName(folder).StartsWith("Navisworks Simulate "))
                .Where(folder => File.Exists(Path.Combine(folder, "Autodesk.Navisworks.Controls.dll")) && File.Exists(Path.Combine(folder, "Autodesk.Navisworks.ComApi.dll")))
                .OrderByDescending(Year).FirstOrDefault() ?? "";
        }

        internal static string Year(string home) { return home.Length < 4 ? "" : home.Substring(home.Length - 4); }

        // ============================================================ the second copy

        /// <summary>--navisworks home nwc scene. Says "share 0.5" as it goes, and "trouble ..." when it fails.</summary>
        internal static int Main(string home, string nwc, string scene)
        {
            SetDllDirectory(home);
            Environment.SetEnvironmentVariable("PATH", home + ";" + Environment.GetEnvironmentVariable("PATH"));
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                string file = Path.Combine(home, new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(file) ? Assembly.LoadFrom(file) : null;
            };
            try
            {
                using (var said = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true })
                {
                    try
                    {
                        Read(home, nwc, scene, said);
                        return 0;
                    }
                    catch (Exception error)
                    {
                        while (error is TargetInvocationException || error is TypeInitializationException) { if (error.InnerException == null) break; error = error.InnerException; }
                        said.WriteLine("trouble " + ((error is InvalidDataException ? "" : error.GetType().Name + ": ") + error.Message.TrimEnd('.')).Replace('\r', ' ').Replace('\n', ' '));
                        return 1;
                    }
                }
            }
            catch (IOException) { return 1; } // the viewer has gone
        }

        // Apart from Main, so that Navisworks is only looked for once it is known where.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Read(string home, string nwc, string scene, TextWriter said)
        {
            ApplicationControl.ApplicationType = ApplicationType.SingleDocument;
            ApplicationControl.Initialize();
            try
            {
                using (var control = new DocumentControl())
                {
                    control.SetAsMainDocument();
                    said.WriteLine("share 0.05");
                    if (!control.Document.TryOpenFile(nwc)) throw new InvalidDataException("Navisworks " + Year(home) + " could not open it. It may be damaged, or made by a newer Navisworks");
                    said.WriteLine("share 0.15");
                    Write(control.Document, home, nwc, scene, said);
                }
            }
            finally { ApplicationControl.Terminate(); }
        }

        private static void Write(Document document, string home, string nwc, string scene, TextWriter said)
        {
            // In the tree's order, and each element once, though its shapes may be many.
            var order = new List<ModelItem>();
            var shapes = new Dictionary<ModelItem, List<ModelItem>>();
            foreach (ModelItem item in document.Models.RootItemDescendantsAndSelf)
            {
                if (!item.HasGeometry) continue;
                ModelItem element = ElementOf(item);
                if (!shapes.TryGetValue(element, out List<ModelItem> all))
                {
                    shapes.Add(element, all = new List<ModelItem>());
                    order.Add(element);
                }
                all.Add(item);
            }
            double feet = UnitConversion.ScaleFactor(document.Units, Units.Feet);
            var triangles = new Triangles(feet);
            Stopwatch told = Stopwatch.StartNew();
            using (var writer = new I2rSceneWriter(scene))
            {
                for (int index = 0; index < order.Count; index++)
                {
                    if (told.ElapsedMilliseconds > 250)
                    {
                        said.WriteLine("share " + (0.2 + 0.79 * index / order.Count).ToString("0.000", CultureInfo.InvariantCulture));
                        told.Restart();
                    }
                    writer.Begin(Describe(order[index]));
                    foreach (ModelItem item in shapes[order[index]])
                    {
                        triangles.Take(item);
                        if (triangles.Corners.Count == 0) continue;
                        ModelGeometry look = item.Geometry;
                        Color colour = look.OriginalColor;
                        int Part(double value) { return Math.Max(0, Math.Min(255, (int)Math.Round(value * 255))); }
                        writer.Shape(triangles.Corners.ToArray(), triangles.Faces.ToArray(), I2rSceneWriter.Coat(Part(colour.R), Part(colour.G), Part(colour.B), (int)Math.Round(look.OriginalTransparency * 100)));
                        if (Check != null)
                        {
                            BoundingBox3D box = item.BoundingBox();
                            Check(triangles.Corners, new[] { box.Min.X * feet, box.Min.Y * feet, box.Min.Z * feet, box.Max.X * feet, box.Max.Y * feet, box.Max.Z * feet });
                        }
                    }
                    writer.End();
                }
                // An NWC has the one set of coordinates it was exported with. They stand for both its own origin and the shared ones.
                writer.Finish(nwc, "Navisworks " + Year(home));
            }
        }

        /// <summary>For looking into the reader: each shape's corners and the box Navisworks has for it, feet.</summary>
        internal static Action<List<double>, double[]> Check;

        // ============================================================ which element, and what it is

        private static bool OfRevit(ModelItem item) { return item.ClassName.StartsWith("LcRevit", StringComparison.Ordinal); }

        /// <summary>
        /// What someone would call one thing. In a Revit export the outermost composite is the family instance, with its nested families inside;
        /// elsewhere the innermost is, as whole buildings can be composites in an IFC.
        /// </summary>
        private static ModelItem ElementOf(ModelItem shape)
        {
            ModelItem found = null;
            foreach (ModelItem item in shape.AncestorsAndSelf)
            {
                if (!item.IsComposite) continue;
                if (!OfRevit(item)) return found ?? item;
                found = item;
            }
            return found ?? shape;
        }

        private static string Text(ModelItem item, string category, string property)
        {
            DataProperty found = item.PropertyCategories.FindPropertyByName(category, property);
            if (found == null) return "";
            VariantData value = found.Value;
            return value.IsDisplayString ? value.ToDisplayString() : value.IsInt32 ? value.ToInt32().ToString(CultureInfo.InvariantCulture) : "";
        }

        private static I2rPart Describe(ModelItem item)
        {
            string kind = item.ClassDisplayName ?? "";
            var part = new I2rPart { Name = item.DisplayName ?? "", Level = Text(item, "LcOaNode", "LcOaNodeLayer") };
            if (part.Level == "<No level>") part.Level = "";
            if (kind.StartsWith("Ifc", StringComparison.Ordinal))
            {
                part.Class = kind;
                part.Category = Category(kind);
                part.Type = Text(item, "lcatfconsumer_Element_tab", "lcatfconsumer_parameter_ObjectType");
                part.Guid = Text(item, "LcATFIFCId", "LcOaSceneBaseUserName");
            }
            else if (OfRevit(item))
            {
                // "Air Terminals: Family: Type"
                string[] names = kind.Split(new[] { ": " }, 3, StringSplitOptions.None);
                part.Category = names[0];
                if (names.Length > 1) part.Family = names[1];
                if (names.Length > 2) part.Type = names[2];
                part.Id = Text(item, "LcRevitId", "LcOaNat64AttributeValue");
                part.Class = Text(item, "LcRevitData_Element", "lcldrevit_parameter_Export to IFC As");
            }
            else part.Category = kind;
            if (part.Name.Length == 0) part.Name = kind;
            if (part.Category.Length == 0) part.Category = "Other";
            return part;
        }

        /// <summary>The Revit category an IFC class becomes when it is converted, so that a category is one line in the list for all kinds of model. The class itself when there is none.</summary>
        internal static string Category(string ifcClass) { return I2rMap.ByClass.TryGetValue(ifcClass, out string category) ? I2rMap.Label(category) : ifcClass; }

        // ============================================================ the shapes

        /// <summary>Gathers an item's triangles. Navisworks only gives them through its older COM side, one at a time.</summary>
        private sealed class Triangles : InwSimplePrimitivesCB
        {
            internal readonly List<double> Corners = new List<double>();
            internal readonly List<int> Faces = new List<int>();
            private readonly Dictionary<(float, float, float), int> known = new Dictionary<(float, float, float), int>();
            private readonly double feet;
            private double[] m;
            private bool mirrored;

            internal Triangles(double feet) { this.feet = feet; }

            internal void Take(ModelItem item)
            {
                Corners.Clear();
                Faces.Clear();
                var path = (InwOaPath3)ComApiBridge.ToInwOaPath(item);
                int[] mine = Steps(path);
                foreach (InwOaFragment3 fragment in path.Fragments())
                {
                    // A shape used in many places gives the pieces of all of them.
                    if (!mine.SequenceEqual(Steps(fragment.path))) continue;
                    var matrix = (InwLTransform3f3)fragment.GetLocalToWorldMatrix();
                    m = ((Array)(object)matrix.Matrix).Cast<object>().Select(Convert.ToDouble).ToArray();
                    mirrored = m[0] * (m[5] * m[10] - m[6] * m[9]) - m[1] * (m[4] * m[10] - m[6] * m[8]) + m[2] * (m[4] * m[9] - m[5] * m[8]) < 0;
                    known.Clear();
                    fragment.GenerateSimplePrimitives(nwEVertexProperty.eNONE, this);
                }
            }

            private static int[] Steps(InwOaPath path) { return ((Array)(object)path.ArrayData).Cast<object>().Select(Convert.ToInt32).ToArray(); }

            private int Corner(InwSimpleVertex vertex)
            {
                var at = (Array)(object)vertex.coord;
                int low = at.GetLowerBound(0);
                var key = (Convert.ToSingle(at.GetValue(low)), Convert.ToSingle(at.GetValue(low + 1)), Convert.ToSingle(at.GetValue(low + 2)));
                if (known.TryGetValue(key, out int place)) return place;
                double x = key.Item1, y = key.Item2, z = key.Item3;
                known.Add(key, place = Corners.Count / 3);
                Corners.Add((m[0] * x + m[4] * y + m[8] * z + m[12]) * feet);
                Corners.Add((m[1] * x + m[5] * y + m[9] * z + m[13]) * feet);
                Corners.Add((m[2] * x + m[6] * y + m[10] * z + m[14]) * feet);
                return place;
            }

            public void Triangle(InwSimpleVertex v1, InwSimpleVertex v2, InwSimpleVertex v3)
            {
                int a = Corner(v1), b = Corner(v2), c = Corner(v3);
                Faces.Add(a); Faces.Add(mirrored ? c : b); Faces.Add(mirrored ? b : c);
            }

            public void Line(InwSimpleVertex v1, InwSimpleVertex v2) { }
            public void Point(InwSimpleVertex v1) { }
            public void SnapPoint(InwSimpleVertex v1) { }
        }
    }
}