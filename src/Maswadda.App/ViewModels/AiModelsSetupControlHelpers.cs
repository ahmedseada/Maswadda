using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Maswadda.App.ViewModels;

/// <summary>Converters used by the AI models setup control.</summary>
public static class AiModelsSetupControlHelpers
{
    /// <summary>Visible when the value is a non-empty string (or any non-null object).</summary>
    public static IValueConverter NotNullToVisibility { get; } = new NotNullToVisibilityConverter();

    private sealed class NotNullToVisibilityConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value is null || value is string { Length: 0 } ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
