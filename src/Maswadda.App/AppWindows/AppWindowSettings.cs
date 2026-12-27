using System.Windows;
using Maswadda.Application.Ports;

namespace Maswadda.App.AppWindows;

public enum AppIconKind
{
    /// <summary>The icon of the card's type, or of a pad.</summary>
    Own = 0,
    Emoji = 1,
    Picture = 2
}

/// <summary>What the user chose for the window of one card or pad.</summary>
public sealed record AppWindowSettings
{
    /// <summary>Null: the title of the card or pad.</summary>
    public string? Name { get; init; }

    public AppIconKind Icon { get; init; }

    public string? Emoji { get; init; }

    public bool IsOnTop { get; init; }

    /// <summary>1 is solid; less shows what is behind the window.</summary>
    public double Opacity { get; init; } = 1;

    public bool ForgetsPlace { get; init; }

    public bool HasToolbar { get; init; }

    public AppWindowPlace? Place { get; init; }

    /// <summary>The shortcut in the Startup folder, when Maswadda made one.</summary>
    public string? StartupShortcut { get; init; }
}

/// <summary>Where a window was, in the units of Windows' screens at 96 dpi.</summary>
public sealed record AppWindowPlace(double Left, double Top, double Width, double Height, bool IsMaximized)
{
    public bool IsUsable => double.IsFinite(Left) && double.IsFinite(Top) && double.IsFinite(Width) && double.IsFinite(Height) && Width > 0 && Height > 0;

    /// <summary>Enough of its title bar is on one of the screens now; else the window opens as a new one does.</summary>
    public bool IsOn(Rect screens) => IsUsable && screens.IntersectsWith(new Rect(Left + 20, Top + 4, Math.Max(1, Width - 40), 30));
}

/// <summary>The settings of all app windows, in one entry of the app's window state.</summary>
public sealed class AppWindowSettingsStore(IUiStateStore state)
{
    private const string Key = "appWindows";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, AppWindowSettings>? _all;

    public async Task<AppWindowSettings> OfAsync(AppTarget target)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return (await AllAsync().ConfigureAwait(false)).GetValueOrDefault(target.ToString()) ?? new AppWindowSettings();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Null forgets the window.</summary>
    public async Task SaveAsync(AppTarget target, AppWindowSettings? settings)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            Dictionary<string, AppWindowSettings> all = await AllAsync().ConfigureAwait(false);
            if (settings is null)
            {
                all.Remove(target.ToString());
            }
            else
            {
                all[target.ToString()] = settings;
            }

            await state.SaveAsync(Key, all).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Dictionary<string, AppWindowSettings>> AllAsync() =>
        _all ??= await state.LoadAsync<Dictionary<string, AppWindowSettings>>(Key).ConfigureAwait(false) ?? [];
}
