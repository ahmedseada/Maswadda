using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Documents;

/// <summary>The text of one page of a PDF.</summary>
/// <param name="Page">The page's number, from 1.</param>
/// <param name="Text">Its text.</param>
/// <param name="ByOcr">True when the page is a picture and a model read its lines.</param>
public sealed record PdfPageText(int Page, string Text, bool ByOcr = false);

/// <summary>What was read of a PDF: its pages with text, in order, and what could not be read and why (or null).</summary>
public sealed record PdfText(IReadOnlyList<PdfPageText> Pages, int PageCount, string? Notice);

/// <summary>Reads the text of a PDF file, page by page (I11).</summary>
public interface IPdfTextPort
{
    /// <param name="path">The PDF file.</param>
    /// <param name="progress">Gets a line such as "Reading page 12 of 300".</param>
    /// <param name="ct">Stops between two pages.</param>
    Task<AiResult<PdfText>> ReadAsync(string path, IProgress<string>? progress = null, CancellationToken ct = default);
}

/// <summary>The text read from a PDF, kept with its card (in the card's metadata), and its form for search.</summary>
public static partial class PdfCardText
{
    private const string Key = "pdfText";

    /// <summary>The pages kept with a card; empty when its text was never read.</summary>
    public static IReadOnlyList<PdfPageText> Read(CardMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (metadata.Extra is null || !metadata.Extra.TryGetValue(Key, out JsonElement stored))
        {
            return [];
        }

        try
        {
            return [.. (stored.Deserialize<List<PdfPageText>>(ElementJson.Options) ?? []).Where(p => p is { Page: > 0, Text.Length: > 0 })];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The metadata with <paramref name="pages"/> as the card's text.</summary>
    public static CardMetadata With(CardMetadata metadata, IReadOnlyList<PdfPageText> pages)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Dictionary<string, JsonElement> extra = metadata.Extra is null ? [] : new(metadata.Extra);
        extra[Key] = JsonSerializer.SerializeToElement(pages, ElementJson.Options);
        return metadata with { Extra = extra };
    }

    /// <summary>The metadata as it is before a PDF was read.</summary>
    public static CardMetadata Without(CardMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        Dictionary<string, JsonElement> extra = metadata.Extra is null ? [] : new(metadata.Extra);
        extra.Remove(Key);
        return metadata with { Extra = extra.Count == 0 ? null : extra };
    }

    /// <summary>The pages as one text for search, each after its page number; empty for other cards and unread PDFs.</summary>
    public static string SearchText(CanvasItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.ItemType == CanvasItemType.Pdf ? SearchText(Read(CardMetadata.Parse(item.Metadata))) : string.Empty;
    }

    /// <inheritdoc cref="SearchText(CanvasItem)"/>
    public static string SearchText(IReadOnlyList<PdfPageText> pages) => string.Join('\n', pages.Select(p => $"[{Label(p.Page)}] {p.Text}"));

    public static string Label(int page) => string.Create(CultureInfo.InvariantCulture, $"page {page}");

    /// <summary>The label of the page that place <paramref name="at"/> of a search text belongs to, or null before the first.</summary>
    public static string? LabelAt(string searchText, int at)
    {
        ArgumentNullException.ThrowIfNull(searchText);
        Match mark = PageMark().Match(searchText, Math.Clamp(at, 0, searchText.Length));
        return mark.Success ? mark.Groups[1].Value : null;
    }

    [GeneratedRegex(@"\[(page \d+)\]", RegexOptions.RightToLeft)]
    private static partial Regex PageMark();
}
