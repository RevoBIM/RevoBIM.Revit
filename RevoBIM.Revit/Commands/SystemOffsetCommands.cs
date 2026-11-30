using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.SystemOffset;
using RevoBIM.UI.SystemOffset;

namespace RevoBIM.Commands
{
    /// <summary>
    /// System Offset Tools (pyRevit: System Offset Tools.pulldown, 5.5.0). System Offset, Offset Break, Click System and Clash Offset
    /// open no window before their picks, so each can be driven from a keyboard shortcut; Settings is the one standalone window.
    /// Code in Tools\SystemOffset\, windows in UI\SystemOffset\.
    /// </summary>
    internal static class SystemOffsetRun
    {
        /// <summary>Runs one tool with its debug file and its error file (each tool keeps its own, as in pyRevit).</summary>
        public static Result Run(ExternalCommandData data, string tool, string title, string resultsName, Func<UIApplication, SoLog, List<SoRecord>> body)
        {
            string stage = "reading the settings";
            SoLog log = null;
            try
            {
                if (data.Application.ActiveUIDocument == null)
                {
                    TaskDialog.Show(title, "Open a project first.");
                    return Result.Cancelled;
                }
                Dictionary<string, string> settings = SoCore.LoadSettings();
                log = new SoLog(tool, title, settings);
                stage = "running the picks";
                List<SoRecord> records = body(data.Application, log);
                log.Add("finished: " + records.Count + " record(s), " + (SoCore.NeedsReporting(records) ? "report shown" : "nothing to report"));
                stage = "reporting";
                if (records.Count > 0 && SoCore.NeedsReporting(records)) SoWindows.ShowResults(records, SoCore.LoadSettings(), resultsName);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                if (log != null) log.Add("error while " + stage + ": " + err);
                ShowError(tool, title, stage, err.ToString());
                return Result.Failed;
            }
            finally
            {
                if (log != null) log.Save();
            }
        }

        public static void ShowError(string tool, string title, string stage, string text)
        {
            string message = title + " could not start.\n\nStage: " + stage + "\n\n" + text;
            try
            {
                Directory.CreateDirectory(RevoBuild.DataDir());
                File.WriteAllText(SoCore.ErrorPath(tool), message + "\n\n" + RevoBuild.Info(), new UTF8Encoding(false));
            }
            catch (Exception)
            {
            }
            try { TaskDialog.Show(title, message.Length > 2000 ? message.Substring(0, 2000) : message); } catch (Exception) { }
        }
    }

    /// <summary>System Offset: two clicks on a run, a prompt for distance and direction, and the middle jogs across on four bends.</summary>
    [Transaction(TransactionMode.Manual)]
    public class SystemOffsetCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return SystemOffsetRun.Run(data, "system_offset", "RevoBIM System Offset", "System Offset",
                (uiapp, log) => SoRun.Run(uiapp, SoModel.ModeJog, "System Offset", SoWindows.AskOffset, log));
        }
    }

    /// <summary>Offset Break: the same two clicks and prompt, but the run is cut at the second click and steps onto a new line.</summary>
    [Transaction(TransactionMode.Manual)]
    public class OffsetBreakCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return SystemOffsetRun.Run(data, "offset_break", "RevoBIM Offset Break", "Offset Break",
                (uiapp, log) => SoRun.Run(uiapp, SoModel.ModeBreak, "Offset Break", SoWindows.AskOffset, log));
        }
    }

    /// <summary>Click System: click a run, then keep clicking in space, and the service grows to each click with a bend at every corner.</summary>
    [Transaction(TransactionMode.Manual)]
    public class ClickSystemCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return SystemOffsetRun.Run(data, "click_system", "RevoBIM Click System", "Click System",
                (uiapp, log) =>
                {
                    Dictionary<string, string> settings = SoCore.LoadSettings();
                    return SoClick.Run(uiapp, log, state => SoWindows.AskAngle(state, settings));
                });
        }
    }

    /// <summary>Clash Offset: jog services around whatever is in the way, here or in a link, after showing what it worked out.</summary>
    [Transaction(TransactionMode.Manual)]
    public class ClashOffsetCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            return SystemOffsetRun.Run(data, "clash_offset", "RevoBIM Clash Offset", "Clash Offset",
                (uiapp, log) => SoClash.Run(uiapp, log, SoWindows.AskClash));
        }
    }

    /// <summary>System Offset Settings: how far to offset and at what angle, and the theme.</summary>
    [Transaction(TransactionMode.Manual)]
    public class SystemOffsetSettingsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                SoWindows.ShowSettings(data.Application);
                return Result.Succeeded;
            }
            catch (Exception err)
            {
                SystemOffsetRun.ShowError("system_offset_settings", "RevoBIM System Offset Settings", "showing the window", err.ToString());
                return Result.Failed;
            }
        }
    }
}
