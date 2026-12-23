using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.FamilyHarvester;
using RevoBIM.Tools.MarkupToRvt;
using RevoBIM.UI.MarkupToRvt;

namespace RevoBIM.Commands
{
    /// <summary>
    /// Markup to RVT: sends the plans ticked to the Markup to RVT app (Tools\MarkupToRvt\MrSession.cs). Its "Builder test" button is stage 0, which
    /// proves the builder: it reads a build list (build.json, a test one the first time), builds it in the active plan with the types chosen,
    /// reads everything back into result.json and says what is not as asked. Not in the pyRevit original.
    /// </summary>
    [Transaction(TransactionMode.Manual)]
    public class MarkupToRvtCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            bool test = false;
            try { return Send(data.Application, ref test); }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException) { return Result.Cancelled; }
            catch (Exception error)
            {
                MrLog.Write("FAILED: " + error);
                TaskDialog.Show(MrLog.Title, (test ? "The test stopped, and nothing it was building was kept.\n\n" : "The plans could not be sent. Nothing in the model was changed.\n\n") + error.Message + "\n\nThe details are in " + MrLog.LogFile);
                return Result.Failed;
            }
        }

        private static Result Send(UIApplication uiapp, ref bool test)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc?.Document;
            if (doc == null || doc.IsFamilyDocument)
            {
                TaskDialog.Show(MrLog.Title, "Open a project, then press Markup to RVT again.");
                return Result.Cancelled;
            }
            MrSession session = MrSession.For(uiapp, doc);
            // Ticked to begin with: the plans selected in the Project Browser, otherwise the one on the screen.
            var wanted = new HashSet<ElementId>(Preselect.Get(uidoc));
            List<ViewPlan> plans = MrPlanReader.Plans(doc);
            if (!plans.Any(view => wanted.Contains(view.Id))) wanted.Add(doc.ActiveView.Id);
            List<MrPick> picks = plans.Select(view => new MrPick { View = view, Name = view.Name, Level = view.GenLevel.Name, Kind = MrPlanReader.Kind(view), Sent = session.SentOn(view), On = wanted.Contains(view.Id) }).ToList();
            var window = new MrSendWindow(MrLog.Version, doc.Title, picks, (on, say, stopped) =>
            {
                List<MrPlan> sent = session.Send(uiapp, on.Select(one => (ViewPlan)one.View).ToList(), say, stopped);
                if (sent == null) return false;
                session.Open();
                return true;
            }, session.Job != null ? session.Open : (Action)null, uiapp);
            bool done = window.ShowDialog() == true;
            if (!window.Test) return done ? Result.Succeeded : Result.Cancelled;
            test = true;
            return Test(uiapp);
        }

        private static Result Test(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc?.Document;
            var plan = doc?.ActiveView as ViewPlan;
            if (doc == null || doc.IsFamilyDocument || plan == null || plan.IsTemplate || plan.GenLevel == null)
            {
                TaskDialog.Show(MrLog.Title, "Open a floor or ceiling plan of a project, then choose Builder test again.");
                return Result.Cancelled;
            }
            string file = Path.Combine(MrLog.TestFolder, "build.json");
            if (!File.Exists(file))
            {
                Directory.CreateDirectory(MrLog.TestFolder);
                File.WriteAllText(file, MrBuildList.Sample, new UTF8Encoding(false));
            }

            MrCatalogue types = MrCatalogue.Read(doc);
            MrDefaults chosen = MrDefaults.Load();
            var window = new MrTestWindow(MrLog.Version, plan.Name, types.DuctTypes, types.RoundTypes, types.Systems, types.FlexTypes, types.Terminals, chosen,
                () => Process.Start(new ProcessStartInfo("notepad.exe", "\"" + file + "\"") { UseShellExecute = true }), uiapp);
            if (window.ShowDialog() != true) return Result.Cancelled;
            chosen.DuctType = window.Duct.Name; chosen.RoundType = window.Round.Name; chosen.System = window.AirSystem.Name; chosen.FlexType = window.Flex.Name; chosen.Terminal = window.Terminal.Name;
            chosen.TerminalHeight = window.TerminalHeight;
            chosen.Save();

            // Read once the window is closed: it may have been changed from there.
            MrBuildList list;
            try { list = MrBuildList.Parse(File.ReadAllText(file)); }
            catch (System.Runtime.Serialization.SerializationException error)
            {
                TaskDialog.Show(MrLog.Title, "build.json could not be read. Check its commas and brackets, or delete it to get the test list back.\n\n" + file + "\n\n" + error.Message);
                return Result.Cancelled;
            }
            List<string> problems = list == null ? new List<string> { "The build list is empty." } : list.Problems();
            if (problems.Count > 0)
            {
                TaskDialog.Show(MrLog.Title, "Nothing was built. The build list needs these put right first:\n\n" + string.Join("\n", problems.Take(12)) + "\n\n" + file);
                return Result.Cancelled;
            }

            var origin = new double[2];
            if (list.Origin == "pick")
            {
                XYZ at = uidoc.Selection.PickPoint("Markup to RVT: click an empty spot for the start of the main duct. The run goes 11 m right, 4 m up and 4 m down.");
                origin = new[] { at.X * 304.8, at.Y * 304.8 };
            }

            var result = new MrResult
            {
                Tool = MrLog.BuildInfo(), Revit = uiapp.Application.VersionName + " " + uiapp.Application.VersionBuild, Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                View = plan.Name, Level = plan.GenLevel.Name, OriginMm = origin, DuctType = window.Duct.Name, RoundType = window.Round.Name, System = window.AirSystem.Name, FlexType = window.Flex.Name,
                Terminal = window.Terminal.Name, TerminalHeight = window.TerminalHeight.Value,
            };
            MrLog.Write("==== " + result.Tool);
            MrLog.Write(result.Revit + " | " + doc.Title + " | plan " + result.View + ", level " + result.Level + " at " + MrBuild.N(plan.GenLevel.ProjectElevation * 304.8) + " | from " + string.Join(", ", origin.Select(MrBuild.N)));
            MrLog.Write("duct type " + result.DuctType + " [" + window.Duct.Note.Replace("\n", " | ") + "]");
            MrLog.Write("round duct type " + result.RoundType + " [" + window.Round.Note.Replace("\n", " | ") + "]");
            MrLog.Write("system " + result.System + " (" + window.AirSystem.Note + ") | flex " + result.FlexType + " | air terminal " + result.Terminal + " (" + window.Terminal.Note + ") at " + MrBuild.N(result.TerminalHeight));

            Stopwatch clock = Stopwatch.StartNew();
            var build = new MrBuild(doc, plan.GenLevel, list, result, RevitCompat.Id(window.Duct.Id), RevitCompat.Id(window.Round.Id), RevitCompat.Id(window.AirSystem.Id), RevitCompat.Id(window.Flex.Id), RevitCompat.Id(window.Terminal.Id),
                result.TerminalHeight, origin);
            build.Run();
            foreach (MrOutcome one in result.All)
                MrLog.Write(one.State.ToUpperInvariant() + " " + one.Kind + " " + one.Id + " | asked: " + one.Asked + " | got: " + one.Got + string.Concat(one.Messages.Select(text => " | " + text)));
            MrLog.Write("done in " + clock.ElapsedMilliseconds + " ms");

            string saved = Path.Combine(MrLog.TestFolder, "result.json");
            JsonFile.Write(saved, result);
            try { uidoc.Selection.SetElementIds(build.Elements); } catch (Exception error) { MrLog.Write("not selected: " + error.Message); }
            Report(result, saved);
            return Result.Succeeded;
        }

        private static void Report(MrResult result, string saved)
        {
            List<MrOutcome> all = result.All.ToList(), look = all.Where(one => one.State != "built").ToList();
            var dialog = new TaskDialog(MrLog.Title)
            {
                TitleAutoPrefix = false,
                MainInstruction = look.Count == 0 ? "All " + all.Count + " built, and read back as asked" : (all.Count - look.Count) + " of " + all.Count + " built as asked",
                MainContent = string.Join("\n\n", look.Select(one => (one.State == "refused" ? "Not built: " : "Look at: ") + one.Kind + " " + one.Id + " (" + one.Asked + ")\n" + string.Join("\n", one.Messages))) +
                              (look.Count > 0 ? "\n\n" : "") + "What was built is selected. One undo removes all of it.",
                ExpandedContent = string.Join("\n", all.Select(one => one.Kind + " " + one.Id + ": " + one.State + (one.Got.Length > 0 ? " - " + one.Got : ""))),
                CommonButtons = TaskDialogCommonButtons.Close,
            };
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Show the log and result.json", "Opens the log, and the folder with result.json selected.");
            if (dialog.Show() != TaskDialogResult.CommandLink1) return;
            Process.Start(new ProcessStartInfo("notepad.exe", "\"" + MrLog.LogFile + "\"") { UseShellExecute = true });
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + saved + "\"") { UseShellExecute = true });
        }
    }
}
