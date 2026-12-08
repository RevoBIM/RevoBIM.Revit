using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

// Nothing in this file, FhvFiles.cs or FhvPlanner.cs touches the Revit API, so a standalone Family Catalogue app can read
// the same manifest with the same classes.
namespace RevoBIM.Tools.FamilyHarvester
{
    /// <summary>One family in the repository, as written to manifest.json.</summary>
    [DataContract]
    public sealed class FamilyRecord
    {
        [DataMember(Order = 0)] public string Id { get; set; }            // stable across versions and category moves
        [DataMember(Order = 1)] public string Name { get; set; }
        [DataMember(Order = 2)] public string Category { get; set; }
        [DataMember(Order = 3)] public string RelativePath { get; set; }  // e.g. Duct Accessories\Damper.rfa
        [DataMember(Order = 4)] public string Version { get; set; }       // MAJOR.MINOR.PATCH
        [DataMember(Order = 5)] public string PublishedBy { get; set; }
        [DataMember(Order = 6)] public string PublishedOn { get; set; }   // ISO 8601, UTC
        [DataMember(Order = 7)] public string Fingerprint { get; set; }   // change detection, see FhvScanner
        [DataMember(Order = 8)] public string RevitVersion { get; set; }  // version the .rfa was saved in
        [DataMember(Order = 9)] public string SourceModel { get; set; }
        [DataMember(Order = 10)] public long SizeBytes { get; set; }
        [DataMember(Order = 11)] public List<string> Types { get; set; }
        [DataMember(Order = 12)] public string Discipline { get; set; }   // the first folder: Mechanical & Plumbing, Electrical ...
        [DataMember(Order = 13)] public bool SystemFamily { get; set; }   // filed under <Discipline>\System Families
    }

    /// <summary>manifest.json at the repository root.</summary>
    [DataContract]
    public sealed class Manifest
    {
        public const int CurrentSchema = 1;

        [DataMember(Order = 0)] public int SchemaVersion { get; set; } = CurrentSchema;
        [DataMember(Order = 1)] public string SourceModel { get; set; }
        [DataMember(Order = 2)] public string HarvestedBy { get; set; }
        [DataMember(Order = 3)] public string HarvestedOn { get; set; }
        [DataMember(Order = 4)] public string RevitVersion { get; set; }
        [DataMember(Order = 5)] public List<FamilyRecord> Families { get; set; } = new List<FamilyRecord>();
    }

    /// <summary>A loadable family found in the container model (a Revit-free copy of what matters).</summary>
    public sealed class SourceFamily
    {
        public string Name { get; set; }
        public string Category { get; set; }
        public string RelativePath { get; set; }
        public string Fingerprint { get; set; }
        public List<string> Types { get; set; } = new List<string>();

        /// <summary>The headings it is listed under (Transfer Single's disciplines); Fire Protection is under two.</summary>
        public List<string> Disciplines { get; set; } = new List<string>();
        /// <summary>Its category belongs to the System Families folder: left unticked by All.</summary>
        public bool IsSystem { get; set; }
        /// <summary>Ticked in the list: only ticked families are published. Nothing is ticked to start with.</summary>
        public bool Checked { get; set; }
        /// <summary>Its name starts with the excluded prefix (X_): listed, never ticked, never harvested.</summary>
        public bool Excluded { get; set; }
        /// <summary>Its name lacks the company prefix: flagged, and exported only when ticked in the review list.</summary>
        public bool OffPrefix { get; set; }
    }

    public enum PlanAction { Add, Update, Delete, Unchanged }

    public enum ItemStatus { Pending, Working, Done, Failed }

    public sealed class PlanItem
    {
        public PlanAction Action { get; set; }
        public string RelativePath { get; set; }
        public SourceFamily Source { get; set; }       // null for Delete
        public FamilyRecord Previous { get; set; }     // manifest entry before this run, if any
        public string NewVersion { get; set; }
        public long ExistingSizeBytes { get; set; }    // -1 when not in the repository yet
        public string Reason { get; set; }
        public ItemStatus Status { get; set; }
        public string Error { get; set; }
        public List<string> Notes { get; } = new List<string>();
        public FamilyRecord Result { get; set; }       // record written after a successful Add / Update
    }

    public sealed class HarvestPlan
    {
        public List<PlanItem> Items { get; } = new List<PlanItem>();
        public List<string> Warnings { get; } = new List<string>();
        public int Count(PlanAction action) => Items.Count(i => i.Action == action);
    }
}
