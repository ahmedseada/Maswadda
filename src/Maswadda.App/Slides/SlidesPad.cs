using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Documents;
using Maswadda.Application.Elements;
using Maswadda.Application.Slides;
using Maswadda.Domain.Enums;

namespace Maswadda.App.Slides;

/// <summary>A card that slides can be made from, as it was when the window opened.</summary>
/// <param name="PictureFile">Its picture, or null.</param>
/// <param name="Code">Its code, or null.</param>
public sealed record SlideSource(SlideCard Card, bool IsSelected, string? PictureFile, string? Code);

/// <summary>What the slides window knows of a pad: the cards that AI features may read, in reading order.</summary>
public sealed record SlidesPad(Guid BoardId, string Title, IReadOnlyList<SlideSource> Sources, int PrivateCards)
{
    /// <summary>Cards whose tops are this close are one row.</summary>
    private const double RowHeight = 80;

    /// <summary>The pad that is open. Secret cards, and all that give AI features nothing, are only counted; a slide show is no source for another.</summary>
    public static SlidesPad? Of(BoardViewModel board)
    {
        ArgumentNullException.ThrowIfNull(board);
        if (board.ActiveBoard is not { } pad)
        {
            return null;
        }

        CanvasItemViewModel[] cards = [.. board.Items.Where(i => !IsSlides(i))];
        CanvasItemViewModel[] known = [.. cards.Where(ChatAgentRun.IsKnown)];
        return new SlidesPad(
            pad.Id,
            pad.Title,
            [.. known.OrderBy(c => Math.Floor(c.Y / RowHeight)).ThenBy(c => c.X).Select(ToSource).OfType<SlideSource>()],
            cards.Length - known.Length);
    }

    public static bool IsSlides(CanvasItemViewModel card)
    {
        ArgumentNullException.ThrowIfNull(card);
        return card is CodeElementViewModel { IsMarkdown: true } && CardMetadata.Parse(card.Model.Metadata).GetText(SlideShowText.Mark) is not null;
    }

    public SlideSource? Find(Guid card) => Sources.FirstOrDefault(s => s.Card.Id == card);

    private static SlideSource? ToSource(CanvasItemViewModel card)
    {
        string text = card.AiContextText ?? string.Empty;
        string body = text.StartsWith(card.Title, StringComparison.Ordinal) ? text[card.Title.Length..] : text;
        body = $"{body.Trim()}\n{PdfCardText.SearchText(card.Model)}".Trim();
        string? picture = card.ItemType == CanvasItemType.Image ? card.ResolvedFilePath : null;
        string? code = card is CodeElementViewModel { IsMarkdown: false, IsJinja: false } && !string.IsNullOrWhiteSpace(card.TextContent) ? card.TextContent : null;
        return body.Length == 0 && picture is null ? null : new SlideSource(new SlideCard(card.Id, ChatMessageBox.TitleOf(card), body), card.IsSelected, picture, code);
    }
}

/// <summary>The picture or the code of a card on a slide.</summary>
public sealed record SlideVisual(ImageSource? Picture, string? Code, string? Note)
{
    public const int MaxLines = 16;
    private const int MaxColumns = 58;
    private const int MaxPictureWidth = 1600;

    /// <summary>The visual of a card, or null; it reads a picture's file, so not on the window's thread.</summary>
    public static SlideVisual? Load(SlideSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.PictureFile is { } file ? LoadPicture(file, source.Card.Title) : source.Code is { } code ? OfCode(code) : null;
    }

    public static SlideVisual OfCode(string code)
    {
        ArgumentNullException.ThrowIfNull(code);
        string[] lines = code.Trim('\r', '\n').ReplaceLineEndings("\n").Replace("\t", "    ", StringComparison.Ordinal).Split('\n');
        bool isWide = lines.Take(MaxLines).Any(l => l.Length > MaxColumns);
        string shown = string.Join('\n', lines.Take(MaxLines).Select(l => l.Length > MaxColumns ? l[..(MaxColumns - 1)] + "…" : l.TrimEnd()));
        string? note = lines.Length > MaxLines ? $"The first {MaxLines} of {lines.Length:N0} lines" : isWide ? "Long lines are cut" : null;
        return new SlideVisual(null, shown, note);
    }

    private static SlideVisual LoadPicture(string file, string title)
    {
        try
        {
            using FileStream stream = ImageElementViewModel.OpenPicture(file);
            int width = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;
            stream.Position = 0;
            var picture = new BitmapImage();
            picture.BeginInit();
            picture.CacheOption = BitmapCacheOption.OnLoad;
            picture.DecodePixelWidth = Math.Min(width, MaxPictureWidth);
            picture.StreamSource = stream;
            picture.EndInit();
            picture.Freeze();
            return new SlideVisual(picture, null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException or FileFormatException or System.Runtime.InteropServices.COMException)
        {
            return new SlideVisual(null, null, $"The picture of “{title}” cannot be shown");
        }
    }
}
