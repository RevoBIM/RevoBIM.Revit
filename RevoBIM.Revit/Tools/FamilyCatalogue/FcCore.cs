using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Text;
using RevoBIM.Tools.FamilyHarvester;

// Nothing in this file or RfaFile.cs touches the Revit API: the RevoBIM Family Catalogue app (RevoBIM.Catalogue\) compiles
// the same source, so the app and the Revit window read and write the repository the same way.
namespace RevoBIM.Tools.FamilyCatalogue
{
    /// <summary>
    /// Family Catalogue: the library the Family Harvester publishes, browsed by group, discipline and category. The app
    /// organises it (groups, tags, descriptions, hidden families) and writes that into the repository's manifest.json; the
    /// Revit window reads the same file and loads families from it.
    /// </summary>
    public static class FcCore
    {
        public const string Version = "1.10.0";
        public const string ToolName = "Family Catalogue";
        public const string Ungrouped = "Ungrouped";
        public const string NoDiscipline = "Unassigned";
        /// <summary>The Harvester's Hangers discipline (TsCore.DiscHangers) and the category it holds.</summary>
        public const string Hangers = "Hangers";
        public const string HangerCategory = "MEP Ancillary Framing";
        /// <summary>Nurse Call Devices is an Electrical category (TsCore); harvests before 1.6.5 filed it under Mechanical &amp; Plumbing.</summary>
        public const string NurseCallCategory = "Nurse Call Devices";
        public const string Electrical = "Electrical";
        /// <summary>The library is built in Revit 2024, so nothing older can load from it.</summary>
        public const int MinRevitYear = 2024;

        public static string DataDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM");
        }

        public static string SettingsPath() { return Path.Combine(DataDir(), "family_catalogue.json"); }
        public static string LogPath() { return Path.Combine(DataDir(), "family_catalogue_debug.txt"); }

