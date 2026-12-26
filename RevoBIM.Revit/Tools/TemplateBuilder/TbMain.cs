using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.IfcExport;
using RevoBIM.Tools.ModelCleanup;

namespace RevoBIM.Tools.TemplateBuilder
{
    /// <summary>
    /// Everything the window asks of the main file. It reads it, and writes the saved settings and the version. Nothing else: the
    /// removal is in TbStrip, which only runs in another Revit and refuses any file outside staging.
    /// </summary>
    public sealed class TbMain
    {
        public sealed class Reading
        {
            public TbProject Project;
            public TbStoreData Store;
            /// <summary>Why the settings kept in the file cannot be used, or "".</summary>
            public string StoreProblem = "";
            /// <summary>The saved file to copy, "" when there is none on this computer.</summary>
            public string Source = "";
            /// <summary>Who has Project Information, or "". Only asked for a build.</summary>
            public string Borrowed = "";
        }

        /// <summary>The window's own project. It is let go of with the window, and checked before every use.</summary>
        private readonly Document doc;

        /// <summary>Whether borrowing alone left Revit calling the file modified, so that is not taken for a change by the user.</summary>
        private bool modifiedByBorrowing;

        public TbMain(Document doc) { this.doc = doc; }

        private Document Live()
        {
            if (doc == null || !doc.IsValidObject) throw new TbStop("The main file has been closed. Open it and start this tool again");
            return doc;
        }

        public Reading Read(bool building)
        {
            Document live = Live();
            var found = new Reading { Project = TbScan.Read(live, TbLog.Add) };
            found.Store = TbStoreData.Read(TbStore.ReadText(live), out found.StoreProblem);
            found.Source = IfxRun.SourceFile(live, live.Application.VersionNumber);
            if (building && !found.Project.Modified)
            {
                found.Borrowed = TbStore.Borrow(live);
                modifiedByBorrowing = live.IsModified;
            }
            TbLog.Add("main file: " + found.Project.Route + ", unsaved changes " + found.Project.Modified + ", source " + (found.Source.Length > 0 ? found.Source : "none") + (found.Borrowed.Length > 0 ? ", " + found.Borrowed : ""));
            return found;
        }

        /// <summary>"" when the main file is still exactly what was read, saved and all.</summary>
        public string Changed(string stamp)
        {
            Document live = Live();
            return (live.IsModified && !modifiedByBorrowing) || TbScan.StampOf(live) != stamp ? "The main file has changed since it was checked" : "";
        }

        /// <summary>Only ever because the user pressed Sync now.</summary>
        public string Sync(UIApplication uiapp)
        {
            var done = McuOps.SyncCurrent(uiapp, Live(), "Before publishing the template", true, false);
            if (!done.Ok) throw new TbStop(done.Message);
            return done.Message;
        }

        public void Save(TbStoreData data) { TbStore.Write(Live(), data); }

        /// <summary>The last step of a run: the new version into the main file, now that the masters carry it.</summary>
        public void WriteVersion(TbSettings settings, string version, string user)
        {
            Document live = Live();
            RevoTransaction.Run(live, "Template version", () => TbStore.WriteVersion(live, settings, version, user));
            string now = TbScan.InfoValue(live, settings.VersionParameter);
            if (now != version) throw new TbStop("Revit left it at \"" + now + "\"");

            // What was last published is kept with the settings. The version is what matters, so a failure here is only noted.
            try
            {
                string problem;
                TbStoreData data = TbStoreData.Read(TbStore.ReadText(live), out problem);
                if (data == null) return;
                data.LastVersion = version;
                data.LastDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                data.LastUser = user;
                TbStore.Write(live, data);
            }
            catch (Exception error) { TbLog.Add("the last published version could not be noted: " + error.Message); }
        }

        public static string RevitExe { get { return Process.GetCurrentProcess().MainModule.FileName; } }
    }
}
