using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Tools.IfcExport;
using RevoBIM.Tools.ProSheets;

namespace RevoBIM.Tools.ModelCleanup
{
    /// <summary>
    /// IFC export - what a Model Cleanup template says about it. The views, the primary and the file names follow McuNwc's rules; the
    /// settings are Pro Sheets' own ifc.* values, kept on one line as JSON, so both tools offer the same setups and export the same way.
    /// </summary>
    public static class McuIfc
    {
        public const string OnKey = "export_ifc";
        public const string ViewsKey = "ifc_views";
        public const string PrimaryKey = "ifc_primary";
        /// <summary>Which setup the settings came from, for the list. The settings themselves are what is exported.</summary>
        public const string SetupKey = "ifc_setup";
        public const string SettingsKey = "ifc_settings";

        /// <summary>The settings most often changed. The rest come with the setup and are edited in Pro Sheets.</summary>
        public static readonly List<(string Key, string Label, string Tip)> Options = new List<(string, string, string)>
        {
            ("ifc.mep_classes", "Correct MEP classes", "Gives a proper IFC class to services categories that Revit exports as general proxies."),
            ("ifc.common_psets", "IFC common property sets", "The property sets the IFC standard defines for each class."),
            ("ifc.revit_psets", "Revit property sets", "Every Revit parameter. Makes much larger files."),
            ("ifc.type_properties", "Type properties on each element", "Puts the type's properties on its elements too."),
            ("ifc.base_quantities", "Base quantities", "Lengths, areas and volumes."),
            ("ifc.material_psets", "Material property sets", ""),
            ("ifc.visible_only", "Only elements visible in the view", "Off exports the whole model from every ticked view."),
            ("ifc.rooms_in_3d", "Rooms in 3D views", ""),
            ("ifc.export_2d", "2D plan view elements", ""),
            ("ifc.split_by_level", "Split walls, columns and ducts by level", ""),
            ("ifc.store_guid", "Store the IFC GUID on elements", "Writes a parameter to every exported element in the saved copy."),
        };

        public static (List<string> Views, string Primary) Selection(Dictionary<string, string> template)
        {
            return McuNwc.Normalise(McuCore.SplitRetain(template.Get(ViewsKey)), template.Get(PrimaryKey));
        }

        /// <summary>Every ifc.* value of a template. One that says nothing has the recommended setup.</summary>
        public static Dictionary<string, string> Settings(Dictionary<string, string> template)
        {
            Dictionary<string, string> values = IfcSetups.Defaults();
            string text = template.Get(SettingsKey);
            if (text.Length == 0) return values;
            try
            {
                foreach (var pair in IfcJson.Split(text)) values[pair.Key] = IfcJson.Unquote(pair.Value);
            }
            catch (FormatException error) { McuCore.Log("IFC settings in the template could not be read: " + error.Message); }
            return values;
        }

        public static string Store(Dictionary<string, string> values)
        {
            return IfcJson.Join(values.Where(p => p.Key.StartsWith("ifc.", StringComparison.Ordinal))
                                      .OrderBy(p => p.Key, StringComparer.Ordinal)
                                      .Select(p => new KeyValuePair<string, string>(p.Key, IfcJson.Quote(p.Value))));
        }

        /// <summary>The settings ready for one model: its own phase id for the phase's name, and an older file replaced.</summary>
        public static Dictionary<string, string> Profile(Document doc, Dictionary<string, string> template)
        {
            Dictionary<string, string> values = Settings(template);
            string id;
            values["ifc.phase_id"] = (PsModel.ReadPhases(doc) ?? new Dictionary<string, string>())
                .TryGetValue(values.Get("ifc.phase"), out id) ? id : "";
            values["out.overwrite"] = "1";
            return values;
        }

        public static string Extension(Dictionary<string, string> template) { return PsExport.IfcExtension(Settings(template)); }

        /// <summary>Reasons the export cannot run as set - empty when it can.</summary>
        public static List<string> Problems(Dictionary<string, string> template)
        {
            var output = new List<string>();
            if (McuCore.AsBool(template.Get(OnKey)) && Selection(template).Views.Count == 0)
                output.Add("IFC export is on, but no 3D view is ticked.");
            return output;
        }
    }
}
