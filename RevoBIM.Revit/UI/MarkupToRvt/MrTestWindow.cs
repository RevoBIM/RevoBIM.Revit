using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.UI;
using RevoBIM.Tools.MarkupToRvt;
using RevoBIM.UI.FabTools;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.MarkupToRvt
{
    /// <summary>
    /// The stage 0 test's window: the default duct types, one for rectangular ducts and one for round (each with the fittings of its routing preferences), the system, the flex and the air terminal to build
    /// with. What was chosen last is offered again; nothing is chosen for the user the first time.
    /// </summary>
    public sealed class MrTestWindow : FabWindow
    {
        private readonly List<MrOption> _ducts, _rounds, _systems, _flexes, _terminals;
        private readonly ComboBox _duct, _round, _system, _flex, _terminal;
        private readonly TextBox _height;

        public MrOption Duct { get { return Chosen(_duct, _ducts); } }
        public MrOption Round { get { return Chosen(_round, _rounds); } }
        public MrOption AirSystem { get { return Chosen(_system, _systems); } }
        public MrOption Flex { get { return Chosen(_flex, _flexes); } }
        public MrOption Terminal { get { return Chosen(_terminal, _terminals); } }
        public double? TerminalHeight
        {
            get { return double.TryParse((_height.Text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double mm) && Math.Abs(mm) < 100000 ? mm : (double?)null; }
        }

        public MrTestWindow(string version, string plan, List<MrOption> ducts, List<MrOption> rounds, List<MrOption> systems, List<MrOption> flexes, List<MrOption> terminals, MrDefaults last, Action openList, UIApplication uiapp)
            : base("Markup to RVT", "Stage 0 test: builds a short duct run in " + plan + ".", "MarkupToRvt", version, 620, uiapp)
        {
            _ducts = ducts; _rounds = rounds; _systems = systems; _flexes = flexes; _terminals = terminals;
            Heading("Default duct types");
            _duct = Pick("Rectangular ducts", ducts, last.DuctType);
            _round = Pick("Round ducts", rounds, last.RoundType);
            _system = Pick("System", systems, last.System);
            Heading("Air terminal");
            _terminal = Pick("Family and type", terminals, last.Terminal);
            _height = Box(last.TerminalHeight.HasValue ? last.TerminalHeight.Value.ToString("0.#", CultureInfo.InvariantCulture) : "");
            Row("Height above level (mm)", _height);
            _flex = Pick("Flex duct type", flexes, last.FlexType);
            Note("Sizes, positions and duct heights come from the build list. As supplied: bottom of duct 2700, and each branch stops 500 mm short of its air terminal, where a flex joins the two.");

            AddButton("Build", true, (s, e) => { string missing = Missing(); if (missing == null) Ok(); else Say(missing); });
            AddButton("Open build list", false, (s, e) => { try { openList(); } catch (Exception error) { Say(error.Message); } });
            AddButton("Cancel", false, (s, e) => Close());
        }

        private void Say(string text) { Status.Text = text; Status.Foreground = P.Bad; }

        /// <summary>A list with the note of what is chosen under it.</summary>
        private ComboBox Pick(string label, List<MrOption> from, string last)
        {
            ComboBox list = Combo(from.Select(one => one.Label));
            list.SelectedIndex = from.FindIndex(one => one.Name == last);
            Row(label, list);
            TextBlock note = Note("");
            note.Margin = new Thickness(170, 0, 0, 4);
            void Tell()
            {
                MrOption one = Chosen(list, from);
                note.Text = one != null ? one.Note : from.Count == 0 ? "This project has none." : "";
                note.Foreground = one != null && one.Lacking || from.Count == 0 ? P.Bad : P.Sub;
                note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                Status.Text = "";
            }
            list.SelectionChanged += (s, e) => Tell();
            Tell();
            return list;
        }

        // By place in the list, not by its text: two types can have the same name.
        private static MrOption Chosen(ComboBox list, List<MrOption> from) { return list.SelectedIndex >= 0 && list.SelectedIndex < from.Count ? from[list.SelectedIndex] : null; }

        private string Missing()
        {
            if (Duct == null) return "Choose the duct type for rectangular ducts.";
            if (Round == null) return "Choose the duct type for round ducts.";
            if (AirSystem == null) return "Choose a system.";
            if (Terminal == null) return "Choose an air terminal.";
            if (Terminal.Lacking) return "That air terminal needs a host. Choose another.";
            if (TerminalHeight == null) return "Type the air terminal's height in mm.";
            if (Flex == null) return "Choose a flex duct type.";
            return null;
        }
    }
}
