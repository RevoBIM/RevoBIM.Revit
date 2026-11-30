using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RevoBIM.Tools.ModelCleanup;

namespace RevoBIM.Tools.Extend3D
{
    /// <summary>The 3D Extend settings, as read by both buttons.</summary>
    public sealed class ExtValues
    {
        public double TrayAngle = ExtSettings.DefaultTrayAngle;
        public bool TrayConnect = ExtSettings.DefaultTrayConnect;
        public double PipeAngle = ExtSettings.DefaultPipeAngle;
        public double DuctAngle = ExtSettings.DefaultDuctAngle;
        public string DuctFitting = ExtSettings.DefaultDuctFitting;    // 'tap' for a shoe, 'tee' to break and tee
        public bool ShowReport = ExtSettings.DefaultShowReport;

        public string Describe()
        {
            return "tray_angle=" + ExtSettings.G(TrayAngle) + " tray_connect=" + TrayConnect + " pipe_angle=" + ExtSettings.G(PipeAngle) +
                   " duct_angle=" + ExtSettings.G(DuctAngle) + " duct_fitting=" + DuctFitting + " show_report=" + ShowReport;
        }
    }

    /// <summary>
    /// 3D Extend - version and settings (port of the settings part of both 3D Extend scripts, 4.1.0). JSON at
    /// %APPDATA%\RevoBIM PY\3d_extend_settings.json, shared with the pyRevit version.
    /// </summary>
    public static class ExtSettings
    {
        public const string Version = "4.1.1";

        public const double DefaultTrayAngle = 90.0;
        public const bool DefaultTrayConnect = true;
        public const double DefaultPipeAngle = 90.0;
        public const double DefaultDuctAngle = 90.0;
        public const string DefaultDuctFitting = "tap";
        public const bool DefaultShowReport = false;

        public static string SettingsDir()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RevoBIM PY");
        }

        public static string SettingsFile() { return Path.Combine(SettingsDir(), "3d_extend_settings.json"); }
        public static string DebugPath() { return Path.Combine(Helpers.RevoBuild.DataDir(), "3d_extend_debug.txt"); }
        public static string ErrorPath() { return Path.Combine(Helpers.RevoBuild.DataDir(), "3d_extend_last_error.txt"); }

        public static string G(double value) { return value.ToString("0.#####", CultureInfo.InvariantCulture); }

        public static double ClampAngle(object value, double fallback)
        {
            double number;
            if (value is double) number = (double)value;
            else if (value is bool) number = (bool)value ? 1.0 : 0.0;
            else if (value == null || !double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture).Trim(), NumberStyles.Float,
                                                         CultureInfo.InvariantCulture, out number))
                return fallback;
            if (double.IsNaN(number)) return fallback;
            return Math.Min(90.0, Math.Max(5.0, number));
        }

        /// <summary>Python's bool(): false for false, 0, "", null.</summary>
        private static bool Truthy(object value, bool fallback)
        {
            if (value == null) return false;
            if (value is bool) return (bool)value;
            if (value is double) return (double)value != 0.0;
            if (value is string) return ((string)value).Length > 0;
            return fallback;
        }

        public static ExtValues Read()
        {
            Dictionary<string, object> data = null;
            try
            {
                if (File.Exists(SettingsFile())) data = McuJson.Loads(File.ReadAllText(SettingsFile(), Encoding.UTF8)) as Dictionary<string, object>;
            }
            catch (Exception)
            {
                data = null;
            }
            data = data ?? new Dictionary<string, object>();
            Func<string, object, object> get = (key, fallback) => data.ContainsKey(key) ? data[key] : fallback;
            object fitting = get("duct_fitting", null);
            return new ExtValues
            {
                TrayAngle = ClampAngle(get("tray_angle", DefaultTrayAngle), DefaultTrayAngle),
                TrayConnect = Truthy(get("tray_connect", DefaultTrayConnect), DefaultTrayConnect),
                PipeAngle = ClampAngle(get("pipe_angle", DefaultPipeAngle), DefaultPipeAngle),
                DuctAngle = ClampAngle(get("duct_angle", DefaultDuctAngle), DefaultDuctAngle),
                DuctFitting = (fitting as string) == "tee" ? "tee" : DefaultDuctFitting,
                ShowReport = Truthy(get("show_report", DefaultShowReport), DefaultShowReport),
            };
        }

        /// <summary>Null on success, or the error text so the window can show it.</summary>
        public static string Write(ExtValues values)
        {
            try
            {
                Directory.CreateDirectory(SettingsDir());
                Func<double, string> num = v => v.ToString("0.0###########", CultureInfo.InvariantCulture);
                string text = "{\n" +
                              "  \"duct_angle\": " + num(values.DuctAngle) + ",\n" +
                              "  \"duct_fitting\": \"" + (values.DuctFitting == "tee" ? "tee" : "tap") + "\",\n" +
                              "  \"pipe_angle\": " + num(values.PipeAngle) + ",\n" +
                              "  \"show_report\": " + (values.ShowReport ? "true" : "false") + ",\n" +
                              "  \"tray_angle\": " + num(values.TrayAngle) + ",\n" +
                              "  \"tray_connect\": " + (values.TrayConnect ? "true" : "false") + "\n" +
                              "}";
                File.WriteAllText(SettingsFile(), text, new UTF8Encoding(false));
                return null;
            }
            catch (Exception err)
            {
                return err.Message;
            }
        }
    }
}
