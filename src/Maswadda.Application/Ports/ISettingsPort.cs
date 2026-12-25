using Maswadda.Application.Models;

namespace Maswadda.Application.Ports;

/// <summary>Loads, persists, and broadcasts <see cref="AppSettings"/> changes.</summary>
public interface ISettingsService
{
    AppSettings Current { get; }

    /// <summary>
    /// Raised after a save, on a background thread and in the order of the saves: a handler may be slow without holding up
    /// the window, and one that touches the window goes through <see cref="IUiDeliveryBus"/>.
    /// </summary>
    event Action<AppSettings>? SettingsChanged;

    Task<AppSettings> LoadAsync(CancellationToken ct = default);
    Task SaveAsync(AppSettings settings, CancellationToken ct = default);
    Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default);
}
