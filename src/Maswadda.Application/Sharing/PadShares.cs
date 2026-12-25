using System.Net;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Sharing;

/// <summary>The pads that are shared now. Nothing is remembered: after a restart nothing is shared until the user shares it.</summary>
public sealed class PadShares(
    IShareTransport transport, IBoardRepository boards, ICanvasItemRepository items, IConnectionRepository lines, IStoreChangeWatch watch, ISharedFiles files,
    ILogger<PadShare> logger, ShareOptions? options = null) : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, PadShare> _shares = [];

    /// <summary>A pad began or stopped being shared. Comes from any thread.</summary>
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

        share.Changed += () => Forget(share);
        Forget(share);
        Changed?.Invoke();
        return share;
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
