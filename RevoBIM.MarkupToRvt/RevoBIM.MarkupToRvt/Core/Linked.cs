using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows.Media.Imaging;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt.Core
{
    /// <summary>A PDF or DWG linked to a plan. The file is copied into the job, so the job stays whole when the original moves or is reissued.</summary>
    [DataContract]
    internal sealed class Linked
    {
        [DataMember(Name = "id")] internal string Id = "";
        [DataMember(Name = "name")] internal string Name = "";
        [DataMember(Name = "from")] internal string From = "";
        [DataMember(Name = "page")] internal int Page;
        [DataMember(Name = "pages")] internal int Pages = 1;
        [DataMember(Name = "fit")] internal Fit Fit;
        /// <summary>The part of the drawing that is the plan: left, low, right, high. Null for all of it.</summary>
        [DataMember(Name = "box")] internal double[] Box;
        [DataMember(Name = "accepted")] internal bool Accepted;
        /// <summary>How it was lined up, in words; empty when it has only been laid down.</summary>
        [DataMember(Name = "how")] internal string How = "";
        [DataMember(Name = "grids")] internal List<GridMiss> Grids = new List<GridMiss>();
        /// <summary>The distance at a point not used for the fit, or null when none was tried.</summary>
        [DataMember(Name = "check")] internal double? Check;
        [DataMember(Name = "shown")] internal bool Shown = true;

        internal bool Cad { get { return !Name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase); } }

        // What is read from it.
        internal MrLines All, Lines;
        internal Sheet Sheet;
        internal BitmapSource Picture;
        internal List<LayerGroup> Groups = new List<LayerGroup>();
        internal string Trouble = "";
        /// <summary>Earlier fits, for Undo.</summary>
        internal Stack<Fit> Before = new Stack<Fit>();

        /// <summary>Read from a file, a class starts with none of the values given above: they are given here.</summary>
        [OnDeserializing]
        private void Start(StreamingContext context)
        {
            Id = Name = From = How = Trouble = "";
            Pages = 1; Shown = true;
            Grids = new List<GridMiss>(); Groups = new List<LayerGroup>(); Before = new Stack<Fit>();
        }

        /// <summary>Only what is inside the box, from here on.</summary>
        internal void Cut()
        {
            Lines = All == null || Box == null ? All : SheetMaker.Inside(All, Box);
            Groups = Lines == null ? new List<LayerGroup>() : LayerGroup.Of(Lines);
        }

        /// <summary>The worst error known, or null when nothing has been measured.</summary>
        internal double? Worst
        {
            get
            {
                double? grids = Grids.Count > 0 ? Grids.Max(one => one.Mm) : (double?)null;
                return Check == null ? grids : grids == null ? Check : Math.Max(grids.Value, Check.Value);
            }
        }

        /// <summary>Lined up another way: what was measured before no longer holds.</summary>
        internal void Refit(Fit fit, string how)
        {
            if (Fit != null) Before.Push(Fit);
            Fit = fit; How = how; Grids = new List<GridMiss>(); Check = null; Accepted = false;
        }
    }

    [DataContract]
    internal sealed class LinkedList { [DataMember(Name = "drawings")] internal List<Linked> Drawings = new List<Linked>(); }

    /// <summary>The drawings of a plan on disk, beside the plan.</summary>
    internal static class Drawings
    {
        internal static readonly string[] Kinds = { ".pdf", ".dwg", ".dxf" };

        private static string ListOf(string folder, string key) { return Path.Combine(MrJob.ViewOf(folder, key), "drawings.json"); }
        private static string PlaceOf(string folder, string key, Linked one) { return Path.Combine(MrJob.ViewOf(folder, key), "source", one.Id); }
        internal static string FileOf(string folder, string key, Linked one) { return Path.Combine(PlaceOf(folder, key, one), "drawing" + Path.GetExtension(one.Name).ToLowerInvariant()); }

        internal static List<Linked> Load(string folder, string key)
        {
            // The id is a folder's name, so only one made here is used.
            return (MrFile.Read<LinkedList>(ListOf(folder, key))?.Drawings ?? new List<Linked>()).Where(one => one != null && Guid.TryParseExact(one.Id, "N", out _) && Kinds.Contains(Path.GetExtension(one.Name ?? "").ToLowerInvariant())).ToList();
        }

        internal static void Save(string folder, string key, List<Linked> drawings) { MrFile.Write(ListOf(folder, key), new LinkedList { Drawings = drawings }); }

        internal static Linked Copy(string folder, string key, string path)
        {
            var one = new Linked { Id = Guid.NewGuid().ToString("N"), Name = Path.GetFileName(path), From = path };
            Directory.CreateDirectory(PlaceOf(folder, key, one));
            File.Copy(path, FileOf(folder, key, one), true);
            return one;
        }

        internal static void Remove(string folder, string key, Linked one)
        {
            try { Directory.Delete(PlaceOf(folder, key, one), true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        /// <summary>Reads a drawing's page, from what was read the last time when it is there. Not for the window's own thread: a busy sheet takes seconds.</summary>
        internal static void Read(string folder, string key, Linked one)
        {
            string file = FileOf(folder, key, one), stem = Path.Combine(PlaceOf(folder, key, one), "page" + one.Page + "_v1");
            MrLines lines = MrLines.Read(stem + ".mrl");
            Sheet sheet = lines == null ? null : MrFile.Read<Sheet>(stem + ".json");
            if (sheet == null)
            {
                if (one.Cad) { Dwg(file, stem); lines = MrLines.Read(stem + ".mrl"); sheet = MrFile.Read<Sheet>(stem + ".json"); }
                else
                {
                    lines = Pdf.Read(file, one.Page, out sheet);
                    lines.Write(stem + ".mrl");
                    MrFile.Write(stem + ".json", sheet);
                }
                if (lines == null || sheet == null) throw new InvalidDataException("What was read from this drawing could not be kept. Is the disk full?");
            }
            one.All = lines;
            one.Sheet = sheet;
            one.Pages = sheet.Pages;
            one.Picture = sheet.Scan && !one.Cad ? Pdf.Picture(file, one.Page, 5000) : null;
            one.Cut();
        }

        /// <summary>DWG and DXF are read by a small program of their own: the library for them needs a newer .NET than this one.</summary>
        private static void Dwg(string file, string stem)
        {
            string reader = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Dwg", "RevoBIM.DwgReader.exe");
            if (!File.Exists(reader)) throw new InvalidDataException("The DWG reader is missing from the app's folder. Install the app again.");
            var start = new ProcessStartInfo(reader, "\"" + file + "\" \"" + stem + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            using (Process process = Process.Start(start))
            {
                var said = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(180000)) { try { process.Kill(); } catch (InvalidOperationException) { } throw new InvalidDataException("This drawing took more than three minutes to read, so it was stopped."); }
                if (process.ExitCode == 0) return;
                string why = said.Result.Trim();
                // 1 is the reader's own refusal, in words for people. Anything else is .NET not starting it.
                throw new InvalidDataException(process.ExitCode == 1 && why.Length > 0 ? why : "The DWG reader could not start. It needs Microsoft's .NET 8 or later, which Revit 2025 and later install.");
            }
        }

        /// <summary>Where a drawing is first laid down: a DWG where it says it is when that is on the plan, else in the middle at the plan's scale.</summary>
        internal static Fit First(Linked one, MrPlan plan, double[] extent)
        {
            double[] middle = { (extent[0] + extent[2]) / 2, (extent[1] + extent[3]) / 2 }, own = Extent(one);
            if (one.Cad && own[0] < extent[2] && own[2] > extent[0] && own[1] < extent[3] && own[3] > extent[1]) return new Fit();
            return Fit.Of(one.Cad ? 1 : Math.Max(1, plan.Scale), Math.Atan2(plan.Right[1], plan.Right[0]), new[] { (own[0] + own[2]) / 2, (own[1] + own[3]) / 2 }, middle);
        }

        /// <summary>Left, low, right, high, in the drawing's own millimetres.</summary>
        internal static double[] Extent(Linked one)
        {
            if (one.Box != null) return one.Box;
            if (!one.Cad) return new[] { 0, 0, one.Sheet.Width, one.Sheet.Height };
            return Extent(one.Lines);
        }

        internal static double[] Extent(MrLines lines)
        {
            double left = double.MaxValue, low = double.MaxValue, right = double.MinValue, high = double.MinValue;
            foreach (MrLayer layer in lines.Layers) for (int n = 0; n + 1 < layer.Xy.Length; n += 2)
            {
                left = Math.Min(left, layer.Xy[n]); right = Math.Max(right, layer.Xy[n]); low = Math.Min(low, layer.Xy[n + 1]); high = Math.Max(high, layer.Xy[n + 1]);
            }
            return left > right ? new double[] { 0, 0, 1, 1 } : new[] { left + lines.OriginX, low + lines.OriginY, right + lines.OriginX, high + lines.OriginY };
        }
    }
}
