using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.IfcConverter;
using RevoBIM.MarkupToRvt.Core;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt
{
    /// <summary>The Comments tab: every comment on the chosen PDF, what Claude makes of it, and what Drew decides.</summary>
    internal sealed partial class MainWindow
    {
        internal const int CommentsTab = 1;
        internal List<Comment> Remarks = new List<Comment>();
        internal List<MrElement> Elements = new List<MrElement>();
        private DecisionList decided = new DecisionList();
        private string remarksOf = "";
        internal Comment Chosen;

        internal readonly StackPanel RemarkList = new StackPanel(), RemarkHead = new StackPanel();
        internal Button Go;
        private readonly TextBox rules = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 52, MaxHeight = 130, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly ComboBox which = new ComboBox { Width = 130 };
        private readonly Dictionary<Comment, FrameworkElement> rows = new Dictionary<Comment, FrameworkElement>();
        private CancellationTokenSource reading;
        private string claude = "";
        private bool signIn;

        private static readonly string[] Views = { "All", "To decide", "Questions", "Accepted", "Rejected", "Done" };

        private UIElement RemarksPart()
        {
            foreach (string view in Views) which.Items.Add(view);
            which.SelectedIndex = 0;
            which.SelectionChanged += (s, e) => { if (!filling) FillRemarks(); };
            rules.ToolTip = "Goes to Claude with every reading, for this project. For example: FSD means fire and smoke damper; EX ducts are dirty extract.";
            rules.LostKeyboardFocus += (s, e) => KeepRules();
            Canvas.Clicked += (x, y, reach) =>
            {
                if (Tabs.SelectedIndex != CommentsTab || Sheet?.Fit == null) return;
                Comment hit = Remarks.Select(one => new { one, far = Far(one, x, y) }).Where(one => one.far <= reach).OrderBy(one => one.far).ThenBy(one => (one.one.Box[2] - one.one.Box[0]) * (one.one.Box[3] - one.one.Box[1])).FirstOrDefault()?.one;
                if (hit != null) Choose(hit, false);
            };
            Tabs.SelectionChanged += (s, e) => { if (e.OriginalSource == Tabs) ShowMarks(); };
            return Docked(Scroll(RemarkList), RemarkHead);
        }

        private double Far(Comment one, double x, double y)
        {
            double[] p = Sheet.Fit.Back(x, y);
            double To(double[] box) { double dx = Math.Max(0, Math.Max(box[0] - p[0], p[0] - box[2])), dy = Math.Max(0, Math.Max(box[1] - p[1], p[1] - box[3])); return Math.Sqrt(dx * dx + dy * dy) * Sheet.Fit.Scale; }
            return Math.Min(To(one.Box), one.Tip == null ? double.MaxValue : To(new[] { one.Tip[0], one.Tip[1], one.Tip[0], one.Tip[1] }));
        }

        private string RulesFile { get { return Path.Combine(Work.Folder, "rules.txt"); } }

        internal void KeepRules()
        {
            if (Work == null) return;
            try { if ((File.Exists(RulesFile) ? File.ReadAllText(RulesFile) : "") != rules.Text) MrFile.Whole(RulesFile, fresh => File.WriteAllText(fresh, rules.Text)); }
            catch (IOException error) { said.Text = "The project notes could not be saved: " + error.Message; }
        }

        /// <summary>Another project: its own notes for Claude.</summary>
        private void LoadRules() { try { rules.Text = Work != null && File.Exists(RulesFile) ? File.ReadAllText(RulesFile) : ""; } catch (IOException) { rules.Text = ""; } claude = ""; signIn = false; }

        /// <summary>The elements that came with the plan.</summary>
        private void LoadElements()
        {
            MrPlan plan = Plan.Length > 0 && Work.Plans.TryGetValue(Plan, out MrPlan found) ? found : null;
            // The name comes from a file: only one beside the plan is opened.
            Elements = string.IsNullOrEmpty(plan?.Elements) ? new List<MrElement>() : (MrFile.Read<MrElements>(Path.Combine(MrJob.ViewOf(Work.Folder, Plan), Path.GetFileName(plan.Elements)))?.Elements ?? new List<MrElement>()).Where(one => one?.Box != null && one.Box.Length == 4).ToList();
        }

        /// <summary>The comments of the drawing that is chosen, read again only when it is another one or another page.</summary>
        private void LoadRemarks()
        {
            string now = Sheet?.Sheet == null ? "" : Work.Folder + "\n" + Plan + "\n" + Sheet.Id + "\n" + Sheet.Page;
            if (now != remarksOf)
            {
                reading?.Cancel();
                remarksOf = now;
                Chosen = null;
                decided = now.Length == 0 ? new DecisionList() : MrFile.Read<DecisionList>(Comments.FileOf(Work.Folder, Plan, Sheet)) ?? new DecisionList();
                Remarks = now.Length == 0 ? new List<Comment>() : Comments.Of(Sheet.Sheet, decided);
            }
            FillRemarks();
        }

        internal void KeepRemarks()
        {
            decided.Comments = Remarks.Select(one => one.Decision).Where(one => one.Done || one.Proposals.Count > 0).ToList();
            try { MrFile.Write(Comments.FileOf(Work.Folder, Plan, Sheet), decided); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException) { said.Text = "The comments could not be saved: " + error.Message; }
        }

        internal void Choose(Comment one, bool go)
        {
            Chosen = one == Chosen && go ? null : one;
            // Chosen on the plan, it must be on the list to be seen.
            if (Chosen != null && !Listed(Chosen)) { filling = true; which.SelectedIndex = 0; filling = false; }
            FillRemarks();
            if (Chosen == null) return;
            if (go && Sheet?.Fit != null)
            {
                double[] all = one.Whole, a = Sheet.Fit.To((all[0] + all[2]) / 2, (all[1] + all[3]) / 2);
                Canvas.Go(a[0], a[1], Math.Max(all[2] - all[0] + 60, 160) * Sheet.Fit.Scale, Math.Max(all[3] - all[1] + 40, 110) * Sheet.Fit.Scale);
            }
            else if (rows.TryGetValue(one, out FrameworkElement row)) Dispatcher.BeginInvoke(new Action(() => row.BringIntoView()), System.Windows.Threading.DispatcherPriority.Background);
        }

        // ============================================================ how each stands

        internal bool IsDone(Comment one) { return one.Decision.Done || decided.Strokes && one.Crossed; }

        internal string State(Comment one)
        {
            if (IsDone(one)) return "Done";
            List<Proposal> all = one.Decision.Proposals;
            if (all.Count == 0) return "";
            if (all.All(p => p.State == Proposal.Rejected)) return "Rejected";
            List<Proposal> open = all.Where(p => p.State == Proposal.Open).ToList();
            if (open.Count == 0) return "Accepted";
            return open.Any(p => p.Action == Act.Question || p.Ask.Length > 0) ? "Question" : open.Any(p => p.Sure != "high") ? "Check" : "Read";
        }

        private static string Colour(string state)
        {
            switch (state)
            {
                case "Accepted": return "BlueBrush";
                case "Read": return "GreenBrush";
                case "Check": return "OrangeBrush";
                case "Question": return "RedBrush";
                default: return "MutedBrush";
            }
        }

        private bool Listed(Comment one)
        {
            string state = State(one);
            switch (which.SelectedIndex)
            {
                case 1: return state == "" || state == "Read" || state == "Check" || state == "Question";
                case 2: return state == "Question";
                case 3: return state == "Accepted";
                case 4: return state == "Rejected";
                case 5: return state == "Done";
                default: return true;
            }
        }

        private void ShowMarks()
        {
            bool on = Tabs.SelectedIndex == CommentsTab && Sheet?.Fit != null && Sheet.Shown;
            Canvas.Marks = !on ? new List<PlanCanvas.Mark>() : Remarks.Where(one => one == Chosen || Listed(one)).Select(one => new PlanCanvas.Mark { At = Sheet.Fit.To(one.Box[0], one.Box[3]), Text = one.Number.ToString(), Colour = Colour(State(one)), Chosen = one == Chosen }).ToList();
            Canvas.Lit = !on || Chosen == null ? new List<MrElement>() : Elements.Where(element => Chosen.Decision.Proposals.Any(p => p.State != Proposal.Rejected && p.Elements.Contains(element.Id))).ToList();
            Canvas.InvalidateVisual();
        }

        // ============================================================ asking Claude

        /// <summary>Those with nothing said about them yet: what was read once is not sent again.</summary>
        internal List<Comment> Unread { get { return Remarks.Where(one => !IsDone(one) && !one.Decision.Locked && one.Decision.Proposals.Count == 0).ToList(); } }

        internal async Task ReadComments(List<Comment> list)
        {
            if (reading != null || list.Count == 0 || Sheet?.Sheet == null) return;
            string agreed = "claude_" + Path.GetFileName(Work.Folder);
            if (Settings.Keep && Settings.Get(agreed) != "yes")
            {
                if (!Prompt.Ask(this, "Send this drawing's comments to Claude?", "Pictures of the drawing round each comment, the words on it and the names of nearby Revit elements go to Anthropic, through the Claude Code signed in on this computer. Check that the client's confidentiality terms allow it.\n\nYou are asked once for each project.", "Send", "Not now")) return;
                Settings.Set(agreed, "yes");
            }
            Linked sheet = Sheet;
            string folder = Work.Folder, plan = Plan, of = remarksOf;
            using (var stop = new CancellationTokenSource())
            {
                reading = stop;
                signIn = false;
                claude = "Looking for Claude Code...";
                FillHead();
                int done = 0;
                long used = 0;
                try
                {
                    ClaudeCode.Ready ready = await ClaudeCode.Look();
                    if (ready == ClaudeCode.Ready.Missing) { claude = "Claude Code is not installed on this computer. Get it from claude.com/claude-code, sign in, then try again."; return; }
                    if (ready == ClaudeCode.Ready.SignedOut) { claude = "Claude Code is not signed in on this computer. Sign in, then press Read again."; signIn = true; return; }
                    List<List<Reading.Shot>> calls = Reading.Calls(Reading.Shots(list, sheet.Sheet));
                    foreach (List<Reading.Shot> call in calls)
                    {
                        stop.Token.ThrowIfCancellationRequested();
                        claude = "Claude is reading: " + done + " of " + list.Count + " comments done...";
                        FillHead();
                        ClaudeCode.Usage usage = await Reading.Call(call, sheet, Drawings.FileOf(folder, plan, sheet), Elements, rules.Text, Path.Combine(MrJob.ViewOf(folder, plan), "source", sheet.Id, "claude"), Settings.Get("model"), stop.Token);
                        if (remarksOf != of) return;
                        used += usage.All;
                        done += call.Sum(shot => shot.Comments.Count);
                        KeepRemarks();
                        FillRemarks();
                    }
                    int silent = list.Count(one => one.Decision.Proposals.Count == 0);
                    claude = "Read " + (list.Count - silent) + (list.Count - silent == 1 ? " comment" : " comments") + (used > 0 ? ", " + Number(used / 1000.0) + " thousand tokens" : "") + "." + (silent > 0 ? " " + silent + " got no answer: press Read to try those again." : "");
                }
                catch (OperationCanceledException) { claude = "Stopped. " + done + " of " + list.Count + " comments were read and are kept."; }
                catch (Exception error) when (error is ClaudeCode.Trouble || error is IOException || error is InvalidDataException || error is UnauthorizedAccessException) { claude = error.Message; }
                finally
                {
                    reading = null;
                    if (remarksOf != of) claude = "";
                    FillRemarks();
                }
            }
        }

        // ============================================================ the tab

        private void FillHead()
        {
            RemarkHead.Children.Clear();
            Go = null;
            if (Remarks.Count == 0)
            {
                RemarkHead.Children.Add(Text(Sheet == null ? "Link a PDF first: its comments are listed here." : Sheet.Sheet == null ? "Reading..." : Sheet.Cad ? "Comments are read from PDFs. This drawing is a " + Path.GetExtension(Sheet.Name).Trim('.').ToUpperInvariant() + "." : "There are no comments on this page.", 12.5, false, "MutedBrush"));
                return;
            }
            int unread = Unread.Count, strokes = Sheet.Sheet.Marks.Count(one => one.Wide), crossed = Remarks.Count(one => one.Crossed);
            if (reading != null) RemarkHead.Children.Add(Row(Press("Stop", () => reading?.Cancel(), "What has been read is kept.")));
            else
            {
                Go = Press(unread == 0 ? "All read" : unread == Remarks.Count ? "Read with Claude (" + unread + ")" : "Read the rest with Claude (" + unread + ")", async () => await ReadComments(Unread), "Claude says what each comment asks for and which Revit element it is about. Nothing is changed: you accept, correct or reject each one.");
                Go.SetResourceReference(StyleProperty, "GreenButton");
                Go.IsEnabled = unread > 0;
                RemarkHead.Children.Add(Row(Go, signIn ? Press("Sign in", () => { try { ClaudeCode.SignIn(); } catch (Exception error) { said.Text = error.Message; } }, "Opens Claude Code's own sign-in in a window of its own. This app never sees it.") : null));
            }
            if (claude.Length > 0) RemarkHead.Children.Add(At(Text(claude, 12, false, "MutedBrush"), 0, 0, 0, 6));
            if (Sheet.How.Length == 0) RemarkHead.Children.Add(At(Text("Line the drawing up first, on the Drawing tab. Until then Claude cannot say which Revit elements a comment is about.", 12, false, "OrangeBrush"), 0, 0, 0, 6));
            else if (Elements.Count == 0) RemarkHead.Children.Add(At(Text("This plan came without its Revit elements, so Claude cannot say which ones a comment is about. Send it again from Revit with add-in 0.189 or later.", 12, false, "OrangeBrush"), 0, 0, 0, 6));
            if (strokes > 0)
            {
                var tick = new CheckBox { IsChecked = decided.Strokes, Content = Text("Red strokes mean done (" + crossed + " crossed)"), ToolTip = strokes + " wide see-through pencil strokes are on this page. Ticked, the comments they run through count as done and are not sent to Claude.", Margin = new Thickness(0, 0, 0, 8) };
                tick.Click += (s, e) => { decided.Strokes = tick.IsChecked == true; KeepRemarks(); FillRemarks(); };
                RemarkHead.Children.Add(tick);
            }
            var notes = new Expander { Header = "Notes for Claude on this project", IsExpanded = rules.IsKeyboardFocusWithin, Content = Loose(rules), Margin = new Thickness(0, 0, 0, 8) };
            notes.SetResourceReference(ForegroundProperty, "TextBrush");
            RemarkHead.Children.Add(notes);
            RemarkHead.Children.Add(Row(Text("Show"), Loose(which) , Text(Remarks.Count(Listed) + " of " + Remarks.Count, 11.5, false, "MutedBrush")));
        }

        internal void FillRemarks()
        {
            FillHead();
            RemarkList.Children.Clear();
            rows.Clear();
            foreach (Comment one in Remarks.Where(one => one == Chosen || Listed(one)))
            {
                FrameworkElement row = RowOf(one);
                rows[one] = row;
                RemarkList.Children.Add(row);
            }
            ShowMarks();
        }

        private FrameworkElement RowOf(Comment one)
        {
            string state = State(one);
            var badge = new Border { MinWidth = 28, Height = 22, CornerRadius = new CornerRadius(11), Padding = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 9, 0), Child = new TextBlock { Text = one.Number.ToString(), Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            badge.SetResourceReference(Border.BackgroundProperty, Colour(state));
            DockPanel.SetDock(badge, Dock.Left);
            var words = new StackPanel();
            words.Children.Add(Text(one.Text.Length > 0 ? one.Text : one.Kind + ", no words", 12.5, one == Chosen));
            words.Children.Add(Text(one.Kind + (state.Length == 0 ? "  ·  Not read" : "  ·  " + (state == "Read" ? "To decide" : state == "Check" ? "To decide, check it" : state)) + (one.Crossed && !IsDone(one) ? "  ·  Red stroke through it" : ""), 11, false, Colour(state)));
            if (one != Chosen) foreach (Proposal p in one.Decision.Proposals) words.Children.Add(At(Text(Act.Label(p.Action) + ": " + p.Say, 12, false, "MutedBrush"), 0, 2, 0, 0));
            var top = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Show it on the plan" };
            top.Children.Add(badge);
            top.Children.Add(words);
            top.MouseLeftButtonUp += (s, e) => Choose(one, true);
            var all = new StackPanel();
            all.Children.Add(top);
            if (one == Chosen) Decide(all, one);
            Border row = Panel(all, one == Chosen ? "FieldBrush" : "CardBrush");
            row.Padding = new Thickness(6, 6, 6, 6);
            row.CornerRadius = new CornerRadius(5);
            row.Margin = new Thickness(0, 0, 4, 2);
            return row;
        }

        private void Changed(Comment one) { KeepRemarks(); FillRemarks(); }

        /// <summary>What can be done with the comment that is chosen.</summary>
        private void Decide(StackPanel into, Comment one)
        {
            foreach (Proposal p in one.Decision.Proposals.ToList())
            {
                Proposal it = p;
                var part = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
                bool open = it.State == Proposal.Open;
                var action = new ComboBox { Width = 210, IsEnabled = open };
                foreach (string label in Act.Labels) action.Items.Add(label);
                action.SelectedIndex = Array.IndexOf(Act.Names, it.Action);
                action.SelectionChanged += (s, e) => { it.Action = Act.Names[action.SelectedIndex]; it.Mine = true; Changed(one); };
                part.Children.Add(Row(action, it.Mine ? Text("Yours", 11, false, "BlueBrush") : Text("Claude" + (it.Sure.Length > 0 ? ", " + (it.Sure == "high" ? "sure" : it.Sure == "medium" ? "fairly sure" : "not sure") : ""), 11, false, "MutedBrush")));
                var say = new TextBox { Text = it.Say, TextWrapping = TextWrapping.Wrap, IsReadOnly = !open, Margin = new Thickness(0, 0, 0, 6), ToolTip = "What is to be done. Correct it here." };
                say.TextChanged += (s, e) => { it.Say = say.Text; it.Mine = true; };
                say.LostKeyboardFocus += (s, e) => KeepRemarks();
                part.Children.Add(say);
                if (it.Ask.Length > 0 && open) part.Children.Add(At(Text("Claude asks: " + it.Ask, 12, true, "RedBrush"), 0, 0, 0, 6));
                if (it.Everywhere) part.Children.Add(At(Text("For all of its kind on the plan", 11.5, false, "MutedBrush"), 0, 0, 0, 6));
                foreach (long id in it.Elements.ToList())
                {
                    MrElement element = Elements.FirstOrDefault(found => found.Id == id);
                    Button off = Press("Take off", () => { it.Elements.Remove(id); it.Mine = true; Changed(one); }, "It is not about this element.");
                    off.IsEnabled = open;
                    DockPanel.SetDock(off, Dock.Right);
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                    row.Children.Add(off);
                    row.Children.Add(Text(element == null ? "Element " + id + " is no longer on the plan" : Reading.About(element) + "  (" + id + ")", 11.5, false, element == null ? "RedBrush" : "GreenBrush"));
                    part.Children.Add(row);
                }
                Button yes = Press("Accept", () => { it.State = Proposal.Accepted; Changed(one); }, "This is what is to be done. Nothing goes to Revit yet.");
                yes.SetResourceReference(StyleProperty, "GreenButton");
                part.Children.Add(open
                    ? Row(yes, Press("Reject", () => { it.State = Proposal.Rejected; Changed(one); }, "Not this."), Elements.Count > 0 && Sheet.How.Length > 0 ? Press("Pick element", async () => await PickElement(one, it), "Click a duct, fitting or terminal on the plan to add it.") : null)
                    : Row(Text(it.State == Proposal.Accepted ? "Accepted" : "Rejected", 12.5, true, it.State == Proposal.Accepted ? "BlueBrush" : "MutedBrush"), Press("Change", () => { it.State = Proposal.Open; it.Mine = true; Changed(one); }, "Decide again.")));
                into.Children.Add(part);
            }
            bool all = one.Decision.Proposals.Count > 0;
            into.Children.Add(At((FrameworkElement)Row(
                Press(all ? "Add another action" : "Decide it myself", () => { one.Decision.Proposals.Add(new Proposal { Action = Act.Question, Say = one.Text, Mine = true }); Changed(one); }, all ? "The comment asks for something else as well." : "Say what it means without Claude."),
                reading == null && !one.Decision.Done ? Press("Read again", async () => { if (one.Decision.Locked && !Prompt.Ask(this, "Read comment " + one.Number + " again?", "What you decided about it is thrown away.", "Read again", "Keep mine")) return; one.Decision.Proposals.Clear(); KeepRemarks(); await ReadComments(new List<Comment> { one }); }, "Has Claude read only this comment.") : null,
                Press(one.Decision.Done ? "Not done" : "Already done", () => { one.Decision.Done = !one.Decision.Done; Changed(one); }, "Marks the comment as dealt with.")), 0, 8, 0, 0));
        }

        internal async Task PickElement(Comment one, Proposal it)
        {
            double[] at = await Canvas.Ask(null, "Click the duct, fitting or terminal this comment is about", false);
            if (at == null || !Remarks.Contains(one)) return;
            MrElement found = Comments.At(at[0], at[1], Elements, 600);
            if (found == null) { said.Text = "There is no Revit element of this model there."; return; }
            said.Text = "";
            if (!it.Elements.Contains(found.Id)) it.Elements.Add(found.Id);
            it.Mine = true;
            Changed(one);
        }
    }
}
