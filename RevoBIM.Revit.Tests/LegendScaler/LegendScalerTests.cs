using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using RevoBIM.Tools.LegendScaler;

namespace RevoBIM.Tests
{
    /// <summary>
    /// Legend Scaler. Expected() runs every case in expected-results.json, exact answers from the pyRevit version 1.1.3; the
    /// rest are the Revit-free cases of its bench_logic.py, with families measured by a small stand-in.
    /// </summary>
    internal static class LegendScalerTests
    {
        public static void Run()
        {
            Expected();
            Scales();
            Leaders();
            RealSizeDrawing();
            HostLengths();
            Overlaps();
            Sheets();
            Preview();
            Steps();
            Words();
            NestedSymbols();
            Placements();
            CalculationPoints();
            FireAlarmLegend();
        }

        // ---------------------------------------------------------- the pyRevit version's own answers

        private static void Expected()
        {
            JsonElement root;
            using (System.IO.Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("legend-scaler.json"))
                root = JsonDocument.Parse(stream).RootElement;

            foreach (JsonElement c in root.GetProperty("plan").EnumerateArray())
            {
                int from = c.GetProperty("old").GetInt32(), to = c.GetProperty("new").GetInt32();
                string name = c.GetProperty("name").GetString() + " " + from + " to " + to;
                List<JsonElement> told = c.GetProperty("items").EnumerateArray().ToList();
                List<LsItem> items = told.Select((t, n) => new LsItem(n, Enum.Parse<LsKind>(t.GetProperty("kind").GetString(), true),
                                                                     Box(t.GetProperty("box")), Point(t.GetProperty("anchor")))
                {
                    Loose = t.GetProperty("loose").GetBoolean(),
                    Leaders = t.GetProperty("leaders").EnumerateArray().Select(Leader).ToList(),
                }).ToList();
                var plan = new LsPlan(items, from, to, c.GetProperty("resize").GetBoolean());
                Near(name + " fixed point", Point(c.GetProperty("fixed")), plan.Fixed);
                for (int n = 0; n < items.Count; n++)
                {
                    string which = name + " " + told[n].GetProperty("key").GetString();
                    Near(which + " target", Point(told[n].GetProperty("target")), plan.Target(items[n]));
                    LsBox want = Box(told[n].GetProperty("after_box")), got = plan.AfterBox(items[n]);
                    Near(which + " box, low corner", new LsPoint(want.X0, want.Y0), new LsPoint(got.X0, got.Y0));
                    Near(which + " box, high corner", new LsPoint(want.X1, want.Y1), new LsPoint(got.X1, got.Y1));
                    int i = 0;
                    foreach (JsonElement leader in told[n].GetProperty("leaders").EnumerateArray())
                        Near(which + " leader " + i, Point(leader.GetProperty("to")), plan.LeaderPoint(items[n], items[n].Leaders[i++]));
                }
            }

            foreach (JsonElement c in root.GetProperty("parse_scale").EnumerateArray())
                Check.Same("reads '" + c[0].GetString() + "'", c[1].ValueKind == JsonValueKind.Null ? (int?)null : c[1].GetInt32(), LsText.ParseScale(c[0].GetString()));

            foreach (JsonElement c in root.GetProperty("pins_of").EnumerateArray())
            {
                LsPins pins = LsPins.Of(Box(c.GetProperty("at_6000")), Box(c.GetProperty("at_12000")));
                Near("pins across", Numbers(c.GetProperty("pins")[0]), pins.X);
                Near("pins up", Numbers(c.GetProperty("pins")[1]), pins.Y);
            }

            foreach (JsonElement c in root.GetProperty("shared_offset").EnumerateArray())
            {
                LsPoint? got = LsPins.SharedOffset(c.GetProperty("votes").EnumerateArray()
                    .Select(v => new LsVote(new LsPoint(v[0].GetDouble(), v[1].GetDouble()), v[2].GetBoolean())).ToList());
                JsonElement want = c.GetProperty("result");
                Check.Same("votes settle it", want.ValueKind != JsonValueKind.Null, got != null);
                if (want.ValueKind != JsonValueKind.Null && got != null) Near("the vote", Point(want), got.Value);
            }

            foreach (JsonElement c in root.GetProperty("choose_pin").EnumerateArray())
            {
                JsonElement insertion = c.GetProperty("insertion"), dotted = c.GetProperty("has_calc_point");
                Check.Near("chosen pin", c.GetProperty("result").GetDouble(), LsPins.Choose(
                    Numbers(c.GetProperty("pins")), insertion.ValueKind == JsonValueKind.Null ? (double?)null : insertion.GetDouble(),
                    Numbers(c.GetProperty("hints")), c.GetProperty("middle").GetDouble(),
                    dotted.ValueKind == JsonValueKind.Null ? (bool?)null : dotted.GetBoolean()));
            }

            foreach (JsonElement c in root.GetProperty("viewport").EnumerateArray())
            {
                LsPoint box = Point(c.GetProperty("box_centre")), outline = Point(c.GetProperty("outline_centre")), p = Point(c.GetProperty("point"));
                double scale = c.GetProperty("scale").GetDouble();
                var turn = Enum.Parse<LsTurn>(c.GetProperty("rotation").GetString(), true);
                LsPoint spot = LsSheet.OnSheet(box, outline, scale, p, turn);
                Near("on the sheet, " + turn, Point(c.GetProperty("on_sheet")), spot);
                Near("sheet and back, " + turn, box, LsSheet.ViewportCentre(spot, outline, scale, p, turn));
            }

            foreach (JsonElement c in root.GetProperty("block_name").EnumerateArray())
                Check.Same("block '" + c[0].GetString() + "'", c[1].GetString(), LsText.BlockName(c[0].GetString()));

            // a new kind of case added to the file must not be passed over in silence
            Check.Same("every kind of case is run", "about, block_name, choose_pin, parse_scale, pins_of, plan, shared_offset, viewport",
                       string.Join(", ", root.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal)));
        }

