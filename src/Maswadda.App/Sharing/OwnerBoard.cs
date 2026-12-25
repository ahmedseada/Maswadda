using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Domain.Entities;

namespace Maswadda.App.Sharing;

/// <summary>
/// The owner's own board while guests edit its pad: their changes appear in it without taking the owner's selection or
/// caret, the cards they type in say so, and the card the owner types in is kept for the owner.
/// </summary>
public sealed class OwnerBoard(BoardViewModel board, PadShares shares, IUiDeliveryBus bus, INotificationCenter notifications)
{
    private readonly HashSet<PadShare> _followed = [];
    private CardTyping? _typing;
    private long? _toldOfDeletion;

    /// <param name="canvas">The canvas that shows the board.</param>
    public void Attach(UIElement canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        _typing = new CardTyping(canvas, Hold, () => canvas.Focus()) { IsShared = () => OpenShare() is not null };
        board.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BoardViewModel.ActiveBoard))
            {
                // After the cards of the pad are there.
                canvas.Dispatcher.BeginInvoke(ShowHolds);
            }
        };
    }

    public void Follow(PadShare share)
    {
        ArgumentNullException.ThrowIfNull(share);
        _followed.RemoveWhere(s => !s.IsOn);
        if (_followed.Add(share))
        {
            share.GuestEdited += edit => OnGuestEdited(share.BoardId, edit);
        }
    }

    /// <summary>The owner types in a card of the open pad, or in none.</summary>
    public bool Hold(Guid? card)
    {
        PadShare? open = OpenShare();
        foreach (PadShare other in _followed.Where(s => s != open))
        {
            other.HoldForOwner(null);
        }

        return open?.HoldForOwner(card) ?? true;
    }

    /// <summary>The names of guests on the cards they type in.</summary>
    public void ShowHolds()
    {
        IReadOnlyDictionary<Guid, string>? locks = OpenShare()?.Locks;
        if (_typing?.Card is { } mine && locks?.ContainsKey(mine) == true)
        {
            _typing.Leave();
        }

        board.ShowHolds(id => locks?.GetValueOrDefault(id));
    }

    /// <summary>Shows a change that is already stored in the open pad, as nobody's step.</summary>
    public void Mirror(Guid pad, CanvasChangeSet change)
    {
        if (board.ActiveBoard?.Id == pad)
        {
            board.MirrorOthers(change, _typing?.Card);
            ShowHolds();
        }
    }

    private PadShare? OpenShare() => board.ActiveBoard is { } pad ? shares.Of(pad.Id) : null;

    /// <summary>Comes before the guest's next edit is taken, so an Undo of the owner cannot take a guest's change back.</summary>
    private void OnGuestEdited(Guid pad, GuestEdit edit)
    {
        HashSet<Guid> after = [.. edit.Change.ItemsAfter.Select(i => i.Id)];
        List<CanvasItem> deleted = [.. edit.Change.ItemsBefore.Where(i => !after.Contains(i.Id))];
        board.History?.ChangedByOthers(
            pad,
            [.. after, .. edit.Change.ConnectionsBefore.Concat(edit.Change.ConnectionsAfter).Select(l => l.Id)],
            [.. deleted.Select(i => i.Id)],
            edit.Name);
        _ = bus.RunOnUiAsync(() =>
        {
            Mirror(pad, edit.Change);

            // Somebody who deletes card by card is told of once.
            if (deleted.Count > 0 && (_toldOfDeletion is not { } told || Environment.TickCount64 - told > 10_000))
            {
                _toldOfDeletion = Environment.TickCount64;
                notifications.Publish(
                    deleted.Count == 1 ? $"{edit.Name} deleted “{deleted[0].Title}”" : $"{edit.Name} deleted {deleted.Count} cards",
                    "Bring it back in the share panel, under “Deleted by guests”.");
            }
        });
    }
}
