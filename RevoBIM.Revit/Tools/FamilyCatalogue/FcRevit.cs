using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FamilyHarvester;

namespace RevoBIM.Tools.FamilyCatalogue
{
    /// <summary>
    /// A family already in the project is reloaded from the repository; the values its parameters have in the project
    /// are kept. A shared family nested in it comes from the family being loaded.
    /// </summary>
    internal sealed class FcLoadOptions : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
        {
            overwriteParameterValues = false;
            return true;
        }

        public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues)
        {
            source = FamilySource.Family;
            overwriteParameterValues = false;
            return true;
        }
    }

    /// <summary>
    /// The Revit side of the Family Catalogue window. The window is modeless, so everything that touches the model runs
    /// here, in an ExternalEvent: loading the picked families in one transaction, starting placement of the first, and
    /// reading which families the project already holds. An empty queue only does that last reading.
    /// </summary>
    internal sealed class FcHandler : IExternalEventHandler
    {
        public ExternalEvent Event;
        public string Root = "";
        public List<FamilyRecord> Queue = new List<FamilyRecord>();
        public bool Place;
        /// <summary>The project's family names (null when no document is open), a message for the status line, and whether it is bad news.</summary>
        public Action<ICollection<string>, string, bool> Done;

        public string GetName() { return "RevoBIM Family Catalogue"; }

        public static HashSet<string> FamilyNames(Document doc)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (doc == null) return names;
            foreach (Family family in new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>())
                names.Add(family.Name);
            return names;
        }

        private static Family Find(Document doc, string name)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>()
                .FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        public void Execute(UIApplication app)
        {
            List<FamilyRecord> queue = Queue;
            Queue = new List<FamilyRecord>();
            bool place = Place;
            Place = false;

            try
            {
                UIDocument uidoc = app.ActiveUIDocument;
                Document doc = uidoc?.Document;
                if (doc == null)
                {
                    Done?.Invoke(null, queue.Count > 0 ? "Open a project first: there is nothing to load into." : null, queue.Count > 0);
                    return;
                }
                if (queue.Count == 0)
                {
                    Done?.Invoke(FamilyNames(doc), null, false);
                    return;
                }
                if (doc.IsReadOnly)
                {
                    Done?.Invoke(FamilyNames(doc), doc.Title + " is read only: nothing was loaded.", true);
                    return;
                }

                HashSet<string> before = FamilyNames(doc);
                int added = 0, reloaded = 0, same = 0;
                var failures = new List<string>();
                Family first = null;
                FamilySymbol symbol = null;

                using (var t = new Transaction(doc, queue.Count == 1 ? "Family Catalogue: load " + queue[0].Name
                                                                    : "Family Catalogue: load " + queue.Count + " families"))
                {
                    t.Start();
                    try
                    {
                        foreach (FamilyRecord record in queue)
                        {
                            string path = Path.Combine(Root, record.RelativePath ?? "");
                            string name = Path.GetFileNameWithoutExtension(path);
                            try
                            {
                                if (!File.Exists(path))
                                {
                                    failures.Add(record.Name + " (file not in the repository)");
                                    FcCore.Log("load: missing " + path);
                                    continue;
                                }

                                Family family;
                                bool changed = doc.LoadFamily(path, new FcLoadOptions(), out family);
                                if (changed && family != null)
                                {
                                    if (before.Contains(name)) reloaded++; else added++;
                                    FcCore.Log("load: " + (before.Contains(name) ? "reloaded " : "added ") + name + " v" + record.Version + " from " + path);
                                }
                                else
                                {
                                    // false is also what Revit answers when the project already holds this exact family
                                    family = Find(doc, name);
                                    if (family != null)
                                    {
                                        same++;
                                        FcCore.Log("load: already up to date " + name);
                                    }
                                    else
                                    {
                                        failures.Add(record.Name + " (Revit did not load it)");
                                        FcCore.Log("load: Revit refused " + path);
                                    }
                                }
                                if (first == null) first = family;
                            }
                            catch (Exception err)
                            {
                                failures.Add(record.Name + " (" + err.Message + ")");
                                FcCore.Log("load: failed " + path + ": " + err);
                            }
                        }

                        if (place && first != null)
                        {
                            symbol = first.GetFamilySymbolIds().Select(id => doc.GetElement(id)).OfType<FamilySymbol>()
                                .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                            if (symbol != null && !symbol.IsActive) symbol.Activate();
                        }
                        t.Commit();
                    }
                    catch (Exception)
                    {
                        if (t.GetStatus() == TransactionStatus.Started) t.RollBack();
                        throw;
                    }
                }

                var parts = new List<string>();
                if (added > 0) parts.Add(added + " loaded");
                if (reloaded > 0) parts.Add(reloaded + " reloaded");
                if (same > 0) parts.Add(same + " already up to date");
                if (failures.Count > 0) parts.Add(failures.Count + " not loaded: " + string.Join("; ", failures));
                string message = string.Join(", ", parts) + ".";
                message = char.ToUpper(message[0]) + message.Substring(1);

                if (symbol != null)
                {
                    try
                    {
                        uidoc.PostRequestForElementTypePlacement(symbol);
                        message += " Place " + first.Name + " in the view (Esc to finish).";
                    }
                    catch (Exception err)
                    {
                        FcCore.Log("place: " + err.Message);
                        message += " Revit cannot start placing " + first.Name + " from here: place it from the Project Browser.";
                    }
                }
                else if (place && first != null)
                {
                    message += " " + first.Name + " has no type to place.";
                }

                Done?.Invoke(FamilyNames(doc), message, failures.Count > 0);
            }
            catch (Exception err)
            {
                FcCore.Log("load failed: " + err);
                Done?.Invoke(null, "Nothing was loaded: " + err.Message, true);
            }
        }
    }
}