        // ---------------------------------------------------------- the plan

        private static void Scales()
        {
            foreach (string bad in new[] { null, "1:0", "-5", "1:", "5\u00b2", "99999999999999" })
                Check.That("refuses '" + bad + "'", LsText.ParseScale(bad) == null);
            List<LsItem> items = Items(It(1, LsKind.Text, 10, 5, 14, 6, new LsPoint(10, 6)), Loose(It(2, LsKind.Component, 0, 0, 4, 4)));
            foreach (int[] s in new[] { new[] { 100, 50 }, new[] { 50, 100 }, new[] { 20, 75 } })
            {
                var plan = new LsPlan(items, s[0], s[1], true);
                foreach (LsItem i in items)
                {
                    LsPoint was = i.Anchor - plan.Fixed, now = plan.Target(i) - plan.Fixed;
                    Near("paper position " + s[0] + " to " + s[1], new LsPoint(was.X / s[0], was.Y / s[0]), new LsPoint(now.X / s[1], now.Y / s[1]));
                }
            }
            Near("the top left corner stays put", new LsPoint(0, 6), new LsPlan(items, 100, 50, true).Fixed);
            Near("an empty view", new LsPoint(0, 0), new LsPlan(new List<LsItem>(), 100, 50, false).Fixed);
        }

        private static void Leaders()
        {
            LsItem text = It(1, LsKind.Text, 10, 0, 14, 1, new LsPoint(10, 1));
            LsItem family = Loose(It(2, LsKind.Component, 0, 0, 4, 4));
            var plan = new LsPlan(Items(text, family), 100, 50, true);
            Check.Near("a leader end stays on the family edge", plan.AfterBox(family).X1, plan.LeaderPoint(text, new LsLeader(false, new LsPoint(4, 2))).X);
            LsPoint elbow = plan.LeaderPoint(text, new LsLeader(true, new LsPoint(9, 1))), to = plan.Target(text);
            Check.Near("the landing stays level with its text", to.Y, elbow.Y);
            Check.Near("the landing keeps its paper length", 1.0 / 100, (to.X - elbow.X) / 50);
            // over the family, an elbow still belongs to its text and only an end follows the family
            var over = new LsPoint(3, 1);
            Near("an elbow over a family stays with its text", plan.Scaled(over), plan.LeaderPoint(text, new LsLeader(true, over)));
            Near("an end there follows the family", over + (plan.Target(family) - family.Anchor), plan.LeaderPoint(text, new LsLeader(false, over)));
        }

