using System;
using System.Collections.Generic;
using Autodesk.Revit.UI;
using RevoBIM.Tools.StyleManager;

namespace RevoBIM.UI.StyleManager
{
    /// <summary>The ExternalEvent handler: a queue of jobs run on Revit's thread (RevoBimHandler).</summary>
    public sealed class SmRunner : IExternalEventHandler
    {
        /// <summary>The UIApplication the command ran with, for the theme read outside a job.</summary>
        public static UIApplication App;

        readonly Queue<Tuple<Action<UIApplication>, string>> _queue = new Queue<Tuple<Action<UIApplication>, string>>();
        public SmWindow Owner;

        public void Enqueue(Action<UIApplication> fn, string label)
        {
            _queue.Enqueue(Tuple.Create(fn, label));
        }

        public void Execute(UIApplication uiapp)
        {
            App = uiapp;
            while (_queue.Count > 0)
            {
                var item = _queue.Dequeue();
                DateTime started = DateTime.Now;
                if (Owner != null) Owner.PostDebug("job start: " + item.Item2);
                try
                {
                    item.Item1(uiapp);
                    if (Owner != null)
                        Owner.PostDebug("job done: " + item.Item2 + " in " + (DateTime.Now - started).TotalSeconds.ToString("0.00", SmCore.Inv) + "s");
                }
                catch (Exception ex)
                {
                    if (Owner != null)
                    {
                        try
                        {
                            Owner.Post("ERROR: " + ex.Message);
                            Owner.Post(ex.ToString());
                            Owner.PostBusy(false);
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
            }
        }

        public string GetName()
        {
            return SmCore.Brand + " - " + SmCore.ToolName;
        }
    }
}
