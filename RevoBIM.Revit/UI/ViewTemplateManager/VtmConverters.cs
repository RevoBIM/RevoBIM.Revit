using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using RevoBIM.Tools.ViewTemplateManager;

namespace RevoBIM.UI.ViewTemplateManager
{
    /// <summary>
    /// The cell converters (port of the converter classes in vtm_window.py). Every column is a template column bound to
    /// the row itself with the column key as ConverterParameter; brushes are read from VtmTheme at conversion time, so a
    /// theme swap or a copy mark refreshes just the realised cells.
    /// </summary>
    internal abstract class VtmConverter : IValueConverter
    {
        protected readonly VtmWindow Owner;

        protected VtmConverter(VtmWindow owner)
        {
            Owner = owner;
        }

        public abstract object Convert(object value, Type targetType, object parameter, CultureInfo culture);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return null;
        }
    }

    internal sealed class VtmTextConverter : VtmConverter
    {
        public VtmTextConverter(VtmWindow owner) : base(owner)
        {
        }

        public override object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            try
            {
                var row = value as TemplateRow;
                return row == null ? "" : row.Display((string)parameter, Owner.Mode);
            }
            catch (Exception)
            {
                return "";
            }
        }
    }

    internal sealed class VtmForegroundConverter : VtmConverter
    {
        public VtmForegroundConverter(VtmWindow owner) : base(owner)
        {
        }

        public override object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            try
            {
                var row = value as TemplateRow;
                var key = (string)parameter;
                if (row == null) return VtmTheme.Brush("BrushText");
                if (row.IsDirtyCell(key, Owner.Mode)) return VtmTheme.Brush("BrushOrange");
                if (key == VtmCore.KeyName) return VtmTheme.Brush("BrushText");
                if (key == VtmCore.KeyUsed || key == VtmCore.KeyDefault) return VtmTheme.Brush(row.Unused ? "BrushRed" : "BrushBlue");
                // an include / exclude staged on this setting: orange, like any edit waiting for Apply
                string flag = VtmCore.IncludeKey(Owner.Model, key);
                if (flag != null && row.FlagEdits.ContainsKey(flag)) return VtmTheme.Brush("BrushOrange");
                if (Owner.Mode == VtmCore.ModeControlled)
                {
                    if (!row.Controllable.Contains(key)) return VtmTheme.Brush("BrushMuted");
                    if (Owner.ShowInclude) return VtmTheme.Brush("BrushText");   // the cell colour says it
                    bool state;
                    if (!row.FlagEdits.TryGetValue(key, out state)) state = row.Controlled.Contains(key);
                    return VtmTheme.Brush(state ? "BrushGreen" : "BrushMuted");
                }
                Cell cell;
                if (!row.Cells.TryGetValue(key, out cell) || !cell.Editable) return VtmTheme.Brush("BrushMuted");
                return VtmTheme.Brush("BrushText");
            }
            catch (Exception)
            {
                return VtmTheme.Brush("BrushText");
            }
        }
    }

    /// <summary>In order: a staged value edit, a copy mark, then whether the template includes the setting.</summary>
    internal sealed class VtmBackgroundConverter : VtmConverter
    {
        public VtmBackgroundConverter(VtmWindow owner) : base(owner)
        {
        }

        public override object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            try
            {
                var row = value as TemplateRow;
                var key = (string)parameter;
                if (row != null)
                {
                    bool dirty = row.IsDirtyCell(key, Owner.Mode);
                    if (dirty && Owner.Mode == VtmCore.ModeValues) return VtmTheme.Brush("BrushDirty");
                    if (Owner.CopyMarks.Contains(VtmWindow.MarkKey(row.IdValue, key))) return VtmTheme.Brush("BrushCopy");
                    if (Owner.ShowInclude && !VtmCore.IsFixed(key))
                    {
                        bool? state = VtmCore.IncludeState(row, VtmCore.IncludeKey(Owner.Model, key));
                        if (state == true) return VtmTheme.Brush("BrushIncluded");
                        if (state == false) return VtmTheme.Brush("BrushExcluded");
                    }
                    if (dirty) return VtmTheme.Brush("BrushDirty");
                }
            }
            catch (Exception)
            {
            }
            return VtmTheme.Brush("BrushTransparent");
        }
    }

    /// <summary>The View Range cell's Edit button shows on plan templates only.</summary>
    internal sealed class VtmEditButtonConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var row = value as TemplateRow;
            return row != null && row.ViewRange != null ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return null;
        }
    }

    /// <summary>What a heading's search box shows when it is (re)built, so a heading scrolled away comes back holding its words.</summary>
    internal sealed class VtmKeywordConverter : VtmConverter
    {
        public VtmKeywordConverter(VtmWindow owner) : base(owner)
        {
        }

        public override object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            try
            {
                string words;
                return Owner.Keywords[Owner.Mode].TryGetValue((string)parameter, out words) ? words : "";
            }
            catch (Exception)
            {
                return "";
            }
        }
    }

    internal sealed class VtmToolTipConverter : VtmConverter
    {
        public VtmToolTipConverter(VtmWindow owner) : base(owner)
        {
        }

        public override object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            try
            {
                var row = value as TemplateRow;
                return row == null ? null : Owner.TooltipFor(row, (string)parameter);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
