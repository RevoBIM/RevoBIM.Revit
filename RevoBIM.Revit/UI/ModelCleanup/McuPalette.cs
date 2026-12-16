using System.Collections.Generic;

namespace RevoBIM.UI.ModelCleanup
{
    /// <summary>The two palettes. Also compiled into the RevoBIM IFC Converter app, with Layouts\Theme.xaml, so no Revit API in here.</summary>
    public static partial class McuTheme
    {
        // Dark follows Revit's own dark theme, which is Autodesk's slate blue-grey rather than a neutral grey.
        public static readonly Dictionary<string, string> Dark = new Dictionary<string, string>
        {
            { "BgBrush", "#2D3440" }, { "CardBrush", "#3B4453" }, { "FieldBrush", "#262D38" }, { "BarBrush", "#222933" },
            { "EdgeBrush", "#4F596C" }, { "WindowEdgeBrush", "#5B667B" }, { "TextBrush", "#F2F4F7" }, { "MutedBrush", "#B2BAC6" },
            { "BlueBrush", "#4FA3E3" }, { "OrangeBrush", "#E8912D" }, { "GreenBrush", "#3FA75A" }, { "GreenHoverBrush", "#4EC06D" },
            { "RedBrush", "#EE7A75" }, { "SelectBrush", "#2E5A80" }, { "HoverBrush", "#4A5468" }, { "OnAccentBrush", "#FFFFFF" },
            { "LockedBrush", "#333A47" }, { "BlueSoftBrush", "#2A4A66" }, { "GreenSoftBrush", "#2B4636" }, { "OrangeSoftBrush", "#4D3D2A" },
        };

        // The light palette is not the dark one inverted: the accents are darkened because the dark ones wash out on white.
        public static readonly Dictionary<string, string> Light = new Dictionary<string, string>
        {
            { "BgBrush", "#F3F3F5" }, { "CardBrush", "#FFFFFF" }, { "FieldBrush", "#FAFAFB" }, { "BarBrush", "#E6E6EA" },
            { "EdgeBrush", "#CDCDD3" }, { "WindowEdgeBrush", "#B5B5BC" }, { "TextBrush", "#1E1E22" }, { "MutedBrush", "#6A6A72" },
            { "BlueBrush", "#1B72BE" }, { "OrangeBrush", "#B96A12" }, { "GreenBrush", "#2E8546" }, { "GreenHoverBrush", "#36A055" },
            { "RedBrush", "#C23B37" }, { "SelectBrush", "#CFE3F5" }, { "HoverBrush", "#ECECF0" }, { "OnAccentBrush", "#FFFFFF" },
            { "LockedBrush", "#EDEDF0" }, { "BlueSoftBrush", "#E3EEF8" }, { "GreenSoftBrush", "#E2F1E6" }, { "OrangeSoftBrush", "#F7ECDF" },
        };
    }
}
