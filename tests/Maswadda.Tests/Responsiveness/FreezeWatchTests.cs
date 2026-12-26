using System.Collections.Concurrent;
using System.Windows.Threading;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Maswadda.Tests.Responsiveness;

/// <summary>The log says once that the window did not answer, for how long, and which command came before.</summary>
[Collection(PauseTests.Name)]
public sealed class FreezeWatchTests
{
    private const string Private = "my secret title";

    [Fact]
    public void AFreeze_GivesOneWarning_WithItsLengthAndTheLastCommand() => ElementScreen.OnUi(async () =>
    {
        var log = new LogLines();
        using var watch = new FreezeWatch(Dispatcher.CurrentDispatcher, log);
        await Task.Delay(400);
        Assert.Empty(log.Lines);

        new RelayCommand(Freeze).Execute(Private);
        await Task.Delay(600);

        string line = Assert.Single(log.Lines);
        Assert.Contains($"{nameof(FreezeWatchTests)}.{nameof(Freeze)}", line, StringComparison.Ordinal);
        Assert.DoesNotContain(Private, line, StringComparison.Ordinal);
        int length = int.Parse(System.Text.RegularExpressions.Regex.Match(line, @"for (\d+) ms").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(length, 600, 5_000);
    });

    [Fact]
    public void WithADebugger_NothingIsWritten() => ElementScreen.OnUi(async () =>
    {
        var log = new LogLines();
        using var watch = new FreezeWatch(Dispatcher.CurrentDispatcher, log, isDebugged: () => true);
        await Task.Delay(100);
        Freeze();
        await Task.Delay(400);
        Assert.Empty(log.Lines);
    });

    [Fact]
    public void AfterTheEnd_NothingIsWritten() => ElementScreen.OnUi(async () =>
    {
        var log = new LogLines();
        var watch = new FreezeWatch(Dispatcher.CurrentDispatcher, log);
        await Task.Delay(200);
        watch.Dispose();
        watch.Dispose();
        await Task.Delay(200);
        Freeze();
        await Task.Delay(300);
        Assert.Empty(log.Lines);
    });

    private static void Freeze() => Thread.Sleep(900);

    private sealed class LogLines : ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Assert.Equal(LogLevel.Warning, logLevel);
            Lines.Enqueue(formatter(state, exception));
        }
    }
}
