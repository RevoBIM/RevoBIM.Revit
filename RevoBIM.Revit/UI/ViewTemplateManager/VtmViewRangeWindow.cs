using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RevoBIM.Helpers;
using RevoBIM.Tools.ViewTemplateManager;

namespace RevoBIM.UI.ViewTemplateManager
{
    /// <summary>
    /// The View Range window (port of vtm_viewrange.py), laid out like Revit's own: Top, Cut plane, Bottom and View
    /// depth, each a level and an offset in millimetres. Edits one plan template or several: it shows the first one's
    /// values, marks planes that vary, and hands back only the planes the user changed. Nothing reaches Revit here.
    /// </summary>
    public sealed class VtmViewRangeWindow
    {
        private static readonly Dictionary<string, string[]> Fields = new Dictionary<string, string[]>
        {
            { "top", new[] { "TopLevel", "TopOffset", "TopNote" } },
            { "cut", new[] { "CutLevel", "CutOffset", "CutNote" } },
            { "bottom", new[] { "BottomLevel", "BottomOffset", "BottomNote" } },
            { "depth", new[] { "DepthLevel", "DepthOffset", "DepthNote" } },
        };

        private const int ListNames = 6;

        private sealed class Field
        {
            public ComboBox Combo;
            public TextBox Box;
            public TextBlock Note;
            public List<Option> Choices;
        }

        private readonly Window window;
        private readonly VtmModel model;
        private readonly WindowDrawer drawer;
        private readonly ViewRangeData start;
        private readonly Dictionary<string, string> startText = new Dictionary<string, string>();
        private readonly Dictionary<string, Field> fields = new Dictionary<string, Field>();
        private readonly TextBlock problem;
        private ViewRangeData result;

        /// <summary>A template's view range as it will be written: staged, else as read.</summary>
        public static ViewRangeData CurrentRange(TemplateRow row)
        {
            object staged;
            if (row.Edits.TryGetValue(VtmCore.KeyViewRange, out staged) && staged is ViewRangeData) return (ViewRangeData)staged;
            return row.ViewRange;
        }

        /// <summary>
        /// The planes the user changed, and any problems. A plane whose level and text are both as first shown is
        /// untouched - re-reading a rounded offset must not count as a change.
        /// </summary>
        public static ViewRangeData CollectChanges(ViewRangeData start, Dictionary<string, long?> picked, Dictionary<string, string> typed,
                                                   Dictionary<string, string> startText, IDictionary<long, string> specials, List<string> problems)
        {
            var changes = new ViewRangeData();
            foreach (PlaneDef plane in VtmCore.Planes)
            {
                PlaneValue startValue;
                if (!start.TryGetValue(plane.Key, out startValue)) continue;
                long? value;
                if (!picked.TryGetValue(plane.Key, out value) || value == null) continue;
                string text;
                text = typed.TryGetValue(plane.Key, out text) ? (text ?? "").Trim() : "";
                string shown;
                if (!startText.TryGetValue(plane.Key, out shown)) shown = "";
                if (value.Value == startValue.Level && text == shown) continue;
                string member;
                if (specials.TryGetValue(value.Value, out member) && member == "Unlimited")
                {
                    changes[plane.Key] = new PlaneValue(value.Value, startValue.Offset);
                    continue;
                }
                double? mm = VtmCore.ParseMm(text);
                if (mm == null)
                {
                    problems.Add(plane.Label + ": '" + text + "' is not a number of millimetres.");
                    continue;
                }
                changes[plane.Key] = new PlaneValue(value.Value, mm.Value / VtmCore.MmPerFoot);
            }
            return changes;
        }

