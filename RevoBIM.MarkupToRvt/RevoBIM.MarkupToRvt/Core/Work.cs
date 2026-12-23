using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt.Core
{
    /// <summary>A saved job in the list.</summary>
    internal sealed class SavedJob
    {
        internal string Folder;
        internal MrJob Job;

        internal static List<SavedJob> All()
        {
            if (!Directory.Exists(MrJob.Root)) return new List<SavedJob>();
            return Directory.GetDirectories(MrJob.Root).Select(folder => new SavedJob { Folder = folder, Job = MrFile.Read<MrJob>(MrJob.FileOf(folder)) }).Where(one => one.Job != null)
                .OrderByDescending(one => one.Job.Sent, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>The families marked as favourites, by family and type, so they outlive an id that changes.</summary>
    [DataContract]
    internal sealed class Favourites
    {
        [DataMember(Name = "names")] public List<string> Names = new List<string>();
        private string folder;

        internal static Favourites Load(string folder)
        {
            Favourites one = MrFile.Read<Favourites>(Path.Combine(folder, "favourites.json")) ?? new Favourites();
            one.Names = one.Names ?? new List<string>();
            one.folder = folder;
            return one;
        }

        internal static string NameOf(MrFamily family) { return family.Category + " | " + family.Family + " : " + family.Name; }
        internal bool Has(MrFamily family) { return Names.Contains(NameOf(family)); }

        internal void Set(MrFamily family, bool on)
        {
            Names.Remove(NameOf(family));
            if (on) Names.Add(NameOf(family));
            MrFile.Write(Path.Combine(folder, "favourites.json"), this);
        }
    }

    /// <summary>
    /// The job that is open: its files as Revit last wrote them, and what has been asked of Revit. Look() is called a few times a second and
    /// says what is new; nothing here knows of a window.
    /// </summary>
    internal sealed class Work
    {
        internal readonly string Folder;
        internal MrJob Job;
        internal MrStock Stock;
        internal Favourites Liked;
        internal bool Linked;
        internal readonly Dictionary<string, MrPlan> Plans = new Dictionary<string, MrPlan>();

        private readonly Dictionary<string, DateTime> seen = new Dictionary<string, DateTime>();
        private readonly Dictionary<string, MrAsk> waiting = new Dictionary<string, MrAsk>();

        internal Work(string folder)
        {
            Folder = folder;
            Liked = Favourites.Load(folder);
            Look();
        }

        internal sealed class News
        {
            internal bool Job, Stock, Link;
            internal List<string> Plans = new List<string>();
            internal List<MrAnswer> Answers = new List<MrAnswer>();
            internal bool Any { get { return Job || Stock || Link || Plans.Count > 0 || Answers.Count > 0; } }
        }

        /// <summary>True when the file is another than the last time.</summary>
        private bool Changed(string path)
        {
            DateTime now = File.GetLastWriteTimeUtc(path); // a year long past when there is none
            if (seen.TryGetValue(path, out DateTime before) && before == now) return false;
            seen[path] = now;
            return true;
        }

        internal News Look()
        {
            var news = new News();
            if (Changed(MrJob.FileOf(Folder)) || Job == null)
            {
                MrJob job = MrFile.Read<MrJob>(MrJob.FileOf(Folder));
                if (job != null) { Job = job; news.Job = true; }
            }
            foreach (string key in Job?.Plans ?? new List<string>())
            {
                if (!Changed(MrJob.PlanOf(Folder, key))) continue;
                MrPlan plan = MrFile.Read<MrPlan>(MrJob.PlanOf(Folder, key));
                if (plan == null) { Plans.Remove(key); continue; }
                Plans[key] = plan;
                news.Plans.Add(key);
            }
            if (Changed(MrJob.CatalogueOf(Folder)))
            {
                Stock = MrFile.Read<MrStock>(MrJob.CatalogueOf(Folder)) ?? Stock;
                news.Stock = true;
            }
            bool linked = MrLink.Listening(Folder);
            if (linked != Linked) { Linked = linked; news.Link = true; }
            foreach (string id in waiting.Keys.ToList())
            {
                MrAnswer answer = MrAnswer.Take(Folder, id);
                if (answer == null) continue;
                waiting.Remove(id);
                news.Answers.Add(answer);
            }
            if (!linked && waiting.Count > 0) waiting.Clear(); // nobody is left to answer
            return news;
        }

        internal MrLines Lines(string key) { return Plans.TryGetValue(key, out MrPlan plan) && plan.Lines == Path.GetFileName(plan.Lines) ? MrLines.Read(Path.Combine(MrJob.ViewOf(Folder, key), plan.Lines)) : null; }

        internal bool Waiting(string verb) { return waiting.Values.Any(one => one.Verb == verb); }

        /// <summary>False when no Revit has the project open.</summary>
        internal bool Ask(MrAsk ask)
        {
            if (!Linked) return false;
            waiting[ask.Send(Folder)] = ask;
            return true;
        }

        // ============================================================ finding things

        /// <summary>Every word typed has to be in it, in any order.</summary>
        internal static bool Matches(string text, string typed)
        {
            return (typed ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).All(word => text.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }

        internal List<MrFamily> Families(string category, string typed, bool liked, bool used)
        {
            if (Stock == null) return new List<MrFamily>();
            return Stock.Families.Where(one => (string.IsNullOrEmpty(category) || one.Category == category) && (!used || one.Used > 0) && (!liked || Liked.Has(one)) && Matches(one.Family + " " + one.Name + " " + one.Category, typed)).ToList();
        }
    }
}
