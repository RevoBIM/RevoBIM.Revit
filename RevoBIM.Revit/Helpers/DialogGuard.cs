using System;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace RevoBIM.Helpers
{
    /// <summary>
    /// Answers Revit's own dialogs (OK) while a run is in progress, and stops answering when disposed:
    /// <c>using (new DialogGuard(uiapp, log)) { ... }</c>. A dialog nobody can see would otherwise stop the run, or worse,
    /// be answered by the user with no idea what it was about. Each one answered is logged with its id.
    /// Shared by Match Offset (where it began, as MoDialogGuard) and Duct Accessory Resize.
    /// </summary>
    public sealed class DialogGuard : IDisposable
    {
        private readonly UIApplication uiapp;
        private readonly EventHandler<DialogBoxShowingEventArgs> handler;

        public DialogGuard(UIApplication uiapp, Action<string> log = null)
        {
            this.uiapp = uiapp;
            handler = (sender, args) =>
            {
                string id = "?";
                try
                {
                    id = args.DialogId;
                }
                catch (Exception)
                {
                }
                string answered = "answered OK";
                try
                {
                    args.OverrideResult(1);
                }
                catch (Exception)
                {
                    answered = "could not be answered";
                }
                try
                {
                    if (log != null) log("Revit dialog suppressed: " + id + " (" + answered + ")");
                }
                catch (Exception)
                {
                }
            };
            try
            {
                uiapp.DialogBoxShowing += handler;
            }
            catch (Exception)
            {
            }
        }

        public void Dispose()
        {
            try
            {
                uiapp.DialogBoxShowing -= handler;
            }
            catch (Exception)
            {
            }
        }
    }
}
