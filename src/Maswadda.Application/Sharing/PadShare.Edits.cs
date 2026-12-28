using System.Diagnostics;
using Maswadda.Application.CardGraph;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Sharing;

/// <summary>What a guest just changed in the stored pad.</summary>
public sealed record GuestEdit(string Name, CanvasChangeSet Change);

/// <summary>Guests who may edit: every edit is checked here against the pad as it is stored at that moment.</summary>
public sealed partial class PadShare
{
    private const int MaxParts = 1000;
    private const int MaxCards = 5000;
    private const long MaxPadText = 100L * 1024 * 1024;

    /// <summary>One reads or writes the pad at a time, so what was checked is still true when it is written.</summary>
    private readonly SemaphoreSlim _storing = new(1, 1);
    private readonly Dictionary<Guid, Hold> _holds = [];
    private int _locksRev;

    /// <summary>A guest's edit was stored. It is in nobody's undo history here. Comes from any thread, before the next edit is taken.</summary>
    public event Action<GuestEdit>? GuestEdited;

    /// <summary>The cards that guests type in now, with their names.</summary>
    public IReadOnlyDictionary<Guid, string> Locks
    {
        get
        {
            lock (_gate)
            {
                return _holds.Where(h => h.Value.By is not null).ToDictionary(h => h.Key, h => h.Value.By!.Name);
            }
        }
    }

    /// <summary>The owner types in this card, or in none. False when a guest was first. Say it again while the typing goes on.</summary>
    public bool HoldForOwner(Guid? card)
    {
        bool isFree;
        lock (_gate)
        {
            isFree = Take(card, null);
        }

        return isFree;
    }

    /// <summary>Call inside the lock. One card for each person; <paramref name="by"/> is null for the owner.</summary>
    private bool Take(Guid? card, Person? by)
    {
        bool isFree = card is not { } wanted || !_holds.TryGetValue(wanted, out Hold? other) || other.By == by;
        Guid? now = isFree ? card : null;
        bool changed = false;
        foreach (Guid old in _holds.Where(h => h.Value.By == by && h.Key != now).Select(h => h.Key).ToList())
        {
            changed |= _holds.Remove(old);
        }

        if (now is { } mine)
        {
            changed |= !_holds.ContainsKey(mine);
            _holds[mine] = new Hold(by, _options.Time.GetTimestamp());
        }

        if (changed)
        {
            LocksChanged();
        }

        return isFree;
    }

    private void LocksChanged()
    {
        _locksRev++;
        SignalAll();
        Tell();
    }

    /// <summary>Tells without holding up whoever has the lock now.</summary>
    private void Tell() => _ = Task.Run(() => Changed?.Invoke());

    /// <summary>A card is free again when its holder has said nothing for a while.</summary>
    private void EndOldHolds()
    {
        lock (_gate)
        {
            List<Guid> old = [.. _holds.Where(h => _options.Time.GetElapsedTime(h.Value.Since) > _options.LockSilence).Select(h => h.Key)];
            if (old.Count > 0)
            {
                old.ForEach(id => _holds.Remove(id));
                LocksChanged();
            }
        }
    }

    private static bool MayEdit(Person person) => person is { State: SharePersonState.Here, Right: ShareRight.Control };

    private void OnLock(Person person, Guid? card)
    {
        lock (_gate)
        {
            if (MayEdit(person))
            {
                Take(card is { } id && _entries.GetValueOrDefault(id)?.Card is { } on && SharedCards.TypeOf(on) is not null ? card : null, person);
            }
        }
    }

    private void OnAsk(Person person)
    {
        lock (_gate)
        {
            // Somebody who was told no may not knock all the time.
            if (person is not { State: SharePersonState.Here, Right: ShareRight.Preview, Asks: false }
                || (person.ToldNo is { } told && Stopwatch.GetElapsedTime(told) < _options.AskAgain))
            {
                return;
            }

            person.Asks = true;
            PeopleChanged();
        }

        Changed?.Invoke();
    }

    private async Task OnEditAsync(Guest guest, Person person, ShareMessage edit)
    {
        long number = edit.N is > 0 and var given ? given : throw new ShareProtocolException("An edit without a number.");
        if (person.Answer is { } last && last.N == number)
        {
            // The connection broke before the guest had the answer.
            guest.Answer(last);
            return;
        }

        string? why = person.TakesMore(edit, _options) ? null : ShareRefusal.Slow;
        IReadOnlyList<SharedRef>? versions = null;
        if (why is null)
        {
            try
            {
                (why, versions) = await StoreAsync(person, edit).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("A guest's edit could not be stored: {Error}", ex.GetType().Name);
                why = ShareRefusal.Error;
            }
        }

        var answer = new ShareMessage { T = why is null ? ShareMessage.Done : ShareMessage.Refused, N = number, Why = why, Refs = versions };
        person.Answer = why == ShareRefusal.Slow ? person.Answer : answer;
        guest.Answer(answer);
    }

