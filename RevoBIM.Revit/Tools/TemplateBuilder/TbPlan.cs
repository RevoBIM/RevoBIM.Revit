using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.Serialization;
using RevoBIM.Tools.ModelCleanup;

namespace RevoBIM.Tools.TemplateBuilder
{
    /// <summary>One thing in the project that can be kept or removed. An item can stand for several elements (all the text in the views).</summary>
    public sealed class TbItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public string Uid = "", Key = "";
        public string Name { get; set; } = "";
        public string Folder { get; set; } = "";
        /// <summary>The elements it stands for, in the document it was read from.</summary>
        public List<long> Ids = new List<long>();
        /// <summary>The Uids of other items that have to stay if this one does: a plan's level, a dependent's parent.</summary>
        public List<string> Needs = new List<string>();
        /// <summary>False only when Revit reports it unused.</summary>
        public bool Used = true;
        public bool IsNew;
        /// <summary>Why it always stays, or "": the starting view.</summary>
        public string Locked = "";

        private bool ticked;
        public Action Toggled;
        public bool Ticked
        {
            get { return ticked; }
            set
            {
                if (ticked == value) return;
                ticked = value;
                Tell("Ticked");
                Toggled?.Invoke();
            }
        }

        public bool Remove;
        public string Why = "";

        // For the window.
        public string IdText { get { return Ids.Count == 1 ? Ids[0].ToString() : ""; } }
        public string UsedText { get { return Used ? "Used" : "Unused"; } }
        public string NewText { get { return IsNew ? "New" : ""; } }
        public string Outcome { get { return Remove ? "Remove" : Why.Length > 0 ? "Keep: " + Why : "Keep"; } }
        public string this[string key] { get { return key == "state" ? (Remove ? "red" : "") : key == "tip" ? Name + (Folder.Length > 0 ? "\n" + Folder : "") + (Why.Length > 0 ? "\n" + Why : "") : ""; } }

        /// <summary>What happens to it may have changed.</summary>
        public void Changed() { Tell("Outcome"); Tell("Item[]"); }

