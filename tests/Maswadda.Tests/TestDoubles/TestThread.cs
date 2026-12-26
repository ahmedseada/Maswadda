using System.Windows.Threading;

namespace Maswadda.Tests.TestDoubles;

/// <summary>
/// The thread of one test, and the window's thread for the code it tests: what follows an await comes back to it, one piece at
/// a time. On the thread pool a pad that a test changes and the work the pad started for itself would change the same lists at
/// once, and a test that waits for its own UI thread would keep a pool thread from everybody else.
/// </summary>
internal sealed class TestThread : SynchronizationContext
{
    private static readonly AsyncLocal<TestThread?> Flowing = new();

    private readonly Lock _gate = new();
    private readonly Queue<(SendOrPostCallback Work, object? State)> _waiting = new();
    private readonly SemaphoreSlim _posted = new(0);
    private Thread? _own;
    private Dispatcher? _window;
    private bool _ended;

    /// <summary>The thread of the test that this code belongs to; null outside a test.</summary>
    public static TestThread? OfThisTest => Flowing.Value;

    private bool IsHere => ReferenceEquals(Thread.CurrentThread, _own) || _window?.CheckAccess() == true;

    /// <summary>Runs <paramref name="test"/> to its end on a new thread.</summary>
    public static Task<T> RunAsync<T>(Func<Task<T>> test)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var here = new TestThread();
        here._own = new Thread(() =>
        {
            Flowing.Value = here;
            SetSynchronizationContext(here);
            Task<T> running;
            try
            {
                running = test();
                here.WorkUntil(running);
            }
            catch (Exception ex)
            {
                running = Task.FromException<T>(ex);
            }

            result.SetFromTask(running);
        }) { IsBackground = true, Name = "Test" };
        here._own.Start();
        return result.Task;
    }

    public override void Post(SendOrPostCallback d, object? state)
    {
        lock (_gate)
        {
            if (_window is { } window)
            {
                Lend(window, d, state);
                return;
            }

            if (!_ended)
            {
                _waiting.Enqueue((d, state));
                _posted.Release();
                return;
            }
        }

        // Work the app left behind when the test had ended.
        ThreadPool.QueueUserWorkItem(_ => d(state));
    }

    public override SynchronizationContext CreateCopy() => this;

    /// <summary>
    /// A test that waits for a UI thread of its own lends it the work of this thread, called on the UI thread. What the test
    /// made before is then used from there, and nobody waits for a thread that waits. Dispose when the UI thread has ended.
    /// </summary>
    public IDisposable LendTo(Dispatcher window)
    {
        Flowing.Value = this;
        lock (_gate)
        {
            _window = window;
            while (_waiting.TryDequeue(out (SendOrPostCallback Work, object? State) next))
            {
                Lend(window, next.Work, next.State);
            }
        }

        return new Loan(this);
    }

    /// <summary>What the window does not get to before it ends comes back here: work that never went on would keep its files open.</summary>
    private void Lend(Dispatcher window, SendOrPostCallback work, object? state)
    {
        DispatcherOperation lent = window.BeginInvoke(() => work(state));
        int isBack = 0;
        void Back()
        {
            if (Interlocked.Exchange(ref isBack, 1) == 0)
            {
                lock (_gate)
                {
                    _window = null;
                }

                Post(work, state);
            }
        }

        lent.Aborted += (_, _) => Back();
        if (lent.Status == DispatcherOperationStatus.Aborted)
        {
            Back();
        }
    }

    /// <summary>Runs <paramref name="work"/> on this thread: at once if the caller is on it, as the app's delivery bus does for the window.</summary>
    public Task DoAsync(Action work)
    {
        if (IsHere)
        {
            work();
            return Task.CompletedTask;
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(_ =>
        {
            try
            {
                work();
                done.SetResult();
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        }, null);
        return done.Task;
    }

    private void WorkUntil(Task end)
    {
        _ = end.ContinueWith(_ => _posted.Release(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        while (true)
        {
            _posted.Wait();
            (SendOrPostCallback Work, object? State) next;
            lock (_gate)
            {
                if (!_waiting.TryDequeue(out next))
                {
                    if (!end.IsCompleted)
                    {
                        continue; // it was lent to a window
                    }

                    _ended = true;
                    return;
                }
            }

            SetSynchronizationContext(this);
            next.Work(next.State);
        }
    }

    private sealed class Loan(TestThread owner) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._window = null;
            }
        }
    }
}

/// <summary>What a delivery bus of the tests does with work for the window.</summary>
internal static class TestThreadBus
{
    /// <summary>On the test's thread; at once outside a test.</summary>
    public static Task DoAsync(this TestThread? thread, Action work, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (thread is not null)
        {
            return thread.DoAsync(work);
        }

        work();
        return Task.CompletedTask;
    }
}
