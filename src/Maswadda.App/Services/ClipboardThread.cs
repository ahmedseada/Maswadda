using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Maswadda.App.Services;

/// <summary>
/// The clipboard on a thread of its own. Another program can hold it, or be slow to hand over what it copied, and Windows
/// then lets the asking thread wait for seconds; that must not be the window's thread. Calls run in the order they were made.
/// </summary>
public sealed class ClipboardThread
{
    private const int MaxAttempts = 5;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(25);

    private readonly Lock _order = new();
    private readonly TaskCompletionSource<Dispatcher> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _last = Task.CompletedTask;

    private ClipboardThread()
    {
        var thread = new Thread(() =>
        {
            _ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        })
        { IsBackground = true, Name = "Clipboard" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public static ClipboardThread Shared { get; } = new();

    /// <summary>Runs <paramref name="action"/> there, again while the clipboard is in use; it throws when that lasts.</summary>
    public Task<T> RunAsync<T>(Func<T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_order)
        {
            Task before = _last;
            Task<T> run = Task.Run(() => RunAfterAsync(before, action));
            _last = run;
            return run;
        }
    }

    private async Task<T> RunAfterAsync<T>(Task before, Func<T> action)
    {
        await before.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Dispatcher dispatcher = await _ready.Task.ConfigureAwait(false);
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await dispatcher.InvokeAsync(action);
            }
            catch (ExternalException) when (attempt < MaxAttempts)
            {
                await Task.Delay(RetryDelay).ConfigureAwait(false);
            }
        }
    }
}
