using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using RevoBIM.Tools.FamilyCatalogue;

// Shared with the RevoBIM Family Catalogue app (RevoBIM.Catalogue\ compiles this file too): no Revit references.
namespace RevoBIM.UI.FamilyCatalogue
{
    /// <summary>
    /// The catalogue's symbols, all filled shapes on a 16 x 16 grid. The discipline ones are Transfer Single's (TsTree), so
    /// a discipline looks the same in every RevoBIM tool; each category has one too, picked by what its name says.
    /// </summary>
    public static class FcIcons
    {
        public const string Home = "M 8,1 L 15.5,7.6 L 13.4,7.6 L 13.4,15 L 9.6,15 L 9.6,10.4 L 6.4,10.4 L 6.4,15 L 2.6,15 L 2.6,7.6 L 0.5,7.6 Z M 11.2,2 L 13,2 L 13,4.4 L 11.2,2.9 Z";
        public const string All = "M 1.5,1.5 L 7,1.5 L 7,7 L 1.5,7 Z M 9,1.5 L 14.5,1.5 L 14.5,7 L 9,7 Z M 1.5,9 L 7,9 L 7,14.5 L 1.5,14.5 Z M 9,9 L 14.5,9 L 14.5,14.5 L 9,14.5 Z";
        public const string Folder = "M 1,3 L 6,3 L 7.5,5 L 15,5 L 15,13.5 L 1,13.5 Z";
        /// <summary>A library: books on a shelf.</summary>
        public const string Library = "M 1.5,2 H 4.6 V 13 H 1.5 Z M 5.9,2 H 9 V 13 H 5.9 Z M 10.3,3.3 L 13.2,2.5 L 15.5,12.2 L 12.6,13 Z M 0.5,14 H 15.5 V 15.5 H 0.5 Z";
        public const string Group = "M 1,2.5 H 6.2 L 7.6,4.3 H 15 V 6 H 1 Z M 1,7 H 15 V 14 H 1 Z";

        private const string Tag = "M 1,4 L 10,4 L 15,8 L 10,12 L 1,12 Z M 10.5,7 A 1,1 0 1 0 10.5,9 A 1,1 0 1 0 10.5,7 Z";
        private const string Drop = "M 8,0.5 C 8,0.5 2.5,7 2.5,10.2 A 5.5,5.5 0 0 0 13.5,10.2 C 13.5,7 8,0.5 8,0.5 Z";
        private const string Bolt = "M 9.5,0.5 L 2.5,9 L 7,9 L 5.5,15.5 L 13.5,6.5 L 9,6.5 Z";
        private const string Hanger = "M 2,0.5 L 14,0.5 L 14,2.2 L 8.8,2.2 L 8.8,6.6 A 4.5,4.5 0 1 1 7.2,6.6 L 7.2,2.2 L 2,2.2 Z M 8,8.4 A 2.6,2.6 0 1 0 8,13.6 A 2.6,2.6 0 1 0 8,8.4 Z";
        private const string House = "M 8,0.5 L 15.5,7 L 13,7 L 13,15 L 9.5,15 L 9.5,10.5 L 6.5,10.5 L 6.5,15 L 3,15 L 3,7 L 0.5,7 Z";
        private const string Beam = "M 1.5,1.5 L 14.5,1.5 L 14.5,4.5 L 9.5,4.5 L 9.5,11.5 L 14.5,11.5 L 14.5,14.5 L 1.5,14.5 L 1.5,11.5 L 6.5,11.5 L 6.5,4.5 L 1.5,4.5 Z";
        private const string Hills = "M 0.5,14 L 5,6 L 8,10.5 L 11,4 L 15.5,14 Z";
        private const string Section = "M 7,2 A 6,6 0 1 0 7,14 A 6,6 0 1 0 7,2 Z M 7,4.5 A 3.5,3.5 0 1 1 7,11.5 A 3.5,3.5 0 1 1 7,4.5 Z M 12,4 L 16,8 L 12,12 Z";

