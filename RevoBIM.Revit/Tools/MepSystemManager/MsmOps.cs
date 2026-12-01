using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Autodesk.Revit.UI.Selection;

namespace RevoBIM.Tools.MepSystemManager
{
    /// <summary>
    /// Every write the tool makes, and the route it takes to Revit (port of msm_ops.py). A modeless window cannot start a
    /// transaction, so work is queued on an ExternalEvent and reported back through the window's dispatcher.
    /// </summary>
    public static partial class MsmOps
    {
        // ============================================================ plumbing

        private sealed class WarningSwallower : IFailuresPreprocessor
        {
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                try
                {
                    foreach (FailureMessageAccessor f in accessor.GetFailureMessages().ToList())
                        if (f.GetSeverity() == FailureSeverity.Warning) accessor.DeleteWarning(f);
                }
                catch (Exception)
                {
                }
                return FailureProcessingResult.Continue;
            }
        }

        public static Transaction Quiet(Transaction t)
        {
            try
            {
                FailureHandlingOptions options = t.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(new WarningSwallower());
                options.SetClearAfterRollback(true);
                t.SetFailureHandlingOptions(options);
            }
            catch (Exception)
            {
            }
            return t;
        }

        /// <summary>
        /// Writes down every failure Revit raises in a transaction - what it said and which elements it named. Warnings are recorded
        /// and dismissed; an error rolls the transaction back. allowDisconnect answers Revit's "Disconnect the family?" with yes.
        /// </summary>
        public sealed class FailureRecorder : IFailuresPreprocessor
        {
            public readonly List<KeyValuePair<string, List<long>>> Errors = new List<KeyValuePair<string, List<long>>>();
            public readonly List<KeyValuePair<string, List<long>>> Warnings = new List<KeyValuePair<string, List<long>>>();
            public readonly List<KeyValuePair<string, List<long>>> Disconnected = new List<KeyValuePair<string, List<long>>>();
            private readonly bool allowDisconnect;

            public FailureRecorder(bool allowDisconnect)
            {
                this.allowDisconnect = allowDisconnect;
            }

            private static bool Disconnect(FailuresAccessor accessor, FailureMessageAccessor failure)
            {
                try
                {
                    // looked up by name, as pyRevit did: a Revit without the member answers no
                    FailureResolutionType resolution;
                    if (!Enum.TryParse("DisconnectElements", out resolution)) return false;
                    if (!failure.HasResolutionOfType(resolution)) return false;
                    failure.SetCurrentResolutionType(resolution);
                    accessor.ResolveFailure(failure);
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }

            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                bool hasError = false;
                try
                {
                    foreach (FailureMessageAccessor failure in accessor.GetFailureMessages().ToList())
                    {
                        string text = "";
                        var ids = new List<long>();
                        try
                        {
                            text = failure.GetDescriptionText();
                        }
                        catch (Exception)
                        {
                        }
                        try
                        {
                            ids.AddRange(failure.GetFailingElementIds().Select(MsmModel.Eid));
                        }
                        catch (Exception)
                        {
                        }
                        try
                        {
                            ids.AddRange(failure.GetAdditionalElementIds().Select(MsmModel.Eid));
                        }
                        catch (Exception)
                        {
                        }
                        var entry = new KeyValuePair<string, List<long>>(text, ids);
                        if (failure.GetSeverity() == FailureSeverity.Warning)
                        {
                            Warnings.Add(entry);
                            accessor.DeleteWarning(failure);
                        }
                        else if (allowDisconnect && Disconnect(accessor, failure))
                        {
                            Disconnected.Add(entry);
                        }
                        else
                        {
                            Errors.Add(entry);
                            hasError = true;
                        }
                    }
                }
                catch (Exception)
                {
                }
                return hasError ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
            }
        }

        public static FailureRecorder Recorded(Transaction t, bool allowDisconnect = false)
        {
            var recorder = new FailureRecorder(allowDisconnect);
            try
            {
                FailureHandlingOptions options = t.GetFailureHandlingOptions();
                options.SetFailuresPreprocessor(recorder);
                options.SetClearAfterRollback(true);
                t.SetFailureHandlingOptions(options);
            }
            catch (Exception)
            {
            }
            return recorder;
        }

        public static bool Committed(TransactionStatus status)
        {
            return status == TransactionStatus.Committed;
        }

        private static void RollBackIfOpen(Transaction t)
        {
            try
            {
                if (t.HasStarted() && !t.HasEnded()) t.RollBack();
            }
            catch (Exception)
            {
            }
        }

