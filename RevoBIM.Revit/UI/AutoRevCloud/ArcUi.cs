using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RevoBIM.Helpers;
using RevoBIM.Tools.AutoRevCloud;

using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Visibility = System.Windows.Visibility;

namespace RevoBIM.UI.AutoRevCloud
{
    /// <summary>
    /// The tool's chrome configuration and palettes. The pyRevit tool had its own palette; this port uses the house
    /// palettes shared with the other RevoBIM tools: dark is Revit's own dark theme, and the chip cycles Auto (follows
    /// Revit's canvas), Dark, Light.
    /// </summary>
    internal static class ArcUi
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

        public const string IconResource = "RevoBIM.Resources.AutoRevCloud.icon.png";
        public const string Title = "Auto RevCloud";

        public static readonly ChromeConfig Config = new ChromeConfig
        {
            LayoutPrefix = "RevoBIM.UI.AutoRevCloud.Layouts.",
            IconResource = IconResource,
            Version = ArcCore.Version,
            ThemeSetting = () =>
            {
                // the pyRevit tool wrote "auto" here: anything that is not dark or light follows Revit
                string s = ArcSettings.Get("theme");
                return s == "dark" || s == "light" ? s : "follow";
            },
            SetThemeSetting = s =>
            {
                ArcSettings.Set("theme", s);
                ArcSettings.Save();
            },
            Palette = resolved => resolved == "light" ? Light : Dark,
            Log = ArcLog.Write,
        };
    }

    /// <summary>One view in the main window's list, with what the last run found in it.</summary>
    public sealed class ArcViewRow : INotifyPropertyChanged
    {
        private string status = "";
        private string tone = "muted";

        public ArcViewInfo Info { get; private set; }
        public long Id { get { return Info.Id; } }
        public string Sheet { get { return Info.Sheet; } }
        public string Name { get { return Info.Name; } }
        public string Kind { get { return Info.Kind; } }

        public ArcViewRow(ArcViewInfo info)
        {
            Info = info;
        }

        public string Status
        {
            get { return status; }
            set
            {
                if (status == value) return;
                status = value;
                Raise("Status");
            }
        }

        /// <summary>muted, green, orange or red.</summary>
        public string Tone
        {
            get { return tone; }
            set
            {
                if (tone == value) return;
                tone = value;
                Raise("Tone");
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void Raise(string name)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }
    }

    /// <summary>One row of a tick list.</summary>
    public sealed class ArcPickRow : INotifyPropertyChanged
    {
        private bool isChecked;

        public string Label { get; set; }
        public string Detail { get; set; }
        public object Tag { get; set; }

        public ArcPickRow(string label, string detail, object tag, bool ticked = false)
        {
            Label = label ?? "";
            Detail = detail ?? "";
            Tag = tag;
            isChecked = ticked;
        }

        public bool Checked
        {
            get { return isChecked; }
            set
            {
                if (isChecked == value) return;
                isChecked = value;
                PropertyChangedEventHandler handler = PropertyChanged;
                if (handler != null) handler(this, new PropertyChangedEventArgs("Checked"));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
    }

    /// <summary>A message or confirm box in the house chrome (Message.xaml). Secondary dialog: no logo easter egg.</summary>
    internal sealed class ArcMessageWindow : ThemedWindow
    {
        private bool result;

        public ArcMessageWindow(ThemedWindow owner, string title, string body, bool confirm, string yesText, string noText)
            : base(ArcUi.Config, "Message.xaml", owner)
        {
            LoadIcon(Find<Image>("msg_icon"), ArcUi.IconResource);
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

    internal static class ArcDialogs
    {
        public static void Alert(ThemedWindow owner, string title, string body)
        {
            try
            {
                new ArcMessageWindow(owner, title, body, false, "OK", null).ShowModal();
            }
            catch (Exception err)
            {
                // the themed box could not be shown: Revit's own, so the message is not lost
                ArcLog.Write("alert: themed dialog failed (" + err.Message + "), using Revit's");
                try
                {
                    new Autodesk.Revit.UI.TaskDialog("RevoBIM - " + ArcUi.Title) { MainInstruction = title, MainContent = body }.Show();
                }
                catch (Exception)
                {
                }
            }
        }

        public static bool Confirm(ThemedWindow owner, string title, string body, string yesText, string noText)
        {
            try
            {
                return new ArcMessageWindow(owner, title, body, true, yesText, noText).ShowModal();
            }
            catch (Exception err)
            {
                ArcLog.Write("confirm: themed dialog failed (" + err.Message + "), using Revit's");
                try
                {
                    var dialog = new Autodesk.Revit.UI.TaskDialog("RevoBIM - " + ArcUi.Title)
                    {
                        MainInstruction = title,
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

    /// <summary>
    /// A tick list with a search box (Picker.xaml): sheets, views or categories. Clicking anywhere on a row ticks it.
    /// All and None act on the rows the search shows. Secondary dialog: no logo easter egg.
    /// </summary>
    internal sealed class ArcPickWindow : ThemedWindow
    {
        private readonly List<ArcPickRow> rows;
        private readonly ListBox list;
        private readonly TextBox search;
        private readonly TextBlock count;
        private List<ArcPickRow> shown;
        private bool accepted, toggling;

        /// <param name="extraText">An optional third button beside All and None, e.g. "MEP defaults".</param>
        /// <param name="extra">What it does to the rows.</param>
        public ArcPickWindow(ThemedWindow owner, string title, string hint, List<ArcPickRow> rows, string okText,
                             string extraText = null, Action<List<ArcPickRow>> extra = null)
            : base(ArcUi.Config, "Picker.xaml", owner)
        {
            this.rows = rows;
            shown = rows;
            LoadIcon(Find<Image>("msg_icon"), ArcUi.IconResource);
            SetText("title_text", title);
            SetText("hint_text", hint);
            SetText("ok_text", okText);
            list = Find<ListBox>("list");
            search = Find<TextBox>("search_tb");
            count = Find<TextBlock>("count_text");

            list.ItemsSource = shown;
            foreach (ArcPickRow row in rows) row.PropertyChanged += (s, a) => Count();

            // a click on the row's text ticks it; a click on the box itself never reaches the selection
            list.SelectionChanged += (s, a) =>
            {
                if (toggling) return;
                var row = list.SelectedItem as ArcPickRow;
                if (row == null) return;
                toggling = true;
                try
                {
                    row.Checked = !row.Checked;
                    list.SelectedItem = null;
                }
                finally
                {
                    toggling = false;
                }
            };

            var later = new TypingDelay(Filter);
            search.TextChanged += (s, a) => later.Poke();
            Find<Button>("all_btn").Click += (s, a) => SetShown(true);
            Find<Button>("none_btn").Click += (s, a) => SetShown(false);
            var extraBtn = Find<Button>("extra_btn");
            if (extraText != null && extra != null && extraBtn != null)
            {
                SetText("extra_text", extraText);
                extraBtn.Visibility = Visibility.Visible;
                extraBtn.Click += (s, a) => extra(this.rows);
            }
            Find<Button>("ok_btn").Click += (s, a) =>
            {
                accepted = true;
                Win.Close();
            };
            Find<Button>("cancel_btn").Click += (s, a) => Win.Close();
            Win.Loaded += (s, a) => search.Focus();
            Count();
        }

        private void Filter()
        {
            string term = (search.Text ?? "").Trim();
            shown = term.Length == 0
                ? rows
                : rows.Where(r => RevoChrome.MatchesText(r.Label, term) || RevoChrome.MatchesText(r.Detail, term)).ToList();
            list.ItemsSource = shown;
            Count();
        }

        private void SetShown(bool value)
        {
            foreach (ArcPickRow row in shown) row.Checked = value;
        }

        private void Count()
        {
            int ticked = rows.Count(r => r.Checked);
            count.Text = ticked + " of " + rows.Count + " ticked" + (shown.Count < rows.Count ? ", " + shown.Count + " shown" : "");
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key == Key.Escape)
            {
                Win.Close();
                args.Handled = true;
            }
            else if (key == Key.Enter)
            {
                accepted = true;
                Win.Close();
                args.Handled = true;
            }
        }

        /// <summary>True when OK was pressed. The rows carry the ticks either way: read them only on true.</summary>
        public bool ShowModal()
        {
            Win.ShowDialog();
            return accepted;
        }
    }

    /// <summary>The fields of a new revision (NewRevision.xaml). Secondary dialog: no logo easter egg.</summary>
    internal sealed class ArcRevisionWindow : ThemedWindow
    {
        private readonly TextBox desc, date, by, to;
        private bool accepted;

        public string Description { get { return (desc.Text ?? "").Trim(); } }
        public string Date { get { return (date.Text ?? "").Trim(); } }
        public string IssuedBy { get { return (by.Text ?? "").Trim(); } }
        public string IssuedTo { get { return (to.Text ?? "").Trim(); } }

        public ArcRevisionWindow(ThemedWindow owner, string dateText)
            : base(ArcUi.Config, "NewRevision.xaml", owner)
        {
            LoadIcon(Find<Image>("msg_icon"), ArcUi.IconResource);
            desc = Find<TextBox>("desc_tb");
            date = Find<TextBox>("date_tb");
            by = Find<TextBox>("by_tb");
            to = Find<TextBox>("to_tb");
            date.Text = dateText ?? "";
            Find<Button>("ok_btn").Click += (s, a) => Accept();
            Find<Button>("cancel_btn").Click += (s, a) => Win.Close();
            Win.Loaded += (s, a) => desc.Focus();
        }

        private void Accept()
        {
            accepted = true;
            Win.Close();
        }

        protected override void OnKey(KeyEventArgs args, Key key, bool ctrl, bool shift)
        {
            if (key == Key.Escape)
            {
                Win.Close();
                args.Handled = true;
            }
            else if (key == Key.Enter)
            {
                Accept();
                args.Handled = true;
            }
        }

        public bool ShowModal()
        {
            Win.ShowDialog();
            return accepted;
        }
    }
}
