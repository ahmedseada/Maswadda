using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Converters;

/// <summary>Converts boolean values to <see cref="Visibility"/> with optional "Invert" parameter.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (parameter is string s && s.Equals("Invert", StringComparison.OrdinalIgnoreCase))
        {
            flag = !flag;
        }

        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool visible = value is Visibility v && v == Visibility.Visible;
        if (parameter is string s && s.Equals("Invert", StringComparison.OrdinalIgnoreCase))
        {
            visible = !visible;
        }

        return visible;
    }
}

/// <summary>Converts boolean false to <see cref="Visibility.Visible"/> and true to <see cref="Visibility.Collapsed"/>.</summary>
public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b && b ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility v && v != Visibility.Visible;
}

/// <summary>Converts non-null / non-empty values to <see cref="Visibility.Visible"/>.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool hasValue = value switch
        {
            null => false,
            string str => !string.IsNullOrWhiteSpace(str),
            _ => true
        };

        if (parameter is string s && s.Equals("Invert", StringComparison.OrdinalIgnoreCase))
        {
            hasValue = !hasValue;
        }

        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Converts zero integer counts to <see cref="Visibility.Visible"/> for empty-state placeholders.</summary>
public sealed class ZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool isZero = value is int count && count == 0;
        if (parameter is string s && s.Equals("Invert", StringComparison.OrdinalIgnoreCase))
        {
            isZero = !isZero;
        }

        return isZero ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Safely parses hex color strings (e.g. "#3B82F6") to frozen <see cref="SolidColorBrush"/> instances.</summary>
public sealed class HexToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is string hex && !string.IsNullOrWhiteSpace(hex))
        {
            try
            {
                if (ColorConverter.ConvertFromString(hex) is Color color)
                {
                    var brush = new SolidColorBrush(color);
                    brush.Freeze();
                    return brush;
                }
            }
            catch
            {
                // Fall back to transparent brush.
            }
        }

        return Brushes.Transparent;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Maps <see cref="CanvasItemType"/> to semantic badge background brushes.</summary>
public sealed class ItemTypeToBadgeBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush TextBrush = CreateFrozen(0xFF, 0x25, 0x63, 0xEB);
    private static readonly SolidColorBrush ImageBrush = CreateFrozen(0xFF, 0x05, 0x96, 0x69);
    private static readonly SolidColorBrush AudioBrush = CreateFrozen(0xFF, 0xD9, 0x77, 0x06);
    private static readonly SolidColorBrush VideoBrush = CreateFrozen(0xFF, 0x7C, 0x3A, 0xED);
    private static readonly SolidColorBrush PdfBrush = CreateFrozen(0xFF, 0xDC, 0x26, 0x26);
    private static readonly SolidColorBrush LinkBrush = CreateFrozen(0xFF, 0x02, 0x84, 0xC7);
    private static readonly SolidColorBrush FileBrush = CreateFrozen(0xFF, 0x47, 0x55, 0x69);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is CanvasItemType type
            ? type switch
            {
                CanvasItemType.Text => TextBrush,
                CanvasItemType.Image => ImageBrush,
                CanvasItemType.Audio => AudioBrush,
                CanvasItemType.Video => VideoBrush,
                CanvasItemType.Pdf => PdfBrush,
                CanvasItemType.Link => LinkBrush,
                _ => FileBrush
            }
            : FileBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static SolidColorBrush CreateFrozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Maps <see cref="ToastSeverity"/> to semantic accent brushes for toasts and notifications.</summary>
public sealed class ToastSeverityToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush InfoBrush = CreateFrozen(0xFF, 0x25, 0x63, 0xEB);
    private static readonly SolidColorBrush SuccessBrush = CreateFrozen(0xFF, 0x16, 0xA3, 0x4A);
    private static readonly SolidColorBrush WarningBrush = CreateFrozen(0xFF, 0xD9, 0x77, 0x06);
    private static readonly SolidColorBrush ErrorBrush = CreateFrozen(0xFF, 0xDC, 0x26, 0x26);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ToastSeverity severity
            ? severity switch
            {
                ToastSeverity.Success => SuccessBrush,
                ToastSeverity.Warning => WarningBrush,
                ToastSeverity.Error => ErrorBrush,
                _ => InfoBrush
            }
            : InfoBrush;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static SolidColorBrush CreateFrozen(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }
}

/// <summary>Converts boolean true to RightToLeft and false to LeftToRight.</summary>
public sealed class BoolToFlowDirectionConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool rtl && rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is FlowDirection fd && fd == FlowDirection.RightToLeft;
}

/// <summary>Compares the bound value to the converter parameter string (case-insensitive) for filter chips.</summary>
public sealed class EqualsStringToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.OrdinalIgnoreCase);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
