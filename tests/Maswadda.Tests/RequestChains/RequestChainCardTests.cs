using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Maswadda.App.Actions;
using Maswadda.App.Behaviors;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.AppExport;
using Maswadda.Application.Automation;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp;
using Maswadda.Application.Mcp.Tools;
using Maswadda.Application.Ports;
using Maswadda.Application.RequestChains;
using Maswadda.Application.Sharing;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.ApiRequests;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.RequestChains;

/// <summary>The Request Chain card on a real board (SQLite and secret files in a temp folder), against a loopback server.</summary>
[Trait("Category", "Integration")]
[Collection(PauseTests.Name)]
public sealed class RequestChainCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const string Token = "hunter2-correct-horse";
    private readonly ScriptedDialogs _dialogs = new(accept: true);
    private readonly ChainVariables _variables = new();
    private Func<SeenRequest, HttpListenerResponseAnswer> _answers = seen => new(200, seen.Url switch
    {
        "/login" => $$$"""{"data":{"accessToken":"{{{Token}}}","user":{"id":7,"name":"Omar"}},"expires":3600,"roles":["buyer","admin"],"active":true}""",
        _ => """{"order":{"id":1042,"state":"paid","total":79.5},"items":[{"sku":"A-1","count":2}]}"""
    });
    private ApiRequestTestServer _server = null!;
    private ElementBoardHarness _h = null!;
    private Board _pad = null!;

    public async Task InitializeAsync()
    {
        _server = new ApiRequestTestServer((seen, response) =>
        {
            HttpListenerResponseAnswer answer = _answers(seen);
            response.StatusCode = answer.Status;
            return ApiRequestTestServer.WriteAsync(response, answer.Body);
        });
        _h = await ElementBoardHarness.CreateAsync((_, provider) => new DictionaryServiceProvider(provider).Add<IVariableResolver>(_variables).Add(new RequestChainRunner(
            provider.GetRequiredService<IApiRequestPort>(), provider.GetRequiredService<IApiSecretStore>(), provider.GetRequiredService<ICanvasItemRepository>(),
            provider.GetRequiredService<Maswadda.Application.Launcher.CommandApprovals>(), _variables)), new ElementTools(null, _dialogs));
        _pad = await _h.OpenPadAsync();
    }

    public async Task DisposeAsync()
    {
        _server.Dispose();
        await _h.DisposeAsync();
    }

    [Fact]
    public void FromAnEmptyCard_ToAKeptToken_WithClicksOnly() => HiddenDesktop.Run(async () =>
    {
        RequestChainElementViewModel card = await AddAsync();
        Assert.True(card.IsEmpty);
        Assert.False(card.CanShowRun);
        await RunAsync(card.AddRequestCommand);
        Assert.True(card.IsRequestShown);
        card.Form!.Method = "POST";
        card.Form.Address = _server.Url + "/login";
        Assert.False(card.Form.CanSend);
        await RunAsync(card.Form.SendCommand);
        Assert.Empty(_server.Seen);

        await RunAsync(card.AddRequestCommand);
        card.Form!.Address = _server.Url + "/orders";
        card.Form.SignIn = ApiSignIn.Bearer;
        card.Form.SignInSecret!.Input = "{{accessToken}}";
        await RunAsync(card.CloseCommand);
        Assert.Equal(["POST", "GET"], card.Rows.Select(r => r.Method));

        // The first step alone, then a click on its token, then from the second one on.
        await RunAsync(Action(card, 0, "only"));
        Assert.Equal((1, "Send these requests?"), (_dialogs.Asked.Count, _dialogs.Asked[0].Title));
        Assert.Contains($"1. POST {_server.Url}/login\n2. GET {_server.Url}/orders", _dialogs.Asked[0].Message, StringComparison.Ordinal);
        Assert.Equal((ChainMark.Done, ChainMark.None), (card.Rows[0].Mark, card.Rows[1].Mark));
        await RunAsync(card.SelectCommand, card.Rows[0]);
        await Eventually.TrueAsync(() => !card.IsReading);
        ChainAnswerRow token = card.AnswerRows!.Single(r => r.Label == "accessToken");
        await RunAsync(card.KeepCommand, token);
        await Eventually.TrueAsync(() => !card.IsReading);
        token = card.AnswerRows!.Single(r => r.Label == "accessToken");
        Assert.Equal(("{{accessToken}}", ChainMemory.Hidden), (token.KeptText, token.Value));
        await RunAsync(Action(card, 1, "from"));
        Assert.Equal("Bearer " + Token, _server.Seen.Last().Headers["Authorization"]);
        Assert.Equal(2, _server.Seen.Count);
        Assert.Single(_dialogs.Asked); // it stays on this PC

        await RunAsync(card.RunCommand);
        Assert.StartsWith("2 steps done · ", card.Notice, StringComparison.Ordinal);
        await RunAsync(card.SelectCommand, card.Rows.Single(r => r.Number == 2));
        Assert.Contains("Authorization: Bearer {{accessToken}}", card.SentText, StringComparison.Ordinal);

        // Nothing of the token is anywhere but in memory.
        CanvasItem stored = (await _h.Items.GetByIdAsync(card.Id))!;
        string everything = string.Join('\n', stored.TextContent, stored.Title, card.ToPlainText(), card.ToMarkdown(), card.SearchText, card.AiContextText, card.SentText, card.Notice,
            CardView.From(stored).Text, DefaultCardPlainTextProvider.Instance.GetPlainText(stored), new ElementPlainTextPort(ElementRegistry.Default).PlainTextOf(stored));
        Assert.DoesNotContain(Token, everything, StringComparison.Ordinal);
        Assert.Empty(await _h.Items.SearchAsync(Token));
        foreach (string file in Directory.GetFiles(_h.Provider.GetRequiredService<MaswaddaStorageOptions>().DataDirectory, "*", SearchOption.AllDirectories))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, System.Text.Encoding.Latin1);
            Assert.False((await reader.ReadToEndAsync()).Contains(Token, StringComparison.Ordinal), Path.GetFileName(file));
        }
    });

    [Fact]
    public void AFailedStep_IsOpened_WithWhatWasSentAndWhatCameBack() => HiddenDesktop.Run(async () =>
    {
        _answers = seen => seen.Url == "/b" ? new(409, """{"error":"already paid"}""") : new(200, "{}");
        RequestChainElementViewModel card = await AddAsync(Own("a", "GET", "/a"), Own("b", "PUT", "/b"), Own("c", "GET", "/c"));
        await RunAsync(card.RunCommand);
        await Eventually.TrueAsync(() => !card.IsReading);
        Assert.Equal([ChainMark.Done, ChainMark.Failed, ChainMark.Waiting], card.Rows.Select(r => r.Mark));
        Assert.True(card.HasFailed && card.IsAnswerShown && card.Rows[1].IsSelected);
        Assert.Equal("409 Conflict", card.Problem);
        Assert.Contains(card.AnswerRows!, r => r is { Label: "error", Value: "already paid" });
        Assert.Contains("PUT " + _server.Url + "/b", card.SentText, StringComparison.Ordinal);
        Assert.Equal(2, _server.Seen.Count);
    });

    [Fact]
    public void NothingButAClick_StartsAChain_AndANoSendsNothing() => HiddenDesktop.Run(async () =>
    {
        RequestChainElementViewModel card = await AddAsync(Own("a", "GET", "/a"));
        (Window window, _) = await SmallCard.ShowAsync(card);
        card.Model.UpdateText(new RequestChainElementCore(new ChainData { Steps = [Own("a", "GET", "/b")] }).Save(), DateTimeOffset.UtcNow);
        card.RefreshFromModel();
        await HiddenDesktop.SettleAsync();
        Assert.Empty(_server.Seen);
        _dialogs.Accept = false;
        await RunAsync(card.RunCommand);
        Assert.Equal((0, "Nothing was sent."), (_server.Seen.Count, card.Notice));
        card.IsFixed = true; // a shared pad where this person may not change it
        Assert.False(card.CanShowRun);
        await RunAsync(Action(card, 0, "only"));
        Assert.Empty(_server.Seen);
        Assert.Single(_dialogs.Asked);
        window.Close();
    });

    [Fact]
    public void Steps_AreMoved_Copied_SwitchedOff_AndRemoved_WithTheirSecrets() => HiddenDesktop.Run(async () =>
    {
        IApiSecretStore store = _h.Provider.GetRequiredService<IApiSecretStore>();
        RequestChainElementViewModel card = await AddAsync(Own("a", "GET", "/a"), Own("b", "GET", "/b"));
        new StepSecrets(store, "a").Set(card.Id, ApiRequestRules.TokenKey, Token);
        await RunAsync(Action(card, 0, "copy"));
        ChainData data = Stored(card);
        Assert.Equal(["/a", "/a", "/b"], data.Steps.Select(s => s.Request!.Address[_server.Url.Length..]));
        Assert.Equal(Token, new StepSecrets(store, data.Steps[1].Id).Get(card.Id, ApiRequestRules.TokenKey));
        await RunAsync(card.ReorderCommand, new DropRequest(card.Rows[2], card.Rows[0], DropPlacement.Before));
        Assert.Equal("b", Stored(card).Steps[0].Id);
        await RunAsync(Action(card, 0, "down"));
        await RunAsync(Action(card, 1, "on"));
        await RunAsync(Action(card, 0, "remove"));
        data = Stored(card);
        Assert.Equal([("b", false), (data.Steps[1].Id, true)], data.Steps.Select(s => (s.Id, s.On)));
        await RunAsync(card.RunCommand);
        Assert.Equal(["/a"], _server.Seen.Select(s => s.Url));
    });

    [Fact]
    public void CardsOfThePad_AreDroppedOnTheChain_AndStayWhereTheyWere() => HiddenDesktop.Run(async () =>
    {
        RequestChainElementViewModel card = await AddAsync();
        CanvasItemViewModel request = await AddItemAsync(CanvasItemType.ApiRequest, "Orders", new ApiRequestElementCore(new ApiRequestData { Method = "PATCH", Address = _server.Url + "/x" }).Save(), 900);
        CanvasItemViewModel note = await AddItemAsync(CanvasItemType.Text, "Note", "hello", 1400);
        request.UpdatePositionFromDrag(40, 40, DateTimeOffset.UtcNow);
        Assert.False(await _h.Board.TryDropOnCardAsync([(request, 900, 0)], 3000, 3000));
        Assert.False(await _h.Board.TryDropOnCardAsync([(request, 900, 0), (note, 1400, 0)], 60, 60));
        Assert.True(await _h.Board.TryDropOnCardAsync([(request, 900, 0)], 60, 60));
        Assert.Equal((900d, 0d), (request.X, request.Y));
        ChainStepRow row = Assert.Single(card.Rows);
        Assert.Equal(("PATCH", "Orders"), (row.Method, row.Name));
        Assert.Equal(request.Id, Stored(card).Steps.Single().Card);
        request.Title = "All orders";
        Assert.Equal("All orders", row.Name);
        request.Title = "Orders";
        await RunAsync(card.SelectCommand, row);
        Assert.False(card.HasForm);
        Assert.Contains("“Orders”", card.CardText, StringComparison.Ordinal);
        await RunAsync(card.RunCommand);
        Assert.Equal(("PATCH", "/x"), (_server.Seen.Single().Method, _server.Seen.Single().Url));
    });

    [Fact]
    public void Stop_AndTheTable_AndTheRules() => HiddenDesktop.Run(async () =>
    {
        using var hold = new ManualResetEventSlim();
        _answers = seen =>
        {
            if (seen.Url == "/slow")
            {
                hold.Wait(TimeSpan.FromSeconds(20));
            }

            return new(200, """{"state":"open"}""");
        };
        try
        {
            RequestChainElementViewModel slow = await AddAsync(Own("a", "GET", "/slow"));
            Task running = RunAsync(slow.RunCommand);
            await Eventually.TrueAsync(() => !_server.Seen.IsEmpty);
            Assert.True(slow.IsRunning);
            Assert.False(slow.CanShowRun);
            slow.StopCommand.Execute(null);
            await running.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal((ChainMark.Stopped, false), (slow.Rows[0].Mark, slow.IsRunning));
        }
        finally
        {
            hold.Set();
        }

        _server.Seen.Clear();
        RequestChainElementViewModel card = await AddAsync(Own("a", "GET", "/{{who}}"));
        await RunAsync(card.ToggleTableCommand);
        card.Table = "who\nomar\nsara";
        Assert.Equal("2 runs, one for each line", card.TableText);
        await RunAsync(card.SaveTypedCommand);
        await RunAsync(card.SelectCommand, card.Rows[0]);
        (card.Rules!.Path, card.Rules.Value, card.Rules.Status) = ("state", "paid", "nonsense");
        await RunAsync(card.RunCommand);
        ChainStep step = Stored(card).Steps[0];
        Assert.Equal(("$.state", "paid", ""), (step.Path, step.Value, step.Status));
        Assert.Equal(["/omar", "/sara"], _server.Seen.Select(s => s.Url));
        Assert.Contains("2 of 2 rows failed. Row 1:", card.Notice, StringComparison.Ordinal);
        await RunAsync(card.ToggleTableCommand);
        Assert.Equal(string.Empty, Stored(card).Table);
    });

    [Fact]
    public void OtherPlaces_SeeNothingOfIt()
    {
        CanvasItem item = CanvasItem.Create(Guid.NewGuid(), CanvasItemType.RequestChain, "Pay", CanvasRect.Create(0, 0, 400, 300), StorageMode.Inline, DateTimeOffset.UtcNow,
            textContent: new RequestChainElementCore(new ChainData { Steps = [new ChainStep { Request = new ApiRequestData { Address = "https://private-place.example/pay" } }] }).Save());
        Assert.True(PrivateCards.Has(CanvasItemType.RequestChain));
        Assert.False(ExportRules.Goes(CanvasItemType.RequestChain));
        Assert.DoesNotContain("private-place", DefaultCardPlainTextProvider.Instance.GetPlainText(item), StringComparison.Ordinal);
        Assert.DoesNotContain("private-place", CardView.From(item).Text ?? string.Empty, StringComparison.Ordinal);
    }

    [RunsAlone]
    [Fact]
    public void TheWindowNeverWaits() => HiddenDesktop.Run(async () =>
    {
        string big = "[" + string.Join(',', Enumerable.Range(0, 12_000).Select(i => $$"""{"id":{{i}},"name":"item {{i}}","token":"t{{i}}"}""")) + "]";
        _answers = seen => new(200, seen.Url == "/big" ? big : """{"a":1}""");
        RequestChainElementViewModel card = await AddAsync([Own("big", "GET", "/big"), .. Enumerable.Range(0, 20).Select(i => Own($"s{i}", "GET", $"/s{i}"))]);
        (Window window, _) = await SmallCard.ShowAsync(card);
        await RunAsync(card.RunCommand); // the first time compiles and loads
        await RunAsync(card.SelectCommand, card.Rows[0]);
        await RunAsync(card.CloseCommand);
        await Task.Delay(300);
        TimeSpan run = await UiPause.LongestAsync(() => RunAsync(card.RunCommand));
        TimeSpan open = await UiPause.LongestAsync(async () =>
        {
            await RunAsync(card.SelectCommand, card.Rows[0]);
            await Eventually.TrueAsync(() => !card.IsReading);
            await HiddenDesktop.SettleAsync();
        });
        TimeSpan switching = await UiPause.LongestAsync(async () =>
        {
            foreach (ApiSectionViewModel part in card.Parts)
            {
                part.IsSelected = true;
                await HiddenDesktop.SettleAsync();
            }
        });
        output.WriteLine($"run {run.TotalMilliseconds:0} ms, open a {big.Length:N0} character answer {open.TotalMilliseconds:0} ms, change the part {switching.TotalMilliseconds:0} ms");
        Assert.All([run, open, switching], t => Assert.True(t < UiPause.Allowed, $"{t.TotalMilliseconds:0} ms"));
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        await PictureAsync(await AddAsync(), "empty");
        ChainStep[] steps =
        [
            Own("a", "POST", "/login") with { Name = "Sign in", Keep = [new ChainKeep { Name = "token", Path = "$.data.accessToken" }] },
            Own("b", "POST", "/orders") with { Name = "Create an order" },
            Own("c", "POST", "/pay") with { Name = "Pay it", On = false },
            Own("d", "GET", "/state") with { Name = "Check it" }
        ];
        await PictureAsync(await AddAsync(steps), "filled");

        RequestChainElementViewModel answer = await AddAsync(steps);
        await RunAsync(answer.RunCommand);
        await RunAsync(answer.SelectCommand, answer.Rows[0]);
        await Eventually.TrueAsync(() => !answer.IsReading);
        await PictureAsync(answer, "answer");
        await RunAsync(answer.CloseCommand);
        await PictureAsync(answer, "done");
        await RunAsync(answer.SelectCommand, answer.Rows[0]);
        answer.Parts[2].IsSelected = true;
        answer.UpdateBoundsFromResize(0, 0, 440, 540, DateTimeOffset.UtcNow);
        await PictureAsync(answer, "request");
        answer.Parts[3].IsSelected = true;
        await PictureAsync(answer, "rules");
        answer.Parts[1].IsSelected = true;
        await PictureAsync(answer, "sent");
        await RunAsync(answer.CloseCommand);
        await RunAsync(answer.ToggleTableCommand);
        await PictureAsync(answer, "table");

        _answers = seen => seen.Url == "/orders" ? new(422, """{"error":"The basket is empty","code":17}""") : new(200, """{"data":{"accessToken":"x-12345678"}}""");
        RequestChainElementViewModel failed = await AddAsync(steps);
        await RunAsync(failed.RunCommand);
        await Eventually.TrueAsync(() => !failed.IsReading);
        await PictureAsync(failed, "failed");

        using var hold = new ManualResetEventSlim();
        _answers = seen =>
        {
            if (seen.Url == "/orders")
            {
                hold.Wait(TimeSpan.FromSeconds(20));
            }

            return new(200, """{"data":{"accessToken":"x-12345678"}}""");
        };
        RequestChainElementViewModel running = await AddAsync(steps);
        Task work = RunAsync(running.RunCommand);
        await Eventually.TrueAsync(() => running.Rows[1].Mark == ChainMark.Running);
        await PictureAsync(running, "running");
        running.StopCommand.Execute(null);
        await work;
        hold.Set();

        _answers = _ => new(200, """{"data":{"accessToken":"x-12345678"},"المدينة":"الرياض"}""");
        RequestChainElementViewModel arabic = await AddAsync([steps[0] with { Name = "تسجيل الدخول" }, steps[1] with { Name = "إنشاء الطلب" }, steps[2] with { Name = "الدفع" }, steps[3] with { Name = "التحقق من الطلب" }]);
        arabic.Title = "طلب كامل";
        arabic.Direction = FlowDirection.RightToLeft;
        await RunAsync(arabic.RunCommand);
        await RunAsync(arabic.SelectCommand, arabic.Rows[0]);
        await Eventually.TrueAsync(() => !arabic.IsReading);
        await PictureAsync(arabic, "arabic");

        async Task PictureAsync(RequestChainElementViewModel shown, string name)
        {
            (Window window, _) = await SmallCard.ShowAsync(shown, theme);
            (window.Width, window.Height) = (shown.Width + 60, shown.Height + 80);
            window.Background = (Brush)window.FindResource("CanvasBackgroundBrush");
            await HiddenDesktop.SettleAsync();
            CardPictures.Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), $"{name}-{theme}", 1.5);
            window.Close();
        }
    });

    private ChainStep Own(string id, string method, string path) => new() { Id = id, Request = new ApiRequestData { Method = method, Address = _server.Url + path } };

    private async Task<RequestChainElementViewModel> AddAsync(params ChainStep[] steps) =>
        (RequestChainElementViewModel)await AddItemAsync(CanvasItemType.RequestChain, "Request Chain", new RequestChainElementCore(new ChainData { Steps = steps }).Save(), 0);

    private async Task<CanvasItemViewModel> AddItemAsync(CanvasItemType type, string title, string text, double x)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, type, title, CanvasRect.Create(x, 0, 420, 380), StorageMode.Inline, _h.Clock.UtcNow, text);
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return _h.Board.Items.Single(i => i.Id == item.Id);
    }

    private static ChainData Stored(RequestChainElementViewModel card) => RequestChainElementCore.Load(card.Model.TextContent).Data;

    private static ICommand Action(RequestChainElementViewModel card, int row, string id) => card.Rows[row].Actions.Single(a => a.Id == "chain.step." + id).Command!;

    private static async Task RunAsync(ICommand command, object? parameter = null)
    {
        if (command is AsyncRelayCommand run)
        {
            await run.ExecuteAsync(parameter);
        }
        else
        {
            command.Execute(parameter);
        }
    }

    private sealed record HttpListenerResponseAnswer(int Status, string Body);
}
