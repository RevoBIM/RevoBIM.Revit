using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using RevoBIM.IfcConverter;
using RevoBIM.MarkupToRvt.Core;
using RevoBIM.Tools.MarkupToRvt;

namespace RevoBIM.MarkupToRvt
{
    /// <summary>The checks of comments and of asking Claude, with this program itself as the stand-in for Claude Code.</summary>
    internal static partial class Program
    {
        private const string StandInFlag = "--stand-in-claude";

        /// <summary>Behaves as Claude Code would when asked as the app asks it: well, or in one of the ways it can go wrong.</summary>
        private static int StandIn(string how, string[] args)
        {
            void Say(string text) { byte[] bytes = new UTF8Encoding(false).GetBytes(text); using (Stream to = Console.OpenStandardOutput()) to.Write(bytes, 0, bytes.Length); }
            if (args.FirstOrDefault() == "auth") { Say("{\n \"loggedIn\": " + (how == "out" ? "false" : "true") + ",\n \"email\": \"x\"}"); return how == "out" ? 1 : 0; }
            string prompt = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8).ReadToEnd();
            if (how == "slow") Thread.Sleep(60000);
            if (how == "garbage") { Say("not json"); return 0; }
            if (how == "error") { Say("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,\"result\":\"You have reached your limit\"}"); return 1; }
            if (how == "old") { Console.Error.Write("error: unknown option '--restricted'"); return 1; }
            // What it was given must be as the app promises.
            string[] files = Directory.GetFiles(Environment.CurrentDirectory);
            int tools = Array.IndexOf(args, "--tools"), schema = Array.IndexOf(args, "--json-schema");
            bool good = tools > 0 && args[tools + 1] == "Read" && args.Contains("--restricted") && args.Contains("--strict-mcp-config") && args.Contains("dontAsk") && files.Length > 0 && files.All(file => file.EndsWith(".png")) &&
                        Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") == null && args[schema + 1] == Reading.Schema && args.Contains(Reading.System);
            var said = new List<string>();
            foreach (Match one in Regex.Matches(prompt, @"(?m)^C(\d+) \((.*?)\): (.*)\n((?:  .*\n?)*)"))
            {
                string number = one.Groups[1].Value, element = Regex.Match(one.Groups[4].Value, @"E(\d+):").Groups[1].Value;
                string wrong = how == "numbers" ? "999" : element;
                said.Add("{\"comment\":" + number + ",\"action\":\"" + (how == "numbers" ? "explode" : "remove") + "\",\"say\":\"" + (good ? "Remove \\u00f8 it" : "BADLY ASKED") + "\",\"elements\":[" + wrong + "],\"everywhere\":false,\"sure\":\"high\",\"ask\":\"\"}");
            }
            if (how == "numbers") said.Add("{\"comment\":777,\"action\":\"remove\",\"say\":\"x\",\"elements\":[],\"everywhere\":false,\"sure\":\"high\",\"ask\":\"\"}");
            string answer = "{\"readings\":[" + string.Join(",", said) + "]}";
            Say(how == "words"
                ? "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"Here you are: " + answer.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}"
                : "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"\",\"structured_output\":" + answer + ",\"usage\":{\"input_tokens\":1000,\"output_tokens\":200,\"server_tool_use\":{\"a\":1}}}");
            return 0;
        }