        private static void RealSizeDrawing()
        {
            List<LsItem> frame = Items(It(1, LsKind.Line, 0, 0, 10, 0), It(2, LsKind.Line, 10, 0, 10, 8), It(3, LsKind.Line, 0, 8, 10, 8), It(4, LsKind.Line, 0, 0, 0, 8));
            LsItem far = It(5, LsKind.Line, 40, 0, 41, 0);
            List<LsItem> notes = new[] { 8.0, 5.0, 2.0 }.Select((y, n) => It(10 + n, LsKind.Text, 12, y - 1, 16, y, new LsPoint(12, y))).ToList();
            LsItem label = It(20, LsKind.Text, 4, 3, 6, 4, new LsPoint(4, 4));
            LsItem dim = It(21, LsKind.Dim, 0, -3, 10, -2);
            dim.Refs.Add(2);
            var plan = new LsPlan(frame.Concat(new[] { far }).Concat(notes).Concat(new[] { label, dim }).ToList(), 10, 5, false);
            Check.Same("lines that touch are one piece", 2, plan.Pieces.Count);
            Check.That("the frame is the drawing", plan.Main != null && plan.Main.Keys.Count == 4);
            LsPoint moved = plan.Target(frame[0]) - frame[0].Anchor;
            foreach (LsItem i in frame.Concat(new[] { label, dim })) Near("it moves with the drawing: " + i.Key, moved, plan.Target(i) - i.Anchor);
            foreach (LsItem n in notes) Check.Near("a note beside it keeps its gap on paper", 2.0 / 10, (plan.Target(n).X - 10 - moved.X) / 5);
            for (int n = 0; n < 2; n++)
                Check.Near("the notes keep their spacing on paper", 3.0 / 10, (plan.Target(notes[n]).Y - plan.Target(notes[n + 1]).Y) / 5);
            var gap = new LsPoint(5, 4);
            Near("a leader end in the open inside the drawing goes with it", gap + moved, plan.LeaderPoint(label, new LsLeader(false, gap)));
            // loose families stand alone, others join what they touch
            LsItem loose = Loose(It(30, LsKind.Component, 9, 1, 12, 2)), joined = It(31, LsKind.Component, 9, 1, 12, 2);
            Check.That("a legend component is never joined", !new LsPlan(frame.Append(loose).ToList(), 10, 5, false).PieceOf.ContainsKey(30));
            Check.Same("a detail item is", 5, new LsPlan(frame.Append(joined).ToList(), 10, 5, false).Main.Keys.Count);
        }

        private static void HostLengths()
        {
            LsItem wall = Loose(It(1, LsKind.Component, 0, 0, 10, 1));
            wall.Host = 10;
            LsBox after = new LsPlan(Items(wall), 100, 50, true).AfterBox(wall);
            Check.Near("a wall sample's length follows", 5, after.Width);
            Check.Near("its thickness does not", 1, after.Height);
            LsItem flat = Loose(It(2, LsKind.Component, 0, 0, 4, 2));
            flat.Flat = true;
            Check.Near("a flat family keeps its size", 4, new LsPlan(Items(flat), 100, 50, true).AfterBox(flat).Width);
            Check.Near("unless it is redrawn", 2, new LsPlan(Items(flat), 100, 50, true, true).AfterBox(flat).Width);
        }

        private static void Overlaps()
        {
            var rows = new List<LsItem>();
            for (int n = 0; n < 4; n++)
            {
                double y = -3.0 * n;
                rows.Add(Loose(It(n, LsKind.Component, 0, y - 1, 2, y + 1)));
                rows.Add(It(10 + n, LsKind.Text, 3, y - .3, 9, y + .3, new LsPoint(3, y + .3)));
            }
            Check.Same("nothing touches after a small step", 0, new LsPlan(rows, 100, 80, true).NewOverlaps().Count);
            var plan = new LsPlan(rows, 100, 25, true);
            Check.Same("a big jump is told", "0,1,2,3", string.Join(",", plan.NewOverlaps().OrderBy(k => k)));
            Check.Same("what was measured counts, not what was worked out", 0, plan.NewOverlaps(rows.Where(r => r.RealSize)
                .ToDictionary(r => r.Key, r => new LsBox(-100, -100 * r.Key, -99, -100 * r.Key + 1))).Count);
            List<LsItem> touching = Items(Loose(It(1, LsKind.Component, 0, 0, 5, 5)), It(2, LsKind.Text, 4, 1, 9, 2, new LsPoint(4, 2)));
            Check.Same("what already touched is not news", 0, new LsPlan(touching, 100, 50, true).NewOverlaps().Count);
        }

        private static void Sheets()
        {
            var zero = new LsPoint(0, 0);
            Near("a turned viewport turns", new LsPoint(0, -1), LsSheet.OnSheet(zero, zero, 1, new LsPoint(1, 0), LsTurn.Clockwise));
        }

