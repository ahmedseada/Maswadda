using System.Diagnostics;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.LoadTests;
using Maswadda.Infrastructure.LoadTests;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.LoadTests;

/// <summary>Tests that run against a server of this computer and against small commands: counts, limits, Stop, and nothing left behind.</summary>
public sealed class LoadRunTests(ITestOutputHelper output)
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task ALoadTest_SendsExactlyItsRequests_NeverMoreAtOnce_AndLeavesNoConnection()
    {
        using var site = new LoadSite(async (_, _, ct) =>
        {
            await Task.Delay(20, ct);
            return LoadSite.Ok();
        });
        LoadOutcome outcome = await RunAsync(LoadPlan.Load(200, 10, 60), site.Address);
        Assert.Equal((LoadEnd.Finished, 200, 0), (outcome.End, outcome.Numbers.Count, outcome.Numbers.Failed));
        Assert.Equal(200, site.Requests);
        Assert.InRange(site.MostAtOnce, 2, 10);
        Assert.InRange(outcome.Numbers.Typical, 19, 500);
        Assert.True(outcome.Numbers.Typical <= outcome.Numbers.High && outcome.Numbers.High <= outcome.Numbers.Slowest);
        Assert.Equal(200 / outcome.Numbers.Seconds, outcome.Numbers.PerSecond, 6);
        await Eventually.TrueAsync(() => site.Open == 0);
    }

    [Fact]
    public async Task Failures_AreCountedByReason_WithoutTheServersWords()
    {
        using var site = new LoadSite((number, _, _) => Task.FromResult(number % 4 == 0 ? LoadSite.Say("503 planted-words", "planted") : number % 4 == 1 ? LoadSite.Say("404 Not Found") : LoadSite.Ok()));
        LoadNumbers numbers = (await RunAsync(LoadPlan.Load(100, 4, 60), site.Address)).Numbers;
        Assert.Equal((100, 50), (numbers.Count, numbers.Failed));
        Assert.Equal([new LoadFailure("Status 404", 25), new LoadFailure("Status 503", 25)], numbers.Reasons);

        int closed = ApiRequests.ApiRequestTestServer.FreePort();
        numbers = (await RunAsync(LoadPlan.Load(3, 1, 60), $"http://127.0.0.1:{closed}/")).Numbers;
        Assert.Equal([new LoadFailure("No connection", 3)], numbers.Reasons);
        Assert.Equal(0, numbers.Typical);
    }

    [Fact]
    public async Task AServerThatHangsOrTalksNonsense_IsAFailure()
    {
        using var hangs = new LoadSite(async (_, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return string.Empty;
        });
        LoadNumbers numbers = (await RunAsync(LoadPlan.Load(2, 2, 60), hangs.Address, timeout: 1)).Numbers;
        Assert.Equal([new LoadFailure("No answer in 1 s", 2)], numbers.Reasons);

        using var nonsense = new LoadSite((_, _, _) => Task.FromResult("\0\0 this is not http\r\n\r\n"));
        numbers = (await RunAsync(LoadPlan.Load(2, 1, 60), nonsense.Address)).Numbers;
        Assert.Equal((2, 2), (numbers.Count, numbers.Failed));
    }

    [Fact]
    public async Task Redirects_StayOnTheHost_AndCountAsRequests()
    {
        using var other = new LoadSite();
        using var site = new LoadSite((_, head, _) => Task.FromResult(
            head.StartsWith("GET /away", StringComparison.Ordinal) ? LoadSite.Say("302 Found", headers: "Location: http://127.0.0.1:1/x\r\n")
            : head.StartsWith("GET /near", StringComparison.Ordinal) ? LoadSite.Say("302 Found", headers: "Location: /end\r\n")
            : head.StartsWith("GET /round", StringComparison.Ordinal) ? LoadSite.Say("302 Found", headers: "Location: /round\r\n")
            : head.StartsWith("GET /port", StringComparison.Ordinal) ? LoadSite.Say("302 Found", headers: $"Location: http://localhost:{other.Port}/\r\n")
            : LoadSite.Ok()));
        LoadOutcome away = await RunAsync(LoadPlan.Load(5, 1, 60), site.Address + "away");
        Assert.Equal([new LoadFailure("Redirect to another server", 5)], away.Numbers.Reasons);
        Assert.Equal(5, site.Requests);

        LoadOutcome near = await RunAsync(LoadPlan.Load(10, 1, 60), site.Address + "near");
        Assert.Equal((LoadEnd.RequestLimit, 5, 0), (near.End, near.Numbers.Count, near.Numbers.Failed));
        Assert.Equal(15, site.Requests); // never more than the ten that were said

        LoadOutcome round = await RunAsync(LoadPlan.Load(40, 1, 60), site.Address + "round");
        Assert.Contains(round.Numbers.Reasons, r => r.Reason == "Too many redirects");
        Assert.Equal(55, site.Requests);

        // Another port of the host: followed, but a secret header does not go there.
        ApiCall call = new() { Method = "GET", Address = new Uri(site.Address + "port"), Headers = [new ApiHeader("X-Api-Key", "planted-key", isSecret: true), new ApiHeader("X-Plain", "yes")] };
        await RunAsync(LoadPlan.Load(2, 1, 60), new HttpLoadSender(call, onlyThisComputer: true));
        string head = Assert.Single(other.Heads);
        Assert.Contains("X-Plain: yes", head, StringComparison.Ordinal);
        Assert.DoesNotContain("planted-key", head, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NamesThatEndInLocalhost_ReachThisComputer_AndNoOtherNameDoes()
    {
        using var site = new LoadSite();
        LoadOutcome outcome = await RunAsync(LoadPlan.Load(3, 1, 60), $"http://shop.localhost:{site.Port}/");
        Assert.Equal((3, 0), (outcome.Numbers.Count, outcome.Numbers.Failed));
        Assert.All(site.Heads, h => Assert.Contains($"Host: shop.localhost:{site.Port}", h, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Stop_WorksAtOnce_AndKeepsWhatWasMeasured()
    {
        using var site = new LoadSite(async (number, _, ct) =>
        {
            await Task.Delay(number <= 5 ? 0 : Timeout.Infinite, ct);
            return LoadSite.Ok();
        });
        using var stop = new CancellationTokenSource();
        using ILoadSender sender = Sender(site.Address);
        Task<LoadOutcome> running = new LoadRun(LoadPlan.Load(10_000, 200, 300), [sender]).RunAsync(stop.Token);
        await Eventually.TrueAsync(() => site.Requests >= 100);
        var clock = Stopwatch.StartNew();
        await stop.CancelAsync();
        LoadOutcome outcome = await running.WaitAsync(Soon);
        output.WriteLine($"Stopped 200 waiting requests in {clock.ElapsedMilliseconds} ms");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{clock.Elapsed}");
        Assert.Equal((LoadEnd.Stopped, 5, 0), (outcome.End, outcome.Numbers.Count, outcome.Numbers.Failed));
        sender.Dispose(); // as the card does; a connection that was just opening can stay in the pool until then
        await Eventually.TrueAsync(() => site.Open == 0);
        // A busy server counts what was on its way a moment later; a worker that went on after the stop would pass this limit.
        Assert.InRange(site.Requests, 100, 205);
    }

    [Fact]
    public async Task TheTimeLimit_EndsIt()
    {
        using var site = new LoadSite(async (_, _, ct) =>
        {
            await Task.Delay(100, ct);
            return LoadSite.Ok();
        });
        LoadOutcome outcome = await RunAsync(LoadPlan.Load(10_000, 2, 1), site.Address);
        Assert.Equal(LoadEnd.TimeLimit, outcome.End);
        Assert.InRange(outcome.Numbers.Count, 1, 40);
        Assert.InRange(outcome.Numbers.Seconds, 0.9, 10);
    }

    [Fact]
    public async Task AStressTest_FindsWhereItBreaks()
    {
        int now = 0;
        using var site = new LoadSite(async (_, _, ct) =>
        {
            int together = Interlocked.Increment(ref now);
            try
            {
                await Task.Delay(30, ct);
                return together > 10 ? LoadSite.Say("503 Busy") : LoadSite.Ok();
            }
            finally
            {
                Interlocked.Decrement(ref now);
            }
        });
        LoadOutcome outcome = await RunAsync(LoadPlan.Stress(200, 120), site.Address);
        Assert.Equal((LoadBreak.Failed, 10), LoadStress.Judge(outcome.Steps));
        Assert.Equal([1, 2, 5, 10, 20], outcome.Steps.Select(s => s.AtOnce));
        Assert.Equal(LoadEnd.Finished, outcome.End);

        // One request after another: ten at once wait for each other.
        using var queue = new SemaphoreSlim(1);
        using var slow = new LoadSite(async (_, _, ct) =>
        {
            await queue.WaitAsync(ct);
            try
            {
                await Task.Delay(20, ct);
                return LoadSite.Ok();
            }
            finally
            {
                queue.Release();
            }
        });
        (LoadBreak why, int good) = LoadStress.Judge((await RunAsync(LoadPlan.Stress(200, 120), slow.Address)).Steps);
        Assert.Equal(LoadBreak.Slow, why);
        Assert.InRange(good, 1, 5);
    }

    [Fact]
    public async Task ABenchmark_LeavesTheWarmUpOut_AndTakesTwoInTurn()
    {
        LoadPlan plan = LoadPlan.Benchmark(20, 1, 5, 120, isComparison: true);
        using var first = new LoadSite((number, _, ct) => AnswerAsync(number <= plan.WarmUp ? 400 : 5, ct));
        using var second = new LoadSite((_, _, ct) => AnswerAsync(40, ct));
        LoadOutcome outcome = await RunAsync(plan, Sender(first.Address), Sender(second.Address));
        Assert.Equal(LoadEnd.Finished, outcome.End);
        Assert.Equal((plan.Total / 2, plan.Total / 2), (first.Requests, second.Requests));
        Assert.All(outcome.Runs, r => Assert.Equal((5, 100), (r.Typical.Count, r.Numbers.Count)));
        Assert.True(outcome.Runs[0].Numbers.Slowest < 390, $"{outcome.Runs[0].Numbers.Slowest} ms: the warm-up was measured");
        Assert.Equal(LoadVerdict.Slower, LoadComparison.Of(outcome.Runs[0].Typical, outcome.Runs[1].Typical)!.Verdict);

        static async Task<string> AnswerAsync(int milliseconds, CancellationToken ct)
        {
            await Task.Delay(milliseconds, ct);
            return LoadSite.Ok();
        }
    }

    [Fact]
    public async Task ACommand_IsMeasured_AndStopEndsItWithEverythingItStarted()
    {
        string folder = Directory.CreateTempSubdirectory("MaswaddaLoad_").FullName;
        try
        {
            using (var fails = new CommandLoadSender("exit 3", folder, []))
            {
                LoadNumbers numbers = (await RunAsync(LoadPlan.Load(6, 2, 60, isCommand: true), fails)).Numbers;
                Assert.Equal((6, 6), (numbers.Count, numbers.Failed));
                Assert.Equal([new LoadFailure("Exit code 3", 6)], numbers.Reasons);
            }

            using (var works = new CommandLoadSender("echo x>> ran%RANDOM%_%RANDOM%.txt", folder, []))
            {
                Assert.Equal(0, (await RunAsync(LoadPlan.Load(6, 1, 60, isCommand: true), works)).Numbers.Failed);
                Assert.Equal(6, Directory.GetFiles(folder).Sum(f => File.ReadAllLines(f).Length));
            }

            // Each works in this folder, so the folder can go only when nothing is left of them.
            string held = Directory.CreateDirectory(Path.Combine(folder, "held")).FullName;
            using var waits = new CommandLoadSender("ping -n 120 127.0.0.1 >nul", held, []);
            using var stop = new CancellationTokenSource();
            var run = new LoadRun(LoadPlan.Load(4, 4, 300, isCommand: true), [waits]);
            Task<LoadOutcome> running = run.RunAsync(stop.Token);
            await Eventually.TrueAsync(() => run.Look().Sent == 4);
            await Task.Delay(500);
            Assert.False(IsGone(held));
            await stop.CancelAsync();
            LoadOutcome outcome = await running.WaitAsync(Soon);
            Assert.Equal((LoadEnd.Stopped, 0), (outcome.End, outcome.Numbers.Count));
            await Eventually.TrueAsync(() => IsGone(held));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Deletes the folder, which works only when no process has it as its own.</summary>
    internal static bool IsGone(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static ILoadSender Sender(string address, int timeout = 30) =>
        new HttpLoadSender(new ApiCall { Method = "GET", Address = new Uri(address), Timeout = TimeSpan.FromSeconds(timeout) }, onlyThisComputer: true);

    private static Task<LoadOutcome> RunAsync(LoadPlan plan, string address, int timeout = 30) => RunAsync(plan, Sender(address, timeout));

    private static async Task<LoadOutcome> RunAsync(LoadPlan plan, params ILoadSender[] senders)
    {
        try
        {
            return await new LoadRun(plan, senders).RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(100));
        }
        finally
        {
            foreach (ILoadSender sender in senders)
            {
                sender.Dispose();
            }
        }
    }
}
