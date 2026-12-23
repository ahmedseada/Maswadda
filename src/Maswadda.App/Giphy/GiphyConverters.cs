using System.Globalization;
using System.Windows;
using System.Windows.Data;
using Maswadda.Application.Elements;
using Maswadda.Application.Giphy;

namespace Maswadda.App.Giphy;

/// <summary>
/// Reads a field of a GIF / Sticker / Video sticker element's stored JSON (the card's <c>TextContent</c>) for the card
/// body: <c>Attribution</c> (string or null), <c>HasAttribution</c>, <c>HasSound</c> or <c>AttributionVisibility</c>.
/// </summary>
public sealed class GiphyElementFieldConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        GiphyElementCore core = GiphyElementCore.Load(value as string);
        return (parameter as string) switch
        {
            "Attribution" => core.Attribution,
            "HasAttribution" => core.Attribution is not null,
            "AttributionVisibility" => core.Attribution is null ? Visibility.Collapsed : Visibility.Visible,
            "HasSound" => core.Data.HasSound,
            "PageUrl" => core.Data.PageUrl,
            _ => core.ToPlainText()
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Visible when the bound <c>CanvasItemType</c> is a GIF, Sticker or Video sticker element.</summary>
public sealed class GiphyItemTypeToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Maswadda.Domain.Enums.CanvasItemType type && GiphyMediaKinds.IsGiphyElement(type)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