        private static void Preview()
        {
            LsItem line = It(3, LsKind.Line, 0, -6, 20, -6);
            line.Strokes.Add(new List<LsPoint> { new LsPoint(0, -6), new LsPoint(20, -6) });
            List<LsItem> items = Items(It(1, LsKind.Text, 10, 0, 14, 1, new LsPoint(10, 1)), Loose(It(2, LsKind.Component, 0, 0, 4, 4)), line, It(4, LsKind.Dim, 0, 0, 1, 1));
            var view = new LsPreview(new LsPlan(items, 100, 50, true));
            Check.Same("a shape for each thing but a bare dimension", "Text,Family,Line", string.Join(",", view.Before.Select(s => s.Ink)));
            foreach (int n in new[] { 0, 2 })
                for (int p = 0; p < view.Before[n].Points.Count; p++) Near("text and lines print where they did", view.Before[n].Points[p], view.After[n].Points[p]);
            Check.Near("a family prints twice the size", 2 * LsPreview.BoxOf(view.Before.Skip(1).Take(1)).Width, LsPreview.BoxOf(view.After.Skip(1).Take(1)).Width);
            double s, dx, dy;
            LsPreview.Fit(view.Whole, 300, 200, out s, out dx, out dy);
            double left = dx + s * view.Whole.X0, right = dx + s * view.Whole.X1, top = dy - s * view.Whole.Y1, bottom = dy - s * view.Whole.Y0;
            Check.That("it fits the canvas", left >= 9.9 && top >= 9.9 && right <= 290.1 && bottom <= 190.1);
            Check.Near("in the middle across", 300 - right, left);
            Check.Near("and down", 200 - bottom, top);
        }

        private static void Steps()
        {
            List<LsPoint> points = new[] { 0.0, 0.1, 1.0, 1.95, 2.0 }.Select(x => new LsPoint(x, 0)).ToList();
            Near("short steps are merged, the ends kept", new List<double> { 0, 1, 2 }, LsText.LongerSteps(points, .5).Select(p => p.X).ToList());
            Check.Same("a speck is dropped", 0, LsText.LongerSteps(points, 5).Count);
            Check.Same("so is a single point", 0, LsText.LongerSteps(points.Take(1).ToList(), .5).Count);
        }

        private static void Words()
        {
            Check.Same("larger", "100 times larger", LsText.Times(100, 1));
            Check.Same("smaller", "2.5 times smaller", LsText.Times(20, 50));
            Check.Same("a third", "1.3 times larger", LsText.Times(100, 75));
            Check.Same("contents", "2 text notes, 1 family, 1 line", LsText.Contents(Items(
                It(1, LsKind.Line, 0, 0, 1, 1), It(2, LsKind.Text, 0, 0, 1, 1), It(3, LsKind.Component, 0, 0, 1, 1), It(4, LsKind.Text, 0, 0, 1, 1))));
            Check.Same("nothing", "Nothing in this view yet", LsText.Contents(Items()));
            Check.Same("several families", "3 families", LsText.Count(3, LsKind.Component));
            Check.Same("paper size", "100 x 51 mm on paper", LsText.PaperSize(new LsBox(0, 0, Ft(100), Ft(50.6))));
            Check.Same("a free name", "A", LsText.FreeName("A", new[] { "B" }));
            Check.Same("the next free name", "A (3)", LsText.FreeName("A", new[] { "A", "A (2)" }));
            Check.Same("a .DWG in capitals", "SCH_IMPORT_valves", LsText.BlockName("valves.DWG"));
            Check.That("dimensions are warned about", LsText.ResizeHint(2, true).StartsWith("2 dimensions will read a different value"));
            Check.That("one dimension", LsText.ResizeHint(1, false).StartsWith("Off because the view has 1 dimension:"));
        }

        // ---------------------------------------------------------- the symbol in each family

        /// <summary>A family type: a real-size body from its insertion point, a symbol sized on paper, and maybe a calculation dot.</summary>
        private sealed class Kind
        {
            public double Body, Paper, DotSize;
            public LsPoint Symbol;
            public LsPoint? Dot;

            public LsBox Box(LsPoint at, double scale)
            {
                Func<LsPoint, double, LsBox> spot = (p, size) =>
                    new LsBox(at.X + p.X - size * scale / 2, at.Y + p.Y - size * scale / 2, at.X + p.X + size * scale / 2, at.Y + p.Y + size * scale / 2);
                return LsBox.Union(new[]
                {
                    new LsBox(at.X, at.Y, at.X + Body, at.Y + Body), spot(Symbol, Paper), Dot == null ? null : spot(Dot.Value, DotSize),
                });
            }

