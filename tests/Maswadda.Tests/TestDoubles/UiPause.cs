using System.Diagnostics;
using System.Windows.Threading;
using Maswadda.App.Services;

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
public sealed class PauseTests : Xunit.ICollectionFixture<PauseTests.AppPatience>
{
    public const string Name = "Pauses of the window";

    /// <summary>Here the window waits for a disk only as long as it does in the app.</summary>
    public sealed class AppPatience : IDisposable
    {
        private readonly TimeSpan? _ofOtherTests = QuickDisk.PatienceOfTests;

        public AppPatience() => QuickDisk.PatienceOfTests = null;

        public void Dispose() => QuickDisk.PatienceOfTests = _ofOtherTests;
    }
}

/// <summary>
/// A test, or a class of them, that measures how long the window does not answer, in a class whose other tests may run beside
/// each other. It runs when those are done, as the tests of <see cref="PauseTests"/> do.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RunsAloneAttribute : Attribute;
