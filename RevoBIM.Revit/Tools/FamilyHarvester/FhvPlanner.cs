using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace RevoBIM.Tools.FamilyHarvester
{
    /// <summary>
    /// One-way mirror: the container model is the truth. Every family gets exactly one file at
    /// Discipline\[System Families\]Category\Family.rfa; anything else in the repository (backups, copies, families no
    /// longer in the model, files in the wrong folder) is
    /// planned for deletion. Only the ticked families are published; an unticked family's file and manifest entry are kept
    /// as they are. No Revit references.
    /// </summary>
    public static class MirrorPlanner
    {
        public static HarvestPlan Build(IList<SourceFamily> sources, Manifest previous, string repositoryRoot, bool forceAll,
            double largeDeleteFraction)
        {
            var plan = new HarvestPlan();
            StringComparer cmp = StringComparer.OrdinalIgnoreCase;

            var prevByPath = new Dictionary<string, FamilyRecord>(cmp);
            var prevByName = new Dictionary<string, FamilyRecord>(cmp);
            foreach (FamilyRecord r in previous?.Families ?? new List<FamilyRecord>())
            {
                if (!string.IsNullOrEmpty(r.RelativePath) && !prevByPath.ContainsKey(r.RelativePath)) prevByPath[r.RelativePath] = r;
                if (!string.IsNullOrEmpty(r.Name) && !prevByName.ContainsKey(r.Name)) prevByName[r.Name] = r;
            }

            Dictionary<string, long> onDisk = ScanRepository(repositoryRoot, plan.Warnings);
            var sourceNames = new HashSet<string>(sources.Select(s => s.Name), cmp);
            var planned = new HashSet<string>(cmp);

            // ---- families in the model ---------------------------------------------------------------
            foreach (SourceFamily src in sources.OrderBy(s => s.Category, cmp).ThenBy(s => s.Name, cmp))
            {
                if (!planned.Add(src.RelativePath))
                {
                    plan.Warnings.Add("Two families map to \"" + src.RelativePath + "\"; \"" + src.Name +
                                      "\" was left out. Rename one of them in the container model.");
                    continue;
                }

                bool samePath = prevByPath.TryGetValue(src.RelativePath, out FamilyRecord prev);
                if (!samePath) prevByName.TryGetValue(src.Name, out prev); // category moved: keep its history

                if (!src.Checked)
                {
                    // Not ticked: not published, and what the repository already holds of it is left exactly as it is.
                    if (prev != null && !string.IsNullOrEmpty(prev.RelativePath))
                    {
                        planned.Add(prev.RelativePath);
                        if (onDisk.TryGetValue(prev.RelativePath, out long kept))
                            plan.Items.Add(new PlanItem
                            {
                                Action = PlanAction.Unchanged,
                                RelativePath = prev.RelativePath,
                                Source = src,
                                Previous = prev,
                                NewVersion = prev.Version,
                                ExistingSizeBytes = kept,
                                Reason = "Not ticked",
                            });
                    }
                    continue;
                }

                bool exists = onDisk.TryGetValue(src.RelativePath, out long size);
                bool sameContent = prev != null && string.Equals(prev.Fingerprint, src.Fingerprint, StringComparison.Ordinal);

                var item = new PlanItem
                {
                    RelativePath = src.RelativePath,
                    Source = src,
                    Previous = prev,
                    ExistingSizeBytes = exists ? size : -1,
                };

                if (!exists)
                {
                    item.Action = PlanAction.Add;
                    item.NewVersion = prev == null ? PathRules.FirstVersion
                        : sameContent ? prev.Version
                        : PathRules.NextVersion(prev.Version, true);
                    item.Reason = prev == null ? "New family"
                        : !samePath && !cmp.Equals(prev.Category, src.Category) ? "Category changed (was " + prev.Category + ")"
                        : !samePath ? "Folder changed (was " + Path.GetDirectoryName(prev.RelativePath) + ")"
                        : "Missing from repository";
                }
                else if (sameContent && samePath && !forceAll)
                {
                    item.Action = PlanAction.Unchanged;
                    item.NewVersion = prev.Version;
                    item.Reason = "";
                }
                else
                {
                    item.Action = PlanAction.Update;
                    if (prev == null) { item.NewVersion = PathRules.FirstVersion; item.Reason = "Not in manifest"; }
                    else if (!sameContent) { item.NewVersion = PathRules.NextVersion(prev.Version, true); item.Reason = "Changed in model"; }
                    else { item.NewVersion = PathRules.NextVersion(prev.Version, false); item.Reason = "Republish (forced)"; }
                }

                plan.Items.Add(item);
            }

            // ---- everything else on disk goes --------------------------------------------------------
            int deletes = 0;
            foreach (KeyValuePair<string, long> kv in onDisk.OrderBy(k => k.Key, cmp))
            {
                if (planned.Contains(kv.Key)) continue;

                prevByPath.TryGetValue(kv.Key, out FamilyRecord prev);
                string file = Path.GetFileName(kv.Key);

                string reason;
                if (PathRules.IsRevitBackup(file)) reason = "Revit backup copy";
                else if (!file.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase)) reason = "Not a family file";
                else if (prev != null && sourceNames.Contains(prev.Name)) reason = "Moved to another folder";
                else if (sourceNames.Contains(Path.GetFileNameWithoutExtension(file))) reason = "Wrong folder";
                else reason = "Not in model";

                plan.Items.Add(new PlanItem
                {
                    Action = PlanAction.Delete,
                    RelativePath = kv.Key,
                    Previous = prev,
                    ExistingSizeBytes = kv.Value,
                    Reason = reason,
                });
                deletes++;
            }

            // ---- safety warnings ---------------------------------------------------------------------
            int filesOnDisk = onDisk.Count;
            if (sources.Count == 0)
                plan.Warnings.Add("No editable loadable families were found in the model. Every file in the repository would be deleted.");
            else if (!ManifestStore.Exists(repositoryRoot) && filesOnDisk > 0)
                plan.Warnings.Add("This folder has no " + ManifestStore.FileName + ", so it has never been harvested into. " +
                                  deletes + " existing file(s) not in the model will be deleted.");
            else if (filesOnDisk >= 10 && deletes > filesOnDisk * largeDeleteFraction)
                plan.Warnings.Add(deletes + " of " + filesOnDisk + " files in the repository would be deleted. " +
                                  "Check the right container model is open.");

            return plan;
        }

        private static Dictionary<string, long> ScanRepository(string root, List<string> warnings)
        {
            var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return result;

            string prefix = root.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            try
            {
                foreach (string full in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    string rel = full.Substring(prefix.Length);
                    if (PathRules.IsReserved(rel)) continue;

                    long size = 0;
                    try
                    {
                        var fi = new FileInfo(full);
                        if ((fi.Attributes & FileAttributes.Hidden) != 0 && (fi.Attributes & FileAttributes.System) != 0) continue;
                        size = fi.Length;
                    }
                    catch (Exception)
                    {
                        // still list it
                    }

                    result[rel] = size;
                }
            }
            catch (Exception ex)
            {
                warnings.Add("Could not read the whole repository: " + ex.Message);
            }
            return result;
        }
    }
}