        private static void CommentChecks(string temp)
        {
            Check("an argument with quotes and slashes is passed whole", ClaudeCode.Quote("a \"b\" c\\") == "\"a \\\"b\\\" c\\\\\"" && ClaudeCode.Quote("") == "\"\"" && ClaudeCode.Quote("plain") == "plain", ClaudeCode.Quote("a \"b\" c\\"));

            string pdf = System.IO.Path.Combine(temp, "Comments.pdf");
            File.WriteAllBytes(pdf, MadePdf(0));
            Pdf.Read(pdf, 0, out Sheet sheet);
            string what = string.Join(" | ", sheet.Marks.Select(one => one.Kind + (one.Wide ? " wide" : "") + ":" + one.Text.Length));
            Check("a PDF's comments are read as objects", sheet.Marks.Count == 4 && sheet.Marks.Count(one => one.Wide) == 1 && sheet.Marks.All(one => one.Xy.Length > 0 || one.Kind == "Text"), what);
            const double pt = 72 / 25.4;
            SheetMark arrow = sheet.Marks.FirstOrDefault(one => one.Kind == "Callout");
            Check("a callout's arrow end is found", arrow?.Tip != null && Near(arrow.Tip, new[] { 302 / pt, 252 / pt }, 0.3), arrow?.Tip == null ? "none" : arrow.Tip[0] + "," + arrow.Tip[1]);

            List<Comment> list = Comments.Of(sheet, new DecisionList());
            Check("numbered points are comments of their own", list.Count == 4 && list.Any(one => one.Text == "Check heights") && list.Any(one => one.Text == "Remove hatching"), string.Join(" | ", list.Select(one => one.Text)));
            Check("only the point a wide stroke runs through is crossed", list.Where(one => one.Crossed).Select(one => one.Text).SequenceEqual(new[] { "Remove hatching" }), string.Join(" | ", list.Where(one => one.Crossed).Select(one => one.Text)));
            Check("comments are numbered from the top", list.Select(one => one.Number).SequenceEqual(new[] { 1, 2, 3, 4 }) && list[0].Text == "Check heights", list[0].Text);
            Check("comments keep their keys", Comments.Of(sheet, new DecisionList()).Select(one => one.Decision.Key).SequenceEqual(list.Select(one => one.Decision.Key)) && list.Select(one => one.Decision.Key).Distinct().Count() == 4);

            var elements = new List<MrElement>
            {
                new MrElement { Id = 11, Category = "Ducts", Name = "Rectangular Duct: Std", Size = "800x400", System = "Supply Air", Box = new double[] { 500000, 199800, 524000, 200200 }, Line = new double[] { 500000, 200000, 524000, 200000 } },
                new MrElement { Id = 12, Category = "Air Terminals", Name = "Grille: 300", Box = new double[] { 520000, 210000, 520300, 210300 } },
            };
            Fit fit = Fit.Of(50, 0, new double[] { 100, 80 }, new double[] { 500000, 200000 });
            Comment move = list.Single(one => one.Tip != null);
            var near = Comments.Near(move, fit, elements, 2500, 9);
            Check("the element at a callout's arrow is found, and one far away is not", near.Count == 1 && near[0].Key.Id == 11 && Math.Abs(near[0].Value - 445) < 20, near.Count == 0 ? "none" : near[0].Value.ToString());
            Check("an element is found by a click", Comments.At(520100, 210100, elements, 600)?.Id == 12 && Comments.At(510000, 206000, elements, 600) == null);

            List<Reading.Shot> shots = Reading.Shots(list, sheet);
            Check("every comment is on one picture, all of it", shots.Sum(one => one.Comments.Count) == 4 && shots.All(shot => shot.Comments.All(one => one.Whole[0] >= shot.Box[0] && one.Whole[2] <= shot.Box[2] && one.Whole[1] >= shot.Box[1] && one.Whole[3] <= shot.Box[3])));

            // ------------------------------------------------ the window, with the stand-in
            string folder = MrJob.FolderFor("Comments", "comments");
            Sample(folder);
            MrPlan plan = MrFile.Read<MrPlan>(MrJob.PlanOf(folder, "plan1"));
            plan.Elements = "elements_1.json";
            MrFile.Write(MrJob.PlanOf(folder, "plan1"), plan);
            MrFile.Write(System.IO.Path.Combine(MrJob.ViewOf(folder, "plan1"), plan.Elements), new MrElements { Elements = elements });
            ClaudeCode.StandIn = typeof(Program).Assembly.Location;
            void Mode(string how) { ClaudeCode.Before = new[] { StandInFlag, how }; }
            string key = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "not-a-key");
            try
            {
                Run(async () =>
                {
                    var window = new MainWindow(folder) { Left = -6000, Top = 0, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
                    window.Show();
                    Pump(window);
                    await window.Link(pdf);
                    window.Tabs.SelectedIndex = MainWindow.CommentsTab;
                    Pump(window);
                    Check("the comments are listed and on the plan", window.Remarks.Count == 4 && window.RemarkList.Children.Count == 4 && window.Canvas.Marks.Count == 4 && window.Go?.IsEnabled == true, window.Remarks.Count + " " + window.Canvas.Marks.Count);
                    Comment First(string text) { return window.Remarks.Single(one => one.Text == text); }
                    string All() { return string.Join(" | ", window.Remarks.Select(one => one.Number + ":" + string.Join(",", one.Decision.Proposals.Select(p => p.Action + "/" + p.Say + "/" + string.Join("+", p.Elements) + "/" + p.Sure)))); }

                    foreach (string bad in new[] { "out", "garbage", "error", "old" })
                    {
                        Mode(bad);
                        await window.ReadComments(window.Unread);
                        Check("nothing is made up when Claude Code goes wrong: " + bad, window.Unread.Count == 4 && window.Go.IsEnabled, All());
                    }
                    Mode("slow");
                    Task slow = window.ReadComments(window.Unread);
                    await Task.Delay(1500);
                    var stop = ((System.Windows.Controls.Panel)window.RemarkHead.Children[0]).Children.OfType<System.Windows.Controls.Button>().Single();
                    stop.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Check("a reading can be stopped", await Task.WhenAny(slow, Task.Delay(8000)) == slow && window.Unread.Count == 4);

                    Mode("ok");
                    await window.ReadComments(window.Unread);
                    Check("Claude is asked as promised, and every comment gets its reading", window.Remarks.All(one => one.Decision.Proposals.Count == 1 && one.Decision.Proposals[0].Say == "Remove ø it"), All());
                    Check("a drawing that is not lined up names no elements", window.Remarks.All(one => one.Decision.Proposals[0].Elements.Count == 0), All());

                    // Lined up, with one decided on: that one is not touched again.
                    Comment heights = First("Check heights"), arrowed = window.Remarks.Single(one => one.Tip != null);
                    heights.Decision.Proposals[0].State = Proposal.Accepted;
                    window.Sheet.Refit(fit, "Two points");
                    foreach (Comment one in window.Remarks.Where(one => one != heights)) one.Decision.Proposals.Clear();
                    Mode("numbers");
                    await window.ReadComments(window.Remarks.ToList());
                    Proposal odd = arrowed.Decision.Proposals.Single();
                    Check("numbers and actions Claude makes up are thrown away", odd.Elements.Count == 0 && odd.Action == Act.Question && odd.Sure == "low" && window.State(arrowed) == "Question", All());
                    Check("what was decided stays as it was", heights.Decision.Proposals.Single().State == Proposal.Accepted && heights.Decision.Proposals[0].Action == "remove", All());
                    arrowed.Decision.Proposals.Clear();
                    Mode("words");
                    await window.ReadComments(new List<Comment> { arrowed });
                    Check("the element a comment is about is named", arrowed.Decision.Proposals.Single().Elements.SequenceEqual(new long[] { 11 }), All());
                    window.Choose(arrowed, true);
                    Pump(window);
                    Check("a chosen comment lights its element on the plan", window.Canvas.Lit.Count == 1 && window.Canvas.Marks.Count(one => one.Chosen) == 1);
                    Task pick = window.PickElement(arrowed, arrowed.Decision.Proposals[0]);
                    window.Canvas.Answer(new double[] { 520100, 210100 });
                    await Settle();
                    await pick;
                    Check("an element can be picked by hand, and that locks the comment", arrowed.Decision.Proposals[0].Elements.Contains(12) && arrowed.Decision.Locked);
                    arrowed.Decision.Done = true;
                    window.KeepRemarks();
                    Check("no picture is left behind", Directory.GetFiles(folder, "picture*.png", SearchOption.AllDirectories).Length == 0);
                    window.Close();

                    var after = new MainWindow(folder) { Left = -6000, Top = 0, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
                    after.Show();
                    for (int n = 0; n < 100 && after.Remarks.Count == 0; n++) await Task.Delay(20);
                    Comment kept = after.Remarks.SingleOrDefault(one => one.Tip != null);
                    Check("decisions are kept with the job", kept != null && kept.Decision.Done && kept.Decision.Proposals.Single().Elements.SequenceEqual(new long[] { 11, 12 }) && after.Remarks.Single(one => one.Text == "Check heights").Decision.Proposals[0].State == Proposal.Accepted);
                    after.Close();
                });
            }
            finally { ClaudeCode.StandIn = null; ClaudeCode.Before = new string[0]; Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", key); }
        }

        /// <summary>What Claude would be shown of a sheet, as files to look at: --shots folder pdf.</summary>
        private static int ShotsOf(string folder, string pdf)
        {
            Directory.CreateDirectory(folder);
            Pdf.Read(pdf, 0, out Sheet sheet);
            List<Comment> list = Comments.Of(sheet, new DecisionList());
            List<Reading.Shot> shots = Reading.Shots(list, sheet);
            for (int n = 0; n < shots.Count; n++) Reading.Save(Reading.Picture(shots[n], pdf, 0, null, null), System.IO.Path.Combine(folder, "shot" + (n + 1) + ".png"));
            File.WriteAllLines(System.IO.Path.Combine(folder, "comments.txt"), new[] { sheet.Marks.Count + " marks, " + sheet.Marks.Count(one => one.Wide) + " wide, " + list.Count + " comments, " + shots.Count + " pictures, " + Reading.Calls(shots).Count + " calls" }
                .Concat(list.Select(one => one.Number + " " + one.Kind + (one.Crossed ? " CROSSED" : "") + " at " + string.Join(",", one.Box.Select(v => v.ToString("0"))) + (one.Tip == null ? "" : " tip " + one.Tip[0].ToString("0") + "," + one.Tip[1].ToString("0")) + " | " + one.Text)));
            return 0;
        }
    }
}