            public LsPins Pins(LsPoint at)
            {
                return LsPins.Of(Box(at, LsPins.ProbeLow), Box(at, LsPins.ProbeHigh));
            }
        }

        private enum Way { TypeSwap, Geometry, TextRows }

        /// <summary>One device to each row of text, 450 mm apart; every one has to be held at its symbol. Returns the way each was found.</summary>
        private static void Devices(string name, Way way, int scale, IList<Kind> kinds, bool? told)
        {
            var rows = new List<double>();
            var families = new List<LsFamily>();
            var symbols = new List<LsPoint>();
            var at = new List<LsPoint>();
            for (int n = 0; n < kinds.Count; n++)
            {
                rows.Add(Ft(-8000.0 - 450 * n));
                at.Add(new LsPoint(Ft(-3000), rows[n]));
                symbols.Add(at[n] + kinds[n].Symbol);
                families.Add(new LsFamily
                {
                    Key = n, Middle = kinds[n].Box(at[n], scale).Centre, Pins = kinds[n].Pins(at[n]),
                    Dotted = told == null ? (bool?)null : kinds[n].Dot != null,
                });
            }
            if (way == Way.TypeSwap)
            {
                LsFamily lender = LsHold.Lender(families);
                int votes;
                Check.That(name + ": there is a type to lend", lender != null);
                if (lender == null) return;
                Kind lent = kinds[(int)lender.Key];
                LsPoint? off = LsHold.TakeSwap(families, families.ToDictionary(f => f.Key, f => lent.Pins(at[(int)f.Key])), out votes, out string _);
                Check.That(name + ": the votes settle it", off != null && votes >= 2 && families.All(f => f.Source == "type swap"));
            }
            if (way == Way.Geometry)
                for (int n = 0; n < families.Count; n++) families[n].Insertion = at[n];
            LsHold.Settle(families, rows);
            for (int n = 0; n < families.Count; n++) Near(name + ": family " + n + " is held at its symbol", symbols[n], families[n].Held, 1e-5);
        }

        /// <summary>What Revit 2024 gave for the fire alarm legend, in mm: size on paper, and the insertion point from the middle at 1:12000.</summary>
        private static void Placements()
        {
            foreach (double[] one in new[] { new[] { 7.0, 0, -22800 }, new[] { 6.954, 0, -41725 }, new[] { 3.4, 0, -20400 }, new[] { 3.893, 0, -18089 }, new[] { 5.771, -76, -28972 }, new[] { 7.542, -13550, 0 }, new[] { 6.441, 16045, -22800 } })
            {
                Func<int, LsBox> box = scale => new LsBox(-Ft(one[0]) * scale / 2, -Ft(one[0]) * scale / 2, Ft(one[0]) * scale / 2, Ft(one[0]) * scale / 2);
                var at = new LsPoint(Ft(one[1]), Ft(one[2]));
                Check.That("placed " + one[2] + ": believed at its own scale", LsPins.Within(box(12000), at, 12000));
                Check.That("placed " + one[2] + ": not against a box from 1:100", !LsPins.Within(box(100), at, 100));
            }
            // a symbol 50 up and 700 along from the insertion point, 4 on paper
            Func<int, LsBox> symbol = scale => new LsBox(Ft(700 - 2 * scale), Ft(50 - 2 * scale), Ft(700 + 2 * scale), Ft(50 + 2 * scale));
            LsPins off = LsPins.Of(symbol(LsPins.ProbeLow), symbol(LsPins.ProbeHigh));
            Near("a symbol set off from the insertion point is held itself", new LsPoint(Ft(700), Ft(50)), LsPins.OffInsertion(off, false), 1e-6);
            Near("with a calculation point the insertion point is held", new LsPoint(0, 0), LsPins.OffInsertion(off, true), 1e-6);
        }

        private static void NestedSymbols()
        {
            // symbols set off from their bodies, with nothing said about calculation points
            Kind[] kinds = new[] { new[] { 100.0, 50, 50 }, new[] { 300.0, 0, 700 }, new[] { 600.0, 300, -900 }, new[] { 450.0, -500, 200 } }
                .Select(k => new Kind { Body = Ft(k[0]), Symbol = new LsPoint(Ft(k[1]), Ft(k[2])), Paper = Ft(4) }).ToArray();
            foreach (int scale in new[] { 1, 50, 100 }) Devices("nested symbols at " + scale, Way.TextRows, scale, kinds, null);
        }

