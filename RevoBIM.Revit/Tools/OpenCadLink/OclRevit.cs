using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI.Selection;

namespace RevoBIM.Tools.OpenCadLink
{
    /// <summary>Open CAD Link, the Revit side: which CAD links are selected, and what Revit holds about each one's file.</summary>
    public static class OclRevit
    {
        /// <summary>True for a CAD link placed in the model (a linked DWG, DXF, DGN... - not an import).</summary>
        public static bool IsCadLink(Element element)
        {
            try
            {
                return element is ImportInstance instance && instance.IsLinked;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>True for any CAD instance, linked or imported, and for a CAD link type picked on its own.</summary>
        public static bool IsCad(Element element)
        {
            return element is ImportInstance || element is CADLinkType;
        }

        /// <summary>
        /// One source per CAD link type among the elements (instances counted per type); imported instances become a source
        /// marked Imported, so the user is told why there is nothing to open.
        /// </summary>
        public static List<OclSource> Read(Document doc, IEnumerable<ElementId> ids)
        {
            var byType = new Dictionary<long, OclSource>();
            var order = new List<OclSource>();
            foreach (ElementId id in ids)
            {
                Element element = doc.GetElement(id);
                CADLinkType type = null;
                bool imported = false;
                if (element is ImportInstance instance)
                {
                    type = doc.GetElement(instance.GetTypeId()) as CADLinkType;
                    imported = !instance.IsLinked;
                }
                else if (element is CADLinkType linkType)
                {
                    type = linkType;
                }
                if (type == null) continue;

                long key = type.Id.Value * 2 + (imported ? 1 : 0);
                if (!byType.TryGetValue(key, out OclSource source))
                {
                    source = Describe(doc, type, imported);
                    byType[key] = source;
                    order.Add(source);
                }
                if (element is ImportInstance) source.Instances++;
            }
            return order;
        }

        private static OclSource Describe(Document doc, CADLinkType type, bool imported)
        {
            var source = new OclSource { TypeName = Safe(() => type.Name), Imported = imported };
            source.HostFile = Safe(() => doc.PathName);
            source.CentralFile = Safe(() =>
            {
                if (!doc.IsWorkshared) return "";
                ModelPath central = doc.GetWorksharingCentralModelPath();
                return central == null || central.CloudPath ? "" : ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
            });
            if (imported) return source;

            try
            {
                if (type.IsExternalFileReference())
                {
                    ExternalFileReference reference = type.GetExternalFileReference();
                    source.PathType = Safe(() => reference.PathType.ToString());
                    source.Status = Safe(() => reference.GetLinkedFileStatus().ToString());
                    source.Stored = Safe(() => ModelPathUtils.ConvertModelPathToUserVisiblePath(reference.GetPath()));
                    source.Absolute = Safe(() => ModelPathUtils.ConvertModelPathToUserVisiblePath(reference.GetAbsolutePath()));
                    try
                    {
                        source.Cloud = reference.GetPath().CloudPath || reference.GetAbsolutePath().CloudPath;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception err)
            {
                source.Status = "could not read the file reference: " + err.Message;
            }

            // A link from the cloud is held as an external resource rather than a file reference.
            try
            {
                foreach (KeyValuePair<ExternalResourceType, ExternalResourceReference> pair in type.GetExternalResourceReferences())
                {
                    string path = Safe(() => pair.Value.InSessionPath);
                    if (!string.IsNullOrWhiteSpace(path) && !source.ResourcePaths.Contains(path)) source.ResourcePaths.Add(path);
                    source.Cloud = source.Cloud || IsCloudServer(pair.Value);
                }
            }
            catch (Exception)
            {
                // no resource references: an ordinary file link
            }
            return source;
        }

        private static bool IsCloudServer(ExternalResourceReference reference)
        {
            try
            {
                return reference.InSessionPath != null && reference.InSessionPath.IndexOf("://", StringComparison.Ordinal) > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Safe(Func<string> read)
        {
            try
            {
                return read() ?? "";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>Lets only CAD instances (linked or imported) be picked.</summary>
        public sealed class CadFilter : ISelectionFilter
        {
            public bool AllowElement(Element element)
            {
                return element is ImportInstance;
            }

            public bool AllowReference(Reference reference, XYZ position)
            {
                return false;
            }
        }
    }
}
