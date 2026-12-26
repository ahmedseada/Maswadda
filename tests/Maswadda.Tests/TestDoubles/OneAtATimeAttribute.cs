using System.Reflection;
using Xunit.Sdk;

namespace Maswadda.Tests.TestDoubles;

/// <summary>
/// Runs what follows an await one piece at a time, as the window's thread does. Without it a pad that a test changes and the
/// work the pad started for itself, such as looking up a card's format, change the same lists on two threads.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class OneAtATimeAttribute : BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest) => SynchronizationContext.SetSynchronizationContext(new OneAtATime());

    private sealed class OneAtATime : SynchronizationContext
    {
        private readonly Lock _gate = new();
        private Task _last = Task.CompletedTask;

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_gate)
            {
                _last = _last.ContinueWith(_ => Run(d, state), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }

        public override SynchronizationContext CreateCopy() => this;

        private void Run(SendOrPostCallback work, object? state)
        {
            SetSynchronizationContext(this);
            try
            {
                work(state);
            }
            finally
            {
                SetSynchronizationContext(null);
            }
        }
    }
}