        private static void RollBackIfOpen(TransactionGroup g)
        {
            try
            {
                if (g.HasStarted() && !g.HasEnded()) g.RollBack();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Revit dialogs that come up during a job are answered (DialogBoxShowing hooked once, switched by a flag).</summary>
        public static class DialogGuard
        {
            private static bool hooked;
            public static bool Active;
            public static readonly List<string> Seen = new List<string>();

            public static void Arm(UIApplication uiapp)
            {
                if (!hooked)
                {
                    try
                    {
                        uiapp.DialogBoxShowing += OnDialog;
                        hooked = true;
                    }
                    catch (Exception)
                    {
                    }
                }
                Active = true;
                Seen.Clear();
            }

            public static void Disarm()
            {
                Active = false;
            }

            private static void OnDialog(object sender, DialogBoxShowingEventArgs args)
            {
                if (!Active) return;
                try
                {
                    Seen.Add(args.DialogId);
                    args.OverrideResult(1);
                }
                catch (Exception)
                {
                }
            }
        }

        public static List<ElementId> IdList(IEnumerable<long> numbers)
        {
            return numbers.Select(MsmModel.MakeId).ToList();
        }

        // ============================================================ 3D view

        public static View3D FindOrMakeDefault3d(Document doc, out bool made)
        {
            made = false;
            string user = "";
            try
            {
                user = doc.Application.Username;
            }
            catch (Exception)
            {
            }
            var views = new Dictionary<string, View3D>();
            foreach (View3D v in new FilteredElementCollector(doc).OfClass(typeof(View3D)))
            {
                try
                {
                    if (!v.IsTemplate) views[MsmModel.ElemName(v)] = v;
                }
                catch (Exception)
                {
                }
            }
            string name = MsmCore.PickDefault3d(views.Keys, user, doc.IsWorkshared);
            if (name != null) return views[name];
            ViewFamilyType vft = null;
            foreach (ViewFamilyType candidate in new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)))
            {
                try
                {
                    if (candidate.ViewFamily == ViewFamily.ThreeDimensional)
                    {
                        vft = candidate;
                        break;
                    }
                }
                catch (Exception)
                {
                }
            }
            if (vft == null) return null;
            View3D view = View3D.CreateIsometric(doc, vft.Id);
            string wanted = MsmCore.Default3dName(user, doc.IsWorkshared);
            try
            {
                view.Name = wanted;
            }
            catch (Exception)
            {
                try
                {
                    view.Name = wanted + " RevoBIM";
                }
                catch (Exception)
                {
                }
            }
            made = true;
            return view;
        }

        public static BoundingBoxXYZ ElementsBounds(Document doc, IEnumerable<long> numbers, double marginMm)
        {
            double[] low = null, high = null;
            foreach (long number in numbers)
            {
                BoundingBoxXYZ box = null;
                try
                {
                    box = doc.GetElement(MsmModel.MakeId(number)).get_BoundingBox(null);
                }
                catch (Exception)
                {
                    box = null;
                }
                if (box == null) continue;
                if (low == null)
                {
                    low = new[] { box.Min.X, box.Min.Y, box.Min.Z };
                    high = new[] { box.Max.X, box.Max.Y, box.Max.Z };
                }
                else
                {
                    low = new[] { Math.Min(low[0], box.Min.X), Math.Min(low[1], box.Min.Y), Math.Min(low[2], box.Min.Z) };
                    high = new[] { Math.Max(high[0], box.Max.X), Math.Max(high[1], box.Max.Y), Math.Max(high[2], box.Max.Z) };
                }
            }
            if (low == null) return null;
            double pad = MsmCore.MmToFeet(marginMm);
            return new BoundingBoxXYZ
            {
                Min = new XYZ(low[0] - pad, low[1] - pad, low[2] - pad),
                Max = new XYZ(high[0] + pad, high[1] + pad, high[2] + pad),
            };
        }

