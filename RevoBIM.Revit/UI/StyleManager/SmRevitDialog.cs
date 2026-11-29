using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Automation;

namespace RevoBIM.UI.StyleManager
{
    /// <summary>
    /// Best effort: wait for a Revit dialog to appear, then select a named row in it (select_in_revit_dialog).
    /// Runs on a background MTA thread because Revit's UI thread is blocked by its own modal dialog meanwhile.
    /// </summary>
    public static class SmRevitDialog
    {
        public static bool SelectInDialog(IList<string> dialogNames, string itemName, double timeout = 10.0)
        {
            try
            {
                var thread = new Thread(() => Worker(dialogNames, itemName, timeout)) { IsBackground = true };
                try { thread.SetApartmentState(ApartmentState.MTA); } catch (Exception) { }
                thread.Start();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        static void Worker(IList<string> dialogNames, string itemName, double timeout)
        {
            try
            {
                DateTime deadline = DateTime.Now.AddSeconds(timeout);
                AutomationElement root = AutomationElement.RootElement;
                AutomationElement dialog = null;
                while (dialog == null && DateTime.Now < deadline)
                {
                    foreach (string name in dialogNames)
                    {
                        try { dialog = root.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.NameProperty, name)); }
                        catch (Exception) { dialog = null; }
                        if (dialog != null) break;
                    }
                    if (dialog == null) Thread.Sleep(200);
                }
                if (dialog == null) return;

                AutomationElement target = null;
                while (target == null && DateTime.Now < deadline)
                {
                    try { target = dialog.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, itemName)); }
                    catch (Exception) { target = null; }
                    if (target == null) Thread.Sleep(200);
                }
                if (target == null) return;

                // expand any collapsed parent group first (the Filters dialog groups its filters)
                try
                {
                    AutomationElement walker = target;
                    for (int i = 0; i < 3; i++)
                    {
                        AutomationElement parent = TreeWalker.ControlViewWalker.GetParent(walker);
                        if (parent == null) break;
                        try { ((ExpandCollapsePattern)parent.GetCurrentPattern(ExpandCollapsePattern.Pattern)).Expand(); } catch (Exception) { }
                        walker = parent;
                    }
                }
                catch (Exception)
                {
                }
                try { ((ScrollItemPattern)target.GetCurrentPattern(ScrollItemPattern.Pattern)).ScrollIntoView(); } catch (Exception) { }
                try { ((SelectionItemPattern)target.GetCurrentPattern(SelectionItemPattern.Pattern)).Select(); } catch (Exception) { }
                try { target.SetFocus(); } catch (Exception) { }
            }
            catch (Exception)
            {
            }
        }
    }
}
