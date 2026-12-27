using System.Windows;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;

namespace Maswadda.App.Proposals;

/// <summary>Cards made from accepted proposals, placed beside the card they came from.</summary>
internal static class NewCards
{
    public const string SourceGone = "The card was deleted meanwhile, so nothing was added.";

    public static CanvasItem Create(BoardViewModel board, CanvasItem source, CanvasItemType type, string title, string text, DateTimeOffset now) =>
        Create(board, source, [new NewCard(type, title, text)], now)[0];

    /// <summary>The cards one below the other, right of <paramref name="source"/> and clear of the pad's other cards.</summary>
    public static IReadOnlyList<CanvasItem> Create(BoardViewModel board, CanvasItem source, IReadOnlyList<NewCard> cards, DateTimeOffset now)
    {
        List<(double Width, double Height)> sizes = [.. cards.Select(c => SizeOf(c.Type))];
        IReadOnlyList<CanvasRect> places = CardLayout.BesideSource(source.Bounds, sizes);
        if (places.Count > 0 && board.ActiveBoard?.Id == source.BoardId)
        {
            CanvasRect all = CardLayout.Union(places);
            Point free = board.FreeSpot(all.X, all.Y, all.Width, all.Height);
            places = [.. places.Select(p => CanvasRect.Create(p.X + free.X - all.X, p.Y + free.Y - all.Y, p.Width, p.Height))];
        }

        int z = board.ActiveBoard?.Id == source.BoardId ? board.GetNextZIndex() : source.ZIndex + 1;
        return
        [
            .. cards.Select((card, i) =>
            {
                CanvasItem item = CanvasItem.Create(source.BoardId, card.Type, card.Title, places[i], StorageMode.Inline, now, textContent: card.Text, zIndex: z + i,
                    fontFamily: card.CodeLanguage is null or CodeLanguages.Markdown ? null : "Consolas", codeLanguage: card.CodeLanguage);
                if (card.Metadata is not null)
                {
                    item.SetMetadata(card.Metadata, now);
                }

                return item;
            })
        ];
    }

    /// <summary>Adds cards beside <paramref name="source"/>, each linked to it, as one undo step. False when the source is gone.</summary>
    public static async Task<bool> AddLinkedAsync(BoardViewModel board, ICanvasItemRepository stored, Guid sourceId, string undoText, IReadOnlyList<NewCard> cards, DateTimeOffset now)
    {
        await board.CommitAllEditsAsync();
        return await stored.GetByIdAsync(sourceId) is { } source && await AddLinkedAsync(board, source, undoText, cards, now);
    }

    /// <summary>The same for a source that is at hand; with <paramref name="addSource"/> it is new and added too.</summary>
    public static async Task<bool> AddLinkedAsync(BoardViewModel board, CanvasItem source, string undoText, IReadOnlyList<NewCard> cards, DateTimeOffset now, bool addSource = false)
    {
        IReadOnlyList<CanvasItem> added = Create(board, source, cards, now);
        IReadOnlyList<CanvasItem> all = addSource ? [source, .. added] : added;
        var edit = new CardGraphEdit(undoText, all, [], [.. added.Select(a => CanvasConnection.Create(source.BoardId, source.Id, a.Id, now))], []);
        if (await board.CommitGraphEditAsync(edit, syncView: true) is null)
        {
            return false;
        }

        board.SelectByIds(added.Select(a => a.Id));
        board.NotifyTaskStatsChanged();
        return true;
    }

    private static (double Width, double Height) SizeOf(CanvasItemType type)
    {
        Size size = ElementRegistry.Default.Get(type).DefaultSize;
        return (size.Width, size.Height);
    }
}

/// <summary>What a new card holds.</summary>
internal sealed record NewCard(CanvasItemType Type, string Title, string Text, string? Metadata = null, string? CodeLanguage = null);

internal static class AiResultExtensions
{
    /// <summary>The same result with its value changed; a failure keeps its message.</summary>
    public static AiResult<TOut> To<TIn, TOut>(this AiResult<TIn> result, Func<TIn, TOut> change) =>
        new(result.Status, result.IsSuccess ? change(result.Value!) : default, result.Message) { MissingModelKey = result.MissingModelKey };
}
