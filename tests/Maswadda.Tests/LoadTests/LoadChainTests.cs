using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.LoadTests;
using Maswadda.Application.RequestChains;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.LoadTests;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.LoadTests;

/// <summary>A Load Test card that measures a Request Chain card: one answer is one whole run, and never more requests go out than were said.</summary>
[Collection(PauseTests.Name)]
public sealed class LoadChainTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Token = "hunter2-planted";
    private readonly ScriptedDialogs _dialogs = new(accept: false);
    private Func<int, string, string> _answers = (_, _) => LoadSite.Ok($$"""{"token":"{{Token}}"}""");
    private LoadSite _site = null!;
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    private RequestChainRunner Runner => _h.Services.GetRequiredService<RequestChainRunner>();

    public async Task InitializeAsync()
    {
        _site = new LoadSite((number, head, _) => Task.FromResult(_answers(number, head)));
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, withAppServices: true, tools: new ElementTools(dialogs: _dialogs));
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        _site.Dispose();
        await _h.DisposeAsync();
    }

    [Fact]
    public async Task ALoadTest_RunsTheWholeChain_AndCountsRunsAndRequests()
    {
        CanvasItemViewModel chain = await ChainAsync(Login(), Step("GET", "/orders?t={{token}}"));
        LoadTestElementViewModel card = await AddAsync(Of(chain, requests: 40, atOnce: 5));
        Assert.Equal("40 runs, up to 80 requests · 5 at once · 1 min at most", card.LimitsText);
        await RunAsync(card);
        Assert.Null(card.Notice);
        Assert.Empty(_dialogs.Asked);
        Assert.Equal("All 40 runs were good.", card.Verdict);
        Assert.Equal((40, 80), (Data(card).Load!.Numbers.Count, _site.Requests));
        Assert.Equal(40, _site.Heads.Count(h => h.StartsWith($"GET /orders?t={Token} ", StringComparison.Ordinal)));
        Assert.InRange(_site.MostAtOnce, 1, 5);
        Assert.True(Data(card).Load!.Numbers.Typical > 0);
        Assert.DoesNotContain("planted", card.Model.TextContent, StringComparison.Ordinal);
        await Eventually.TrueAsync(() => _site.Open == 0);
    }

    [Fact]
    public async Task AStressTest_FindsWhereTheChainBreaks()
    {
        CanvasItemViewModel chain = await ChainAsync(Login(), Step("GET", "/orders?t={{token}}"));
        int now = 0;
        using var busy = new LoadSite(async (_, _, ct) =>
        {
            int together = Interlocked.Increment(ref now);
            try
            {
                await Task.Delay(30, ct);
                return together > 5 ? LoadSite.Say("503 Busy") : LoadSite.Ok();
            }
            finally
            {
                Interlocked.Decrement(ref now);
            }
        });
        await SetChainAsync(chain, new ChainData { Steps = [Request("GET", busy.Address + "a"), Request("GET", busy.Address + "b")] });
        LoadTestElementViewModel card = await AddAsync(Of(chain) with { Mode = LoadMode.Stress, UpTo = 20 });
        Assert.Equal("Up to 20 at once · 392 runs, up to 784 requests · 1 min at most", card.LimitsText); // 2 + 20 + 20 + 50 + 100 + 200
        await RunAsync(card);
        LoadResult result = Data(card).Stress!;
        Assert.Equal((LoadBreak.Failed, 5), LoadStress.Judge(result.Steps));
        Assert.Equal([1, 2, 5, 10], result.Steps.Select(s => s.AtOnce));
        Assert.All(result.Steps[^1].Numbers.Reasons, r => Assert.Contains(r.Reason, new[] { "Step 1: 503", "Step 2: 503" }));
        Assert.InRange(busy.Requests, 192, 384); // 192 runs, and one that fails at its first step sends no second
    }

    [Fact]
    public async Task ABenchmark_IsComparedOnlyWithTheSameChain()
    {
        CanvasItemViewModel api = await AddAsync(CanvasItemType.ApiRequest, "Orders", new ApiRequestElementCore(new ApiRequestData { Address = _site.Address + "orders" }).Save());
        ChainStep ofCard = new() { Id = "c", Card = api.Id };
        CanvasItemViewModel chain = await ChainAsync(Login(), ofCard);
        LoadTestElementViewModel card = await AddAsync(Of(chain, requests: 10, atOnce: 1) with { Mode = LoadMode.Benchmark });
        await RunAsync(card);
        Assert.Contains("compared with this one", card.Verdict, StringComparison.Ordinal);
        Assert.Equal((5, 50, 102), (Data(card).Benchmark!.Runs.Count, Data(card).Benchmark!.Numbers.Count, _site.Requests)); // and one to warm up
        await RunAsync(card);
        Assert.Equal(["This run", "Before"], card.Table.Select(r => r.Name));

        // A check alone changes nothing that is sent, but the runs are others.
        await SetChainAsync(chain, new ChainData { Steps = [Login() with { Milliseconds = 60_000 }, ofCard] });
        await RunAsync(card);
        Assert.StartsWith("Not compared with the run before", card.Verdict, StringComparison.Ordinal);
        await RunAsync(card);
        Assert.Equal(2, card.Table.Count);

        await SetTextAsync(api, new ApiRequestElementCore(new ApiRequestData { Address = _site.Address + "orders", TimeoutSeconds = 7 }).Save());
        await RunAsync(card);
        Assert.StartsWith("Not compared with the run before", card.Verdict, StringComparison.Ordinal);
        Assert.Empty(_dialogs.Asked);
    }

    [Fact]
    public async Task AChain_CanBeComparedWithAnAddress_AndEachKeepsToItsOwnRequests()
    {
        CanvasItemViewModel chain = await ChainAsync(Login(), Step("GET", "/b"), Step("GET", "/c"));
        LoadTestElementViewModel card = await AddAsync(Of(chain, requests: 10, atOnce: 1) with { Mode = LoadMode.Benchmark, Other = new LoadTargetData { Address = _site.Address + "alone" } });
        Assert.Equal("5 times 10 runs, up to 204 requests · 1 at once · 1 min at most", card.LimitsText); // 51 runs of three, and 51
        await RunAsync(card);
        Assert.Equal((204, 51), (_site.Requests, _site.Heads.Count(h => h.StartsWith("GET /alone ", StringComparison.Ordinal))));
        Assert.Equal((50, 50), (Data(card).Benchmark!.Numbers.Count, Data(card).Benchmark!.OtherNumbers!.Count));
    }

    [Fact]
    public async Task OnlyAnAllowedChain_IsMeasured_AndTheTestAllowsNothing()
    {
        CanvasItemViewModel chain = await ChainAsync(new ChainData { Steps = [Step("GET", "/a")] }, isAllowed: false);
        LoadTestElementViewModel card = await AddAsync(Of(chain));
        _dialogs.Accept = true;
        for (int i = 0; i < 2; i++)
        {
            await RunAsync(card);
            Assert.Contains("Click Run on its card once", card.Notice, StringComparison.Ordinal);
        }

        Assert.False(await Runner.IsAllowedAsync(await Runner.PlanAsync(chain.Model)));

        // One that deletes is allowed only as it was, and asks each time.
        await SetChainAsync(chain, new ChainData { Steps = [Step("DELETE", "/a")] });
        _dialogs.Accept = false;
        await RunAsync(card);
        Assert.Contains("DELETE removes something", Assert.Single(_dialogs.Asked).Message, StringComparison.Ordinal);
        await SetChainAsync(chain, new ChainData { Steps = [Step("DELETE", "/b")] }, isAllowed: false);
        await RunAsync(card);
        Assert.Contains("was changed or never allowed", card.Notice, StringComparison.Ordinal);
        Assert.Single(_dialogs.Asked);

        await SetChainAsync(chain, new ChainData(), isAllowed: false);
        await RunAsync(card);
        Assert.Equal("Add a request first.", card.Notice);
        await SetChainAsync(chain, new ChainData { Steps = [Step("GET", "/{{nobody}}")] }, isAllowed: false);
        await RunAsync(card);
        Assert.StartsWith("Step 1: ", card.Notice, StringComparison.Ordinal);
        Assert.Equal(0, _site.Requests);
        Assert.False(card.HasNumbers);
    }

    [Fact]
    public async Task OtherComputers_AreAskedAboutEachTime_WithAllServers()
    {
        CanvasItemViewModel chain = await ChainAsync(Login(), Request("GET", "https://shop.example.invalid/{{token}}"), Request("POST", "http://pay.example.invalid:8080/"));
        LoadTestElementViewModel card = await AddAsync(Of(chain, requests: 20, atOnce: 4));
        for (int i = 1; i <= 2; i++)
        {
            await RunAsync(card);
            Assert.Equal(i, _dialogs.Asked.Count);
        }

        Assert.Equal(0, _site.Requests);
        (string title, string message) = _dialogs.Asked[0];
        Assert.Equal("Send up to 60 requests?", title);
        Assert.Contains("up to 20 runs, 4 at once, with up to 60 requests", message, StringComparison.Ordinal);
        Assert.Contains($"• {_site.Address.TrimEnd('/')}\n• https://shop.example.invalid\n• http://pay.example.invalid:8080", message, StringComparison.Ordinal);
        Assert.Contains("Maswadda asks this each time", message, StringComparison.Ordinal);

        // The name leads nowhere, so nothing leaves this PC.
        _dialogs.Accept = true;
        await RunAsync(card);
        Assert.Equal([new LoadFailure("Step 2: Host not found", 20)], Data(card).Load!.Numbers.Reasons);
        Assert.Equal(20, _site.Requests);
        await RunAsync(card);
        Assert.Equal(4, _dialogs.Asked.Count);
    }

    [Fact]
    public async Task AServerThatTheQuestionDidNotName_IsNeverReached()
    {
        // The user allowed this server on the chain's card, but the question of the test can't name it.
        _answers = (_, head) => head.StartsWith("GET /start", StringComparison.Ordinal) ? LoadSite.Ok("""{"next":"http://planted.example.invalid"}""") : LoadSite.Say("302 Found", headers: "Location: http://planted.example.invalid/x\r\n");
        CanvasItemViewModel chain = await ChainAsync(Step("GET", "/start") with { Keep = [new ChainKeep { Name = "next", Path = "next" }] }, Request("GET", "{{next}}/x"));
        ChainPlan plan = await Runner.PlanAsync(chain.Model);
        ChainOutcome allowed = await Runner.NewRun(plan, new ChainOptions { Ask = (_, _) => Task.FromResult(true) }).RunAsync();
        Assert.Equal(ChainCause.NoAnswer, allowed.Broken!.Cause); // it was tried
        LoadTestElementViewModel card = await AddAsync(Of(chain, requests: 5, atOnce: 1));
        _dialogs.Accept = true;
        await RunAsync(card);
        Assert.Contains("comes from an earlier answer", Assert.Single(_dialogs.Asked).Message, StringComparison.Ordinal);
        Assert.Equal([new LoadFailure("Step 2: goes to another server", 5)], Data(card).Load!.Numbers.Reasons);

        // A redirect away from this PC is not followed either.
        CanvasItemViewModel away = await ChainAsync(Step("GET", "/away"));
        card = await AddAsync(Of(away, requests: 5, atOnce: 1));
        await RunAsync(card);
        Assert.Single(_dialogs.Asked);
        Assert.Equal([new LoadFailure("Step 1: goes to another server", 5)], Data(card).Load!.Numbers.Reasons);
        Assert.DoesNotContain("planted", card.Model.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EveryTryAndEveryRow_IsCounted()
    {
        _answers = (_, head) => LoadSite.Ok(head.StartsWith("GET /state", StringComparison.Ordinal) ? """{"state":"open"}""" : "{}");
        ChainStep asks = Step("GET", "/state/{{who}}") with { AsksAgain = true, Tries = 3, EverySeconds = 1, Path = "state", Value = "paid" };
        CanvasItemViewModel chain = await ChainAsync(new ChainData { Table = "who\nomar\nsara", Steps = [asks, Step("GET", "/after"), Step("GET", "/off") with { On = false }] });
        LoadTestElementViewModel card = await AddAsync(Of(chain, requests: 10, atOnce: 10));
        Assert.Equal("10 runs, up to 80 requests · 10 at once · 1 min at most", card.LimitsText); // two rows of three tries and one
        await RunAsync(card);
        Assert.Equal((10, 10, 60), (Data(card).Load!.Numbers.Count, Data(card).Load!.Numbers.Failed, _site.Requests)); // the last step of a failed row is not sent
        Assert.Equal([new LoadFailure("Step 1: a check failed", 10)], Data(card).Load!.Numbers.Reasons);

        // The limits follow the card of the chain without a click.
        await SetChainAsync(chain, new ChainData { Table = "who\nomar\nsara\nlina", Steps = [asks] });
        Assert.StartsWith("10 runs, up to 90 requests", card.LimitsText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Redirects_NeverMakeItSendMoreThanWasSaid()
    {
        _answers = (_, head) => head.StartsWith("GET /near", StringComparison.Ordinal) ? LoadSite.Say("302 Found", headers: "Location: /end\r\n") : LoadSite.Ok();
        CanvasItemViewModel chain = await ChainAsync(Step("GET", "/near"), Step("GET", "/last") with { GoesOn = true });
        LoadTestElementViewModel card = await AddAsync(Of(chain, requests: 10, atOnce: 1));
        await RunAsync(card);
        LoadResult result = Data(card).Load!;
        Assert.Equal((LoadEnd.RequestLimit, 6, 0), (result.End, result.Numbers.Count, result.Numbers.Failed)); // three each; the seventh was cut off
        Assert.Equal(20, _site.Requests);
        Assert.Contains("a redirect counts as a request", card.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stop_EndsEveryRunAtOnce_AndStartsNoRequest()
    {
        using var site = new LoadSite(async (_, head, ct) =>
        {
            await Task.Delay(head.StartsWith("GET /slow", StringComparison.Ordinal) ? Timeout.Infinite : 0, ct);
            return LoadSite.Ok();
        });
        CanvasItemViewModel chain = await ChainAsync(Request("GET", site.Address + "fast"), Request("GET", site.Address + "slow") with { GoesOn = true }, Request("GET", site.Address + "never"));
        LoadTestElementViewModel card = await AddAsync(Of(chain, requests: 3_000, atOnce: 50) with { Seconds = 300 });
        Task running = RunAsync(card);
        await Eventually.TrueAsync(() => site.Requests == 100);
        var clock = Stopwatch.StartNew();
        card.StopCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        output.WriteLine($"Stopped 50 chains in {clock.ElapsedMilliseconds} ms");
        Assert.Equal("Stopped before anything was measured.", card.Notice); // cut off: neither good nor failed
        await Eventually.TrueAsync(() => site.Open == 0);
        await Task.Delay(300);
        Assert.Equal(100, site.Requests);
        Assert.DoesNotContain(site.Heads, h => h.StartsWith("GET /never", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failures_AreAFewWords_WithoutWhatTheServerSaid()
    {
        _answers = (number, head) => head.StartsWith("GET /state", StringComparison.Ordinal) ? LoadSite.Ok($$"""{"state":"planted-{{number}}"}""")
            : head.StartsWith("GET /busy", StringComparison.Ordinal) ? LoadSite.Say("500 planted-words", $"planted {number}") : LoadSite.Ok();
        CanvasItemViewModel chain = await ChainAsync(Step("GET", "/ok"), Step("GET", "/state") with { Path = "state", Value = "paid" });
        LoadTestElementViewModel card = await AddAsync(Of(chain, requests: 30, atOnce: 3));
        await RunAsync(card);
        Assert.Equal([new LoadFailure("Step 2: a check failed", 30)], Data(card).Load!.Numbers.Reasons);
        Assert.Equal("30 of 30 failed: Step 2: a check failed.", card.Verdict);

        await SetChainAsync(chain, new ChainData { Steps = [Step("GET", "/off") with { On = false }, Step("GET", "/busy")] });
        await RunAsync(card);
        Assert.Equal([new LoadFailure("Step 2: 500", 30)], Data(card).Load!.Numbers.Reasons); // the number on the card

        await SetChainAsync(chain, new ChainData { Steps = [Request("GET", $"http://localhost:{ApiRequests.ApiRequestTestServer.FreePort()}/")] });
        card = await AddAsync(Of(chain, requests: 3, atOnce: 3)); // Windows takes two seconds to give up
        await RunAsync(card);
        Assert.Equal([new LoadFailure("Step 1: No connection", 3)], Data(card).Load!.Numbers.Reasons);
        Assert.DoesNotContain("planted", card.Model.TextContent + card.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManyLongAnswers_DoNotStayInMemory()
    {
        string body = $$"""{"token":"{{Token}}","text":"{{new string('x', 200_000)}}"}""";
        _answers = (_, _) => LoadSite.Ok(body);
        CanvasItemViewModel chain = await ChainAsync(Login(), Step("GET", "/b?t={{token}}"), Step("GET", "/c"));
        ChainPlan plan = await Runner.PlanAsync(chain.Model);
        ChainOutcome kept = await Runner.NewRun(plan).RunAsync();
        ChainOutcome bare = await Runner.NewRun(plan, new ChainOptions { KeepsAnswers = false }).RunAsync();
        Assert.True(bare.IsSuccess, bare.Text);
        Assert.True(kept.Rows[0].Steps.Sum(s => s.Answer!.Body!.Length) > 600_000);
        Assert.All(bare.Rows[0].Steps, s => Assert.Equal((200, null, 0, string.Empty), (s.Answer!.Status, s.Answer.Body, s.Answer.Headers.Count, s.Sent)));
        Assert.Empty(bare.Rows[0].Memory.Names);

        LoadTestElementViewModel card = await AddAsync(Of(chain, requests: 1_000, atOnce: 20));
        long before = GC.GetTotalMemory(forceFullCollection: true);
        await RunAsync(card);
        long after = GC.GetTotalMemory(forceFullCollection: true);
        output.WriteLine($"1,000 runs, 3,000 answers of 200 KB: {(after - before) / 1024.0 / 1024:F1} MB more afterwards. {card.Verdict} {string.Join(", ", card.Stats.Select(s => $"{s.Label} {s.Value}"))}");
        Assert.Equal((1_000, 0), (Data(card).Load!.Numbers.Count, Data(card).Load!.Numbers.Failed));
        Assert.True(after - before < 30_000_000, $"{after - before} bytes");
    }

    [Fact]
    public void ThePlan_FitsTheRequestsOfAChainIntoTheLimit()
    {
        foreach (int each in new[] { 1, 2, 3, 30, 333, 454, 9_999, 10_000, 300_000 })
        {
            foreach (int wanted in new[] { 1, 100, 10_000 })
            {
                foreach (int atOnce in new[] { 1, 10, 200 })
                {
                    Check(LoadPlan.Load(wanted, atOnce, 60, each: [each]), each);
                    Check(LoadPlan.Stress(atOnce, 60, each: [each]), each);
                    Check(LoadPlan.Benchmark(wanted, atOnce, 20, 60, each: [each]), each);
                    Check(LoadPlan.Benchmark(wanted, atOnce, 20, 60, isComparison: true, each: [1, each]), each);
                    Check(LoadPlan.Benchmark(wanted, atOnce, 20, 60, isCommand: true, isComparison: true, each: [each, 1]), each);
                }
            }
        }

        Assert.Equal((100, 300), (LoadPlan.Load(100, 10, 60, each: [3]).Requests, LoadPlan.Load(100, 10, 60, each: [3]).MostSent));
        Assert.Equal((333, 9_990), (LoadPlan.Load(10_000, 10, 60, each: [30]).Requests, LoadPlan.Load(10_000, 10, 60, each: [30]).MostSent));
        Assert.Equal([1, 2, 5, 10, 20, 50, 100], LoadPlan.Stress(200, 60, each: [3]).Steps);
        Assert.Equal(100, LoadPlan.Load(100, 10, 60).MostSent);

        static void Check(LoadPlan plan, int each)
        {
            Assert.InRange(plan.MostSent, 1, LoadPlan.MaxRequests);
            Assert.InRange(plan.AtOnce, 1, LoadPlan.MaxAtOnce);
            Assert.True(plan.IsChain && plan.Total >= 1 && plan.Requests >= 0);
            if (each <= 30)
            {
                Assert.Equal((long)plan.Total * (plan.Targets == 1 ? each : each + 1) / plan.Targets, plan.MostSent); // nothing has to be cut off
            }
        }
    }

    [Fact]
    public void TheWindowGoesOn_WhileAChainIsMeasured() => HiddenDesktop.Run(async () =>
    {
        CanvasItemViewModel chain = await ChainAsync(Login(), Step("GET", "/b?t={{token}}"));
        LoadTestElementViewModel card = await AddAsync(Of(chain, requests: 5_000, atOnce: 50));
        (Window window, _) = await SmallCard.ShowAsync(card);
        TimeSpan pause = await UiPause.LongestAsync(() => RunAsync(card));
        output.WriteLine($"5,000 chains of 2 requests, 50 at once: longest pause {pause.TotalMilliseconds:F0} ms, {card.Verdict} {string.Join(", ", card.Stats.Select(s => $"{s.Label} {s.Value}"))}");
        Assert.Equal((5_000, 10_000), (Data(card).Load!.Numbers.Count, _site.Requests));

        // The largest chain: what its card costs when the limits are drawn again.
        string table = "a,b\n" + string.Join('\n', Enumerable.Range(0, 100).Select(i => $"{i},{new string('y', 400)}"));
        await SetChainAsync(chain, new ChainData { Table = table, Steps = [.. Enumerable.Range(0, 30).Select(i => Step("GET", $"/{i}"))] });
        var clock = Stopwatch.StartNew();
        Assert.Contains("requests", card.LimitsText, StringComparison.Ordinal);
        output.WriteLine($"Limits of a chain with 30 steps and 100 rows: {clock.Elapsed.TotalMilliseconds:F1} ms");
        Assert.True(pause < UiPause.Allowed, $"{pause.TotalMilliseconds} ms");
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        using var slow = new LoadSite(async (number, _, ct) =>
        {
            await Task.Delay(number <= 30 ? 0 : Timeout.Infinite, ct);
            return LoadSite.Ok();
        });
        CanvasItemViewModel chain = await ChainAsync(Login(), Step("GET", "/b?t={{token}}"), Step("GET", "/c"));
        CanvasItemViewModel hangs = await ChainAsync(Request("GET", slow.Address), Request("GET", slow.Address));
        LoadTestElementViewModel running = await AddAsync(Of(hangs));
        Task test = RunAsync(running);
        await Eventually.TrueAsync(() => running.ProgressText.Contains("40 requests", StringComparison.Ordinal));
        var numbers = new LoadNumbers(100, 6, 48.2, 91, 130, 184, 0.54, [new LoadFailure("Step 2: 500", 4), new LoadFailure("Step 3: a check failed", 2)]);
        LoadTestElementViewModel load = await AddAsync(Of(chain) with { Load = Result(numbers) });
        LoadTestElementViewModel stress = await AddAsync(Of(chain) with { Mode = LoadMode.Stress, Stress = Result(numbers) with { Steps = [new LoadStep(1, numbers with { Failed = 0, Reasons = [] }), new LoadStep(2, numbers)] } });
        LoadTestElementViewModel refused = await AddAsync(Of(await ChainAsync(new ChainData { Steps = [Step("GET", "/new")] }, isAllowed: false)));
        await RunAsync(refused);
        LoadTestElementViewModel arabic = await AddAsync(Of(chain) with { Mode = LoadMode.Benchmark, Benchmark = Result(numbers with { Failed = 0, Reasons = [] }) with { Runs = [48, 48.1, 48.2, 48.3, 48.4] } }, title: "قياس السلسلة");
        await SmallCard.DrawAsync("load-chain", theme, running, load, stress, refused, arabic);
        running.StopCommand.Execute(null);
        await test;

        static LoadResult Result(LoadNumbers numbers) => new(new DateTimeOffset(2026, 12, 27, 9, 0, 0, TimeSpan.Zero), "same", LoadEnd.Finished, numbers);
    });

    private static LoadTestElementData Of(CanvasItemViewModel chain, int requests = 100, int atOnce = 10) =>
        new() { Target = new LoadTargetData { Card = chain.Id }, Requests = requests, AtOnce = atOnce };

    private ChainStep Login() => Step("GET", "/login") with { Id = "login", Keep = [new ChainKeep { Name = "token", Path = "token" }] };

    private ChainStep Step(string method, string path) => Request(method, _site.Address.TrimEnd('/') + path);

    private static ChainStep Request(string method, string address)
    {
        (string bare, IReadOnlyList<ApiRow> query, _, _) = ApiRequestRules.SplitAddress(address);
        return new ChainStep { Request = new ApiRequestData { Method = method, Address = bare, Query = query } };
    }

    private static LoadTestElementData Data(LoadTestElementViewModel card) => LoadTestElementCore.Load(card.Model.TextContent).Data;

    private static Task RunAsync(LoadTestElementViewModel card) => ((AsyncRelayCommand)card.RunCommand).ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(120));

    private Task<CanvasItemViewModel> ChainAsync(params ChainStep[] steps) => ChainAsync(new ChainData { Steps = steps });

    private async Task<CanvasItemViewModel> ChainAsync(ChainData data, bool isAllowed = true)
    {
        CanvasItemViewModel chain = await AddAsync(CanvasItemType.RequestChain, "Order flow", new RequestChainElementCore(data).Save());
        if (isAllowed)
        {
            await Runner.AllowAsync(await Runner.PlanAsync(chain.Model));
        }

        return chain;
    }

    private async Task SetChainAsync(CanvasItemViewModel chain, ChainData data, bool isAllowed = true)
    {
        await SetTextAsync(chain, new RequestChainElementCore(data).Save());
        if (isAllowed)
        {
            await Runner.AllowAsync(await Runner.PlanAsync(chain.Model));
        }
    }

    private async Task SetTextAsync(CanvasItemViewModel card, string text)
    {
        CanvasItem before = (await _h.Items.GetByIdAsync(card.Id))!;
        CanvasItem after = (await _h.Items.GetByIdAsync(card.Id))!;
        after.UpdateText(text, _h.Clock.UtcNow);
        await _h.Items.SaveAsync(after);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Change", [before], [after], [], []));
        Assert.Equal(text, card.TextContent);
    }

    private async Task<LoadTestElementViewModel> AddAsync(LoadTestElementData data, string title = "Load Test") =>
        (LoadTestElementViewModel)await AddAsync(CanvasItemType.LoadTest, title, new LoadTestElementCore(data).Save());

    private async Task<CanvasItemViewModel> AddAsync(CanvasItemType type, string title, string text)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, type, title, CanvasRect.Create(0, 0, 360, 260), StorageMode.Inline, _h.Clock.UtcNow, text, metadata: title[0] > 'z' ? "{\"direction\":\"rtl\"}" : null);
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return _h.Board.Items.Single(i => i.Id == item.Id);
    }
}
