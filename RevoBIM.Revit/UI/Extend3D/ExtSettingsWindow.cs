using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Xml;
using Autodesk.Revit.UI;
using RevoBIM.Helpers;
using RevoBIM.Tools.Extend3D;
using RevoBIM.Tools.Nudge;

using TextBox = System.Windows.Controls.TextBox;
using RadioButton = System.Windows.Controls.RadioButton;
using CheckBox = System.Windows.Controls.CheckBox;
using Image = System.Windows.Controls.Image;

namespace RevoBIM.UI.Extend3D
{
    /// <summary>
    /// 3D Extend Settings (port of 3D Extend Settings.pushbutton\script.py 4.1.0): drop angles, the tray connect option, the duct
    /// fitting, the end-of-run summary and the keyboard shortcuts of both buttons. Apply saves and keeps the window open; Save saves
    /// and closes. The pyRevit XAML is loaded verbatim; its handlers are wired by name through XamlLoader.
    /// </summary>
    public sealed class ExtSettingsWindow
    {
        private const string Layout = "RevoBIM.UI.Extend3D.Layouts.ExtendConfig.xaml";
        public const string ToolButtonId = "RevoBIM_Extend3D";
        public const string SettingsButtonId = "RevoBIM_Extend3DSettings";
        private const string ToolButton = "3D Extend";
        private const string SettingsButton = "3D Extend Settings";

        private readonly UIApplication uiapp;
        private readonly Window window;

        public static void Show(UIApplication uiapp)
        {
            new ExtSettingsWindow(uiapp).window.ShowDialog();
        }

        private ExtSettingsWindow(UIApplication uiapp)
        {
            this.uiapp = uiapp;
            var handlers = new Dictionary<string, Action<object, EventArgs>>
            {
                { "on_reset", (s, a) => { Load(new ExtValues()); Text("status_label").Text = "Defaults loaded - Apply or Save to keep them."; } },
                { "on_cancel", (s, a) => window.Close() },
                { "on_apply", (s, a) => Commit() },
                { "on_save", (s, a) => { if (Commit()) window.Close(); } },
            };
            window = XamlLoader.Load<Window>(Layout, handlers);
            Text("version_label").Text = "v" + ExtSettings.Version;
            var icon = window.FindName("header_icon") as Image;
            LoadIcon(icon);
            Load(ExtSettings.Read());
            LoadShortcuts();
            if (icon != null)
            {
                try { EggHook.Attach(window, () => "dark", icon); } catch (Exception) { }
            }
            RevoChrome.OwnToRevit(window, uiapp);
        }

        private TextBlock Text(string name) { return (TextBlock)window.FindName(name); }
        private RadioButton Radio(string name) { return (RadioButton)window.FindName(name); }
        private TextBox Box(string name) { return (TextBox)window.FindName(name); }
        private CheckBox Tick(string name) { return (CheckBox)window.FindName(name); }

