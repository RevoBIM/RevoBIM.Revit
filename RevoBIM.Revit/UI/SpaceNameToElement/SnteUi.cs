using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RevoBIM.Helpers;
using RevoBIM.Tools.SpaceNameToElement;

using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace RevoBIM.UI.SpaceNameToElement
{
    /// <summary>
    /// The tool's chrome configuration and palettes. The pyRevit tool had its own grey palette (theme.py); this port uses
    /// the house palettes shared with Circuit Manager and the other RevoBIM tools: dark is Revit's own dark theme, and
    /// the chip cycles Auto (follows Revit's canvas), Dark, Light.
    /// </summary>
    internal static class SnteUi
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "TitleBg", "#222933" }, { "BodyBg", "#3C4454" }, { "FieldBg", "#2D3441" },
            { "ToolbarBg", "#1B1F24" }, { "HeadingBg", "#323C48" }, { "CardBg", "#343C4A" },
            { "HoverBg", "#444E5E" }, { "PressBg", "#323C48" }, { "SelBg", "#3A7392" },
            { "Edge", "#515C6B" }, { "FrameEdge", "#5A6372" },
            { "Text", "#EEF0F4" }, { "Muted", "#A4AAB1" }, { "Hint", "#7B8290" },
            { "Blue", "#5AAEEB" }, { "Orange", "#E8912D" }, { "Green", "#3FA75A" },
            { "GreenHover", "#4EC06D" }, { "Red", "#D9534F" }, { "OnAccent", "#FFFFFF" },
            { "ButtonBg", "#46505F" }, { "ButtonHover", "#55606F" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "TitleBg", "#E4E7EB" }, { "BodyBg", "#F3F4F6" }, { "FieldBg", "#FFFFFF" },
            { "ToolbarBg", "#EAECEF" }, { "HeadingBg", "#E1E5EA" }, { "CardBg", "#FFFFFF" },
            { "HoverBg", "#E3E8EE" }, { "PressBg", "#D2D9E1" }, { "SelBg", "#BFDCF4" },
            { "Edge", "#C5CAD1" }, { "FrameEdge", "#AEB4BC" },
            { "Text", "#1E2329" }, { "Muted", "#5F6670" }, { "Hint", "#8A9099" },
            { "Blue", "#1B72BE" }, { "Orange", "#B96A12" }, { "Green", "#2E8546" },
            { "GreenHover", "#379A52" }, { "Red", "#C0392B" }, { "OnAccent", "#FFFFFF" },
            { "ButtonBg", "#E1E5EA" }, { "ButtonHover", "#D2D9E1" },
        };

        public const string IconResource = "RevoBIM.Resources.SpaceNameToElement.icon.png";

        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.SpaceNameToElement.Layouts.",
            IconResource = IconResource,
            Version = SnteCore.Version,
            ThemeSetting = () =>
            {
                string s = SnteSettings.Get("theme");
                return s == "dark" || s == "light" ? s : "follow";
            },
            SetThemeSetting = s => SnteSettings.Set("theme", s),
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = SnteLog.Write,
        };
    }

    /// <summary>A message or confirm box in the house chrome (SnteMessage.xaml). Secondary dialog: no logo easter egg.</summary>
    internal sealed class SnteMessageWindow : ThemedWindow
    {
        private bool result;

        public SnteMessageWindow(ThemedWindow owner, string title, string body, bool confirm, string yesText, string noText)
            : base(SnteUi.Config, "Message.xaml", owner)
        {
            LoadIcon(Find<Image>("msg_icon"), SnteUi.IconResource);
            SetText("title_text", title);
            var bodyBox = Find<TextBox>("body_text");
            if (bodyBox != null) bodyBox.Text = body;
            var panel = Find<Panel>("buttons_panel");
            if (confirm) panel.Children.Add(MakeButton(noText, null, false));
            panel.Children.Add(MakeButton(yesText, "GreenBtn", true));
        }

        private Button MakeButton(string label, string style, bool yes)
        {
            var btn = new Button { Content = new TextBlock { Text = label }, Margin = new Thickness(8, 0, 0, 0), MinWidth = 90 };
            if (style != null) btn.SetResourceReference(FrameworkElement.StyleProperty, style);
            if (yes) btn.IsDefault = true;
            btn.Click += (s, a) =>
            {
                result = yes;
                Win.Close();
            };
            return btn;
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key != Key.Escape) return;
            result = false;
            Win.Close();
            args.Handled = true;
        }

        public bool ShowModal()
        {
            Win.ShowDialog();
            return result;
        }
    }

    internal static class SnteDialogs
    {
        public static void Alert(ThemedWindow owner, string title, string body)
        {
            new SnteMessageWindow(owner, title, body, false, "OK", null).ShowModal();
        }

        public static bool Confirm(ThemedWindow owner, string title, string body, string yesText, string noText)
        {
            return new SnteMessageWindow(owner, title, body, true, yesText, noText).ShowModal();
        }

        /// <summary>Revit's own dialog, for when the themed one cannot be shown: a silent "no" looks like a broken button.</summary>
        public static bool RevitConfirm(string body)
        {
            try
            {
                var dialog = new Autodesk.Revit.UI.TaskDialog("RevoBIM - Space Name To Element")
                {
                    MainInstruction = "Run the transfer?",
                    MainContent = body,
                    CommonButtons = Autodesk.Revit.UI.TaskDialogCommonButtons.Yes | Autodesk.Revit.UI.TaskDialogCommonButtons.No,
                };
                return dialog.Show() == Autodesk.Revit.UI.TaskDialogResult.Yes;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
