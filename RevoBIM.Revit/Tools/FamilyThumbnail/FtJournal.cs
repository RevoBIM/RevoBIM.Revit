using System.Collections.Generic;
using Autodesk.Revit.ApplicationServices;
using RevoBIM.Helpers;

namespace RevoBIM.Tools.FamilyThumbnail
{
    /// <summary>
    /// Reads the Project Browser selection from Revit's recording journal: the reading is in Helpers\BrowserJournal.cs,
    /// shared with Bulk Rename. Port of ft_journal.py.
    /// </summary>
    public static class FtJournal
    {
        /// <summary>
        /// The Project Browser's current selection as journal paths, and a one-line account of what was read (for the debug
        /// log). Never throws: no journal or no pick gives an empty list and the reason.
        /// </summary>
        public static List<string> ReadBrowserSelection(Application app, out string info)
        {
            return BrowserJournal.ReadSelection(app, out info);
        }
    }
}
