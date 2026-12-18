using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using RevoBIM.Tools.IfcToRevit;
using RevoBIM.Tools.ModelCleanup;

namespace RevoBIM.Tools.CoordScape
{
    /// <summary>
    /// CoordScape: the active 3D view, live in the RevoBIM Revit Viewer, the way Enscape keeps its own window in step with Revit.
    ///
    /// The live model is cut into parts, by model (the host or a link) and category, and a big category into shares of about
    /// <see cref="PartSize"/> elements. Each part is a scene file of its own (I2rScene.cs). An update:
    ///  1. scans the view (CustomExporter, every element skipped, so nothing is drawn): exactly what the view shows now, links included;
    ///  2. marks a part changed when one of its elements was changed in the model since (DocumentChanged), has come into the view or gone out of it;
    ///     everything when the view's detail level, section box or phase changed, or a material did;
    ///  3. has Revit draw only the elements of the changed parts, all others skipped, and writes each changed part to a new file;
    ///  4. writes the live file (CsLive.cs), which the viewer watches: it loads only the parts whose file is new, and drops those gone.
    /// A move of the camera alone draws nothing: the viewer is only told where to look.
    /// Not in the pyRevit original.
    /// </summary>
    internal sealed class CsSession
    {
        internal const string Version = "1.12.0";
        internal const string Title = "CoordScape";
        private const int PartSize = 2500;

        private static readonly List<CsSession> Sessions = new List<CsSession>();
        private static bool hooked;

        private sealed class Part
        {
            internal int Index;
            internal string File = "";
            internal int Count;
            internal HashSet<string> Members = new HashSet<string>();
        }

        internal readonly Document Doc;
        private readonly string id = Guid.NewGuid().ToString("N").Substring(0, 8);
        private readonly string live;
        private readonly Dictionary<string, Part> parts = new Dictionary<string, Part>();
        private readonly Dictionary<string, int> buckets = new Dictionary<string, int>();
        private readonly Dictionary<string, string> partOf = new Dictionary<string, string>();
        private readonly HashSet<long> changed = new HashSet<long>();
        private readonly HashSet<string> keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool everything = true, links;
        private string fingerprint = "";
        private int update, made;
        private double[] origin;
        private Process viewer;
        private FileSystemWatcher asked;
        private ExternalEvent askEvent;
        internal ElementId LastView = ElementId.InvalidElementId;
        /// <summary>The live file as last written: a camera move or an answer to the viewer writes it again with the parts as they are.</summary>
        private CsLive last;
        /// <summary>Auto Sync: every change goes to the viewer by itself, once Revit is idle.</summary>
        private bool auto, pending;
        /// <summary>A RevoBIM tool was started from the viewer: its change goes to the viewer by itself, once, as Auto Sync would send it.</summary>
        private bool runOnce, ranTold;
        private DateTime runAt;
        private DateTime changedAt;
        private string lastLook = "";
        /// <summary>Said once in the next live file: a section box that could not be changed.</summary>
        private string note = "";
        private static bool idling;

        /// <summary>The DWG linework and point clouds of the view (CoordScape 1.12).</summary>
        private readonly CsExtras extras;

        private CsSession(Document doc)
        {
            Doc = doc;
            live = CsLive.FileOf(id);
            extras = new CsExtras(doc, id, Log);
        }

        // ============================================================ the sessions

        /// <summary>The model's session, begun the first time.</summary>
        internal static CsSession For(UIApplication uiapp, Document doc)
        {
            CsSession one = Sessions.FirstOrDefault(s => s.Doc.IsValidObject && s.Doc.Equals(doc));
            if (one != null) return one;
            Sessions.RemoveAll(s => !s.Doc.IsValidObject);
            if (!hooked)
            {
                uiapp.Application.DocumentChanged += Changed;
                uiapp.Application.DocumentClosing += Closing;
                hooked = true;
            }
            one = new CsSession(doc);
            one.askEvent = ExternalEvent.Create(new AskHandler(one));
            Sessions.Add(one);
            Tidy();
            Log("session " + one.id + " begun for " + doc.Title + " (" + (doc.PathName.Length > 0 ? doc.PathName : "not saved") + ")");
            return one;
        }

