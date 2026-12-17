using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Tools.FamilyThumbnail;

namespace RevoBIM.Tools.FamilyHarvester
{
    /// <summary>
    /// Reads every editable loadable family in the container and fingerprints it from the project side (category, type
    /// names, every type parameter value) without opening it.
    ///
    /// Limitation: a geometry-only edit with no type parameter change is NOT detected. Use "Republish all" after one.
    /// </summary>
    internal static class FhvScanner
    {
        /// <summary>
        /// What a family's fingerprint is made of: its category, its type names and every type parameter value except the
        /// stamp parameters (they must not count as a change, or a Family Thumbnail batch run in the container would bump
        /// every version). Also fills types, when given.
        /// </summary>
        public static string FingerprintOf(Document doc, Family family, FtSettings thumb, List<string> types = null)
        {
            var stampNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                thumb.ParamCreator ?? "", thumb.ParamRevision ?? "", thumb.ParamDate ?? "",
            };
            string category = family.FamilyCategory != null ? family.FamilyCategory.Name : "Uncategorised";
            var lines = new List<string> { "category=" + category };
            foreach (ElementId id in family.GetFamilySymbolIds())
            {
                var symbol = doc.GetElement(id) as FamilySymbol;
                if (symbol == null) continue;

                if (types != null) types.Add(symbol.Name);
                lines.Add("type=" + symbol.Name);

                foreach (Parameter p in symbol.Parameters)
                {
                    string name = p.Definition?.Name;
                    if (string.IsNullOrEmpty(name) || stampNames.Contains(name)) continue;
                    lines.Add(symbol.Name + "|" + name + "=" + ValueOf(p));
                }
            }
            return PathRules.Fingerprint(lines);
        }

        public static List<SourceFamily> Scan(Document doc, FtSettings thumb, IDictionary<string, Family> byPath, List<string> skipped)
        {

            var result = new List<SourceFamily>();
            foreach (Family family in new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>())
            {
                try
                {
                    if (family.IsInPlace) continue;
                    if (!family.IsEditable) { skipped.Add(family.Name + " (not editable)"); continue; }

                    string category = family.FamilyCategory != null ? family.FamilyCategory.Name : "Uncategorised";
                    var types = new List<string>();
                    string fingerprint = FingerprintOf(doc, family, thumb, types);

                    types.Sort(StringComparer.OrdinalIgnoreCase);
                    bool isSystem;
                    List<string> disciplines = FhvGroups.Classify(family.FamilyCategory, out isSystem);
                    var src = new SourceFamily
                    {
                        Name = family.Name,
                        Category = category,
                        Disciplines = disciplines,
                        IsSystem = isSystem,
                        // a category under two headings (Fire Protection) is filed under the first
                        RelativePath = PathRules.RelativePathFor(disciplines.Count > 0 ? disciplines[0] : "", isSystem, category, family.Name),
                        Fingerprint = fingerprint,
                        Types = types,
                    };
                    result.Add(src);
                    if (!byPath.ContainsKey(src.RelativePath)) byPath[src.RelativePath] = family;
                }
                catch (Exception err)
                {
                    FtCore.Swallowed("harvester.scan.item", err);
                    skipped.Add("one family could not be read");
                }
            }
            return result;
        }

