using Maswadda.Application.Elements;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Elements;

/// <summary>Stored-card plain text through the element registry's cores (<see cref="ElementRegistry.LoadCore"/>).</summary>
public sealed class ElementPlainTextPort : ICardPlainTextPort
{
    private readonly ElementRegistry _registry;

    public ElementPlainTextPort(ElementRegistry registry)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    public string? PlainTextOf(CanvasItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.ItemType == CanvasItemType.Secret)
        {
            return string.Empty;
        }

        try
        {
            return _registry.LoadCore(item)?.ToPlainText();
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            // Damaged element data: the caller falls back to the stored text.
            return null;
        }
    }
}
