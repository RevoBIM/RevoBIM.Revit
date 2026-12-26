using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.LegendScaler;

using Panel = System.Windows.Controls.Panel;
using Point = System.Windows.Point;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.LegendScaler
{
    /// <summary>The tool's chrome configuration and palettes (the pyRevit version's: Revit's own dark theme, accents lifted so text is easy to read).</summary>
    internal static class LsUi
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "WinBg", "#3C4454" }, { "Card", "#323C48" }, { "Field", "#2D3441" }, { "Bar", "#222933" }, { "Edge", "#4D5666" },
            { "EdgeStrong", "#515C6B" }, { "Text", "#EEF0F4" }, { "Muted", "#ABB3BF" }, { "Disabled", "#6B7484" }, { "Blue", "#72BAF0" },
            { "Orange", "#F2A452" }, { "Green", "#4EC06D" }, { "GreenHover", "#6AD187" }, { "Red", "#F08A86" }, { "CloseHover", "#C9403B" },
            { "Sel", "#3A7392" }, { "SelText", "#FFFFFF" }, { "HoverBg", "#444E5E" }, { "BtnFill", "#465063" }, { "OnAccent", "#14181D" },
            { "Paper", "#2D3441" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "WinBg", "#F1F2F5" }, { "Card", "#FFFFFF" }, { "Field", "#FFFFFF" }, { "Bar", "#E4E7EC" }, { "Edge", "#CBD0D8" },
            { "EdgeStrong", "#9DA5B2" }, { "Text", "#1F242B" }, { "Muted", "#565E6B" }, { "Disabled", "#9AA2AE" }, { "Blue", "#1767AD" },
            { "Orange", "#98540A" }, { "Green", "#26723B" }, { "GreenHover", "#1E5E30" }, { "Red", "#B32D28" }, { "CloseHover", "#C9403B" },
            { "Sel", "#CFE4F6" }, { "SelText", "#12344F" }, { "HoverBg", "#D8DDE5" }, { "BtnFill", "#DCE0E7" }, { "OnAccent", "#FFFFFF" },
            { "Paper", "#FFFFFF" },
        };

        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.LegendScaler.Layouts.",
            IconResource = "RevoBIM.Resources.LegendScaler.icon.png",
            Version = LsCore.Version,
            ThemeSetting = () => LsSettings.Get("theme"),
            SetThemeSetting = s => LsSettings.Set("theme", s),
            Palette = resolved => resolved == "light" ? Light : Dark,
        };
    }

    /// <summary>
    /// What scale the view has, what it should have, and how both print. Stays open beside Revit: every read and write after the
    /// first goes through the ExternalEvent (Helpers\ApiRunner). After a run it slides down to its bar and a second, small
    /// window asks "Happy with the change?".
    /// </summary>
    internal sealed class LsWindow : ThemedWindow
    {
        private const string Waiting = "Running in Revit. If nothing happens, press Escape in Revit to end the command that is open.";
        private const string RevitBusy = "Revit is busy. Finish the command that is open, then try again.";
        private const string LookJob = "look";

        public static LsWindow Current;

        private sealed class Seen
        {
            public string Sight;
            /// <summary>Null when nothing has changed since the last look.</summary>
            public LsSnapshot Shot;
            /// <summary>Null when it was only a look, or when the view was no longer the one shown.</summary>
            public LsReport Report;
        }

        private readonly LsLog log;
        private readonly ApiRunner runner;
        private readonly IntPtr revit;
        private readonly Dictionary<int, RadioButton> chips = new Dictionary<int, RadioButton>();
        private readonly TextBox customBox, nameBox;
        private readonly Canvas beforeCanvas, afterCanvas;

        private LsSnapshot shot = new LsSnapshot();
        private string sight;
        /// <summary>The scale picked, or null.</summary>
        private int? choice;
        private bool resize = true, free, redraw, explode = true;
        private bool busy, askNext;
        /// <summary>The window is changing its own controls.</summary>
        private bool filling;
        /// <summary>What the last run did.</summary>
        private string result = "";
        private List<string> lastNotes = new List<string>();
        /// <summary>Families the picked scale runs together, and those the last run did.</summary>
        private List<long> overlaps = new List<long>(), touching = new List<long>();
        private LsPreview preview;
        private bool picked;
        /// <summary>The bar asking if the change is right.</summary>
        private Window asking;

        public bool Closed { get; private set; }

        public static LsWindow Create(UIApplication uiapp)
        {
            LsSettings.Load();
            var log = new LsLog(LsSettings.On("debug"));
            LsUi.Config.Log = log.Add;
            return new LsWindow(uiapp, log);
        }

        private LsWindow(UIApplication uiapp, LsLog log) : base(LsUi.Config, "LegendScaler.xaml")
        {
            this.log = log;
            log.Add(LsCore.ToolName + " v" + LsCore.Version);
            log.Add(RevoBuild.Info());
            log.Add("settings: " + LsSettings.Describe() + "; theme shown: " + Resolved);

            customBox = Find<TextBox>("CustomBox");
            nameBox = Find<TextBox>("NameBox");
            beforeCanvas = Find<Canvas>("BeforeCanvas");
            afterCanvas = Find<Canvas>("AfterCanvas");
            Win.Width = LsSettings.Size("width", 800, 4000);
            Win.Height = Math.Min(LsSettings.Size("height", 650, 3000), Math.Max(650, SystemParameters.WorkArea.Height));
            Find<CheckBox>("SheetTick").IsChecked = LsSettings.On("hold_sheets");
            Find<CheckBox>("DebugTick").IsChecked = LsSettings.On("debug");
            MakeChips();
            Wire();
            OnRepainted();

            runner = new ApiRunner("RevoBIM Legend Scaler")
            {
                Dispatcher = Win.Dispatcher,
                // a look is made whenever the mouse comes back to the window, so only one that fails is worth a line
                Log = text => { if (!text.Contains("'" + LookJob + "'") || text.Contains("failed")) log.Add(text); },
                DropOnWatchdog = true,
                OnWatchdog = dropped =>
                {
                    if (!busy) return;
                    SetBusy(false);
                    Say("Nothing was changed: Revit did not start the run. Finish the command that is open, then try again.");
                },
            };
            if (uiapp == null) return;   // the check outside Revit
            revit = uiapp.MainWindowHandle;
            runner.CreateEvent();
            RevoChrome.OwnToRevit(Win, uiapp);
            RevoChrome.ReturnToRevitOnClose(Win, uiapp);
            Looked(Look(uiapp.ActiveUIDocument), null);   // the command has an API context, so the first read happens here
        }

        public void Show() { Win.Show(); }

        public void BringBack()
        {
            if (Drawer.Parked) Drawer.Expand();
            Win.Activate();
        }

        // ---------------------------------------------------------- building

        private void MakeChips()
        {
            var panel = Find<Panel>("Chips");
            foreach (int scale in LsText.StandardScales)
            {
                var chip = new RadioButton { Content = LsText.Scale(scale), GroupName = "scale" };
                chip.SetResourceReference(FrameworkElement.StyleProperty, "ScaleChip");
                chip.Checked += (s, a) => Guard("scale", () =>
                {
                    if (filling) return;
                    Fill(() => { customBox.Text = nameBox.Text = ""; });   // a standard scale shows as itself
                    Choose(scale);
                });
                panel.Children.Add(chip);
                chips[scale] = chip;
            }
        }

        private void Wire()
        {
            OnClick("RefreshBtn", () =>
            {
                sight = null;
                if (!runner.Submit("refresh", app => Look(app.ActiveUIDocument), Looked)) Say(RevitBusy);
            });
            OnClick("SelectBtn", SelectThem);
            OnClick("RunBtn", Run);
            OnTick("ExplodeTick", on => { explode = on; ShowAll(); });
            OnTick("RedrawTick", on => { redraw = on; ShowAll(); });
            OnTick("ResizeTick", on => { resize = on; ShowAll(); });
            OnTick("FreeTick", on => { free = on; ShowAll(); });
            OnTick("SheetTick", on => LsSettings.Set("hold_sheets", on ? "1" : "0"));
            OnTick("DebugTick", on =>
            {
                log.On = on;
                LsSettings.Set("debug", on ? "1" : "0");
            });
            customBox.TextChanged += (s, a) => Guard("custom scale", () =>
            {
                if (filling) return;
                int? value = LsText.ParseScale(customBox.Text);
                Fill(() => { foreach (KeyValuePair<int, RadioButton> chip in chips) chip.Value.IsChecked = chip.Key == value && chip.Value.IsEnabled; });
                Choose(value);
            });
            nameBox.TextChanged += (s, a) => Guard("scale name", () => { if (!filling) Choose(choice); });
            beforeCanvas.SizeChanged += (s, a) => Guard("preview", Draw);
            Win.Activated += (s, a) => Guard("look", LookAgain);
            Win.MouseEnter += (s, a) => Guard("look", LookAgain);
            Drawer.Landed = parked => Guard("landed", () => Landed(parked));
        }

        /// <summary>An event handler that cannot take Revit down with it: an exception leaving one lands in Revit's own message loop.</summary>
        private void Guard(string name, Action body)
        {
            try
            {
                body();
            }
            catch (Exception problem)
            {
                log.Add("! handler " + name + " failed: " + problem);
                log.Write();
                Say("Something went wrong: " + problem.Message);
            }
        }

        private void OnClick(string button, Action body)
        {
            Find<Button>(button).Click += (s, a) => Guard(button, body);
        }

        private void OnTick(string name, Action<bool> body)
        {
            var tick = Find<CheckBox>(name);
            tick.Click += (s, a) => Guard(name, () => body(tick.IsChecked == true));
        }

        /// <summary>Changes the window's own controls without their handlers taking it for the user.</summary>
        private void Fill(Action body)
        {
            filling = true;
            try { body(); }
            finally { filling = false; }
        }

        private static Visibility Seeing(bool on) { return on ? Visibility.Visible : Visibility.Collapsed; }

        protected override void OnRepainted()
        {
            string setting = LsSettings.Get("theme"), shown = Resolved == "light" ? "light" : "dark";
            Find("theme_btn").ToolTip = setting == "follow" ? "Following Windows, which is " + shown : "Always " + shown;
            if (asking != null) ApplyPalette(asking, Resolved);
        }

        // ---------------------------------------------------------- reading the view

        /// <summary>The user is back at the window: has anything changed in Revit? A glance is cheap; the view is only read again when it differs.</summary>
        private void LookAgain()
        {
            if (busy || Closed || runner.Busy || runner.Event == null) return;
            runner.Submit(LookJob, app => Look(app.ActiveUIDocument), Looked);
        }

        private Seen Look(UIDocument uidoc)
        {
            string now = LsReader.Glance(uidoc);
            bool same = now == sight && (!shot.Ok || ModelGuard.IsSame(shot.Doc, uidoc.Document));
            return new Seen { Sight = now, Shot = same ? null : LsReader.Snapshot(uidoc, log) };
        }

        private void Looked(object answer, string problem)
        {
            if (Closed) return;
            if (problem != null)
            {
                Say("The view could not be read: " + FirstLine(problem));
                log.Write();
                return;
            }
            var seen = (Seen)answer;
            if (seen.Shot == null) return;
            sight = seen.Sight;
            Forget();
            Show(seen.Shot, false);
            log.Write();
        }

        /// <summary>The last run is no longer what is on show.</summary>
        private void Forget()
        {
            result = "";
            lastNotes = new List<string>();
            touching = new List<long>();
        }

        private static string FirstLine(string problem)
        {
            string line = problem.Split('\r', '\n')[0];
            int colon = line.IndexOf(": ", StringComparison.Ordinal);
            return colon < 0 ? line : line.Substring(colon + 2);
        }

        private void Show(LsSnapshot fresh, bool keepChoice)
        {
            bool other = fresh.ViewKey != shot.ViewKey || (fresh.Ok && !ModelGuard.IsSame(shot.Doc, fresh.Doc));
            shot = fresh;
            if (other)
            {
                resize = shot.Dims == 0;
                free = redraw = false;
                explode = true;
            }
            SetText("ViewName", shot.Ok ? shot.Name : "No view to scale");
            Find("ViewName").ToolTip = shot.Ok ? shot.Name : null;
            SetText("ViewWhere", shot.Ok ? Where() : shot.Message);
            SetText("ScaleNow", shot.Ok ? LsText.Scale(shot.Scale) : "");
            string contents = shot.Ok ? LsText.Contents(shot.Items) : "";
            SetText("Contents", contents);
            Find("Contents").ToolTip = contents == "" ? null : contents;
            Find("TemplateBox").Visibility = Seeing(shot.Template != "");
            SetText("TemplateText", "Its scale is set by the view template \"" + shot.Template + "\".");
            Find("CadBox").Visibility = Seeing(shot.Imports > 0);
            SetText("CadText", LsText.Count(shot.Imports, "DWG import block") + " in this view.");
            foreach (KeyValuePair<int, RadioButton> chip in chips)
            {
                chip.Value.IsEnabled = shot.Ok && chip.Key != shot.Scale;
                chip.Value.ToolTip = chip.Key == shot.Scale ? "The scale it has now" : null;
            }
            if (!keepChoice || choice == shot.Scale)
            {
                choice = null;
                Fill(() =>
                {
                    foreach (RadioButton chip in chips.Values) chip.IsChecked = false;
                    customBox.Text = "";
                    nameBox.Text = shot.ScaleName;
                });
            }
            ShowAll();
        }

        private string Where()
        {
            string named = shot.ScaleName != "" ? "Shown as \"" + shot.ScaleName + "\". " : "";
            if (shot.Sheets.Count == 0) return named + shot.Word + ", not on a sheet";
            return named + shot.Word + " on " + (shot.Sheets.Count == 1 ? "sheet " : "sheets ") + string.Join(", ", shot.Sheets);
        }

        // ---------------------------------------------------------- the new scale

        private void Choose(int? value)
        {
            choice = value;
            Forget();
            ShowAll();
        }

        private string ScaleName { get { return LsText.Clean(nameBox.Text); } }
        private bool Renamed { get { return ScaleName != shot.ScaleName; } }
        /// <summary>The scale to run at: the view's own when only its name changes.</summary>
        private int NewScale { get { return choice ?? shot.Scale; } }

        /// <summary>What stands between the user and Run, or nothing.</summary>
        private string WhyNot()
        {
            if (busy) return Waiting;
            if (!shot.Ok) return shot.Message;
            if (choice == null && LsText.Clean(customBox.Text) != "") return "Type a scale from 1 to 24000, such as 75 or 1:75.";
            if (choice == null && !Renamed) return "Pick a new scale, or give this one a name.";
            if (choice == shot.Scale && !Renamed) return "The view is already at " + LsText.Scale(shot.Scale) + ".";
            if (shot.Template != "" && !free) return "Tick \"Take the template off this view\" to change it here.";
            return "";
        }

        private void ShowAll()
        {
            string why = WhyNot();
            Find("RunBtn").IsEnabled = why == "";
            Set("FreeTick", free, true);
            Set("ResizeTick", resize, shot.Ok);
            Set("ExplodeTick", explode && resize, resize);
            Set("RedrawTick", redraw, shot.Ok && resize && shot.Items.Any(i => i.Flat));
            SetText("ResizeHint", LsText.ResizeHint(shot.Dims, resize));
            picked = shot.Ok && choice != null && choice != shot.Scale;
            LsPlan plan = shot.Ok ? new LsPlan(shot.Items, shot.Scale, picked ? choice.Value : shot.Scale, resize, redraw) : null;
            overlaps = picked ? plan.NewOverlaps() : new List<long>();
            ShowPreview(plan);
            ShowNotice();
            if (result != "" && choice == null) Say(result);
            else if (why != "") Say(why);
            else if (!picked) Say("The scale will show as " + Shown() + ".");
            else Say(LsText.Scale(shot.Scale) + " to " + Shown() + ". Everything keeps its place on paper.");
        }

        private void Set(string name, bool on, bool enabled)
        {
            var tick = Find<CheckBox>(name);
            tick.IsChecked = on;
            tick.IsEnabled = enabled;
        }

        /// <summary>The scale to come, with its name when it has one.</summary>
        private string Shown()
        {
            return LsText.Scale(NewScale) + (ScaleName != "" ? " (as \"" + ScaleName + "\")" : "");
        }

        private void ShowNotice()
        {
            var lines = new List<string>(lastNotes);
            if (overlaps.Count > 0)
            {
                bool one = overlaps.Count == 1;
                lines.Insert(0, LsText.Count(overlaps.Count, LsKind.Component) + (one ? " prints " : " print ") + LsText.Times(shot.Scale, choice.Value) +
                                " and will touch what is next to " + (one ? "it." : "them."));
                if (ScaleName == "") lines.Insert(1, "If you only want it to say N.T.S., keep " + LsText.Scale(shot.Scale) + " and just type the name.");
            }
            List<string> shown = lines.Take(3).ToList();
            if (lines.Count > 3) shown.Add((lines.Count - 3) + " more in the debug log.");
            SetText("NoticeText", string.Join("\n", shown));
            Find("NoticeBox").Visibility = Seeing(lines.Count > 0);
            Find("SelectBtn").Visibility = Seeing(ToSelect.Count > 0);
        }

        private List<long> ToSelect { get { return overlaps.Count > 0 ? overlaps : touching; } }

        private void Say(string text)
        {
            SetText("Status", text);
            Find("Status").ToolTip = text;
        }

        // ---------------------------------------------------------- the preview

        private void ShowPreview(LsPlan plan)
        {
            Find("AfterEmpty").Visibility = Seeing(!picked && shot.Ok);
            preview = plan == null ? null : new LsPreview(plan);
            SetText("BeforeScale", preview == null ? "" : "Now, " + LsText.Scale(shot.Scale));
            SetText("BeforeSize", preview == null ? "" : LsText.PaperSize(LsPreview.BoxOf(preview.Before)));
            SetText("AfterScale", picked ? "After, " + LsText.Scale(choice.Value) : "");
            SetText("AfterSize", picked ? LsText.PaperSize(LsPreview.BoxOf(preview.After)) : "");
            Draw();
        }

        private void Draw()
        {
            beforeCanvas.Children.Clear();
            afterCanvas.Children.Clear();
            double wide = beforeCanvas.ActualWidth, high = beforeCanvas.ActualHeight;
            if (preview == null || wide < 20 || high < 20) return;
            double s, dx, dy;
            LsPreview.Fit(preview.Whole, wide, high, out s, out dx, out dy);
            Func<LsPoint, Point> place = p => new Point(dx + s * p.X, dy - s * p.Y);
            Sketch(beforeCanvas, preview.Before, place);
            if (picked) Sketch(afterCanvas, preview.After, place);
        }

        /// <summary>One path for each kind of thing, so a view with thousands of lines still draws at once.</summary>
        private static void Sketch(Canvas canvas, List<LsShape> shapes, Func<LsPoint, Point> place)
        {
            foreach (LsInk ink in new[] { LsInk.Line, LsInk.Family, LsInk.Text })
            {
                List<LsShape> some = shapes.Where(p => p.Ink == ink && p.Points.Count > 1).ToList();
                if (some.Count == 0) continue;
                bool filled = ink == LsInk.Text;
                var geometry = new StreamGeometry();
                using (StreamGeometryContext pen = geometry.Open())
                {
                    foreach (LsShape shape in some)
                    {
                        pen.BeginFigure(place(shape.Points[0]), filled, filled);
                        pen.PolyLineTo(shape.Points.Skip(1).Select(place).ToList(), !filled, false);
                    }
                }
                geometry.Freeze();
                var path = new Path { Data = geometry };
                if (filled)
                {
                    path.SetResourceReference(Shape.FillProperty, "Muted");
                    path.Opacity = 0.55;
                }
                else
                {
                    path.SetResourceReference(Shape.StrokeProperty, ink == LsInk.Family ? "Blue" : "Text");
                    path.StrokeThickness = ink == LsInk.Family ? 1.4 : 1.0;
                }
                canvas.Children.Add(path);
            }
        }

        // ---------------------------------------------------------- running

        private void SelectThem()
        {
            List<long> keys = ToSelect;
            LsSnapshot of = shot;
            bool sent = runner.Submit("select", app => app.ActiveUIDocument == null ? 0 : LsReader.Select(app.ActiveUIDocument, of, keys), (count, problem) =>
            {
                if (Closed) return;
                Say(problem == null ? LsText.Count((int)count, LsKind.Component) + " selected in Revit." : "They could not be selected: " + FirstLine(problem));
            });
            if (!sent) Say(RevitBusy);
        }

        private void Run()
        {
            if (WhyNot() != "") return;
            LsSnapshot of = shot;
            var options = new LsOptions
            {
                NewScale = NewScale, Resize = resize, HoldSheets = Find<CheckBox>("SheetTick").IsChecked == true, FreeTemplate = free && shot.Template != "",
                Redraw = redraw && resize, Explode = explode, Name = ScaleName != "" || shot.ScaleName != "" ? ScaleName : null,
            };
            if (runner.Submit("scale", app => Scale(app.ActiveUIDocument, of, options), Ran)) SetBusy(true);
            else Say(RevitBusy);
        }

        private Seen Scale(UIDocument uidoc, LsSnapshot of, LsOptions o)
        {
            View view = LsReader.Same(uidoc, of);
            LsReport report = null;
            if (view != null && view.Scale == of.Scale)
            {
                log.Add("--- " + LsText.Scale(of.Scale) + " to " + LsText.Scale(o.NewScale) + ", resize " + o.Resize + ", hold sheets " + o.HoldSheets +
                        ", free template " + o.FreeTemplate + ", redraw " + o.Redraw + ", explode " + o.Explode + ", name " + (o.Name == null ? "-" : "\"" + o.Name + "\""));
                report = new LsScaler(uidoc, view, o, log).Run();
            }
            return new Seen { Report = report, Shot = LsReader.Snapshot(uidoc, log), Sight = LsReader.Glance(uidoc) };
        }

        private void SetBusy(bool on)
        {
            busy = Drawer.Busy = on;
            Find("body").IsEnabled = !on;
            Find("RunBtn").IsEnabled = !on && WhyNot() == "";
            if (on) Say(Waiting);
        }

        private void Ran(object answer, string problem)
        {
            if (Closed)
            {
                log.Write();
                return;
            }
            SetBusy(false);
            if (problem != null) Say("The run stopped: " + FirstLine(problem).TrimEnd('.') + ". Check the view, and undo in Revit if it has changed.");
            else Told((Seen)answer);
            log.Write();
        }

        private void Told(Seen seen)
        {
            LsReport report = seen.Report;
            sight = seen.Sight;
            Forget();
            if (report == null || !report.Ok)
            {
                Show(seen.Shot, report != null);
                Say(report != null ? report.Message : "The view in Revit has changed. Check the scale, then run it again.");
                return;
            }
            string after = LsText.Scale(report.NewScale) + (seen.Shot.ScaleName != "" ? " (as \"" + seen.Shot.ScaleName + "\")" : "");
            result = report.OldScale == report.NewScale
                ? "Done, the scale now shows as " + after + "."
                : "Done, " + LsText.Scale(report.OldScale) + " to " + after + ". " +
                  LsText.Count(report.Placed, "element holds its place", "elements hold their place") +
                  (report.Sheets > 0 ? " and the view is held on " + LsText.Count(report.Sheets, "sheet") : "") + ". Undo in Revit puts it back.";
            lastNotes = new List<string>(report.Notes);
            touching = report.Overlaps.Count > 0 ? report.Overlaps : report.Grown;
            if (report.Overlaps.Count > 0)
            {
                bool one = report.Overlaps.Count == 1;
                lastNotes.Insert(0, LsText.Count(report.Overlaps.Count, LsKind.Component) + " now " + (one ? "touches what is next to it." : "touch what is next to them."));
            }
            Show(seen.Shot, false);
            askNext = true;
            if (Drawer.Parked && !Drawer.Sliding) Landed(true);
            else Drawer.Shrink();
        }

        // ---------------------------------------------------------- happy with the change?

        /// <summary>The window has finished sliding, one way or the other.</summary>
        private void Landed(bool parked)
        {
            if (!parked)
            {
                StopAsking();
                if (askNext) Drawer.Shrink();   // it was still opening when the run ended
            }
            else if (askNext)
            {
                askNext = false;
                Ask();
            }
        }

        private void Ask()
        {
            StopAsking();
            var bar = (Window)XamlReader.Parse(ReadResource(Config.LayoutPrefix + "ConfirmBar.xaml"));
            Dress(bar);
            ((TextBlock)bar.FindName("AskDetail")).Text = result.Split(new[] { ". " }, StringSplitOptions.None)[0].TrimEnd('.');
            var note = (TextBlock)bar.FindName("AskNote");
            note.Text = string.Join("\n", lastNotes.Take(3));
            note.Visibility = Seeing(lastNotes.Count > 0);
            ((Button)bar.FindName("ConfirmBtn")).Click += (s, a) => Guard("confirm", () =>
            {
                StopAsking();
                Win.Close();
            });
            ((Button)bar.FindName("ChangeBtn")).Click += (s, a) => Guard("change", () =>
            {
                StopAsking();
                Drawer.Expand();
            });
            ((UIElement)bar.FindName("AskBar")).MouseLeftButtonDown += (s, a) => Guard("drag", bar.DragMove);
            bar.Closed += (s, a) => Guard("bar closed", () =>
            {
                if (!ReferenceEquals(asking, bar)) return;
                asking = null;   // closed without an answer
                Drawer.Expand();
            });
            if (revit != IntPtr.Zero) new WindowInteropHelper(bar).Owner = revit;
            asking = bar;
            bar.Show();
            // over the parked bar, once its own size is known
            double left, top, right, bottom;
            RevoChrome.WorkArea(Win, out left, out top, out right, out bottom);
            bar.Left = Math.Max(left, Math.Min(Win.Left + (Win.ActualWidth - bar.ActualWidth) / 2.0, right - bar.ActualWidth));
            bar.Top = Math.Max(top, Drawer.ParkedTop - bar.ActualHeight - 10.0);
        }

        private void StopAsking()
        {
            Window bar = asking;
            asking = null;
            if (bar != null) bar.Close();
        }

        protected override void OnClosed()
        {
            Closed = true;
            runner.Alive = false;   // a run still waiting is called off
            runner.OnWatchdog = null;
            askNext = false;
            StopAsking();
            if (ReferenceEquals(Current, this)) Current = null;
            if (!FullScreen)
            {
                double[] was = Drawer.SavedBounds();
                LsSettings.Set("width", ((int)(was != null ? was[2] : Win.Width)).ToString());
                LsSettings.Set("height", ((int)(was != null ? was[3] : Win.Height)).ToString());
            }
            log.Write();
        }
    }
}