        /// <summary>Raw internal values, so project unit settings do not change the fingerprint.</summary>
        private static string ValueOf(Parameter p)
        {
            try
            {
                switch (p.StorageType)
                {
                    case StorageType.String: return p.AsString() ?? "";
                    case StorageType.Integer: return p.AsInteger().ToString(CultureInfo.InvariantCulture);
                    case StorageType.Double: return p.AsDouble().ToString("R", CultureInfo.InvariantCulture);
                    case StorageType.ElementId: return p.AsValueString() ?? ""; // the name, not the id number
                    default: return "";
                }
            }
            catch (Exception)
            {
                return "";
            }
        }
    }

    /// <summary>
    /// Holds one harvest: scan, plan, run each item, write the manifest. The container model is only read: a family is opened
    /// with EditFamily, stamped, given its thumbnail view by the Family Thumbnail engine, saved to a temp folder (so Revit
    /// leaves no backups in the repository) and copied in. Nothing is loaded back into the model.
    /// </summary>
    public sealed class FhvSession
    {
        private readonly UIApplication uiapp;
        private readonly Dictionary<string, Family> families = new Dictionary<string, Family>(StringComparer.OrdinalIgnoreCase);
        private List<SourceFamily> sources = new List<SourceFamily>();
        private FtSettings thumb;
        private string staging;

        public FhvSession(UIApplication uiapp, Document doc, FhvSettings settings)
        {
            this.uiapp = uiapp;
            Doc = doc;
            Settings = settings;
            thumb = FtSettings.Load();
        }

        public Document Doc { get; }
        public FhvSettings Settings { get; }
        public HarvestPlan Plan { get; private set; } = new HarvestPlan();
        public List<string> Skipped { get; } = new List<string>();
        public FtSettings Thumbnail { get { return thumb; } }
        /// <summary>Every editable loadable family of the model; the window ticks the ones to publish.</summary>
        public List<SourceFamily> Sources { get { return sources; } }

        public string UserName { get { return uiapp.Application.Username; } }
        public string RevitVersion { get { return uiapp.Application.VersionNumber; } }

        /// <summary>Family Thumbnail's settings may have been changed from the gear button.</summary>
        public void ReloadThumbnailSettings() { thumb = FtSettings.Load(); }

        // ---- before the window -------------------------------------------------------------------------

        public void Scan()
        {
            Skipped.Clear();
            families.Clear();
            sources = FhvScanner.Scan(Doc, thumb, families, Skipped);
            FhvCore.Log("scan: " + sources.Count + " family(ies), " + Skipped.Count + " skipped");
            ApplyNaming();
            // Revit's built-in families (curtain mullions, system panels) cannot be opened or saved: left out, not a warning.
            if (Skipped.Count > 0) FhvCore.Log("left out: " + string.Join(", ", Skipped));
        }

        /// <summary>Marks each family against the two prefixes in the settings; an excluded family loses its tick.</summary>
        public void ApplyNaming()
        {
            int excluded = 0, off = 0;
            foreach (SourceFamily s in sources)
            {
                s.Excluded = Settings.IsExcluded(s.Name);
                s.OffPrefix = !s.Excluded && FhvSettings.IsOffPrefix(thumb.CompanyPrefix, s.Name);
                if (s.Excluded) { s.Checked = false; excluded++; }
                if (s.OffPrefix) off++;
            }
            FhvCore.Log("naming: excluded prefix '" + Settings.ExcludePrefix + "' " + excluded + " family(ies) | company prefix '"
                        + thumb.CompanyPrefix + "' " + off + " without it");
        }

        /// <summary>Run again after the repository or "republish all" changes; no rescan needed.</summary>
        public void BuildPlan()
        {
            Manifest previous = ManifestStore.Load(Settings.RepositoryPath);
            planManifest = previous;
            Plan = MirrorPlanner.Build(sources, previous, Settings.RepositoryPath, Settings.ForceRepublishAll, Settings.LargeDeleteFraction);


            FhvCore.Log("plan: ticked " + sources.Count(s => s.Checked) + " of " + sources.Count + " | repository '" + Settings.RepositoryPath + "' manifest families " + previous.Families.Count + " force=" + Settings.ForceRepublishAll
                        + " | add " + Plan.Count(PlanAction.Add) + ", update " + Plan.Count(PlanAction.Update) + ", delete " + Plan.Count(PlanAction.Delete)
                        + ", unchanged " + Plan.Count(PlanAction.Unchanged));
            foreach (string warning in Plan.Warnings) FhvCore.Log("plan warning: " + warning);
        }

        // ---- the run (one item per timer tick, called by the window) -----------------------------------

        // ---- Revit's own prompts during a run ----------------------------------------------------------

        private RevoBIM.Helpers.DialogGuard dialogGuard;
        private bool quietHooked;
        private PlanItem current;
        private int resolved;
        private const int MaxResolvesPerFamily = 12;

        /// <summary>
        /// A family opened for publishing can raise Revit's own messages (remove references, delete constraints, warnings),
        /// each of which stops the run until it is clicked. With the tick on they are answered the way their default button
        /// would: warnings dismissed, errors resolved with Revit's default resolution, plain dialogs given OK. Each one is
        /// logged and noted on the family's row. They are answered for the published copy; the container model only changes when the family is loaded back into it (Settings.NoWriteBack off).
        /// </summary>
        private Manifest planManifest; // the library's list as it was when the plan was made

        private void HookPrompts(bool quiet)
        {
            if (!quiet) return;
            dialogGuard = new RevoBIM.Helpers.DialogGuard(uiapp, FhvCore.Log);
            try
            {
                uiapp.Application.FailuresProcessing += OnFailures;
                quietHooked = true;
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.hook_failures", err);
            }
        }

        private void UnhookPrompts()
        {
            if (dialogGuard != null) { dialogGuard.Dispose(); dialogGuard = null; }
            if (!quietHooked) return;
            quietHooked = false;
            try { uiapp.Application.FailuresProcessing -= OnFailures; }
            catch (Exception err) { FtCore.Swallowed("harvester.unhook_failures", err); }
        }

        private void OnFailures(object sender, Autodesk.Revit.DB.Events.FailuresProcessingEventArgs args)
        {
            try
            {
                FailuresAccessor accessor = args.GetFailuresAccessor();
                bool resolvedAny = false;
                foreach (FailureMessageAccessor failure in accessor.GetFailureMessages())
                {
                    string text = "";
                    try { text = failure.GetDescriptionText(); } catch (Exception) { }
                    if (failure.GetSeverity() == FailureSeverity.Warning)
                    {
                        accessor.DeleteWarning(failure);
                        FhvCore.Log("Revit warning dismissed: " + text);
                        continue;
                    }
                    if (resolved >= MaxResolvesPerFamily || !failure.HasResolutions())
                    {
                        FhvCore.Log("Revit error left to Revit: " + text);
                        continue;
                    }
                    string how = "";
                    try { how = failure.GetDefaultResolutionCaption(); } catch (Exception) { }
                    accessor.ResolveFailure(failure);
                    resolved++;
                    resolvedAny = true;
                    FhvCore.Log("Revit error answered with '" + how + "': " + text);
                    if (current != null) current.Notes.Add("Revit prompt answered '" + how + "': " + text);
                }
                if (resolvedAny) args.SetProcessingResult(FailureProcessingResult.ProceedWithCommit);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.on_failures", err);
            }
        }

        public void BeginRun(bool quiet = true)
        {
            WrittenBack = 0;
            FhvCore.Log("Revit prompts: " + (quiet ? "suppressed" : "shown"));
            staging = Path.Combine(Path.GetTempPath(), "RevoBIM_FamilyHarvester", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            ReloadThumbnailSettings();
            FtSettings s = HarvestSettings();
            FhvCore.Log("--- run start: staging " + staging + " | thumbnail view '" + s.ViewName + "' 3D " + s.D3View + " / " + s.D3Style + " / " + s.D3Detail
                        + " gradient=" + s.Gradient + " | 2D type images for " + (Settings.TypeImageFamilies == null ? 0 : Settings.TypeImageFamilies.Count) + " ticked families | write back to the model " + (Settings.NoWriteBack ? "off" : "on") + " | parameters " + s.ParamCreator + ", " + s.ParamRevision + ", " + s.ParamDate);
            HookPrompts(quiet); // these two last: nothing after them can throw and leave the prompts answered or the canvas changed
            WhiteCanvas();
        }

        // ---- a white canvas for the run -----------------------------------------------------------------
        // The stored preview and the catalogue image are drawn on Revit's canvas: with the dark canvas theme they come out
        // dark, and black lines are drawn white. For the run the canvas goes to the light theme with a white background;
        // EndRun puts back what the user had.

        private bool canvasChanged;
        private Autodesk.Revit.UI.UITheme? canvasTheme;
        private Color canvasColour;

        private void WhiteCanvas()
        {
            canvasChanged = true;
            canvasTheme = null;
            canvasColour = null;
            try
            {
                Autodesk.Revit.UI.UITheme theme = RevoBIM.Helpers.RevitCompat.CanvasTheme();
                if (theme != Autodesk.Revit.UI.UITheme.Light && RevoBIM.Helpers.RevitCompat.SetCanvasTheme(Autodesk.Revit.UI.UITheme.Light))
                    canvasTheme = theme;
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.canvas_theme", err);
            }
            try
            {
                Color now = uiapp.Application.BackgroundColor;
                if (now.Red != 255 || now.Green != 255 || now.Blue != 255)
                {
                    uiapp.Application.BackgroundColor = new Color(255, 255, 255);
                    canvasColour = now;
                }
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.canvas_colour", err);
            }
            FhvCore.Log("canvas for the run: white" + (canvasTheme.HasValue ? " (theme was " + canvasTheme.Value + ")" : "")
                        + (canvasColour != null ? " (background was " + canvasColour.Red + "," + canvasColour.Green + "," + canvasColour.Blue + ")" : "")
                        + (!canvasTheme.HasValue && canvasColour == null ? " already" : ""));
        }

        private void RestoreCanvas()
        {
            if (!canvasChanged) return;
            canvasChanged = false;
            try
            {
                if (canvasTheme.HasValue) RevoBIM.Helpers.RevitCompat.SetCanvasTheme(canvasTheme.Value);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.canvas_theme_restore", err);
            }
            try
            {
                // after the theme: changing the theme can reset the colour, and a colour the user chose comes back last
                if (canvasColour != null) uiapp.Application.BackgroundColor = canvasColour;
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.canvas_colour_restore", err);
            }
            FhvCore.Log("canvas put back");
        }

        /// <summary>
        /// Family Thumbnail's settings as the harvest uses them: no image files, the stamp always written, and everything that
        /// clutters a thumbnail hidden whatever Settings says (connectors first of all). Voids, host and imported elements
        /// follow Settings.
        /// </summary>
        private FtSettings HarvestSettings()
        {
            FtSettings s = FtSettings.Parse(thumb.Serialise());
            s.ExportImages = false;
            s.FillParams = true;
            s.HideConnectors = true;
            s.HideDimensions = true;
            s.HideRefPoints = true;
            s.HideRefLines = true;
            s.HideRefPlanes = true;
            s.HideTextNotes = true;
            s.HideInvisibleLines = true;
            s.HideFlipControls = true;
            s.HideRoomCalcPoints = true;
            s.WhiteBackground = true; // a white canvas behind the family unless Settings asks for a gradient
            return s;
        }

        public void Execute(PlanItem item)
        {
            string full = Path.Combine(Settings.RepositoryPath, item.RelativePath);
            current = item;
            resolved = 0;
            try
            {
                switch (item.Action)
                {
                    case PlanAction.Add:
                    case PlanAction.Update:
                        Family family;
                        if (!families.TryGetValue(item.RelativePath, out family) || !family.IsValidObject)
                            throw new InvalidOperationException("The family is no longer in the model.");

                        string staged = Publish(family, item);
                        FileOps.CopyInto(staged, full);
                        item.ExistingSizeBytes = new FileInfo(full).Length;
                        item.Result = Record(item, full);
                        PublishThumb(item, staged + ".png");
                        PublishTypeImages(item, staged + TypeImageSuffix);
                        try { File.Delete(staged); } catch (Exception) { /* the staging folder goes at the end anyway */ }
                        break;

                    case PlanAction.Delete:
                        FileOps.Delete(full);
                        string gone = PathRules.ThumbPathFor(item.Previous?.Id);
                        if (gone != null) FileOps.Delete(Path.Combine(Settings.RepositoryPath, gone));
                        string goneTypes = PathRules.TypeImageFolder(item.Previous?.Id);
                        if (goneTypes != null) FileOps.TryDeleteFolder(Path.Combine(Settings.RepositoryPath, goneTypes));
                        break;
                }
                item.Status = ItemStatus.Done;
            }
            catch (Exception ex)
            {
                item.Status = ItemStatus.Failed;
                item.Error = ex.Message;
                FhvCore.Log("item error: " + ex);
            }
            FhvCore.Log(item.Action + " '" + item.RelativePath + "' " + (item.NewVersion ?? "") + ": " + item.Status
                        + (item.Error == null ? "" : " " + item.Error) + (item.Notes.Count == 0 ? "" : " | " + string.Join("; ", item.Notes)));
        }

        /// <summary>Opens the family, stamps it, prepares the thumbnail view and saves it to the staging folder with that view as its preview.</summary>
        private string Publish(Family family, PlanItem item)
        {
            string staged = Path.Combine(staging, item.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(staged));
            if (File.Exists(staged)) File.Delete(staged);

            Document fd = null;
            try
            {
                fd = Doc.EditFamily(family);
                ElementId previewId = null;
                FtResult update = null;
                try
                {
                    update = FtRevit.UpdateDocument(fd, null, HarvestSettings(), item.NewVersion);
                    item.Notes.AddRange(update.Notes);
                    if (!update.Ok && update.Message.Length > 0) item.Notes.Add(update.Message);
                    previewId = update.PreviewViewId;
                }
                catch (Exception err)
                {
                    // a family that cannot take a thumbnail view is still published
                    FtCore.Swallowed("harvester.thumbnail", err);
                    item.Notes.Add("thumbnail not prepared: " + err.Message);
                }
                if (previewId == null) item.Notes.Add("no thumbnail view; Revit's default preview kept");

                // A 2D plan image of every type, set as its Type Image. Before the save, so the family file carries them.
                // Only for the families whose 2D box is ticked on the first page.
                if (item.Source != null && item.Source.TypeImages)
                {
                    try
                    {
                        FhvTypeImages.Run(fd, staged + TypeImageSuffix, family.Name, HarvestSettings(), item.Notes);
                    }
                    catch (Exception err)
                    {
                        // a family that cannot take type images is still published
                        FtCore.Swallowed("harvester.type_images", err);
                        item.Notes.Add("no 2D type images: " + err.Message);
                    }
                }
                FtRevit.SaveWithPreview(fd, staged, previewId, true);

                // The catalogue's own image, from the same view. After the save, so a failure here cannot cost the family.
                if (previewId != null)
                {
                    try
                    {
                        FtRevit.ExportViewPng(fd, previewId, HarvestSettings(), PathRules.ThumbPixels, staged + ".png");
                    }
                    catch (Exception err)
                    {
                        FtCore.Swallowed("harvester.catalogue_image", err);
                        item.Notes.Add("no " + PathRules.ThumbPixels + " px catalogue image (" + err.Message + "); the catalogue shows the 128 px preview");
                    }
                }

                // Last: the family as it was just published goes back into the model, which stays the master copy.
                if (!Settings.NoWriteBack) WriteBack(fd, family, item, update);
            }
            finally
            {
                if (fd != null)
                {
                    try { fd.Close(false); }
                    catch (Exception err) { FtCore.Swallowed("harvester.close", err); }
                }
            }
            return staged;
        }

        /// <summary>How many families this run loaded back into the model.</summary>
        public int WrittenBack { get; private set; }

        /// <summary>
        /// Loads the published family back over the model's own, so the model carries what the harvest wrote: the version,
        /// creator and date, the thumbnail view and the type images. The family's fingerprint is then read again from the
        /// model, so the next Compare does not see this as a change. A failure costs nothing but the write-back: the family
        /// is already saved for the repository.
        /// </summary>
        private void WriteBack(Document fd, Family family, PlanItem item, FtResult update)
        {
            try
            {
                Family loaded = fd.LoadFamily(Doc, new FtLoadOptions());
                if (loaded == null || !loaded.IsValidObject) loaded = family.IsValidObject ? family : null;
                if (loaded == null) throw new InvalidOperationException("Revit did not load it");
                if (update != null) FtRevit.ApplyToLoadedFamily(Doc, loaded, update.Applied, item.Notes);
                families[item.RelativePath] = loaded;
                if (item.Source != null) item.Source.Fingerprint = FhvScanner.FingerprintOf(Doc, loaded, thumb);
                WrittenBack++;
                FhvCore.Log("written back to the model: " + loaded.Name);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.write_back", err);
                item.Notes.Add("not written back to the model: " + err.Message);
            }
        }

        /// <summary>
        /// Copies the family's catalogue image into the repository as _catalogue\thumbs\&lt;Id&gt;.png. When none was made this
        /// time, an older image of the family is removed: it would show the family as it was.
        /// </summary>
        private void PublishThumb(PlanItem item, string stagedPng)
        {
            string relative = PathRules.ThumbPathFor(item.Result?.Id);
            if (relative == null) return;
            string full = Path.Combine(Settings.RepositoryPath, relative);
            try
            {
                if (File.Exists(stagedPng) && new FileInfo(stagedPng).Length > 0)
                {
                    FileOps.CopyInto(stagedPng, full);
                    FhvCore.Log("catalogue image: " + relative + " " + new FileInfo(full).Length + " bytes");
                }
                else
                {
                    FileOps.Delete(full);
                }
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.publish_thumb", err);
                item.Notes.Add("catalogue image not copied: " + err.Message);
            }
            finally
            {
                try { File.Delete(stagedPng); } catch (Exception) { /* the staging folder goes at the end anyway */ }
            }
        }

        /// <summary>The staging folder of a family's type images sits beside its staged file under this suffix.</summary>
        private const string TypeImageSuffix = ".types";

        /// <summary>
        /// The family's 2D type images into the repository as _catalogue\types\&lt;Id&gt;\&lt;type&gt;.png. What was there before goes
        /// first: a type renamed or removed, or images switched off, must not leave an old picture behind.
        /// </summary>
        private void PublishTypeImages(PlanItem item, string stagedFolder)
        {
            string relative = PathRules.TypeImageFolder(item.Result?.Id);
            if (relative == null) return;
            string full = Path.Combine(Settings.RepositoryPath, relative);
            try
            {
                string[] fresh = Directory.Exists(stagedFolder) ? Directory.GetFiles(stagedFolder, "*.png") : Array.Empty<string>();
                var keep = new HashSet<string>(fresh.Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase);
                if (Directory.Exists(full))
                    foreach (string old in Directory.GetFiles(full, "*.png"))
                        if (!keep.Contains(Path.GetFileName(old))) FileOps.Delete(old);
                foreach (string file in fresh) FileOps.CopyInto(file, Path.Combine(full, Path.GetFileName(file)));
                if (fresh.Length > 0) FhvCore.Log("type images: " + fresh.Length + " into " + relative);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.publish_type_images", err);
                item.Notes.Add("2D type images not copied: " + err.Message);
            }
            finally
            {
                FileOps.TryDeleteFolder(stagedFolder);
            }
        }

        /// <summary>Type image folders of families that are no longer in the manifest.</summary>
        private static void PruneTypeImages(string repo, Manifest manifest)
        {
            try
            {
                string folder = Path.Combine(repo, PathRules.TypeImageRoot());
                if (!Directory.Exists(folder)) return;
                var keep = new HashSet<string>(manifest.Families.Where(f => !string.IsNullOrEmpty(f.Id)).Select(f => PathRules.SafeName(f.Id)),
                                               StringComparer.OrdinalIgnoreCase);
                int removed = 0;
                foreach (string dir in Directory.GetDirectories(folder))
                {
                    if (keep.Contains(Path.GetFileName(dir))) continue;
                    foreach (string file in Directory.GetFiles(dir, "*.png")) FileOps.Delete(file);
                    removed++;
                }
                if (removed > 0) FhvCore.Log("type image folders emptied (family gone): " + removed);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.prune_type_images", err);
            }
        }

        /// <summary>Catalogue images of families that are no longer in the manifest.</summary>
        private static void PruneThumbs(string repo, Manifest manifest)
        {
            try
            {
                string folder = Path.Combine(repo, PathRules.ThumbFolder());
                if (!Directory.Exists(folder)) return;
                var keep = new HashSet<string>(manifest.Families.Select(f => PathRules.ThumbPathFor(f.Id)).Where(p => p != null).Select(Path.GetFileName),
                                               StringComparer.OrdinalIgnoreCase);
                int removed = 0;
                foreach (string file in Directory.GetFiles(folder, "*.png"))
                {
                    if (keep.Contains(Path.GetFileName(file))) continue;
                    FileOps.Delete(file);
                    removed++;
                }
                if (removed > 0) FhvCore.Log("catalogue images removed (family gone): " + removed);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("harvester.prune_thumbs", err);
            }
        }

        /// <summary>Writes the manifest for what is actually on disk now (also after Stop).</summary>
        public string EndRun(bool stopped)
        {
            string repo = Settings.RepositoryPath;
            try
            {
                var manifest = new Manifest
                {
                    SourceModel = Doc.Title,
                    HarvestedBy = UserName,
                    HarvestedOn = DateTime.UtcNow.ToString("o"),
                    RevitVersion = RevitVersion,
                };

                foreach (PlanItem item in Plan.Items)
                {
                    string full = Path.Combine(repo, item.RelativePath);
                    bool there = File.Exists(full);

                    switch (item.Action)
                    {
                        case PlanAction.Unchanged:
                            if (item.Previous != null && there) manifest.Families.Add(WithSize(item.Previous, full));
                            break;

                        case PlanAction.Add:
                        case PlanAction.Update:
                            if (item.Status == ItemStatus.Done && item.Result != null)
                                manifest.Families.Add(item.Result);
                            else if (there && item.Previous != null &&
                                     string.Equals(item.Previous.RelativePath, item.RelativePath, StringComparison.OrdinalIgnoreCase))
                                manifest.Families.Add(WithSize(item.Previous, full)); // the old file is still in place
                            break;

                        case PlanAction.Delete:
                            if (there && item.Previous != null) manifest.Families.Add(item.Previous); // the delete failed or never ran
                            break;
                    }
                }

                manifest.Families.Sort((a, b) =>
                {
                    int c = string.Compare(a.Category, b.Category, StringComparison.OrdinalIgnoreCase);
                    return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });

                // The Family Catalogue app writes groups, tags and hidden flags into the same file, perhaps while this run was
                // going: read it again now and keep that part.
                // Another program may be writing it at that moment, so it is tried again, and the plan's copy is kept if it never opens.
                Manifest live = null;
                for (int attempt = 0; attempt < 4 && live == null; attempt++)
                {
                    try { live = ManifestStore.Load(repo); }
                    catch (Exception err)
                    {
                        FtCore.Swallowed("harvester.keep_catalogue", err);
                        System.Threading.Thread.Sleep(400);
                    }
                }
                if ((live ?? planManifest) != null) manifest.TakeCatalogueFrom(live ?? planManifest);

                ManifestStore.Save(repo, manifest);
                PruneThumbs(repo, manifest);
                PruneTypeImages(repo, manifest);
                FileOps.RemoveEmptyFolders(repo);

                string summary = Summary(stopped);
                ManifestStore.AppendLog(repo, DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "  " + UserName + "  " + Doc.Title + "  " + summary);
                FhvCore.Log("run end: " + summary + " | manifest families " + manifest.Families.Count);
                return summary;
            }
            finally
            {
                current = null;
                UnhookPrompts();
                RestoreCanvas();
                FileOps.TryDeleteFolder(staging);
            }
        }

        // ---- helpers -----------------------------------------------------------------------------------

        private FamilyRecord Record(PlanItem item, string full)
        {
            SourceFamily src = item.Source;
            return new FamilyRecord
            {
                Id = item.Previous?.Id ?? Guid.NewGuid().ToString("N"),
                Name = src.Name,
                Category = src.Category,
                RelativePath = item.RelativePath,
                Version = item.NewVersion,
                PublishedBy = UserName,
                PublishedOn = DateTime.UtcNow.ToString("o"),
                Fingerprint = src.Fingerprint,
                RevitVersion = RevitVersion,
                SourceModel = Doc.Title,
                SizeBytes = new FileInfo(full).Length,
                Types = new List<string>(src.Types),
                Discipline = src.Disciplines.Count > 0 ? src.Disciplines[0] : "",
                SystemFamily = src.IsSystem,
            };
        }

        private static FamilyRecord WithSize(FamilyRecord r, string full)
        {
            try { r.SizeBytes = new FileInfo(full).Length; }
            catch (Exception) { /* keep the old size */ }
            return r;
        }

        private string Summary(bool stopped)
        {
            Func<PlanAction, int> done = a => Plan.Items.Count(i => i.Action == a && i.Status == ItemStatus.Done);
            int failed = Plan.Items.Count(i => i.Status == ItemStatus.Failed);
            int notRun = Plan.Items.Count(i => i.Action != PlanAction.Unchanged && i.Status == ItemStatus.Pending);

            string s = "Added " + done(PlanAction.Add) + ", updated " + done(PlanAction.Update) + ", deleted " + done(PlanAction.Delete)
                       + ", unchanged " + Plan.Count(PlanAction.Unchanged);
            if (failed > 0) s += ", failed " + failed;
            if (stopped && notRun > 0) s += ". Stopped with " + notRun + " not run";
            s += ".";
            if (WrittenBack > 0) s += " " + WrittenBack + (WrittenBack == 1 ? " family" : " families") + " updated in the model: save the model.";
            return s;
        }
    }
}
