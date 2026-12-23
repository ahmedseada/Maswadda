namespace Maswadda.Application.Ports;

/// <summary>
/// Small key/value store for remembered UI state that is not a user setting (sidebar sort and collapse state,
/// recent items, and the like). Values are stored as JSON; a missing or unreadable key returns null.
/// </summary>
public interface IUiStateStore
{
    Task<T?> LoadAsync<T>(string key, CancellationToken ct = default) where T : class;

    Task SaveAsync<T>(string key, T value, CancellationToken ct = default) where T : class;
}
