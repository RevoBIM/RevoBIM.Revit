using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevoBIM.Tools.TableGen
{
    /// <summary>
    /// Draws a <see cref="TgTable"/> in Revit. Drafting views and legends get the table as real annotation: a filled region
    /// per shaded run of cells, detail lines for the borders (thin, medium and thick line styles, joined into the longest
    /// runs) and a text note per cell in a text type matching the cell's font. Schedules get it in the header section of
    /// an otherwise empty schedule, which is how a table without model elements is made in Revit.
    /// Everything here runs inside the caller's transaction. One builder per run, so types and styles are looked up once.
    /// </summary>
    public sealed class TgBuilder
    {
        public const string Prefix = "RevoBIM_TableGen_";
        /// <summary>Space between a cell's edge and its text, in Excel millimetres.</summary>
        private const double PadMm = 0.9;
        /// <summary>A font's capital height against its point size: Revit sizes text by capital height.</summary>
        private const double CapHeight = 0.70;

        private readonly Document doc;
        private readonly Dictionary<string, ElementId> textTypes = new Dictionary<string, ElementId>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ElementId> fillTypes = new Dictionary<string, ElementId>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, GraphicsStyle> lineStyles = new Dictionary<int, GraphicsStyle>();
        private readonly Dictionary<string, ElementId> imageTypes = new Dictionary<string, ElementId>(StringComparer.OrdinalIgnoreCase);
        private ElementId invisibleStyle;
        private ElementId solidPattern;

        public readonly List<string> Notes = new List<string>();

        public TgBuilder(Document doc)
        {
            this.doc = doc;
        }

        private void Note(string text)
        {
            if (!Notes.Contains(text)) Notes.Add(text);
        }

        // ------------------------------------------------------------------ views

        /// <summary>A new, empty view of the link's kind, named as asked (with a number added if the name is taken).</summary>
        public View CreateView(string viewType, string name)
        {
            View view;
            if (viewType == TgLink.Schedule)
            {
                // a schedule with no fields has no body: only its header section shows. The category is one that
                // nobody schedules, so it never collides with a real schedule's settings.
                ViewSchedule vs;
                try
                {
                    vs = ViewSchedule.CreateSchedule(doc, new ElementId(BuiltInCategory.OST_NurseCallDevices));
                }
                catch (Exception)
                {
                    // that category cannot be scheduled in this Revit: a multi-category schedule does the same job
                    vs = ViewSchedule.CreateSchedule(doc, ElementId.InvalidElementId);
                }
                view = vs;
            }
            else if (viewType == TgLink.Legend)
            {
                // Revit's API cannot make a legend from nothing: an existing one is duplicated (without its contents)
                View source = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                    .Where(v => v.ViewType == ViewType.Legend && !v.IsTemplate).OrderBy(v => v.Id.Value).FirstOrDefault();
                if (source == null)
                    throw new TgException("This project has no legend to copy, and Revit cannot create the first one through an add-in.\n\n" +
                                          "Make one with View > Legends > Legend (any name and scale), then add the table again. " +
                                          "A drafting view needs nothing like that.");
                // a legend can only be duplicated with its detailing (as in Revit's own menu); the copy is emptied below
                ViewDuplicateOption how = source.CanViewBeDuplicated(ViewDuplicateOption.WithDetailing)
                    ? ViewDuplicateOption.WithDetailing : ViewDuplicateOption.Duplicate;
                view = doc.GetElement(source.Duplicate(how)) as View;
                if (view == null) throw new InvalidOperationException("The legend could not be duplicated.");
                ClearOwned(view, true);
                TrySetScale(view, 1);
            }
            else
            {
                ViewFamilyType type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                    .FirstOrDefault(t => t.ViewFamily == ViewFamily.Drafting);
                if (type == null) throw new TgException("This project has no drafting view type.");
                view = ViewDrafting.Create(doc, type.Id);
                TrySetScale(view, 1);
            }
            Rename(view, name);
            return view;
        }

        private static void TrySetScale(View view, int scale)
        {
            try
            {
                view.Scale = scale;
            }
            catch (Exception)
            {
            }
        }

        /// <summary>Names the view; a name already in use gets " (2)", " (3)" ...</summary>
        public void Rename(View view, string wanted)
        {
            string name = CleanName(wanted);
            if (string.Equals(view.Name, name, StringComparison.Ordinal)) return;
            var taken = new HashSet<string>(new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .Where(v => v.Id != view.Id && v.ViewType == view.ViewType).Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
            string candidate = name;
            for (int n = 2; n < 200; n++)
            {
                if (!taken.Contains(candidate))
                {
                    try
                    {
                        view.Name = candidate;
                        return;
                    }
                    catch (Exception)
                    {
                        // taken by something this list does not see, or a character Revit refuses: try the next
                    }
                }
                candidate = name + " (" + n.ToString(CultureInfo.InvariantCulture) + ")";
            }
        }

        /// <summary>Revit refuses these in a view name: \ : { } [ ] | ; &lt; &gt; ? ` ~</summary>
        public static string CleanName(string name)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char ch in (name ?? "").Trim())
                sb.Append("\\:{}[]|;<>?`~".IndexOf(ch) >= 0 || ch < ' ' ? '-' : ch);
            string clean = sb.ToString().Trim();
            return clean.Length == 0 ? "Excel table" : clean;
        }

        /// <summary>
        /// Deletes what the tool draws in a view: text notes, detail lines and filled regions. Everything else a user has
        /// put there (dimensions, detail components, images) stays. With <paramref name="everything"/>, all the view owns.
        /// </summary>
        private void ClearOwned(View view, bool everything)
        {
            List<ElementId> ids = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                .Where(e => e.OwnerViewId == view.Id && e.Id != view.Id &&
                            (everything || e is TextNote || e is FilledRegion || e is CurveElement || (e is ImageInstance && OwnImage(e))))
                .Select(e => e.Id).ToList();
            if (ids.Count == 0) return;
            try
            {
                doc.Delete(ids);
            }
            catch (Exception)
            {
                // one of them cannot go (pinned, or part of the view): take the rest one at a time
                foreach (ElementId id in ids)
                {
                    try
                    {
                        if (doc.GetElement(id) != null) doc.Delete(id);
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        /// <summary>Draws the table in the view, replacing what was drawn before. Returns how many elements or cells were written.</summary>
        public int Draw(View view, TgTable table, int sizePct)
        {
            var schedule = view as ViewSchedule;
            return schedule != null ? DrawSchedule(schedule, table, sizePct) : DrawDetail(view, table, sizePct);
        }

        // ------------------------------------------------------------------ shared: colours, edges, styles

        private static Color ToColor(string hex)
        {
            try
            {
                string h = (hex ?? "").TrimStart('#');
                if (h.Length != 6) return new Color(0, 0, 0);
                return new Color(byte.Parse(h.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                                 byte.Parse(h.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                                 byte.Parse(h.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }
            catch (Exception)
            {
                return new Color(0, 0, 0);
            }
        }

        private static bool IsBlack(string hex)
        {
            return string.IsNullOrEmpty(hex) || string.Equals(hex, "#000000", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsWhite(string hex)
        {
            return string.Equals(hex, "#FFFFFF", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The border on every grid line of the table. An edge between two cells takes the heavier of the two cells'
        /// borders; an edge inside a merged block has none. h[i, j] is the line above row i under column j (i = Rows is
        /// the bottom of the table); v[i, j] is the line left of column j beside row i (j = Cols is the right side).
        /// </summary>
        private static void Edges(TgTable t, out int[,] hW, out string[,] hC, out int[,] vW, out string[,] vC)
        {
            hW = new int[t.Rows + 1, t.Cols];
            hC = new string[t.Rows + 1, t.Cols];
            vW = new int[t.Rows, t.Cols + 1];
            vC = new string[t.Rows, t.Cols + 1];
            for (int i = 0; i <= t.Rows; i++)
                for (int j = 0; j < t.Cols; j++)
                {
                    TgCell above = i > 0 ? t.Cells[i - 1, j] : null, below = i < t.Rows ? t.Cells[i, j] : null;
                    if (above != null && below != null && above.OwnerR == below.OwnerR && above.OwnerC == below.OwnerC) continue;
                    int wa = above == null ? 0 : above.Xf.BorderW[3], wb = below == null ? 0 : below.Xf.BorderW[1];
                    hW[i, j] = Math.Max(wa, wb);
                    hC[i, j] = wa >= wb && above != null ? above.Xf.BorderC[3] : below != null ? below.Xf.BorderC[1] : "#000000";
                }
            for (int i = 0; i < t.Rows; i++)
                for (int j = 0; j <= t.Cols; j++)
                {
                    TgCell left = j > 0 ? t.Cells[i, j - 1] : null, right = j < t.Cols ? t.Cells[i, j] : null;
                    if (left != null && right != null && left.OwnerR == right.OwnerR && left.OwnerC == right.OwnerC) continue;
                    int wl = left == null ? 0 : left.Xf.BorderW[2], wr = right == null ? 0 : right.Xf.BorderW[0];
                    vW[i, j] = Math.Max(wl, wr);
                    vC[i, j] = wl >= wr && left != null ? left.Xf.BorderC[2] : right != null ? right.Xf.BorderC[0] : "#000000";
                }
        }

        /// <summary>The tool's own line styles (subcategories of Lines), made the first time they are needed.</summary>
        private GraphicsStyle LineStyle(int weight)
        {
            GraphicsStyle style;
            if (lineStyles.TryGetValue(weight, out style)) return style;
            string name = Prefix + (weight >= 3 ? "Thick" : weight == 2 ? "Medium" : "Thin");
            try
            {
                Category lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
                Category sub = null;
                foreach (Category c in lines.SubCategories)
                    if (string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) sub = c;
                if (sub == null)
                {
                    sub = doc.Settings.Categories.NewSubcategory(lines, name);
                    sub.LineColor = new Color(0, 0, 0);
                    sub.SetLineWeight(weight >= 3 ? 5 : weight == 2 ? 3 : 1, GraphicsStyleType.Projection);
                    doc.Regenerate();
                }
                style = sub.GetGraphicsStyle(GraphicsStyleType.Projection);
            }
            catch (Exception err)
            {
                Note("Line style " + name + " could not be made (" + err.Message + "): Revit's default line style is used.");
                style = null;
            }
            lineStyles[weight] = style;
            return style;
        }

        private ElementId InvisibleStyle()
        {
            if (invisibleStyle != null) return invisibleStyle;
            invisibleStyle = ElementId.InvalidElementId;
            try
            {
                Category lines = doc.Settings.Categories.get_Item(BuiltInCategory.OST_Lines);
                foreach (Category c in lines.SubCategories)
                {
                    if (c.Id.Value != (long)(int)BuiltInCategory.OST_InvisibleLines) continue;
                    GraphicsStyle gs = c.GetGraphicsStyle(GraphicsStyleType.Projection);
                    if (gs != null) invisibleStyle = gs.Id;
                }
            }
            catch (Exception)
            {
            }
            return invisibleStyle;
        }

        // ------------------------------------------------------------------ drafting views and legends

        private int DrawDetail(View view, TgTable t, int sizePct)
        {
            double f = sizePct / 100.0;
            int scale = Math.Max(1, view.Scale);
            double k = f * scale / 304.8;                       // model feet for one Excel millimetre
            double minLine = doc.Application.ShortCurveTolerance * 1.05;

            var xs = new double[t.Cols + 1];
            var ys = new double[t.Rows + 1];
            for (int j = 0; j < t.Cols; j++) xs[j + 1] = xs[j] + t.ColMm[j] * k;
            for (int i = 0; i < t.Rows; i++) ys[i + 1] = ys[i] - t.RowMm[i] * k;

            ClearOwned(view, false);
            int made = 0;

            // 1. fills, behind everything: one region per run of same-coloured cells along a row
            for (int i = 0; i < t.Rows; i++)
            {
                int j = 0;
                while (j < t.Cols)
                {
                    TgCell c = t.Cells[i, j];
                    if (c.Covered || c.Xf.Fill == null || IsWhite(c.Xf.Fill))
                    {
                        j++;
                        continue;
                    }
                    int end = j + c.SpanC;
                    if (c.SpanR == 1)
                    {
                        while (end < t.Cols)
                        {
                            TgCell n = t.Cells[i, end];
                            if (n.Covered || n.SpanR != 1 || !string.Equals(n.Xf.Fill, c.Xf.Fill, StringComparison.OrdinalIgnoreCase)) break;
                            end += n.SpanC;
                        }
                    }
                    if (Region(view, c.Xf.Fill, xs[j], ys[i], xs[end], ys[i + c.SpanR], minLine)) made++;
                    j = end;
                }
            }

            // 2. borders: each grid line drawn as the longest runs of one weight and colour
            int[,] hW, vW;
            string[,] hC, vC;
            Edges(t, out hW, out hC, out vW, out vC);
            for (int i = 0; i <= t.Rows; i++)
            {
                int j = 0;
                while (j < t.Cols)
                {
                    if (hW[i, j] == 0)
                    {
                        j++;
                        continue;
                    }
                    int end = j + 1;
                    while (end < t.Cols && hW[i, end] == hW[i, j] && string.Equals(hC[i, end], hC[i, j], StringComparison.OrdinalIgnoreCase)) end++;
                    if (Line(view, hW[i, j], hC[i, j], xs[j], ys[i], xs[end], ys[i], minLine)) made++;
                    j = end;
                }
            }
            for (int j = 0; j <= t.Cols; j++)
            {
                int i = 0;
                while (i < t.Rows)
                {
                    if (vW[i, j] == 0)
                    {
                        i++;
                        continue;
                    }
                    int end = i + 1;
                    while (end < t.Rows && vW[end, j] == vW[i, j] && string.Equals(vC[end, j], vC[i, j], StringComparison.OrdinalIgnoreCase)) end++;
                    if (Line(view, vW[i, j], vC[i, j], xs[j], ys[i], xs[j], ys[end], minLine)) made++;
                    i = end;
                }
            }

            // 3. text: placed at the top of its cell, then dropped to the middle or bottom once Revit has measured it
            double pad = PadMm * k;
            var placed = new List<KeyValuePair<TextNote, double[]>>();
            for (int i = 0; i < t.Rows; i++)
                for (int j = 0; j < t.Cols; j++)
                {
                    TgCell c = t.Cells[i, j];
                    if (c.Covered || c.Text.Trim().Length == 0) continue;
                    double left = xs[j], right = xs[j + c.SpanC], top = ys[i], bottom = ys[i + c.SpanR];
                    string align = c.HAlign;
                    double x = align == "center" ? (left + right) / 2 : align == "right" ? right - pad : left + pad;
                    try
                    {
                        ElementId typeId = TextType(c.Xf, f);
                        var options = new TextNoteOptions(typeId)
                        {
                            HorizontalAlignment = align == "center" ? HorizontalTextAlignment.Center
                                                : align == "right" ? HorizontalTextAlignment.Right : HorizontalTextAlignment.Left,
                        };
                        string text = c.Text.Replace("\r\n", "\r").Replace('\n', '\r');
                        var at = new XYZ(x, top - pad * 0.5, 0);
                        TextNote note = null;
                        if (c.Xf.Wrap)
                        {
                            // a wrapping cell breaks its lines at the cell's own width (on paper)
                            double width = Math.Max(0, (right - left - 2 * pad)) / scale;
                            double min = TextElement.GetMinimumAllowedWidth(doc, typeId), max = TextElement.GetMaximumAllowedWidth(doc, typeId);
                            if (width >= min) note = TextNote.Create(doc, view.Id, at, Math.Min(width, max), text, options);
                        }
                        if (note == null) note = TextNote.Create(doc, view.Id, at, text, options);
                        placed.Add(new KeyValuePair<TextNote, double[]>(note, new[] { top, bottom, c.Xf.VAlign == "top" ? 0.0 : c.Xf.VAlign == "center" ? 1.0 : 2.0 }));
                        made++;
                    }
                    catch (Exception err)
                    {
                        Note("A cell's text could not be placed (" + err.Message + ").");
                    }
                }

            made += PlaceImages(view, t, xs, ys, k, pad);

            if (placed.Any(p => p.Value[2] > 0))
            {
                doc.Regenerate();
                foreach (KeyValuePair<TextNote, double[]> p in placed)
                {
                    if (p.Value[2] == 0) continue;
                    try
                    {
                        double height = p.Key.Height * scale;                     // the note's height is on paper
                        double cell = p.Value[0] - p.Value[1];
                        double free = cell - height - pad;                        // what is left under a top-placed note
                        if (free <= 0) continue;
                        double drop = p.Value[2] == 1.0 ? free / 2 : free;
                        ElementTransformUtils.MoveElement(doc, p.Key.Id, new XYZ(0, -drop, 0));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return made;
        }

        // ------------------------------------------------------------------ pictures

        private static readonly string[] RevitImageExts = { ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff" };

        /// <summary>An image the tool placed: its type is one of the tool's (named RevoBIM_TableGen_...).</summary>
        private bool OwnImage(Element e)
        {
            try
            {
                Element type = doc.GetElement(e.GetTypeId());
                return type != null && type.Name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// The image type for a picture, loaded into the model once per picture (named by a hash of its bytes, so the
        /// same picture in many tables or syncs is one type). Formats Revit cannot load (gif, emf, wmf) go in as png.
        /// </summary>
        private ElementId ImageTypeFor(TgImage img)
        {
            ElementId id;
            if (imageTypes.TryGetValue(img.Hash, out id)) return id;
            id = ElementId.InvalidElementId;
            try
            {
                byte[] data = img.Bytes;
                string ext = img.Ext;
                if (Array.IndexOf(RevitImageExts, ext) < 0)
                {
                    using (var input = new System.IO.MemoryStream(img.Bytes))
                    using (System.Drawing.Image picture = System.Drawing.Image.FromStream(input))
                    using (var output = new System.IO.MemoryStream())
                    {
                        picture.Save(output, System.Drawing.Imaging.ImageFormat.Png);
                        data = output.ToArray();
                        ext = ".png";
                    }
                }
                string file = Prefix + img.Hash + ext;
                ImageType type = new FilteredElementCollector(doc).OfClass(typeof(ImageType)).Cast<ImageType>()
                    .FirstOrDefault(x => string.Equals(x.Name, file, StringComparison.OrdinalIgnoreCase));
                if (type == null)
                {
                    string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RevoBIM_TableGen");
                    System.IO.Directory.CreateDirectory(folder);
                    string path = System.IO.Path.Combine(folder, file);
                    System.IO.File.WriteAllBytes(path, data);
                    // Import keeps the picture inside the model: the temporary file is not needed afterwards
                    type = ImageType.Create(doc, new ImageTypeOptions(path, false, ImageTypeSource.Import));
                    TgLog.Write("image: loaded '" + img.Name + "' as image type '" + type.Name + "' (" + type.WidthInPixels + " x " + type.HeightInPixels + " px)");
                    try
                    {
                        System.IO.File.Delete(path);
                    }
                    catch (Exception)
                    {
                    }
                }
                id = type.Id;
            }
            catch (Exception err)
            {
                Note("Picture \"" + img.Name + "\" could not be loaded into Revit (" + err.Message + ").");
                TgLog.Write("image: '" + img.Name + "' (" + img.Ext + ", " + (img.Bytes == null ? 0 : img.Bytes.Length) + " bytes) failed: " + err.Message);
            }
            imageTypes[img.Hash] = id;
            return id;
        }

        /// <summary>
        /// The range's pictures as image instances in a drafting view or legend: a floating picture at its place and
        /// size in Excel, a "Place in Cell" picture fitted inside its cell, centred, keeping its proportions.
        /// </summary>
        private int PlaceImages(View view, TgTable t, double[] xs, double[] ys, double k, double pad)
        {
            foreach (string n in t.ImageNotes) Note(n);
            int made = 0;
            foreach (TgImage img in t.Images)
            {
                ElementId typeId = ImageTypeFor(img);
                if (typeId == ElementId.InvalidElementId) continue;
                try
                {
                    double left = img.XMm * k, top = -img.YMm * k, w = img.WMm * k, h = img.HMm * k;
                    ImageInstance inst = ImageInstance.Create(doc, view, typeId, new ImagePlacementOptions(new XYZ(left, top, 0), BoxPlacement.TopLeft));
                    if (img.InCell)
                    {
                        // fit inside the cell, less the text padding, keeping the picture's own shape
                        double natW = inst.Width, natH = inst.Height;
                        double boxW = Math.Max(w - 2 * pad, w * 0.5), boxH = Math.Max(h - 2 * pad, h * 0.5);
                        double s = natW > 0 && natH > 0 ? Math.Min(boxW / natW, boxH / natH) : 1;
                        inst.LockProportions = true;
                        inst.Width = natW * s;
                        inst.SetLocation(new XYZ(left + w / 2, top - h / 2, 0), BoxPlacement.Center);
                    }
                    else
                    {
                        inst.LockProportions = false;
                        inst.Width = w;
                        inst.Height = h;
                        inst.SetLocation(new XYZ(left, top, 0), BoxPlacement.TopLeft);
                    }
                    made++;
                }
                catch (Exception err)
                {
                    Note("Picture \"" + img.Name + "\" could not be placed in the view (" + err.Message + ").");
                    TgLog.Write("image: '" + img.Name + "' not placed in '" + view.Name + "': " + err.Message);
                }
            }
            if (t.Images.Count > 0) TgLog.Write("image: " + made + " of " + t.Images.Count + " placed in '" + view.Name + "'");
            return made;
        }

        /// <summary>
        /// The range's pictures in a schedule's header cells. A schedule cell shows a picture fitted to the cell, so a
        /// floating picture goes in the cell its top left corner is in, and the empty cells it covers are merged with
        /// that cell to give it Excel's room. A "Place in Cell" picture goes in its own cell.
        /// </summary>
        private int ScheduleImages(TableSectionData h, TgTable t, int r0, int c0)
        {
            foreach (string n in t.ImageNotes) Note(n);
            int made = 0;
            var used = new HashSet<long>();
            foreach (TgImage img in t.Images)
            {
                ElementId typeId = ImageTypeFor(img);
                if (typeId == ElementId.InvalidElementId) continue;
                if (!img.InCell && (t.Cells[img.R, img.C].Text.Trim().Length > 0 || t.Cells[img.R, img.C].Covered))
                {
                    // a picture floating over a cell with text: a schedule cell holds text or a picture, so it moves to
                    // the first empty cell it covers rather than wiping the text
                    bool moved = false;
                    for (int i = img.R; i < img.R + img.SpanR && !moved; i++)
                        for (int j = img.C; j < img.C + img.SpanC && !moved; j++)
                        {
                            TgCell c = t.Cells[i, j];
                            if (c.Covered || c.Text.Trim().Length > 0 || used.Contains(((long)i << 20) + j)) continue;
                            img.SpanR -= i - img.R;
                            img.SpanC -= j - img.C;
                            img.R = i;
                            img.C = j;
                            moved = true;
                        }
                    if (!moved)
                    {
                        Note("Picture \"" + img.Name + "\" sits over cells that all hold text: a schedule cell holds text or a picture, so it is left out of the schedule.");
                        continue;
                    }
                }
                TgCell anchor = t.Cells[img.R, img.C];
                long key = ((long)img.R << 20) + img.C;
                if (!used.Add(key))
                {
                    Note("Two pictures start in the same cell: a schedule cell holds one picture, so \"" + img.Name + "\" is left out.");
                    continue;
                }
                try
                {
                    if (!img.InCell && (img.SpanR > 1 || img.SpanC > 1) && anchor.SpanR == 1 && anchor.SpanC == 1 && Free(t, img))
                    {
                        h.MergeCells(new TableMergedCell(r0 + img.R, c0 + img.C, r0 + img.R + img.SpanR - 1, c0 + img.C + img.SpanC - 1));
                        for (int i = img.R; i < img.R + img.SpanR; i++)
                            for (int j = img.C; j < img.C + img.SpanC; j++)
                            {
                                if (i == img.R && j == img.C) continue;
                                t.Cells[i, j].Covered = true;                    // so no second picture lands in the block
                                used.Add(((long)i << 20) + j);
                            }
                    }
                    if (!h.IsValidImageSymbolId(typeId)) throw new InvalidOperationException("Revit does not accept this image type in a schedule");
                    h.InsertImage(r0 + img.R, c0 + img.C, typeId);
                    made++;
                }
                catch (Exception err)
                {
                    Note("Picture \"" + img.Name + "\" could not be put in the schedule (" + err.Message + ").");
                    TgLog.Write("image: '" + img.Name + "' not put in the schedule: " + err.Message);
                }
            }
            if (t.Images.Count > 0) TgLog.Write("image: " + made + " of " + t.Images.Count + " put in schedule cells");
            return made;
        }

        /// <summary>The cells a floating picture covers, other than its own, are empty, unmerged and picture-free.</summary>
        private static bool Free(TgTable t, TgImage img)
        {
            for (int i = img.R; i < img.R + img.SpanR; i++)
                for (int j = img.C; j < img.C + img.SpanC; j++)
                {
                    if (i == img.R && j == img.C) continue;
                    TgCell c = t.Cells[i, j];
                    if (c.Covered || c.SpanR > 1 || c.SpanC > 1 || c.Text.Trim().Length > 0) return false;
                    if (t.Images.Any(o => !ReferenceEquals(o, img) && o.R == i && o.C == j)) return false;
                }
            return true;
        }

        private bool Line(View view, int weight, string colour, double x1, double y1, double x2, double y2, double minLength)
        {
            if (Math.Abs(x2 - x1) + Math.Abs(y2 - y1) < minLength) return false;
            try
            {
                DetailCurve curve = doc.Create.NewDetailCurve(view, Autodesk.Revit.DB.Line.CreateBound(new XYZ(x1, y1, 0), new XYZ(x2, y2, 0)));
                GraphicsStyle style = LineStyle(weight);
                if (style != null) curve.LineStyle = style;
                if (!IsBlack(colour))
                {
                    var ogs = new OverrideGraphicSettings();
                    ogs.SetProjectionLineColor(ToColor(colour));
                    view.SetElementOverrides(curve.Id, ogs);
                }
                return true;
            }
            catch (Exception err)
            {
                Note("A border line could not be drawn (" + err.Message + ").");
                return false;
            }
        }

        private bool Region(View view, string colour, double x1, double y1, double x2, double y2, double minLength)
        {
            if (Math.Abs(x2 - x1) < minLength || Math.Abs(y2 - y1) < minLength) return false;
            try
            {
                ElementId typeId = FillType(colour);
                if (typeId == null || typeId == ElementId.InvalidElementId) return false;
                XYZ a = new XYZ(x1, y1, 0), b = new XYZ(x2, y1, 0), c = new XYZ(x2, y2, 0), d = new XYZ(x1, y2, 0);
                var loop = new CurveLoop();
                loop.Append(Autodesk.Revit.DB.Line.CreateBound(a, b));
                loop.Append(Autodesk.Revit.DB.Line.CreateBound(b, c));
                loop.Append(Autodesk.Revit.DB.Line.CreateBound(c, d));
                loop.Append(Autodesk.Revit.DB.Line.CreateBound(d, a));
                FilledRegion region = FilledRegion.Create(doc, typeId, view.Id, new List<CurveLoop> { loop });
                ElementId invisible = InvisibleStyle();
                if (invisible != ElementId.InvalidElementId)
                {
                    try
                    {
                        region.SetLineStyleId(invisible);
                    }
                    catch (Exception)
                    {
                    }
                }
                return true;
            }
            catch (Exception err)
            {
                Note("A cell fill could not be drawn (" + err.Message + ").");
                return false;
            }
        }

        /// <summary>A solid filled region type in this colour, made on first use by duplicating any existing type.</summary>
        private ElementId FillType(string colour)
        {
            ElementId id;
            if (fillTypes.TryGetValue(colour, out id)) return id;
            string name = Prefix + "Fill_" + colour.ToUpperInvariant();
            List<FilledRegionType> all = new FilteredElementCollector(doc).OfClass(typeof(FilledRegionType)).Cast<FilledRegionType>().ToList();
            FilledRegionType type = all.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (type == null && all.Count > 0)
            {
                type = all[0].Duplicate(name) as FilledRegionType;
                if (type != null)
                {
                    if (solidPattern == null)
                    {
                        FillPatternElement solid = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>()
                            .FirstOrDefault(p => p.GetFillPattern().IsSolidFill);
                        solidPattern = solid == null ? ElementId.InvalidElementId : solid.Id;
                    }
                    try
                    {
                        if (solidPattern != ElementId.InvalidElementId) type.ForegroundPatternId = solidPattern;
                        type.ForegroundPatternColor = ToColor(colour);
                        type.BackgroundPatternId = ElementId.InvalidElementId;
                        type.IsMasking = false;
                    }
                    catch (Exception err)
                    {
                        Note("Fill type " + name + " could not be set up (" + err.Message + ").");
                    }
                }
            }
            if (type == null) Note("This project has no filled region type to copy, so cell fills are left out.");
            id = type == null ? ElementId.InvalidElementId : type.Id;
            fillTypes[colour] = id;
            return id;
        }

        /// <summary>The cell's text height on paper, in millimetres, to the nearest tenth.</summary>
        private static double TextMm(TgXf xf, double f)
        {
            double mm = xf.SizePt * 25.4 / 72.0 * CapHeight * f;
            return Math.Max(0.8, Math.Round(mm, 1));
        }

        /// <summary>A text type for the cell's font, size, weight and colour, made on first use by duplicating the default one.</summary>
        private ElementId TextType(TgXf xf, double f)
        {
            double mm = TextMm(xf, f);
            string name = Prefix + xf.Font + "_" + mm.ToString("0.0", CultureInfo.InvariantCulture) + "mm" +
                          (xf.Bold ? "_B" : "") + (xf.Italic ? "_I" : "") + (xf.Underline ? "_U" : "") + "_" + xf.Color.ToUpperInvariant();
            ElementId id;
            if (textTypes.TryGetValue(name, out id)) return id;

            List<TextNoteType> all = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>().ToList();
            TextNoteType type = all.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (type == null)
            {
                TextNoteType source = doc.GetElement(doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType)) as TextNoteType ?? all.FirstOrDefault();
                if (source == null) throw new TgException("This project has no text type to copy.");
                type = source.Duplicate(name) as TextNoteType;
                Color c = ToColor(xf.Color);
                Set(type, BuiltInParameter.TEXT_FONT, xf.Font);
                Set(type, BuiltInParameter.TEXT_SIZE, mm / 304.8);
                Set(type, BuiltInParameter.TEXT_STYLE_BOLD, xf.Bold ? 1 : 0);
                Set(type, BuiltInParameter.TEXT_STYLE_ITALIC, xf.Italic ? 1 : 0);
                Set(type, BuiltInParameter.TEXT_STYLE_UNDERLINE, xf.Underline ? 1 : 0);
                Set(type, BuiltInParameter.LINE_COLOR, c.Red + (c.Green << 8) + (c.Blue << 16));
                Set(type, BuiltInParameter.TEXT_BACKGROUND, 1);          // transparent, so a fill shows behind the text
                Set(type, BuiltInParameter.TEXT_BOX_VISIBILITY, 0);
                Set(type, BuiltInParameter.TEXT_WIDTH_SCALE, 1.0);
                Set(type, BuiltInParameter.LEADER_OFFSET_SHEET, 0.25 / 304.8);
            }
            textTypes[name] = type.Id;
            return type.Id;
        }

        private static void Set(Element e, BuiltInParameter bip, object value)
        {
            try
            {
                Parameter p = e.get_Parameter(bip);
                if (p == null || p.IsReadOnly) return;
                if (value is string) p.Set((string)value);
                else if (value is int) p.Set((int)value);
                else if (value is double) p.Set((double)value);
            }
            catch (Exception)
            {
            }
        }

        // ------------------------------------------------------------------ schedules

        private int DrawSchedule(ViewSchedule schedule, TgTable t, int sizePct)
        {
            double f = sizePct / 100.0;
            try
            {
                schedule.Definition.ShowTitle = true;
                schedule.Definition.ShowHeaders = false;
            }
            catch (Exception)
            {
            }
            TableSectionData h = schedule.GetTableData().GetSectionData(SectionType.Header);

            // back to one cell, so nothing of the last layout (merged blocks, extra rows) is carried over.
            // Merged blocks first: merging a block down to its own top left cell takes the merge off.
            for (int r = h.FirstRowNumber; r <= h.LastRowNumber; r++)
                for (int c = h.FirstColumnNumber; c <= h.LastColumnNumber; c++)
                {
                    try
                    {
                        TableMergedCell m = h.GetMergedCell(r, c);
                        if (m != null && m.Top == r && m.Left == c && (m.Bottom > m.Top || m.Right > m.Left))
                            h.MergeCells(new TableMergedCell(m.Top, m.Left, m.Top, m.Left));
                    }
                    catch (Exception)
                    {
                    }
                }
            for (int r = h.LastRowNumber; r > h.FirstRowNumber; r--)
            {
                try
                {
                    h.RemoveRow(r);
                }
                catch (Exception)
                {
                }
            }
            for (int c = h.LastColumnNumber; c > h.FirstColumnNumber; c--)
            {
                try
                {
                    h.RemoveColumn(c);
                }
                catch (Exception)
                {
                }
            }
            while (h.NumberOfColumns < t.Cols) h.InsertColumn(h.LastColumnNumber + 1);
            while (h.NumberOfRows < t.Rows) h.InsertRow(h.LastRowNumber + 1);
            if (h.NumberOfColumns != t.Cols || h.NumberOfRows != t.Rows)
                throw new InvalidOperationException("The schedule header could not be resized to " + t.Rows + " x " + t.Cols + " (it is " +
                                                    h.NumberOfRows + " x " + h.NumberOfColumns + ").");
            int r0 = h.FirstRowNumber, c0 = h.FirstColumnNumber;

            // The header can never be wider than the schedule's body, and a schedule with no fields has a narrow body:
            // Revit then refuses the wider columns (and in Revit itself says "Column Width Too Large"). So the body
            // gets one field exactly as wide as the Excel range, filtered to show no rows, and the header columns are
            // set to Excel's widths inside it.
            var wantMm = new double[t.Cols];
            for (int j = 0; j < t.Cols; j++) wantMm[j] = Math.Max(MinColMm, t.ColMm[j] * f);
            double totalMm = wantMm.Sum();
            BodyWidth(schedule, totalMm);
            try
            {
                doc.Regenerate();
            }
            catch (Exception)
            {
            }
            h = schedule.GetTableData().GetSectionData(SectionType.Header);
            r0 = h.FirstRowNumber;
            c0 = h.FirstColumnNumber;

            // narrow every column first, so widening one never pushes past the total, then widen them in order
            for (int j = 0; j < t.Cols - 1; j++)
            {
                try
                {
                    h.SetColumnWidth(c0 + j, MinColMm / 304.8);
                }
                catch (Exception)
                {
                }
            }
            int widthFailed = 0;
            for (int j = 0; j < t.Cols; j++)
            {
                try
                {
                    h.SetColumnWidth(c0 + j, wantMm[j] / 304.8);
                }
                catch (Exception err)
                {
                    // the last column takes whatever is left, so it may refuse a width it already has
                    if (j < t.Cols - 1) widthFailed++;
                    if (j < t.Cols - 1) TgLog.Write("schedule: column " + (j + 1) + " width " + wantMm[j].ToString("0.0", CultureInfo.InvariantCulture) + " mm refused: " + err.Message);
                }
            }
            var gotMm = new List<string>();
            for (int j = 0; j < t.Cols; j++)
            {
                try
                {
                    gotMm.Add((h.GetColumnWidth(c0 + j) * 304.8).ToString("0.0", CultureInfo.InvariantCulture));
                }
                catch (Exception)
                {
                    gotMm.Add("?");
                }
            }
            TgLog.Write("schedule: widths mm wanted [" + string.Join(", ", wantMm.Select(w => w.ToString("0.0", CultureInfo.InvariantCulture))) +
                        "] total " + totalMm.ToString("0.0", CultureInfo.InvariantCulture) + ", got [" + string.Join(", ", gotMm) + "]");
            if (widthFailed > 0) Note(widthFailed + TgCore.Plural(widthFailed, " column width was", " column widths were") + " not taken by Revit: see the log.");

            // the header's own text type is the Excel range's main font, so every cell starts in Excel's style
            TgXf baseXf = MainStyle(t);
            double baseMm = TextMm(baseXf, f);
            try
            {
                schedule.TitleTextTypeId = TextType(baseXf, f);
                TgLog.Write("schedule: title text type = " + baseXf.Font + " " + baseMm.ToString("0.0", CultureInfo.InvariantCulture) + " mm" +
                            (baseXf.Bold ? " bold" : "") + (baseXf.Italic ? " italic" : "") + " " + baseXf.Color);
            }
            catch (Exception err)
            {
                Note("The schedule's title text type could not be set (" + err.Message + ").");
            }
            for (int i = 0; i < t.Rows; i++)
            {
                try
                {
                    h.SetRowHeight(r0 + i, Math.Max(1.0, t.RowMm[i] * f) / 304.8);
                }
                catch (Exception)
                {
                }
            }

            int[,] hW, vW;
            string[,] hC, vC;
            Edges(t, out hW, out hC, out vW, out vC);
            ElementId invisible = InvisibleStyle();
            bool styleFailed = false;
            int written = 0;
            for (int i = 0; i < t.Rows; i++)
                for (int j = 0; j < t.Cols; j++)
                {
                    TgCell c = t.Cells[i, j];
                    try
                    {
                        // a picture from the last sync is taken out first: the cell holds text again
                        if (h.GetCellType(r0 + i, c0 + j) == CellType.Graphic) h.ClearCell(r0 + i, c0 + j);
                    }
                    catch (Exception)
                    {
                    }
                    try
                    {
                        h.SetCellText(r0 + i, c0 + j, c.Covered ? "" : c.Text.Replace("\r\n", "\n"));
                        written++;
                    }
                    catch (Exception err)
                    {
                        Note("A schedule cell could not be written (" + err.Message + ").");
                    }
                    try
                    {
                        // a merged block shows its top left cell, so that cell carries the block's outer borders
                        TgCell owner = t.Cells[c.OwnerR, c.OwnerC];
                        int bottom = c.OwnerR + owner.SpanR, right = c.OwnerC + owner.SpanC;
                        var style = new TableCellStyle();
                        // the size comes from the title text type; a cell only overrides it when Excel's size differs
                        double cellMm = TextMm(owner.Xf, f);
                        bool ownSize = Math.Abs(cellMm - baseMm) > 0.05;
                        var o = new TableCellStyleOverrideOptions
                        {
                            Font = true, FontSize = ownSize, Bold = true, Italics = true, Underline = true, FontColor = true,
                            HorizontalAlignment = true, VerticalAlignment = true,
                            BorderTopLineStyle = true, BorderBottomLineStyle = true, BorderLeftLineStyle = true, BorderRightLineStyle = true,
                            BackgroundColor = owner.Xf.Fill != null,
                        };
                        style.SetCellStyleOverrideOptions(o);
                        style.FontName = owner.Xf.Font;
                        if (ownSize) style.TextSize = cellMm * 96.0 / 25.4;      // a cell's text size is in screen pixels (96 to the inch)
                        style.IsFontBold = owner.Xf.Bold;
                        style.IsFontItalic = owner.Xf.Italic;
                        style.IsFontUnderline = owner.Xf.Underline;
                        style.TextColor = ToColor(owner.Xf.Color);
                        if (owner.Xf.Fill != null) style.BackgroundColor = ToColor(owner.Xf.Fill);
                        string align = owner.HAlign;
                        style.FontHorizontalAlignment = align == "center" ? HorizontalAlignmentStyle.Center
                                                      : align == "right" ? HorizontalAlignmentStyle.Right : HorizontalAlignmentStyle.Left;
                        style.FontVerticalAlignment = owner.Xf.VAlign == "top" ? VerticalAlignmentStyle.Top
                                                    : owner.Xf.VAlign == "center" ? VerticalAlignmentStyle.Middle : VerticalAlignmentStyle.Bottom;
                        style.BorderTopLineStyle = BorderId(hW[c.OwnerR, j], invisible);
                        style.BorderBottomLineStyle = BorderId(hW[bottom, j], invisible);
                        style.BorderLeftLineStyle = BorderId(vW[i, c.OwnerC], invisible);
                        style.BorderRightLineStyle = BorderId(vW[i, right], invisible);
                        h.SetCellStyle(r0 + i, c0 + j, style);
                    }
                    catch (Exception err)
                    {
                        if (!styleFailed) Note("Cell formatting could not be applied to the schedule (" + err.Message + "): the text is there, in the schedule's own style.");
                        styleFailed = true;
                    }
                }

            for (int i = 0; i < t.Rows; i++)
                for (int j = 0; j < t.Cols; j++)
                {
                    TgCell c = t.Cells[i, j];
                    if (c.Covered || (c.SpanR == 1 && c.SpanC == 1)) continue;
                    try
                    {
                        h.MergeCells(new TableMergedCell(r0 + i, c0 + j, r0 + i + c.SpanR - 1, c0 + j + c.SpanC - 1));
                    }
                    catch (Exception err)
                    {
                        Note("A merged block could not be merged in the schedule (" + err.Message + ").");
                    }
                }
            written += ScheduleImages(h, t, r0, c0);
            return written;
        }

        /// <summary>The narrowest column a schedule is given, in millimetres on paper.</summary>
        private const double MinColMm = 2.0;
        /// <summary>The body field's filter value: no element has this comment, so the body shows no rows.</summary>
        private const string NoRows = "RevoBIM_TableGen_no_rows";

        /// <summary>
        /// Makes the schedule's body exactly <paramref name="totalMm"/> wide: one field (Comments where the category has
        /// it), filtered so no element is listed, with its column headings hidden. Fields a user added stay, and the
        /// tool's field takes up what they leave.
        /// </summary>
        private void BodyWidth(ViewSchedule schedule, double totalMm)
        {
            try
            {
                ScheduleDefinition def = schedule.Definition;
                def.ShowHeaders = false;
                ScheduleField field = null;
                if (def.GetFieldCount() == 0)
                {
                    IList<SchedulableField> can = def.GetSchedulableFields();
                    var comments = new ElementId(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS);
                    SchedulableField pick = can.FirstOrDefault(s => s.ParameterId == comments) ??
                                            can.FirstOrDefault(s => s.FieldType == ScheduleFieldType.Instance) ?? can.FirstOrDefault();
                    if (pick == null)
                    {
                        Note("The schedule has nothing to add as a field, so Revit keeps its body narrow and wide columns may be cut.");
                        return;
                    }
                    field = def.AddField(pick);
                    try
                    {
                        def.AddFilter(new ScheduleFilter(field.FieldId, ScheduleFilterType.Equal, NoRows));
                    }
                    catch (Exception err)
                    {
                        TgLog.Write("schedule: no-rows filter not added: " + err.Message);
                    }
                    TgLog.Write("schedule: body field added '" + field.GetName() + "'");
                }
                else field = def.GetField(0);

                double others = 0;
                for (int i = 1; i < def.GetFieldCount(); i++)
                {
                    ScheduleField other = def.GetField(i);
                    if (!other.IsHidden) others += other.GridColumnWidth * 304.8;
                }
                field.IsHidden = false;
                field.GridColumnWidth = Math.Max(MinColMm, totalMm - others) / 304.8;
            }
            catch (Exception err)
            {
                Note("The schedule's body could not be widened to the table (" + err.Message + "): wide columns may be cut.");
                TgLog.Write("schedule: body width failed: " + err);
            }
        }

        /// <summary>The style most of the range's text is in.</summary>
        private static TgXf MainStyle(TgTable t)
        {
            var count = new Dictionary<TgXf, int>();
            TgXf first = null;
            for (int i = 0; i < t.Rows; i++)
                for (int j = 0; j < t.Cols; j++)
                {
                    TgCell c = t.Cells[i, j];
                    if (c.Covered) continue;
                    if (first == null) first = c.Xf;
                    if (c.Text.Trim().Length == 0) continue;
                    int n;
                    count.TryGetValue(c.Xf, out n);
                    count[c.Xf] = n + 1;
                }
            if (count.Count == 0) return first ?? t.Cells[0, 0].Xf;
            // cells that share a font but not a border are the same text style: group by what a text type holds
            return count.GroupBy(p => p.Key.Font + "|" + p.Key.SizePt.ToString(CultureInfo.InvariantCulture) + "|" + p.Key.Bold + "|" + p.Key.Italic + "|" + p.Key.Underline + "|" + p.Key.Color)
                        .OrderByDescending(g => g.Sum(p => p.Value)).First().First().Key;
        }

        private ElementId BorderId(int weight, ElementId invisible)
        {
            if (weight <= 0) return invisible;
            GraphicsStyle style = LineStyle(weight);
            return style == null ? ElementId.InvalidElementId : style.Id;
        }

    }
}
