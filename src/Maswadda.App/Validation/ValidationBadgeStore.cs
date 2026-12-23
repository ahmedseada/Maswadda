using Maswadda.Application.Validation;

namespace Maswadda.App.Validation;

/// <summary>
/// In-memory state behind every validation badge and "Test results" card: the stored result per card, the runs in
/// progress, and which cards are result cards. Touched on the UI thread only; views listen to <see cref="Changed"/>.
/// </summary>
public sealed class ValidationBadgeStore
{
    private readonly Dictionary<Guid, StoredValidationResult> _results = [];
    private readonly Dictionary<Guid, Guid> _resultCardToSource = [];
    private readonly Dictionary<Guid, string> _running = [];

    /// <summary>The app's store, for badge views created by card templates.</summary>
    /// <remarks>WAVE2-MERGE: when F's ElementChrome lands, its header-extras slot can bind to a view model property instead.</remarks>
    public static ValidationBadgeStore? Current { get; set; }

    /// <summary>Raised with the id of a card whose badge or result-card view must refresh.</summary>
    public event Action<Guid>? Changed;

    public void Load(IEnumerable<StoredValidationResult> stored)
    {
        foreach (StoredValidationResult item in stored)
        {
            Set(item);
        }
    }

    public StoredValidationResult? Get(Guid itemId) => _results.GetValueOrDefault(itemId);

    public StoredValidationResult? GetByResultCard(Guid resultItemId) =>
        _resultCardToSource.TryGetValue(resultItemId, out Guid source) ? Get(source) : null;

    public bool IsRunning(Guid itemId) => _running.ContainsKey(itemId);

    public ValidationBadge? BadgeFor(Guid itemId)
    {
        if (_running.TryGetValue(itemId, out string? command))
        {
            return ValidationBadge.Running(command);
        }

        return _results.TryGetValue(itemId, out StoredValidationResult? stored) ? ValidationBadge.From(stored.Result) : null;
    }

    public void SetRunning(Guid itemId, string command)
    {
        _running[itemId] = command;
        Changed?.Invoke(itemId);
    }

    public void ClearRunning(Guid itemId)
    {
        if (_running.Remove(itemId))
        {
            Changed?.Invoke(itemId);
        }
    }

    public void Set(StoredValidationResult stored)
    {
        if (_results.TryGetValue(stored.ItemId, out StoredValidationResult? previous) && previous.ResultItemId is { } oldCard && oldCard != stored.ResultItemId)
        {
            _resultCardToSource.Remove(oldCard);
            Changed?.Invoke(oldCard);
        }

        _results[stored.ItemId] = stored;
        if (stored.ResultItemId is { } card)
        {
            _resultCardToSource[card] = stored.ItemId;
            Changed?.Invoke(card);
        }

        Changed?.Invoke(stored.ItemId);
    }
}