        private static void CalculationPoints()
        {
            Kind[] kinds =
            {
                new Kind { Body = Ft(100), Paper = Ft(5) },
                new Kind { Body = Ft(200), Paper = Ft(4), Dot = new LsPoint(0, Ft(-1000)), DotSize = Ft(9) },
                new Kind { Body = Ft(90), Paper = Ft(6) },
                new Kind { Body = Ft(80), Paper = Ft(6), Dot = new LsPoint(Ft(700), Ft(1300)), DotSize = Ft(3) },
                new Kind { Body = Ft(120), Paper = Ft(5), Dot = new LsPoint(Ft(-600), 0), DotSize = Ft(5) },
            };
            foreach (bool? told in new bool?[] { null, true })
            {
                foreach (int scale in new[] { 1, 100 })
                {
                    Devices("calculation points by type swap at " + scale + ", told " + told, Way.TypeSwap, scale, kinds, told);
                    // 875 mm where the original bench has 900: that is two rows exactly, so by text rows only rounding would pick the pin
                    Kind equal = new Kind { Body = Ft(120), Paper = Ft(5), Dot = new LsPoint(0, Ft(-875)), DotSize = Ft(5) };
                    Kind[] some = { kinds[0], kinds[2], equal, kinds[0], kinds[2], equal };
                    Devices("calculation points by geometry at " + scale + ", told " + told, Way.Geometry, scale, some, told);
                    Devices("calculation points by text rows at " + scale + ", told " + told, Way.TextRows, scale, some, told);
                }
            }
        }

        /// <summary>
        /// The legend that was sent in: every family has a calculation point, drawn bigger than its symbol. On the detectors it
        /// sits on the insertion point; on the rest it is 8 to 168 mm away.
        /// </summary>
        private static void FireAlarmLegend()
        {
            List<Kind> kinds = Enumerable.Range(0, 6).Select(n => new Kind { Body = Ft(127), Paper = Ft(5), Dot = new LsPoint(0, 0), DotSize = Ft(7.5) }).ToList();
            foreach (double[] k in new[] { new[] { 125.0, 8 }, new[] { 250.0, 18 }, new[] { 188.0, 37 }, new[] { 400.0, 168 }, new[] { 415.0, 110 } })
                kinds.Add(new Kind { Body = Ft(k[0]), Paper = Ft(4), Dot = new LsPoint(0, Ft(k[1])), DotSize = Ft(7) });
            Devices("fire alarm legend", Way.TypeSwap, 100, kinds, true);
            // whichever type is lent, a family with its dot set off included
            kinds.Reverse();
            Devices("fire alarm legend, lent a type with its dot set off", Way.TypeSwap, 100, kinds, true);
        }

        // ---------------------------------------------------------- helpers

        private static double Ft(double mm) { return mm / LsPlan.Mm; }

        private static LsItem It(long key, LsKind kind, double x0, double y0, double x1, double y1, LsPoint? anchor = null)
        {
            return new LsItem(key, kind, new LsBox(x0, y0, x1, y1), anchor);
        }

        private static LsItem Loose(LsItem item)
        {
            item.Loose = true;
            return item;
        }

        private static List<LsItem> Items(params LsItem[] items) { return items.ToList(); }

        private static LsPoint Point(JsonElement e) { return new LsPoint(e[0].GetDouble(), e[1].GetDouble()); }

        private static LsBox Box(JsonElement e) { return new LsBox(e[0].GetDouble(), e[1].GetDouble(), e[2].GetDouble(), e[3].GetDouble()); }

        private static LsLeader Leader(JsonElement e) { return new LsLeader(e.GetProperty("part").GetString() == "elbow", Point(e.GetProperty("from"))); }

        private static List<double> Numbers(JsonElement e) { return e.EnumerateArray().Select(n => n.GetDouble()).ToList(); }

        private static void Near(string what, LsPoint expected, LsPoint actual, double tolerance = 1e-6)
        {
            Check.Near(what + ", across", expected.X, actual.X, tolerance);
            Check.Near(what + ", up", expected.Y, actual.Y, tolerance);
        }

        private static void Near(string what, IList<double> expected, IList<double> actual)
        {
            Check.Same(what + ", how many", expected.Count, actual.Count);
            for (int n = 0; n < Math.Min(expected.Count, actual.Count); n++) Check.Near(what, expected[n], actual[n]);
        }
    }
}
