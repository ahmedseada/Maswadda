using Maswadda.Application.CodeCheck;
using Maswadda.Domain.Entities;

namespace Maswadda.Application.Elements;

/// <summary>
/// A Code card with the language "Auto". Its language column always holds the language that was found, so everybody who reads
/// the card gets a real one. The metadata repeats it: the card is on Auto while both are the same, so whoever sets
/// another language, on any way, also ends Auto.
/// </summary>
public static class AutoCodeLanguage
{
    public const string MetadataName = "autoLanguage";

    public static bool IsOn(CanvasItem card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card.CodeLanguage is { } language && CardMetadata.Parse(card.Metadata).GetText(MetadataName) == language;
    }

    /// <summary>The language of <paramref name="text"/>; <paramref name="current"/> stays while the text does not clearly say otherwise.</summary>
    public static string Find(string? text, string? current)
    {
        string found = CodeLanguageDetector.DetectCard(text, current);
        return found == CodeLanguageDetector.PlainText ? CodeLanguages.PlainText : found;
    }

    /// <summary>For whoever writes the text of a stored card: on Auto its language changes with it, in the same step of undo.</summary>
    public static void Follow(CanvasItem card, DateTimeOffset now)
    {
        if (IsOn(card))
        {
            Set(card, Find(card.TextContent, card.CodeLanguage), now);
        }
    }

    /// <summary>Puts the card on Auto with <paramref name="found"/> as its language.</summary>
    public static void Set(CanvasItem card, string found, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(card);
        card.SetCodeLanguage(found, now);
        card.SetMetadata(CardMetadata.Parse(card.Metadata).WithText(MetadataName, found).ToJson(), now);
    }
}
