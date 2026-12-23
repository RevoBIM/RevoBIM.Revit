using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RevoBIM.FamilyRecipes.Core;

namespace RevoBIM.FamilyRecipes.UI
{
    /// <summary>What Claude read, beside the page it was read from. Values can be corrected before approving.</summary>
    public sealed class RecipeView
    {
        public Grid Root { get; private set; }
        public Recipe Recipe { get; private set; }
        public List<string> Problems { get; private set; }
        public event Action Changed;

        readonly AttachmentPane _basis, _symbols; readonly Border _host; readonly StackPanel _problems, _questions;

        public RecipeView(JobStore store, FamilyJob job)
        {
            Recipe = Recipe.Load(store.RecipePath(job));
            Root = Ui.Load<Grid>("RecipeView.xaml");
            Root.Get<TextBlock>("TitleText").Text = job.Name;
            var summary = Recipe.Text(((JsonObject)Recipe.Root["family"])["summary"]);
            Root.Get<TextBlock>("SummaryText").Text = summary.Length > 0 ? summary : job.Discipline + " / " + job.Category;
            _host = Root.Get<Border>("SourceHost"); _problems = Root.Get<StackPanel>("ProblemsPanel"); _questions = Root.Get<StackPanel>("QuestionPanel");
            _basis = new AttachmentPane(store, job, Slot.Basis, "Where it was read", "No files were attached.", true);
            _symbols = new AttachmentPane(store, job, Slot.Symbols, "Where it was read", "No files were attached.", true);
            _basis.Root.Get<Button>("Expand").Visibility = _symbols.Root.Get<Button>("Expand").Visibility = Visibility.Collapsed;
            _host.Child = _basis.Count > 0 ? _basis.Root : _symbols.Root;

            var rows = Root.Get<StackPanel>("ParameterPanel");
            foreach (var p in Recipe.Items("parameters")) rows.Children.Add(Row(p));
            foreach (var q in Recipe.Items("questions").Where(q => Recipe.ParameterFor(q) == null)) _questions.Children.Add(Question(q));
            Root.Get<TextBlock>("PartsText").Text = Parts();
            Check();
        }

        static string BasisName(JsonObject p)
        {
            var e = p["evidence"] as JsonObject;
            if (Recipe.Text(p["formula"]).Length > 0 && e == null) return "Formula: " + Recipe.Text(p["formula"]);
            if (e == null) return p["value"] == null ? "Not found in the files" : "No source given";
            var basis = Recipe.Text(e["basis"]);
            if (basis == "user") return "Set by you";
            var where = Recipe.Text(e["file"]); if (Recipe.Text(e["page"]).Length > 0) where += ", page " + Recipe.Text(e["page"]);
            var text = Recipe.Text(e["text"]);
            return char.ToUpperInvariant((basis + " ")[0]) + basis.Substring(Math.Min(1, basis.Length)) + (text.Length > 0 ? " \"" + text + "\"" : "") + (where.Length > 0 ? " (" + where + ")" : "");
        }

        static string BasisBrush(JsonObject p)
        {
            var e = p["evidence"] as JsonObject; var b = e == null ? "" : Recipe.Text(e["basis"]);
            return p["value"] == null && Recipe.Text(p["formula"]).Length == 0 ? "RedFill" : b == "assumed" || (e == null && Recipe.Text(p["formula"]).Length == 0) ? "OrangeFill" : "MutedFill";
        }