        private static void Changed(object sender, DocumentChangedEventArgs e)
        {
            try
            {
                Document doc = e.GetDocument();
                CsSession one = Sessions.FirstOrDefault(s => s.Doc.IsValidObject && s.Doc.Equals(doc));
                if (one == null) return;
                if (one.auto || one.runOnce) { one.pending = true; one.changedAt = DateTime.Now; }
                foreach (ElementId added in e.GetAddedElementIds()) one.changed.Add(added.Value);
                foreach (ElementId gone in e.GetDeletedElementIds()) one.changed.Add(gone.Value);
                foreach (ElementId modified in e.GetModifiedElementIds())
                {
                    one.changed.Add(modified.Value);
                    Element element = doc.GetElement(modified);
                    // A material's colour or picture: every part may have it.
                    if (element is Material) one.everything = true;
                    // A link reloaded: its elements may all be different.
                    else if (element is RevitLinkType || element is RevitLinkInstance) one.links = true;
                }
            }
            catch (Exception error) { Log("change not noted: " + error.Message); }
        }

        private static void Closing(object sender, DocumentClosingEventArgs e)
        {
            try
            {
                Document doc = e.Document;
                foreach (CsSession one in Sessions.Where(s => !s.Doc.IsValidObject || s.Doc.Equals(doc)).ToList())
                {
                    one.End();
                    Sessions.Remove(one);
                }
            }
            catch (Exception error) { Log("session not ended: " + error.Message); }
        }

        private void End()
        {
            Log("session " + id + " ended");
            auto = pending = false;
            try { asked?.Dispose(); } catch (Exception) { }
            asked = null;
            try { askEvent?.Dispose(); } catch (Exception) { }
            // The viewer has what it shows on the graphics card already; it is told nothing more.
            foreach (string file in Directory.Exists(CsLive.Folder) ? Directory.GetFiles(CsLive.Folder, "coordscape_" + id + "*") : new string[0]) Delete(file);
            foreach (string folder in Directory.Exists(CsLive.Folder) ? Directory.GetDirectories(CsLive.Folder, "coordscape_" + id + "*") : new string[0])
                try { Directory.Delete(folder, true); } catch (Exception) { }
        }

        /// <summary>What sessions of earlier Revits left.</summary>
        private static void Tidy()
        {
            try
            {
                if (!Directory.Exists(CsLive.Folder)) return;
                DateTime old = DateTime.Now.AddHours(-12);
                foreach (string file in Directory.GetFiles(CsLive.Folder, "coordscape_*")) if (File.GetLastWriteTime(file) < old && !Sessions.Any(s => file.Contains(s.id))) Delete(file);
                foreach (string folder in Directory.GetDirectories(CsLive.Folder, "coordscape_*"))
                    if (Directory.GetLastWriteTime(folder) < old && !Sessions.Any(s => folder.Contains(s.id))) try { Directory.Delete(folder, true); } catch (Exception) { }
            }
            catch (Exception error) { Log("tidy: " + error.Message); }
        }

        private static void Delete(string file)
        {
            try { File.Delete(file); }
            catch (Exception) { /* the viewer is reading it: the next update or session takes it */ }
        }

        // ============================================================ an update

