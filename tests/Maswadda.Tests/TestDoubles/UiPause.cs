using System.Diagnostics;
using System.Windows.Threading;

namespace Maswadda.Tests.TestDoubles;

/// <summary>
/// Measures the longest time that a window's thread does not answer a key while something runs on it. It asks from a thread of
/// its own: on the thread pool the question itself waits when the pool is full, and that looks like a pause of the window.
/// </summary>
public static class UiPause
{
    /// <summary>A stand-in for a disk, a database or a clipboard hangs for this long.</summary>
    public static readonly TimeSpan Hang = TimeSpan.FromSeconds(2);

    /// <summary>Far below <see cref="Hang"/>, and well above what a busy test computer adds.</summary>
    public static readonly TimeSpan Allowed = TimeSpan.FromMilliseconds(500);

    /// <summary>Call on a UI thread (see <c>ElementScreen.OnUi</c>).</summary>
    public static async Task<TimeSpan> LongestAsync(Func<Task> work)
    {
        Dispatcher ui = Dispatcher.CurrentDispatcher;
        using var done = new CancellationTokenSource();
        Task<TimeSpan> watching = Task.Factory.StartNew(
            () =>
            {
                TimeSpan longest = TimeSpan.Zero;
                using var answered = new AutoResetEvent(false);
                while (!done.IsCancellationRequested)
                {
                    long asked = Stopwatch.GetTimestamp();
                    ui.InvokeAsync(() => answered.Set(), DispatcherPriority.Input);
                    answered.WaitOne(TimeSpan.FromSeconds(60));
                    TimeSpan took = Stopwatch.GetElapsedTime(asked);
                    longest = took > longest ? took : longest;
                    Thread.Sleep(5);
                }

                return longest;
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        await Task.Delay(30); // the watch is running before the work starts
        try
        {
            await work();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        }
        finally
        {
            await done.CancelAsync();
        }

        return await watching;
    }
}

/// <summary>Tests that measure pauses, or share one stand-in for the disk: they run alone.</summary>
[Xunit.CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PauseTests
{
    public const string Name = "Pauses of the window";
}
