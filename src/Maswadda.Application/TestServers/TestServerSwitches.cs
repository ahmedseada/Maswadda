using Maswadda.Application.Automation;
using Maswadda.Application.Ports;

namespace Maswadda.Application.TestServers;

/// <summary>What the user of this computer allowed one card, for exactly the text the card had then.</summary>
public sealed record TestServerSwitch(Guid Card, Guid Pad, string Hash)
{
    /// <summary>The address of this PC at which its network may open the site; null for this PC only.</summary>
    public string? Network { get; init; }

    /// <summary>The box may reach the port that the card names.</summary>
    public bool Reaches { get; init; }
}

/// <summary>
/// The user's yes to open a Test Server to the network and to let its box reach a port. It is kept outside the card, under the card's id,
/// its pad and a hash of its text, like the switches of hooks. So a copy, an import, a shared card and a card somebody else changed
/// have none.
/// </summary>
public sealed class TestServerSwitches(IUiStateStore store)
{
    public const string StateKey = "test-server-switches";

    private readonly SemaphoreSlim _one = new(1, 1);
    private volatile IReadOnlyDictionary<Guid, TestServerSwitch>? _all;

    /// <summary>False until they were read; <see cref="Get"/> says "nothing allowed" until then.</summary>
    public bool IsLoaded => _all is not null;

    public Task LoadAsync() => ChangeAsync(null);

    /// <summary>Null when nothing is allowed.</summary>
    public TestServerSwitch? Get(Guid card, Guid pad, string text) =>
        _all?.GetValueOrDefault(card) is { } kept && kept.Pad == pad && kept.Hash == AutomationSwitches.HashOf(text) ? kept : null;

    public Task SetAsync(Guid card, Guid pad, string text, string? network, bool reaches) => ChangeAsync(all =>
    {
        if (network is null && !reaches)
        {
            return all.Remove(card);
        }

        all[card] = new TestServerSwitch(card, pad, AutomationSwitches.HashOf(text)) { Network = network, Reaches = reaches };
        return true;
    });

    /// <summary>The card is gone; bringing it back brings it back closed.</summary>
    public Task ForgetAsync(IReadOnlyCollection<Guid> cards) => ChangeAsync(all => cards.Count(all.Remove) > 0);

    private Task ChangeAsync(Func<Dictionary<Guid, TestServerSwitch>, bool>? change) => Task.Run(async () =>
    {
        await _one.WaitAsync().ConfigureAwait(false);
        try
        {
            _all ??= ((await store.LoadAsync<State>(StateKey).ConfigureAwait(false))?.Cards ?? []).DistinctBy(s => s.Card).ToDictionary(s => s.Card);
            var next = new Dictionary<Guid, TestServerSwitch>(_all);
            if (change?.Invoke(next) == true)
            {
                _all = next; // holds also when it can't be saved
                await store.SaveAsync(StateKey, new State([.. next.Values])).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It holds until Maswadda closes, and then it is off.
        }
        finally
        {
            _one.Release();
        }
    });

    private sealed record State(IReadOnlyList<TestServerSwitch> Cards);
}
