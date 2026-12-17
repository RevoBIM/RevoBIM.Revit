using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevoBIM.Helpers
{
    /// <summary>
    /// What was selected for a tool before its button was pressed. Revit's own selection first; when that is empty, the elements another
    /// RevoBIM tool handed over just before pressing the button for you (CoordScape's ribbon sets Revit's selection and posts the command,
    /// and Revit does not always still have that selection when the command runs). A hand-over is good for one command, within 20 seconds.
    /// </summary>
    internal static class Preselect
    {
        private static List<ElementId> handed;
        private static string handedDoc;
        private static DateTime handedAt;

        /// <summary>Hands these elements to the next RevoBIM command run in this document.</summary>
        internal static void HandOver(Document doc, IEnumerable<ElementId> ids)
        {
            handed = ids.ToList();
            handedDoc = doc.PathName + "|" + doc.Title;
            handedAt = DateTime.Now;
        }

        /// <summary>The selection before the command, or what was handed over for it (taken, so it is used once).</summary>
        internal static List<ElementId> Get(UIDocument uidoc)
        {
            var ids = new List<ElementId>();
            try { ids = uidoc.Selection.GetElementIds().ToList(); } catch (Exception) { }
            Document doc = uidoc.Document;
            if (ids.Count == 0 && handed != null && handedDoc == doc.PathName + "|" + doc.Title && (DateTime.Now - handedAt).TotalSeconds < 20)
                ids = handed.Where(id => doc.GetElement(id) != null).ToList();
            handed = null;
            return ids;
        }
    }
}