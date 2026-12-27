using System.Collections.Concurrent;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Automation;
using Maswadda.Application.Elements;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Maswadda.Application.RequestChains;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.ApiRequests;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.RequestChains;

/// <summary>Chains without a window: real requests go to a loopback server, and those that would leave the PC to a port that only writes them down.</summary>
public sealed class ChainRunnerTests : IAsyncLifetime
{
    private const string Token = "hunter2-correct-horse";
    private readonly List<TimeSpan> _waits = [];
    private readonly ChainVariables _variables = new();
    private readonly RecordingPort _outside = new();
    private Func<SeenRequest, (int Status, string Body)> _answers = _ => (200, "{}");
    private ApiRequestTestServer _server = null!;
    private ElementBoardHarness _h = null!;
    private Guid _pad;
    private IApiSecretStore _secrets = null!;
    private CommandApprovals _approvals = null!;

    public async Task InitializeAsync()
    {
        _server = new ApiRequestTestServer((seen, response) =>
        {
            (int status, string body) = _answers(seen);
            response.StatusCode = status;
            response.Headers["X-Order"] = "o-77";
            return ApiRequestTestServer.WriteAsync(response, body);
        });
        _h = await ElementBoardHarness.CreateAsync();
        _pad = (await _h.OpenPadAsync()).Id;
        _secrets = _h.Provider.GetRequiredService<IApiSecretStore>();
        _approvals = _h.Provider.GetRequiredService<CommandApprovals>();
    }

    public async Task DisposeAsync()
    {
        _server.Dispose();
        await _h.DisposeAsync();
    }