        private const string Grille = "M 1.5,1.5 H 14.5 V 14.5 H 1.5 Z M 3.5,3.5 V 12.5 H 12.5 V 3.5 Z M 4.5,4.8 H 11.5 V 6.2 H 4.5 Z M 4.5,7.3 H 11.5 V 8.7 H 4.5 Z M 4.5,9.8 H 11.5 V 11.2 H 4.5 Z";
        private const string Duct = "M 1,5 H 3 V 3.5 H 4.5 V 12.5 H 3 V 11 H 1 Z M 5.5,5 H 10.5 V 11 H 5.5 Z M 11.5,3.5 H 13 V 5 H 15 V 11 H 13 V 12.5 H 11.5 Z";
        private const string Elbow = "M 1,3 H 8 A 5,5 0 0 1 13,8 V 15 H 9 V 8 A 1,1 0 0 0 8,7 H 1 Z";
        private const string Flame = "M 8,0.5 C 9,4 13,6 13,10 A 5,5 0 0 1 3,10 C 3,8 4,6.5 5.5,5.5 C 5.5,7 6.5,8 7.5,8 C 7,5.5 7,3 8,0.5 Z";
        private const string Gear = "M 6.5,0.5 H 9.5 V 2.6 L 11.3,3.3 L 12.8,1.8 L 14.2,3.2 L 12.7,4.7 L 13.4,6.5 H 15.5 V 9.5 H 13.4 L 12.7,11.3 L 14.2,12.8 L 12.8,14.2 L 11.3,12.7 L 9.5,13.4 V 15.5 H 6.5 V 13.4 L 4.7,12.7 L 3.2,14.2 L 1.8,12.8 L 3.3,11.3 L 2.6,9.5 H 0.5 V 6.5 H 2.6 L 3.3,4.7 L 1.8,3.2 L 3.2,1.8 L 4.7,3.3 L 6.5,2.6 Z M 8,5.5 A 2.5,2.5 0 1 0 8,10.5 A 2.5,2.5 0 1 0 8,5.5 Z";
        private const string Bulb = "M 8,0.5 A 5,5 0 0 0 5,9.5 V 11.5 H 11 V 9.5 A 5,5 0 0 0 8,0.5 Z M 5.5,12.5 H 10.5 V 14 H 5.5 Z M 6.5,14.7 H 9.5 V 15.7 H 6.5 Z";
        // a light switch: its plate, and the rocker pressed in at the top
        private const string Switch = "M 3,1 H 13 A 1.5,1.5 0 0 1 14.5,2.5 V 13.5 A 1.5,1.5 0 0 1 13,15 H 3 A 1.5,1.5 0 0 1 1.5,13.5 V 2.5 A 1.5,1.5 0 0 1 3,1 Z M 5.5,3.5 V 12.5 H 10.5 V 3.5 Z M 6.6,4.6 H 9.4 V 8 H 6.6 Z";
        private const string Panel = "M 2.5,1 H 13.5 V 15 H 2.5 Z M 8.8,3.5 L 5.5,8.6 H 7.6 L 6.9,12.5 L 10.5,7.2 H 8.3 Z";
        private const string Socket = "M 3,1.5 H 13 A 1.5,1.5 0 0 1 14.5,3 V 13 A 1.5,1.5 0 0 1 13,14.5 H 3 A 1.5,1.5 0 0 1 1.5,13 V 3 A 1.5,1.5 0 0 1 3,1.5 Z M 5,5.5 H 6.5 V 9 H 5 Z M 9.5,5.5 H 11 V 9 H 9.5 Z M 7.25,10 H 8.75 V 12.5 H 7.25 Z";
        private const string Tray = "M 1,4 H 3 V 11 H 13 V 4 H 15 V 13 H 1 Z M 4.5,6 H 11.5 V 7.3 H 4.5 Z M 4.5,8.3 H 11.5 V 9.6 H 4.5 Z";
        private const string Chip = "M 4,4 H 12 V 12 H 4 Z M 6,6 V 10 H 10 V 6 Z M 5.5,1 H 7 V 3 H 5.5 Z M 9,1 H 10.5 V 3 H 9 Z M 5.5,13 H 7 V 15 H 5.5 Z M 9,13 H 10.5 V 15 H 9 Z M 1,5.5 H 3 V 7 H 1 Z M 1,9 H 3 V 10.5 H 1 Z M 13,5.5 H 15 V 7 H 13 Z M 13,9 H 15 V 10.5 H 13 Z";
        private const string Cube = "M 8,1 L 14.5,4.25 L 8,7.5 L 1.5,4.25 Z M 1.5,5.6 L 7.4,8.55 V 15 L 1.5,12 Z M 14.5,5.6 L 8.6,8.55 V 15 L 14.5,12 Z";
        private const string Hatch = "M 1.5,1.5 H 14.5 V 14.5 H 1.5 Z M 3,3 V 13 H 13 V 3 Z M 4,9.5 L 9.5,4 H 11.5 L 4,11.5 Z M 6,12 L 12,6 V 8 L 8,12 Z";
        private const string Door = "M 3,1 H 13 V 15 H 3 Z M 4.5,2.5 V 13.5 H 11.5 V 2.5 Z M 9.5,7.5 A 0.9,0.9 0 1 0 9.5,9.3 A 0.9,0.9 0 1 0 9.5,7.5 Z";
        private const string Window = "M 1.5,2 H 14.5 V 14 H 1.5 Z M 3,3.5 V 7.25 H 7.25 V 3.5 Z M 8.75,3.5 V 7.25 H 13 V 3.5 Z M 3,8.75 V 12.5 H 7.25 V 8.75 Z M 8.75,8.75 V 12.5 H 13 V 8.75 Z";
        private const string Chair = "M 3,1 H 5 V 8 H 11 V 6 H 13 V 15 H 11 V 11 H 5 V 15 H 3 Z";
        private const string Layers = "M 1,3 H 15 V 5.5 H 1 Z M 1,6.75 H 15 V 9.25 H 1 Z M 1,10.5 H 15 V 13 H 1 Z";
        private const string Angle = "M 3,1.5 H 6 V 11.5 H 13.5 V 14.5 H 3 Z";