    /// <summary>
    /// The whole edit or nothing. It goes on when the guest's connection breaks in between; the guest hears about it when
    /// it is back.
    /// </summary>
    private async Task<(string? Why, IReadOnlyList<SharedRef>? Versions)> StoreAsync(Person person, ShareMessage edit)
    {
        await _storing.WaitAsync(_stop.Token).ConfigureAwait(false);
        try
        {
            if (!await ReloadAsync(_stop.Token).ConfigureAwait(false))
            {
                return (ShareRefusal.Gone, null);
            }

            (string? why, CanvasChangeSet? change) = await PlanAsync(person, edit).ConfigureAwait(false);
            if (why is not null || change is null)
            {
                return (why ?? ShareRefusal.Error, null);
            }

            lock (_gate)
            {
                // Reading took a moment; the owner may have taken the right away in it.
                if (!MayEdit(person) || !IsOn)
                {
                    return (ShareRefusal.Preview, null);
                }
            }

            if (!change.IsEmpty)
            {
                // Not stopped halfway: DisposeAsync waits for it.
                await CanvasChangeApplier.ApplyAsync(change, _items, _lines, CancellationToken.None).ConfigureAwait(false);
                person.Keep(change);
                GuestEdited?.Invoke(new GuestEdit(person.Name, change));
                await ReloadAsync(CancellationToken.None).ConfigureAwait(false);
            }

            lock (_gate)
            {
                HashSet<Guid> ids = [.. change.ItemsAfter.Select(i => i.Id), .. change.ConnectionsAfter.Select(l => l.Id)];
                return (null, [.. ids.Where(_entries.ContainsKey).Select(id => new SharedRef(id, _entries[id].Version))]);
            }
        }
        finally
        {
            _storing.Release();
        }
    }

