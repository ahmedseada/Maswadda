using Maswadda.Application.CardGraph;
using Maswadda.Domain.Entities;

namespace Maswadda.Application.Sharing;

/// <summary>Cards that a guest deleted together, kept until Maswadda closes, so that the owner can bring them back.</summary>
public sealed record GuestDeletion(Guid Id, Guid BoardId, string Name, DateTimeOffset At, IReadOnlyList<CanvasItem> Cards, IReadOnlyList<CanvasConnection> Lines);

/// <summary>
/// What guests deleted. It is not in the owner's Undo, because the owner did not do it. It outlives the share and the
/// guest: the owner may first remove the guest or stop sharing.
/// </summary>
internal sealed class GuestDeletions
{
    private const int MaxEntries = 2000;
    private const long MaxText = 50_000_000;

    private readonly Lock _gate = new();
    private readonly List<GuestDeletion> _all = [];
    private readonly HashSet<Guid> _madeByGuests = [];

    public IReadOnlyList<GuestDeletion> On(Guid boardId)
    {
        lock (_gate)
        {
            return [.. _all.Where(d => d.BoardId == boardId).Reverse()];
        }
    }

    public void Add(Guid boardId, GuestEdit edit)
    {
        HashSet<Guid> after = [.. edit.Change.ItemsAfter.Select(i => i.Id)];
        List<CanvasItem> gone = [.. edit.Change.ItemsBefore.Where(i => !after.Contains(i.Id)).Select(CanvasItemCopy.Clone)];
        lock (_gate)
        {
            // The guest took a deletion back. It stays the owner's card, however often it is deleted and taken back.
            HashSet<Guid> owners = [.. _all.SelectMany(d => d.Cards).Select(c => c.Id).Where(id => !_madeByGuests.Contains(id))];
            Forget(after);
            _madeByGuests.UnionWith(after.Except(edit.Change.ItemsBefore.Select(i => i.Id)).Except(owners));
            if (gone.Count == 0)
            {
                return;
            }

            _all.Add(new GuestDeletion(Guid.NewGuid(), boardId, edit.Name, DateTimeOffset.Now, gone, [.. edit.Change.ConnectionsBefore]));

            // Cards that guests made go first: nobody can push the owner's cards out by making and deleting many.
            while (_all.Count > 1 && (_all.Count > MaxEntries || _all.Sum(d => d.Cards.Sum(c => (long)(c.TextContent?.Length ?? 0))) > MaxText))
            {
                _all.RemoveAt(Math.Max(0, _all.FindIndex(d => d.Cards.All(c => _madeByGuests.Contains(c.Id)))));
            }
        }
    }

    public GuestDeletion? Take(Guid id)
    {
        lock (_gate)
        {
            int at = _all.FindIndex(d => d.Id == id);
            if (at < 0)
            {
                return null;
            }

            GuestDeletion found = _all[at];
            _all.RemoveAt(at);
            return found;
        }
    }

    public void PutBack(GuestDeletion deletion)
    {
        lock (_gate)
        {
            _all.Add(deletion);
        }
    }

    private void Forget(HashSet<Guid> back)
    {
        for (int i = _all.Count - 1; i >= 0; i--)
        {
            if (_all[i].Cards.Any(c => back.Contains(c.Id)))
            {
                List<CanvasItem> left = [.. _all[i].Cards.Where(c => !back.Contains(c.Id))];
                if (left.Count == 0)
                {
                    _all.RemoveAt(i);
                }
                else
                {
                    _all[i] = _all[i] with { Cards = left };
                }
            }
        }
    }
}
