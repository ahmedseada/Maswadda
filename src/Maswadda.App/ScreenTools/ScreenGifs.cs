using System.IO;
using System.Windows;
using Maswadda.App.AppWindows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ScreenTools;

public enum ScreenGifPhase
{
    /// <summary>Nothing runs; there may be a finished recording.</summary>
    Rest = 0,

    /// <summary>The user marks the area. Nothing is recorded yet.</summary>
    Marking = 1,

    Recording = 2,

    /// <summary>The last picture is written.</summary>
    Finishing = 3
}

/// <summary>What a Screen to GIF card shows.</summary>
public sealed record ScreenGifState(ScreenGifPhase Phase = ScreenGifPhase.Rest, TimeSpan Elapsed = default, ScreenGif? Gif = null, string? Notice = null);

/// <summary>
/// The recordings of the Screen to GIF cards. They belong to the app and not to the window's view of a pad, so one runs on while another pad
/// is open. One card records at a time. A finished recording is a temporary file until it is put on a pad or dropped; the rest is
/// deleted when Maswadda ends, or at the next start when it could not.
/// </summary>
/// <remarks><see cref="RecordAsync"/> is only for a click of the user on the card. Used on the window's thread.</remarks>
public sealed class ScreenGifs : IDisposable
{
    /// <summary>A smaller area is a slip of the mouse.</summary>
    public const int SmallestSide = 16;

    private const string LockName = "in-use";

    private readonly IScreenPicker _picker;
    private readonly ScreenRecorder _recorder;
    private readonly ScreenGifLimits _limits;
    private readonly ILogger<ScreenGifs>? _logger;
    private readonly string _root;
    private readonly string _folder;
    private readonly Dictionary<Guid, ScreenGifState> _states = [];
    private FileStream? _inUse;
    private CancellationTokenSource? _stop;
    private Guid _busy;

    public ScreenGifs(IScreenSource source, IScreenPicker picker, ILogger<ScreenGifs>? logger = null)
        : this(source, picker, ScreenGifLimits.Default, Path.Combine(Path.GetTempPath(), "Maswadda", "screen-gif"), logger)
    {
    }

    public ScreenGifs(IScreenSource source, IScreenPicker picker, ScreenGifLimits limits, string root, ILogger<ScreenGifs>? logger = null)
    {
        (_picker, _limits, _root, _logger) = (picker, limits, root, logger);
        _recorder = new ScreenRecorder(source, limits);
        _folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Cleaning = Task.Run(DeleteLeftOvers);
    }

    /// <summary>The state of the card changed. Raised on the window's thread.</summary>
    public event Action<Guid>? Changed;

    /// <summary>Files of a Maswadda that ended without deleting them, for tests.</summary>
    public Task Cleaning { get; }

    /// <summary>The frame and the bar that are shown now, for tests.</summary>
    public RecordingSign? Sign { get; private set; }

    public bool IsBusy => _stop is not null;

    public TimeSpan Longest => _limits.Length;

    public ScreenGifState Of(Guid card) => _states.GetValueOrDefault(card) ?? new ScreenGifState();

    /// <summary>Lets the user mark an area and records it until <see cref="Stop"/> or a limit.</summary>
    /// <param name="hidesWindow">Maswadda's window makes room meanwhile.</param>
    public async Task RecordAsync(Guid card, bool hidesWindow)
    {
        if (IsBusy)
        {
            Set(card, Of(card) with { Notice = _busy == card ? null : "Another card is recording." });
            return;
        }

        using var stop = new CancellationTokenSource();
        (_stop, _busy) = (stop, card);
        ScreenGif? old = Of(card).Gif;
        ScreenGif? made = null;
        string? notice = null;
        Set(card, new ScreenGifState(ScreenGifPhase.Marking, Gif: old));
        IDisposable? hidden = null;
        try
        {
            hidden = hidesWindow ? await WindowOutOfTheWay.HideAsync() : null;
            if (await _picker.PickAsync(ScreenPickKind.Area, stop.Token) is not { } line)
            {
                return;
            }

            if (line.Width < SmallestSide || line.Height < SmallestSide)
            {
                notice = $"That area is too small: at least {SmallestSide} × {SmallestSide} pixels.";
                return;
            }

            Delete(old);
            old = null;
            string path = await Task.Run(NewFile);
            Set(card, new ScreenGifState(ScreenGifPhase.Recording));
            using (Sign = new RecordingSign(line.Box, () => Stop(card)))
            {
                await Task.Delay(150); // the lines of the marking are gone from the screen
                Task<ScreenGif?> recording = _recorder.RecordAsync(line.Box, path, stop.Token);
                long started = Environment.TickCount64;
                while (await Task.WhenAny(recording, Task.Delay(200)) != recording)
                {
                    TimeSpan elapsed = TimeSpan.FromMilliseconds(Math.Min(Environment.TickCount64 - started, _limits.Length.TotalMilliseconds));
                    Sign.ShowTime(elapsed, _limits.Length);
                    Set(card, new ScreenGifState(stop.IsCancellationRequested ? ScreenGifPhase.Finishing : ScreenGifPhase.Recording, elapsed));
                }

                made = await recording;
                notice = made is null ? "Windows gave no picture of the screen." : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "A screen recording could not be written.");
            notice = "The recording could not be written: " + ex.Message;
        }
        finally
        {
            Sign = null;
            _stop = null;
            hidden?.Dispose();
            Set(card, new ScreenGifState(Gif: made ?? old, Notice: notice));
        }
    }

