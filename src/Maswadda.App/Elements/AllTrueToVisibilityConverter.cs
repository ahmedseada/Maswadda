using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Maswadda.App.Elements;

/// <summary>Visible when every bound value is true (MultiBinding), otherwise collapsed.</summary>
public sealed class AllTrueToVisibilityConverter : IMultiValueConverter
{
    public static AllTrueToVisibilityConverter Instance { get; } = new();

    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values.Length > 0 && values.All(v => v is true) ? Visibility.Visible : Visibility.Collapsed;

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
