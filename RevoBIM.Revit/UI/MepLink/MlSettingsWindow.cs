using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.MepLink;

using TextBox = System.Windows.Controls.TextBox;
using RadioButton = System.Windows.Controls.RadioButton;
using CheckBox = System.Windows.Controls.CheckBox;
using Image = System.Windows.Controls.Image;

namespace RevoBIM.UI.MepLink
{
    /// <summary>
    /// MEP Link settings (port of Link Settings.pushbutton\script.py): the one window in the set. Riser Link, Corner Link and
    /// Centreline Snap open none and read what is saved here, so they can be driven from keyboard shortcuts.
    /// The pyRevit XAML is loaded verbatim; its handlers are wired by name through XamlLoader.
    /// </summary>
    public static class MlSettingsWindow
    {
        private const string Layout = "RevoBIM.UI.MepLink.Layouts.MEPLinkSettings.xaml";

        public static void Show(UIApplication uiapp)
        {
            Dictionary<string, string> values = MlSettings.Load();
            Window window = null;
            Func<string, object> find = name => window.FindName(name);
            Func<string, RadioButton> radio = name => (RadioButton)find(name);
            Func<string, TextBox> box = name => (TextBox)find(name);

            var handlers = new Dictionary<string, Action<object, EventArgs>>
            {
                { "drag_window", (s, a) => { try { window.DragMove(); } catch (Exception) { } } },
                { "close_click", (s, a) => window.Close() },
                { "rj_focus", (s, a) => radio("rj_custom").IsChecked = true },
                { "ct_focus", (s, a) => radio("ct_custom").IsChecked = true },
                {
                    "shortcuts_click", (s, a) => TaskDialog.Show("RevoBIM - Keyboard Shortcuts",
                        "In Revit: View > User Interface > Keyboard Shortcuts.\n\n" +
                        "Search for the three commands (they sit under RevoBIM > Coordination > Model Tools):\n\n" +
                        "    Riser Link\n    Corner Link\n    Centreline Snap\n\n" +
                        "Assign a key to each. They open no window, so the whole tool becomes keys, click, click.")
                },
                {
                    "apply_click", (s, a) =>
                    {
                        double? riser = ReadAngle(radio("rj_90"), radio("rj_45"), box("rj_value"), "Riser Link");
                        if (riser == null) return;
                        double? corner = ReadAngle(radio("ct_90"), radio("ct_45"), box("ct_value"), "Corner Link");
                        if (corner == null) return;
                        string mode = radio("al_z").IsChecked == true ? "z" : radio("al_both").IsChecked == true ? "both" : "xy";
                        string report = radio("rp_always").IsChecked == true ? "always" : radio("rp_never").IsChecked == true ? "never" : "problems";
                        var chosen = new Dictionary<string, string>
                        {
                            { "riser_angle", MlSettings.G(riser.Value) },
                            { "corner_angle", MlSettings.G(corner.Value) },
                            { "align_mode", mode },
                            { "report", report },
                            { "keep_going", ((CheckBox)find("keep_going")).IsChecked == true ? "yes" : "no" },
                        };
                        if (!MlSettings.Save(chosen))
                        {
                            TaskDialog.Show("RevoBIM", "The settings could not be written to\n" + MlSettings.SettingsPath());
                            return;
                        }
                        window.Close();
                    }
                },
            };

            window = XamlLoader.Load<Window>(Layout, handlers);
            try { ((TextBlock)find("version_tb")).Text = "v" + MlSettings.Version; } catch (Exception) { }
            var icon = find("tool_icon") as Image;
            LoadIcon(icon);
            Fill(window, values);
            if (icon != null)
            {
                try { EggHook.Attach(window, () => "dark", icon); } catch (Exception) { }
            }
            RevoChrome.OwnToRevit(window, uiapp);
            window.ShowDialog();
        }

        /// <summary>Icons are decoration, so any failure here is swallowed.</summary>
        private static void LoadIcon(Image image)
        {
            if (image == null) return;
            try
            {
                using (Stream stream = typeof(MlSettingsWindow).Assembly.GetManifestResourceStream("RevoBIM.Resources.MepLinkSettings.icon.png"))
                {
                    if (stream == null) return;
                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.StreamSource = stream;
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    image.Source = bitmap;
                }
            }
            catch (Exception)
            {
            }
        }

        private static void SetAngle(Window window, Dictionary<string, string> values, string key, string prefix, double fallback)
        {
            double angle = MlSettings.Angle(values, key);
            var box = (TextBox)window.FindName(prefix + "_value");
            if (Math.Abs(angle - 90.0) < 0.01)
            {
                ((RadioButton)window.FindName(prefix + "_90")).IsChecked = true;
                box.Text = MlSettings.G(fallback);
            }
            else if (Math.Abs(angle - 45.0) < 0.01)
            {
                ((RadioButton)window.FindName(prefix + "_45")).IsChecked = true;
                box.Text = MlSettings.G(fallback);
            }
            else
            {
                ((RadioButton)window.FindName(prefix + "_custom")).IsChecked = true;
                box.Text = MlSettings.G(angle);
            }
        }

        private static void Fill(Window window, Dictionary<string, string> values)
        {
            SetAngle(window, values, "riser_angle", "rj", 30);
            SetAngle(window, values, "corner_angle", "ct", 45);
            string mode = MlSettings.Get(values, "align_mode");
            ((RadioButton)window.FindName(mode == "z" ? "al_z" : mode == "both" ? "al_both" : "al_xy")).IsChecked = true;
            string report = MlSettings.Get(values, "report");
            ((RadioButton)window.FindName(report == "always" ? "rp_always" : report == "never" ? "rp_never" : "rp_problems")).IsChecked = true;
            ((CheckBox)window.FindName("keep_going")).IsChecked = MlSettings.Get(values, "keep_going") == "yes";
        }

        /// <summary>The chosen angle, rounded to five degrees (bends get set out on site), or null if unusable.</summary>
        private static double? ReadAngle(RadioButton opt90, RadioButton opt45, TextBox box, string label)
        {
            if (opt90.IsChecked == true) return 90.0;
            if (opt45.IsChecked == true) return 45.0;
            double value;
            if (!double.TryParse((box.Text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            {
                TaskDialog.Show("RevoBIM", "The " + label + " custom angle needs to be a number, for example 30.");
                return null;
            }
            if (value <= 0 || value > 90)
            {
                TaskDialog.Show("RevoBIM", "The " + label + " custom angle must be above 0 and no more than 90 degrees, measured from horizontal.");
                return null;
            }
            double rounded = MlSettings.RoundAngle(value);
            if (Math.Abs(rounded - value) > 0.01) box.Text = MlSettings.G(rounded);
            return rounded;
        }
    }
}