        /// <summary>Thumbnails read out of the family files, kept per user so a synced repository is read once.</summary>
        public static string ThumbDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RevoBIM", "catalogue_thumbs");
        }

        /// <summary>The logos the user attached to their libraries: a copy of each picture, kept with the settings.</summary>
        public static string LogoDir() { return Path.Combine(DataDir(), "catalogue_logos"); }

        private static readonly object LogLock = new object();

        /// <summary>family_catalogue_debug.txt, started again once it passes 1 MB. Never throws.</summary>
        public static void Log(string message)
        {
            try
            {
                lock (LogLock)
                {
                    Directory.CreateDirectory(DataDir());
                    string path = LogPath();
                    if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024) File.Delete(path);
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message + Environment.NewLine, new UTF8Encoding(false));
                }
            }
            catch (Exception)
            {
                // the log is a convenience only
            }
        }

        /// <summary>The key a family is edited by: its Id, or its path for a record written before Ids.</summary>
        public static string Key(FamilyRecord r) { return string.IsNullOrEmpty(r.Id) ? (r.RelativePath ?? "") : r.Id; }

        public static string GroupOf(FamilyRecord r) { return string.IsNullOrWhiteSpace(r.Group) ? Ungrouped : r.Group.Trim(); }

        /// <summary>The Harvester's discipline; for a record without one, the first folder of its path.</summary>
        public static string DisciplineOf(FamilyRecord r)
        {
            // filed under Mechanical & Plumbing by a harvest from before Hangers was a discipline: shown where it now belongs
            if (string.Equals((r.Category ?? "").Trim(), HangerCategory, StringComparison.OrdinalIgnoreCase)) return Hangers;
            if (string.Equals((r.Category ?? "").Trim(), NurseCallCategory, StringComparison.OrdinalIgnoreCase)) return Electrical;
            if (!string.IsNullOrWhiteSpace(r.Discipline)) return r.Discipline.Trim();
            string[] parts = (r.RelativePath ?? "").Split('\\', '/');
            return parts.Length >= 3 ? parts[0] : NoDiscipline;
        }

        public static string CategoryOf(FamilyRecord r) { return string.IsNullOrWhiteSpace(r.Category) ? "Uncategorised" : r.Category.Trim(); }

        /// <summary>The Revit version the family file was saved in ("2024"), as a number; 0 when unknown.</summary>
        public static int YearOf(FamilyRecord r)
        {
            int year;
            return int.TryParse((r.RevitVersion ?? "").Trim(), out year) ? year : 0;
        }

        public static DateTime PublishedOf(FamilyRecord r)
        {
            DateTime when;
            return DateTime.TryParse(r.PublishedOn, null, System.Globalization.DateTimeStyles.RoundtripKind, out when) ? when : DateTime.MinValue;
        }
    }

    /// <summary>
    /// A folder Autodesk Desktop Connector syncs, written the way Revit writes a Desktop Connector link:
    /// "Autodesk Forma://Account/Project/Project Files/Folder". The local folder behind it is
    /// &lt;workspace&gt;\ACCDocs\Account\Project\Project Files\Folder, and the workspace is each user's own
    /// (C:\Users\name\DC unless moved), so the link is the same for everyone and the local path is not.
    /// Desktop Connector 2027 writes "Autodesk Forma://"; earlier ones wrote "Autodesk Docs://". Both are read.
    /// </summary>
    public static class AccLink
    {
        public const string Scheme = "Autodesk Forma://";
        private static readonly string[] Schemes = { Scheme, "Autodesk Docs://", "BIM 360://" };
        private const string Connector = "ACCDocs";

        public static bool IsLink(string path)
        {
            return Strip(path) != null;
        }

        /// <summary>What follows the scheme, or null when the text is not a link.</summary>
        private static string Strip(string path)
        {
            string text = (path ?? "").Trim().Trim('"').Trim();
            foreach (string scheme in Schemes)
                if (text.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return text.Substring(scheme.Length);
            return null;
        }

        /// <summary>
        /// The Desktop Connector workspaces to look in, best first: the one set in the registry (by an admin for the
        /// PC, or by the user), then the default in the user's profile.
        /// </summary>
        public static List<string> Workspaces()
        {
            var found = new List<string>();
            Action<string> add = path =>
            {
                if (string.IsNullOrWhiteSpace(path)) return;
                path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')).TrimEnd('\\', '/');
                if (path.Length > 0 && !found.Contains(path, StringComparer.OrdinalIgnoreCase)) found.Add(path);
            };
            foreach (Microsoft.Win32.RegistryKey hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
            {
                try
                {
                    using (Microsoft.Win32.RegistryKey key = hive.OpenSubKey(@"SOFTWARE\Autodesk\Desktop Connector Advanced Settings"))
                        add(key?.GetValue("WorkspaceLocation") as string);
                }
                catch (Exception)
                {
                    // no such key, or not readable: the default below
                }
            }
            add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "DC"));
            return found;
        }

        /// <summary>
        /// The link for a local folder inside a Desktop Connector workspace: this user's, or anyone's
        /// (C:\Users\someone\DC\ACCDocs\...), so a path a colleague sent works too. Null for any other folder.
        /// </summary>
        public static string ToLink(string local, IEnumerable<string> workspaces = null)
        {
            string text = (local ?? "").Trim().Trim('"').Trim().Replace('/', '\\');
            if (text.Length == 0 || Strip(text) != null) return null;
            string rest = null;
            foreach (string workspace in workspaces ?? Workspaces())
            {
                string prefix = workspace.TrimEnd('\\') + "\\" + Connector + "\\";
                if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { rest = text.Substring(prefix.Length); break; }
            }
            if (rest == null)
            {
                string marker = "\\DC\\" + Connector + "\\";
                int at = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (at >= 0) rest = text.Substring(at + marker.Length);
            }
            if (rest == null) return null;
            rest = rest.Trim('\\');
            return rest.Length == 0 ? null : Scheme + rest.Replace('\\', '/');
        }

        /// <summary>
        /// The local folder for a link: in the first workspace that has it, or where it would be in this user's
        /// workspace when none has (the project is not selected in Desktop Connector yet). Null when not a link.
        /// </summary>
        public static string ToLocal(string link, IEnumerable<string> workspaces = null)
        {
            string rest = Strip(link);
            if (rest == null) return null;
            rest = rest.Replace('/', '\\').Trim('\\');
            string first = null;
            foreach (string workspace in workspaces ?? Workspaces())
            {
                string candidate = Path.Combine(workspace, Connector, rest);
                if (first == null) first = candidate;
                try
                {
                    if (Directory.Exists(candidate)) return candidate;
                }
                catch (Exception)
                {
                    // an unreadable workspace: try the next
                }
            }
            return first;
        }

        /// <summary>The local file for a link to a file: in the first workspace that has it, else where it would be in this user's. Null when not a link.</summary>
        public static string ToLocalFile(string link, IEnumerable<string> workspaces = null)
        {
            string rest = Strip(link);
            if (rest == null) return null;
            rest = rest.Replace('/', '\\').Trim('\\');
            string first = null;
            foreach (string workspace in workspaces ?? Workspaces())
            {
                string candidate = Path.Combine(workspace, Connector, rest);
                if (first == null) first = candidate;
                try
                {
                    if (File.Exists(candidate)) return candidate;
                }
                catch (Exception)
                {
                    // an unreadable workspace: try the next
                }
            }
            return first;
        }

        /// <summary>
        /// Where a folder picker starts when the user is about to choose a repository: the Desktop Connector folder that
        /// holds the accounts (workspace\ACCDocs), else the workspace, else nothing.
        /// </summary>
        public static string StartFolder()
        {
            foreach (string workspace in Workspaces())
            {
                try
                {
                    string docs = Path.Combine(workspace, Connector);
                    if (Directory.Exists(docs)) return docs;
                    if (Directory.Exists(workspace)) return workspace;
                }
                catch (Exception)
                {
                    // an unreadable workspace: try the next
                }
            }
            return null;
        }

        /// <summary>A path or a link, as the local folder to read.</summary>
        public static string Resolve(string pathOrLink)
        {
            string text = (pathOrLink ?? "").Trim().Trim('"').Trim();
            return ToLocal(text) ?? text;
        }
    }

    /// <summary>
    /// A library: a repository folder under the name the user gave it, with the logo they attached (also written into the library's manifest, so the next user to add it has it). Kept in the user's
    /// settings, in the order they are listed.
    /// </summary>
    [DataContract]
    public sealed class FcLibrary
    {
        [DataMember] public string Name { get; set; }
        /// <summary>The repository: a Desktop Connector link (AccLink) or a folder path.</summary>
        [DataMember] public string Path { get; set; }
        /// <summary>The words under the library's name on its Home page; nothing when the user wrote none.</summary>
        [DataMember] public string Description { get; set; }
        /// <summary>The logo: a file name in FcCore.LogoDir() (a copy of the picture the user chose), or a full path.</summary>
        [DataMember] public string Logo { get; set; }

        private bool sharedRead;
        private string sharedLogo;

        /// <summary>The logo's file: the user's own picture when they attached one, else the library's own (its manifest's); null when there is none.</summary>
        public string LogoFile()
        {
            if (string.IsNullOrWhiteSpace(Logo)) return SharedLogoFile();
            return System.IO.Path.IsPathRooted(Logo) ? Logo : System.IO.Path.Combine(FcCore.LogoDir(), Logo);
        }

        /// <summary>
        /// The logo the library carries for everyone (Manifest.LibraryLogo): a picture inside the repository, or a Desktop
        /// Connector link to one elsewhere in ACC, as the file on this PC. Read once; null when the library has none.
        /// </summary>
        public string SharedLogoFile()
        {
            if (sharedRead) return sharedLogo;
            sharedRead = true;
            sharedLogo = null;
            try
            {
                string repo = AccLink.Resolve(Path);
                if (!ManifestStore.Exists(repo)) return null;
                string value = (ManifestStore.Load(repo).LibraryLogo ?? "").Trim();
                if (value.Length > 0)
                    sharedLogo = AccLink.IsLink(value) ? AccLink.ToLocalFile(value)
                        : System.IO.Path.IsPathRooted(value) ? value : System.IO.Path.Combine(repo, value);
            }
            catch (Exception err)
            {
                FcCore.Log("library logo of '" + Name + "': " + err.Message);
            }
            return sharedLogo;
        }

        /// <summary>The library's own logo is read again the next time it is asked for.</summary>
        public void ForgetSharedLogo() { sharedRead = false; }

        /// <summary>
        /// Writes the logo into the library's manifest.json, so every user who adds this library gets it: a picture inside
        /// the repository is kept as its relative path, one elsewhere in a Desktop Connector workspace as its link (the same
        /// for every user), and one from anywhere else is copied into the repository's _catalogue folder first. A null
        /// picture takes the logo off the library. Returns words for the status line. Never throws.
        /// </summary>
        public string ShareLogo(string picture)
        {
            if (string.IsNullOrWhiteSpace(picture)) picture = null;
            try
            {
                string repo = AccLink.Resolve(Path).TrimEnd('\\', '/');
                if (!ManifestStore.Exists(repo))
                    return picture == null ? "" : " The library has no manifest yet (nothing harvested), so the logo is kept on this PC only.";
                Manifest manifest = ManifestStore.Load(repo);
                string value = null;
                if (picture != null)
                {
                    string full = System.IO.Path.GetFullPath(picture);
                    if (full.StartsWith(repo + "\\", StringComparison.OrdinalIgnoreCase)) value = full.Substring(repo.Length + 1);
                    else value = AccLink.ToLink(full);
                    if (value == null)
                    {
                        value = System.IO.Path.Combine(PathRules.CatalogueFolder, "library_logo" + System.IO.Path.GetExtension(full).ToLowerInvariant());
                        FileOps.CopyInto(full, System.IO.Path.Combine(repo, value));
                    }
                }
                if (string.IsNullOrEmpty(value) && string.IsNullOrEmpty(manifest.LibraryLogo)) return "";
                manifest.LibraryLogo = value;
                ManifestStore.Save(repo, manifest);
                ForgetSharedLogo();
                FcCore.Log("library logo of '" + Name + "' written to the manifest: " + (value ?? "(none)"));
                return value == null ? " It is off the library for everyone."
                    : " Saved in the library, so everyone who adds it gets this logo (" + value + ").";
            }
            catch (Exception err)
            {
                FcCore.Log("library logo of '" + Name + "' not written: " + err);
                return " It could not be saved in the library (" + err.Message + "), so it is on this PC only.";
            }
        }
    }

    /// <summary>%APPDATA%\RevoBIM\family_catalogue.json: shared by the app and the Revit window, so both open the same libraries.</summary>
    [DataContract]
    public sealed class FcSettings
    {
        private List<FcLibrary> libraries;

        /// <summary>
        /// The default library's repository. Written for builds from before libraries had names; read only to turn
        /// such a setting into the first library.
        /// </summary>
        [DataMember] public string RepositoryPath { get; set; }
        /// <summary>The libraries, in the user's order.</summary>
        [DataMember]
        public List<FcLibrary> Libraries
        {
            get { return libraries ?? (libraries = new List<FcLibrary>()); }
            set { libraries = value; }
        }
        /// <summary>The name of the library opened at Home; the first in the list when not set or no longer there.</summary>
        [DataMember] public string DefaultLibrary { get; set; }
        /// <summary>Not saved: the library this run was asked to open on (--repo).</summary>
        public FcLibrary StartLibrary { get; set; }

        public FcLibrary Default()
        {
            return Libraries.FirstOrDefault(l => string.Equals(l.Name, DefaultLibrary, StringComparison.OrdinalIgnoreCase)) ?? Libraries.FirstOrDefault();
        }

        /// <summary>The name a repository gets until the user gives it one: its last folder.</summary>
        public static string NameFor(string pathOrLink)
        {
            string text = (pathOrLink ?? "").Trim().Trim('"').Trim().TrimEnd('\\', '/');
            int at = text.LastIndexOfAny(new[] { '\\', '/' });
            string name = at >= 0 ? text.Substring(at + 1) : text;
            return name.Trim().Length == 0 || name.EndsWith(":", StringComparison.Ordinal) ? "Family Library" : name.Trim();
        }

        public bool NameTaken(string name, FcLibrary except)
        {
            return Libraries.Any(l => !ReferenceEquals(l, except) && string.Equals(l.Name, (name ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
        }

        public string UniqueName(string wanted, FcLibrary except)
        {
            string name = string.IsNullOrWhiteSpace(wanted) ? "Family Library" : wanted.Trim();
            string tried = name;
            for (int n = 2; NameTaken(tried, except); n++) tried = name + " " + n;
            return tried;
        }

        /// <summary>The library on this repository, whether it is kept as a link or as a path.</summary>
        public FcLibrary Find(string pathOrLink)
        {
            string local = AccLink.Resolve(pathOrLink).TrimEnd('\\', '/');
            if (local.Length == 0) return null;
            return Libraries.FirstOrDefault(l => string.Equals(AccLink.Resolve(l.Path).TrimEnd('\\', '/'), local, StringComparison.OrdinalIgnoreCase));
        }

        public FcLibrary Add(string name, string pathOrLink)
        {
            string local = AccLink.Resolve(pathOrLink);
            var library = new FcLibrary { Name = UniqueName(name, null), Path = AccLink.ToLink(local) ?? local };
            Libraries.Add(library);
            return library;
        }

        /// <summary>The library on this repository, added under its folder's name when it is not one yet.</summary>
        public FcLibrary Ensure(string pathOrLink)
        {
            if (string.IsNullOrWhiteSpace(pathOrLink)) return null;
            return Find(pathOrLink) ?? Add(NameFor(AccLink.ToLink(AccLink.Resolve(pathOrLink)) ?? pathOrLink), pathOrLink);
        }

        /// <summary>
        /// Settings from before libraries had names hold one repository: it becomes the first library. Entries with
        /// nothing in them go, and every library ends with a name of its own.
        /// </summary>
        public void Migrate()
        {
            Libraries.RemoveAll(l => l == null || string.IsNullOrWhiteSpace(l.Path));
            if (Libraries.Count == 0 && !string.IsNullOrWhiteSpace(RepositoryPath)) Ensure(RepositoryPath);
            foreach (FcLibrary l in Libraries) l.Name = UniqueName(string.IsNullOrWhiteSpace(l.Name) ? NameFor(l.Path) : l.Name, l);
        }

        /// <summary>The libraries and the default as they are on disk now: the app or the other Revit window may have changed them.</summary>
        public void Reread()
        {
            if (Transient) return;
            FcSettings fresh = Load();
            Libraries = fresh.Libraries;
            DefaultLibrary = fresh.DefaultLibrary;
            RepositoryPath = fresh.RepositoryPath;
        }

        // ---- the docked catalogue in Revit ----
        /// <summary>auto (follows Revit) | dark | light</summary>
        public const double DockScaleStart = 0.8, DockScaleMin = 0.5, DockScaleMax = 1.6;
        [DataMember] public string DockTheme { get; set; }
        [DataMember] public string DockSort { get; set; }
        /// <summary>Not set: families already in the project are listed after the others. Set: they stay where the sort puts them.</summary>
        [DataMember] public bool DockMixInProject { get; set; }
        /// <summary>The docked catalogue's top bar is open.</summary>
        [DataMember] public bool DockBarOpen { get; set; }
        /// <summary>The library the docked catalogue was last on.</summary>
        [DataMember] public string DockLibrary { get; set; }
        /// <summary>The docked catalogue's size: 0.8 is 80%. Ctrl and the mouse wheel change it.</summary>
        [DataMember] public double DockScale { get; set; }

        [DataMember] public string Theme { get; set; }        // dark | light
        [DataMember] public double CardSize { get; set; }
        [DataMember] public string Sort { get; set; }
        [DataMember] public bool ListView { get; set; }
        /// <summary>The picture size of a row in list view.</summary>
        [DataMember] public double RowSize { get; set; }
        /// <summary>The library bar on the left is folded down to its icons.</summary>
        [DataMember] public bool LeftCollapsed { get; set; }
        [DataMember] public double Width { get; set; }
        [DataMember] public double Height { get; set; }
        /// <summary>The app was last left as a window smaller than the screen. Not set: the app opens filling the primary screen.</summary>
        [DataMember] public bool AppWindowed { get; set; }

        [DataContract]
        private sealed class HarvesterPointer
        {
            [DataMember] public string RepositoryPath { get; set; }
        }

        public const double CardMin = 110, CardMax = 320, CardStep = 20;
        public const double RowMin = 24, RowMax = 88, RowStep = 8;

        public static FcSettings Load()
        {
            FcSettings s = null;
            // The app and Revit share the file: one may be writing it as the other reads, so a failed read is tried again.
            for (int attempt = 1; s == null && File.Exists(FcCore.SettingsPath()); attempt++)
            {
                try { s = JsonFile.Read<FcSettings>(FcCore.SettingsPath()) ?? new FcSettings(); }
                catch (Exception err)
                {
                    if (attempt < 5)
                    {
                        System.Threading.Thread.Sleep(100);
                        continue;
                    }
                    FcCore.Log("settings unreadable, defaults used (the file is kept beside it as .unreadable): " + err.Message);
                    try { File.Copy(FcCore.SettingsPath(), FcCore.SettingsPath() + ".unreadable", true); } catch (Exception) { }
                    break;
                }
            }
            s = s ?? new FcSettings();
            if (s.Theme != "light") s.Theme = "dark";
            if (s.CardSize < CardMin || s.CardSize > CardMax) s.CardSize = 170;
            if (s.RowSize < RowMin || s.RowSize > RowMax) s.RowSize = 38;
            if (string.IsNullOrEmpty(s.Sort)) s.Sort = FcQuery.SortNameAz;
            if (s.DockTheme != "light" && s.DockTheme != "dark") s.DockTheme = "auto";
            if (string.IsNullOrEmpty(s.DockSort)) s.DockSort = FcQuery.SortNameAz;
            if (double.IsNaN(s.DockScale) || s.DockScale < FcSettings.DockScaleMin || s.DockScale > FcSettings.DockScaleMax) s.DockScale = FcSettings.DockScaleStart;

            // never set: start on the repository the Family Harvester publishes to
            if (s.Libraries.Count == 0 && string.IsNullOrWhiteSpace(s.RepositoryPath))
            {
                try
                {
                    string harvester = Path.Combine(FcCore.DataDir(), "family_harvester.json");
                    if (File.Exists(harvester)) s.RepositoryPath = JsonFile.Read<HarvesterPointer>(harvester)?.RepositoryPath;
                }
                catch (Exception err)
                {
                    FcCore.Log("harvester settings unreadable: " + err.Message);
                }
            }
            s.Migrate();
            return s;
        }

        /// <summary>Not saved, and stops Save: the app's own checks (--snapshot) must not become the user's settings.</summary>
        public bool Transient { get; set; }

        public void Save()
        {
            if (Transient) return;
            RepositoryPath = Default()?.Path ?? "";
            try { JsonFile.Write(FcCore.SettingsPath(), this); }
            catch (Exception err) { FcCore.Log("settings not saved: " + err.Message); }
        }
    }

    /// <summary>
    /// The Request content button: who requests go to, and the email that opens on a PC without the request form
    /// (FcRequestForm), addressed and laid out for them to fill in and send.
    /// </summary>
    public static class FcRequest
    {
        public const string To = "andrew.eaton@RevoBIM.com";
        public const string Subject = "Revit Content Request - (Description)";
        public const string Body = "Content checklist:\r\n\r\nContent name: \r\n\r\nEquipment datasheet or weblink: \r\n\r\nFurther comments: \r\n";

        public static string Mailto()
        {
            return "mailto:" + To + "?subject=" + Uri.EscapeDataString(Subject) + "&body=" + Uri.EscapeDataString(Body);
        }
    }

    /// <summary>manifest.json as the catalogue reads and edits it.</summary>
    public static class CatalogueStore
    {
        public static bool HasManifest(string root) { return ManifestStore.Exists(root); }

        public static DateTime ManifestStamp(string root)
        {
            try { return File.GetLastWriteTimeUtc(Path.Combine(root, ManifestStore.FileName)); }
            catch (Exception) { return DateTime.MinValue; }
        }

        /// <summary>The manifest with the catalogue's lists never null and every family's group one of the defined groups.</summary>
        public static Manifest Load(string root)
        {
            Manifest m = ManifestStore.Load(root);
            Normalise(m);
            return m;
        }

        private static void Normalise(Manifest m)
        {
            if (m.Groups == null) m.Groups = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            m.Groups = m.Groups.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()).Where(g => seen.Add(g)).ToList();
            foreach (FamilyRecord r in m.Families)
            {
                if (r.Tags == null) r.Tags = new List<string>();
                if (r.Types == null) r.Types = new List<string>();
                r.Group = string.IsNullOrWhiteSpace(r.Group) ? "" : r.Group.Trim();
                // a group typed straight into the file is still a group
                if (r.Group.Length > 0 && seen.Add(r.Group)) m.Groups.Add(r.Group);
            }
        }

        /// <summary>
        /// One edit: the file is read again first, so a harvest (or another PC's edit) made since this app last read it is
        /// kept, then the change is applied and the file written. Returns the manifest as saved.
        /// </summary>
        public static Manifest Edit(string root, string user, Action<Manifest> change)
        {
            Manifest m = Load(root);
            change(m);
            Normalise(m);
            m.CatalogueEditedBy = user;
            m.CatalogueEditedOn = DateTime.UtcNow.ToString("o");
            ManifestStore.Save(root, m);
            return m;
        }

        public static IEnumerable<FamilyRecord> Pick(Manifest m, ICollection<string> keys)
        {
            var set = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
            return m.Families.Where(f => set.Contains(FcCore.Key(f)));
        }

        // ---- the edits the app makes ---------------------------------------------------------------

        public static Manifest AddGroup(string root, string user, string name)
        {
            return Edit(root, user, m =>
            {
                if (!m.Groups.Contains(name, StringComparer.OrdinalIgnoreCase)) m.Groups.Add(name.Trim());
            });
        }

        public static Manifest RenameGroup(string root, string user, string from, string to)
        {
            return Edit(root, user, m =>
            {
                int at = m.Groups.FindIndex(g => string.Equals(g, from, StringComparison.OrdinalIgnoreCase));
                if (at >= 0) m.Groups[at] = to.Trim();
                foreach (FamilyRecord r in m.Families)
                    if (string.Equals(r.Group, from, StringComparison.OrdinalIgnoreCase)) r.Group = to.Trim();
            });
        }

        /// <summary>The group goes; its families go back to Ungrouped. No file is touched.</summary>
        public static Manifest DeleteGroup(string root, string user, string name)
        {
            return Edit(root, user, m =>
            {
                foreach (FamilyRecord r in m.Families)
                    if (string.Equals(r.Group, name, StringComparison.OrdinalIgnoreCase)) r.Group = "";
                m.Groups.RemoveAll(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase));
            });
        }

        public static Manifest MoveGroup(string root, string user, string name, int by)
        {
            return Edit(root, user, m =>
            {
                int at = m.Groups.FindIndex(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase));
                int to = at + by;
                if (at < 0 || to < 0 || to >= m.Groups.Count) return;
                string g0 = m.Groups[at];
                m.Groups.RemoveAt(at);
                m.Groups.Insert(to, g0);
            });
        }

        /// <summary>group "" or Ungrouped clears it.</summary>
        public static Manifest SetGroup(string root, string user, ICollection<string> keys, string group)
        {
            string g = string.IsNullOrWhiteSpace(group) || group == FcCore.Ungrouped ? "" : group.Trim();
            return Edit(root, user, m =>
            {
                if (g.Length > 0 && !m.Groups.Contains(g, StringComparer.OrdinalIgnoreCase)) m.Groups.Add(g);
                foreach (FamilyRecord r in Pick(m, keys)) r.Group = g;
            });
        }

        public static Manifest SetHidden(string root, string user, ICollection<string> keys, bool hidden)
        {
            return Edit(root, user, m => { foreach (FamilyRecord r in Pick(m, keys)) r.Hidden = hidden; });
        }

        public static Manifest SetDescription(string root, string user, ICollection<string> keys, string text)
        {
            return Edit(root, user, m => { foreach (FamilyRecord r in Pick(m, keys)) r.Description = (text ?? "").Trim(); });
        }

        /// <summary>replace: the families get exactly these tags. Otherwise the tags are added to what each already has.</summary>
        public static Manifest SetTags(string root, string user, ICollection<string> keys, IList<string> tags, bool replace)
        {
            return Edit(root, user, m =>
            {
                foreach (FamilyRecord r in Pick(m, keys))
                {
                    var next = replace ? new List<string>() : new List<string>(r.Tags ?? new List<string>());
                    foreach (string t in tags)
                        if (!next.Contains(t, StringComparer.OrdinalIgnoreCase)) next.Add(t);
                    r.Tags = next;
                }
            });
        }

        /// <summary>"pump, LTHW; plant" -> pump | LTHW | plant</summary>
        public static List<string> ParseTags(string text)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return (text ?? "").Split(',', ';').Select(t => t.Trim()).Where(t => t.Length > 0 && seen.Add(t)).ToList();
        }
    }

    /// <summary>Keyword search and the sort orders.</summary>
    public static class FcQuery
    {
        public const string SortNameAz = "Name A to Z";
        public const string SortNameZa = "Name Z to A";
        public const string SortNewest = "Newest first";
        public const string SortOldest = "Oldest first";
        public const string SortCategory = "Category";
        public const string SortYear = "Revit version";
        public static readonly string[] Sorts = { SortNameAz, SortNameZa, SortNewest, SortOldest, SortCategory, SortYear };

        /// <summary>Everything a keyword can hit, lower case.</summary>
        public static string Haystack(FamilyRecord r)
        {
            var sb = new StringBuilder();
            sb.Append(r.Name).Append('\n').Append(FcCore.CategoryOf(r)).Append('\n').Append(FcCore.DisciplineOf(r)).Append('\n')
              .Append(FcCore.GroupOf(r)).Append('\n').Append(r.Description).Append('\n').Append(r.RevitVersion).Append('\n')
              .Append(r.Version).Append('\n').Append(r.PublishedBy).Append('\n');
            foreach (string t in r.Tags ?? new List<string>()) sb.Append(t).Append('\n');
            foreach (string t in r.Types ?? new List<string>()) sb.Append(t).Append('\n');
            return sb.ToString().ToLowerInvariant();
        }

        private sealed class Term
        {
            public string Text;
            public bool Not;
        }

        /// <summary>
        /// The search box, read the way Content Catalog reads it: words together must all match (pump lthw), OR between
        /// words matches either (couch OR sofa), ! in front leaves a word out (cabinet !upper), quotes keep a phrase
        /// together ("3 drawer"). Returns a test for a haystack; null for an empty box.
        /// </summary>
        public static Func<string, bool> Parse(string query)
        {
            List<List<Term>> groups = Read(query);
            if (groups.Count == 0) return null;
            return hay => groups.Any(g => g.All(t => hay.Contains(t.Text) != t.Not));
        }

        /// <summary>The words a search asks for (lower case), without the ones it leaves out.</summary>
        public static List<string> Words(string query)
        {
            return Read(query).SelectMany(g => g).Where(t => !t.Not).Select(t => t.Text).Distinct().ToList();
        }

        /// <summary>The first type name a search hits, with how many more do; null when no type is why the family was found.</summary>
        public static string TypeHit(FamilyRecord r, IList<string> words)
        {
            if (words == null || words.Count == 0 || r.Types == null) return null;
            List<string> hits = r.Types.Where(t => !string.IsNullOrEmpty(t) && words.Any(w => t.ToLowerInvariant().Contains(w))).ToList();
            if (hits.Count == 0) return null;
            return "Type: " + hits[0] + (hits.Count > 1 ? "  (+" + (hits.Count - 1) + " more)" : "");
        }

        private static List<List<Term>> Read(string query)
        {
            var groups = new List<List<Term>> { new List<Term>() };
            string q = (query ?? "").Trim();
            int i = 0;
            while (i < q.Length)
            {
                if (char.IsWhiteSpace(q[i])) { i++; continue; }
                bool not = false;
                if (q[i] == '!' || (q[i] == '-' && i + 1 < q.Length && !char.IsWhiteSpace(q[i + 1]))) { not = true; i++; }
                string word;
                if (i < q.Length && q[i] == '"')
                {
                    int end = q.IndexOf('"', i + 1);
                    if (end < 0) end = q.Length;
                    word = q.Substring(i + 1, end - i - 1);
                    i = Math.Min(q.Length, end + 1);
                }
                else
                {
                    int start = i;
                    while (i < q.Length && !char.IsWhiteSpace(q[i])) i++;
                    word = q.Substring(start, i - start);
                    if (!not && word == "OR")
                    {
                        if (groups[groups.Count - 1].Count > 0) groups.Add(new List<Term>());
                        continue;
                    }
                }
                word = word.Trim().ToLowerInvariant();
                if (word.Length > 0) groups[groups.Count - 1].Add(new Term { Text = word, Not = not });
            }
            groups.RemoveAll(g => g.Count == 0);
            return groups;
        }

        public static IEnumerable<FamilyRecord> Sort(IEnumerable<FamilyRecord> families, string sort)
        {
            StringComparer cmp = StringComparer.OrdinalIgnoreCase;
            switch (sort)
            {
                case SortNameZa: return families.OrderByDescending(f => f.Name, cmp);
                case SortNewest: return families.OrderByDescending(f => FcCore.PublishedOf(f)).ThenBy(f => f.Name, cmp);
                case SortOldest: return families.OrderBy(f => FcCore.PublishedOf(f)).ThenBy(f => f.Name, cmp);
                case SortCategory: return families.OrderBy(f => FcCore.CategoryOf(f), cmp).ThenBy(f => f.Name, cmp);
                case SortYear: return families.OrderBy(f => FcCore.YearOf(f)).ThenBy(f => f.Name, cmp);
                default: return families.OrderBy(f => f.Name, cmp);
            }
        }
    }

    /// <summary>Where the browse tree is filtered to. A null field does not filter.</summary>
    public sealed class FcScope
    {
        public string Group;
        public string Discipline;
        public bool? System;
        public string Category;

        public bool Holds(FamilyRecord r)
        {
            StringComparison c = StringComparison.OrdinalIgnoreCase;
            if (Group != null && !string.Equals(FcCore.GroupOf(r), Group, c)) return false;
            if (Discipline != null && !string.Equals(FcCore.DisciplineOf(r), Discipline, c)) return false;
            if (System != null && r.SystemFamily != System.Value) return false;
            if (Category != null && !string.Equals(FcCore.CategoryOf(r), Category, c)) return false;
            return true;
        }

        public string Path()
        {
            var parts = new List<string>();
            if (Group != null) parts.Add(Group);
            if (Discipline != null) parts.Add(Discipline);
            if (System == true) parts.Add(PathRules.SystemFolder);
            if (Category != null) parts.Add(Category);
            return parts.Count == 0 ? "All families" : string.Join("  /  ", parts);
        }

        public string Id() { return (Group ?? "*") + "|" + (Discipline ?? "*") + "|" + (System == null ? "*" : System.Value ? "s" : "l") + "|" + (Category ?? "*"); }
    }

    /// <summary>One line of the browse tree, before it is drawn: Group, then Discipline, then (System Families, then) Category.</summary>
    public sealed class FcBranch
    {
        public string Label;
        public int Count;
        public FcScope Scope;
        /// <summary>A catalogue group the app can rename, reorder and delete (not All, not Ungrouped).</summary>
        public bool IsGroup;
        public List<FcBranch> Children = new List<FcBranch>();
    }

    public static class FcTree
    {
        /// <summary>
        /// The groups in the manifest's order (empty ones too when showEmpty: the app has to show a group before anything
        /// is in it), then the disciplines of the families in no group, with no heading over them. Disciplines in the
        /// order the Harvester lists them.
        /// </summary>
        public static List<FcBranch> Build(IList<FamilyRecord> families, IList<string> groups, bool showEmpty)
        {
            StringComparer cmp = StringComparer.OrdinalIgnoreCase;
            var result = new List<FcBranch>
            {
                new FcBranch { Label = "All families", Count = families.Count, Scope = new FcScope() },
            };

            var names = new List<string>(groups ?? new List<string>());
            bool anyUngrouped = families.Any(f => FcCore.GroupOf(f) == FcCore.Ungrouped);
            if (anyUngrouped || names.Count == 0) names.Add(FcCore.Ungrouped);

            foreach (string g in names)
            {
                List<FamilyRecord> inGroup = families.Where(f => cmp.Equals(FcCore.GroupOf(f), g)).ToList();
                bool real = g != FcCore.Ungrouped;
                if (inGroup.Count == 0 && !(real && showEmpty)) continue;

                var gb = new FcBranch { Label = g, Count = inGroup.Count, Scope = new FcScope { Group = g }, IsGroup = real };
                foreach (IGrouping<string, FamilyRecord> d in inGroup.GroupBy(f => FcCore.DisciplineOf(f), cmp).OrderBy(x => DisciplineRank(x.Key)).ThenBy(x => x.Key, cmp))
                {
                    var db = new FcBranch { Label = d.Key, Count = d.Count(), Scope = new FcScope { Group = g, Discipline = d.Key } };
                    AddCategories(db, d.Where(f => !f.SystemFamily), g, d.Key, false);

                    List<FamilyRecord> system = d.Where(f => f.SystemFamily).ToList();
                    if (system.Count > 0)
                    {
                        var sb = new FcBranch
                        {
                            Label = PathRules.SystemFolder,
                            Count = system.Count,
                            Scope = new FcScope { Group = g, Discipline = d.Key, System = true },
                        };
                        AddCategories(sb, system, g, d.Key, true);
                        db.Children.Add(sb);
                    }
                    gb.Children.Add(db);
                }
                // families in no group need no heading of their own: their disciplines stand beside the groups
                if (real) result.Add(gb);
                else result.AddRange(gb.Children);
            }
            return result;
        }

        private static void AddCategories(FcBranch parent, IEnumerable<FamilyRecord> families, string group, string discipline, bool system)
        {
            StringComparer cmp = StringComparer.OrdinalIgnoreCase;
            foreach (IGrouping<string, FamilyRecord> c in families.GroupBy(f => FcCore.CategoryOf(f), cmp).OrderBy(x => x.Key, cmp))
                parent.Children.Add(new FcBranch
                {
                    Label = c.Key,
                    Count = c.Count(),
                    Scope = new FcScope { Group = group, Discipline = discipline, System = system, Category = c.Key },
                });
        }

        // Transfer Single's order of headings (TsCore), which the Harvester files families under. Family Management Placer
        // groups its categories by this order too (FmpCore.Organise), with FhvGroups.Classify and FcIcons: change it here only.
        public static readonly string[] DisciplineOrder =
        {
            "Tags", "Mechanical & Plumbing", "Electrical", FcCore.Hangers, "Architecture", "Structure", "Civil", "Detail Symbols", "Misc",
        };

        public static int DisciplineRank(string discipline)
        {
            int at = Array.FindIndex(DisciplineOrder, d => string.Equals(d, discipline, StringComparison.OrdinalIgnoreCase));
            return at < 0 ? DisciplineOrder.Length : at;
        }
    }
}
