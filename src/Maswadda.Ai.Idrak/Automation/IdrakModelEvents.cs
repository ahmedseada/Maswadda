using Idrak.Abstraction.Diagnostics;
using Maswadda.Application.Automation;
using Maswadda.Application.Calendar;
using Maswadda.Application.Elements;

namespace Maswadda.Ai.Idrak.Automation;

/// <summary>
/// Hands Idrak's own events to the Event cards. Idrak publishes on the thread that does the work, so its
/// <see cref="ChannelTelemetry"/> stands between: that thread only drops a record into a bounded channel. The subscription
/// asks for the levels of the wanted kinds and for nothing else, and never for one that makes Idrak wait for the device
/// or that carries texts. An event becomes a title made of counts, device names and a client's name; error messages stay behind.
/// </summary>
public sealed class IdrakModelEvents : IModelEventSource
{
    private const int Capacity = 1024;

    /// <summary>One cause often reports several times (each operation that moves to the processor): together they are one event.</summary>
    private static readonly TimeSpan Gather = TimeSpan.FromSeconds(1);

    public IDisposable Listen(IReadOnlySet<EventKind> kinds, Action<ModelEvent> seen)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(seen);
        return new Listener([.. kinds], seen);
    }

    internal static TelemetryLevel LevelsFor(IEnumerable<EventKind> kinds) => kinds.Aggregate(TelemetryLevel.None, (levels, kind) => levels | kind switch
    {
        EventKind.TrainingStarted or EventKind.TrainingFinished => TelemetryLevel.Training,
        EventKind.MemoryRecovered or EventKind.MovedToProcessor or EventKind.DeviceFailed => TelemetryLevel.Devices,
        EventKind.McpConnected => TelemetryLevel.Mcp,
        _ => TelemetryLevel.None
    });

    /// <summary>What an Idrak event is for the cards, with the words that tell it apart; null when they have none for it.</summary>
    internal static (EventKind Kind, string Detail)? Read(object telemetry) => telemetry switch
    {
        TrainingStarted => (EventKind.TrainingStarted, string.Empty),
        TrainingCompleted done => (EventKind.TrainingFinished, done.Cancelled ? "cancelled" : $"{done.EpochsRun} epochs"),
        OutOfMemoryRecovered recovered => (EventKind.MemoryRecovered, recovered.Device),
        HostFallback fallback => (EventKind.MovedToProcessor, fallback.Device),
        DeviceFailed failed => (EventKind.DeviceFailed, failed.Device),
        McpEvent { Kind: McpEventKind.SessionOpened } opened when opened.Transport != "client" => (EventKind.McpConnected, opened.Client ?? "unknown client"),
        _ => null
    };

    private static string Title(EventKind kind, string detail, int count)
    {
        string about = OutsideText.Clean(detail, 80);
        string times = count > 1 ? $" ({count} times)" : string.Empty;
        return kind switch
        {
            EventKind.TrainingStarted => "A training started" + times,
            EventKind.TrainingFinished => $"A training is finished: {about}{times}",
            EventKind.MemoryRecovered => $"A model ran short of memory on {about} and went on{times}",
            EventKind.MovedToProcessor => $"Model work moved from {about} to the processor{times}",
            EventKind.DeviceFailed => $"The device {about} failed{times}",
            _ => $"MCP client connected: {about}{times}"
        };
    }

    private sealed class Listener : IDisposable
    {
        private readonly HashSet<EventKind> _kinds;
        private readonly Action<ModelEvent> _seen;
        private readonly ChannelTelemetry _channel;
        private readonly IDisposable _subscription;

        public Listener(HashSet<EventKind> kinds, Action<ModelEvent> seen)
        {
            _kinds = kinds;
            _seen = seen;
            _channel = new ChannelTelemetry(LevelsFor(kinds), Capacity);
            _subscription = Telemetry.Subscribe(_channel);
            _ = Task.Run(ReadAsync);
        }

        public void Dispose()
        {
            _subscription.Dispose();
            _channel.Complete();
        }

        private async Task ReadAsync()
        {
            while (await _channel.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                Dictionary<EventKind, (string Detail, int Count)> together = [];
                Take(together);
                if (together.Count == 0)
                {
                    continue; // an MCP request, a device in the list: nothing a card asked for
                }

                await Task.Delay(Gather).ConfigureAwait(false);
                Take(together);
                foreach ((EventKind kind, (string detail, int count)) in together)
                {
                    _seen(new ModelEvent(kind, Title(kind, detail, count)));
                }
            }
        }

        private void Take(Dictionary<EventKind, (string Detail, int Count)> together)
        {
            while (_channel.Reader.TryRead(out TelemetryRecord? record))
            {
                if (Read(record.Event) is var (kind, detail) && _kinds.Contains(kind))
                {
                    together[kind] = together.TryGetValue(kind, out (string Detail, int Count) known) ? (known.Detail, known.Count + 1) : (detail, 1);
                }
            }
        }
    }
}