        private static readonly Dictionary<string, KeyValuePair<string, string>> Disciplines =
            new Dictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase)
        {
            { "Tags", Pair(Tag, "bText") },
            { "Mechanical & Plumbing", Pair(Drop, "bBlue") },
            { "Electrical", Pair(Bolt, "bOrange") },
            { FcCore.Hangers, Pair(Hanger, "bYellow") },
            { "Architecture", Pair(House, "bPurple") },
            { "Structure", Pair(Beam, "bRed") },
            { "Civil", Pair(Hills, "bGreen") },
            { "Detail Symbols", Pair(Section, "bTeal") },
            { "Misc", Pair(All, "bMuted") },
        };

        // The first word found in a category's name picks its symbol, so the order matters: "duct fitting" before "fitting".
        private static readonly KeyValuePair<string, string>[] Categories =
        {
            Pair(" tag", Tag), Pair("air terminal", Grille), Pair("duct", Duct), Pair("sprinkler", Flame), Pair("fire", Flame),
            Pair("plumbing", Drop), Pair("pipe", Elbow), Pair("mechanical", Gear), Pair("medical", Gear),
            Pair("lighting device", Switch), Pair("lighting", Bulb), Pair("electrical equipment", Panel), Pair("electrical", Socket),
            Pair("cable tray", Tray), Pair("conduit", Tray), Pair("wire", Tray), Pair("containment", Tray),
            Pair("device", Chip), Pair("framing", Hanger), Pair("hanger", Hanger),
            Pair("annotation", Section), Pair("symbol", Section), Pair("detail", Hatch),
            Pair("door", Door), Pair("window", Window), Pair("curtain", Window), Pair("furniture", Chair), Pair("casework", Chair),
            Pair("structural", Beam), Pair("column", Beam), Pair("wall", Layers), Pair("floor", Layers), Pair("ceiling", Layers),
            Pair("roof", House), Pair("profile", Angle), Pair("site", Hills), Pair("planting", Hills), Pair("parking", Hills),
            Pair("topo", Hills), Pair("equipment", Gear),
        };

        // ---- one symbol for each family category ------------------------------------------------------
        // Every category Transfer Single files under a discipline (TsCore) has a symbol of its own here, so no two
        // categories look alike in any tool that draws them (the Family Catalogue, Family Harvester's list). They are
        // put together from a few plain pieces on the 16 x 16 grid; where two pieces overlap the overlap is cut out.

