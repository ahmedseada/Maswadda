using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Services;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.LoadTests;
using Maswadda.Application.Sharing;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Application.Launcher;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.LoadTests;

/// <summary>The Load Test card: it runs only on a click, asks about every other computer each time, ends with its pad and keeps numbers only.</summary>
[Collection(PauseTests.Name)]
public sealed class LoadTestCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private readonly string _folder = Directory.CreateTempSubdirectory("MaswaddaLoadCard_").FullName;
    private readonly Answers _dialogs = new();
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;
    private Board _other = null!;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: _dialogs, withAppServices: true, tools: new ElementTools(dialogs: _dialogs));
        _pad = await _h.CreatePadAsync("Pad");
        _other = await _h.CreatePadAsync("Other");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync()
    {
        await _h.DisposeAsync();
        await Eventually.TrueAsync(() => LoadRunTests.IsGone(_folder)); // a stopped program leaves its folder a moment later
    }

    [Fact]
    public void ATypedAddress_RunsOnTheClickOnly_AndOnlyNumbersAreKept() => HiddenDesktop.Run(async () =>
    {
        using var site = new LoadSite((_, _, _) => Task.FromResult(LoadSite.Say("200 OK", "planted-answer", "X-Planted: planted-header\r\n")));
        var card = (LoadTestElementViewModel)(await _h.Board.CreateRegisteredElementAsync(CanvasItemType.LoadTest, new Point(100, 100), new NewCardTests.NoAnswers()))!;
        Assert.False(card.CanShowRun || card.HasNumbers);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        Button run = SmallCard.In<Button>(chrome).Single(b => b.Command == card.RunCommand);
        await HiddenDesktop.TypeAsync(window, $"localhost:{site.Port}/x?token=typed");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await Task.Delay(300);
        Assert.Equal(0, site.Requests);
        Assert.Equal(Visibility.Visible, run.Visibility);

        await RunAsync(card);
        Assert.Empty(_dialogs.Asked);
        Assert.Equal(100, site.Requests);
        Assert.Equal("All 100 were good.", card.Verdict);
        Assert.Equal(["Typical", "95 %", "Slowest", "Each second"], card.Stats.Select(s => s.Label));
        string stored = (await _h.Items.GetByIdAsync(card.Id))!.TextContent!;
        Assert.DoesNotContain("planted", stored, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(100, LoadTestElementCore.Load(stored).Data.Load!.Numbers.Count);

        // Numbers of one address never stand below another.
        card.Address += "2";
        Assert.False(card.HasNumbers);
        window.Close();
    });

    [Fact]
    public async Task AnotherComputer_IsAskedAboutEachTime_WithItsHostAndTheNumber()
    {
        using var site = new LoadSite();
        await SetVariableAsync("pin", "hunter2-planted", isSecret: true);
        LoadTestElementViewModel card = await AddAsync(new LoadTestElementData { Target = new LoadTargetData { Address = "https://shop.example.invalid/{{pin}}" }, Requests = 500, AtOnce = 25 });
        for (int i = 1; i <= 2; i++)
        {
            await RunAsync(card);
            Assert.Equal(i, _dialogs.Asked.Count);
            Assert.False(card.HasNumbers || card.IsRunning);
        }

        (string title, string message) = _dialogs.Asked[0];
        Assert.Equal("Send up to 500 requests to shop.example.invalid?", title);
        Assert.Contains("https://shop.example.invalid: up to 500 GET requests, 25 at once", message, StringComparison.Ordinal);
        Assert.Contains("{{pin}}", message, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", title + message, StringComparison.Ordinal);

        // A yes counts for one test. The name leads nowhere, so nothing goes out.
        _dialogs.Accept = true;
        await RunAsync(card);
        Assert.Equal(3, _dialogs.Asked.Count);
        Assert.Equal(500, Data(card).Load!.Numbers.Failed);
        _dialogs.Accept = false;
        await RunAsync(card);
        Assert.Equal(4, _dialogs.Asked.Count);

        foreach (string wrong in new[] { "file:///c:/x", "ftp://localhost/", "http://", "{{nobody}}/x" })
        {
            LoadTestElementViewModel other = await AddAsync(new LoadTestElementData { Target = new LoadTargetData { Address = wrong } });
            await RunAsync(other);
            Assert.True(other.HasNotice, wrong);
            Assert.False(other.HasNumbers);
        }

        Assert.Equal(4, _dialogs.Asked.Count);
        Assert.Equal(0, site.Requests);
    }

    [Fact]
    public async Task Variables_Work_AndASecretIsNowhereToRead()
    {
        using var site = new LoadSite();
        await SetVariableAsync("base", $"http://localhost:{site.Port}");
        await SetVariableAsync("pin", "hunter2-planted", isSecret: true);
        LoadTestElementViewModel card = await AddAsync(new LoadTestElementData { Target = new LoadTargetData { Address = "{{base}}/a?key={{pin}}" }, Requests = 5, AtOnce = 1 });
        await RunAsync(card);
        Assert.Empty(_dialogs.Asked);
        Assert.Equal(5, site.Heads.Count(h => h.StartsWith("GET /a?key=hunter2-planted ", StringComparison.Ordinal)));
        Assert.DoesNotContain("hunter2", card.Model.TextContent + card.Verdict + card.Address + card.TargetName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRequestOfAnApiRequestCard_IsMeasured_AndADeleteAsks()
    {
        using var site = new LoadSite();
        CanvasItemViewModel api = await AddAsync(CanvasItemType.ApiRequest, "Orders", new ApiRequestElementCore(new ApiRequestData
        {
            Method = "POST", Address = $"localhost:{site.Port}/orders", BodyKind = ApiBodyKind.Json, Body = "{\"a\":1}", Headers = [new ApiRow { Name = "X-Kind", Value = "test", On = true }]
        }).Save());
        LoadTestElementViewModel card = await AddAsync(new LoadTestElementData { Requests = 10, AtOnce = 2 });
        _dialogs.Pick = "Orders";
        await CommandAsync(card.ChooseCardCommand);
        Assert.Equal("Orders", card.TargetName);
        await RunAsync(card);
        Assert.Empty(_dialogs.Asked);
        Assert.Equal(10, site.Heads.Count(h => h.StartsWith("POST /orders", StringComparison.Ordinal) && h.Contains("X-Kind: test", StringComparison.Ordinal)));

        CanvasItemViewModel delete = await AddAsync(CanvasItemType.ApiRequest, "Remove", new ApiRequestElementCore(new ApiRequestData { Method = "DELETE", Address = $"localhost:{site.Port}/orders" }).Save());
        _dialogs.Pick = "Remove";
        await CommandAsync(card.ChooseCardCommand);
        await RunAsync(card);
        Assert.Contains("DELETE removes something", Assert.Single(_dialogs.Asked).Message, StringComparison.Ordinal);
        Assert.Equal(10, site.Requests);

        _h.Board.SelectByIds([delete.Id]);
        await CommandAsync(_h.Board.DeleteSelectedCommand);
        await RunAsync(card);
        Assert.Contains("not on this pad", card.Notice, StringComparison.Ordinal);
        Assert.NotNull(api);
    }

    [Fact]
    public async Task OnlyACommandThatWasAllowed_IsMeasured()
    {
        string proof = Path.Combine(_folder, "ran.txt");
        var core = new CommandElementCore(new CommandElementData { Command = "echo x>> ran.txt", Folder = _folder });
        CanvasItemViewModel command = await AddAsync(CanvasItemType.Command, "Build", core.Save());
        LoadTestElementViewModel card = await AddAsync(new LoadTestElementData { Target = new LoadTargetData { Card = command.Id }, Requests = 5, AtOnce = 1 });
        await RunAsync(card);
        Assert.Contains("did not write this command", card.Notice, StringComparison.Ordinal);
        Assert.False(File.Exists(proof));

        await _h.Services.GetRequiredService<CommandApprovals>().AddAsync(core.Mark);
        await RunAsync(card);
        Assert.Null(card.Notice);
        Assert.Equal(5, File.ReadAllLines(proof).Length);
        Assert.Contains("runs", card.LimitsText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stop_AndLeavingThePad_EndEveryRequest()
    {
        using var site = new LoadSite(async (_, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return string.Empty;
        });
        LoadTestElementViewModel card = await AddAsync(new LoadTestElementData { Target = new LoadTargetData { Address = site.Address }, Requests = 10_000, AtOnce = 50, Seconds = 300 });
        Task running = RunAsync(card);
        await Eventually.TrueAsync(() => site.Open == 50);
        Assert.True(card.IsRunning && card.StopCommand.CanExecute(null));
        Assert.False(card.RunCommand.CanExecute(null));
        string before = card.Address;
        card.Address = "localhost:1";
        Assert.Equal(before, card.Address); // not while it runs
        card.StopCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Stopped before anything was measured.", card.Notice);
        await Eventually.TrueAsync(() => site.Open == 0);

        running = RunAsync(card);
        await Eventually.TrueAsync(() => site.Open == 50);
        await _h.Main.ShowPadAsync(_other.Id);
        Assert.DoesNotContain(card, _h.Board.Items);
        await running.WaitAsync(TimeSpan.FromSeconds(10));
        await Eventually.TrueAsync(() => site.Open == 0);
        int sent = site.Requests;
        await Task.Delay(300);
        Assert.Equal(sent, site.Requests);
        Assert.Null(LoadTestElementCore.Load((await _h.Items.GetByIdAsync(card.Id))!.TextContent).Data.Load);
    }

    [Fact]
    public async Task ABenchmark_IsComparedWithTheLastRun_AndWithAnotherAddress()
    {
        int wait = 4;
        using var site = new LoadSite((_, _, ct) => AfterAsync(Volatile.Read(ref wait), ct));
        using var slow = new LoadSite((_, _, ct) => AfterAsync(60, ct));
        LoadTestElementViewModel card = await AddAsync(new LoadTestElementData { Mode = LoadMode.Benchmark, Target = new LoadTargetData { Address = site.Address }, Requests = 10, AtOnce = 1 });
        await RunAsync(card);
        Assert.Contains("compared with this one", card.Verdict, StringComparison.Ordinal);
        Volatile.Write(ref wait, 60);
        await RunAsync(card);
        Assert.StartsWith("Slower: ", card.Verdict, StringComparison.Ordinal);
        Assert.Equal(["This run", "Before"], card.Table.Select(r => r.Name));

        Volatile.Write(ref wait, 4);
        _dialogs.Pick = "Another address…";
        _dialogs.Typed = slow.Address;
        await CommandAsync(card.CompareCommand);
        Assert.True(card.HasOther);
        await RunAsync(card);
        Assert.Matches("is slower: [0-9]+ % more time than", card.Verdict);
        Assert.Equal([site.Address, slow.Address], card.Table.Select(r => r.Name));

        static async Task<string> AfterAsync(int milliseconds, CancellationToken ct)
        {
            await Task.Delay(milliseconds, ct);
            return LoadSite.Ok();
        }
    }

    [Fact]
    public async Task OnlyItsOwnUser_SeesAndRunsIt()
    {
        using var site = new LoadSite();
        LoadTestElementViewModel card = await AddAsync(new LoadTestElementData { Target = new LoadTargetData { Address = site.Address + "planted" } });
        Assert.True(PrivateCards.Has(CanvasItemType.LoadTest));
        Assert.Null(card.AiContextText);
        Assert.DoesNotContain("planted", JsonSerializer.Serialize(SharedCards.From(card.Model, new HashSet<Guid> { card.Id }, null)), StringComparison.Ordinal);
        Assert.DoesNotContain("planted", DefaultCardPlainTextProvider.Instance.GetPlainText(card.Model), StringComparison.Ordinal);
        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(_h.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        await RunAsync(card);
        Assert.False(card.CanShowRun);
        Assert.Equal(0, site.Requests);
    }

    [Fact]
    public void TheWindowGoesOn_WhileItMeasures() => HiddenDesktop.Run(async () =>
    {
        using var site = new LoadSite();
        LoadTestElementViewModel card = await AddAsync(new LoadTestElementData { Target = new LoadTargetData { Address = site.Address }, Requests = 10_000, AtOnce = 50 });
        (Window window, _) = await SmallCard.ShowAsync(card);
        int drawn = 0;
        card.PropertyChanged += (_, e) => drawn += e.PropertyName == nameof(card.ProgressText) ? 1 : 0;
        TimeSpan pause = await UiPause.LongestAsync(() => RunAsync(card));
        output.WriteLine($"10,000 requests, 50 at once: longest pause {pause.TotalMilliseconds:F0} ms, {card.Verdict} {string.Join(", ", card.Stats.Select(s => $"{s.Label} {s.Value}"))}, drawn {drawn} times");
        Assert.Equal(10_000, Data(card).Load!.Numbers.Count);
        Assert.True(drawn <= (Data(card).Load!.Numbers.Seconds * 4) + 6, $"{drawn}");
        Assert.True(pause < UiPause.Allowed, $"{pause.TotalMilliseconds} ms");
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        using var site = new LoadSite(async (_, _, ct) =>
        {
            await Task.Delay(60_000, ct);
            return LoadSite.Ok();
        });
        LoadTestElementViewModel running = await AddAsync(new LoadTestElementData { Target = new LoadTargetData { Address = site.Address + "health" } });
        Task test = RunAsync(running);
        await Eventually.TrueAsync(() => running.ProgressText.StartsWith("10 of", StringComparison.Ordinal));
        var good = new LoadNumbers(500, 6, 12.4, 31.2, 88, 640, 0.78, [new LoadFailure("Status 500", 4), new LoadFailure("No connection", 2)]);
        LoadTestElementViewModel empty = await AddAsync(new LoadTestElementData());
        LoadTestElementViewModel load = await AddAsync(new LoadTestElementData { Target = new LoadTargetData { Address = "localhost:5000/api/items" }, Requests = 500, Load = Result(good) });
        LoadTestElementViewModel stress = await AddAsync(new LoadTestElementData
        {
            Mode = LoadMode.Stress, Target = new LoadTargetData { Address = "{{base}}/api/items" },
            Stress = Result(good) with { Steps = [Step(1, 4.1, 240), Step(2, 4.3, 460), Step(5, 5.2, 940), Step(10, 8.8, 1130), Step(20, 17.5, 1140)] }
        });
        LoadTestElementViewModel benchmark = await AddAsync(new LoadTestElementData
        {
            Mode = LoadMode.Benchmark, Target = new LoadTargetData { Address = "localhost:5000/v2" },
            Benchmark = Result(good with { Failed = 0, Reasons = [] }) with { Runs = [8, 8.1, 8.2, 8.3, 8.4] }, Before = Result(good with { Failed = 0, Reasons = [] }) with { Runs = [12, 12.1, 12.4, 12.5, 12.6] }
        }, title: "قياس السرعة");
        await SmallCard.DrawAsync("load", theme, empty, running, load, stress, benchmark);
        running.StopCommand.Execute(null);
        await test;

        static LoadResult Result(LoadNumbers numbers) => new(new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeSpan.Zero), "same", LoadEnd.Finished, numbers);
        static LoadStep Step(int atOnce, double typical, double perSecond) => new(atOnce, new LoadNumbers(100, 0, typical, typical * 1.8, typical * 3, perSecond, 1, []));
    });

    private static LoadTestElementData Data(LoadTestElementViewModel card) => LoadTestElementCore.Load(card.Model.TextContent).Data;

    private static Task CommandAsync(ICommand command) => ((AsyncRelayCommand)command).ExecuteAsync(null);

    private static Task RunAsync(LoadTestElementViewModel card) => CommandAsync(card.RunCommand).WaitAsync(TimeSpan.FromSeconds(120));

    private Task SetVariableAsync(string name, string value, bool isSecret = false) =>
        _h.Services.GetRequiredService<PadVariables>().SaveAsync(new PadVariable { BoardId = _pad.Id, Name = name, IsSecret = isSecret }, value);

    private async Task<LoadTestElementViewModel> AddAsync(LoadTestElementData data, string title = "Load Test") =>
        (LoadTestElementViewModel)await AddAsync(CanvasItemType.LoadTest, title, new LoadTestElementCore(data).Save());

    private async Task<CanvasItemViewModel> AddAsync(CanvasItemType type, string title, string text)
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, type, title, CanvasRect.Create(0, 0, 360, 260), StorageMode.Inline, _h.Clock.UtcNow, text, metadata: title[0] > 'z' ? "{\"direction\":\"rtl\"}" : null);
        await _h.Items.SaveAsync(item);
        _h.Board.ApplyChangeToView(CanvasChangeSet.Between("Add", [], [item], [], []));
        return _h.Board.Items.Single(i => i.Id == item.Id);
    }

    /// <summary>Says no until told otherwise, and picks the entry with a given name.</summary>
    private sealed class Answers : IDialogService
    {
        public bool Accept { get; set; }

        public string? Pick { get; set; }

        public string? Typed { get; set; }

        public List<(string Title, string Message)> Asked { get; } = [];

        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm", string cancelLabel = "Cancel", DialogTone tone = DialogTone.Warning)
        {
            Asked.Add((title, message));
            return Task.FromResult(Accept);
        }

        public Task<bool> ConfirmTextChangeAsync(string title, string message, string before, string after, string confirmLabel = "Apply", string cancelLabel = "Discard") => Task.FromResult(false);

        public Task<string?> PromptAsync(string title, string message, string initialValue = "", string placeholder = "", string confirmLabel = "Save", string cancelLabel = "Cancel") => Task.FromResult(Typed);

        public Task AlertAsync(string title, string message, string buttonLabel = "OK", DialogTone tone = DialogTone.Info) => Task.CompletedTask;

        public Task<DialogChoice?> PickAsync(string title, string message, IReadOnlyList<DialogChoice> choices, string confirmLabel = "Choose", string? selectedKey = null, string filterPlaceholder = "Type to filter") =>
            Task.FromResult(choices.FirstOrDefault(c => c.Label == Pick));
    }
}