        /// <summary>Updates the viewer from the view, and starts the viewer when it is not open. What it came to, in a line.</summary>
        internal string Update(UIApplication uiapp, View3D view)
        {
            Stopwatch clock = Stopwatch.StartNew();
            update++;
            LastView = view.Id;
            string print = Fingerprint(view);
            if (print != fingerprint) { if (fingerprint.Length > 0) Log("the view's detail level, section box, phase, filter colours or the view itself changed: all is drawn again"); everything = true; }
            fingerprint = print;
            Log("update " + update + " of " + view.Name + ": " + changed.Count + " elements changed in the model since" + (everything ? ", everything to draw" : "") + (links ? ", a link changed" : ""));

            // 1. What the view shows now.
            var scan = new CsExporter(Doc, Log);
            Run(view, scan);
            long scanned = clock.ElapsedMilliseconds;

            // Which part each one goes in: by model and category, a big category shared out by element id.
            var now = new Dictionary<string, string>();
            foreach (var group in scan.Seen.GroupBy(pair => pair.Value.Source + "|" + pair.Value.Category))
            {
                if (!buckets.TryGetValue(group.Key, out int count)) buckets[group.Key] = count = Math.Max(1, (int)Math.Ceiling(group.Count() / (double)PartSize));
                foreach (var pair in group) now[pair.Key] = group.Key + "|" + (count == 1 ? 0 : (int)(Math.Abs(pair.Value.Id) % count));
            }

            // 2. Which parts have changed.
            var dirty = new HashSet<string>();
            int came = 0, went = 0, edited = 0;
            foreach (var pair in now)
            {
                if (everything || links && !pair.Key.StartsWith("h:", StringComparison.Ordinal)) { dirty.Add(pair.Value); continue; }
                if (!partOf.TryGetValue(pair.Key, out string was)) { came++; dirty.Add(pair.Value); continue; }
                if (was != pair.Value) { dirty.Add(was); dirty.Add(pair.Value); continue; }
                if (pair.Key.StartsWith("h:", StringComparison.Ordinal) && changed.Contains(scan.Seen[pair.Key].Id)) { edited++; dirty.Add(pair.Value); }
            }
            foreach (var pair in partOf) if (!now.ContainsKey(pair.Key)) { went++; dirty.Add(pair.Value); }
            if (everything) foreach (string key in parts.Keys) dirty.Add(key);

            // The parts as they are now.
            partOf.Clear();
            foreach (var pair in now) partOf[pair.Key] = pair.Value;
            foreach (Part part in parts.Values) part.Members.Clear();
            foreach (var pair in now)
            {
                if (!parts.TryGetValue(pair.Value, out Part part)) parts[pair.Value] = part = new Part { Index = ++made };
                part.Members.Add(pair.Key);
            }
            foreach (string gone in parts.Where(pair => pair.Value.Members.Count == 0).Select(pair => pair.Key).ToList()) parts.Remove(gone);
            List<string> redraw = dirty.Where(parts.ContainsKey).ToList();

            // 3. Revit draws the changed parts.
            int drawn = 0, elements = 0;
            if (redraw.Count > 0)
            {
                var writers = new Dictionary<string, I2rSceneWriter>();
                // All parts are measured from one point, the first corner ever drawn, so they lie together and keep their precision.
                var draw = new CsExporter(Doc, Log) { Wanted = new Dictionary<string, I2rSceneWriter>(), Origin = first => origin ?? (origin = first), LinkInstances = scan.LinkInstances, Tints = new CsTints(view, Log) };
                try
                {
                    double[] shared = Shared();
                    foreach (string key in redraw)
                    {
                        Part part = parts[key];
                        var writer = new I2rSceneWriter(Path.Combine(CsLive.Folder, CsLive.SceneName(id, part.Index, update))) { Copy = draw.Copy, Origin = origin };
                        if (shared != null) writer.Place(shared);
                        writers[key] = writer;
                        foreach (string member in part.Members) draw.Wanted[member] = writer;
                    }
                    Run(view, draw);
                    string model = Doc.PathName.Length > 0 && File.Exists(Doc.PathName) ? Doc.PathName : typeof(CsSession).Assembly.Location;
                    foreach (var pair in writers)
                    {
                        if (pair.Value.Origin == null) pair.Value.Origin = origin ?? new double[3];
                        pair.Value.Finish(model, uiapp.Application.VersionNumber);
                        Part part = parts[pair.Key];
                        part.File = CsLive.SceneName(id, part.Index, update);
                        part.Count = pair.Value.Count;
                        drawn++;
                        elements += pair.Value.Count;
                    }
                    draw.Report();
                    if (draw.Failed > 0) Log(draw.Failed + " meshes not drawn, the first " + draw.FirstTrouble);
                }
                catch (Exception)
                {
                    everything = true; // the next update draws all again
                    throw;
                }
                finally
                {
                    foreach (I2rSceneWriter writer in writers.Values) writer.Dispose();
                }
            }

            // DWG linework and point clouds: read from the elements themselves, and only those that changed.
            Directory.CreateDirectory(CsLive.Folder);
            var extraFiles = new HashSet<string>(extras.Files, StringComparer.OrdinalIgnoreCase);
            List<CsExtra> shown = extras.Update(view, update, changed);
            foreach (string name in extras.Files) extraFiles.Add(name);
            string more = extras.Said();

            // 4. The viewer is told.
            string said = scan.Seen.Count.ToString("N0") + " elements in view" + (scan.Links > 0 ? " (" + scan.Links + " links)" : "") + (more.Length > 0 ? ", " + more : "") + ", " +
                          (redraw.Count == 0 ? "nothing changed in the model, camera only" : drawn + " of " + parts.Count + " parts drawn again (" + elements.ToString("N0") + " elements)") +
                          ", " + (clock.ElapsedMilliseconds / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " s";
            var file = new CsLive
            {
                Model = Doc.Title, View = view.Name, Revit = uiapp.Application.VersionNumber, Update = update, Said = Noted(said), Camera = Camera(uiapp, view), Box = Box(view), Auto = auto,
                Parts = parts.Where(pair => pair.Value.Count > 0 && pair.Value.File.Length > 0).OrderBy(pair => pair.Value.Index)
                             .Select(pair => new CsPart { Key = "p" + pair.Value.Index, File = pair.Value.File, Count = pair.Value.Count }).ToList(),
                Extras = shown,
            };
            file.Write(live);
            Clean(file);
            // Their files of this update and the last stay, as the scenes' do.
            foreach (string old in Directory.GetFiles(CsLive.Folder, "coordscape_" + id + "_x*").Where(path => !extraFiles.Contains(Path.GetFileName(path)) && !path.EndsWith(".new", StringComparison.OrdinalIgnoreCase))) Delete(old);
            last = file;
            lastLook = Look(file.Camera);
            changed.Clear();
            everything = links = pending = false;
            Log("update " + update + ": " + said + "; came into view " + came + ", went " + went + ", changed " + edited + "; scan " + scanned + " ms; " + file.Parts.Count + " parts, " + file.Elements.ToString("N0") + " elements on show");
            Show();
            return said;
        }

        private string Noted(string said)
        {
            string text = note.Length > 0 ? note + " " + said : said;
            note = "";
            return text;
        }

        /// <summary>
        /// The live file again with the parts as they are: a new camera, Auto Sync turned on or off, or a word for the viewer. Nothing is drawn.
        /// Before the first update there is nothing to write again, so it is one.
        /// </summary>
        private void Rewrite(UIApplication uiapp, View3D view, string said)
        {
            if (last == null) { Update(uiapp, view); return; }
            last.Update = ++update;
            last.Time = DateTime.Now;
            last.Camera = Camera(uiapp, view);
            last.Box = Box(view);
            last.Auto = auto;
            last.View = view.Name;
            last.Said = Noted(said);
            last.Write(live);
            lastLook = Look(last.Camera);
            Show();
        }

        /// <summary>The camera as text, to see whether it has moved: to the hundredth of a foot.</summary>
        private static string Look(double[] camera)
        {
            return camera == null ? "" : string.Join(",", camera.Select(value => Math.Round(value, 2).ToString(CultureInfo.InvariantCulture)));
        }

        /// <summary>CsLive.Box: the section box, or null when the view has none on.</summary>
        private static double[] Box(View3D view)
        {
            try
            {
                if (!view.IsSectionBoxActive) return null;
                BoundingBoxXYZ box = view.GetSectionBox();
                Transform t = box.Transform;
                return new[] { t.Origin, t.BasisX, t.BasisY, t.BasisZ, box.Min, box.Max }.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray();
            }
            catch (Exception error)
            {
                Log("section box not read: " + error.Message);
                return null;
            }
        }

        // ============================================================ Auto Sync

        private void SetAuto(UIApplication uiapp, bool on)
        {
            auto = on;
            pending = false;
            if (on && !idling) { uiapp.Idling += Idle; idling = true; }
            if (!Sessions.Any(s => s.auto || s.runOnce) && idling) { uiapp.Idling -= Idle; idling = false; }
            Log("Auto Sync " + (on ? "on" : "off"));
        }

        /// <summary>
        /// While Auto Sync is on: once Revit has been idle for a moment after a change, what changed goes to the viewer; another 3D view made
        /// active goes as a whole; a move of Revit's camera goes as the camera alone, which draws nothing.
        /// </summary>
        private static void Idle(object sender, Autodesk.Revit.UI.Events.IdlingEventArgs e)
        {
            var uiapp = sender as UIApplication;
            if (uiapp == null) return;
            foreach (CsSession one in Sessions.Where(s => s.auto || s.runOnce).ToList())
            {
                try { one.Tick(uiapp, e); }
                catch (Exception error)
                {
                    // Not again and again: Auto Sync goes off, and the viewer is told.
                    Log("AUTO SYNC FAILED, turned off: " + error);
                    one.SetAuto(uiapp, false);
                    one.note = "Auto Sync stopped: " + error.Message;
                    try { if (one.Doc.IsValidObject && one.Doc.GetElement(one.LastView) is View3D view) one.Rewrite(uiapp, view, "Auto Sync is off."); } catch (Exception) { }
                }
            }
        }

        private void Tick(UIApplication uiapp, Autodesk.Revit.UI.Events.IdlingEventArgs e)
        {
            if (!Doc.IsValidObject) return;
            // The viewer was closed: Auto Sync ends with it, rather than open it again at every change.
            if (viewer != null && !ViewerOpen) { SetAuto(uiapp, false); return; }
            UIDocument open = uiapp.ActiveUIDocument;
            if (open == null || !open.Document.Equals(Doc)) return;
            // A tool started from the viewer is done once Revit is idle again (no Idling while a command waits for clicks): the viewer comes back.
            if (runOnce && !ranTold)
            {
                if ((DateTime.Now - runAt).TotalMilliseconds < 800) { e.SetRaiseWithoutDelay(); return; }
                if (CsEdits.TellRan(live)) { ranTold = true; Log("the tool started from the viewer is done"); }
                else { e.SetRaiseWithoutDelay(); return; }
            }
            if (runOnce && auto && ranTold) runOnce = false;
            // A tool started from the viewer: only its change is sent, and only for a while.
            if (runOnce && !auto)
            {
                if ((DateTime.Now - runAt).TotalMinutes > 10) { EndRun(uiapp); return; }
                if (!pending) return;
                e.SetRaiseWithoutDelay();
                if ((DateTime.Now - changedAt).TotalMilliseconds < 600) return;
                View3D shown = Doc.GetElement(LastView) as View3D;
                EndRun(uiapp);
                if (shown != null) { Log("the tool started from the viewer changed " + changed.Count + " elements"); Update(uiapp, shown); }
                return;
            }
            if (pending)
            {
                // Soon, but not in the middle of a run of changes, such as dragging.
                e.SetRaiseWithoutDelay();
                if ((DateTime.Now - changedAt).TotalMilliseconds < 600) return;
            }
            View3D view = open.ActiveView as View3D;
            if (view == null || view.IsTemplate) return;
            if (pending || view.Id != LastView)
            {
                Log("Auto Sync: " + (pending ? changed.Count + " elements changed" : "another 3D view, " + view.Name));
                Update(uiapp, view);
                return;
            }
            double[] camera = Camera(uiapp, view);
            if (Look(camera) != lastLook) Rewrite(uiapp, view, "Revit's camera moved.");
        }

        /// <summary>A RevoBIM tool was started from the viewer: its change in the model goes to the viewer once it is done.</summary>
        internal void StartRun(UIApplication uiapp)
        {
            runOnce = true; runAt = DateTime.Now; ranTold = false;
            if (!idling) { uiapp.Idling += Idle; idling = true; }
        }

        private void EndRun(UIApplication uiapp)
        {
            runOnce = false;
            if (!auto) pending = false;
            if (!Sessions.Any(s => s.auto || s.runOnce) && idling) { uiapp.Idling -= Idle; idling = false; }
        }

        private static void Run(View3D view, IExportContext context)
        {
            using (var exporter = new CustomExporter(view.Document, context) { IncludeGeometricObjects = false, ShouldStopOnError = false })
                exporter.Export(view);
        }

        /// <summary>What changes the shapes Revit draws of the elements in the view, beside the elements themselves.</summary>
        private static string Fingerprint(View3D view)
        {
            var text = new StringBuilder(view.Id.Value.ToString(CultureInfo.InvariantCulture));
            text.Append('|').Append(view.DetailLevel);
            try
            {
                if (view.IsSectionBoxActive)
                {
                    BoundingBoxXYZ box = view.GetSectionBox();
                    foreach (XYZ p in new[] { box.Min, box.Max, box.Transform.Origin, box.Transform.BasisX }) text.Append('|').Append(Math.Round(p.X, 4)).Append(',').Append(Math.Round(p.Y, 4)).Append(',').Append(Math.Round(p.Z, 4));
                }
            }
            catch (Exception) { }
            foreach (BuiltInParameter which in new[] { BuiltInParameter.VIEW_PHASE, BuiltInParameter.VIEW_PHASE_FILTER })
            {
                Parameter parameter = view.get_Parameter(which);
                if (parameter != null) text.Append('|').Append(parameter.AsElementId().Value);
            }
            text.Append('|').Append(view.PartsVisibility);
            text.Append(CsTints.Print(view));
            return text.ToString();
        }

        private double[] Shared()
        {
            try
            {
                ProjectPosition zero = Doc.ActiveProjectLocation.GetProjectPosition(XYZ.Zero), along = Doc.ActiveProjectLocation.GetProjectPosition(new XYZ(100, 0, 0));
                double east = along.EastWest - zero.EastWest, north = along.NorthSouth - zero.NorthSouth, size = Math.Sqrt(east * east + north * north);
                return size > 1 ? new[] { zero.EastWest, zero.NorthSouth, zero.Elevation, east / size, north / size } : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>CsLive.Camera: where Revit looks from. An orthographic view gives the middle of what is seen and its half height.</summary>
        private static double[] Camera(UIApplication uiapp, View3D view)
        {
            try
            {
                ViewOrientation3D look = view.GetOrientation();
                XYZ eye = look.EyePosition, ahead = look.ForwardDirection.Normalize(), up = look.UpDirection.Normalize();
                double half = 0;
                UIView open = uiapp.ActiveUIDocument?.GetOpenUIViews().FirstOrDefault(one => one.ViewId == view.Id);
                if (open != null)
                {
                    IList<XYZ> corners = open.GetZoomCorners();
                    XYZ middle = (corners[0] + corners[1]) / 2, across = corners[1] - corners[0];
                    half = Math.Abs(across.DotProduct(up)) / 2;
                    // Orthographic: Revit's eye can be anywhere along the line it looks down, so the middle of the screen is given instead.
                    if (!view.IsPerspective) eye = middle;
                }
                return new[] { eye.X, eye.Y, eye.Z, ahead.X, ahead.Y, ahead.Z, up.X, up.Y, up.Z, view.IsPerspective ? 1 : 0, half };
            }
            catch (Exception error)
            {
                Log("camera not read: " + error.Message);
                return null;
            }
        }

        /// <summary>The scenes of this update and the last one stay: the viewer may still be reading the last. All others go.</summary>
        private void Clean(CsLive now)
        {
            var wanted = new HashSet<string>(now.Parts.Select(part => part.File), StringComparer.OrdinalIgnoreCase);
            foreach (string file in keep) wanted.Add(file);
            foreach (string scene in Directory.GetFiles(CsLive.Folder, "coordscape_" + id + "_*.r3d"))
            {
                if (wanted.Contains(Path.GetFileName(scene))) continue;
                Delete(scene);
                Delete(I2rScene.ListOf(scene));
                try { if (Directory.Exists(I2rScene.FilesOf(scene))) Directory.Delete(I2rScene.FilesOf(scene), true); } catch (Exception) { }
            }
            keep.Clear();
            foreach (CsPart part in now.Parts) keep.Add(part.File);
        }

        // ============================================================ the viewer

        /// <summary>Opens the viewer on the live file, unless it is open already: it sees the new file by itself.</summary>
        private void Show()
        {
            Listen();
            if (viewer != null)
            {
                try { if (!viewer.HasExited) return; }
                catch (Exception) { }
                viewer.Dispose();
                viewer = null;
            }
            string exe = McuViewer.FindExe();
            if (exe.Length == 0) throw new FileNotFoundException("The RevoBIM Revit Viewer is not installed. Run the RevoBIM Tools installer again with the IFC Converter and Revit Viewer apps ticked.");
            viewer = Process.Start(new ProcessStartInfo(exe, "--live \"" + live + "\"") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) });
            Log("viewer started: " + exe + " (process " + viewer?.Id + ")");
        }

        internal bool ViewerOpen
        {
            get
            {
                try { return viewer != null && !viewer.HasExited; }
                catch (Exception) { return false; }
            }
        }

        /// <summary>The viewer's buttons write a file beside the live one (update, Auto Sync, the section box); Revit answers when it is free.</summary>
        private void Listen()
        {
            if (asked != null) return;
            asked = new FileSystemWatcher(CsLive.Folder, Path.GetFileName(live) + ".*") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            FileSystemEventHandler raise = (s, e) => askEvent?.Raise();
            asked.Created += raise;
            asked.Changed += raise;
            asked.EnableRaisingEvents = true;
        }

        private sealed class AskHandler : IExternalEventHandler
        {
            private readonly CsSession session;
            internal AskHandler(CsSession session) { this.session = session; }
            public string GetName() { return "RevoBIM CoordScape update"; }

            public void Execute(UIApplication app)
            {
                try
                {
                    // The watcher can tell twice for one ask: the first answer takes the file.
                    string ask = CsLive.AskOf(session.live), auto = CsLive.AutoOf(session.live), box = CsLive.BoxOf(session.live);
                    bool update = File.Exists(ask);
                    string turn = Take(auto), move = Take(box), dense = Take(CsLive.CloudOf(session.live));
                    // The point clouds with more or fewer points: read again in the update that follows.
                    if (dense != null && double.TryParse(dense.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double millions) && millions >= 0.25 && millions <= 16)
                    {
                        session.extras.Budget = (int)(millions * 1000000);
                        Log("point clouds asked for with " + session.extras.Budget.ToString("N0") + " points");
                        update = true;
                    }
                    CsAsk edit = File.Exists(CsLive.DoOf(session.live)) ? CsAsk.Read(CsLive.DoOf(session.live)) : null;
                    if (edit != null) Delete(CsLive.DoOf(session.live));
                    if (update) Delete(ask);
                    if (!update && turn == null && move == null && edit == null) return;
                    if (!session.Doc.IsValidObject) return;
                    if (edit != null)
                    {
                        // The answer goes first, so the viewer can say what happened while Revit sends the changed parts.
                        View3D shownHere = session.Doc.GetElement(session.LastView) as View3D;
                        CsAnswer answer = edit.Verb == "run" ? CsEdits.Run(app, session.Doc, edit, shownHere) : edit.Verb == "show" ? CsEdits.Show(app, session.Doc, edit, shownHere)
                            : edit.Verb == "undo" || edit.Verb == "redo" ? CsEdits.Undo(app, session.Doc, edit) : CsEdits.Do(session.Doc, edit);
                        answer.Write(CsLive.DoneOf(session.live));
                        if ((edit.Verb == "run" || edit.Verb == "undo" || edit.Verb == "redo") && answer.Ok) { session.StartRun(app); return; }
                        // Asking only (what elements allow, the family list, their pictures) changes nothing to send.
                        if (edit.Verb != "can" && edit.Verb != "families" && edit.Verb != "previews" && edit.Verb != "show" && answer.Ok) update = true;
                    }
                    View3D view = app.ActiveUIDocument?.Document.Equals(session.Doc) == true ? app.ActiveUIDocument.ActiveView as View3D : null;
                    if (view == null || view.IsTemplate) view = session.Doc.GetElement(session.LastView) as View3D;
                    if (view == null) return;
                    if (edit != null && !update && turn == null && move == null) return;
                    if (move != null && session.MoveBox(move)) { view = session.Doc.GetElement(session.LastView) as View3D ?? view; update = true; }
                    if (turn != null)
                    {
                        session.SetAuto(app, turn.Trim() == "1");
                        // Turned on: what changed since the last update goes now.
                        if (session.auto && session.changed.Count > 0) update = true;
                        // Turned off by a viewer that was closed: it is not opened again to say so.
                        if (!session.auto && !update && !session.ViewerOpen) return;
                    }
                    if (update)
                    {
                        Log("update asked for by the viewer");
                        session.Update(app, view);
                    }
                    else session.Rewrite(app, view, session.auto ? "Auto Sync is on: changes in Revit come by themselves." : "Auto Sync is off.");
                }
                catch (Exception error) { Log("what the viewer asked for failed: " + error); }
            }

            /// <summary>What the viewer wrote in a file, which then goes. Null when there is none.</summary>
            private static string Take(string file)
            {
                try
                {
                    if (!File.Exists(file)) return null;
                    string text = File.ReadAllText(file);
                    Delete(file);
                    return text;
                }
                catch (IOException) { return null; }
            }
        }

        /// <summary>
        /// The viewer's section box faces pulled: each of Min X, Y, Z and Max X, Y, Z moved by so many feet along the box's own axes, in the view
        /// last shown. Written to the model in a transaction of its own; the update after it draws the view with the new box.
        /// </summary>
        private bool MoveBox(string text)
        {
            View3D view = Doc.GetElement(LastView) as View3D;
            try
            {
                double[] by = text.Trim().Split('\t').Select(one => double.Parse(one, CultureInfo.InvariantCulture)).ToArray();
                if (view == null || by.Length < 6 || by.Any(one => double.IsNaN(one) || double.IsInfinity(one))) return false;
                if (!view.IsSectionBoxActive) { note = "The section box is off in " + view.Name + " now, so it was not changed."; return false; }
                using (var t = new Transaction(Doc, "CoordScape section box"))
                {
                    t.Start();
                    BoundingBoxXYZ box = view.GetSectionBox();
                    XYZ low = box.Min + new XYZ(by[0], by[1], by[2]), high = box.Max + new XYZ(by[3], by[4], by[5]);
                    // Never inside out: at least an inch thick.
                    const double least = 1.0 / 12;
                    high = new XYZ(Math.Max(high.X, low.X + least), Math.Max(high.Y, low.Y + least), Math.Max(high.Z, low.Z + least));
                    box.Min = low;
                    box.Max = high;
                    view.SetSectionBox(box);
                    if (t.Commit() != TransactionStatus.Committed) { note = "Revit did not take the new section box."; return false; }
                }
                Log("section box of " + view.Name + " moved by " + string.Join(", ", by.Select(one => one.ToString("0.###", CultureInfo.InvariantCulture))) + " ft");
                return true;
            }
            catch (Exception error)
            {
                Log("SECTION BOX NOT CHANGED: " + error);
                note = "The section box could not be changed: " + error.Message;
                return false;
            }
        }

        // ============================================================ the log

        internal static string LogFile { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM", "logs", "coordscape.txt"); } }

        internal static void Log(string line)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogFile));
                var info = new FileInfo(LogFile);
                if (info.Exists && info.Length > 2 << 20) info.Delete();
                if (!File.Exists(LogFile)) File.AppendAllText(LogFile, BuildInfo() + Environment.NewLine);
                File.AppendAllText(LogFile, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + "  " + line + Environment.NewLine);
            }
            catch (Exception) { }
        }

        internal static string BuildInfo()
        {
            try
            {
                Assembly assembly = typeof(CsSession).Assembly;
                string dll = assembly.Location;
                return Title + " " + Version + " | add-in " + assembly.GetName().Version + " | " + dll + " | written " + File.GetLastWriteTime(dll).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) +
                       " | viewer " + (McuViewer.FindExe() is string exe && exe.Length > 0 ? FileVersionInfo.GetVersionInfo(exe).ProductVersion : "not installed");
            }
            catch (Exception) { return Title + " " + Version; }
        }
    }
}
