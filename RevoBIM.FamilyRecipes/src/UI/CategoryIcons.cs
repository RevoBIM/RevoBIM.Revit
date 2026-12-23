using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using RevoBIM.FamilyRecipes.Core;
using RevoBIM.UI.FamilyCatalogue;

namespace RevoBIM.Tools.FamilyCatalogue
{
    /// <summary>The one name FcIcons.cs needs from the Catalogue's FcCore.cs, which is not compiled in here.</summary>
    static class FcCore { public const string Hangers = "Hangers"; }
}

namespace RevoBIM.FamilyRecipes.UI
{
    /// <summary>Discipline icons and colours, the Family Catalogue's own.</summary>
    public static class DisciplineIcons
    {
        /// <summary>The theme brush of a discipline: the Catalogue's colour for it, or its trade's.</summary>
        public static string BrushKey(Discipline d)
        {
            if (d == null) return "MutedFill";
            if (d.Icon.Length > 0) return d.Trade == "mechanical" ? "MechanicalFill" : d.Trade == "plumbing" ? "PlumbingFill" : d.Trade == "electrical" ? "ElectricalFill" : "OtherFill";
            return "Catalogue" + FcIcons.Discipline(d.Name).Value.Substring(1) + "Fill";
        }

        /// <summary>The Catalogue's filled icon, or the stroked one written in disciplines.json. The colour follows the theme.</summary>
        public static FrameworkElement Mark(Discipline d)
        {
            if (d == null) return null;
            Path icon;
            if (d.Icon.Length == 0) { icon = FcIcons.Flat(FcIcons.Discipline(d.Name).Key, null, 20); icon.Margin = new Thickness(2); icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, BrushKey(d)); }
            else
            {
                icon = new Path { Data = Geometry.Parse(d.Icon), Width = 24, Height = 24, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, BrushKey(d));
            }
            return icon;
        }
    }

    /// <summary>
    /// Category symbols, from the Family Catalogue's own FcIcons.cs (linked in the project file), so a category looks the
    /// same in every RevoBIM tool.
    /// </summary>
    public static class CategoryIcons
    {
        public static Geometry Shape(string category) { return string.IsNullOrEmpty(category) ? null : FcIcons.Shape(FcIcons.Category(category)); }

        /// <summary>The symbol and the name, for a list of categories. The colour follows the theme.</summary>
        public static FrameworkElement Label(string category, string brush)
        {
            var icon = FcIcons.Flat(FcIcons.Category(category), null, 16); icon.Margin = new Thickness(0, 0, 10, 0); icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
            var row = new StackPanel { Orientation = Orientation.Horizontal }; row.Children.Add(icon); row.Children.Add(new TextBlock { Text = category, VerticalAlignment = VerticalAlignment.Center });
            return row;
        }

        /// <summary>Draws a drop-down of category names with their symbols. The items stay plain text.</summary>
        public static DataTemplate Items(string everything)
        {
            var icon = new FrameworkElementFactory(typeof(Path)); icon.SetValue(FrameworkElement.WidthProperty, 14.0); icon.SetValue(FrameworkElement.HeightProperty, 14.0); icon.SetValue(System.Windows.Shapes.Shape.StretchProperty, Stretch.Uniform);
            icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 9, 0)); icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            icon.SetBinding(Path.DataProperty, new Binding { Converter = new ToShape { Everything = everything } }); icon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "BlueFill");
            var text = new FrameworkElementFactory(typeof(TextBlock)); text.SetBinding(TextBlock.TextProperty, new Binding()); text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            var row = new FrameworkElementFactory(typeof(StackPanel)); row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal); row.AppendChild(icon); row.AppendChild(text);
            return new DataTemplate { VisualTree = row };
        }

        sealed class ToShape : IValueConverter
        {
            public string Everything;
            public object Convert(object value, Type t, object p, CultureInfo c) { return (value as string) == Everything ? FcIcons.Shape(FcIcons.All) : Shape(value as string); }
            public object ConvertBack(object value, Type t, object p, CultureInfo c) { throw new NotSupportedException(); }
        }
    }
}