        FrameworkElement Row(JsonObject p)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 6), Background = System.Windows.Media.Brushes.Transparent };
            foreach (var w in new[] { new GridLength(1.2, GridUnitType.Star), new GridLength(112), new GridLength(1.5, GridUnitType.Star) }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
            var name = Ui.Text(Recipe.Text(p["name"])); name.Margin = new Thickness(0, 0, 10, 0);
            name.ToolTip = (Recipe.Text(p["instance"]) == "true" ? "Instance" : "Type") + " parameter, " + Recipe.Text(p["kind"]);
            var length = Recipe.Text(p["kind"]) == "length";
            var box = new TextBox { Text = Shown(p), Tag = length ? "mm" : "", VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(box, 1);
            var source = Ui.Text(BasisName(p), BasisBrush(p), 12); source.Margin = new Thickness(12, 0, 0, 0); source.Cursor = Cursors.Hand;
            Grid.SetColumn(source, 2);
            // Kept as it is typed: Approve is disabled until every value is in, and a disabled button cannot take focus.
            box.TextChanged += (s, e) => { if (Recipe.SetValue(p, box.Text) == null) { Describe(p, source); Check(); } };
            box.LostKeyboardFocus += (s, e) => Commit(p, box, source);
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { Commit(p, box, source); box.SelectAll(); e.Handled = true; } };
            grid.PreviewMouseLeftButtonDown += (s, e) => ShowSource(p);
            grid.Children.Add(name); grid.Children.Add(box); grid.Children.Add(source);
            return grid;
        }

        static string Shown(JsonObject p) { var t = Recipe.Text(p["value"]); return Recipe.Text(p["kind"]) == "yesno" ? (t == "true" ? "Yes" : t == "false" ? "No" : t) : t; }

        void Commit(JsonObject p, TextBox box, TextBlock source)
        {
            var wrong = Recipe.SetValue(p, box.Text);
            if (wrong != null) { source.Text = wrong; source.SetResourceReference(TextBlock.ForegroundProperty, "RedFill"); return; }
            box.Text = Shown(p);
            Describe(p, source); Check();
        }

        static void Describe(JsonObject p, TextBlock source) { source.Text = BasisName(p); source.SetResourceReference(TextBlock.ForegroundProperty, BasisBrush(p)); }

        void ShowSource(JsonObject p)
        {
            var e = p["evidence"] as JsonObject; if (e == null) return;
            var file = Recipe.Text(e["file"]); int page; if (!int.TryParse(Recipe.Text(e["page"]), out page)) page = 1;
            if (file.Length == 0) return;
            if (_basis.Show(file, page)) _host.Child = _basis.Root;
            else if (_symbols.Show(file, page)) _host.Child = _symbols.Root;
        }

        FrameworkElement Question(JsonObject q)
        {
            var s = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            var ask = Ui.Text(Recipe.Text(q["ask"]), "OrangeFill"); ask.Margin = new Thickness(0, 0, 0, 5);
            var box = new TextBox { Text = Recipe.Text(q["answer"]), Tag = "Your answer" };
            box.TextChanged += (a, e) => { q["answer"] = box.Text; Check(); };
            s.Children.Add(ask); s.Children.Add(box);
            return s;
        }

        static int Count(JsonObject y) { var a = (y["sketch"] is JsonObject ? y["sketch"]["Items"] : y["items"]) as JsonArray; return a == null ? 0 : a.Count; }

        string Parts()
        {
            var lines = new List<string>();
            foreach (var s in Recipe.Items("solids")) lines.Add("Solid: " + Recipe.Text(s["id"]) + ", " + Recipe.Text(s["type"]) + (Recipe.Text(s["note"]).Length > 0 ? ", " + Recipe.Text(s["note"]) : ""));
            foreach (var c in Recipe.Items("connectors")) lines.Add("Connector: " + Recipe.Text(c["id"]) + ", " + string.Join(" ", new[] { Recipe.Text(c["system"]), Recipe.Text(c["shape"]), Recipe.Text(c["domain"]) }.Where(x => x.Length > 0)) + ", on " + Recipe.Text(c["hostSolid"]));
            foreach (var y in Recipe.Items("symbols")) lines.Add("Symbol: " + Recipe.Text(y["id"]) + ", " + (y["build"] is JsonObject ? Recipe.Text(y["build"]["familyType"]) + (Recipe.Text(y["build"]["insideFamily"]) == "true" ? " inside the family" : " on its own") : Recipe.Text(y["view"])) + ", " + Count(y) + " items" + (y["sketch"] != null ? ", exactly as you drew it" : ""));
            foreach (var y in Recipe.Items("symbols")) if (y["sketch"] is JsonObject) foreach (var l in ((JsonArray)y["sketch"]["Items"]).OfType<JsonObject>().Where(l => Recipe.Text(l["Kind"]) == "Label"))
                        lines.Add("Label in " + Recipe.Text(y["id"]) + ": shows " + (Recipe.Text(l["Parameter"]).Length > 0 ? Recipe.Text(l["Parameter"]) : "nothing yet") + (Recipe.Text(l["Description"]).Length > 0 ? " (" + Recipe.Text(l["Description"]) + ")" : ""));
            foreach (var y in Recipe.Items("symbols"))
            {
                if (y["sizes"] is JsonArray) foreach (var z in ((JsonArray)y["sizes"]).OfType<JsonObject>()) lines.Add("Size in " + Recipe.Text(y["id"]) + ": driven by " + (Recipe.Text(z["parameter"]).Length > 0 ? Recipe.Text(z["parameter"]) : "nothing yet") + ", drawn at " + Recipe.Text(z["drawnSize"]) + " mm");
                if (y["objectStyles"] is JsonArray) lines.Add("Line styles in " + Recipe.Text(y["id"]) + ": " + string.Join(", ", ((JsonArray)y["objectStyles"]).Select(o => Recipe.Text(o["shownAs"] ?? o["style"]))));
            }
            var types = Recipe.Items("types").Select(t => Recipe.Text(t["name"])).ToList();
            if (types.Count > 0) lines.Add("Types: " + string.Join(", ", types));
            return lines.Count == 0 ? "None." : string.Join("\n", lines);
        }

        void Check()
        {
            Problems = Recipe.Problems();
            _problems.Children.Clear();
            foreach (var p in Problems.Take(8)) { var t = Ui.Text(p, "RedFill", 12.5); t.Margin = new Thickness(0, 0, 0, 3); _problems.Children.Add(t); }
            if (Problems.Count > 8) _problems.Children.Add(Ui.Text("and " + (Problems.Count - 8) + " more", "RedFill", 12.5));
            _problems.Visibility = Problems.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (Changed != null) Changed();
        }
    }
}
