using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Maswadda.Application.Ports;

namespace Maswadda.Application.Automation;

[JsonConverter(typeof(JsonStringEnumConverter<HappenedKind>))]
public enum HappenedKind
{
    /// <summary>An event was seen, or a hook did its work.</summary>
    Done = 0,

    /// <summary>A hook left it alone, and says why.</summary>
    Skipped,

    Failed,

    /// <summary>A hook waits for the user's yes.</summary>
    Asked
}

/// <summary>One line of a card's short history.</summary>
public sealed record Happened(DateTimeOffset At, string Text, HappenedKind Kind = HappenedKind.Done);

/// <summary>The user's yes to run one card. It ends with a change of anything in <see cref="Fingerprint"/>.</summary>
public sealed record RunPermission(Guid LineId, Guid TargetId, string Fingerprint);

/// <summary>What is kept about an Event or Hook card, or a hook on another card, beside the card.</summary>
public sealed record CardSwitch
{
    public Guid CardId { get; init; }

    /// <summary>For a hook on another card (<see cref="CardHook"/>): that card. <see cref="CardId"/> is then the key of the hook.</summary>
    public Guid? OnCard { get; init; }

    /// <summary>The card on the pad.</summary>
    [JsonIgnore]
    public Guid Card => OnCard ?? CardId;

    public Guid PadId { get; init; }

    public bool IsOn { get; init; }

    /// <summary>The stored text the user switched on; with another text the card is off.</summary>
    public string Hash { get; init; } = string.Empty;

    /// <summary>Why it is off, when it was not the user.</summary>
    public string? OffReason { get; init; }

    /// <summary>The lines of a hook that the user has seen: a line drawn by a guest is not one of them.</summary>
    public IReadOnlyList<Guid> Lines { get; init; } = [];

    public RunPermission? Permission { get; init; }

    /// <summary>What an Event has seen in its repository; null before the first look.</summary>
    public RepositoryMemory? Memory { get; init; }

    /// <summary>The issues a Hook created, newest first.</summary>
    public IReadOnlyList<MadeIssue> Made { get; init; } = [];

    /// <summary>Newest first.</summary>
    public IReadOnlyList<Happened> History { get; init; } = [];
}

/// <summary>
/// The switches of the Event and Hook cards, kept outside the cards (in <c>ui-state.json</c>) under the card's id, its pad
/// and a hash of its text. So a copy, an import, a pasted or shared card and a card somebody else changed are off without
/// anybody having to remember to switch them off.
/// </summary>
public sealed class AutomationSwitches(IUiStateStore store) : IAsyncDisposable
{
    public const string StateKey = "automation-switches";
    public const int MaxHistory = 20;

    private static readonly TimeSpan SaveAfter = TimeSpan.FromSeconds(2);

    private readonly Dictionary<Guid, CardSwitch> _switches = [];
    private readonly object _gate = new();
    private readonly SemaphoreSlim _saving = new(1, 1);
    private readonly CancellationTokenSource _closing = new();
    private bool _isDirty;
    private bool _saveIsDue;

    public bool IsEmpty
    {
        get
        {
            lock (_gate)
            {
                return _switches.Count == 0;
            }
        }
    }

    public static string HashOf(string? text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty)));

    public async Task LoadAsync(CancellationToken ct = default)
    {
        State? state = await store.LoadAsync<State>(StateKey, ct).ConfigureAwait(false);
        lock (_gate)
        {
            foreach (CardSwitch saved in state?.Cards ?? [])
            {
                _switches.TryAdd(saved.CardId, saved);
            }
        }
    }

    public IReadOnlyList<CardSwitch> All()
    {
        lock (_gate)
        {
            return [.. _switches.Values];
        }
    }

    public CardSwitch? Get(Guid cardId)
    {
        lock (_gate)
        {
            return _switches.GetValueOrDefault(cardId);
        }
    }

    /// <summary>On, for exactly this card on this pad with this text.</summary>
    public bool IsOn(Guid cardId, Guid padId, string? text) =>
        Get(cardId) is { IsOn: true } kept && kept.PadId == padId && kept.Hash == HashOf(text);

    /// <summary>Changes what is kept; <paramref name="change"/> gets null for a card without an entry, and null back removes it.</summary>
    public CardSwitch? Change(Guid cardId, Func<CardSwitch?, CardSwitch?> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        CardSwitch? next;
        lock (_gate)
        {
            CardSwitch? before = _switches.GetValueOrDefault(cardId);
            next = change(before);
            if (ReferenceEquals(before, next))
            {
                return next;
            }

            if (next is null)
            {
                _switches.Remove(cardId);
            }
            else
            {
                _switches[cardId] = next;
            }

            _isDirty = true;
            if (_saveIsDue)
            {
                return next;
            }

            _saveIsDue = true;
        }

        _ = Task.Run(SaveSoonAsync);
        return next;
    }

    /// <summary>Adds a line to the short history of a card that has an entry.</summary>
    public void Add(Guid cardId, Happened happened) =>
        Change(cardId, kept => kept is null ? null : kept with { History = [happened, .. kept.History.Take(MaxHistory - 1)] });

    public async Task SaveAsync()
    {
        await _saving.WaitAsync().ConfigureAwait(false);
        try
        {
            State state;
            lock (_gate)
            {
                _saveIsDue = false;
                if (!_isDirty)
                {
                    return;
                }

                _isDirty = false;
                state = new State([.. _switches.Values]);
            }

            await store.SaveAsync(StateKey, state).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                _isDirty = true; // the next change tries again; until then the switches hold in memory
            }
        }
        finally
        {
            _saving.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _closing.CancelAsync().ConfigureAwait(false);
        await SaveAsync().ConfigureAwait(false);
    }

    private async Task SaveSoonAsync()
    {
        try
        {
            await Task.Delay(SaveAfter, _closing.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // closing saves
        }

        await SaveAsync().ConfigureAwait(false);
    }

    private sealed record State(IReadOnlyList<CardSwitch> Cards);
}
