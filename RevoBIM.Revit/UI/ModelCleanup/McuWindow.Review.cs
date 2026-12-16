using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.Tools.ModelCleanup;
using static RevoBIM.Tools.ModelCleanup.McuCore;

namespace RevoBIM.UI.ModelCleanup
{
    /// <summary>After Clean Up: the models it made, to open in the RevoBIM Revit Viewer for review. Not in the pyRevit original.</summary>
    public sealed partial class McuWindow
    {
        /// <summary>The NWC and IFC files this run wrote.</summary>
        private readonly List<string> exported = new List<string>();

        /// <summary>copy: the cleaned model as saved, or empty when it was not saved.</summary>
        private void OfferReview(string copy)
        {
            // the clean up itself is done by now: nothing here may read as a failure of it
            try { OfferReviewCore(copy); }
            catch (Exception error)
            {
                debug.Exception("review in the Revit Viewer", FormatException(error));
                Say("The Revit Viewer would not start: " + error.Message);
                Tell("Review the models", "The Revit Viewer would not start.\n\n" + error.Message);
            }
        }

        private void OfferReviewCore(string copy)
        {
            var made = exported.Concat(new[] { copy ?? "" }).Where(p => p.Length > 0 && File.Exists(p))
                               .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var models = made.Where(McuViewer.CanShow).ToList();
            string exe = McuViewer.FindExe();
            DebugStep("Review offered", new List<(string, object)>
                { ("viewer", exe.Length > 0 ? exe : "not installed"), ("models", string.Join("; ", models)),
                  ("cannot be shown", string.Join("; ", made.Except(models))) });
            if (models.Count == 0) return;
            if (exe.Length == 0)
            {
                Say("The RevoBIM Revit Viewer is not installed, so the models are not offered for review. The RevoBIM Tools installer has it.");
                return;
            }
            string message = models.Count == 1 ? "Open the model in the RevoBIM Revit Viewer to review it?"
                                               : "Open one or more of the models in the RevoBIM Revit Viewer to review them? Those ticked open together.";
            if (models.Any(p => IsKind(p, ".nwc"))) message += "\n\nNWC files need Navisworks Manage or Simulate on this computer.";
            if (models.Any(p => IsKind(p, ".rvt"))) message += "\n\nThe Revit model is first read by a second Revit in the background, which takes a minute or more.";
            HashSet<string> ticked = McuViewer.Suggested(models);
            object answer = McuUi.Prompt(Window, "Review the models", message,
                new List<McuButton> { new McuButton("Not now", false, "BaseButton"), new McuButton("Open in Revit Viewer", true, "GreenButton") },
                theme, ReviewList(models, ticked));
            var chosen = answer as bool? == true ? models.Where(ticked.Contains).ToList() : new List<string>();
            DebugStep("Review answered", new List<(string, object)> { ("open", answer), ("chosen", string.Join("; ", chosen)) });
            if (chosen.Count == 0)
            {
                if (answer as bool? == true) Say("No model was ticked, so the Revit Viewer was not opened.");
                return;
            }
            McuViewer.Open(exe, chosen);
            foreach (string path in chosen) Say("Opened in the Revit Viewer: " + path);
        }

        private static bool IsKind(string path, string extension) { return path.EndsWith(extension, StringComparison.OrdinalIgnoreCase); }

        /// <summary>A tick box for each model, and one for them all. ticked follows the boxes.</summary>
        internal static FrameworkElement ReviewList(List<string> models, HashSet<string> ticked)
        {
            var panel = new StackPanel();
            var boxes = new List<CheckBox>();
            CheckBox all = null;
            foreach (string path in models)
            {
                string model = path;
                // a TextBlock, or an underscore in the name would be taken for a keyboard shortcut
                var box = new CheckBox
                {
                    Content = new TextBlock { Text = Path.GetFileName(model), TextTrimming = TextTrimming.CharacterEllipsis },
                    ToolTip = model, IsChecked = ticked.Contains(model), Margin = new Thickness(0, 3, 0, 3),
                };
                box.Click += (s, a) =>
                {
                    if (box.IsChecked == true) ticked.Add(model);
                    else ticked.Remove(model);
                    if (all != null) all.IsChecked = boxes.All(b => b.IsChecked == true);
                };
                boxes.Add(box);
            }
            if (models.Count > 1)
            {
                all = new CheckBox { Content = "All", FontWeight = FontWeights.SemiBold, IsChecked = boxes.All(b => b.IsChecked == true), Margin = new Thickness(0, 3, 0, 5) };
                all.Click += (s, a) =>
                {
                    bool on = all.IsChecked == true;
                    foreach (CheckBox box in boxes) box.IsChecked = on;
                    ticked.Clear();
                    if (on) ticked.UnionWith(models);
                };
                panel.Children.Add(all);
            }
            foreach (CheckBox box in boxes) panel.Children.Add(box);
            return new ScrollViewer
            {
                Content = panel, MaxHeight = 260, Margin = new Thickness(0, 10, 0, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            };
        }
    }
}