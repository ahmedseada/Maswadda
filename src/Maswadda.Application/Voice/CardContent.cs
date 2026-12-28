using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.Application.Voice;

/// <summary>
/// A card as the voice features read it (narrated tour, flashcards, reading order): a UI-free snapshot of the live card,
/// so a tour or quiz reads what is on screen even before the edit is saved.
/// </summary>
/// <param name="Id">The card.</param>
/// <param name="BoardId">The pad it lives on.</param>
/// <param name="Type">Its element type.</param>
/// <param name="Title">Its title (never empty).</param>
/// <param name="Text">Its stored text (rows, code, JSON data for structured elements), or null.</param>
/// <param name="Bounds">Its bounds in board coordinates (the folded height when folded).</param>
/// <param name="CodeLanguage">The language of a Code card.</param>
/// <param name="FileName">The original file name of a media or file card.</param>
/// <param name="PlainText">The live element's own plain text (its <c>ToPlainText()</c>, what "Copy plain" gives), or null
/// for a snapshot of a stored card (then <see cref="CardStructure.PlainText"/> derives it from the stored text).</param>
public sealed record CardContent(
    Guid Id,
    Guid BoardId,
    CanvasItemType Type,
    string Title,
    string? Text,
    CanvasRect Bounds,
    string? CodeLanguage = null,
    string? FileName = null,
    string? PlainText = null)
{
    /// <summary>The Panel card it is in; it is read after it.</summary>
    public Guid? PanelId { get; init; }

    /// <summary>Secret cards are never read aloud, quizzed, summarised or sent to a model.</summary>
    public bool IsSecret => Type == CanvasItemType.Secret;

    /// <summary>Snapshot of a persisted card.</summary>
    public static CardContent From(CanvasItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new CardContent(
            item.Id,
            item.BoardId,
            item.ItemType,
            item.Title,
            item.TextContent,
            item.Bounds,
            item.CodeLanguage,
            item.OriginalFileName);
    }
}

/// <summary>The two voices the local TTS speaks (MMS-TTS ara / eng) and how a text picks one.</summary>
public static class SpokenLanguage
{
    public const string Arabic = "ar";
    public const string English = "en";

    /// <summary>"ar" when the text is mainly Arabic script, otherwise "en" (or <paramref name="fallback"/> when it has no letters).</summary>
    public static string Detect(string? text, string fallback = English)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        ScriptAnalysis analysis = ScriptDriftGuard.Analyze(text, ignoreCodeBlocks: false);
        if (analysis.TotalLetters == 0)
        {
            return fallback;
        }

        return ScriptDriftGuard.IsPrimarilyArabic(text) ? Arabic : English;
    }

    public static bool IsArabic(string? language) =>
        language is not null && language.StartsWith(Arabic, StringComparison.OrdinalIgnoreCase);

    /// <summary>Display name of a language code, for the voice picker and tooltips.</summary>
    public static string DisplayName(string? language) => IsArabic(language) ? "Arabic" : "English";
}