        private static string N(double v) { return v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture); }
        /// <summary>A rectangle.</summary>
        private static string R(double x, double y, double w, double h) { return "M " + N(x) + "," + N(y) + " H " + N(x + w) + " V " + N(y + h) + " H " + N(x) + " Z "; }
        /// <summary>An ellipse; a circle with one radius.</summary>
        private static string E(double cx, double cy, double rx, double ry)
        {
            return "M " + N(cx - rx) + "," + N(cy) + " A " + N(rx) + "," + N(ry) + " 0 1 0 " + N(cx + rx) + "," + N(cy) + " A " + N(rx) + "," + N(ry) + " 0 1 0 " + N(cx - rx) + "," + N(cy) + " Z ";
        }
        private static string C(double cx, double cy, double r) { return E(cx, cy, r, r); }
        /// <summary>A closed shape through these points ("x,y x,y ...").</summary>
        private static string P(string points) { return "M " + points.Trim().Replace(" ", " L ") + " Z "; }
        /// <summary>A rectangle with a rectangular hole: a frame of this thickness.</summary>
        private static string F(double x, double y, double w, double h, double t) { return R(x, y, w, h) + R(x + t, y + t, w - 2 * t, h - 2 * t); }

        private static readonly Dictionary<string, string> Exact = Build();

        private static Dictionary<string, string> Build()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            // Mechanical & Plumbing
            d["Air Terminals"] = Grille;
            d["Duct Accessories"] = F(1, 4, 14, 8, 1.5) + P("3.6,10.4 11.6,4.9 12.4,5.6 4.4,11.1");
            d["Duct Fittings"] = P("1,2 15,2 15,15 9,15 9,8 1,8");
            d["Duct Insulations"] = P("1,4.5 3,2 5,4.5 7,2 9,4.5 11,2 13,4.5 15,2 15,5.5 1,5.5") + R(1, 6.8, 14, 2.4)
                                    + P("1,10.5 15,10.5 15,14 13,11.5 11,14 9,11.5 7,14 5,11.5 3,14 1,11.5");
            d["Duct Linings"] = F(1, 3, 14, 10, 1) + F(3.5, 5.5, 9, 5, 1);
            d["Duct Placeholders"] = R(1, 6, 3.5, 4) + R(6.25, 6, 3.5, 4) + R(11.5, 6, 3.5, 4);
            d["Ducts"] = Duct;
            d["Fire Protection"] = Flame;
            d["Flex Ducts"] = R(1, 4, 2, 8) + R(4, 2.5, 2, 11) + R(7, 4, 2, 8) + R(10, 2.5, 2, 11) + R(13, 4, 2, 8);
            d["Mechanical Control Devices"] = C(8, 8, 7) + C(8, 8, 5.3) + P("7.2,8.5 11.6,3.8 8.8,9.5") + R(7.3, 12, 1.4, 1.2);
            d["Mechanical Equipment"] = Gear;
            d["Medical Equipment"] = P("6,1 10,1 10,6 15,6 15,10 10,10 10,15 6,15 6,10 1,10 1,6 6,6");
            d["MEP Fabrication Ductwork"] = R(1, 4, 4, 8) + R(6, 4, 4, 8) + R(11, 4, 4, 8);
            d["MEP Fabrication Ductwork Stiffeners"] = F(2, 2, 12, 12, 1.5) + P("3.5,4.6 4.6,3.5 12.5,11.4 11.4,12.5") + P("11.4,3.5 12.5,4.6 4.6,12.5 3.5,11.4");
            d["MEP Fabrication Hangers"] = R(4, 0.3, 8, 1) + R(7.2, 1.3, 1.6, 5.7) + P("3,7 13,7 13,15 11,15 11,9 5,9 5,15 3,15");
            d["Plumbing Equipment"] = "M 4,3.5 A 4,2 0 0 1 12,3.5 V 13 A 4,2 0 0 1 4,13 Z " + R(4, 7.4, 8, 1) + R(7, 0, 2, 1.4);
            d["Plumbing Fixtures"] = "M 2,6 H 10 A 3,3 0 0 1 13,9 V 11 H 11 V 9 A 1,1 0 0 0 10,8 H 2 Z " + R(4.5, 2, 4, 1.5) + R(5.8, 3.5, 1.4, 2.5) + C(12, 13.7, 1.3);
            d["Flex Pipes"] = P("1,8 4,4 8,10 12,4 15,8 15,10.5 12,6.5 8,12.5 4,6.5 1,10.5");
            d["MEP Fabrication Pipework"] = R(1, 6, 3.5, 4) + R(5, 4.5, 1.3, 7) + R(6.8, 6, 2.4, 4) + R(9.7, 4.5, 1.3, 7) + R(11.5, 6, 3.5, 4);
            d["Pipe Accessories"] = P("1,5 8,9 1,13") + P("15,5 8,9 15,13") + R(7.3, 3.5, 1.4, 4.6) + R(5, 2, 6, 1.5);
            d["Pipe Fittings"] = Elbow;
            d["Pipe Insulations"] = C(8, 8, 7) + C(8, 8, 5.3) + C(8, 8, 3.7) + C(8, 8, 1.9);
            d["Pipe Placeholders"] = R(1, 7.2, 4, 1.6) + R(6, 7.2, 4, 1.6) + R(11, 7.2, 4, 1.6);
            d["Pipes"] = "M 3,5 H 12 A 2,3 0 0 1 12,11 H 3 A 2,3 0 0 1 3,5 Z " + E(12, 8, 1.1, 1.8);
            d["Sprinklers"] = R(7, 1, 2, 4) + P("3,5.5 13,5.5 11.5,7.2 4.5,7.2") + C(4, 11, 1.3) + C(8, 12.5, 1.3) + C(12, 11, 1.3);

            // Hangers
            d["MEP Ancillary Framing"] = P("2,3 14,3 14,6 12,6 12,5 4,5 4,11 12,11 12,10 14,10 14,13 2,13");

            // Electrical
            d["Audio Visual Devices"] = P("1.5,6 4.5,6 8.5,2.5 8.5,13.5 4.5,10 1.5,10") + "M 10.5,4.5 A 4,4 0 0 1 10.5,11.5 V 10 A 2.5,2.5 0 0 0 10.5,6 Z "
                                        + "M 12.6,2.6 A 6.6,6.6 0 0 1 12.6,13.4 V 11.9 A 5.2,5.2 0 0 0 12.6,4.1 Z ";
            d["Cable Tray Fittings"] = P("1,5 15,5 15,8 10,8 10,15 6,15 6,8 1,8") + R(3, 6, 1.6, 1) + R(11.4, 6, 1.6, 1) + R(7.2, 10, 1.6, 1) + R(7.2, 12.5, 1.6, 1);
            d["Cable Trays"] = Tray;
            d["Communication Devices"] = C(8, 12.6, 1.6) + "M 3.2,9.2 A 6.8,6.8 0 0 1 12.8,9.2 L 11.6,10.4 A 5.1,5.1 0 0 0 4.4,10.4 Z "
                                         + "M 0.8,6.8 A 10.2,10.2 0 0 1 15.2,6.8 L 14,8 A 8.5,8.5 0 0 0 2,8 Z ";
            d["Conduit Fittings"] = C(8, 8, 4) + C(8, 8, 1.6) + R(7, 1, 2, 3) + R(7, 12, 2, 3) + R(1, 7, 3, 2) + R(12, 7, 3, 2);
            d["Conduits"] = R(1, 7, 3, 2) + R(4, 5.8, 1.5, 4.4) + R(5.5, 7, 5, 2) + R(10.5, 5.8, 1.5, 4.4) + R(12, 7, 3, 2);
            // a network outlet: the plate, and the socket a data plug goes into
            d["Data Devices"] = "M 3.5,2 H 12.5 A 1.5,1.5 0 0 1 14,3.5 V 12.5 A 1.5,1.5 0 0 1 12.5,14 H 3.5 A 1.5,1.5 0 0 1 2,12.5 V 3.5 A 1.5,1.5 0 0 1 3.5,2 Z "
                                + P("4.5,5 11.5,5 11.5,10 9.5,10 9.5,11.5 6.5,11.5 6.5,10 4.5,10") + R(5.7, 6, 0.9, 2) + R(7.55, 6, 0.9, 2) + R(9.4, 6, 0.9, 2);
            d["Electrical Equipment"] = Panel;
            d["Electrical Fixtures"] = Socket;
            d["Fire Alarm Devices"] = "M 8,1.5 A 5,5 0 0 1 13,6.5 V 10.5 L 15,12.6 H 1 L 3,10.5 V 6.5 A 5,5 0 0 1 8,1.5 Z " + C(8, 14.3, 1.3);
            d["Lighting Devices"] = Switch;
            d["Lighting Fixtures"] = Bulb;
            d["MEP Fabrication Containment"] = F(2, 5, 12, 9, 1.5) + R(1, 2.5, 14, 1.5);
            // a nurse's cap with its cross
            d["Nurse Call Devices"] = "M 2,12.6 L 3,6 Q 8,1.5 13,6 L 14,12.6 Z " + P("7.2,5.6 8.8,5.6 8.8,7.4 10.6,7.4 10.6,9 8.8,9 8.8,10.8 7.2,10.8 7.2,9 5.4,9 5.4,7.4 7.2,7.4") + R(1, 13.4, 14, 1.6);
            // a security camera on its bracket
            d["Security Devices"] = R(1, 4.5, 10, 5) + P("11,6 15,4 15,10 11,8") + C(4, 7, 1.2) + R(4.6, 9.5, 2, 3.5) + R(2.6, 13, 6, 1.6);
            d["Telephone Devices"] = "M 3,2 H 6 L 7,6 L 5.2,7.2 A 8,8 0 0 0 8.8,10.8 L 10,9 L 14,10 V 13 A 1,1 0 0 1 13,14 A 11,11 0 0 1 2,3 A 1,1 0 0 1 3,2 Z ";
            d["Wires"] = C(2.6, 12.6, 1.9) + C(13.4, 3.4, 1.9) + "M 3.6,10.6 C 6,3.5 10,12 12.3,5 L 13.6,5.6 C 10.8,14 6.6,5.6 4.8,11.4 Z ";

            // Detail Symbols
            d["Generic Annotations"] = Section;
            d["Generic Models"] = Cube;
            d["Detail Items"] = Hatch;

            // Architecture
            d["Areas"] = R(1, 1, 5, 1.5) + R(1, 2.5, 1.5, 3.5) + R(10, 1, 5, 1.5) + R(13.5, 2.5, 1.5, 3.5)
                         + R(1, 13.5, 5, 1.5) + R(1, 10, 1.5, 3.5) + R(10, 13.5, 5, 1.5) + R(13.5, 10, 1.5, 3.5) + R(6.5, 6.5, 3, 3);
            d["Casework"] = R(2, 2, 12, 12) + R(3.5, 3.5, 4, 9) + R(8.5, 3.5, 4, 9) + C(6.5, 8, 0.7) + C(9.5, 8, 0.7);
            d["Ceilings"] = R(1, 2, 14, 1.6) + R(2, 5.5, 5.2, 4) + R(8.8, 5.5, 5.2, 4) + R(2, 11, 5.2, 3.5) + R(8.8, 11, 5.2, 3.5);
            d["Columns"] = R(3, 1, 10, 2.5) + R(5.5, 3.5, 5, 9) + R(3, 12.5, 10, 2.5);
            d["Curtain Panels"] = F(3, 1, 10, 14, 1.5) + P("5.5,8.5 9.6,4.4 10.5,4.4 10.5,5.3 5.5,10.3");
            d["Curtain Systems"] = R(1, 1, 14, 14) + R(2.5, 2.5, 3, 3) + R(6.5, 2.5, 3, 3) + R(10.5, 2.5, 3, 3) + R(2.5, 6.5, 3, 3) + R(6.5, 6.5, 3, 3)
                                   + R(10.5, 6.5, 3, 3) + R(2.5, 10.5, 3, 3) + R(6.5, 10.5, 3, 3) + R(10.5, 10.5, 3, 3);
            d["Curtain Wall Mullions"] = R(7, 1, 2, 14) + R(1, 7, 6, 2) + R(9, 7, 6, 2);
            d["Doors"] = Door;
            d["Entourage"] = C(8, 3.6, 2.6) + "M 3.5,15 V 11.5 A 4.5,4.5 0 0 1 12.5,11.5 V 15 Z ";
            d["Floors"] = P("1,8 8,4 15,8 8,12") + P("1,9.6 8,13.6 15,9.6 15,11.2 8,15.2 1,11.2");
            d["Food Service Equipment"] = R(2.5, 1, 1, 5) + R(4.5, 1, 1, 5) + R(6.5, 1, 1, 5) + R(2.5, 6, 5, 1.5) + R(4.1, 7.5, 1.8, 7.5)
                                          + "M 11,1 C 13.8,3 13.8,7 12.8,9 H 11 Z " + R(11, 9.6, 1.8, 5.4);
            d["Furniture"] = Chair;
            d["Furniture Systems"] = R(1, 4, 14, 2) + R(2, 6, 1.5, 8.5) + R(12.5, 6, 1.5, 8.5) + R(7.5, 7, 4, 4.5);
            d["Mass"] = R(1, 7, 7, 8) + R(9, 2, 6, 13);
            d["Railings"] = R(1, 3, 14, 1.5) + R(2, 4.5, 1.5, 10.5) + R(7.25, 4.5, 1.5, 10.5) + R(12.5, 4.5, 1.5, 10.5) + R(3.5, 9, 3.75, 1.2) + R(8.75, 9, 3.75, 1.2);
            d["Ramps"] = P("1,14.5 15,14.5 15,4.5");
            d["Roofs"] = P("8,2 15.5,9 13,9 8,4.6 3,9 0.5,9") + R(3.5, 10.5, 9, 1.6);
            d["Rooms"] = F(1, 1, 14, 14, 1.5) + R(5, 6, 6, 1.3) + R(5, 8.7, 4, 1.3);
            d["Shaft Openings"] = F(2, 2, 12, 12, 1.5) + P("7.2,4.8 8.8,4.8 8.8,8.2 10.8,8.2 8,11.4 5.2,8.2 7.2,8.2");
            d["Signage"] = R(2, 2, 12, 7) + R(4, 4, 8, 1.2) + R(4, 6.2, 5, 1.2) + R(7.2, 9, 1.6, 6);
            d["Specialty Equipment"] = P("8,1 9.9,5.9 15,6.2 11,9.5 12.4,14.6 8,11.7 3.6,14.6 5,9.5 1,6.2 6.1,5.9");
            d["Stairs"] = P("1,15 1,12 4.5,12 4.5,9 8,9 8,6 11.5,6 11.5,3 15,3 15,5 13.5,5 13.5,8 10,8 10,11 6.5,11 6.5,14 3,14 3,15");
            d["Temporary Structures"] = P("8,1 15,14 1,14") + P("8,7.5 10.5,14 5.5,14") + R(1, 14.5, 14, 1);
            d["Vertical Circulation"] = F(2, 1, 12, 14, 1.5) + P("8,3.6 10.5,6.6 5.5,6.6") + P("8,12.4 10.5,9.4 5.5,9.4");
            d["Walls"] = R(1, 2, 6, 3) + R(8, 2, 7, 3) + R(1, 6.5, 3, 3) + R(5, 6.5, 6, 3) + R(12, 6.5, 3, 3) + R(1, 11, 6, 3) + R(8, 11, 7, 3);
            d["Windows"] = Window;

            // Structure
            d["Structural Columns"] = P("2,1 5,1 5,6.5 11,6.5 11,1 14,1 14,15 11,15 11,9.5 5,9.5 5,15 2,15");
            d["Structural Framing"] = R(1, 4, 14, 3) + P("2,7.6 5.5,7.6 3.75,11") + P("10.5,7.6 14,7.6 12.25,11") + R(1, 11.6, 14, 1.4);
            d["Structural Beam Systems"] = R(1, 1, 14, 2) + R(1, 13, 14, 2) + R(2.5, 3.6, 1.5, 8.8) + R(5.75, 3.6, 1.5, 8.8) + R(9, 3.6, 1.5, 8.8) + R(12, 3.6, 1.5, 8.8);
            d["Structural Foundations"] = R(6, 1, 4, 7) + R(2, 8, 12, 3) + R(1, 12.6, 3, 1.3) + R(5, 12.6, 3, 1.3) + R(9, 12.6, 3, 1.3) + R(13, 12.6, 2, 1.3);
            d["Structural Stiffeners"] = P("2,2 4,2 4,12 14,12 14,14 2,14") + P("5,11 5,5 11,11");
            d["Structural Trusses"] = P("1,13.5 8,2 15,13.5") + P("3.8,12 7.3,6.2 7.3,12") + P("8.7,6.2 12.2,12 8.7,12");
            d["Structural Tendons"] = R(1, 4.5, 2, 6) + R(13, 4.5, 2, 6) + "M 3,6.5 Q 8,12 13,6.5 V 8.2 Q 8,13.7 3,8.2 Z ";
            d["Structural Rebar"] = "M 2,3 H 12 A 3,3 0 0 1 12,9 H 9 V 7.4 H 12 A 1.4,1.4 0 0 0 12,4.6 H 2 Z " + R(2, 12, 12, 1.6);
            d["Structural Rebar Couplers"] = R(1, 7, 4, 2) + R(5, 5.5, 6, 5) + R(6.6, 5.5, 0.8, 5) + R(8.6, 5.5, 0.8, 5) + R(11, 7, 4, 2);
            d["Structural Fabric Reinforcement"] = R(3, 1, 1.2, 14) + R(7.4, 1, 1.2, 14) + R(11.8, 1, 1.2, 14) + R(1, 3, 14, 1.2) + R(1, 7.4, 14, 1.2) + R(1, 11.8, 14, 1.2);
            d["Structural Fabric Areas"] = F(1, 1, 14, 14, 1.5) + R(5.7, 4, 1, 8) + R(9.3, 4, 1, 8) + R(4, 5.7, 8, 1) + R(4, 9.3, 8, 1);
            d["Structural Area Reinforcement"] = F(1, 1, 14, 14, 1.5) + C(5.5, 5.5, 1.2) + C(10.5, 5.5, 1.2) + C(5.5, 10.5, 1.2) + C(10.5, 10.5, 1.2);
            d["Structural Path Reinforcement"] = R(1, 9, 14, 1.8) + R(3, 4, 1.5, 5) + R(7.25, 4, 1.5, 5) + R(11.5, 4, 1.5, 5);
            d["Structural Connections"] = R(2, 2, 12, 12) + C(5.5, 5.5, 1.3) + C(10.5, 5.5, 1.3) + C(5.5, 10.5, 1.3) + C(10.5, 10.5, 1.3);

            // Civil
            d["Site"] = Hills;
            d["Roads"] = P("5,1 11,1 15,15 1,15") + R(7.4, 2.5, 1.2, 2.5) + R(7.4, 6.5, 1.2, 2.5) + R(7.4, 10.5, 1.2, 2.5);
            d["Parking"] = R(1, 1, 14, 14) + "M 5,3.5 H 9 A 3,3 0 0 1 9,9.5 H 7 V 12.5 H 5 Z M 7,5.3 V 7.7 H 9 A 1.2,1.2 0 0 0 9,5.3 Z ";
            d["Planting"] = C(8, 6, 5) + R(7, 11.2, 2, 3.8);
            d["Hardscape"] = R(1, 1, 6.5, 6.5) + R(8.5, 1, 6.5, 2.75) + R(8.5, 4.75, 6.5, 2.75) + R(1, 8.5, 2.75, 6.5) + R(4.75, 8.5, 2.75, 6.5) + R(8.5, 8.5, 6.5, 6.5);
            d["Topography"] = E(8, 8.5, 7, 5.5) + E(8, 8.5, 5.7, 4.3) + E(7.5, 8.2, 3.8, 2.6) + E(7.5, 8.2, 2.5, 1.5);
            d["Toposolid"] = P("1,8 5,4 8,7 11,3 15,7 15,15 1,15") + R(2.5, 11.5, 11, 1.2);
            d["Expansion Joints"] = R(1, 3, 5, 10) + R(10, 3, 5, 10) + R(7.4, 1, 1.2, 14);
            d["Vibration Management"] = R(2, 1, 12, 1.8) + R(2, 13.2, 12, 1.8) + P("4,3.4 12,5 12,6.4 4,4.8") + P("12,6.4 4,8 4,9.4 12,7.8") + P("4,9.4 12,11 12,12.4 4,10.8");
            d["Abutments"] = P("2,15 2,5 6,5 6,1 9,1 9,15") + R(9.6, 5, 5.4, 2);
            d["Piers"] = P("1,2 15,2 15,4 10,7 10,13 6,13 6,7 1,4") + R(3, 13.5, 10, 1.5);
            d["Bearings"] = R(2, 3, 12, 2) + C(8, 8, 2.7) + R(2, 11, 12, 2);
            d["Bridge Decks"] = R(1, 4, 14, 2.5) + R(3, 6.5, 1.6, 8) + R(11.4, 6.5, 1.6, 8) + R(1, 2, 14, 0.9);
            d["Bridge Framing"] = R(1, 3, 14, 1.5) + R(1, 11.5, 14, 1.5) + P("2,4.5 3.5,4.5 6.5,11.5 5,11.5") + P("6.5,11.5 8,11.5 11,4.5 9.5,4.5") + P("11,4.5 12.5,4.5 14.5,11.5 13,11.5");
            d["Bridge Cables"] = R(3, 2, 1.5, 12.5) + R(11.5, 2, 1.5, 12.5) + R(1, 11, 2, 1.5) + R(4.5, 11, 7, 1.5) + R(13, 11, 2, 1.5) + "M 4.5,3 Q 8,9.5 11.5,3 V 4.6 Q 8,11 4.5,4.6 Z ";
            d["Bridge Arches"] = "M 1,13.5 A 7,7 0 0 1 15,13.5 H 12.5 A 4.5,4.5 0 0 0 3.5,13.5 Z " + R(1, 3, 14, 1.6);
            d["Building Pads"] = P("1,9 8,5 15,9 8,13") + P("5,9 8,7.3 11,9 8,10.7");
            return d;
        }

        /// <summary>The categories that have a symbol of their own.</summary>
        public static IEnumerable<string> KnownCategories { get { return Exact.Keys; } }

        // Shape() reads this in front of a symbol as "the same, small, with a tag in the corner"
        private const string TagMark = "tag:";
        private const string TagCorner = "M 8.2,10.8 H 12.6 L 16,13.4 L 12.6,16 H 8.2 Z M 12.3,12.7 A 0.7,0.7 0 1 0 12.3,14.1 A 0.7,0.7 0 1 0 12.3,12.7 Z";

        private static readonly Dictionary<string, Geometry> Parsed = new Dictionary<string, Geometry>();

        private static KeyValuePair<string, string> Pair(string a, string b) { return new KeyValuePair<string, string>(a, b); }

        /// <summary>The shape, parsed once.</summary>
        public static Geometry Shape(string data)
        {
            Geometry g;
            if (!Parsed.TryGetValue(data, out g))
            {
                if (data.StartsWith(TagMark, StringComparison.Ordinal))
                {
                    // a tag category: the symbol of what it tags, drawn small, with a tag in the corner
                    Geometry inner = Geometry.Parse(data.Substring(TagMark.Length)).Clone();
                    inner.Transform = new ScaleTransform(0.66, 0.66);
                    var both = new GeometryGroup { FillRule = FillRule.EvenOdd };
                    both.Children.Add(inner);
                    both.Children.Add(Geometry.Parse(TagCorner));
                    g = both;
                }
                else g = Geometry.Parse(data);
                g.Freeze();
                Parsed[data] = g;
            }
            return g;
        }

        /// <summary>A discipline's symbol and the palette brush it is drawn in; four squares in grey for one never heard of.</summary>
        public static KeyValuePair<string, string> Discipline(string name)
        {
            KeyValuePair<string, string> icon;
            return Disciplines.TryGetValue(name ?? "", out icon) ? icon : Pair(All, "bMuted");
        }

        /// <summary>
        /// A category's symbol: its own when it is one Revit has, else one picked by a word in its name, else a cube.
        /// A tag category ("Air Terminal Tags") gets the symbol of what it tags with a tag in the corner.
        /// </summary>
        public static string Category(string name)
        {
            string text = (name ?? "").Trim();
            string own;
            if (Exact.TryGetValue(text, out own)) return own;

            foreach (string ending in new[] { " Tags", " Tag" })
            {
                if (!text.EndsWith(ending, StringComparison.OrdinalIgnoreCase)) continue;
                string tagged = text.Substring(0, text.Length - ending.Length).Trim();
                var tries = new List<string> { tagged, tagged + "s", tagged + "es" };
                if (tagged.EndsWith("y", StringComparison.OrdinalIgnoreCase)) tries.Add(tagged.Substring(0, tagged.Length - 1) + "ies");
                foreach (string t in tries)
                    if (Exact.TryGetValue(t, out own)) return TagMark + own;
                return Tag;
            }

            string lower = " " + text.ToLowerInvariant();
            foreach (KeyValuePair<string, string> pair in Categories)
                if (lower.Contains(pair.Key)) return pair.Value;
            return Cube;
        }
        /// <summary>A flat symbol of this size in this brush.</summary>
        public static Path Flat(string data, Brush brush, double size)
        {
            return new Path
            {
                Data = Shape(data), Fill = brush, Width = size, Height = size, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, SnapsToDevicePixels = false,
            };
        }

        /// <summary>
        /// The large symbol of a start page button: the colour run from a light corner to a deep one, a sheen across the
        /// top half, and a soft glow of the same colour behind it.
        /// </summary>
        public static FrameworkElement Shiny(string data, Brush brush, double size)
        {
            Color c = (brush as SolidColorBrush)?.Color ?? Colors.Gray;
            var fill = new LinearGradientBrush { StartPoint = new Point(0.15, 0), EndPoint = new Point(0.85, 1) };
            fill.GradientStops.Add(new GradientStop(Mix(c, Colors.White, 0.55), 0));
            fill.GradientStops.Add(new GradientStop(c, 0.5));
            fill.GradientStops.Add(new GradientStop(Mix(c, Colors.Black, 0.32), 1));
            fill.Freeze();
            var sheen = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(120, 255, 255, 255), 0));
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.48));
            sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
            sheen.Freeze();

            var grid = new Grid { Width = size, Height = size };
            Path body = Flat(data, fill, size);
            body.Effect = new DropShadowEffect { Color = c, BlurRadius = size * 0.16, ShadowDepth = 0, Opacity = 0.38 };
            grid.Children.Add(body);
            grid.Children.Add(Flat(data, sheen, size));
            return grid;
        }

        public static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }
    }
}
