using Maswadda.Application.Reading;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Voice;

/// <summary>Card groups a narrated tour can skip (the tour bar's "Skip" menu).</summary>
[Flags]
public enum TourSkip
{
    None = 0,

    /// <summary>Images, videos, voice notes, PDFs, files, GIFs and stickers.</summary>
    Media = 1,

    /// <summary>Code cards (Markdown code cards are read as text).</summary>
    Code = 2,

    /// <summary>Links and embedded pages.</summary>
    Links = 4,

    /// <summary>Folder, app and pad shortcuts.</summary>
    Shortcuts = 8,

    /// <summary>Frame and section headings (their cards are still read).</summary>
    SectionHeadings = 16,

    /// <summary>Task lists.</summary>
    Tasks = 32
}

/// <summary>How a tour is built.</summary>
/// <param name="Skip">Groups of cards to leave out.</param>
/// <param name="ForcedLanguage">"ar" or "en" to read every card with one voice; null to detect per card.</param>
/// <param name="RightToLeft">Read rows right to left; null to detect from the pad's text.</param>
/// <param name="LongCardCharacters">A card with more readable text than this counts as long (summary candidate).</param>
public sealed record TourOptions(
    TourSkip Skip = TourSkip.None,
    string? ForcedLanguage = null,
    bool? RightToLeft = null,
    int LongCardCharacters = TourOptions.DefaultLongCardCharacters)
{
    public const int DefaultLongCardCharacters = 450;
}

/// <summary>One stop of a narrated tour: a card, what to say and in which voice.</summary>
/// <param name="Index">0-based position in the tour.</param>
/// <param name="ItemId">The card.</param>
/// <param name="Type">Its type.</param>
/// <param name="Title">Its title (the audio chapter's name).</param>
/// <param name="SpokenText">What the voice reads.</param>
/// <param name="Language">"ar" or "en".</param>
/// <param name="Depth">Nesting under frames or the table of contents.</param>
/// <param name="IsLong">More readable text than <see cref="TourOptions.LongCardCharacters"/>: a one-line summary can replace it.</param>
/// <param name="SourceText">The card's readable text, for the summary.</param>
public sealed record TourStop(
    int Index,
    Guid ItemId,
    CanvasItemType Type,
    string Title,
    string SpokenText,
    string Language,
    int Depth,
    bool IsLong,
    string SourceText);

/// <summary>A planned tour: its stops and the reading direction used.</summary>
public sealed record TourPlan(IReadOnlyList<TourStop> Stops, bool RightToLeft)
{
    public bool IsEmpty => Stops.Count == 0;
}

/// <summary>
/// Plans a narrated board tour (S-B7) over the shared <see cref="ReadingOrder"/>: frames, then the table of contents when
/// the pad has one, then spatial order; Secret cards never appear; skipped groups and cards with nothing to say are left
/// out.
/// </summary>
public static class TourPlanner
{
    public static TourPlan Build(
        IReadOnlyList<CardContent> cards,
        TourOptions? options = null,
        IReadOnlyList<ReadingOrderTocNode>? tableOfContents = null)
    {
        ArgumentNullException.ThrowIfNull(cards);
        options ??= new TourOptions();

        List<CardContent> readable = cards.Where(c => !c.IsSecret).ToList();
        bool rtl = options.RightToLeft ?? ReadingOrder.DetectRightToLeft(readable.Select(c => $"{c.Title}\n{CardStructure.PlainText(c)}"));
        Dictionary<Guid, CardContent> byId = readable.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());

        IReadOnlyList<ReadingOrderEntry> order = ReadingOrder.Compute(
            readable.Select(c => new ReadingOrderItem(c.Id, c.Type, c.Bounds)),
            new ReadingOrderOptions(rtl, tableOfContents));

        var stops = new List<TourStop>(order.Count);
        foreach (ReadingOrderEntry entry in order)
        {
            if (!byId.TryGetValue(entry.Id, out CardContent? card) || IsSkipped(card, options.Skip))
            {
                continue;
            }

            CardSpeech? speech = CardSpeechText.Build(card, options.ForcedLanguage);
            if (speech is null)
            {
                continue;
            }

            string source = CardStructure.PlainText(card);
            stops.Add(new TourStop(
                stops.Count,
                card.Id,
                card.Type,
                card.Title,
                speech.Text,
                speech.Language,
                entry.Depth,
                speech.SourceCharacters > options.LongCardCharacters,
                source));
        }

        return new TourPlan(stops, rtl);
    }

    /// <summary>The index of the stop for <paramref name="itemId"/>, or the first stop after it in reading order; 0 when not found.</summary>
    public static int IndexOf(TourPlan plan, Guid? itemId)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (itemId is null)
        {
            return 0;
        }

        for (int i = 0; i < plan.Stops.Count; i++)
        {
            if (plan.Stops[i].ItemId == itemId)
            {
                return i;
            }
        }

        return 0;
    }

    /// <summary>True when <paramref name="skip"/> leaves <paramref name="card"/> out of the tour.</summary>
    public static bool IsSkipped(CardContent card, TourSkip skip)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.IsSecret)
        {
            return true;
        }

        return card.Type switch
        {
            CanvasItemType.Image or CanvasItemType.Video or CanvasItemType.Audio or CanvasItemType.Pdf or CanvasItemType.File
                or CanvasItemType.Gif or CanvasItemType.Sticker or CanvasItemType.VideoSticker => skip.HasFlag(TourSkip.Media),
            CanvasItemType.Code => !CardStructure.IsMarkdownLanguage(card.CodeLanguage) && skip.HasFlag(TourSkip.Code),
            CanvasItemType.Link or CanvasItemType.EmbedBrowser => skip.HasFlag(TourSkip.Links),
            CanvasItemType.FolderShortcut or CanvasItemType.AppShortcut or CanvasItemType.BoardPortal => skip.HasFlag(TourSkip.Shortcuts),
            CanvasItemType.Frame or CanvasItemType.SectionHeader => skip.HasFlag(TourSkip.SectionHeadings),
            CanvasItemType.TaskList => skip.HasFlag(TourSkip.Tasks),
            _ => false
        };
    }

    /// <summary>A short fallback when a long card cannot be summarised by the model: its first sentences, up to about <paramref name="maxCharacters"/>.</summary>
    public static string ShortenForSpeech(string text, string language, int maxCharacters = 280)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length <= maxCharacters)
        {
            return text?.Trim() ?? string.Empty;
        }

        int cut = -1;
        for (int i = Math.Min(text.Length - 1, maxCharacters); i > maxCharacters / 3; i--)
        {
            if (text[i] is '.' or '!' or '?' or '؟' or '\n')
            {
                cut = i + 1;
                break;
            }
        }

        if (cut < 0)
        {
            cut = text.LastIndexOf(' ', Math.Min(text.Length - 1, maxCharacters));
            cut = cut <= 0 ? maxCharacters : cut;
        }

        string head = text[..cut].Trim();
        return SpokenLanguage.IsArabic(language) ? $"{head} والمزيد." : $"{head} And more.";
    }
}
