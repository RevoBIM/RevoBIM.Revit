using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RevoBIM.Tools.IfcToRevit;

namespace RevoBIM.IfcConverter
{
    /// <summary>
    /// No arguments: the window. --selftest [report]: the app's own checks, with this exe standing in for Revit; exit code 0 = passed.
    /// --snapshot png [light|dark] [categories|words|prompt|finished|inspect]: a picture of a window with sample rows. --look ifc [out.txt]: what Inspect and match makes of a file. --view ifc png [light] [matched] [script.js...]: a picture of the 3D viewer after each script, and what the scripts came to in png.txt. --review rvt|sample png [light] [script.js...]: the same of the 3D review; sample is a made-up model. --fakerevit is the stand-in, started by the selftest only.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--fakerevit") return FakeRevit();
            if (args.Length > 0 && args[0] == "--selftest") return SelfTest(args.Length > 1 ? args[1] : "");
            if (args.Length > 1 && args[0] == "--snapshot") return Snapshot(args[1], args.Skip(2).ToArray());
            if (args.Length > 2 && args[0] == "--look") return Look(args[1], args[2]);
            if (args.Length > 2 && args[0] == "--view") return View(args[1], args[2], args.Skip(3).ToArray());
            if (args.Length > 2 && args[0] == "--review") return Review(args[1], args[2], args.Skip(3).ToArray());
            var window = new MainWindow();
            window.Loaded += (s, e) => window.AddFiles(args.Where(File.Exists));
            new Application().Run(window);
            return 0;
        }

        // What the add-in's worker does, as far as the app can see. The file's name says what is to happen to it.
        private static int FakeRevit()
        {
            string folder = Environment.GetEnvironmentVariable(I2rJob.EnvironmentName) ?? "";
            if (folder.Length == 0) return 1;
            I2rJob job = I2rJob.Read(folder);
            if (job.Items.Any(item => item.Source.Contains("neverstarts"))) return 3;
            if (job.Items.Any(item => item.Source.Contains("hangs"))) Thread.Sleep(60000);
            var status = new I2rStatus();
            while (job.Next(status))
            {
                int index = status.Item;
                string name = job.Items[index].Source;
                if (job.Items[index].Target.Length == 0)
                {
                    status.Stage = "Reading the elements";
                    status.Phase = I2rStatus.Reviewing;
                    status.Total = 4;
                    for (status.Seen = 1; status.Seen <= 4; status.Seen++) { status.Write(job); Thread.Sleep(120); }
                    MakeScene(job.Items[index].Scene, name, 40);
                    status.Outcomes[index] = new I2rOutcome { Ok = true, Message = "read" };
                    status.Write(job);
                    continue;
                }
                status.Stage = "Importing";
                status.Detail = "Processing 1 of 2";
                status.Phase = I2rStatus.Geometry;
                status.Seen = status.Made = 0;
                status.Total = 200;
                status.Write(job);
                job.Log("process " + Process.GetCurrentProcess().Id + " on " + name + ", priority " + Process.GetCurrentProcess().PriorityClass);
                Thread.Sleep(name.Contains("slow") ? 60000 : 250);
                if (name.Contains("crash")) return 5;
                foreach (string phase in new[] { I2rStatus.Reading, I2rStatus.Creating })
                    for (int step = 1; step <= 4; step++)
                    {
                        status.Phase = phase;
                        if (phase == I2rStatus.Reading) status.Seen = step * 50; else status.Made = step * 50;
                        status.Write(job);
                        Thread.Sleep(120);
                    }
                foreach (string phase in new[] { I2rStatus.Finishing, I2rStatus.Sorting, I2rStatus.Saving, I2rStatus.Reviewing })
                {
                    status.Phase = phase;
                    status.Write(job);
                    Thread.Sleep(120);
                }
                bool ok = !name.Contains("bad");
                status.Outcomes[index] = new I2rOutcome { Ok = ok, Message = ok ? "fine" : "two\nlines \\ and = a sign", Report = "r" + index };
                status.Write(job);
                if (!ok) break;
            }
            status.State = I2rStatus.Done;
            status.Write(job);
            return 0;
        }

        private static int SelfTest(string report)
        {
            Settings.Keep = false;
            var text = new StringBuilder();
            int failed = 0;
            void Check(string what, bool ok)
            {
                text.AppendLine((ok ? "PASS " : "FAIL ") + what);
                if (!ok) failed++;
            }
            Batch Make(params string[] names)
            {
                return new Batch(names.Select(name => new BatchRow { Source = @"C:\a=b\" + name + ".ifc", Target = @"C:\out\new\" + name + ".rvt" }).ToList(),
                                 typeof(Program).Assembly.Location, "--fakerevit", false, true) { PollMilliseconds = 50 };
            }
            string States(Batch batch) { return string.Join(",", batch.Rows.Select(row => row.State)); }

            Batch one = Make("good1", "bad", "crash", "good2");
            double bar = 0, whole = 0;
            bool backwards = false, counted = false, timed = false;
            one.Changed = () =>
            {
                BatchRow row = one.Rows[0];
                if (row.Progress < bar || one.Progress < whole) backwards = true;
                bar = row.Progress;
                whole = one.Progress;
                if (row.State == RowState.Running && row.Made > 0 && row.Made < 200 && row.Elements == 200) counted = true;
                if (row.State == RowState.Running && row.Left > 0 && one.Left > row.Left) timed = true;
            };
            one.Run();
            Check("elements are counted as they convert", counted);
            Check("time left for the file, and more for the batch", timed);
            Check("the bars never go back, and end full", !backwards && bar == 1 && whole == 1);
            Check("one folder is offered for the models that were saved", MainWindow.Folders(one.Rows).SequenceEqual(new[] { @"C:\out\new" }));
            Check("a converted file has nothing to go", one.Rows[0].Made == 200 && one.Rows[0].Elements == 200);
            Check("Revit is started at high priority", File.ReadAllText(Batch.LogPath()).Contains("priority High"));
            Check("a bad file and a crash cost only themselves: " + States(one), States(one) == "Done,Failed,Failed,Done");
            Check("a message survives its line break, backslash and equals sign", one.Rows[1].Text == "two\nlines \\ and = a sign");
            Check("a crash says what Revit was doing: " + one.Rows[2].Text, one.Rows[2].Text.Contains("Processing 1 of 2"));
            Check("the report's path comes back", one.Rows[0].Report == "r0");
            Check("finished: " + one.Headline, !one.Running && one.Headline == "2 of 4 converted.");

            Batch two = Make("neverstarts", "good");
            two.Run();
            Check("a Revit that never gets going fails the files once, with no endless restarting: " + States(two), States(two) == "Failed,Failed");

            Batch three = Make("hangs");
            three.StartLimit = TimeSpan.FromSeconds(2);
            three.Run();
            Check("a Revit stuck at its start is given up on: " + three.Rows[0].Text, three.Rows[0].State == RowState.Failed && three.Rows[0].Text.Contains("get going"));

            Batch four = Make("slow", "good");
            four.Start();
            for (int wait = 0; wait < 200 && four.Rows[0].State != RowState.Running; wait++) Thread.Sleep(50);
            four.Stop();
            for (int wait = 0; wait < 200 && four.Running; wait++) Thread.Sleep(50);
            Check("Stop stops everything left: " + States(four), !four.Running && States(four) == "Stopped,Stopped");
            Check("no stand-in left running", Process.GetProcessesByName("RevoBIM.IfcConverter").Count(one => one.MainModule.FileName == Process.GetCurrentProcess().MainModule.FileName) == 1); // the installed one may be open

            Queue(Check, Make);
            Order(Check);
            Estimates(Check);
            Categories(Check);
            Inspecting(Check);
            Reviewing(Check);

            List<RevitInstall> revits = RevitInstall.Find();
            text.AppendLine("Revit found: " + (revits.Count == 0 ? "none" : string.Join("; ", revits.Select(r => r + " " + r.Exe))));
            text.AppendLine(failed == 0 ? "ALL PASSED" : failed + " FAILED");
            if (report.Length > 0) File.WriteAllText(report, text.ToString());
            return failed == 0 ? 0 : 1;
        }

        private static void Queue(Action<string, bool> check, Func<string[], Batch> make)
        {
            Batch batch = make(new[] { "first", "second", "third", "fourth" });
            List<BatchRow> rows = batch.Rows;
            BatchRow extra = make(new[] { "extra" }).Rows[0];
            var order = new List<string>();
            batch.Changed = () =>
            {
                BatchRow now = batch.Rows.FirstOrDefault(row => row.State == RowState.Running);
                string name = now == null ? "" : Path.GetFileNameWithoutExtension(now.Source);
                if (name.Length > 0 && !order.Contains(name)) order.Add(name);
            };
            batch.Start();
            for (int wait = 0; wait < 200 && rows[0].State != RowState.Running; wait++) Thread.Sleep(20);
            // Fourth before second, third gone, one more in between; and the first left out, though it has begun.
            BatchRow begun = batch.Rearrange(new List<BatchRow> { rows[3], extra, rows[1] }, out bool taken);
            for (int wait = 0; wait < 400 && batch.Running; wait++) Thread.Sleep(50);
            check("files added, removed and re-ordered while converting: " + string.Join(",", order), taken && string.Join(",", order) == "first,fourth,extra,second");
            check("a file already begun cannot be taken out", begun == rows[0] && rows[0].State == RowState.Done);
            check("a removed file is left alone: " + batch.Headline, rows[2].State == RowState.Waiting && batch.Headline == "4 of 4 converted.");
            batch.Rearrange(new List<BatchRow> { rows[2] }, out taken);
            check("a file added once the batch has ended is not taken as queued", !taken);

            Batch again = make(new[] { "bad", "one", "two" });
            List<BatchRow> three = again.Rows;
            again.Start();
            for (int wait = 0; wait < 200 && three[0].State != RowState.Running; wait++) Thread.Sleep(20);
            again.Rearrange(new List<BatchRow> { three[2], three[1] }, out taken);
            var finished = new List<BatchRow>();
            again.Changed = () => finished.AddRange(three.Where(row => row.State == RowState.Done && !finished.Contains(row)));
            for (int wait = 0; wait < 400 && again.Running; wait++) Thread.Sleep(50);
            check("the new order holds in the next Revit, after a failure", finished.SequenceEqual(new[] { three[2], three[1] }) && three[0].State == RowState.Failed);
        }

        private static void Order(Action<string, bool> check)
        {
            var window = new MainWindow();
            check("moving and removing rows: " + window.TryOrder(), window.TryOrder() == "d,b,c / d,c");
        }

        private static void Estimates(Action<string, bool> check)
        {
            // 100 s of reading and making 10000 elements at a steady speed, unlike the plan for it.
            var estimate = new Estimate(100);
            estimate.Left(I2rStatus.Geometry, 0, 0, 10000, 20);
            double half = 0;
            for (int step = 1; step <= 50; step++) half = estimate.Left(I2rStatus.Creating, 10000, step * 100, 10000, 4);
            double after = new Estimate(100).Left(I2rStatus.Finishing, 0, 0, 10000, 0);
            check("half way, with 200 s gone, 200 s more are expected: " + half.ToString("0"), Math.Abs(half - 200 - after) < 5);
            var late = new Estimate(100);
            double first = late.Left(I2rStatus.Geometry, 0, 0, 10000, 1), last = 0;
            for (int step = 0; step < 100; step++) last = late.Left(I2rStatus.Geometry, 0, 0, 10000, 10);
            check("a phase that overruns never gives less than nothing: " + last.ToString("0"), last > 0 && last < first);

            foreach (string phase in new[] { I2rStatus.Finishing, I2rStatus.Creating, I2rStatus.Finishing, I2rStatus.Sorting, I2rStatus.Saving, I2rStatus.Reviewing }) estimate.Left(phase, 0, 0, 10000, 30);
            double plan = new Estimate(100).Whole(10000);
            estimate.Learn(10000);
            check("the next file is judged by the last: " + plan.ToString("0") + " s before, " + new Estimate(100).Whole(10000).ToString("0") + " s now", Math.Abs(new Estimate(100).Whole(10000) - 400) < 12);
        }

        private static void Categories(Action<string, bool> check)
        {
            string folder = Path.Combine(Path.GetTempPath(), "revobim_i2r_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
            try
            {
                string ifc = Path.Combine(folder, "a.ifc"), rules = Path.Combine(folder, "rules.txt");
                File.WriteAllLines(ifc, new[] { "ISO-10303-21;", "#1= IFCSLAB('x');", "#2=IFCSLAB('y');", "#3=IFCSLABTYPE('z');", "#4= IFCPIPESEGMENT ('p');", "#5=IFCCARTESIANPOINT((0.,0.));" });
                Dictionary<string, int> found = I2rMap.Scan(ifc);
                check("elements in a file are counted by class", found.Count == 2 && found["IfcSlab"] == 2 && found["IfcPipeSegment"] == 1);
                check("every class has one category that is on the list", I2rMap.ByClass.Values.All(value => I2rMap.Categories.Any(c => c.Value == value)));

                File.WriteAllLines(rules, new[] { "# mine", "fire damper | Duct Accessories", "system: chilled water | OST_PipeCurves", "class: IfcSlab, IfcOdd | Ceilings", "nonsense" });
                var window = new CategoriesWindow(rules, found);
                check("the user's file comes back as it was: " + string.Join("; ", window.Rules()),
                      string.Join("; ", window.Rules()) == "name: fire damper | OST_DuctAccessory; system: chilled water | OST_PipeCurves; class: IfcOdd, IfcSlab | OST_Ceilings");
                check("a category can be found by what people call it, and one not listed is kept", I2rMap.Offered(folder).Any(c => c.Key == "Structural Beams (Structural Framing)") && I2rMap.Label("OST_StructuralFraming") == "Structural Framing" &&
                      I2rMap.Offered(folder).Any(c => c.Key == "Structural Trusses") && I2rMap.Offered(folder).Select(c => c.Key).Distinct().Count() == I2rMap.Offered(folder).Count);
                File.WriteAllLines(I2rMap.AcceptedFile(folder, "2024"), new[] { "Walls=OST_Walls", "Signage=OST_Signage", "Odd Things=OST_OddThings" });
                List<string> offered = I2rMap.Offered(folder).Select(c => c.Key).ToList();
                check("what a Revit says it takes is what is offered", offered.Contains("Odd Things") && offered.Contains("Signage") && !offered.Contains("Structural Trusses") && offered.Count(name => name == "Walls") == 1 && I2rMap.Label("OST_OddThings") == "Odd Things");
                I2rMap.Offered(Path.Combine(folder, "none"));
                window.Choose("IfcSlab", "");
                window.Choose("IfcBeam", "OST_Columns");
                I2rMap.Save(rules, window.Rules());
                var problems = new List<string>();
                string saved = string.Join("; ", I2rMap.Load(rules, problems));
                check("a change is saved and read back: " + saved, problems.Count == 0 &&
                      saved == "name: fire damper | OST_DuctAccessory; system: chilled water | OST_PipeCurves; class: IfcOdd | OST_Ceilings; class: IfcBeam | OST_Columns");
                check("a line that could not be read is kept as a note", File.ReadAllText(rules).Contains("# not read: nonsense"));
            }
            finally { Directory.Delete(folder, true); }
        }

        // Two buildings, each with headings of no use as a class, and a property only some have. The wall's record is over two lines.
        private static readonly string[] SampleIfc =
        {
            "ISO-10303-21;", "#1=IFCPROJECT('0000000000000000000001',#9,'P',$,$,$,$,(#8),#7);", "#2=IFCSITE('0000000000000000000002',#9,'Site',$,$,#6,$,$,.ELEMENT.,$,$,$,$,$);",
            "#10=IFCBUILDINGELEMENTPROXY('0000000000000000000010',#9,'UBA_Structure for switchgear building',$,$,#6,$,$,$);",
            "#11=IFCBUILDINGELEMENTPROXY('0000000000000000000011',#9,'SF_Structural Walls',$,$,#6,$,$,$);",
            "#12=IFCBUILDINGELEMENTPROXY('0000000000000000000012',#9,'SM_Joints, and the rest',$,$,#6,$,$,$);",
            "#20=IFCSLAB('0000000000000000000020',#9,'B0 ''SF001'' NL01 Pour Lifts',$,$,", "#6,#5,$,.NOTDEFINED.);",
            "#21=IFCBUILDINGELEMENTPROXY('0000000000000000000021',#9,'Z\\X2\\00E9\\X0\\ro\\X\\B0 \\S\\i',$,$,#6,#5,$,$);", "#22=IFCSLAB('0000000000000000000022',#9,'Deck',$,$,#6,#5,$,$);",
            "#23=IFCOPENINGELEMENT('0000000000000000000023',#9,'Hole',$,$,#6,#5,$);",
            "#30=IFCRELAGGREGATES('0000000000000000000030',#9,$,$,#1,(#2));", "#31=IFCRELCONTAINEDINSPATIALSTRUCTURE('0000000000000000000031',#9,$,$,(#10,#22),#2);",
            "#32=IFCRELAGGREGATES('0000000000000000000032',#9,$,$,#10,(#11,#12));", "#33=IFCRELAGGREGATES('0000000000000000000033',#9,$,$,#11,(#20));",
            "#34=IFCRELAGGREGATES('0000000000000000000034',#9,$,$,#12,(#21));",
            "#40=IFCPROPERTYSINGLEVALUE('CM_Class',$,IFCLABEL('SLAB, (thick) | deep'),$);", "#41=IFCPROPERTYSINGLEVALUE('CM_Class',$,IFCLABEL('JOINT'),$);",
            "#42=IFCPROPERTYSINGLEVALUE('Length',$,IFCLENGTHMEASURE(2.5),$);",
            "#43=IFCPROPERTYSET('0000000000000000000043',#9,'CM',$,(#40,#42));", "#44=IFCPROPERTYSET('0000000000000000000044',#9,'CM',$,(#41));",
            "#45=IFCRELDEFINESBYPROPERTIES('0000000000000000000045',#9,$,$,(#22),#43);", "#46=IFCSLABTYPE('0000000000000000000046',#9,'Type J',$,$,(#44),$,$,$,.FLOOR.);",
            "#47=IFCRELDEFINESBYTYPE('0000000000000000000047',#9,$,$,(#21),#46);", "#48=IFCMATERIAL('Concrete');", "#49=IFCMATERIALLAYER(#48,0.2,$);", "#50=IFCMATERIALLAYERSET((#49),$);",
            "#51=IFCRELASSOCIATESMATERIAL('0000000000000000000051',#9,$,$,(#20),#50);",
        };

        private static void Inspecting(Action<string, bool> check)
        {
            string folder = Path.Combine(Path.GetTempPath(), "revobim_i2r_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
            try
            {
                string ifc = Path.Combine(folder, "a.ifc"), rules = Path.Combine(folder, "rules.txt");
                File.WriteAllLines(ifc, SampleIfc);
                I2rModel model = I2rModel.Read(ifc);
                I2rElement wall = model.ByGuid["0000000000000000000020"], joint = model.ByGuid["0000000000000000000021"], deck = model.ByGuid["0000000000000000000022"];
                check("only things with a shape are offered, and no openings: " + model.Elements.Count, model.Elements.Count == 3);
                check("a record over two lines, with quotes in its name: " + wall.Name, wall.Name == "B0 'SF001' NL01 Pour Lifts");
                check("the file's own letters are read: " + joint.Name, joint.Name == "Z\u00e9ro\u00b0 \u00e9");
                check("the tree: " + string.Join(" < ", wall.Tree()), string.Join(" < ", wall.Tree()) == "SF_Structural Walls < UBA_Structure for switchgear building < Site");
                check("properties of the element, of its type, and material", deck.Value("CM_Class") == "SLAB, (thick) | deep" && joint.Value("cm_class") == "JOINT" && joint.TypeName == "Type J" && wall.Material == "Concrete" && deck.Value("Length") == "");
                check("suggestions: one meaning is offered, two are not", I2rSuggest.For("SF_Structural Walls") == "OST_Walls" && I2rSuggest.For("SH_Structural Pilling") == "OST_StructuralFoundation" &&
                      I2rSuggest.For("Frame (beams, columns and slabs)") == "" && I2rSuggest.For("UBA_Structure for switchgear building") == "" && I2rSuggest.For("Curtain Wall Mullions") == "OST_CurtainWallMullions" &&
                      I2rSuggest.For("INTERNAL WALL") == "OST_Walls" && I2rSuggest.For("Pipe Fittings") == "OST_PipeFitting" && I2rSuggest.For("Columns") == "OST_Columns");

                File.WriteAllLines(rules, new[] { "name: deck | Roofs", "class: IfcWall | OST_Walls" });
                var window = new InspectWindow(rules, new[] { ifc }, null);
                window.LoadNow(ifc);
                window.Pretend("Tree level 3", "SF_Structural Walls", "Walls");
                window.Pretend("CM_Class", "SLAB, (thick) | deep", "Floors");
                window.Pretend("CM_Class", "JOINT", "Generic Models");
                window.Pretend("Tree level 3", "SM_Joints, and the rest", "Structural Connections");
                check("matches show at once: " + window.Grouped, window.Grouped == "Tree level 3: SF_Structural Walls 1 Walls, SM_Joints, and the rest 1 Structural Connections, (nothing given) 1 Floors");
                I2rMap.Save(rules, window.Rules());
                var problems = new List<string>();
                List<I2rRuleLine> saved = I2rMap.Load(rules, problems);
                check("matches are saved ahead of the other rules, and read back: " + string.Join("; ", saved), problems.Count == 0 && saved.Count == 6 && saved[4].ToString() == "name: deck | Roofs");
                check("the categories window leaves them alone", string.Join(";", new CategoriesWindow(rules, new Dictionary<string, int>()).Rules().Take(4)) == string.Join(";", saved.Take(4)));

                // As the add-in does it.
                var engine = new I2rRules();
                engine.Read(File.ReadAllLines(rules));
                string Goes(I2rElement element) { return engine.Decide(new I2rFacts { Class = element.Class, Name = element.Name, Element = element }, true).Target; }
                check("the converter goes by the same: " + Goes(wall) + ", " + Goes(joint) + ", " + Goes(deck), engine.Problems.Count == 0 && Goes(wall) == "OST_Walls" && Goes(joint) == "OST_StructConnections" && Goes(deck) == "OST_Floors");
                string Auto(string ifcClass, string name, string heading = "", bool shape = true)
                {
                    var above = new I2rElement { Class = "IfcBuildingElementProxy", Name = heading };
                    return new I2rRules().Decide(new I2rFacts { Class = ifcClass, Name = name, Element = new I2rElement { Class = ifcClass, Name = name, Shape = shape, Above = above } }, true).Target;
                }
                check("bolts, plates and fixings find a place", Auto("IfcMechanicalFastener", "Bolt assembly") == "OST_StructConnections" && Auto("IfcPlate", "PR12(?)", "SL_Structural Assemblies") == "OST_StructConnections" &&
                      Auto("IfcPlate", "DRAAGSTAAF", "MB_Grating") == "OST_Floors" && Auto("IfcPlate", "H12", "ST_Stair Steel") == "OST_Stairs" && Auto("IfcPlate", "PANEL_COLT", "KB_Curtain Mesh Panels") == "OST_CurtainWallPanels");
                check("an assembly with a shape is a thing, one without is not", Auto("IfcElementAssembly", "LIFTING SOCKET") == "OST_StructConnections" && Auto("IfcElementAssembly", "WAVED END ANCHOR") == "OST_StructConnections" && Auto("IfcElementAssembly", "BEAM", "", false) == "");
                check("the tree settles what the name does not, but a building's name never does", Auto("IfcBuildingElementProxy", "NK01 Pours", "SG_Structural Foundations") == "OST_StructuralFoundation" && Auto("IfcBuildingElementProxy", "X1", "UXY_Access ramp") == "");
                check("ducts and valves still go by their names", Auto("IfcBuildingElementProxy", "Fire Damper") == "OST_DuctAccessory" && Auto("IfcVoidingFeature", "COLUMN") == "");
                check("a heading is never moved by the words in it", Goes(model.ByGuid["0000000000000000000010"]) == "");
                check("search looks in names, tree, properties and categories: " + window.Filter("sf001 walls") + " / " + window.Filter("joint") + " / " + window.Filter("\"(thick) | deep\"") + " / " + window.Filter("nowhere"),
                      window.Filter("sf001 walls") == "SF_Structural Walls 1" && window.Filter("JOINT") == "SM_Joints, and the rest 1" && window.Filter("\"(thick) | deep\"") == "(nothing given) 1" && window.Filter("nowhere") == "");
                check("columns filter together", window.Filter("", "IfcSlab") == "SF_Structural Walls 1, (nothing given) 1" && window.Filter("", "IfcSlab", "Walls") == "SF_Structural Walls 1" && window.Filter("", null, null, "joints") == "SM_Joints, and the rest 1");
                window.Filter("");
                window.ClickSort("group");
                check("save waits until every model has been looked at", window.CanSave && !new InspectWindow(rules, new[] { ifc, ifc + "2" }, null).CanSave);
                window.Pretend("Tree level 3", "SF_Structural Walls", "Not matched");
                check("a match can be taken away", window.Rules().Count == 5);

                // Two under one heading: one that its name places, one that nothing does.
                string mixed = Path.Combine(folder, "b.ifc"), none = Path.Combine(folder, "none.txt");
                File.WriteAllLines(mixed, new[] { "ISO-10303-21;", "#10=IFCBUILDINGELEMENTPROXY('0000000000000000000010',#9,'XX_KKS Missing',$,$,#6,$,$,$);",
                    "#20=IFCBUILDINGELEMENTPROXY('0000000000000000000020',#9,'Fire Damper',$,$,#6,#5,$,$);", "#21=IFCBUILDINGELEMENTPROXY('0000000000000000000021',#9,'X1',$,$,#6,#5,$,$);",
                    "#30=IFCRELAGGREGATES('0000000000000000000030',#9,$,$,#10,(#20,#21));",
                    "#11=IFCBUILDINGELEMENTPROXY('0000000000000000000011',#9,'SF_Structural Walls',$,$,#6,$,$,$);", "#22=IFCWALL('0000000000000000000022',#9,'W1',$,$,#6,#5,$);",
                    "#31=IFCRELAGGREGATES('0000000000000000000031',#9,$,$,#11,(#22));" });
                window = new InspectWindow(none, new[] { mixed }, null);
                window.LoadNow(mixed);
                string Kept() { return string.Join("; ", window.Rules()); }
                window.OnlyLost(true);
                check("only the not matched are shown: " + window.Grouped, window.Grouped == "Tree level 1: XX_KKS Missing 1 Generic Models");
                window.Pretend("Tree level 1", "XX_KKS Missing", "Ramps");
                check("their category is for them alone: " + Kept(), Kept() == "rest: (tree) = XX_KKS Missing | OST_Ramps");
                window.OnlyLost(false);
                check("the others of the group stay where they were: " + window.Grouped + " / " + window.Summary, window.Summary.StartsWith("3 elements: 1 by your matches, 2 placed for you, 0 in"));
                I2rMap.Save(none, window.Rules());
                engine = new I2rRules();
                engine.Read(File.ReadAllLines(none));
                model = I2rModel.Read(mixed);
                check("the converter does the same", engine.Problems.Count == 0 && engine.MineCount == 1 && Goes(model.ByGuid["0000000000000000000020"]) == "OST_DuctAccessory" && Goes(model.ByGuid["0000000000000000000021"]) == "OST_Ramps");
                check("the categories window keeps it", string.Join("; ", new CategoriesWindow(none, new Dictionary<string, int>()).Rules()) == Kept());
                window.Pretend("Tree level 1", "XX_KKS Missing", "Walls");
                check("a category for the whole group takes its place: " + Kept(), Kept() == "exact: (tree) = XX_KKS Missing | OST_Walls");
                window.Pretend("Tree level 1", "XX_KKS Missing", "Automatic");
                check("and back to automatic", window.Rules().Count == 0 && window.Summary.Contains("1 in Generic Models"));
                window.Pretend("IFC class", "IfcBuildingElementProxy", "Walls");
                check("a whole IFC class can be matched: " + Kept(), Kept() == "exact: (class) = IfcBuildingElementProxy | OST_Walls" && window.Summary.Contains("2 by your matches"));
            }
            finally { Directory.Delete(folder, true); }
        }

        private static readonly string[] SampleCategories = { "Walls", "Floors", "Structural Foundations", "Structural Columns", "Pipes", "Generic Models" };

        /// <summary>A made-up model: rows of boxes and round columns, a category to each row.</summary>
        private static void MakeScene(string path, string model, int count)
        {
            using (var writer = new I2rSceneWriter(path))
            {
                for (int index = 0; index < count; index++)
                {
                    int kind = index % SampleCategories.Length, along = index / SampleCategories.Length;
                    writer.Begin(new I2rPart { Id = (1000 + index).ToString(), Category = SampleCategories[kind], Family = "Family", Type = "T" + along % 3, Name = "One\t" + index, Class = "IfcWall", Level = kind < 3 ? "Level 1" : "" });
                    double x = 5000000 + along % 40 * 10, y = 300 + kind * 12 + along / 40 * 80, high = 4 + kind * 2;
                    if (kind == 3 || kind == 4)
                    {
                        var round = new List<double>();
                        var sides = new List<int>();
                        for (int step = 0; step < 24; step++)
                        {
                            double turn = step * Math.PI / 12;
                            round.AddRange(new[] { x + 2 * Math.Cos(turn), y + 2 * Math.Sin(turn), 0, x + 2 * Math.Cos(turn), y + 2 * Math.Sin(turn), high });
                            int a = step * 2, b = (step + 1) % 24 * 2;
                            sides.AddRange(new[] { a, b, b + 1, a, b + 1, a + 1 });
                        }
                        writer.Shape(round.ToArray(), sides.ToArray(), 0x3060C0);
                    }
                    else if (index != 7) // one with nothing to draw
                    {
                        var box = new double[24];
                        for (int corner = 0; corner < 8; corner++)
                        {
                            box[corner * 3] = x + ((corner & 1) > 0 ? 8 : 0);
                            box[corner * 3 + 1] = y + ((corner & 2) > 0 ? 3 : 0);
                            box[corner * 3 + 2] = (corner & 4) > 0 ? high : 0;
                        }
                        writer.Shape(box, new[] { 0, 1, 3, 0, 3, 2, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 3, 7, 1, 7, 5 }, 0xC09040);
                    }
                    writer.End();
                }
                writer.Finish(model, "2024");
            }
        }

        private static void Reviewing(Action<string, bool> check)
        {
            string folder = Path.Combine(Path.GetTempPath(), "revobim_i2r_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(folder);
            try
            {
                string rvt = Path.Combine(folder, "a.rvt"), path = Scenes.For(rvt);
                File.WriteAllText(rvt, "a model");
                check("a model not read yet has nothing to review", Scenes.Find(rvt, true, out bool touched) == null);
                var batch = new Batch(new List<BatchRow> { new BatchRow { Source = rvt, Scene = path } }, typeof(Program).Assembly.Location, "--fakerevit", false, false) { PollMilliseconds = 50 };
                string log = File.ReadAllText(Batch.LogPath());
                batch.Run();
                check("Revit is sent to read an RVT: " + batch.Rows[0].State + ", " + batch.Rows[0].Text, batch.Rows[0].State == RowState.Done && batch.Rows[0].Progress == 1);
                check("which leaves the last conversion's log in place", File.ReadAllText(Batch.LogPath()).StartsWith(log));
                I2rScene scene = Scenes.Find(rvt, true, out touched);
                check("what it read comes back, with what has no shape counted apart", scene != null && !touched && scene.Parts.Count == 39 && scene.Shapeless == 1 && scene.Parts[0].Name == "One 0" && scene.Parts[0].Level == "Level 1" && scene.Revit == "2024");
                using (var file = new BinaryReader(File.OpenRead(path)))
                {
                    file.ReadBytes(12);
                    int corners = file.ReadInt32(), used = file.ReadInt32();
                    // Boxes have sharp edges, so three copies of each corner; a round side is smooth, so one.
                    check("corners are shared only where the shape is smooth: " + corners, corners == 26 * 24 + 13 * 48 && used == 26 * 36 + 13 * 144);
                    float[] box = Enumerable.Range(0, 6).Select(_ => file.ReadSingle()).ToArray();
                    check("far from nought nothing is lost, in metres with Y up: " + string.Join(" ", box.Select(one => one.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture))),
                          Math.Abs(box[3] - box[0] - 70 * 0.3048) < 0.01 && Math.Abs(box[4] - 14 * 0.3048) < 0.001 && box[1] == 0 && box[5] <= 0.001);
                    file.BaseStream.Seek(corners * 20 + used * 4, SeekOrigin.Current);
                    check("the file ends where it should", file.ReadInt32() == 0 && file.ReadInt32() == 39 && file.ReadInt32() == (used / 3) && file.BaseStream.Length - file.BaseStream.Position == 39 * 28);
                }
                List<Dictionary<string, object>> rows = ReviewWindow.Rows(scene, 0);
                check("its categories are listed, the biggest first: " + string.Join(", ", rows.Select(row => row["title"] + " " + row["count"])), rows.Count == 6 && (int)rows[0]["count"] == 7 && rows.Sum(row => (int)row["count"]) == 39);
                check("Generic Models are marked, and nothing else is", rows.All(row => (int)row["lost"] == ((string)row["title"] == "Generic Models" ? (int)row["count"] : 0)));
                check("and by type and level", ReviewWindow.Rows(scene, 1).Any(row => (string)row["title"] == "Walls: Family - T0") && ReviewWindow.Rows(scene, 3).Any(row => (string)row["title"] == "(no level)"));
                File.SetLastWriteTimeUtc(rvt, DateTime.UtcNow.AddDays(1));
                check("a new date alone is only remarked on", Scenes.Find(rvt, false, out touched) != null && touched);
                File.AppendAllText(rvt, "!");
                check("a model saved again has to be read again", Scenes.Find(rvt, true, out touched) == null);
                File.WriteAllBytes(rvt, new byte[(1 << 22) - 5].Concat(Encoding.Unicode.GetBytes("Format: 2024\r\nBuild")).Concat(new byte[90]).ToArray());
                check("the Revit it was saved in is found: " + Scenes.SavedIn(rvt), Scenes.SavedIn(rvt) == 2024);
                var revits = new List<RevitInstall> { new RevitInstall { Year = "2026" }, new RevitInstall { Year = "2023" }, new RevitInstall { Year = "2024", Problem = "x" } };
                check("the right Revit reads it", Scenes.Reader(revits, 2023).Year == "2023" && Scenes.Reader(revits, 2024).Year == "2026" && Scenes.Reader(revits, 2027) == null);
            }
            finally
            {
                Directory.Delete(folder, true);
                if (Directory.Exists(Scenes.Folder)) Directory.Delete(Scenes.Folder, true);
            }
        }

        private static int Review(string rvt, string png, string[] how)
        {
            Settings.Keep = rvt != "sample";
            if (rvt == "sample")
            {
                rvt = Path.Combine(Path.GetTempPath(), "revobim sample.rvt");
                File.WriteAllText(rvt, "a model");
                MakeScene(Scenes.For(rvt), rvt, 1500);
            }
            if (!Settings.Keep) Settings.Set("theme", how.Contains("light") ? "light" : "dark");
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var viewer = new ReviewWindow(() => false) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, ShowActivated = false };
            viewer.Open(new[] { rvt });
            Watch(viewer, png, how, () => "");
            viewer.Show();
            app.Run();
            return 0;
        }

        /// <summary>A picture once the model is up and one after each script, and what the scripts came to.</summary>
        private static void Watch(ViewerWindow viewer, string png, string[] how, Func<string> more)
        {
            var log = new StringBuilder();
            viewer.Loaded += async (s, e) =>
            {
                try
                {
                    Stopwatch clock = Stopwatch.StartNew();
                    string trouble = await viewer.Await(TimeSpan.FromMinutes(6));
                    log.AppendLine("ready after " + clock.Elapsed.TotalSeconds.ToString("0.0") + " s " + trouble).AppendLine(await viewer.Try("JSON.stringify(viewer.state)"));
                    await viewer.Picture(png);
                    int number = 0;
                    foreach (string script in how.Where(File.Exists))
                    {
                        log.AppendLine(Path.GetFileName(script) + ": " + await viewer.Try(File.ReadAllText(script)));
                        await System.Threading.Tasks.Task.Delay(900);
                        log.AppendLine("  " + await viewer.Try("JSON.stringify(viewer.state)") + more());
                        await viewer.Picture(Path.ChangeExtension(png, ++number + ".png"));
                    }
                }
                catch (Exception error) { log.AppendLine(error.ToString()); }
                File.WriteAllText(png + ".txt", log.ToString());
                Environment.Exit(0);
            };
        }

        private static int Look(string ifc, string report)
        {
            Settings.Keep = false;
            Stopwatch clock = Stopwatch.StartNew();
            string rules = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            var window = new InspectWindow(rules, new[] { ifc }, null);
            window.LoadNow(ifc);
            string text = clock.Elapsed.TotalSeconds.ToString("0.0") + " s, " + (Process.GetCurrentProcess().PeakWorkingSet64 >> 20) + " MB\r\n" + window.WaysText + "\r\n\r\n" + window.Summary + "\r\n" + window.Grouped.Replace(", ", "\r\n  ");
            clock.Restart();
            window.TakeAll();
            File.WriteAllText(report, text + "\r\n\r\nWITH THE SUGGESTIONS (" + clock.ElapsedMilliseconds + " ms)\r\n" + window.Summary + "\r\n" + window.Grouped.Replace(", ", "\r\n  "));
            return 0;
        }

        private static int View(string ifc, string png, string[] how)
        {
            Settings.Keep = false;
            Settings.Set("theme", how.Contains("light") ? "light" : "dark");
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var inspect = new InspectWindow(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), new[] { ifc }, null) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, ShowActivated = false };
            inspect.LoadNow(ifc);
            if (how.Contains("matched")) inspect.TakeAll();
            inspect.Show();
            var viewer = new Viewer3D(inspect) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, ShowActivated = false };
            inspect.Watch(viewer);
            Watch(viewer, png, how, () => " | " + inspect.Summary + " | rules " + inspect.Rules().Count + " | in the window: " + inspect.Pointed);
            viewer.Show();
            app.Run();
            return 0;
        }

        private static int Snapshot(string path, string[] how)
        {
            Settings.Keep = false;
            Settings.Set("theme", how.Contains("light") ? "light" : "dark");
            new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var main = new MainWindow();
            main.Sample();
            Window window = main;
            if (how.Contains("categories") || how.Contains("words"))
            {
                string rules = Path.GetTempFileName();
                File.WriteAllLines(rules, new[] { "fire damper, smoke damper | Duct Accessories", "system: chilled water, LTHW | Pipes", "class: IfcSlab | Ceilings" });
                var categories = new CategoriesWindow(rules, new Dictionary<string, int> { ["IfcSlab"] = 6970, ["IfcWall"] = 241, ["IfcFooting"] = 202 });
                File.Delete(rules);
                if (how.Contains("words")) categories.Tabs.SelectedIndex = 1;
                window = categories;
            }
            if (how.Contains("inspect"))
            {
                string[] ifcs = how.Where(File.Exists).ToArray();
                if (ifcs.Length == 0) return 2;
                string words = how.FirstOrDefault(one => one.StartsWith("find:"));
                string rules = Path.GetTempFileName();
                var inspect = new InspectWindow(rules, ifcs, null);
                File.Delete(rules);
                inspect.LoadNow(ifcs[0]);
                if (words != null) inspect.Filter(words.Substring(5));
                if (how.Contains("matched")) inspect.TakeAll();
                window = inspect;
            }
            if (how.Contains("prompt"))
                window = Prompt.Make("Memory is short.", "The largest file needs about 6.1 GB and this computer has 3.2 GB free. Revit can crash when memory runs out.", "Convert anyway", "Cancel", () => { });
            if (how.Contains("finished")) window = MainWindow.FolderPrompt(main.Sampled, () => { }, () => { });
            if (how.Contains("review"))
            {
                string rvt = Path.Combine(Path.GetTempPath(), "revobim sample.rvt");
                File.WriteAllText(rvt, "a model");
                MakeScene(Scenes.For(rvt), rvt, 1500);
                var review = new ReviewWindow(() => false);
                review.Open(new[] { rvt });
                window = review;
            }
            if (how.Contains("narrow")) { window.Width = window.MinWidth; window.Height = window.MinHeight; }
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -5000;
            window.Top = 0;
            window.ShowInTaskbar = window.ShowActivated = false;
            window.Show();
            window.UpdateLayout();
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var content = (FrameworkElement)window.Content;
            var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (FileStream stream = File.Create(path)) encoder.Save(stream);
            Environment.Exit(0);
            return 0;
        }
    }

    public partial class MainWindow
    {
        /// <summary>For the selftest: a, b, c, d with the last moved up three times and b and c up once; then b taken out.</summary>
        internal string TryOrder()
        {
            rows.Clear();
            foreach (string name in new[] { "a", "b", "c", "d" }) rows.Add(new RowView(new BatchRow { Source = @"C:\x\" + name + ".ifc" }));
            List.SelectedItems.Add(rows[3]);
            for (int step = 0; step < 4; step++) MoveSelected(-1);
            List.SelectedItems.Clear();
            List.SelectedItems.Add(rows[2]);
            List.SelectedItems.Add(rows[3]);
            MoveSelected(-1);
            Remove(new List<RowView> { rows.First(row => row.File == "a.ifc") });
            string order = string.Join(",", rows.Select(row => row.File.Replace(".ifc", "")));
            Remove(new List<RowView> { rows[1] });
            return order + " / " + string.Join(",", rows.Select(row => row.File.Replace(".ifc", "")));
        }

        internal Batch Sampled { get { return batch; } }

        internal void Sample()
        {
            var none = new Dictionary<string, int>();
            rows.Add(new RowView(new BatchRow { Source = @"C:\IFC\Architecture.ifc", Megabytes = 80.8, State = RowState.Done, Took = TimeSpan.FromSeconds(166), Elements = 11452, Made = 11452, Progress = 1,
                                                Left = -1, Text = "11,452 elements, 1,831 moved to another category, Generic Models 5,453 to 3,622" }) { Classes = none });
            rows.Add(new RowView(new BatchRow { Source = @"C:\IFC\Mechanical services, level 2 and the plant room above.ifc", Megabytes = 157.7, State = RowState.Running, Took = TimeSpan.FromSeconds(95), Elements = 6537, Made = 2210,
                                                Progress = 0.52, Left = 88, Text = "Converting the elements" }) { Classes = none });
            rows.Add(new RowView(new BatchRow { Source = @"C:\IFC\Structure.ifc", Megabytes = 41, State = RowState.Failed, Took = TimeSpan.FromSeconds(60), Elements = 3120, Made = 900, Progress = 0.4,
                                                Text = "Revit closed while converting this file." }) { Classes = none });
            rows.Add(new RowView(new BatchRow { Source = @"C:\IFC\Electrical.ifc", Megabytes = 22.4, Elements = 4012 }) { Classes = none });
            rows.Add(new RowView(new BatchRow { Source = @"C:\IFC\Public health.ifc", Megabytes = 61.2, Elements = 7125 }) { Classes = none });
            List.SelectedIndex = 4;
            batch = new Batch(rows.Select(row => row.Row).ToList(), "", "", false, false);
            batch.Pretend("Converting Mechanical services, level 2 and the plant room above.ifc", 0.61, 152);
            Update();
        }
    }
}
