using System.Windows.Threading;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;

namespace Maswadda.App.Sharing;

/// <summary>
/// The cards and lines of a shared pad for the guest's board, in the place of a database. Reading gives the visit's state;
/// writing sends the changes to the owner's side, everything that one action writes as one edit. It keeps nothing itself.
/// </summary>
internal sealed class GuestStore(
    PadVisit visit, Func<Guid, Guid> map, Func<SharedCard, CanvasItem> itemOf, Func<SharedLine, CanvasConnection> lineOf, Action<GuestStore.Unsent> unsent) :
    ICanvasItemRepository, IConnectionRepository
{
    private readonly Lock _gate = new();
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Dictionary<Guid, CanvasItem?> _cards = [];
    private readonly Dictionary<Guid, CanvasConnection?> _lines = [];
    private readonly HashSet<Guid> _deletedFiles = [];

    /// <summary>
    /// Writes that did not go: the view must show these cards and lines as they are. Without a <paramref name="Why"/> there
    /// is nothing to tell. <paramref name="Written"/> is the card whose text would be lost.
    /// </summary>
    internal sealed record Unsent(string? Why, IReadOnlyList<Guid> Ids, SharedCard? Written);

    /// <summary>Whether a card on the screen is older than what already came from the owner's side.</summary>
    public Func<IReadOnlySet<Guid>, bool> IsBehind { get; init; } = _ => false;

    Task<IReadOnlyList<CanvasItem>> ICanvasItemRepository.GetByBoardIdAsync(Guid boardId, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<CanvasItem>>(
                [.. visit.Cards.Where(c => !_cards.ContainsKey(map(c.Id))).Select(itemOf), .. _cards.Values.OfType<CanvasItem>().Select(CanvasItemCopy.Clone)]);
        }
    }

    Task<CanvasItem?> ICanvasItemRepository.GetByIdAsync(Guid itemId, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult(
                _cards.TryGetValue(itemId, out CanvasItem? written) ? written is null ? null : CanvasItemCopy.Clone(written) : visit.Card(map(itemId)) is { } card ? itemOf(card) : null);
        }
    }

    Task ICanvasItemRepository.SaveAsync(CanvasItem item, CancellationToken ct) => Write(() => _cards[item.Id] = CanvasItemCopy.Clone(item));

    Task ICanvasItemRepository.SaveBatchAsync(IReadOnlyList<CanvasItem> items, CancellationToken ct) =>
        Write(() => items.ToList().ForEach(i => _cards[i.Id] = CanvasItemCopy.Clone(i)));

    Task ICanvasItemRepository.DeleteBatchAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct) => Write(() => itemIds.ToList().ForEach(id => _cards[id] = null));

    Task<IReadOnlyList<SearchMatch>> ICanvasItemRepository.SearchAsync(string query, Guid? boardId, CancellationToken ct) => Task.FromResult<IReadOnlyList<SearchMatch>>([]);

    Task<IReadOnlyList<CanvasConnection>> IConnectionRepository.GetByBoardIdAsync(Guid boardId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<CanvasConnection>>(AllLines());

    Task<CanvasConnection?> IConnectionRepository.GetByIdAsync(Guid connectionId, CancellationToken ct) => Task.FromResult(AllLines().Find(l => l.Id == connectionId));

    Task IConnectionRepository.SaveAsync(CanvasConnection connection, CancellationToken ct) => Write(() => _lines[connection.Id] = CanvasItemCopy.Clone(connection));

    Task IConnectionRepository.DeleteAsync(Guid connectionId, CancellationToken ct) => Write(() => _lines[connectionId] = null);

    Task IConnectionRepository.DeleteForItemsAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct)
    {
        List<Guid> gone = [.. AllLines().Where(l => itemIds.Contains(l.SourceItemId) || itemIds.Contains(l.TargetItemId)).Select(l => l.Id)];
        return Write(() => gone.ForEach(id => _lines[id] = null));
    }

    private List<CanvasConnection> AllLines()
    {
        lock (_gate)
        {
            return [.. visit.Lines.Where(l => !_lines.ContainsKey(map(l.Id))).Select(lineOf), .. _lines.Values.OfType<CanvasConnection>().Select(CanvasItemCopy.Clone)];
        }
    }

    private Task Write(Action write)
    {
        lock (_gate)
        {
            if (_cards.Count + _lines.Count == 0)
            {
                // Not at once: an action writes its cards and lines one after the other.
                _dispatcher.BeginInvoke(Send);
            }

            write();
        }

        return Task.CompletedTask;
    }

    /// <summary>Sends what was written since the last time as one edit.</summary>
    private void Send()
    {
        List<KeyValuePair<Guid, CanvasItem?>> cards;
        List<KeyValuePair<Guid, CanvasConnection?>> lines;
        lock (_gate)
        {
            (cards, lines) = ([.. _cards], [.. _lines]);
            _cards.Clear();
            _lines.Clear();
        }

        Dictionary<Guid, SharedCard> there = visit.Cards.ToDictionary(c => map(c.Id));
        Dictionary<Guid, SharedLine> linesThere = visit.Lines.ToDictionary(l => map(l.Id));
        HashSet<Guid> onPad = [.. there.Keys.Concat(cards.Where(c => c.Value is not null).Select(c => c.Key)).Except(cards.Where(c => c.Value is null).Select(c => c.Key))];
        var edited = new List<SharedCard>();
        var connected = new List<SharedLine>();
        var drops = new List<Guid>();
        var left = new List<Guid>();
        SharedCard? refused = null;
        foreach ((Guid id, CanvasItem? item) in cards)
        {
            SharedCard? old = there.GetValueOrDefault(id);
            if (old is not null && SharedCards.TypeOf(old) is null)
            {
                // The owner's side keeps these; a frame that moves takes them along on the screen only.
                left.Add(id);
            }
            else if (item is null)
            {
                if (old is not null)
                {
                    drops.Add(old.Id);
                    if (SharedCards.HasFile(SharedCards.TypeOf(old)!.Value))
                    {
                        _deletedFiles.Add(id);
                    }
                }
            }
            else if (old is null && SharedCards.HasFile(item.ItemType) && !_deletedFiles.Contains(id))
            {
                refused = new SharedCard { Kind = item.ItemType.ToString(), Title = item.Title };
                left.Add(id);
            }
            else if (SharedCards.From(item, onPad, null) is var card && SharedCards.TypeOf(card) is null)
            {
                refused = new SharedCard { Kind = item.ItemType.ToString(), Title = item.Title, Text = item.TextContent };
                left.Add(id);
            }
            else
            {
                edited.Add(SharedCards.MapIds(card, map) with { Id = map(id) });
            }
        }

        HashSet<Guid> changeable = [.. there.Where(c => SharedCards.TypeOf(c.Value) is not null).Select(c => c.Value.Id).Concat(edited.Select(c => c.Id))];
        foreach ((Guid id, CanvasConnection? line) in lines)
        {
            SharedLine? old = linesThere.GetValueOrDefault(id);
            SharedLine? now = line is null ? old : SharedCards.From(line) with { Id = map(id), From = map(line.SourceItemId), To = map(line.TargetItemId) };
            if (now is null || (line is null && (drops.Contains(now.From) || drops.Contains(now.To))))
            {
                // Lines go with their card.
            }
            else if (!changeable.Contains(now.From) || !changeable.Contains(now.To))
            {
                left.Add(id);
            }
            else if (line is null)
            {
                drops.Add(now.Id);
            }
            else
            {
                connected.Add(now);
            }
        }

        HashSet<Guid> ids = [.. edited.Select(c => c.Id), .. drops];
        string? why = edited.Count + connected.Count + drops.Count == 0 ? null
            : IsBehind(ids) ? ShareRefusal.Changed
            : !visit.Edit(edited, connected, drops) ? ShareRefusal.Preview
            : null;
        if (why is not null)
        {
            SharedCard? written = edited.LastOrDefault(c => c.Text is not null && c.Text != visit.Card(c.Id)?.Text);
            unsent(new Unsent(why, [.. cards.Select(c => c.Key), .. lines.Select(l => l.Key)], written));
        }
        else if (left.Count > 0)
        {
            unsent(new Unsent(refused is null ? null : refused.Text?.Length > SharedCards.MaxCardBytes ? ShareRefusal.Size : ShareRefusal.Kind, left, refused));
        }
    }
}