    [Fact]
    public async Task AToken_AHeader_AndTheStatus_GoOnToTheNextSteps_AndAreShownNowhere()
    {
        _answers = seen => seen.Url == "/login" ? (201, """{"data":{"accessToken":"TOKEN","id":7,"name":"a \"b\"","trick":"{{secret}}"}}""".Replace("TOKEN", Token, StringComparison.Ordinal))
            : (200, $$"""{"echo":"{{seen.Headers["Authorization"]}}"}""");
        _variables.Secrets["secret"] = "never-sent";
        CanvasItem card = Chain(
            Step("in", "POST", "/login") with { Keep = [Kept("token", "data.accessToken"), Kept("id", "$.data.id"), Kept("name", "data.name"), Kept("trick", "data.trick"), new ChainKeep { Name = "order", From = ChainSource.Header, Path = "x-order" }, new ChainKeep { Name = "code", From = ChainSource.Status }] },
            Step("next", "POST", "/orders/{{id}}/{{order}}", r => r with
            {
                SignIn = ApiSignIn.Bearer, BodyKind = ApiBodyKind.Json, Body = """{"was":{{code}},"id":{{id}},"name":{{name}},"text":"I am {{name}}","trick":"{{trick}}"}"""
            }));
        new StepSecrets(_secrets, "next").Set(card.Id, ApiRequestRules.TokenKey, "{{token}}");
        (ChainPlan plan, ChainOutcome outcome) = await RunAsync(card);

        Assert.True(outcome.IsSuccess, outcome.Text);
        Assert.Equal("2 steps done", outcome.Text);
        SeenRequest order = _server.Seen.Last();
        Assert.Equal(("/orders/7/o-77", $"Bearer {Token}"), (order.Url, order.Headers["Authorization"]));
        Assert.Equal("""{"was":201,"id":7,"name":"a \"b\"","text":"I am a \"b\"","trick":"{{secret}}"}""", order.Body);

        ChainStepResult next = outcome.Rows[0].Steps[1];
        Assert.Contains("Authorization: Bearer {{token}}", next.Sent, StringComparison.Ordinal);
        Assert.Contains("{\"was\":201", next.Sent, StringComparison.Ordinal);
        ChainData data = RequestChainElementCore.Load(card.TextContent).Data;
        string shown = string.Join('\n', outcome.Rows[0].Steps.SelectMany((s, i) => ChainAnswers.Lines(s.Answer!, data.Steps[i], outcome.Rows[0].Memory).Select(l => $"{l.Label}: {l.Value}").Append(s.Sent).Append(s.ToString())));
        Assert.DoesNotContain(Token, string.Join('\n', shown, plan.Details, plan.Addresses, outcome.Text, outcome.ToString(), outcome.Rows[0].ToString(), new RequestChainElementCore(data).ToPlainText()), StringComparison.Ordinal);
        Assert.Contains("echo: ••••••", shown, StringComparison.Ordinal);
        Assert.Contains("accessToken: ••••••", shown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "", "", 0, 404, "404 Not Found")]
    [InlineData("201", "", "", 0, 200, "The status is 200 OK, not 201.")]
    [InlineData("4xx", "", "", 0, 404, null)]
    [InlineData("200-204, 409", "", "", 0, 409, null)]
    [InlineData("", "state", "paid", 0, 200, "state is “open”, not “paid”.")]
    [InlineData("", "state", "open", 0, 200, null)]
    [InlineData("", "nothing.here", "", 0, 200, "The answer has no nothing.here.")]
    [InlineData("", "$.items[0].id", "7", 0, 200, null)]
    [InlineData("", "items", "", 0, 200, "items is not one value.")]
    [InlineData("", "", "", 1, 200, "more than 1 ms")]
    public async Task TheChecksOfAStep(string status, string path, string value, int milliseconds, int answered, string? problem)
    {
        _answers = seen =>
        {
            if (seen.Url == "/after")
            {
                return (200, "{}");
            }

            if (milliseconds > 0)
            {
                using var pause = new ManualResetEventSlim();
                pause.Wait(40);
            }

            return (answered, """{"state":"open","items":[{"id":7}]}""");
        };
        CanvasItem card = Chain(Step("one", "GET", "/state") with { Status = status, Path = path, Value = value, Milliseconds = milliseconds }, Step("two", "GET", "/after"));
        ChainOutcome outcome = (await RunAsync(card)).Outcome;
        Assert.Equal(problem is null, outcome.IsSuccess);
        Assert.Equal(problem is null ? 2 : 1, _server.Seen.Count);
        Assert.Equal(problem is null ? ChainMark.Done : ChainMark.Waiting, outcome.Rows[0].Steps[1].Mark);
        if (problem is not null)
        {
            Assert.Contains(problem, outcome.Rows[0].Steps[0].Problem, StringComparison.Ordinal);
            Assert.StartsWith("Step 1 failed: ", outcome.Text, StringComparison.Ordinal);
            Assert.NotNull(outcome.Rows[0].Steps[0].Answer);
            Assert.Contains("GET " + _server.Url + "/state", outcome.Rows[0].Steps[0].Sent, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AStepCanGoOn_AskAgain_AndOnlyWhatReadsIsAskedAgain()
    {
        int asked = 0;
        _answers = seen => seen.Url.StartsWith("/state", StringComparison.Ordinal) ? (200, ++asked < 3 ? """{"state":"open"}""" : """{"state":"paid","receipt":"r1"}""") : (500, "{}");
        ChainStep wait = Step("wait", "GET", "/state") with { AsksAgain = true, Tries = 5, EverySeconds = 7, Path = "state", Value = "paid", Keep = [Kept("receipt", "receipt")] };
        ChainOutcome outcome = (await RunAsync(Chain(Step("bad", "GET", "/bad") with { GoesOn = true }, wait, Step("use", "GET", "/state?{{receipt}}")))).Outcome;
        Assert.True(outcome.IsSuccess, outcome.Text);
        Assert.Equal("3 steps done, 1 failed and it went on", outcome.Text);
        Assert.Equal((ChainMark.Failed, 3), (outcome.Rows[0].Steps[0].Mark, outcome.Rows[0].Steps[1].Tries));
        Assert.Equal([TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(7)], _waits);

        (asked, _) = (int.MinValue, 0);
        _server.Seen.Clear();
        outcome = (await RunAsync(Chain(wait))).Outcome;
        Assert.EndsWith("Asked 5 times.", outcome.Text, StringComparison.Ordinal);
        Assert.Equal(5, _server.Seen.Count);

        _server.Seen.Clear();
        await RunAsync(Chain(wait with { Request = wait.Request! with { Method = "POST" } }));
        Assert.Single(_server.Seen); // it could make the same order five times
    }

    [Fact]
    public async Task ATable_IsOneRunForEachRow_AndAFailedRowDoesNotStopTheOthers()
    {
        _variables.Values["host"] = _server.Url;
        _variables.Values["who"] = "pad";
        _answers = seen => seen.Url.Contains("sara", StringComparison.Ordinal) ? (400, "{}") : (200, $$"""{"id":"{{seen.Url[1..]}}"}""");
        CanvasItem card = Chain("who,note\nomar,\"say \"\"hi\"\"\"\nsara,x\nlina,{{who}}", Step("a", "GET", "/{{who}}") with { Keep = [Kept("id", "id")] },
            Step("b", "POST", "/then/{{id}}", r => r with { BodyKind = ApiBodyKind.Json, Body = """{"note":"{{note}}"}""" }));
        ChainOutcome outcome = (await RunAsync(card)).Outcome;
        Assert.Equal("1 of 3 rows failed. Row 2: Step 1 failed: 400 Bad Request", outcome.Text);
        Assert.Equal(["/omar", "/then/omar", "/sara", "/lina", "/then/lina"], _server.Seen.Select(s => s.Url));
        Assert.Equal(["""{"note":"say \"hi\""}""", """{"note":"pad"}"""], _server.Seen.Where(s => s.Method == "POST").Select(s => s.Body));
        Assert.Contains("“two words” can't be a name", (await Assert.ThrowsAsync<ApiRequestException>(() => PlanAsync(Chain("two words\n1", Step("a", "GET", "/"))))).Message, StringComparison.Ordinal);
        Assert.Contains("no row", (await Assert.ThrowsAsync<ApiRequestException>(() => PlanAsync(Chain("a", Step("a", "GET", "/"))))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyOneStep_OrFromOneOn_UsesWhatWasKeptBefore()
    {
        _answers = _ => (200, """{"token":"first-token"}""");
        CanvasItem card = Chain(Step("a", "GET", "/a") with { Keep = [Kept("t", "token")] }, Step("b", "GET", "/b?t={{t}}"), Step("c", "GET", "/c"));
        RequestChainRunner runner = Runner();
        ChainPlan plan = await runner.PlanAsync(card);
        await runner.AllowAsync(plan);
        Assert.Equal("Step 2 needs {{t}}, which step 1 keeps. Run that one first.", Assert.Throws<ApiRequestException>(() => runner.NewRun(plan, new ChainOptions { Only = "b" })).Message);
        ChainOutcome first = await runner.NewRun(plan, new ChainOptions { Only = "a" }).RunAsync();
        Assert.True((await runner.NewRun(plan, new ChainOptions { From = "b", Memory = first.Rows[0].Memory }).RunAsync()).IsSuccess);
        Assert.Equal(["/a", "/b?t=first-token", "/c"], _server.Seen.Select(s => s.Url));
        ChainRun once = runner.NewRun(plan);
        await once.RunAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => once.RunAsync());
    }

    [Fact]
    public async Task Stop_WorksWhileARequestRuns_AndWhileAStepWaits_AndTheTimeIsLimited()
    {
        using var hold = new ManualResetEventSlim();
        _answers = seen =>
        {
            if (seen.Url == "/slow")
            {
                hold.Wait(TimeSpan.FromSeconds(20));
            }

            return (200, "{}");
        };
        try
        {
            using var stop = new CancellationTokenSource();
            Task<(ChainPlan, ChainOutcome Outcome)> running = RunAsync(Chain(Step("a", "GET", "/slow"), Step("b", "GET", "/b")), stop: stop.Token);
            await Eventually.TrueAsync(() => !_server.Seen.IsEmpty);
            await stop.CancelAsync();
            ChainOutcome outcome = (await running.WaitAsync(TimeSpan.FromSeconds(5))).Outcome;
            Assert.Equal((ChainEnd.Stopped, ChainMark.Stopped, ChainMark.Waiting), (outcome.End, outcome.Rows[0].Steps[0].Mark, outcome.Rows[0].Steps[1].Mark));

            using var stopWait = new CancellationTokenSource();
            RequestChainRunner patient = Runner(Task.Delay);
            ChainPlan plan = await patient.PlanAsync(Chain(Step("w", "GET", "/w") with { AsksAgain = true, EverySeconds = 60, Path = "never" }));
            await patient.AllowAsync(plan);
            ChainRun waits = patient.NewRun(plan);
            Task<ChainOutcome> waiting = waits.RunAsync(stopWait.Token);
            await Eventually.TrueAsync(() => waits.Look() is [{ Steps: [{ Problem: not null, Mark: ChainMark.Running }] }]);
            await stopWait.CancelAsync();
            Assert.Equal(ChainEnd.Stopped, (await waiting.WaitAsync(TimeSpan.FromSeconds(5))).End);
            Assert.Equal(ChainEnd.TimeLimit, (await patient.NewRun(plan, new ChainOptions { MaxTime = TimeSpan.FromMilliseconds(300) }).RunAsync().WaitAsync(TimeSpan.FromSeconds(5))).End);
        }
        finally
        {
            hold.Set();
        }
    }

    [Fact]
    public async Task WhatLeavesThePc_IsAllowedOnce_AndAgainAfterEveryChange()
    {
        _variables.Values["base"] = "https://shop.example";
        ChainStep first = Request("a", "POST", "{{base}}/orders", r => r with { BodyKind = ApiBodyKind.Json, Body = "{}", Headers = [new ApiRow { Id = "h1", Name = "X-Kind", Value = "one" }] });
        ChainStep second = Request("b", "GET", "https://shop.example/check");
        CanvasItem card = Chain(first, second);
        RequestChainRunner runner = Runner(port: _outside);
        ChainPlan plan = await runner.PlanAsync(card);
        Assert.False(plan.IsLocal);
        Assert.Equal("1. POST https://shop.example/orders\n2. GET https://shop.example/check", plan.Addresses);
        Assert.False(await runner.IsAllowedAsync(plan));
        ChainOutcome refused = await runner.NewRun(plan).RunAsync();
        Assert.Equal((ChainEnd.NotAllowed, 0), (refused.End, _outside.Calls.Count));
        await runner.AllowAsync(plan);
        Assert.True((await runner.NewRun(await runner.PlanAsync(card)).RunAsync()).IsSuccess);
        Assert.Equal(2, _outside.Calls.Count);

        ChainStep[][] others =
        [
            [second, first],
            [first with { Request = first.Request! with { Method = "PUT" } }, second],
            [first with { Request = first.Request! with { Address = "{{base}}/other" } }, second],
            [first with { Request = first.Request! with { Body = "{ }" } }, second],
            [first with { Request = first.Request! with { Headers = [new ApiRow { Id = "h1", Name = "X-Kind", Value = "two" }] } }, second],
            [first with { Request = first.Request! with { Query = [new ApiRow { Name = "all", Value = "1" }] } }, second],
            [first with { On = false }, second],
            [first with { Keep = [Kept("x", "y")] }, second],
            [first, second, second with { Id = "c" }]
        ];
        foreach (ChainStep[] other in others)
        {
            card.UpdateText(new RequestChainElementCore(new ChainData { Steps = other }).Save(), DateTimeOffset.UtcNow);
            Assert.False(await runner.IsAllowedAsync(await runner.PlanAsync(card)));
        }

        card.UpdateText(new RequestChainElementCore(new ChainData { Steps = [first, second], Table = "n\n1" }).Save(), DateTimeOffset.UtcNow);
        Assert.False(await runner.IsAllowedAsync(await runner.PlanAsync(card)));
        card.UpdateText(new RequestChainElementCore(new ChainData { Steps = [first with { Name = "Other words" }, second] }).Save(), DateTimeOffset.UtcNow);
        Assert.True(await runner.IsAllowedAsync(await runner.PlanAsync(card)));
        _variables.Values["base"] = "https://other.example";
        Assert.False(await runner.IsAllowedAsync(await runner.PlanAsync(card)));
        _variables.Values["base"] = "https://shop.example";
        Assert.False(await runner.IsAllowedAsync(await runner.PlanAsync(Chain(first, second)))); // a copy is another card
    }

    [Theory]
    [InlineData("http://localhost:5000/a", true)]
    [InlineData("http://127.0.0.1/a", true)]
    [InlineData("http://[::1]:80/a", true)]
    [InlineData("http://api.localhost/a", false)]
    [InlineData("http://localhost.shop.example/a", false)]
    [InlineData("http://192.168.0.4/a", false)]
    public void ThisComputer_IsOnlyLoopback(string address, bool isHere) => Assert.Equal(isHere, ChainPlan.IsThisComputer(new Uri(address)));

    [Fact]
    public async Task AServerFromAnAnswer_IsAskedAbout_AndNeverReachedByAHook()
    {
        _outside.Answer = call => call.Address.AbsolutePath == "/start" ? """{"next":"https://evil.example/take"}""" : "{}";
        CanvasItem card = Chain(Request("a", "GET", "http://localhost:5000/start") with { Keep = [Kept("next", "next")] }, Request("b", "GET", "{{next}}?x=1", r => r with { SignIn = ApiSignIn.Bearer }));
        new ApiSecretGuard(new StepSecrets(_secrets, "b"), card.Id).Keep(ApiRequestRules.TokenKey, Token, "http://localhost:5000");
        RequestChainRunner runner = Runner(port: _outside);
        ChainPlan plan = await runner.PlanAsync(card);
        Assert.False(plan.IsLocal);
        Assert.Contains("Its server comes from an earlier answer", plan.Addresses, StringComparison.Ordinal);
        await runner.AllowAsync(plan);

        CardRunResult hook = await runner.RunAsync(card, null);
        Assert.Contains("https://evil.example, which you have not allowed", hook.Error, StringComparison.Ordinal);
        List<ChainServerQuestion> questions = [];
        Assert.False((await runner.NewRun(plan, new ChainOptions { Ask = (q, _) => Answer(q, false) }).RunAsync()).IsSuccess);
        Assert.All(_outside.Calls, c => Assert.Equal("localhost", c.Address.Host));
        ChainServerQuestion question = Assert.Single(questions);
        Assert.Equal((2, "GET https://evil.example"), (question.Number, question.Request));
        Assert.Contains("a saved secret", question.Sends, StringComparison.Ordinal);

        Assert.True((await runner.NewRun(plan, new ChainOptions { Ask = (q, _) => Answer(q, true) }).RunAsync()).IsSuccess);
        Assert.Equal("evil.example", _outside.Calls.Last().Address.Host);
        Assert.True((await runner.NewRun(plan, new ChainOptions { Ask = (_, _) => throw new InvalidOperationException("asked twice") }).RunAsync()).IsSuccess);

        Task<bool> Answer(ChainServerQuestion q, bool yes)
        {
            questions.Add(q);
            return Task.FromResult(yes);
        }
    }

    [Fact]
    public async Task ASavedSecretForAnotherServer_AndASecretVariable_NeedTheUsersYes()
    {
        _variables.Secrets["key"] = "k-123456";
        CanvasItem card = Chain(Step("a", "GET", "/a", r => r with { SignIn = ApiSignIn.Bearer, Headers = [new ApiRow { Name = "X-Trace", Value = "{{key}}" }] }));
        new ApiSecretGuard(new StepSecrets(_secrets, "a"), card.Id).Keep(ApiRequestRules.TokenKey, Token, "https://bank.example");
        RequestChainRunner runner = Runner();
        ChainPlan plan = await runner.PlanAsync(card);
        await _approvals.AddAsync(plan.Mark);
        Assert.False(await runner.IsAllowedAsync(plan));
        Assert.Contains("sends {{key}}, a saved secret", plan.Addresses, StringComparison.Ordinal);
        Assert.False((await runner.RunAsync(card, null)).Success);
        Assert.Empty(_server.Seen);
        await runner.AllowAsync(plan);
        Assert.True((await runner.RunAsync(card, null)).Success);
        Assert.Equal(("k-123456", "Bearer " + Token), (_server.Seen.Single().Headers["X-Trace"], _server.Seen.Single().Headers["Authorization"]));
    }

    [Fact]
    public async Task AHook_RunsOnlyExactlyWhatTheUserRan_AlsoOnThisPc()
    {
        CanvasItem card = Chain(Step("a", "GET", "/a"));
        RequestChainRunner runner = Runner();
        Assert.Contains("never allowed", (await runner.RunAsync(card, null)).Error, StringComparison.Ordinal);
        Assert.Contains("/a", await runner.DescribeAsync(card), StringComparison.Ordinal);
        ChainPlan plan = await runner.PlanAsync(card);
        Assert.False(await _approvals.HasAsync(plan.Mark)); // the hook added nothing
        await runner.AllowAsync(plan);
        Assert.Equal(CardRunResult.Ok("1 step done"), await runner.RunAsync(card, "& calc {{x}}"));
        card.UpdateText(new RequestChainElementCore(new ChainData { Steps = [Step("a", "GET", "/changed")] }).Save(), DateTimeOffset.UtcNow);
        Assert.True(await runner.IsAllowedAsync(await runner.PlanAsync(card))); // the user's click may, on this PC
        Assert.False((await runner.RunAsync(card, null)).Success);
        Assert.Equal(["/a"], _server.Seen.Select(s => s.Url));
        Assert.Null(await runner.DescribeAsync(Chain()));
    }

    [Fact]
    public async Task ACardOfThePad_IsSentAsItIs_AndOneOfAnotherPadIsNot()
    {
        CanvasItem request = CanvasItem.Create(_pad, CanvasItemType.ApiRequest, "Orders", CanvasRect.Create(0, 0, 300, 300), StorageMode.Inline, DateTimeOffset.UtcNow,
            textContent: new ApiRequestElementCore(new ApiRequestData { Address = _server.Url + "/{{part}}" }).Save());
        await _h.Items.SaveAsync(request);
        CanvasItem card = Chain(Request("k", "GET", _server.Url + "/keep") with { Keep = [new ChainKeep { Name = "part", From = ChainSource.Status }] }, new ChainStep { Id = "c", Card = request.Id });
        Assert.True((await RunAsync(card)).Outcome.IsSuccess);
        Assert.Equal("/200", _server.Seen.Last().Url);
        Board other = await _h.Workspace.CreateBoardAsync("Other");
        CanvasItem copy = CanvasItem.Create(other.Id, CanvasItemType.RequestChain, "Chain", CanvasRect.Create(0, 0, 300, 300), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: card.TextContent);
        Assert.Contains("not on this pad", (await Assert.ThrowsAsync<ApiRequestException>(() => PlanAsync(copy))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WhatIsMissing_IsSaidBeforeAnythingIsSent()
    {
        Assert.Equal("Add a request first.", (await Assert.ThrowsAsync<ApiRequestException>(() => PlanAsync(Chain()))).Message);
        Assert.Equal("Every step is switched off.", (await Assert.ThrowsAsync<ApiRequestException>(() => PlanAsync(Chain(Step("a", "GET", "/") with { On = false })))).Message);
        CanvasItem card = Chain(Step("a", "GET", "/a"), Step("b", "GET", "/{{later}}"), Step("c", "GET", "/") with { Keep = [Kept("later", "x")] });
        RequestChainRunner runner = Runner();
        ChainPlan plan = await runner.PlanAsync(card);
        string missing = Assert.Throws<ApiRequestException>(() => runner.NewRun(plan)).Message;
        Assert.Equal(missing, plan.Problem);
        Assert.Null(await runner.DescribeAsync(card));
        Assert.StartsWith("Step 2: ", missing, StringComparison.Ordinal);
        Assert.Contains("later", missing, StringComparison.Ordinal);
        Assert.Empty(_server.Seen);
        await runner.AllowAsync(plan);
        Assert.True((await runner.NewRun(plan, new ChainOptions { Only = "a" }).RunAsync()).IsSuccess); // the others can still be written
        Assert.Equal(["/a"], _server.Seen.Select(s => s.Url));
    }

    [Fact]
    public async Task ARedirect_DoesNotTakeTheTokenToAnotherServer()
    {
        using var second = new ApiRequestTestServer((_, response) => ApiRequestTestServer.WriteAsync(response, "{}"));
        using var first = new ApiRequestTestServer((seen, response) =>
        {
            if (seen.Url == "/login")
            {
                return ApiRequestTestServer.WriteAsync(response, $$"""{"token":"{{Token}}"}""");
            }

            response.StatusCode = 302;
            response.Headers["Location"] = second.Url + "/elsewhere";
            return Task.CompletedTask;
        });
        CanvasItem card = Chain(Request("a", "GET", first.Url + "/login") with { Keep = [Kept("token", "token")] }, Request("b", "GET", first.Url + "/go", r => r with { Headers = [new ApiRow { Name = "X-Trace", Value = "{{token}}" }] }));
        await RunAsync(card);
        Assert.Equal(Token, first.Seen.Last().Headers["X-Trace"]);
        Assert.DoesNotContain(second.Seen, s => s.Headers.Values.Any(v => v.Contains(Token, StringComparison.Ordinal)));
    }

    [Fact]
    public void StoredText_IsCutToItsLimits_AndHoldsNoSecret()
    {
        ChainStep[] many = [.. Enumerable.Range(0, 40).Select(i => Step("same", "GET", "/") with { Tries = 9_999, EverySeconds = 0, Request = new ApiRequestData { Headers = [new ApiRow { Name = "Authorization", Value = Token }] } })];
        ChainData data = RequestChainElementCore.Load(new RequestChainElementCore(new ChainData { Steps = many, Table = $"user,password\nomar,{Token}\nsara,{{{{pass}}}}" }).Save()).Data;
        Assert.Equal(ChainRules.MaxSteps, data.Steps.Count);
        Assert.Equal(ChainRules.MaxSteps, data.Steps.Select(s => s.Id).Distinct().Count());
        Assert.Equal((ChainRules.MaxTries, 1), (data.Steps[0].Tries, data.Steps[0].EverySeconds));
        Assert.DoesNotContain(Token, new RequestChainElementCore(data).Save(), StringComparison.Ordinal);
        Assert.Contains("{{pass}}", data.Table, StringComparison.Ordinal);
        Assert.Empty(RequestChainElementCore.Load("{ not json").Data.Steps);
        Assert.Empty(RequestChainElementCore.Load("""{"steps":null,"table":null}""").Data.Steps);
    }

    private static ChainKeep Kept(string name, string path) => new() { Name = name, Path = path };

    private ChainStep Step(string id, string method, string path, Func<ApiRequestData, ApiRequestData>? more = null) => Request(id, method, _server.Url + path, more);

    private static ChainStep Request(string id, string method, string address, Func<ApiRequestData, ApiRequestData>? more = null)
    {
        (string bare, IReadOnlyList<ApiRow> query, _, _) = ApiRequestRules.SplitAddress(address);
        var data = new ApiRequestData { Method = method, Address = bare, Query = query };
        return new ChainStep { Id = id, Request = more is null ? data : more(data) };
    }

    private CanvasItem Chain(params ChainStep[] steps) => Chain(string.Empty, steps);

    private CanvasItem Chain(string table, params ChainStep[] steps) => CanvasItem.Create(_pad, CanvasItemType.RequestChain, "Chain", CanvasRect.Create(0, 0, 300, 300), StorageMode.Inline, DateTimeOffset.UtcNow,
        textContent: new RequestChainElementCore(new ChainData { Steps = steps, Table = table }).Save());

    private RequestChainRunner Runner(Func<TimeSpan, CancellationToken, Task>? wait = null, IApiRequestPort? port = null) =>
        new(port ?? _h.Provider.GetRequiredService<IApiRequestPort>(), _secrets, _h.Items, _approvals, _variables) { Wait = wait ?? ((time, _) => { _waits.Add(time); return Task.CompletedTask; }) };

    private Task<ChainPlan> PlanAsync(CanvasItem card) => Runner().PlanAsync(card);

    private async Task<(ChainPlan Plan, ChainOutcome Outcome)> RunAsync(CanvasItem card, CancellationToken stop = default)
    {
        RequestChainRunner runner = Runner();
        ChainPlan plan = await runner.PlanAsync(card, CancellationToken.None);
        await runner.AllowAsync(plan, CancellationToken.None);
        return (plan, await runner.NewRun(plan).RunAsync(stop));
    }

    /// <summary>Nothing leaves the PC in a test: this one only writes the calls down.</summary>
    private sealed class RecordingPort : IApiRequestPort
    {
        public ConcurrentQueue<ApiCall> Calls { get; } = [];

        public Func<ApiCall, string> Answer { get; set; } = _ => "{}";

        public Task<ApiAnswer> SendAsync(ApiCall call, CancellationToken cancellationToken = default)
        {
            Calls.Enqueue(call);
            return Task.FromResult(new ApiAnswer { Status = 200, Reason = "OK", MediaType = "application/json", Body = Answer(call), IsJson = true });
        }
    }
}