    /// <summary>Ends the recording of the card and keeps it, or the marking.</summary>
    public void Stop(Guid card)
    {
        if (_busy == card)
        {
            _stop?.Cancel();
        }
    }

    /// <summary>Deletes the finished recording of the card.</summary>
    public void Drop(Guid card)
    {
        ScreenGif? gif = Of(card).Gif;
        if (_stop is null || _busy != card)
        {
            _states.Remove(card);
            Changed?.Invoke(card);
            Delete(gif);
        }
    }

    public void Dispose()
    {
        _stop?.Cancel();
        _inUse?.Dispose();
        TryDelete(_folder);
    }

    private void Set(Guid card, ScreenGifState state)
    {
        _states[card] = state;
        Changed?.Invoke(card);
    }

    private string NewFile()
    {
        Directory.CreateDirectory(_folder);
        _inUse ??= new FileStream(Path.Combine(_folder, LockName), FileMode.Create, FileAccess.Write, FileShare.None);
        return Path.Combine(_folder, Guid.NewGuid().ToString("N") + ".gif");
    }

    /// <summary>The card may still play it for a moment.</summary>
    private static void Delete(ScreenGif? gif)
    {
        if (gif is not null)
        {
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 40 && File.Exists(gif.Path); i++)
                {
                    try
                    {
                        File.Delete(gif.Path);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        await Task.Delay(250);
                    }
                }
            });
        }
    }

    private void DeleteLeftOvers()
    {
        if (!Directory.Exists(_root))
        {
            return;
        }

        foreach (string folder in Directory.EnumerateDirectories(_root).Where(f => f != _folder))
        {
            try
            {
                File.Delete(Path.Combine(folder, LockName)); // not while another Maswadda uses it
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger?.LogDebug(ex, "A folder of screen recordings is still in use.");
            }
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still played or written: the next start deletes it.
        }
    }
}

/// <summary>Minimizes the window the user works in while the screen is measured or recorded, and brings it back.</summary>
internal static class WindowOutOfTheWay
{
    /// <summary>Null when there is no such window, or when it is kept on top on purpose.</summary>
    public static async Task<IDisposable?> HideAsync()
    {
        if (AppWindowsHost.Front() is not { IsVisible: true, Topmost: false } window || window.WindowState == WindowState.Minimized)
        {
            return null;
        }

        SystemCommands.MinimizeWindow(window);
        await Task.Delay(300); // Windows shows how it goes
        return new Hidden(window);
    }

    private sealed class Hidden(Window window) : IDisposable
    {
        public void Dispose()
        {
            if (window.WindowState == WindowState.Minimized && window.IsLoaded)
            {
                SystemCommands.RestoreWindow(window);
                window.Activate();
            }
        }
    }
}

public static class ScreenToolsServiceCollectionExtensions
{
    /// <summary>The parts behind the Ruler and Screen to GIF cards.</summary>
    public static IServiceCollection AddScreenTools(this IServiceCollection services)
    {
        services.AddSingleton<IScreenSource, GdiScreenSource>();
        services.AddSingleton<IScreenPicker, ScreenPicker>();
        services.AddSingleton<ScreenGifs>();
        return services;
    }
}
