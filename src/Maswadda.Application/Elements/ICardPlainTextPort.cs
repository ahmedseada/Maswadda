using Maswadda.Domain.Entities;

namespace Maswadda.Application.Elements;

/// <summary>
/// Plain text of a STORED card from its element: the same rendering as the live element's <c>ToPlainText()</c> ("Copy
/// plain"), for features that read persisted cards without a view model (hybrid search, the model arena).
/// </summary>
public interface ICardPlainTextPort
{
    /// <summary>
    /// The element's plain text, or null when the element has no rendering of its own (callers then read the stored
    /// text). Secret cards give an empty string: they are never indexed, compared or sent to a model.
    /// </summary>
    string? PlainTextOf(CanvasItem item);
}
