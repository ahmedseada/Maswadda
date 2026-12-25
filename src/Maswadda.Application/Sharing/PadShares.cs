using System.Net;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Sharing;

/// <summary>The pads that are shared now. Nothing is remembered: after a restart nothing is shared until the user shares it.</summary>
public sealed class PadShares(
    IShareTransport transport, IBoardRepository boards, ICanvasItemRepository items, IConnectionRepository lines, IStoreChangeWatch watch, ISharedFiles files,
    ILogger<PadShare> logger, ShareOptions? options = null) : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, PadShare> _shares = [];
    private readonly GuestDeletions _deletions = new();

    /// <summary>A pad began or stopped being shared, or what guests deleted is another list. Comes from any thread.</summary>
    public event Action? Changed;

    public PadShare? Of(Guid boardId)
    {
        lock (_gate)
        {
            return _shares.GetValueOrDefault(boardId);
        }
    }

    public async Task<PadShare> StartAsync(Guid boardId, string ownerName, IPAddress address, CancellationToken ct = default)
    {
        if (Of(boardId) is { } running)
        {
            return running;
        }

        PadShare share = await PadShare.StartAsync(boardId, ownerName, address, transport, boards, items, lines, watch, files, logger, options, ct).ConfigureAwait(false);
        PadShare? other;
        lock (_gate)
        {
            other = _shares.GetValueOrDefault(boardId);
            if (other is null)
            {
                _shares[boardId] = share;
            }
        }

        if (other is not null)
        {
            await share.DisposeAsync().ConfigureAwait(false);
            return other;
        }

        share.GuestEdited += edit =>
        {
            _deletions.Add(boardId, edit);
            if (edit.Change.ItemsBefore.Count > 0 || edit.Change.ItemsAfter.Count > 0)
            {
                Task.Run(() => Changed?.Invoke());
            }
        };
        share.Changed += () => Forget(share);
        Forget(share);
        Changed?.Invoke();
        return share;
    }

    /// <summary>What guests deleted on a pad since Maswadda started, the last first. It stays after the sharing ends.</summary>
    public IReadOnlyList<GuestDeletion> DeletedByGuests(Guid boardId) => _deletions.On(boardId);

    /// <summary>
    /// Puts cards that a guest deleted back where they were, whole, also with what guests never saw of them. Returns what
    /// was written; null when nothing was left to bring back.
    /// </summary>
    public async Task<CanvasChangeSet?> BringBackAsync(Guid deletion, CancellationToken ct = default)
    {
        if (_deletions.Take(deletion) is not { } found)
        {
            return null;
        }

        try
        {
            if (await boards.GetByIdAsync(found.BoardId, ct).ConfigureAwait(false) is null)
            {
                return null;
            }

            var cards = new List<CanvasItem>();
            foreach (CanvasItem card in found.Cards)
            {
                if (await items.GetByIdAsync(card.Id, ct).ConfigureAwait(false) is null)
                {
                    cards.Add(card);
                }
            }

            HashSet<Guid> there = [.. (await items.GetByBoardIdAsync(found.BoardId, ct).ConfigureAwait(false)).Concat(cards).Select(i => i.Id)];
            var back = new List<CanvasConnection>();
            foreach (CanvasConnection line in found.Lines.Where(l => there.Contains(l.SourceItemId) && there.Contains(l.TargetItemId)))
            {
                if (await lines.GetByIdAsync(line.Id, ct).ConfigureAwait(false) is null)
                {
                    back.Add(line);
                }
            }

            var change = new CanvasChangeSet("Bring back what a guest deleted", [], cards, [], back);
            await CanvasChangeApplier.ApplyAsync(change, items, lines, ct).ConfigureAwait(false);
            Changed?.Invoke();
            return change.IsEmpty ? null : change;
        }
        catch
        {
            _deletions.PutBack(found);
            throw;
        }
    }

    public async Task StopAsync(Guid boardId)
    {
        if (Of(boardId) is { } share)
        {
            await share.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<PadShare> all;
        lock (_gate)
        {
            all = [.. _shares.Values];
        }

        await Task.WhenAll(all.Select(s => s.DisposeAsync().AsTask())).ConfigureAwait(false);
    }

    /// <summary>A share also ends by itself, when its pad is deleted.</summary>
    private void Forget(PadShare share)
    {
        if (share.IsOn)
        {
            return;
        }

        lock (_gate)
        {
            if (_shares.GetValueOrDefault(share.BoardId) != share)
            {
                return;
            }

            _shares.Remove(share.BoardId);
        }

        Changed?.Invoke();
    }
}
