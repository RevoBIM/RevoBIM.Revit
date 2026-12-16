using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.IFC;

namespace RevoBIM.Tools.IfcToRevit
{
    /// <summary>
    /// The ways of getting Revit's own importer to make a model of an IFC. Revit's "open IFC" can read the whole file and then fail as it
    /// finishes off ("Importer could not finalize the import process", seen on a 158 MB file: an internal crash regenerating the plan
    /// topologies), so it is the last one tried. The others call the importer (Revit.IFC.Import.dll) directly; it has no reference
    /// assembly, so it is reached by name.
    /// </summary>
    internal sealed class I2rImport
    {
        private readonly Application app;
        private readonly Action<string> note;

        internal I2rImport(Application app, Action<string> note)
        {
            this.app = app;
            this.note = note;
        }

        internal sealed class Route
        {
            public string Key;
            public string Label;
            public Func<string, Document> Import;
        }

        internal Route[] Routes()
        {
            return new[]
            {
                new Route { Key = "link", Label = "as Link IFC does", Import = ByLink },
                new Route { Key = "direct", Label = "into a blank model", Import = Direct },
                new Route { Key = "open", Label = "as Open IFC does", Import = ByOpen },
            };
        }

        private static Dictionary<string, string> Options(string action)
        {
            return new Dictionary<string, string>
            {
                ["Action"] = action,
                ["Intent"] = "Reference",
                // Otherwise a system, an assembly or a zone gets a second copy of everything in it, as one shape.
                ["CreateDuplicateContainerGeometry"] = "false",
                ["CreateDuplicateZoneGeometry"] = "false",
            };
        }

        /// <summary>Link IFC: the importer makes and saves &lt;file&gt;.ifc.RVT, then links it into a model. That RVT is what is wanted.</summary>
        private Document ByLink(string ifc)
        {
            string made = ifc + ".RVT";
            Document host = app.NewProjectDocument(UnitSystem.Metric);
            try
            {
                // Saved, because the importer works out the link's path from the host's.
                host.SaveAs(Path.Combine(Path.GetDirectoryName(ifc), "host.rvt"));
                try { Reference(host, ifc, Options("Link")); }
                catch (Exception error)
                {
                    // The RVT is saved before it is linked, so a failure to link costs nothing here.
                    if (!File.Exists(made)) throw;
                    note("linking failed after the model was saved, carrying on with the model: " + error.Message);
                }
            }
            finally
            {
                try { host.Close(false); }
                catch (Exception error) { note("the blank host model would not close: " + error.Message); }
            }
            if (!File.Exists(made)) throw new InvalidOperationException("Revit's importer finished without saving a model.");
            note("importer saved " + Path.GetFileName(made) + ", " + new FileInfo(made).Length / 1048576 + " MB");
            return app.OpenDocumentFile(made);
        }

        private Document Direct(string ifc)
        {
            Document doc = app.NewProjectDocument(UnitSystem.Metric);
            try
            {
                Reference(doc, ifc, Options("Open"));
                return doc;
            }
            catch (Exception)
            {
                try { doc.Close(false); }
                catch (Exception) { }
                throw;
            }
        }

        private Document ByOpen(string ifc)
        {
            using (var options = new IFCImportOptions())
            {
                options.Action = IFCImportAction.Open;
                options.Intent = IFCImportIntent.Reference;
                options.ForceImport = true;
                // The API's own advice: "Disabling auto-join will allow some imports that otherwise fail."
                options.AutoJoin = false;
                options.AutocorrectOffAxisLines = false;
                options.SetExtraOptions(Options("Open").Where(pair => pair.Key.StartsWith("Create", StringComparison.Ordinal))
                                                       .ToDictionary(pair => pair.Key, pair => pair.Value));
                Document doc = app.OpenIFCDocument(ifc, options);
                if (doc == null) throw new InvalidOperationException("Revit returned no model for this IFC file.");
                return doc;
            }
        }

        /// <summary>Importer.CreateImporter, then ReferenceIFC: (document, file, options) in Revit 2023, (document, file) from 2024.</summary>
        private void Reference(Document doc, string ifc, Dictionary<string, string> options)
        {
            Assembly library = Library("Revit.IFC.Import");
            Type type = library.GetType("Revit.IFC.Import.Importer", true);
            MethodInfo create = type.GetMethod("CreateImporter", BindingFlags.Public | BindingFlags.Static);
            MethodInfo reference = type.GetMethod("ReferenceIFC", BindingFlags.Public | BindingFlags.Instance);
            if (create == null || reference == null) throw new MissingMethodException("This Revit's IFC importer has changed: " + library.FullName);
            note("importer: " + library.Location + " " + library.GetName().Version + ", " + reference);
            try
            {
                object importer = create.Invoke(null, new object[] { doc, ifc, options });
                reference.Invoke(importer, reference.GetParameters().Length == 3 ? new object[] { doc, ifc, options } : new object[] { doc, ifc });
            }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
                throw;
            }
            finally
            {
                // Called through Revit these are closed for us. The log has no end until it is.
                Close(type, "TheLog");
                Close(library.GetType("Revit.IFC.Import.Data.IFCImportFile"), "TheFile");
            }
        }

        private void Close(Type owner, string property)
        {
            try
            {
                object value = owner?.GetProperty(property, BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                value?.GetType().GetMethod("Close", Type.EmptyTypes)?.Invoke(value, null);
            }
            catch (Exception error) { note("importer's " + property + " would not close: " + (error.InnerException ?? error).Message); }
        }

        /// <summary>One of Revit's own DLLs: the copy already loaded, or the one in Revit's folder.</summary>
        internal static Assembly Library(string name)
        {
            return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name) ??
                   Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(typeof(Document).Assembly.Location), name + ".dll"));
        }
    }
}
