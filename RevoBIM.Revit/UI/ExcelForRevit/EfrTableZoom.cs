// The table's own size (1.21.0), as Pro Sheets has on its tables: - and + in
// the toolbar, the % chip between them back to 100%, Ctrl + mouse wheel over
// the table. Kept in the tool's settings under "grid_scale".
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RevoBIM.Tools.ExcelForRevit;

namespace RevoBIM.UI.ExcelForRevit
{
    /// <summary>
    /// A LayoutTransform on the table's host (the DataGrid with its fill handle
    /// overlay), so the table lays out at the new size, its scroll bars stay
    /// right, and the overlay, placed in host coordinates, scales with it.
    /// </summary>
    internal sealed class EfrTableZoom
    {
        internal const string SettingKey = "grid_scale";

        /// <summary>The sizes - and + step through. 100% is in the list, so a step always lands back on it.</summary>
        internal static readonly double[] Steps = { 0.5, 0.6, 0.7, 0.8, 0.9, 1.0, 1.1, 1.25, 1.4, 1.6, 1.8, 2.0 };

        private readonly FrameworkElement _host;
        private readonly ContentControl _label;

        internal double Scale { get; private set; } = 1.0;

        internal EfrTableZoom(FrameworkElement host, ButtonBase outButton, ContentControl label, ButtonBase inButton)
        {
            _host = host;
            _label = label;
            try
            {
                string saved = Efr.GetString(Efr.LoadSettings(), SettingKey, "1");
                if (double.TryParse(saved, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
                    Scale = Clamp(number);
            }
            catch (Exception)
            {
                Scale = 1.0;
            }
            if (outButton != null) outButton.Click += (s, e) => Step(-1);
            if (inButton != null) inButton.Click += (s, e) => Step(1);
            if (label is ButtonBase reset) reset.Click += (s, e) => Step(0);
            if (host != null) host.PreviewMouseWheel += Wheel;
            Apply();
        }

        internal static double Clamp(double value)
        {
            return Math.Max(Steps[0], Math.Min(Steps[Steps.Length - 1], value));
        }

        /// <summary>Direction 1 bigger, -1 smaller, 0 back to 100%. A size between two steps snaps the way asked; the ends hold.</summary>
        internal static double Next(double value, int direction)
        {
            if (direction == 0) return 1.0;
            if (direction > 0)
            {
                List<double> bigger = Steps.Where(one => one > value + 0.001).ToList();
                return bigger.Count > 0 ? bigger[0] : Steps[Steps.Length - 1];
            }
            List<double> smaller = Steps.Where(one => one < value - 0.001).ToList();
            return smaller.Count > 0 ? smaller[smaller.Count - 1] : Steps[0];
        }

        private void Wheel(object sender, MouseWheelEventArgs args)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || args.Delta == 0) return;
            Step(args.Delta > 0 ? 1 : -1);
            args.Handled = true;
        }

        internal void Step(int direction)
        {
            double next = Next(Scale, direction);
            if (Math.Abs(next - Scale) < 0.001) return;
            Scale = next;
            Apply();
            try
            {
                Efr.SaveSetting(SettingKey, Scale.ToString("F2", CultureInfo.InvariantCulture));
            }
            catch (Exception)
            {
            }
        }

        private void Apply()
        {
            try
            {
                if (_host != null)
                    _host.LayoutTransform = Math.Abs(Scale - 1.0) < 0.001
                        ? Transform.Identity
                        : new ScaleTransform(Scale, Scale);
            }
            catch (Exception)
            {
            }
            if (_label != null)
                _label.Content = string.Format(CultureInfo.InvariantCulture, "{0}%",
                    (int)Math.Round(Scale * 100, MidpointRounding.AwayFromZero));
        }
    }
}
