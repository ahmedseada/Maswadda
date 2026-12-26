using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.AppWindows;

/// <summary>
/// Steps of the undo history show in every window at once. Some things are saved past it (a chat's answer, an alert, an MCP
/// tool, a guest of a shared pad), so while app windows are open this looks whether the database changed and brings the
/// boards of the same pad up to date. All reading and comparing with the last look is in the background.
/// </summary>
internal sealed class AppWindowFollower(
    IStoreChangeWatch watch, BoardWorkspaceService workspace, ICanvasItemRepository items, IConnectionRepository connections, IUiDeliveryBus bus, Func<IReadOnlyList<BoardViewModel>> boards, Func<Guid, Task> padIsGone, ILogger logger) : IDisposable
{
    internal static readonly TimeSpan LookEvery = TimeSpan.FromMilliseconds(400);

    // A card that is being saved here is in the database before this window's view of it is told. So a difference counts only
    // when it is still there after this time.
    private static readonly TimeSpan LookAgainAfter = TimeSpan.FromMilliseconds(150);

    // Something that stays newer in a window (typed and not saved) is given up after this many looks; the next change starts again.
    private const int MostLooks = 200;

    private readonly CancellationTokenSource _closed = new();
    private readonly Dictionary<Guid, Pad> _pads = [];
    private bool _isRunning;

    /// <summary>Starts looking. Call when a window opens; it ends by itself when there is none.</summary>
    public void Start()
    {
        if (!_isRunning && !_closed.IsCancellationRequested)
        {
            _isRunning = true;
            _ = RunAsync();
        }
    }

    public void Dispose() => _closed.Cancel();

    private async Task RunAsync()
    {
        try
        {
            await using IStoreChangeReader reader = await Task.Run(() => watch.OpenAsync(_closed.Token));
            long? seen = null;
            while (boards() is { Count: > 0 } open)
            {
                long now = await Task.Run(() => reader.ReadAsync(_closed.Token));
                Guid[] pads = [.. open.Select(b => b.ActiveBoard?.Id).OfType<Guid>().Distinct()];
                bool isNew = seen != now;
                seen = now;
                foreach (Guid gone in _pads.Keys.Except(pads).ToList())
                {
                    _pads.Remove(gone);
                }

                foreach (Guid id in pads)
                {
                    if (!_pads.TryGetValue(id, out Pad? pad))
                    {
                        _pads[id] = pad = new Pad();
                    }

                    if (isNew || pad.Waiting.Count > 0 || pad.LinesWait || pad.Known is null)
                    {
                        await LookAsync(id, pad);
                    }
                }

                await Task.Delay(_pads.Values.Any(p => p.Waiting.Count > 0 || p.LinesWait) ? LookAgainAfter : LookEvery, _closed.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Maswadda ends.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Following the changes of the pads in app windows stopped.");
        }
        finally
        {
            _isRunning = false;
        }
    }

    private async Task LookAsync(Guid id, Pad pad)
    {
        Dictionary<Guid, CanvasItem>? known = pad.Known;
        HashSet<Guid> waiting = [.. pad.Waiting];
        (IReadOnlyList<CanvasConnection>? stored, Dictionary<Guid, CanvasItem> cards, HashSet<Guid> changed) = await Task.Run(async () =>
        {
            // Not LoadBoardAsync: that shows its progress to the user.
            IReadOnlyList<CanvasConnection>? links = await workspace.GetBoardAsync(id, _closed.Token).ConfigureAwait(false) is null
                ? null
                : await connections.GetByBoardIdAsync(id, _closed.Token).ConfigureAwait(false);
            Dictionary<Guid, CanvasItem> now = links is null ? [] : (await items.GetByBoardIdAsync(id, _closed.Token).ConfigureAwait(false)).ToDictionary(i => i.Id);
            HashSet<Guid> differs = links is null ? [] : known is null
                ? [.. now.Keys]
                : [.. now.Values.Where(i => !known.TryGetValue(i.Id, out CanvasItem? before) || !CanvasItemCopy.SameState(before, i)).Select(i => i.Id), .. known.Keys.Where(k => !now.ContainsKey(k))];
            return (links, now, differs);
        });
        if (stored is null)
        {
            _pads.Remove(id);
            await padIsGone(id);
            return;
        }

        // The same difference twice: nothing that is still on its way.
        Dictionary<Guid, CanvasItem?> ripe = waiting.Where(w => !changed.Contains(w)).ToDictionary(w => w, w => cards.GetValueOrDefault(w));
        pad.Known = cards;
        HashSet<Guid> lines = [.. stored.Select(c => c.Id)];
        bool linesAreStill = pad.Lines is null || pad.Lines.SetEquals(lines);
        pad.Lines = lines;
        HashSet<Guid> later = [.. changed];
        if (ripe.Count > 0 || (linesAreStill && pad.LinesWait))
        {
            await bus.RunOnUiAsync(() =>
            {
                foreach (BoardViewModel board in boards().Where(b => b.ActiveBoard?.Id == id))
                {
                    // Copies: each window changes its own.
                    later.UnionWith(board.TakeStored(
                        ripe.ToDictionary(r => r.Key, r => r.Value is null ? null : CanvasItemCopy.Clone(r.Value)),
                        linesAreStill ? [.. stored.Select(CanvasItemCopy.Clone)] : [.. board.Connections.Select(c => c.Model)]));
                }
            });
        }

        pad.LinesWait = !linesAreStill || changed.Count > 0;
        pad.Looks = changed.Count > 0 ? 0 : pad.Looks + 1;
        pad.Waiting = pad.Looks < MostLooks ? later : [];
    }

    private sealed class Pad
    {
        public Dictionary<Guid, CanvasItem>? Known { get; set; }

        public HashSet<Guid>? Lines { get; set; }

        public bool LinesWait { get; set; }

        public HashSet<Guid> Waiting { get; set; } = [];

        public int Looks { get; set; }
    }
}