        internal void Tell(string property) { PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property)); }
    }

    /// <summary>One row of the settings: a category of the open project and what is done with it.</summary>
    public sealed class TbCategory
    {
        public string Key = "", Group = "", Name = "", Start = TbMode.KeepAll, Mode = TbMode.KeepAll, Note = "";
        /// <summary>Its place in the order of removal.</summary>
        public int Stage;
        /// <summary>Whether Revit can say which of these are unused.</summary>
        public bool CanBeUnused;
        public List<TbItem> Items = new List<TbItem>();

        public IEnumerable<string> Modes { get { return TbMode.All.Where(m => m != TbMode.RemoveUnused || CanBeUnused); } }
        public int Going { get { return Items.Count(i => i.Remove); } }
        public int NewCount { get { return Items.Count(i => i.IsNew); } }
    }

    /// <summary>A Project Information parameter that can hold a version, a date or a name.</summary>
    [DataContract]
    public sealed class TbParameter
    {
        [DataMember] public string Name = "";
        [DataMember] public string Value = "";
        [DataMember] public bool Whole;
        [DataMember] public bool ReadOnly;
        public override string ToString() { return Name; }
    }

    /// <summary>The project as read: every category with its items, and the facts the window shows.</summary>
    public sealed class TbProject
    {
        public string Title = "", Path = "", Year = "", Route = "", User = "";
        public bool Workshared, Cloud, Modified;
        /// <summary>Changes with every save, so a retry can tell the main file is still the one that was built from.</summary>
        public string Stamp = "";
        public List<TbCategory> Categories = new List<TbCategory>();
        public List<TbParameter> Parameters = new List<TbParameter>();
        /// <summary>What always stays, for the preview.</summary>
        public List<string> AlwaysKept = new List<string>();
        /// <summary>From the settings: views named with one of these stay.</summary>
        public List<string> KeepWords = new List<string>();

        public IEnumerable<TbItem> Items { get { return Categories.SelectMany(c => c.Items); } }
    }

    /// <summary>What goes, what stays and why. No Revit in here.</summary>
    public static class TbPlan
    {
        /// <summary>Puts saved settings onto the project as it is now. An item is found by its id, then by its name.</summary>
        public static void Apply(TbProject project, TbSettings settings)
        {
            project.KeepWords = McuCore.SplitWords(settings == null ? TbSettings.StartWords : settings.KeepWords);
            foreach (TbCategory category in project.Categories)
            {
                TbCategorySetting saved = settings == null ? null : settings.For(category.Key);
                category.Mode = saved != null && category.Modes.Contains(saved.Mode) ? saved.Mode
                    : saved == null && settings != null && settings.Purge && TbClean.CanPurge(category) ? TbMode.RemoveUnused : category.Start;
                if (saved == null)
                {
                    foreach (TbItem item in category.Items)
                    {
                        item.IsNew = false;
                        item.Ticked = MeansKeep(category.Mode);
                    }
                    continue;
                }
                // Keep all with nothing listed is saved for every item ticked, to keep the settings small.
                bool every = category.Mode == TbMode.KeepAll && saved.Ticked.Count == 0;
                var present = new HashSet<string>(category.Items.Select(i => i.Uid));
                var uids = new HashSet<string>(saved.Ticked.Select(p => p.Uid));
                // By name only for a pick whose element has gone, so a new item that took over an old name is not ticked twice.
                var keys = new HashSet<string>(saved.Ticked.Where(p => !present.Contains(p.Uid)).Select(p => p.Key), StringComparer.OrdinalIgnoreCase);
                var known = new HashSet<string>(saved.Known);
                foreach (TbItem item in category.Items)
                {
                    bool byName = keys.Contains(item.Key);
                    item.Ticked = every || uids.Contains(item.Uid) || byName;
                    item.IsNew = !byName && !known.Contains(TbJson.Hash(item.Uid));
                }
            }
            Decide(project);
        }

        /// <summary>
        /// The project's modes and ticks written into the settings. Categories the settings know but this project lacks are left in.
        /// seen: everything here now counts as known, as when the settings are saved; otherwise what was new stays new.
        /// </summary>
        public static void Capture(TbProject project, TbSettings settings, bool seen)
        {
            foreach (TbCategory category in project.Categories)
            {
                TbCategorySetting saved = settings.For(category.Key);
                bool first = saved == null;
                if (first) settings.Categories.Add(saved = new TbCategorySetting { Key = category.Key });
                saved.Mode = category.Mode;
                saved.Ticked = category.Items.Where(i => i.Ticked && (category.Mode != TbMode.KeepAll || category.Items.Any(other => !other.Ticked))).Select(i => new TbPick { Uid = i.Uid, Key = i.Key }).ToList();
                if (seen || first) saved.Known = category.Items.Select(i => TbJson.Hash(i.Uid)).ToList();
            }
        }

        public static bool Removes(string mode, TbItem item)
        {
            switch (mode)
            {
                case TbMode.KeepTicked: return !item.Ticked;
                case TbMode.RemoveTicked: return item.Ticked;
                case TbMode.RemoveUnused: return !item.Used && !item.Ticked;
                case TbMode.RemoveAll: return true;
                default: return false;
            }
        }

        /// <summary>Sets Remove and Why on every item. What a kept item needs is kept too, however it was set.</summary>
        public static void Decide(TbProject project)
        {
            var byUid = new Dictionary<string, TbItem>();
            foreach (TbCategory category in project.Categories)
                foreach (TbItem item in category.Items)
                {
                    item.Remove = item.Locked.Length == 0 && Removes(category.Mode, item);
                    item.Why = item.Locked;
                    if (item.Remove && category.Key.StartsWith("view:", StringComparison.Ordinal) && McuCore.HasKeepWord(item.Name, project.KeepWords))
                    {
                        item.Remove = false;
                        item.Why = "a word in its name";
                    }
                    byUid[item.Uid] = item;
                }
            var kept = new Queue<TbItem>(byUid.Values.Where(i => !i.Remove));
            while (kept.Count > 0)
            {
                TbItem item = kept.Dequeue();
                foreach (string uid in item.Needs)
                {
                    TbItem needed;
                    if (!byUid.TryGetValue(uid, out needed) || !needed.Remove) continue;
                    needed.Remove = false;
                    needed.Why = "needed by " + item.Name;
                    kept.Enqueue(needed);
                }
            }
        }

        /// <summary>New items a Keep ticked category is about to remove: the confirm step asks about these.</summary>
        public static List<TbItem> NewAndGoing(TbProject project)
        {
            return project.Categories.Where(c => c.Mode == TbMode.KeepTicked).SelectMany(c => c.Items).Where(i => i.IsNew && i.Remove).ToList();
        }

        /// <summary>In these two a tick means the item stays, so the ticks are carried from one to the other.</summary>
        private static bool MeansKeep(string mode) { return mode == TbMode.KeepTicked || mode == TbMode.KeepAll; }

        /// <summary>Changing the mode never turns ticks that meant keep into ticks that mean remove.</summary>
        public static void SetMode(TbCategory category, string mode)
        {
            if (category.Mode == mode) return;
            bool carried = MeansKeep(category.Mode) && MeansKeep(mode);
            category.Mode = mode;
            if (carried) return;
            foreach (TbItem item in category.Items) item.Ticked = MeansKeep(mode);
        }
    }
}
