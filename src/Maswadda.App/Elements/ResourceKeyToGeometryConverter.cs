using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Maswadda.App.Elements;

/// <summary>Turns an icon resource key (e.g. <c>IconNote</c> from an element definition or action) into its Geometry.</summary>
public sealed class ResourceKeyToGeometryConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string key && !string.IsNullOrWhiteSpace(key)
            ? System.Windows.Application.Current?.TryFindResource(key) as Geometry ?? Geometry.Empty
            : Geometry.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
