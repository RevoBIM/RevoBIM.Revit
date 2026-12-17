using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FabResize;
using RevoBIM.Tools.FabTools;
using RevoBIM.UI.FabTools;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.FabResize
{
    /// <summary>FAB Resize / Change Service: the new service and palette, the new size for each size found, then apply and rejoin.</summary>
    public sealed class FrsWindow : FabWindow
    {
        private readonly FabSettings _s;
        private readonly List<FabricationService> _services;
        private readonly CheckBox _doService;
        private readonly ComboBox _service, _palette;
        private readonly List<FrsSize> _sizes;
        private readonly List<TextBox> _newSizes = new List<TextBox>();
        private readonly TextBox _rejoin;

        private FrsWindow(UIApplication uiapp, List<FabricationService> services, List<FrsSize> sizes, int count)
            : base(FrsCore.Tool, count + " fabrication part(s). Change the service, the straight sizes, or both; broken joints are rejoined after.",
                   "FabResize", FrsCore.Version, 560, uiapp)
        {
            _s = new FabSettings(FrsCore.SettingsFile, "rejoin_mm", "25");
            _services = services;
            _sizes = sizes;
            Heading("Service");
            _doService = Check("Change the service to", false);
            _service = Combo(services.Select(s => s.Name), _s.Get("service"));
            Row("   service", _service);
            _palette = Combo(Array.Empty<string>());
            Row("   palette", _palette);
            _service.SelectionChanged += (o, e) => { FillPalettes(); _doService.IsChecked = true; };
            FillPalettes();

            Heading("Straight sizes");
            if (sizes.Count == 0) Note("No straights found in the selection.");
            foreach (FrsSize z in sizes)
            {
                TextBox tb = Box("", 120);
                _newSizes.Add(tb);
                Row(z.Label + "  to", tb);
            }
            Note("Leave a size empty to keep it. Rectangular and oval as width x depth (500x300), round as the diameter (315), in mm.");

            Heading("After");
            _rejoin = Box(_s.Get("rejoin_mm"));
            Row("Rejoin ends apart by up to (mm)", _rejoin);

            AddButton("Apply", true, (o, e) => Ok());
            AddButton("Cancel", false, (o, e) => Close());
        }

        private void FillPalettes()
        {
            _palette.Items.Clear();
            FabricationService s = _service.SelectedIndex >= 0 ? _services[_service.SelectedIndex] : null;
            int n = 1;
            try { if (s != null) n = Math.Max(1, s.PaletteCount); } catch (Exception) { }
            for (int i = 0; i < n; i++) _palette.Items.Add(s == null ? "-" : Fab.PaletteName(s, i));
            if (_palette.Items.Count > 0) _palette.SelectedIndex = 0;
        }

        public static void Run(UIApplication uiapp)
        {
            UIDocument uidoc = uiapp.ActiveUIDocument;
            Document doc = uidoc.Document;
            List<FabricationPart> sel = Fab.Selected(uidoc, p => !Fab.IsHanger(p));
            if (sel.Count == 0) sel = Fab.PickMany(uidoc, p => !Fab.IsHanger(p), "FAB Resize / Change Service: select the parts to change, then Finish");
            if (sel.Count == 0) return;
            var log = new FabLog(FrsCore.DebugFile, FrsCore.Tool, FrsCore.Version);
            var ids = new HashSet<ElementId>(sel.Select(p => p.Id));
            log.Write("selection: " + ids.Count);
            List<FabricationService> services = Fab.Services(doc);
            List<FrsSize> sizes = FrsCore.Sizes(doc, ids, log);
            var w = new FrsWindow(uiapp, services, sizes, ids.Count);
            if (w.ShowDialog() != true) return;

            for (int i = 0; i < sizes.Count; i++) sizes[i].NewText = w._newSizes[i].Text.Trim();
            foreach (FrsSize z in sizes.Where(z => z.NewText.Length > 0))
            {
                double a, b;
                if (!FrsCore.ParseSize(z.NewText, z.Round, out a, out b))
                {
                    TaskDialog.Show("RevoBIM " + FrsCore.Tool, "'" + z.NewText + "' for " + z.Label + " is not a size. Use 500x300, or 315 for round.");
                    return;
                }
            }
            int? serviceId = null;
            if (w._doService.IsChecked == true && w._service.SelectedIndex >= 0)
            {
                serviceId = services[w._service.SelectedIndex].ServiceId;
                w._s.Set("service", services[w._service.SelectedIndex].Name);
            }
            if (serviceId == null && !sizes.Any(z => z.NewText.Length > 0))
            {
                TaskDialog.Show("RevoBIM " + FrsCore.Tool, "Nothing to change: tick Change the service, or give a new size.");
                return;
            }
            double rejoin = Num(w._rejoin, 25);
            w._s.Set("rejoin_mm", rejoin);
            w._s.Save();

            FrsResult r = FrsCore.Apply(doc, ids, serviceId, Math.Max(0, w._palette.SelectedIndex), sizes, rejoin, log);
            List<ElementId> live = r.Problems.Where(id => doc.GetElement(id) != null).ToList();
            if (live.Count > 0) uidoc.Selection.SetElementIds(live);
            TaskDialog.Show("RevoBIM " + FrsCore.Tool,
                "Revit's change: " + r.Outcome + ".\n" +
                (r.Failed > 0 ? r.Failed + " part(s) had no match in the service or could not be connected.\n" : "") +
                (r.NotChanged > 0 ? r.NotChanged + " straight(s) were not changed (no part or size out of range).\n" : "") +
                r.Rejoined + " joint(s) rejoined afterwards." +
                (r.StillOpen > 0 ? "\n" + r.StillOpen + " pair(s) of ends are still apart." : "") +
                (live.Count > 0 ? "\n\nThe parts with problems are selected." : "") + "\n\nDetails: " + log.Path_);
        }
    }
}
