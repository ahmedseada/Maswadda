using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using Maswadda.Application.Validation;

namespace Maswadda.App.Validation;

/// <summary>Badge tone → theme brush (Success/Danger/Warning/Accent/Muted), looked up live so theme switches apply.</summary>
public sealed class ValidationToneToBrushConverter : IValueConverter
{
    public static ValidationToneToBrushConverter Instance { get; } = new();

    /// <summary>Theme resource key of a tone (use with SetResourceReference so theme switches apply).</summary>
    public static string KeyFor(ValidationBadgeTone tone) => tone switch
    {
        ValidationBadgeTone.Success => "SuccessBrush",
        ValidationBadgeTone.Danger => "DangerBrush",
        ValidationBadgeTone.Warning => "WarningBrush",
        ValidationBadgeTone.Running => "AccentBrush",
        _ => "TextMutedBrush"
    };

    public static Brush BrushFor(ValidationBadgeTone tone, FrameworkElement? scope = null)
    {
        string key = KeyFor(tone);
        object? resource = scope?.TryFindResource(key) ?? System.Windows.Application.Current?.TryFindResource(key);
        return resource as Brush ?? Brushes.Gray;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ValidationBadgeTone tone ? BrushFor(tone) : Brushes.Gray;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>Visible for cards "Run tests" works on (Code, FolderShortcut); binds to the card view model itself.</summary>
public sealed class ValidatableCardToVisibilityConverter : IValueConverter
{
    public static ValidatableCardToVisibilityConverter Instance { get; } = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is ViewModels.CanvasItemViewModel card && ValidationTargetResolver.CanValidate(card.ItemType) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
