using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using RevoBIM.Helpers;
using RevoBIM.Tools.SchematicBuilder;

namespace RevoBIM.UI.SchematicBuilder
{
    /// <summary>The tool's chrome configuration, the house palettes and the settings every window shares.</summary>
    internal static class SbUi
    {
        private static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "TitleBg", "#222933" }, { "BodyBg", "#3C4454" }, { "FieldBg", "#2D3441" },
            { "ToolbarBg", "#1B1F24" }, { "HeadingBg", "#323C48" }, { "CardBg", "#343C4A" },
            { "HoverBg", "#444E5E" }, { "PressBg", "#323C48" }, { "SelBg", "#3A7392" },
            { "Edge", "#515C6B" }, { "FrameEdge", "#5A6372" },
            { "Text", "#EEF0F4" }, { "Muted", "#A4AAB1" }, { "Hint", "#7B8290" },
            { "Blue", "#5AAEEB" }, { "Orange", "#E8912D" }, { "Green", "#3FA75A" },
            { "GreenHover", "#4EC06D" }, { "Red", "#D9534F" }, { "OnAccent", "#FFFFFF" }, { "Purple", "#B48EF0" }, { "Teal", "#3FC1C9" },
            { "ButtonBg", "#46505F" }, { "ButtonHover", "#55606F" },
        };

        private static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "TitleBg", "#E4E7EB" }, { "BodyBg", "#F3F4F6" }, { "FieldBg", "#FFFFFF" },
            { "ToolbarBg", "#EAECEF" }, { "HeadingBg", "#E1E5EA" }, { "CardBg", "#F7F8FA" },
            { "HoverBg", "#E3E8EE" }, { "PressBg", "#D2D9E1" }, { "SelBg", "#BFDCF4" },
            { "Edge", "#C5CAD1" }, { "FrameEdge", "#AEB4BC" },
            { "Text", "#1E2329" }, { "Muted", "#5F6670" }, { "Hint", "#8A9099" },
            { "Blue", "#1B72BE" }, { "Orange", "#B96A12" }, { "Green", "#2E8546" },
            { "GreenHover", "#379A52" }, { "Red", "#C0392B" }, { "OnAccent", "#FFFFFF" }, { "Purple", "#7A4FC4" }, { "Teal", "#17858C" },
            { "ButtonBg", "#E1E5EA" }, { "ButtonHover", "#D2D9E1" },
        };

        public const string IconResource = "RevoBIM.Resources.SchematicBuilder.icon.png";
        public const string None = "(none)";

        private static SbSettings settings;

        /// <summary>The settings in memory: read from disk the first time, then shared by every window of the tool.</summary>
        public static SbSettings Settings
        {
            get { return settings ?? (settings = SbLogic.LoadSettings()); }
        }

        /// <summary>Reads the file again (the tool was opened afresh; the pyRevit tool may have written to it meanwhile).</summary>
        public static void Reload()
        {
            settings = SbLogic.LoadSettings();
        }

        public static void Save()
        {
            if (!SbLogic.SaveSettings(Settings)) SbLogic.Log("settings: could not be written to " + SbLogic.SettingsFile());
        }

        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.SchematicBuilder.Layouts.",
            IconResource = IconResource,
            Version = SbLogic.Version,
            ThemeSetting = () =>
            {
                string s = Settings.Get("theme");
                return s == "dark" || s == "light" ? s : "follow";
            },
            SetThemeSetting = s =>
            {
                Settings.Set("theme", s);
                Save();
            },
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = SbLogic.Log,
        };
    }

    /// <summary>The base of a row shown in a table: WPF is told when a property changes.</summary>
    public abstract class SbRowBase : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Notify(params string[] names)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler == null) return;
            foreach (string name in names) handler(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>
    /// A secondary window on the shared shell (Dialog.xaml): the header and footer are the shell's, the body is its own
    /// layout file (or built in code). Modal; Escape cancels. Secondary dialog: no logo easter egg.
    /// </summary>
    internal class SbDialog : ThemedWindow
    {
        protected readonly FrameworkElement Body;
        protected readonly Grid Host;
        protected bool Accepted;

        public SbDialog(ThemedWindow owner, string title, string bodyFile, double width, double height)
            : base(SbUi.Config, "Dialog.xaml", owner)
        {
            LoadIcon(Find<Image>("msg_icon"), SbUi.IconResource);
            SetText("tool_text", "Schematic Builder  -  " + title);
            Win.Title = "RevoBIM - Schematic Builder - " + title;
            Rect area = SystemParameters.WorkArea;
            Win.Width = Math.Min(width, area.Width - 40);
            Win.Height = Math.Min(height, area.Height - 40);
            Host = Find<Grid>("body");
            if (bodyFile != null)
            {
                Body = (FrameworkElement)XamlReader.Parse(ReadResource(SbUi.Config.LayoutPrefix + bodyFile));
                Host.Children.Add(Body);
            }
        }

        /// <summary>A named element of the body layout (it has its own name scope).</summary>
        protected T Part<T>(string name) where T : class
        {
            return Body == null ? null : Body.FindName(name) as T;
        }

        protected Button AddButton(string label, string style, Action click, bool isDefault = false)
        {
            var btn = new Button { Content = new TextBlock { Text = label }, Margin = new Thickness(8, 0, 0, 0), MinWidth = 92, Padding = new Thickness(14, 6, 14, 6) };
            if (style != null) btn.SetResourceReference(FrameworkElement.StyleProperty, style);
            btn.IsDefault = isDefault;
            btn.Click += (s, a) => click();
            Find<Panel>("buttons_panel").Children.Add(btn);
            return btn;
        }

        protected void Note(string text)
        {
            SetText("foot_note", text);
        }

        protected void Accept()
        {
            Accepted = true;
            Win.Close();
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key != Key.Escape) return;
            Accepted = false;
            Win.Close();
            args.Handled = true;
        }

        public bool ShowModal()
        {
            Win.ShowDialog();
            return Accepted;
        }
    }

    /// <summary>A message, confirm or result box in the house chrome (Message.xaml). Secondary dialog: no logo easter egg.</summary>
    internal sealed class SbMessageWindow : ThemedWindow
    {
        private bool result;

        public SbMessageWindow(ThemedWindow owner, string title, string body, bool confirm, string yesText, string noText, string titleBrush)
            : base(SbUi.Config, "Message.xaml", owner)
        {
            LoadIcon(Find<Image>("msg_icon"), SbUi.IconResource);
            SetText("title_text", title);
            var titleBlock = Find<TextBlock>("title_text");
            if (titleBlock != null && titleBrush != null) titleBlock.SetResourceReference(TextBlock.ForegroundProperty, titleBrush);
            var bodyBox = Find<TextBox>("body_text");
            if (bodyBox != null) bodyBox.Text = body ?? "";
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

        /// <summary>Shown without blocking Revit or the tool: a build's result can stay up beside the new view.</summary>
        public void ShowModeless()
        {
            Win.Show();
        }
    }

    internal static class SbDialogs
    {
        public static void Alert(ThemedWindow owner, string title, string body, string titleBrush = null)
        {
            new SbMessageWindow(owner, title, body, false, "OK", null, titleBrush).ShowModal();
        }

        public static bool Confirm(ThemedWindow owner, string title, string body, string yesText, string noText)
        {
            return new SbMessageWindow(owner, title, body, true, yesText, noText, null).ShowModal();
        }

        public static void Result(ThemedWindow owner, string title, string body, string titleBrush)
        {
            new SbMessageWindow(owner, title, body, false, "Close", null, titleBrush).ShowModeless();
        }
    }
}
