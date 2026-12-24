using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.DB;
using RevoBIM.Helpers;
using RevoBIM.Tools.FabTools;

namespace RevoBIM.Tools.FabConvert
{
    /// <summary>
    /// Asks Revit about fabrication parts by making them and undoing it, because a part's shape, discipline and size range are
    /// not public on its button. Everything happens in one transaction that is always rolled back. Reading every part of a big
    /// configuration could take minutes, so looking stops after a time limit and names are used for the rest.
    /// </summary>
    internal sealed class FcvProbe : IDisposable
    {
        public sealed class Facts
        {
            public FcvShape Shape = FcvShape.Any;
            public FcvKind Kind = FcvKind.Other;
            public bool Duct, Pipe, Other;
        }

        private const int LookLimitMs = 20000, SizeLimitMs = 60000;

        private readonly Document _doc;
        private readonly Transaction _t;
        private readonly ElementId _level;
        private readonly Stopwatch _spent = new Stopwatch();
        private readonly Dictionary<string, bool?> _sizes = new Dictionary<string, bool?>();
        private int _made, _failed, _late;

        // Kept between reads of one project, by names (never ids), so pressing Read again is quick.
        private static string _cacheFor;
        private static readonly Dictionary<string, Facts> Cache = new Dictionary<string, Facts>();

        public FcvProbe(Document doc)
        {
            _doc = doc;
            Level level = Fab.Levels(doc).FirstOrDefault();
            if (level == null || doc.IsReadOnly) return;
            _level = level.Id;
            _t = RevoTransaction.Start(doc, "RevoBIM FAB Convert: look at parts");
            string key = doc.PathName + "|" + doc.Title;
            if (_cacheFor != key) { Cache.Clear(); _cacheFor = key; }
        }

        public string Tell()
        {
            return _t == null ? "not possible (read-only, or no levels)"
                : _made + " part(s) made and undone in " + _spent.ElapsedMilliseconds + " ms, " + _failed + " would not make, " + _late + " not looked at (time limit)";
        }

        public Facts Look(FabricationService s, FabricationServiceButton b)
        {
            Facts f;
            string key = s.Name + "|" + b.PaletteIndex + "|" + b.ButtonIndex + "|" + b.Name;
            if (Cache.TryGetValue(key, out f)) return f;
            f = new Facts();
            if (_t == null) return f;
            if (_spent.ElapsedMilliseconds > LookLimitMs) { _late++; return f; }
            Make(() => FabricationPart.Create(_doc, b, 0, _level), p =>
            {
                BuiltInCategory cat = p.Category.BuiltInCategory;
                f.Duct = cat == BuiltInCategory.OST_FabricationDuctwork;
                f.Pipe = cat == BuiltInCategory.OST_FabricationPipework;
                f.Other = !f.Duct && !f.Pipe;
                List<Connector> ends = Fab.Ends(p);
                var shapes = ends.Select(c => c.Shape).Distinct().ToList();
                if (shapes.Count == 1)
                    f.Shape = shapes[0] == ConnectorProfileType.Round ? FcvShape.Round : shapes[0] == ConnectorProfileType.Rectangular ? FcvShape.Rect
                            : shapes[0] == ConnectorProfileType.Oval ? FcvShape.Oval : FcvShape.Any;
                f.Kind = p.IsATap() ? FcvKind.Tap : ends.Count == 1 ? FcvKind.Cap : ends.Count == 3 ? FcvKind.Tee : ends.Count == 4 ? FcvKind.Cross
                       : ends.Count == 2 && Math.Abs(ends[0].CoordinateSystem.BasisZ.DotProduct(ends[1].CoordinateSystem.BasisZ)) < 0.99 ? FcvKind.Bend : FcvKind.Other;
            });
            Cache[key] = f;
            return f;
        }

        /// <summary>Whether a part can be made at a size (mm). Null when it cannot be made at all, or time ran out.</summary>
        public bool? SizeOk(FcvButton b, double w, double h)
        {
            string key = b.Key + "|" + w.ToString("0") + "|" + h.ToString("0");
            bool? answer;
            if (_sizes.TryGetValue(key, out answer)) return answer;
            if (_t == null || _spent.ElapsedMilliseconds > SizeLimitMs) { _late++; return null; }
            FabricationServiceButton live = FcvRevit.Live(_doc, b);
            if (live == null) return null;
            answer = Make(() => FabricationPart.Create(_doc, live, Fab.Ft(w), Fab.Ft(h), _level), null);
            // Refused at this size: only a "no" if the part can be made at some size.
            if (answer == false && !Make(() => FabricationPart.Create(_doc, live, 0, _level), null)) answer = null;
            _sizes[key] = answer;
            return answer;
        }

        private bool Make(Func<FabricationPart> make, Action<FabricationPart> look)
        {
            _spent.Start();
            using (var st = new SubTransaction(_doc))
            {
                st.Start();
                try
                {
                    FabricationPart p = make();
                    if (p == null) { _failed++; return false; }
                    _made++;
                    if (look != null) look(p);
                    return true;
                }
                catch (Exception) { _failed++; return false; }
                finally
                {
                    st.RollBack();
                    _spent.Stop();
                }
            }
        }

        public void Dispose() { RevoTransaction.End(_t); }
    }
}