    private async Task<(string? Why, CanvasChangeSet? Change)> PlanAsync(Person person, ShareMessage edit)
    {
        IReadOnlyList<SharedCard> sentCards = edit.Cards ?? [];
        IReadOnlyList<SharedLine> sentLines = edit.Lines ?? [];
        Dictionary<Guid, SharedRef> drops = (edit.Refs ?? []).OfType<SharedRef>().GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        if (sentCards.Count + sentLines.Count + drops.Count > MaxParts)
        {
            return (ShareRefusal.Size, null);
        }

        Dictionary<Guid, Entry> entries;
        lock (_gate)
        {
            if (!MayEdit(person))
            {
                return (ShareRefusal.Preview, null);
            }

            entries = new Dictionary<Guid, Entry>(_entries);
            if (sentCards.Select(c => c?.Id).Concat(drops.Keys.Cast<Guid?>()).Any(id => id is { } card && _holds.TryGetValue(card, out Hold? hold) && hold.By != person))
            {
                return (ShareRefusal.Locked, null);
            }
        }

        Dictionary<Guid, SharedCard> open = entries.Where(e => e.Value.Card is { } c && SharedCards.TypeOf(c) is not null).ToDictionary(e => e.Key, e => e.Value.Card!);
        IReadOnlyList<CanvasConnection> storedLines = await _lines.GetByBoardIdAsync(BoardId).ConfigureAwait(false);
        foreach ((Guid id, SharedRef drop) in drops)
        {
            Entry? entry = entries.GetValueOrDefault(id);
            string? why = entry is null || entry.Text.Length == 0 ? ShareRefusal.Gone
                : entry.Card is not null && !open.ContainsKey(id) ? ShareRefusal.Kind
                : entry.Line is { } line && (!open.ContainsKey(line.From) || !open.ContainsKey(line.To)) ? ShareRefusal.Kind
                : entry.Version != drop.V ? ShareRefusal.Changed
                : null;
            if (why is not null)
            {
                return (why, null);
            }
        }

        if (sentCards.Any(c => c?.Text?.Length > SharedCards.MaxCardBytes))
        {
            return (ShareRefusal.Size, null);
        }

        // ---- Cards ----
        HashSet<Guid> onPad = [.. entries.Where(e => e.Value.Card is not null).Select(e => e.Key).Concat(sentCards.OfType<SharedCard>().Select(c => c.Id)).Except(drops.Keys)];
        var before = new List<CanvasItem>();
        var after = new List<CanvasItem>();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (SharedCard? sent in sentCards)
        {
            if (SharedCards.Clean(sent, onPad) is not { } card || SharedCards.TypeOf(card) is not { } type || drops.ContainsKey(card.Id) || after.Exists(i => i.Id == card.Id))
            {
                return (ShareRefusal.Kind, null);
            }

            if (System.Text.Encoding.UTF8.GetByteCount(ShareMessage.Text(card)) > SharedCards.MaxCardBytes)
            {
                return (ShareRefusal.Size, null);
            }

            CanvasItem? original = await _items.GetByIdAsync(card.Id).ConfigureAwait(false);
            CanvasItem? edited;
            if (entries.GetValueOrDefault(card.Id) is { Text.Length: > 0 } entry)
            {
                if (original is null || original.BoardId != BoardId || entry.Card is null)
                {
                    return (ShareRefusal.Gone, null);
                }

                if (!open.TryGetValue(card.Id, out SharedCard? shown) || SharedCards.TypeOf(shown) != type)
                {
                    return (ShareRefusal.Kind, null);
                }

                if (entry.Version != card.V)
                {
                    return (ShareRefusal.Changed, null);
                }

                if (type is CanvasItemType.Timer or CanvasItemType.Reminder && card.Text != shown.Text && !person.TakesAlarm(_options))
                {
                    return (ShareRefusal.Slow, null);
                }

                before.Add(original);
                edited = SharedCardMerge.Merge(original, shown, card, onPad, now);
            }
            else if (original is not null || card.V != 0)
            {
                // A card of another pad, or a change of one that somebody deleted.
                return (ShareRefusal.Gone, null);
            }
            else
            {
                if (type is CanvasItemType.Timer or CanvasItemType.Reminder && !person.TakesAlarm(_options))
                {
                    return (ShareRefusal.Slow, null);
                }

                // Taking back their own deletion brings the owner's card back, with what guests do not see of it.
                edited = person.Deleted(card.Id) is { } deleted
                    ? SharedCardMerge.Merge(deleted, SharedCards.From(deleted, onPad, null), card, onPad, now)
                    : SharedCardMerge.New(card, BoardId, now);
            }

            if (edited is null)
            {
                return (ShareRefusal.Kind, null);
            }

            after.Add(edited);
        }

        if (onPad.Count > MaxCards || (after.Count > before.Count && entries.Values.Sum(e => (long)e.Text.Length) > MaxPadText))
        {
            return (ShareRefusal.Full, null);
        }

        // ---- Lines ----
        HashSet<Guid> ends = [.. open.Keys.Concat(after.Select(i => i.Id)).Except(drops.Keys)];
        var linesAfter = new List<CanvasConnection>();
        foreach (SharedLine? sent in sentLines)
        {
            if (SharedCards.Clean(sent) is not { } line || linesAfter.Exists(l => l.Id == line.Id) || entries.GetValueOrDefault(line.Id) is { Text.Length: > 0 }
                || await _lines.GetByIdAsync(line.Id).ConfigureAwait(false) is not null)
            {
                return (ShareRefusal.Kind, null);
            }

            CanvasConnection? deleted = person.DeletedLine(line.Id);
            bool isBack = deleted is not null && deleted.SourceItemId == line.From && deleted.TargetItemId == line.To && onPad.Contains(line.From) && onPad.Contains(line.To);
            if (!isBack && (!ends.Contains(line.From) || !ends.Contains(line.To)))
            {
                // A line to a placeholder can mean something to the card behind it.
                return (onPad.Contains(line.From) && onPad.Contains(line.To) ? ShareRefusal.Kind : ShareRefusal.Gone, null);
            }

            linesAfter.Add(isBack ? deleted! : CanvasConnection.Rehydrate(line.Id, BoardId, line.From, line.To, line.Label, (ConnectionStyle)line.Style, now));
        }

        foreach (Guid id in drops.Keys.Where(id => entries[id].Card is not null))
        {
            if (await _items.GetByIdAsync(id).ConfigureAwait(false) is not { } item || item.BoardId != BoardId)
            {
                return (ShareRefusal.Gone, null);
            }

            before.Add(item);
        }

        List<CanvasConnection> linesBefore = [.. storedLines.Where(l => drops.ContainsKey(l.Id) || drops.ContainsKey(l.SourceItemId) || drops.ContainsKey(l.TargetItemId))];

        // Cards the guest does not see go along with their panel too.
        var change = new CanvasChangeSet($"Edit by {person.Name}", before, after, linesBefore, linesAfter);
        return (null, await PanelRules.FollowAsync(_items, change, isDecided: true, now).ConfigureAwait(false));
    }

    private sealed record Hold(Person? By, long Since);
}