        public static Action<UIApplication, MsmJob> IsolateJob(List<long> pipeIds, long viewId, MsmSettings settings)
        {
            return (uiapp, result) =>
            {
                UIDocument uidoc = uiapp.ActiveUIDocument;
                Document doc = uidoc.Document;
                string what = settings.Get("isolate_what", "fittings");
                Dictionary<string, int> dropped;
                List<long> ids = MsmModel.IsolateIds(doc, pipeIds, what, settings.Domain, settings, out dropped);
                result["count"] = ids.Count;
                result["dropped"] = dropped;
                if (dropped.Count > 0)
                    result["dropped_text"] = string.Join(", ", dropped.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + ": " + p.Value));
                View view;
                bool made;
                using (var group = new TransactionGroup(doc, "RevoBIM MEP System Manager - Isolate"))
                {
                    group.Start();
                    try
                    {
                        TransactionStatus? status;
                        view = IsolateChecked(doc, uiapp, viewId, ids, settings, result, PreviousView(settings), out made, out status);
                        if (view == null)
                        {
                            group.RollBack();
                            return;
                        }
                        if (status == null || !Committed(status.Value))
                        {
                            group.RollBack();
                            result.Error = "Revit rolled the isolate back (" + status + ").";
                            return;
                        }
                        group.Assimilate();
                    }
                    catch (Exception)
                    {
                        RollBackIfOpen(group);
                        throw;
                    }
                }
                result["view_name"] = MsmModel.ElemName(view);
                result["made_view"] = made;
                try
                {
                    uidoc.ActiveView = view;
                }
                catch (Exception)
                {
                    try
                    {
                        uidoc.RequestViewChange(view);
                    }
                    catch (Exception)
                    {
                        result["switch_failed"] = true;
                    }
                }
                if (MsmCore.ToBool(settings.Get("isolate_select")))
                {
                    try
                    {
                        uidoc.Selection.SetElementIds(IdList(ids));
                    }
                    catch (Exception)
                    {
                    }
                }
                if (MsmCore.ToBool(settings.Get("isolate_zoom"))) result["zoomed"] = ZoomTo(uidoc, view, doc, ids);
                ShowNow(uidoc, view, result);
            };
        }

        private static long PreviousView(MsmSettings settings)
        {
            long n;
            return long.TryParse(settings.Get("isolated_view", "0"), out n) ? n : 0;
        }

        private static void ShowNow(UIDocument uidoc, View view, MsmJob result)
        {
            try
            {
                View active = uidoc.ActiveView;
                result["active_view"] = MsmModel.ElemName(active);
                if (active == null || MsmModel.Eid(active.Id) != MsmModel.Eid(view.Id))
                {
                    uidoc.RequestViewChange(view);
                    result["switch_requested"] = true;
                }
            }
            catch (Exception)
            {
            }
            try
            {
                uidoc.RefreshActiveView();
                result["refreshed"] = true;
            }
            catch (Exception)
            {
                result["refreshed"] = false;
            }
        }

        private static bool IsolateModeOn(View view)
        {
            try
            {
                return view.IsInTemporaryViewMode(TemporaryViewMode.TemporaryHideIsolate);
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static void ClearHighlight(Document doc, View view, string highlighted, MsmJob result)
        {
            long viewId;
            List<long> ids;
            MsmCore.DecodeHighlight(highlighted, out viewId, out ids);
            if (ids.Count == 0 || view == null || viewId != MsmModel.Eid(view.Id)) return;
            var plain = new OverrideGraphicSettings();
            int cleared = 0;
            foreach (long number in ids)
            {
                try
                {
                    if (doc.GetElement(MsmModel.MakeId(number)) != null)
                    {
                        view.SetElementOverrides(MsmModel.MakeId(number), plain);
                        cleared++;
                    }
                }
                catch (Exception)
                {
                }
            }
            result["highlight_cleared"] = cleared;
        }

        private static ElementId SolidFillId(Document doc)
        {
            try
            {
                foreach (FillPatternElement fill in new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)))
                {
                    try
                    {
                        if (fill.GetFillPattern().IsSolidFill) return fill.Id;
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            catch (Exception)
            {
            }
            return null;
        }

        public static int PaintRed(Document doc, View view, IEnumerable<long> ids)
        {
            var red = new Color(217, 83, 79);
            var ogs = new OverrideGraphicSettings();
            try
            {
                ogs.SetProjectionLineColor(red);
            }
            catch (Exception)
            {
            }
            try
            {
                ogs.SetProjectionLineWeight(8);
            }
            catch (Exception)
            {
            }
            try
            {
                ogs.SetSurfaceForegroundPatternColor(red);
            }
            catch (Exception)
            {
            }
            ElementId solid = SolidFillId(doc);
            if (solid != null)
            {
                try
                {
                    ogs.SetSurfaceForegroundPatternId(solid);
                }
                catch (Exception)
                {
                }
            }
            int painted = 0;
            foreach (long number in ids)
            {
                try
                {
                    view.SetElementOverrides(MsmModel.MakeId(number), ogs);
                    painted++;
                }
                catch (Exception)
                {
                }
            }
            return painted;
        }

        private static void ResetView(Document doc, View view, string highlighted, MsmJob result)
        {
            foreach (TemporaryViewMode mode in new[] { TemporaryViewMode.TemporaryHideIsolate, TemporaryViewMode.RevealHiddenElements })
            {
                try
                {
                    view.DisableTemporaryViewMode(mode);
                }
                catch (Exception)
                {
                }
            }
            ClearHighlight(doc, view, highlighted, result);
        }

        /// <summary>
        /// Step one of every isolate: exactly what Reset Isolate does, committed on its own, in the view about to be isolated in and
        /// in the view the last isolate went into. (view, made); view null and result.Error set if it did not take.
        /// </summary>
        private static View ResetBeforeIsolate(Document doc, UIApplication uiapp, long viewId, MsmJob result, string highlighted, long previousView,
                                               out bool made)
        {
            made = false;
            View view;
            TransactionStatus status;
            using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - Reset isolate")))
            {
                t.Start();
                try
                {
                    if (viewId != 0) view = doc.GetElement(MsmModel.MakeId(viewId)) as View;
                    else view = FindOrMakeDefault3d(doc, out made);
                    if (view == null)
                    {
                        t.RollBack();
                        result.Error = "No 3D view to isolate in, and none could be made.";
                        return null;
                    }
                    result["was_isolated"] = IsolateModeOn(view);
                    var reset = new List<string>();
                    foreach (long number in MsmCore.ViewsToReset(MsmModel.Eid(view.Id), previousView))
                    {
                        View other = number == MsmModel.Eid(view.Id) ? view : doc.GetElement(MsmModel.MakeId(number)) as View;
                        if (other == null) continue;
                        ResetView(doc, other, highlighted, result);
                        reset.Add(MsmModel.ElemName(other));
                    }
                    result["reset_views"] = reset;
                    status = t.Commit();
                }
                catch (Exception)
                {
                    RollBackIfOpen(t);
                    throw;
                }
            }
            if (!Committed(status))
            {
                result.Error = "Revit rolled back the reset of the earlier isolate (" + status + ").";
                return null;
            }
            if (IsolateModeOn(view))
            {
                result.Error = "The earlier isolate in " + MsmModel.ElemName(view) + " would not come off, so the new one was not added on top of it. " +
                               "Use Reset Temporary Hide/Isolate in the view, then isolate again.";
                return null;
            }
            return view;
        }

        private static List<long> VisibleServices(Document doc, View view)
        {
            var wanted = new HashSet<long>();
            foreach (string domain in MsmCore.Disciplines) wanted.UnionWith(MsmModel.IsolateCategoryNumbers(domain));
            var output = new List<long>();
            try
            {
                foreach (Element element in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType())
                {
                    long? cat = MsmModel.CategoryNumber(element);
                    if (cat != null && wanted.Contains(cat.Value)) output.Add(MsmModel.Eid(element.Id));
                }
            }
            catch (Exception)
            {
                return null;
            }
            return output;
        }

        /// <summary>Reset, isolate, then look: anything still showing that is not in the new isolate gets one more go, then is reported.</summary>
        private static View IsolateChecked(Document doc, UIApplication uiapp, long viewId, List<long> ids, MsmSettings settings, MsmJob result,
                                           long previousView, out bool made, out TransactionStatus? status)
        {
            status = null;
            View view = ResetBeforeIsolate(doc, uiapp, viewId, result, settings.Get("highlighted", ""), previousView, out made);
            if (view == null) return null;
            status = IsolateIn(doc, view, ids, viewId, settings, result);
            if (!Committed(status.Value)) return view;
            List<long> left = MsmCore.Leftovers(VisibleServices(doc, view) ?? new List<long>(), ids);
            if (left.Count > 0)
            {
                result["retried"] = left.Count;
                bool made2;
                view = ResetBeforeIsolate(doc, uiapp, MsmModel.Eid(view.Id), result, settings.Get("highlighted", ""), 0, out made2);
                if (view == null)
                {
                    status = null;
                    return null;
                }
                status = IsolateIn(doc, view, ids, viewId, settings, result);
                if (Committed(status.Value))
                {
                    left = MsmCore.Leftovers(VisibleServices(doc, view) ?? new List<long>(), ids);
                    if (left.Count > 0) result["leftovers"] = left.Take(200).ToList();
                }
            }
            result["view_id"] = MsmModel.Eid(view.Id);
            return view;
        }

        private static TransactionStatus IsolateIn(Document doc, View view, List<long> ids, long viewId, MsmSettings settings, MsmJob result)
        {
            using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - Isolate selection")))
            {
                t.Start();
                try
                {
                    var view3d = view as View3D;
                    if (MsmCore.FitSectionBox(viewId == 0, settings) && view3d != null)
                    {
                        BoundingBoxXYZ bounds = ElementsBounds(doc, ids, MsmCore.ToFloat(settings.Get("section_margin_mm"), 300.0));
                        if (bounds == null) result["section_box_failed"] = true;
                        else
                        {
                            try
                            {
                                view3d.IsSectionBoxActive = true;
                                view3d.SetSectionBox(bounds);
                                result["section_box"] = true;
                            }
                            catch (Exception)
                            {
                                result["section_box_failed"] = true;
                            }
                        }
                    }
                    var show = new List<long>(ids);
                    bool boxActive = false;
                    try
                    {
                        boxActive = view3d != null && view3d.IsSectionBoxActive;
                    }
                    catch (Exception)
                    {
                    }
                    if (boxActive)
                    {
                        doc.Regenerate();
                        long? box = MsmModel.SectionBoxId(doc, view);
                        if (box != null && box.Value != 0)
                        {
                            show.Add(box.Value);
                            result["box_kept"] = true;
                        }
                        else
                        {
                            result["box_hidden"] = true;
                        }
                    }
                    view.IsolateElementsTemporary(IdList(show));
                    return t.Commit();
                }
                catch (Exception)
                {
                    RollBackIfOpen(t);
                    throw;
                }
            }
        }

        public static bool ZoomTo(UIDocument uidoc, View view, Document doc, IList<long> ids)
        {
            try
            {
                foreach (UIView ui in uidoc.GetOpenUIViews())
                {
                    if (MsmModel.Eid(ui.ViewId) != MsmModel.Eid(view.Id)) continue;
                    BoundingBoxXYZ bounds = ElementsBounds(doc, ids, 500.0);
                    if (bounds != null)
                    {
                        ui.ZoomAndCenterRectangle(bounds.Min, bounds.Max);
                        return true;
                    }
                }
            }
            catch (Exception)
            {
            }
            try
            {
                uidoc.ShowElements(IdList(ids));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static Action<UIApplication, MsmJob> ResetJob(long viewId, string highlighted, long previousView)
        {
            return (uiapp, result) =>
            {
                Document doc = uiapp.ActiveUIDocument.Document;
                View view;
                if (viewId != 0) view = doc.GetElement(MsmModel.MakeId(viewId)) as View;
                else
                {
                    bool made;
                    view = FindDefault3dOnly(doc, out made);
                }
                List<long> numbers = MsmCore.ViewsToReset(view != null ? MsmModel.Eid(view.Id) : 0, previousView);
                if (numbers.Count == 0)
                {
                    result.Error = "That 3D view does not exist yet - nothing to reset.";
                    return;
                }
                var names = new List<string>();
                TransactionStatus status;
                using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - Reset isolate")))
                {
                    t.Start();
                    try
                    {
                        foreach (long number in numbers)
                        {
                            var other = doc.GetElement(MsmModel.MakeId(number)) as View;
                            if (other == null) continue;
                            ResetView(doc, other, highlighted, result);
                            names.Add(MsmModel.ElemName(other));
                        }
                        status = t.Commit();
                    }
                    catch (Exception)
                    {
                        RollBackIfOpen(t);
                        throw;
                    }
                }
                result["view_name"] = string.Join(", ", names);
                result["reset_views"] = names;
                result["ok"] = Committed(status);
                result["highlight_cleared"] = result.N("highlight_cleared");
            };
        }

        /// <summary>Reset with the default view: find it, never make it (pyRevit made one inside no transaction, then ignored it).</summary>
        private static View3D FindDefault3dOnly(Document doc, out bool made)
        {
            made = false;
            string user = "";
            try
            {
                user = doc.Application.Username;
            }
            catch (Exception)
            {
            }
            var views = new Dictionary<string, View3D>();
            foreach (View3D v in new FilteredElementCollector(doc).OfClass(typeof(View3D)))
            {
                try
                {
                    if (!v.IsTemplate) views[MsmModel.ElemName(v)] = v;
                }
                catch (Exception)
                {
                }
            }
            string name = MsmCore.PickDefault3d(views.Keys, user, doc.IsWorkshared);
            return name != null ? views[name] : null;
        }

        // ============================================================ change type, keeping parameter data

        /// <summary>{name: (storage, value)} for each named parameter the element has and can write.</summary>
        public static Dictionary<string, KeyValuePair<string, object>> SnapshotParams(Element element, IEnumerable<string> names)
        {
            var output = new Dictionary<string, KeyValuePair<string, object>>();
            foreach (string name in names)
            {
                Parameter p = FindParam(element, name);
                if (p == null) continue;
                try
                {
                    if (p.IsReadOnly) continue;
                    object value;
                    switch (p.StorageType)
                    {
                        case StorageType.String: value = p.AsString(); break;
                        case StorageType.Integer: value = p.AsInteger(); break;
                        case StorageType.Double: value = p.AsDouble(); break;
                        case StorageType.ElementId: value = MsmModel.Eid(p.AsElementId()); break;
                        default: continue;
                    }
                    output[name] = new KeyValuePair<string, object>(p.StorageType.ToString(), value);
                }
                catch (Exception)
                {
                }
            }
            return output;
        }

        public static Parameter FindParam(Element element, string name)
        {
            if (element == null) return null;
            try
            {
                IList<Parameter> found = element.GetParameters(name);
                foreach (Parameter p in found)
                    if (!p.IsReadOnly) return p;
                if (found.Count > 0) return found[0];
            }
            catch (Exception)
            {
            }
            try
            {
                return element.LookupParameter(name);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static bool WriteParam(Element element, string name, string storage, object value)
        {
            Parameter p = FindParam(element, name);
            if (p == null) return false;
            try
            {
                if (storage.EndsWith("ElementId", StringComparison.Ordinal)) return p.Set(MsmModel.MakeId(Convert.ToInt64(value)));
                if (storage.EndsWith("String", StringComparison.Ordinal)) return p.Set((value as string) ?? "");
                if (storage.EndsWith("Integer", StringComparison.Ordinal)) return p.Set(Convert.ToInt32(value));
                if (storage.EndsWith("Double", StringComparison.Ordinal)) return p.Set(Convert.ToDouble(value));
            }
            catch (Exception)
            {
                return false;
            }
            return false;
        }

        public sealed class AttachedSnap
        {
            public Dictionary<string, KeyValuePair<string, object>> Params;
            public double[] Point;
            public List<long> Pipes;
        }

        /// <summary>Retained values on every fitting and accessory joined to the pipes, taken before anything changes.</summary>
        public static Dictionary<long, AttachedSnap> SnapshotAttached(Document doc, IEnumerable<long> pipeNumbers, List<string> retain)
        {
            var output = new Dictionary<long, AttachedSnap>();
            if (retain == null || retain.Count == 0) return output;
            foreach (long number in pipeNumbers)
            {
                Element pipe = doc.GetElement(MsmModel.MakeId(number));
                if (pipe == null) continue;
                foreach (Element owner in MsmModel.Neighbours(pipe))
                {
                    long oid = MsmModel.Eid(owner.Id);
                    if (output.ContainsKey(oid) || !MsmModel.IsFittingOrAccessory(owner)) continue;
                    var values = SnapshotParams(owner, retain);
                    if (values.Count == 0) continue;
                    output[oid] = new AttachedSnap
                    {
                        Params = values,
                        Point = MsmModel.PointOf(owner),
                        Pipes = MsmModel.Neighbours(owner).Where(MsmModel.IsCurve).Select(n => MsmModel.Eid(n.Id)).ToList(),
                    };
                }
            }
            return output;
        }

        private static readonly double ReplacedToleranceFt = MsmCore.MmToFeet(5.0);

        public static Element ResolveFitting(Document doc, long oid, AttachedSnap info, out bool replaced)
        {
            replaced = false;
            Element element = doc.GetElement(MsmModel.MakeId(oid));
            if (MsmModel.IsLive(element)) return element;
            replaced = true;
            var candidates = new List<KeyValuePair<long, double[]>>();
            var seen = new HashSet<long>();
            foreach (long pid in info.Pipes ?? new List<long>())
            {
                Element pipe = doc.GetElement(MsmModel.MakeId(pid));
                if (!MsmModel.IsLive(pipe)) continue;
                foreach (Element owner in MsmModel.Neighbours(pipe))
                {
                    long cid = MsmModel.Eid(owner.Id);
                    if (seen.Contains(cid) || !MsmModel.IsFittingOrAccessory(owner)) continue;
                    seen.Add(cid);
                    candidates.Add(new KeyValuePair<long, double[]>(cid, MsmModel.PointOf(owner)));
                }
            }
            long? found = MsmCore.NearestWithin(info.Point, candidates, ReplacedToleranceFt);
            return found == null ? null : doc.GetElement(MsmModel.MakeId(found.Value));
        }

        private sealed class RestoreTarget
        {
            public string Label;
            public Element Element;
            public Dictionary<string, KeyValuePair<string, object>> Params;
        }

        /// <summary>
        /// The last thing a type change does: every retained value is compared with what was read before anything changed, and
        /// written back wherever it differs. Checked again after the commit; what still differs is reported.
        /// </summary>
        public static void RestorePass(Document doc, Dictionary<long, Dictionary<string, KeyValuePair<string, object>>> pipeSnaps,
                                       Dictionary<long, AttachedSnap> fitSnaps, MsmJob data, int attempts = 2)
        {
            if (pipeSnaps.Count == 0 && fitSnaps.Count == 0) return;
            var targets = new List<RestoreTarget>();
            foreach (var pair in pipeSnaps)
            {
                Element pipe = doc.GetElement(MsmModel.MakeId(pair.Key));
                if (MsmModel.IsLive(pipe)) targets.Add(new RestoreTarget { Label = pair.Key.ToString(), Element = pipe, Params = pair.Value });
            }
            foreach (var pair in fitSnaps)
            {
                bool replaced;
                Element element = ResolveFitting(doc, pair.Key, pair.Value, out replaced);
                if (element == null)
                {
                    data.L("not_restored").Add(pair.Key + " - fitting was replaced by Revit and the new one could not be found");
                    continue;
                }
                string label = pair.Key.ToString();
                if (replaced)
                {
                    label = pair.Key + " (now " + MsmModel.Eid(element.Id) + ")";
                    data.Add("replaced_fittings");
                }
                targets.Add(new RestoreTarget { Label = label, Element = element, Params = pair.Value.Params });
            }
            var still = new SortedDictionary<string, bool>(StringComparer.Ordinal);
            for (int attempt = 0; attempt < attempts; attempt++)
            {
                var refused = new HashSet<string>();
                TransactionStatus status;
                using (Transaction t = Quiet(new Transaction(doc, "RevoBIM MEP System Manager - retain parameters")))
                {
                    t.Start();
                    try
                    {
                        foreach (RestoreTarget target in targets)
                        {
                            var now = SnapshotParams(target.Element, target.Params.Keys);
                            foreach (string name in MsmCore.PlanRestore(target.Params, now))
                            {
                                KeyValuePair<string, object> was = target.Params[name];
                                if (WriteParam(target.Element, name, was.Key, was.Value)) data.Add("values_restored");
                                else refused.Add(target.Label + "\u0001" + name);
                            }
                        }
                        doc.Regenerate();
                        status = t.Commit();
                    }
                    catch (Exception error)
                    {
                        RollBackIfOpen(t);
                        data.L("failed").Add("restoring parameters - " + error.Message);
                        return;
                    }
                }
                if (!Committed(status))
                {
                    data.L("failed").Add("restoring parameters - Revit rolled it back (" + status + ")");
                    return;
                }
                still.Clear();
                foreach (RestoreTarget target in targets)
                {
                    var now = SnapshotParams(target.Element, target.Params.Keys);
                    foreach (string name in MsmCore.PlanRestore(target.Params, now))
                        still[target.Label + "\u0001" + name] = refused.Contains(target.Label + "\u0001" + name);
                }
                if (still.Count == 0) break;
            }
            foreach (var pair in still)
            {
                string[] parts = pair.Key.Split('\u0001');
                data.L("not_restored").Add(parts[0] + " - " + parts[1] + (pair.Value ? " (Revit refused the write)" : ""));
            }
        }

        public static bool ChangeTypeOf(Element pipe, ElementId typeId)
        {
            try
            {
                pipe.ChangeTypeId(typeId);
            }
            catch (Exception)
            {
                try
                {
                    var p = pipe as Autodesk.Revit.DB.Plumbing.Pipe;
                    if (p != null) p.PipeType = pipe.Document.GetElement(typeId) as Autodesk.Revit.DB.Plumbing.PipeType;
                }
                catch (Exception)
                {
                }
            }
            return MsmModel.Eid(pipe.GetTypeId()) == MsmModel.Eid(typeId);
        }

        private static string Owner(Document doc, long number)
        {
            try
            {
                return WorksharingUtils.GetWorksharingTooltipInfo(doc, MsmModel.MakeId(number)).Owner;
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>
        /// On a workshared model a write to an element nobody has borrowed writes nothing and says nothing. Borrow first; name anyone
        /// who holds one. Only the elements missing from CheckoutElements' answer are looked at one by one.
        /// </summary>
        public static Dictionary<long, string> Borrow(Document doc, IEnumerable<long> numbers)
        {
            var locked = new Dictionary<long, string>();
            List<long> list = numbers.ToList();
            if (list.Count == 0 || !doc.IsWorkshared) return locked;
            HashSet<long> held = null;
            try
            {
                held = new HashSet<long>(WorksharingUtils.CheckoutElements(doc, IdList(list)).Select(MsmModel.Eid));
            }
            catch (Exception)
            {
                held = null;
            }
            if (held != null)
            {
                foreach (long number in list)
                    if (!held.Contains(number))
                    {
                        string owner = Owner(doc, number);
                        locked[number] = string.IsNullOrEmpty(owner) ? "another user" : owner;
                    }
                return locked;
            }
            foreach (long number in list)
            {
                try
                {
                    if (WorksharingUtils.GetCheckoutStatus(doc, MsmModel.MakeId(number)) == CheckoutStatus.OwnedByOtherUser)
                    {
                        string owner = Owner(doc, number);
                        locked[number] = string.IsNullOrEmpty(owner) ? "another user" : owner;
                    }
                }
                catch (Exception)
                {
                }
            }
            return locked;
        }

        /// <summary>The routing preference fitting the new type wants in place of this one, or (null, reason).</summary>
        public static ElementId RoutingPartFor(Element pipeType, Element fitting, out string reason)
        {
            reason = "";
            string part;
            try
            {
                part = ((Autodesk.Revit.DB.Mechanical.MechanicalFitting)((FamilyInstance)fitting).MEPModel).PartType.ToString();
            }
            catch (Exception)
            {
                reason = "no part type";
                return null;
            }
            string groupName = MsmCore.RoutingGroupFor(part);
            if (groupName == null)
            {
                reason = part + " is not set by routing preferences";
                return null;
            }
            RoutingPreferenceRuleGroupType group;
            if (!Enum.TryParse(groupName, out group))
            {
                reason = "this Revit has no " + groupName + " routing group";
                return null;
            }
            RoutingPreferenceManager manager;
            try
            {
                manager = ((MEPCurveType)pipeType).RoutingPreferenceManager;
            }
            catch (Exception)
            {
                reason = "the type has no routing preferences";
                return null;
            }
            try
            {
                if (manager.GetNumberOfRules(group) < 1)
                {
                    reason = "no " + groupName + " rule on the new type";
                    return null;
                }
            }
            catch (Exception)
            {
            }
            double? size = null;
            foreach (Connector c in MsmModel.ConnectorsOf(fitting))
            {
                try
                {
                    size = c.Radius * 2.0;
                    break;
                }
                catch (Exception)
                {
                }
            }
            if (size != null)
            {
                try
                {
                    var conditions = new RoutingConditions(RoutingPreferenceErrorLevel.None);
                    conditions.AppendCondition(new RoutingCondition(size.Value));
                    ElementId partId = manager.GetMEPPartId(group, conditions);
                    if (partId != null && MsmModel.Eid(partId) > 0) return partId;
                }
                catch (Exception)
                {
                }
            }
            try
            {
                ElementId partId = manager.GetRule(group, 0).MEPPartId;
                if (MsmModel.Eid(partId) > 0) return partId;
            }
            catch (Exception)
            {
            }
            reason = "no " + groupName + " family on the new type";
            return null;
        }

        /// <summary>
        /// Containment has no routing preferences: a fitting is swapped to whatever the new type holds in the slot the old type used it
        /// for. {fitting id: (symbol id or null, reason)}
        /// </summary>
        public static Dictionary<long, KeyValuePair<ElementId, string>> SlotPartsFor(Document doc, IEnumerable<long> fittings, Element newType)
        {
            Dictionary<string, long> newSlots = MsmModel.FittingSlots(newType);
            var output = new Dictionary<long, KeyValuePair<ElementId, string>>();
            foreach (long number in fittings)
            {
                Element fitting = doc.GetElement(MsmModel.MakeId(number));
                if (fitting == null) continue;
                long symbol = MsmModel.Eid(fitting.GetTypeId());
                string slot = null;
                foreach (Element curve in MsmModel.Neighbours(fitting))
                {
                    if (!MsmModel.IsCurve(curve)) continue;
                    Element oldType = doc.GetElement(curve.GetTypeId());
                    foreach (var pair in MsmModel.FittingSlots(oldType))
                        if (pair.Value == symbol)
                        {
                            slot = pair.Key;
                            break;
                        }
                    if (slot != null) break;
                }
                long target;
                if (slot == null) output[number] = new KeyValuePair<ElementId, string>(null, "not one of the old type's own fittings");
                else if (!newSlots.TryGetValue(slot, out target) || target == 0)
                    output[number] = new KeyValuePair<ElementId, string>(null, "the new type has nothing in its " + slot + " slot");
                else output[number] = new KeyValuePair<ElementId, string>(MsmModel.MakeId(target), "");
            }
            return output;
        }

        public static int FittingCountEstimate(Document doc, IEnumerable<long> pipeIds)
        {
            var seen = new HashSet<long>();
            foreach (long number in pipeIds)
            {
                try
                {
                    foreach (Element owner in MsmModel.Neighbours(doc.GetElement(MsmModel.MakeId(number))))
                        if (MsmModel.IsFitting(owner)) seen.Add(MsmModel.Eid(owner.Id));
                }
                catch (Exception)
                {
                }
            }
            return seen.Count;
        }

        // ============================================================ the run that executes queued jobs

        public static void RunJob(UIApplication uiapp, Action<UIApplication, MsmJob> job, Action<MsmJob> done)
        {
            var result = new MsmJob();
            DialogGuard.Arm(uiapp);
            try
            {
                job(uiapp, result);
            }
            catch (Exception error)
            {
                result.Error = error.ToString();
                result["exception"] = error;
            }
            finally
            {
                DialogGuard.Disarm();
            }
            result["dialogs"] = new List<string>(DialogGuard.Seen);
            try
            {
                done(result);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>
    /// The ExternalEvent the modeless window queues jobs on (JobHandler + ModelessRunner in msm_ops). Pending keeps the job behind
    /// the earlier request; only a refusal takes this job back out, and its callback is told.
    /// </summary>
    public sealed class MsmRunner : IExternalEventHandler
    {
        private readonly List<KeyValuePair<Action<UIApplication, MsmJob>, Action<MsmJob>>> queue =
            new List<KeyValuePair<Action<UIApplication, MsmJob>, Action<MsmJob>>>();

        public ExternalEvent Event;
        /// <summary>Revit has begun the work: the window's watchdog is for a request Revit has not started.</summary>
        public Action Started;

        public void Execute(UIApplication uiapp)
        {
            var jobs = queue.ToList();
            queue.Clear();
            if (Started != null)
            {
                try
                {
                    Started();
                }
                catch (Exception)
                {
                }
            }
            foreach (var pair in jobs) MsmOps.RunJob(uiapp, pair.Key, pair.Value);
        }

        public string GetName()
        {
            return "RevoBIM MEP System Manager";
        }

        /// <summary>Returns the request status as text.</summary>
        public string Run(Action<UIApplication, MsmJob> job, Action<MsmJob> done)
        {
            var entry = new KeyValuePair<Action<UIApplication, MsmJob>, Action<MsmJob>>(job, done);
            queue.Add(entry);
            ExternalEventRequest? status = null;
            try
            {
                status = Event.Raise();
            }
            catch (Exception)
            {
                status = null;
            }
            string text = status == null ? "None" : status.ToString();
            if (status == ExternalEventRequest.Accepted || status == ExternalEventRequest.Pending) return text;
            queue.Remove(entry);
            var result = new MsmJob { Error = "Revit did not accept the request (" + text + "). Close any open Revit dialog or command and try again." };
            done(result);
            return text;
        }
    }
}
