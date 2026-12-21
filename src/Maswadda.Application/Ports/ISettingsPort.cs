using Maswadda.Application.Models;

namespace Maswadda.Application.Ports;

/// <summary>Loads, persists, and broadcasts <see cref="AppSettings"/> changes.</summary>
public interface ISettingsService
{
    AppSettings Current { get; }
    event Action<AppSettings>? SettingsChanged;

    Task<AppSettings> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppSettings settings, CancellationToken ct = default);
    Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default);
}
