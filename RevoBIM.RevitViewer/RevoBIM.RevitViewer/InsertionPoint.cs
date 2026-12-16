using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using RevoBIM.IfcConverter;

namespace RevoBIM.RevitViewer
{
    /// <summary>Asks how appended models are lined up with the first one.</summary>
    internal static class InsertionPoint
    {
        /// <summary>Automatic is only for models the app was started with, where nobody is asked: shared coordinates, unless those put a model far off.</summary>
        internal const int Automatic = 0, Shared = 1, Origin = 2;
        private const string Remembered = "insertion point";

        internal static string Name(int way) { return way == Shared ? "Shared coordinates" : way == Origin ? "Origin to origin" : "Automatic"; }

        /// <summary>The one chosen, or -1 for Cancel. now: what they have at present, if anything.</summary>
        internal static int Ask(Window owner, ICollection<string> files, string first, int now = Automatic)
        {
            int answer = -1;
            Window window = Make(files, first, now, way => answer = way);
            window.Owner = owner;
            window.ShowDialog();
            if (answer > 0) Settings.Set(Remembered, Name(answer));
            return answer;
        }

        internal static Window Make(ICollection<string> files, string first, int now, Action<int> chosen)
        {
            if (now == Automatic) now = Settings.Get(Remembered) == Name(Shared) ? Shared : Origin;
            var window = new Window { Title = "RevoBIM " + Settings.Title, Width = 540, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                                      WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), FontSize = 12.5 };
            var panel = new StackPanel { Margin = new Thickness(18, 14, 18, 16) };
            panel.Children.Add(new TextBlock { Text = "Insertion point", FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
            string names = string.Join("\n", files.Take(6).Select(Path.GetFileName)) + (files.Count > 6 ? "\nand " + (files.Count - 6) + " more" : "");
            panel.Children.Add(new TextBlock { Text = names, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
            RadioButton One(int way, string what)
            {
                var button = new RadioButton { Content = Name(way), FontWeight = FontWeights.SemiBold, IsChecked = way == now, GroupName = "insertion" };
                var text = new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(26, 3, 0, 12) };
                text.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                text.MouseLeftButtonUp += (s, e) => button.IsChecked = true;
                panel.Children.Add(button);
                panel.Children.Add(text);
                return button;
            }
            string to = first.Length > 0 ? Path.GetFileName(first) : "the first model";
            One(Origin, "Its internal origin goes on the internal origin of " + to + ".");
            RadioButton shared = One(Shared, "It goes where its shared coordinates say it is beside " + to + ", turned to the same true north.");
            var note = new TextBlock { Text = "An IFC or NWC has one set of coordinates: the one chosen when it was exported. If that was shared coordinates, choose Shared coordinates here.", TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(note);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            Button Add(string text, string style)
            {
                var button = new Button { Content = text, MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
                button.SetResourceReference(FrameworkElement.StyleProperty, style);
                buttons.Children.Add(button);
                return button;
            }
            Add("Cancel", "BaseButton").IsCancel = true;
            Button accept = Add("OK", "GreenButton");
            accept.IsDefault = true;
            accept.Click += (s, e) => { chosen(shared.IsChecked == true ? Shared : Origin); window.Close(); };
            panel.Children.Add(buttons);
            window.Content = panel;
            Shell.Dress(window, Settings.Title, false);
            return window;
        }
    }
}