namespace Maswadda.Application.Sharing;

/// <summary>A guest's change that the owner's side did not take. <paramref name="Text"/> is what they had written in a card of the type <paramref name="Kind"/>, so that it is not lost.</summary>
public sealed record RefusedEdit(string Why, IReadOnlyList<Guid> Ids, string Title, string? Text, string? Kind = null);

/// <summary>
/// What a guest changed and the owner's side has not confirmed yet, over the last confirmed state of the pad. The guest
/// sees the pad with these edits in it. One edit is on its way at a time, so each is made on a version that is known.
/// </summary>
internal sealed class GuestEdits
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, SharedCard> _cards = [];
    private readonly Dictionary<Guid, SharedLine> _lines = [];
    private readonly List<Waiting> _waiting = [];
    private (Guid Card, int V)? _typing;
    private long _number;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _waiting.Count;
            }
        }
    }

    /// <summary>The cards and lines with changes that are not saved yet.</summary>
    public IReadOnlyList<Guid> Unsaved
    {
        get
        {
            lock (_gate)
            {
                return [.. _waiting.SelectMany(w => w.Ids).Distinct()];
            }
        }
    }

    /// <summary>A card as the guest sees it now.</summary>
    public SharedCard? Card(Guid id)
    {
        lock (_gate)
        {
            return Shown(id);
        }
    }

    public IReadOnlyList<SharedCard> Cards
    {
        get
        {
            lock (_gate)
            {
                return [.. _cards.Keys.Union(_waiting.SelectMany(w => w.Cards.Keys)).Select(Shown).OfType<SharedCard>()];
            }
        }
    }

    public IReadOnlyList<SharedLine> Lines
    {
        get
        {
            lock (_gate)
            {
                HashSet<Guid> dropped = [.. _waiting.SelectMany(w => w.Drops)];
                return [.. _lines.Values.Concat(_waiting.SelectMany(w => w.Lines.Values)).Where(l => !dropped.Contains(l.Id) || _waiting.FindLastIndex(w => w.Lines.ContainsKey(l.Id)) > _waiting.FindLastIndex(w => w.Drops.Contains(l.Id)))
                    .Where(l => Shown(l.From) is not null && Shown(l.To) is not null)
                    .DistinctBy(l => l.Id)];
            }
        }
    }

    /// <summary>A card the guest types in keeps the version it had when they began: what others change meanwhile must not be overwritten.</summary>
    public void Typing(Guid? card)
    {
        lock (_gate)
        {
            if (card != _typing?.Card)
            {
                _typing = card is { } id && _cards.TryGetValue(id, out SharedCard? now) ? (id, now.V) : null;
            }
        }
    }

    /// <summary>Takes a change over; false when nothing is different from what the guest already sees.</summary>
    public bool Add(IReadOnlyList<SharedCard> cards, IReadOnlyList<SharedLine> lines, IReadOnlyList<Guid> drops)
    {
        lock (_gate)
        {
            var edit = new Waiting(++_number);
            foreach (SharedCard card in cards)
            {
                SharedCard? shown = Shown(card.Id);
                if (shown is null || !SameContent(shown, card))
                {
                    edit.Cards[card.Id] = card with { File = shown?.File ?? card.File };
                    Base(edit, card.Id, _cards.GetValueOrDefault(card.Id)?.V);
                }
            }

            foreach (SharedLine line in lines.Where(l => !_lines.ContainsKey(l.Id) || _waiting.Exists(w => w.Drops.Contains(l.Id))))
            {
                edit.Lines[line.Id] = line with { V = 0 };
            }

            foreach (Guid id in drops)
            {
                edit.Drops.Add(id);
                Base(edit, id, _cards.GetValueOrDefault(id)?.V ?? _lines.GetValueOrDefault(id)?.V);
            }

            if (!edit.Ids.Any())
            {
                return false;
            }

            _waiting.Add(edit);
            return true;
        }
    }

    /// <summary>The oldest edit as a message.</summary>
    public ShareMessage? Next()
    {
        lock (_gate)
        {
            if (_waiting.Count == 0)
            {
                return null;
            }

            Waiting edit = _waiting[0];
            return new ShareMessage
            {
                T = ShareMessage.Edit,
                N = edit.Number,
                Cards = edit.Cards.Count == 0 ? null : [.. edit.Cards.Values.Select(c => c with { V = edit.Bases.GetValueOrDefault(c.Id), File = null })],
                Lines = edit.Lines.Count == 0 ? null : [.. edit.Lines.Values],
                Refs = edit.Drops.Count == 0 ? null : [.. edit.Drops.Select(id => new SharedRef(id, edit.Bases.GetValueOrDefault(id)))]
            };
        }
    }

    /// <summary>The owner's side took the edit <paramref name="number"/>. Returns what the guest sees from here on.</summary>
    public PadVisitStep? Confirm(long number, IReadOnlyList<SharedRef> versions)
    {
        lock (_gate)
        {
            if (_waiting.Count == 0 || _waiting[0].Number != number)
            {
                return null;
            }

            Waiting done = _waiting[0];
            _waiting.RemoveAt(0);
            foreach (SharedRef now in versions)
            {
                foreach (Waiting later in _waiting.Where(w => w.Bases.ContainsKey(now.Id)))
                {
                    later.Bases[now.Id] = now.V;
                }

                _typing = _typing?.Card == now.Id ? (now.Id, now.V) : _typing;
            }

            // Something else than was asked for can be stored, for example an address without its variable.
            return View([.. done.Cards.Values.Where(c => _cards.GetValueOrDefault(c.Id) is not { } stored || !SameContent(stored, c)).Select(c => c.Id), .. done.Lines.Keys, .. done.Drops], []);
        }
    }

    /// <summary>The owner's side did not take it. Later edits of the same cards were made on it, so they go too.</summary>
    public (RefusedEdit Refused, PadVisitStep View)? Refuse(long number, string why)
    {
        lock (_gate)
        {
            if (_waiting.Count == 0 || _waiting[0].Number != number)
            {
                return null;
            }

            return Undo(_waiting[0], why);
        }
    }

    /// <summary>The visit is over: what is not saved now never will be.</summary>
    public IReadOnlyList<RefusedEdit> RefuseAll(string why)
    {
        lock (_gate)
        {
            var all = new List<RefusedEdit>();
            while (_waiting.Count > 0)
            {
                all.Add(Undo(_waiting[0], why).Refused);
            }

            return all;
        }
    }

    /// <summary>
    /// A new state from the owner's side. Cards with an edit of the guest that is still on its way stay as the guest sees
    /// them until the answer to it is there.
    /// </summary>
    public PadVisitStep Take(PadVisitStep step)
    {
        lock (_gate)
        {
            var foreign = new HashSet<Guid>();
            if (step.IsWhole)
            {
                _cards.Clear();
                _lines.Clear();
            }

            foreach (Guid id in step.Gone)
            {
                bool wasThere = _cards.Remove(id) | _lines.Remove(id);
                if (wasThere && !_waiting.Exists(w => w.Drops.Contains(id)))
                {
                    foreign.Add(id);
                }
            }

            foreach (SharedCard card in step.Cards)
            {
                if (!_waiting.Exists(w => w.Cards.GetValueOrDefault(card.Id) is { } mine && SameContent(mine, card)))
                {
                    foreign.Add(card.Id);
                }

                _cards[card.Id] = card;
            }

            step.Lines.ToList().ForEach(l => _lines[l.Id] = l);
            HashSet<Guid> waiting = [.. _waiting.SelectMany(w => w.Ids)];
            return step with
            {
                Cards = [.. step.Cards.Where(c => !waiting.Contains(c.Id)), .. step.IsWhole ? waiting.Select(Shown).OfType<SharedCard>() : []],
                Lines = [.. step.Lines.Where(l => !waiting.Contains(l.Id)), .. step.IsWhole ? _waiting.SelectMany(w => w.Lines.Values) : []],
                Gone = [.. step.Gone.Where(id => !waiting.Contains(id))],
                Foreign = [.. foreign]
            };
        }
    }

    private (RefusedEdit Refused, PadVisitStep View) Undo(Waiting first, string why)
    {
        HashSet<Guid> ids = [.. first.Ids];
        List<Waiting> lost = [first];
        foreach (Waiting later in _waiting.Skip(1).ToList())
        {
            if (later.Ids.Any(ids.Contains) || later.Lines.Values.Any(l => ids.Contains(l.From) || ids.Contains(l.To)))
            {
                lost.Add(later);
                ids.UnionWith(later.Ids);
            }
        }

        SharedCard? written = lost.SelectMany(w => w.Cards.Values).LastOrDefault(c => c.Text is not null && c.Text != _cards.GetValueOrDefault(c.Id)?.Text);
        string title = (written ?? lost.SelectMany(w => w.Cards.Values).FirstOrDefault() ?? ids.Select(id => _cards.GetValueOrDefault(id)).FirstOrDefault(c => c is not null))?.Title ?? "Card";
        lost.ForEach(w => _waiting.Remove(w));
        return (new RefusedEdit(why, [.. ids], title, written?.Text, written?.Kind), View([.. ids], [.. ids]));
    }

    /// <summary>The state of some cards and lines as the guest sees them; what is not there is gone.</summary>
    private PadVisitStep View(IReadOnlyList<Guid> ids, IReadOnlyList<Guid> foreign)
    {
        IReadOnlyList<SharedLine> lines = Lines;
        List<SharedCard> cards = [.. ids.Select(Shown).OfType<SharedCard>()];
        HashSet<Guid> cardIds = [.. cards.Select(c => c.Id)];
        // Lines of a card that comes back come back with it.
        List<SharedLine> shown = [.. lines.Where(l => ids.Contains(l.Id) || cardIds.Contains(l.From) || cardIds.Contains(l.To))];
        HashSet<Guid> there = [.. cardIds, .. shown.Select(l => l.Id)];
        return new PadVisitStep(false, null, cards, shown, [.. ids.Where(id => !there.Contains(id))]) { Foreign = foreign };
    }

    private SharedCard? Shown(Guid id)
    {
        for (int i = _waiting.Count - 1; i >= 0; i--)
        {
            if (_waiting[i].Cards.TryGetValue(id, out SharedCard? mine))
            {
                return mine;
            }

            if (_waiting[i].Drops.Contains(id))
            {
                return null;
            }
        }

        return _cards.GetValueOrDefault(id);
    }

    private void Base(Waiting edit, Guid id, int? confirmed)
    {
        // An earlier edit of the same card on its way sets it when it is confirmed; one that was never there has none.
        int? typed = _typing is { } typing && typing.Card == id ? typing.V : null;
        edit.Bases[id] = _waiting.Exists(w => w.Drops.Contains(id)) ? 0 : typed ?? confirmed ?? 0;
    }

    private static bool SameContent(SharedCard a, SharedCard b) =>
        (a with { V = 0, File = null, Reactions = null, Milliseconds = null }) == (b with { V = 0, File = null, Reactions = null, Milliseconds = null })
        && (a.Reactions ?? []).SequenceEqual(b.Reactions ?? []);

    private sealed class Waiting(long number)
    {
        public long Number { get; } = number;
        public Dictionary<Guid, SharedCard> Cards { get; } = [];
        public Dictionary<Guid, SharedLine> Lines { get; } = [];
        public HashSet<Guid> Drops { get; } = [];

        /// <summary>The version each card and line had when the edit was made.</summary>
        public Dictionary<Guid, int> Bases { get; } = [];
        public IEnumerable<Guid> Ids => Cards.Keys.Concat(Lines.Keys).Concat(Drops);
    }
}