        private static void LoadIcon(Image image)
        {
            if (image == null) return;
            try
            {
                using (Stream stream = typeof(ExtSettingsWindow).Assembly.GetManifestResourceStream("RevoBIM.Resources.Extend3DSettings.icon.png"))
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

        private void SetAngleRow(double angle, string prefix)
        {
            if (Math.Abs(angle - 90.0) < 0.001)
            {
                Radio(prefix + "_90_rb").IsChecked = true;
                Box(prefix + "_custom_tb").Text = "60";
            }
            else if (Math.Abs(angle - 45.0) < 0.001)
            {
                Radio(prefix + "_45_rb").IsChecked = true;
                Box(prefix + "_custom_tb").Text = "60";
            }
            else
            {
                Radio(prefix + "_custom_rb").IsChecked = true;
                Box(prefix + "_custom_tb").Text = ExtSettings.G(angle);
            }
        }

        private double ReadAngleRow(string prefix, double fallback)
        {
            if (Radio(prefix + "_45_rb").IsChecked == true) return 45.0;
            if (Radio(prefix + "_custom_rb").IsChecked == true) return ExtSettings.ClampAngle(Box(prefix + "_custom_tb").Text, fallback);
            return 90.0;
        }

        private void Load(ExtValues values)
        {
            SetAngleRow(values.TrayAngle, "tray");
            Tick("tray_connect_cb").IsChecked = values.TrayConnect;
            SetAngleRow(values.PipeAngle, "pipe");
            SetAngleRow(values.DuctAngle, "duct");
            if (values.DuctFitting == "tee") Radio("duct_tee_rb").IsChecked = true;
            else Radio("duct_tap_rb").IsChecked = true;
            Tick("show_report_cb").IsChecked = values.ShowReport;
            Text("path_label").Text = ExtSettings.SettingsFile();
            Text("status_label").Text = "";
        }

        private ExtValues Gather()
        {
            return new ExtValues
            {
                TrayAngle = ReadAngleRow("tray", ExtSettings.DefaultTrayAngle),
                TrayConnect = Tick("tray_connect_cb").IsChecked == true,
                PipeAngle = ReadAngleRow("pipe", ExtSettings.DefaultPipeAngle),
                DuctAngle = ReadAngleRow("duct", ExtSettings.DefaultDuctAngle),
                DuctFitting = Radio("duct_tee_rb").IsChecked == true ? "tee" : "tap",
                ShowReport = Tick("show_report_cb").IsChecked == true,
            };
        }

        private NudgeShortcuts OpenShortcuts()
        {
            try { return NudgeShortcuts.Open(uiapp.Application.VersionName); } catch (Exception) { return null; }
        }

        /// <summary>The current shortcuts of both buttons, from Revit's KeyboardShortcuts.xml.</summary>
        private void LoadShortcuts()
        {
            NudgeShortcuts file = OpenShortcuts();
            XmlElement tool = file?.Find(ToolButtonId, ToolButton);
            XmlElement settings = file?.Find(SettingsButtonId, SettingsButton);
            Box("sc_tool_tb").Text = NudgeShortcuts.GetKeys(tool);
            Box("sc_settings_tb").Text = NudgeShortcuts.GetKeys(settings);
            Text("id_label").Text = tool != null
                ? "Ribbon id: " + tool.GetAttribute("CommandId")
                : "Revit has no shortcut entry for 3D Extend yet - open Revit's Keyboard Shortcuts dialog once and press OK, then set a shortcut here.";
        }

        /// <summary>Writes both shortcuts into Revit's file. A keystroke another command already holds is refused.</summary>
        private bool WriteShortcuts(string toolKeys, string settingsKeys, out string note)
        {
            NudgeShortcuts file = OpenShortcuts();
            if (file == null)
            {
                note = "there is no KeyboardShortcuts.xml yet - open Revit's Keyboard Shortcuts dialog and press OK once, then try again";
                return false;
            }
            var wanted = new[]
            {
                Tuple.Create(ToolButtonId, ToolButton, (toolKeys ?? "").Trim()),
                Tuple.Create(SettingsButtonId, SettingsButton, (settingsKeys ?? "").Trim()),
            };
            var items = wanted.Select(w => file.Find(w.Item1, w.Item2)).ToArray();
            var missing = new List<string>();
            for (int i = 0; i < wanted.Length; i++)
                if (items[i] == null && wanted[i].Item3.Length > 0) missing.Add(wanted[i].Item2);
            if (missing.Count > 0)
            {
                note = "Revit has no entry for " + string.Join(" and ", missing) + " yet. Open Revit's Keyboard Shortcuts dialog once and press OK, then try again";
                return false;
            }
            var ownIds = new HashSet<string>(items.Where(x => x != null).Select(x => x.GetAttribute("CommandId")));
            for (int i = 0; i < wanted.Length; i++)
            {
                if (wanted[i].Item3.Length == 0 || items[i] == null) continue;
                foreach (string clash in file.Clashes(wanted[i].Item3, items[i]))
                {
                    // the other button of this pair does not count as a clash
                    XmlElement holder = items.FirstOrDefault(x => x != null && x.GetAttribute("CommandName") == clash);
                    if (holder != null && ownIds.Contains(holder.GetAttribute("CommandId"))) continue;
                    note = wanted[i].Item3.ToUpperInvariant() + " is already used by \"" + clash + "\"";
                    return false;
                }
            }
            for (int i = 0; i < wanted.Length; i++)
                if (items[i] != null) NudgeShortcuts.SetKeys(items[i], wanted[i].Item3);
            if (!file.Save())
            {
                note = "could not write Revit's shortcut file";
                return false;
            }
            note = "written, restart Revit for them to take effect";
            return true;
        }

        private bool Commit()
        {
            string problem = ExtSettings.Write(Gather());
            if (problem != null)
            {
                Text("status_label").Text = "Could not save: " + problem;
                return false;
            }
            // read straight back off disk, so what you see is what 3D Extend will actually pick up on its next run
            ExtValues stored = ExtSettings.Read();
            Load(stored);
            string message = "Saved. Tray " + ExtSettings.G(stored.TrayAngle) + " deg, connect " + (stored.TrayConnect ? "on" : "off") +
                             ". Pipes " + ExtSettings.G(stored.PipeAngle) + " deg. Ducts " + ExtSettings.G(stored.DuctAngle) + " deg, " +
                             (stored.DuctFitting == "tee" ? "tee" : "shoe") + ".";
            if ((Box("sc_tool_tb").Text ?? "").Trim().Length > 0 || (Box("sc_settings_tb").Text ?? "").Trim().Length > 0)
            {
                string note;
                bool ok = WriteShortcuts(Box("sc_tool_tb").Text, Box("sc_settings_tb").Text, out note);
                message += "\nShortcuts " + (ok ? "set" : "NOT set") + ": " + note;
                LoadShortcuts();
            }
            Text("status_label").Text = message;
            return true;
        }
    }
}