        public VtmViewRangeWindow(Window owner, WindowDrawer ownerDrawer, List<TemplateRow> rows, VtmModel model)
        {
            this.model = model;
            window = VtmUi.LoadWindow("ViewRangeWindow.xaml");
            ((TextBlock)window.FindName("VersionText")).Text = "v" + VtmCore.Version;

            TemplateRow first = rows[0];
            start = new ViewRangeData(CurrentRange(first));

            foreach (PlaneDef plane in VtmCore.Planes)
            {
                string[] names = Fields[plane.Key];
                var combo = window.FindName(names[0]) as ComboBox;
                var box = window.FindName(names[1]) as TextBox;
                var note = window.FindName(names[2]) as TextBlock;
                if (combo == null || box == null || note == null)
                    throw new InvalidOperationException("ViewRangeWindow.xaml is missing the " + plane.Label + " fields.");
                var used = new List<long>();
                var distinct = new HashSet<PlaneValue>();
                foreach (TemplateRow r in rows)
                {
                    ViewRangeData range = CurrentRange(r);
                    PlaneValue pv;
                    if (range != null && range.TryGetValue(plane.Key, out pv))
                    {
                        used.Add(pv.Level);
                        distinct.Add(pv);
                    }
                }
                List<Option> choices = VtmCore.PlaneChoicesFor(model, plane.Key, used);
                foreach (Option o in choices) combo.Items.Add(o.Label);
                PlaneValue startPv;
                bool has = start.TryGetValue(plane.Key, out startPv);
                int index = has ? choices.FindIndex(o => o.Value == startPv.Level) : -1;
                combo.SelectedIndex = index;
                box.Text = VtmCore.MmText(has ? startPv.Offset : 0.0);
                startText[plane.Key] = box.Text;
                if (distinct.Count > 1)
                {
                    note.Text = "varies";
                    note.ToolTip = "The selected templates differ here. Leave it as it is and each keeps its own.";
                }
                combo.Tag = plane.Key;
                combo.SelectionChanged += (s, a) => ShowOffsetState((string)((ComboBox)s).Tag);
                fields[plane.Key] = new Field { Combo = combo, Box = box, Note = note, Choices = choices };
                ShowOffsetState(plane.Key);
            }

            if (rows.Count == 1)
            {
                ((TextBlock)window.FindName("AppliesText")).Text = "View range of " + first.Name;
                ((TextBlock)window.FindName("AppliesList")).Text = "";
            }
            else
            {
                ((TextBlock)window.FindName("AppliesText")).Text = "View range of " + rows.Count +
                    " templates - only the planes you change are applied; each keeps its own values for the rest.";
                List<string> names = rows.Take(ListNames).Select(r => r.Name).ToList();
                int more = rows.Count - names.Count;
                ((TextBlock)window.FindName("AppliesList")).Text = string.Join(", ", names) + (more > 0 ? " and " + more + " more" : "");
            }
            problem = (TextBlock)window.FindName("ProblemText");

            ((Button)window.FindName("StageButton")).Click += (s, a) => Guard(OnStage);
            ((Button)window.FindName("CancelButton")).Click += (s, a) => Cancel();
            ((Button)window.FindName("CloseButton")).Click += (s, a) => Cancel();
            var header = (Border)window.FindName("HeaderBar");
            header.MouseLeftButtonDown += OnHeaderDown;
            window.PreviewKeyDown += OnKey;
            try
            {
                if (owner != null) window.Owner = owner;
            }
            catch (Exception)
            {
            }
            // after Owner, so shrinking this window takes the main window down too
            drawer = VtmUi.MakeDrawer(window, header, (Button)window.FindName("ShrinkButton"), null);
            if (ownerDrawer != null) drawer.SetOwner(ownerDrawer);
        }

        private long? PickedValue(string key)
        {
            Field f = fields[key];
            int index = f.Combo.SelectedIndex;
            if (index >= 0 && index < f.Choices.Count) return f.Choices[index].Value;
            return null;
        }

        /// <summary>Unlimited has no offset - the box is greyed while it is picked.</summary>
        private void ShowOffsetState(string key)
        {
            Field f;
            if (key == null || !fields.TryGetValue(key, out f)) return;
            long? value = PickedValue(key);
            string member;
            bool unlimited = value != null && model.LevelSpecial.TryGetValue(value.Value, out member) && member == "Unlimited";
            f.Box.IsEnabled = !unlimited;
        }

        private void OnHeaderDown(object sender, MouseButtonEventArgs args)
        {
            try
            {
                if (args.ClickCount == 2 && drawer.OnHeaderDoubleClick())
                {
                    args.Handled = true;
                    return;
                }
                if (drawer.CanDrag()) window.DragMove();
            }
            catch (Exception)
            {
            }
        }

        private void OnKey(object sender, KeyEventArgs args)
        {
            try
            {
                Key key = args.Key == Key.System ? args.SystemKey : args.Key;
                if (drawer.OnKey(key, RevoChrome.CtrlDown(), RevoChrome.ShiftDown()))
                {
                    args.Handled = true;
                    return;
                }
                // an open level list owns Enter (pick) and Escape (close it)
                if (fields.Values.Any(f => f.Combo.IsDropDownOpen)) return;
                if (key == Key.Escape)
                {
                    args.Handled = true;
                    Cancel();
                }
                else if (key == Key.Enter || key == Key.Return)
                {
                    args.Handled = true;
                    Guard(OnStage);
                }
            }
            catch (Exception)
            {
            }
        }

        private void Guard(Action action)
        {
            try
            {
                action();
            }
            catch (Exception err)
            {
                VtmSettings.Log("view range window: " + err);
                problem.Text = "The tool hit an error: " + err.Message;
            }
        }

        private void OnStage()
        {
            var picked = new Dictionary<string, long?>();
            var typed = new Dictionary<string, string>();
            foreach (KeyValuePair<string, Field> entry in fields)
            {
                picked[entry.Key] = PickedValue(entry.Key);
                typed[entry.Key] = entry.Value.Box.Text;
            }
            var problems = new List<string>();
            ViewRangeData changes = CollectChanges(start, picked, typed, startText, model.LevelSpecial, problems);
            if (problems.Count == 0)
            {
                var merged = new ViewRangeData(start);
                foreach (KeyValuePair<string, PlaneValue> entry in changes) merged[entry.Key] = entry.Value;
                problems = VtmCore.ViewRangeProblems(merged, model.LevelSpecial);
            }
            if (problems.Count > 0)
            {
                problem.Text = string.Join("\n", problems);
                return;
            }
            result = changes;
            window.Close();
        }

        private void Cancel()
        {
            result = null;
            window.Close();
        }

        /// <summary>The planes changed, or null when cancelled.</summary>
        public ViewRangeData Show()
        {
            window.ShowDialog();
            return result;
        }
    }
}
