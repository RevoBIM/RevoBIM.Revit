using System.Windows;
using System.Windows.Controls;
using RevoBIM.IfcConverter;

namespace RevoBIM.NightShift
{
    /// <summary>Night Shift's own settings: how a Revit it starts is looked after.</summary>
    internal sealed class SettingsWindow : Window
    {
        internal SettingsWindow()
        {
            Title = "Night Shift settings";
            Width = 560;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 12.5;

            CheckBox always = Ui.Tick("Load new add-ins without asking (Always Load)", Computer.AlwaysLoad);
            always.FontWeight = FontWeights.SemiBold;
            var body = Ui.Column(
                Ui.Text("Settings", 15, true),
                Ui.Card(
                    Ui.Text("Revit started by Night Shift", 13, true),
                    always,
                    Ui.Spaced(Ui.Muted("When Revit finds an add-in it has not loaded before, it stops and asks \"The publisher of this add-in could not be verified\". " +
                                       "With this ticked, Night Shift answers Always Load for it before Revit starts, so Revit does not wait on the question, " +
                                       "at night or for a wake-up. It is what pressing Always Load does, and Revit remembers it as if you had: " +
                                       "it does not ask about that add-in again, also when you open Revit yourself. The log of the run lists each add-in it was done for."), 24, 4, 0, 0)));
            body.Children[1] = Ui.Spaced((Border)body.Children[1], 0, 10, 0, 0);

            var foot = Ui.Row(
                Ui.Button("Cancel", () => { DialogResult = false; }),
                Ui.Button("Save", () => { Computer.AlwaysLoad = always.IsChecked == true; DialogResult = true; }, "GreenButton"));
            foot.HorizontalAlignment = HorizontalAlignment.Right;
            foot.Margin = new Thickness(0, 6, -8, 0);
            Content = Ui.Page(body, foot);
            Shell.Dress(this, Settings.Title, false);
        }
    }
}
