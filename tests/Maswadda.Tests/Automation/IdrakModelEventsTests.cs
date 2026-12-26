using System.Diagnostics;
using Idrak.Abstraction.Diagnostics;
using Maswadda.Ai.Idrak.Automation;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Automation;

/// <summary>Idrak's own telemetry, published as Idrak publishes it, on its way to the Event cards.</summary>
public sealed class IdrakModelEventsTests(ITestOutputHelper output)
{
    private static readonly HashSet<EventKind> Devices = [EventKind.DeviceFailed, EventKind.MemoryRecovered];

    [Fact]
    public async Task WhatIdrakPublishes_ArrivesTogether_WithoutItsMessage()
    {
        List<ModelEvent> seen = [];
        using (new IdrakModelEvents().Listen(Devices, e => { lock (seen) { seen.Add(e); } }))
        {
            for (int i = 0; i < 3; i++)
            {
                Telemetry.DeviceFailed(new DeviceFailed("cuda-test", "MatMul", "a private message", false, "a hint"));
            }

            Telemetry.OutOfMemoryRecovered(new OutOfMemoryRecovered("TextGenerator", "smaller pieces", "a private error", 1, 2, 1, "vulkan-test", "words"));
            await Eventually.TrueAsync(() => Titles().Count == 2);
        }

        Assert.Equal(["A model ran short of memory on vulkan-test and went on", "The device cuda-test failed (3 times)"], Titles().Order());
        Telemetry.DeviceFailed(new DeviceFailed("cuda-test", null, "later", false, null));
        await Task.Delay(1_500);
        Assert.Equal(2, Titles().Count); // nobody listens any more

        List<string> Titles()
        {
            lock (seen)
            {
                return [.. seen.Select(e => e.Title).Where(t => t.Contains("-test", StringComparison.Ordinal))];
            }
        }
    }

    [Fact]
    public async Task AClientThatConnects_IsNamed_AndMaswaddasOwnClientIsNot()
    {
        List<string> seen = [];
        using (new IdrakModelEvents().Listen(new HashSet<EventKind> { EventKind.McpConnected }, e => { lock (seen) { seen.Add(e.Title); } }))
        {
            Telemetry.Mcp(new McpEvent(McpEventKind.SessionOpened, "client", null, null, null, 0, 0, 0, default, null, "own-client-test", null));
            Telemetry.Mcp(new McpEvent(McpEventKind.RequestAnswered, "http", null, "tools/call", "secret_tool", 200, 1, 1, default, null, null, null));
            Telemetry.Mcp(new McpEvent(McpEventKind.SessionOpened, "http", null, null, null, 200, 0, 0, default, "127.0.0.1", "claude-code-test 2\u202E", null));
            await Eventually.TrueAsync(() => { lock (seen) { return seen.Any(t => t.Contains("claude-code-test", StringComparison.Ordinal)); } });
        }

        Assert.DoesNotContain(seen, t => t.Contains("own-client", StringComparison.Ordinal) || t.Contains("secret_tool", StringComparison.Ordinal) || t.Contains('\u202E'));
    }

    [Fact]
    public void TheThreadOfAModel_OnlyHandsOver_AlsoWhenTheReaderHangs()
    {
        const int count = 100_000;
        using var hang = new ManualResetEventSlim();
        double without = Measure();
        double with;
        using (new IdrakModelEvents().Listen(Devices, _ => hang.Wait()))
        {
            Measure();
            with = Measure();
        }

        hang.Set();
        output.WriteLine($"Per event: {without:F0} ns without a card, {with:F0} ns with one, reader hanging");
        Assert.True(with < 20_000, $"{with:F0} ns");

        static double Measure()
        {
            var failed = new DeviceFailed("speed", "MatMul", "message", false, null);
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < count; i++)
            {
                Telemetry.DeviceFailed(failed);
            }

            return Stopwatch.GetElapsedTime(start).TotalNanoseconds / count;
        }
    }
}
