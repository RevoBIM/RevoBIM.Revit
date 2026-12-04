using System.Collections.Generic;
using Autodesk.Revit.DB;

namespace RevoBIM.Tools.CalloutTo3D
{
    /// <summary>One callout in the table: everything the table and the run need. Port of the row dicts of c3d_model.callout_rows.</summary>
    public sealed class C3dRow
    {
        public View View;
        public ElementId Id;
        public long Key;
        public string Name = "";
        public string ParentName = "";
        public Level Level;
        public string LevelName = "";
        public double LevelMm;
        public double? NextLevelMm;
        public int Scale;
        public CropFrame Frame;
        public double[] SizeMm = { 0.0, 0.0 };
        public ViewSheet Sheet;
        public string SheetText = "";
        public string SheetNumber = "";
        public string Route = "";
        public bool Checked;
        public int XCount = 1;
        public int YCount = 1;
        public double DepthMm = 500.0;
        public string Group = "";
        public string Size = "A1";
        public bool FlipX;
        public bool FlipY;
        /// <summary>Per section overrides, keyed X1, Y2 ...</summary>
        public Dictionary<string, bool> Flips = new Dictionary<string, bool>();
        /// <summary>Cut positions dragged in the preview, as a fraction of the span, keyed X1, Y2 ...</summary>
        public Dictionary<string, double> Cuts = new Dictionary<string, double>();
        public double[] RangeMm;
        public bool IsCallout = true;
        public string Status = "";
        public string Note = "";
        /// <summary>"", "problem" or "done": what colours the row's text.</summary>
        public string State = "";
        /// <summary>The 3D box's bottom and top, model mm, worked out by the plan.</summary>
        public double[] Band;
        /// <summary>The sections' bottom and top, model mm.</summary>
        public double[] SectionBand;
        public string Abbrev = "";
    }

    /// <summary>A level, read once: its model Z in feet and in mm.</summary>
    public sealed class LevelInfo
    {
        public Level Level;
        public ElementId Id;
        public string Name = "";
        public double ZFt;
        public double ZMm;
    }

    /// <summary>A callout found by one of the routes, before it becomes a row.</summary>
    public sealed class FoundCallout
    {
        public View View;
        public View Parent;
        public string Route = "";
        public bool Unconfirmed;
    }

    /// <summary>What the callout scan says about itself: how many each route found, and how long each took.</summary>
    public sealed class ScanRoutes
    {
        public Dictionary<string, int> Counts = new Dictionary<string, int>
        {
            { "viewer", 0 }, { "reference", 0 }, { "marker", 0 }, { "type", 0 }, { "cropped", 0 },
        };
        public SortedDictionary<string, double> Ms = new SortedDictionary<string, double>();
        public string ElevationSource = "Elevation";
        public Dictionary<string, int> ElevationVotes = new Dictionary<string, int>();
        public int Lost;
    }

    /// <summary>A named element out of the model: a template, a type, a title block.</summary>
    public sealed class NamedItem
    {
        public Element Element;
        public ElementId Id;
        public string Name = "";
        /// <summary>A template's view type, a title block's family.</summary>
        public string Kind = "";
        public string Family = "";
        public string TypeName = "";
    }

    /// <summary>What was selected in Revit, as the views it points at.</summary>
    public sealed class SelectionTargets
    {
        public HashSet<long> Keys = new HashSet<long>();
        public HashSet<string> Names = new HashSet<string>();
        public int Count;
    }

    /// <summary>One view the run will make for a sheet group.</summary>
    public sealed class PlanView
    {
        public string Kind = "";
        public string Name = "";
        public C3dRow Row;
        public SectionSpec Spec;
    }

    /// <summary>One sheet the run will make: its callouts, views, names and notes. Port of the entries of c3d_ops.build_plan.</summary>
    public sealed class PlanGroup
    {
        public string Key = "";
        public List<C3dRow> Rows = new List<C3dRow>();
        public string LevelName = "";
        public string Abbrev = "";
        public string TemplateName = "";
        public string Size = "A1";
        public List<PlanView> Views = new List<PlanView>();
        public List<KeyValuePair<string, string>> Renames = new List<KeyValuePair<string, string>>();
        public List<string> Notes = new List<string>();
        public string SheetNumber = "";
        public string SheetName = "";
    }
}
