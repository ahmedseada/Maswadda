using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.PadChat;
using Maswadda.App.ViewModels;
using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai;
using Maswadda.Application.Elements;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Elements;
using Maswadda.Tests.TestDoubles;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Presentation;

/// <summary>M11 in the app: the gear beside a chat's model and its panel. No model is loaded or converted here.</summary>
[Collection(PauseTests.Name)]
public sealed class ChatModelSettingsTests(ITestOutputHelper output)
{
    private const string Model = @"D:\models\Qwen3-8B-Q4_K_M.gguf";

    private readonly InMemorySettingsService _settings = new();
    private readonly FakePort _port = new();

    private ChatModelSettings Saved => ChatModelChoices.Of(_settings.Current, Model);

    private ChatModelSettingsViewModel Panel(bool isAgent = false, Func<string?>? folder = null) =>
        new(_port, _settings, () => new ChatModelTarget(null, isAgent), new Leases(), folder ?? (() => null));

    [Fact]
    public async Task ItShowsTheFormats_WhatIsUsed_AndWhenItWasRead()
    {
        ChatModelSettingsViewModel panel = Panel();
        await panel.OpenAsync();

        Assert.Equal(["As stored (Q4_K)", "Q8_0", "Q4_K", "Q3_K", "Q2_K"], panel.Formats.Select(f => f.Title));
        Assert.Equal(["Partly on the GPU", "Won't fit", "Fits", "On the processor", "Not known"], panel.Formats.Select(f => f.FitText));
        Assert.StartsWith("In use", panel.Formats[0].Note, StringComparison.Ordinal);
        Assert.Contains("gains nothing", panel.Formats[1].Note, StringComparison.Ordinal);
        Assert.Contains("measures the model", panel.Formats[3].Note, StringComparison.Ordinal);
        Assert.Equal("4.7 GB", panel.Formats[0].Size);
        Assert.Contains("7 GB free on Test GPU", panel.ReadNote, StringComparison.Ordinal);
        Assert.Contains("Qwen3-1.7B", panel.ReadNote, StringComparison.Ordinal);
        Assert.Same(panel.Formats[0], panel.Chosen);
        Assert.False(panel.CanUse); // nothing differs
        Assert.Equal(["Idrak chooses", "All on the GPU", "Split with the processor", "All on the GPU, the rest read from main memory"], panel.PlacementChoices.Select(p => p.Label));
        await panel.CloseAsync();
        Assert.Null(_settings.Current.ChatModelChoices); // looking changes nothing
        Assert.Empty(_port.Used);
    }

    [Fact]
    public async Task ChoosingLoadsNothing_UseLoads_ShowsHowFar_AndSaves()
    {
        ChatModelSettingsViewModel panel = Panel();
        await panel.OpenAsync();
        panel.Chosen = panel.Formats[2];
        panel.Placement = panel.PlacementChoices[2];
        panel.Context.Text = "8192";
        Assert.Empty(_port.Used);
        Assert.True(Saved.IsDefault);
        await AskPadsPanelTests.UntilAsync(() => _port.Read[^1] == (8192, "split")); // the fit follows
        Assert.Equal("q4_k", panel.Chosen.Format.Weights);

        _port.Wait = new TaskCompletionSource();
        Task using_ = ((AsyncRelayCommand)panel.UseCommand).ExecuteAsync();
        await AskPadsPanelTests.UntilAsync(() => _port.Used.Count == 1);
        Assert.True(panel.IsBusy);
        Assert.False(panel.UseCommand.CanExecute(null));
        _port.Progress!.Report(0.5);
        await AskPadsPanelTests.UntilAsync(() => panel.Percent == 50);
        _port.Save = load => _settings.SaveAsync(ChatModelChoices.With(_settings.Current, Model, Saved with { Load = load }));
        _port.Wait.SetResult();
        await using_;

        Assert.Equal(new ChatLoadSettings("q4_k", 8192, "split"), _port.Used[0]);
        Assert.Contains("loaded and in use", panel.Status, StringComparison.Ordinal);
        Assert.False(panel.IsProblem);
        Assert.True(panel.Formats[2].IsUsed);
        Assert.False(panel.CanUse);
    }

    [Fact]
    public async Task CancelAndFailure_AreSaid_AndTheChoiceStays()
    {
        ChatModelSettingsViewModel panel = Panel();
        await panel.OpenAsync();
        panel.Chosen = panel.Formats[2];
        _port.Wait = new TaskCompletionSource();
        Task using_ = ((AsyncRelayCommand)panel.UseCommand).ExecuteAsync();
        await AskPadsPanelTests.UntilAsync(() => _port.Used.Count == 1);
        panel.CancelCommand.Execute(null);
        await using_;
        Assert.False(panel.IsBusy);
        Assert.False(panel.IsProblem);

        _port.Wait = null;
        _port.Answer = AiResult<string>.Fail("Out of memory, says Idrak.");
        await ((AsyncRelayCommand)panel.UseCommand).ExecuteAsync();
        Assert.Equal(("Out of memory, says Idrak.", true), (panel.Status, panel.IsProblem));
        Assert.True(Saved.IsDefault);
        Assert.True(panel.CanUse); // it can be tried again
    }

    [Fact]
    public async Task AWrongNumber_IsRefusedWithWords_ARightOneIsSaved_ForTheChatOrTheAgent()
    {
        ChatModelSettingsViewModel panel = Panel();
        await panel.OpenAsync();
        ChatNumberField temperature = panel.Answers[0], topP = panel.Answers[1];
        Assert.Equal("0.35", temperature.Usual);
        temperature.Text = "0,8";
        topP.Text = "2";
        Assert.Contains("at most 1", topP.Error, StringComparison.Ordinal);
        await panel.SaveAnswersAsync();
        Assert.True(Saved.IsDefault);
        topP.Text = "";
        await panel.CloseAsync();
        Assert.Equal(new ChatAnswerSettings { Temperature = 0.8f }, Saved.Answers);

        ChatModelSettingsViewModel agent = Panel(isAgent: true);
        await agent.OpenAsync();
        Assert.True(agent.IsAgent);
        Assert.Equal((string.Empty, "0"), (agent.Answers[0].Text, agent.Answers[0].Usual)); // the chat's number is not the agent's
        agent.Answers[5].Text = "7";
        await agent.CloseAsync();
        Assert.Equal((0.8f, 7), (Saved.Answers.Temperature, Saved.AgentAnswers.Seed));

        panel.Context.Text = "100";
        Assert.Contains("512", panel.Context.Error, StringComparison.Ordinal);
        Assert.False(panel.CanUse);
    }

    [Fact]
    public async Task BothPlaces_ShowTheSame_AndBackToDefaultsLeavesNothing()
    {
        await _settings.SaveAsync(ChatModelChoices.With(_settings.Current, Model, new() { Load = new("q4_k", 8192, "split"), Answers = new() { Seed = 3 }, AgentAnswers = new() { TopK = 5 } }));
        ChatModelSettingsViewModel card = Panel(), pad = Panel();
        await card.OpenAsync();
        await pad.OpenAsync();
        foreach (ChatModelSettingsViewModel panel in new[] { card, pad })
        {
            Assert.Equal(("q4_k", "8192", "split", "3"), (panel.Chosen!.Format.Weights, panel.Context.Text, panel.Placement.Name, panel.Answers[5].Text));
            Assert.False(panel.CanUse);
        }

        await ((AsyncRelayCommand)card.DefaultsCommand).ExecuteAsync();
        Assert.Equal((null, "", null, ""), (card.Chosen!.Format.Weights, card.Context.Text, card.Placement.Name, card.Answers[5].Text));
        Assert.Contains("next message", card.Status, StringComparison.Ordinal);
        Assert.Equal(new ChatModelSettings { AgentAnswers = new() { TopK = 5 } }, Saved); // the agent's own go in its own mode
        await pad.OpenAsync();
        Assert.Null(pad.Chosen!.Format.Weights);
        Assert.Empty(_port.Used);
    }

    [Fact]
    public async Task ACopy_NeedsAFormatAndAName_AndSaysWhereItIs()
    {
        ChatModelSettingsViewModel panel = Panel(folder: () => @"E:\copies");
        await panel.OpenAsync();
        Assert.False(panel.CanSaveCopy);
        Assert.Contains("Choose a format", panel.CopyNote, StringComparison.Ordinal);
        panel.Chosen = panel.Formats[3];
        Assert.Equal("Qwen3-8B-Q4_K_M-Q3_K", panel.CopyName);
        Assert.Contains("3.5 GB", panel.CopyNote, StringComparison.Ordinal);
        Assert.Contains("cannot be stopped", panel.CopyNote, StringComparison.Ordinal);
        Assert.Contains("2 files, 1.5 GB", panel.KeptNote, StringComparison.Ordinal);
        panel.PickFolderCommand.Execute(null);
        panel.CopyName = "mine";
        await ((AsyncRelayCommand)panel.SaveCopyCommand).ExecuteAsync();
        Assert.Equal(new ModelCopyRequest(Model, "q3_k", "mine", @"E:\copies", Gb(3.5)), _port.Copied);
        Assert.Contains("list of models", panel.Status, StringComparison.Ordinal);

        _port.CanSaveCopy = false;
        ChatModelSettingsViewModel other = Panel();
        await other.OpenAsync();
        other.Chosen = other.Formats[3];
        Assert.False(other.CanSaveCopy);
        Assert.Contains("only of GGUF models", other.CopyNote, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AModelThatCannotBeRead_SaysWhy()
    {
        _port.ReadFailure = "No model is installed.";
        ChatModelSettingsViewModel panel = Panel();
        await panel.OpenAsync();
        Assert.Equal(("No model is installed.", true, false), (panel.Status, panel.IsProblem, panel.HasFit));
        Assert.False(panel.UseCommand.CanExecute(null));
    }

    // ---------------------------------------------------------------- the windows

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void TheGear_OpensThePanelOnACard_AndEscapeClosesIt(string theme) => OnCard(theme, async (chat, host, gear, popup) =>
    {
        _port.Hold = new TaskCompletionSource();

        // The first popup of a thread costs Windows and WPF over 100 ms, also an empty one. The app has shown others by then.
        var first = new Popup { AllowsTransparency = true, Child = new Border { Width = 30, Height = 30 }, PlacementTarget = gear, IsOpen = true };
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        first.IsOpen = false;
        TimeSpan opening = await UiPause.LongestAsync(async () =>
        {
            Click(gear);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        });
        Assert.True(popup.IsOpen);
        var body = (FrameworkElement)popup.Child;
        await Task.Delay(250);
        body.UpdateLayout();
        CardPictures.Save(Drawn(body), $"M11 reading {theme}", 1.5);
        Assert.True(chat.ModelSettings!.ShowsSkeleton);
        _port.Hold.SetResult();
        await AskPadsPanelTests.UntilAsync(() => chat.ModelSettings.HasFit);
        TimeSpan choosing = await UiPause.LongestAsync(async () =>
        {
            chat.ModelSettings.Chosen = chat.ModelSettings.Formats[2];
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        });
        body.UpdateLayout();
        CardPictures.Save(Drawn(body), $"M11 formats {theme}", 1.5);
        foreach (Expander part in new[] { "Copy", "HowItAnswers" }.Select(n => (Expander)((FrameworkElement)popup.Parent).FindName(n)))
        {
            part.IsExpanded = true;
        }

        chat.ModelSettings.Answers[1].Text = "3";
        _port.Wait = new TaskCompletionSource();
        TimeSpan using_ = await UiPause.LongestAsync(async () =>
        {
            chat.ModelSettings.UseCommand.Execute(null);
            await AskPadsPanelTests.UntilAsync(() => _port.Used.Count == 1);
            _port.Progress!.Report(0.4);
            await Task.Delay(50);
        });
        body.MaxHeight = 1200;
        body.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        CardPictures.Save(Drawn(body), $"M11 all {theme}", 1.5);
        CardPictures.Save(host, $"M11 card {theme}", 1.5);
        _port.Wait.SetResult();
        output.WriteLine($"{theme}: opening {opening.TotalMilliseconds:0} ms, choosing {choosing.TotalMilliseconds:0} ms, pressing Use {using_.TotalMilliseconds:0} ms");
        Assert.All(new[] { opening, choosing, using_ }, p => Assert.True(p < UiPause.Allowed, $"{p}"));

        body.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(body)!, 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
        Assert.False(popup.IsOpen);
        Assert.True(gear.IsKeyboardFocused);
    });

    [Fact]
    public void InAnArabicCard_AndInAgentMode_ItSaysWhatToKnow() => OnCard("Light", async (chat, host, gear, popup) =>
    {
        ((FrameworkElement)host.Child).FlowDirection = FlowDirection.RightToLeft;
        chat.ToggleAgentCommand.Execute(null);
        Click(gear);
        await AskPadsPanelTests.UntilAsync(() => chat.ModelSettings!.HasFit);
        Assert.True(chat.ModelSettings!.IsAgent);
        ((Expander)((FrameworkElement)popup.Parent).FindName("HowItAnswers")).IsExpanded = true;
        var body = (FrameworkElement)popup.Child;
        body.MaxHeight = 1200;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        body.UpdateLayout();
        Assert.Contains(All<TextBlock>(body), t => t.IsVisible && t.Text.Contains("use the tools worse", StringComparison.Ordinal));
        Assert.All(All<TextBox>(body).Where(t => t.IsVisible), t => Assert.False(string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(t))));
        Assert.All(All<ListBoxItem>(body), i => Assert.False(string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(i))));
        CardPictures.Save(Drawn(body), "M11 agent Arabic", 1.5);
        CardPictures.Save(host, "M11 card Arabic", 1.5);
    });

    [Fact]
    public async Task AGuest_HasNoGear_AndTheChatWithThePadHasOne()
    {
        await using PadWorkspaceHarness h = await StartAsync();
        var chat = (ChatElementViewModel)h.Board.Items.Single(i => i.ItemType == CanvasItemType.Chat);
        Assert.NotNull(chat.ModelSettings);
        typeof(BoardViewModel).GetMethod("ShowAsGuest", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(h.Board, [(Func<ActionDescriptor, bool>)(_ => true)]);
        Assert.Null(chat.ModelSettings);

        using var pad = new PadChatViewModel(new NoChat(), h.Board, _settings, new Sharing.SharedPadViewTests.DispatcherBus(), new RecordingNotificationCenter(), modelSettings: _port);
        await pad.ModelSettings!.OpenAsync();
        Assert.Equal("Qwen3-8B-Q4_K_M", pad.ModelSettings.ModelName);
        Assert.False(_port.Target!.IsAgent);
    }

    private Task<PadWorkspaceHarness> StartAsync() => ChatPadAsync(h => new DictionaryServiceProvider(h.Services)
        .Add<IDateTimeProvider>(h.Clock).Add<ISettingsService>(_settings).Add<IChatModelSettingsPort>(_port).Add<IModelLeaseManagerPort>(new Leases())
        .Add(new ChatModelListing(new ChatModelChoiceTests.Installed(ChatModelChoiceTests.Small) { Fits = new() }))
        .Add(new ChatCardAnswers(new NoChat(), h.Items, h.Clock, new Sharing.SharedPadViewTests.DispatcherBus(), new RecordingNotificationCenter())));

    private static async Task<PadWorkspaceHarness> ChatPadAsync(Func<PadWorkspaceHarness, IServiceProvider> services)
    {
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(appServices: services);
        Board pad = await h.CreatePadAsync("Pad");
        await h.Items.SaveAsync(CanvasItem.Create(pad.Id, CanvasItemType.Chat, "Chat", CanvasRect.Create(0, 0, 420, 520), StorageMode.Inline, h.Clock.UtcNow, textContent: new ChatElementCore().Save()));
        await h.Main.InitializeAsync();
        await h.Main.OpenPadAsync(pad.Id);
        return h;
    }

    private void OnCard(string theme, Func<ChatElementViewModel, Border, Button, Popup, Task> test) => ElementScreen.OnHiddenDesktop(async () =>
    {
        await using PadWorkspaceHarness h = await StartAsync();
        var chat = (ChatElementViewModel)h.Board.Items.Single(i => i.ItemType == CanvasItemType.Chat);
        Border host = ElementScreen.Host(new ContentControl { Content = chat, Focusable = false });
        host.Resources = ElementScreen.LoadResources(theme);
        host.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        host.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextPrimaryBrush");
        using var window = new HwndSource(new HwndSourceParameters("settings") { WindowStyle = unchecked((int)0x90000000), Width = 420, Height = 520 }) { RootVisual = host };
        await ElementScreen.ShowAsync(host, new Size(420, 520));
        var control = Assert.Single(All<App.Controls.Ai.ChatModelSettings>(host));
        await test(chat, host, (Button)control.FindName("Gear"), (Popup)control.FindName("Panel"));
    });

    // With the popup around it: it turns an Arabic card's panel the right way.
    private static FrameworkElement Drawn(FrameworkElement body) => (FrameworkElement)PresentationSource.FromVisual(body)!.RootVisual;

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static IEnumerable<T> All<T>(DependencyObject root)
        where T : DependencyObject =>
        Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root)).Select(i => VisualTreeHelper.GetChild(root, i)).SelectMany(c => All<T>(c).Concat(c is T found ? [found] : []));

    private static long Gb(double gb) => (long)(gb * (1L << 30));

    private sealed class FakePort : IChatModelSettingsPort
    {
        public List<(int? Context, string? Placement)> Read { get; } = [];

        public List<ChatLoadSettings> Used { get; } = [];

        public ModelCopyRequest? Copied { get; private set; }

        public ChatModelTarget? Target { get; private set; }

        public string? ReadFailure { get; set; }

        public bool CanSaveCopy { get; set; } = true;

        public TaskCompletionSource? Hold { get; set; }

        public TaskCompletionSource? Wait { get; set; }

        public IProgress<double>? Progress { get; private set; }

        public Func<ChatLoadSettings, Task>? Save { get; set; }

        public AiResult<string> Answer { get; set; } = AiResult<string>.Ok("28 of 28 layers on the device");

        public IReadOnlyList<string> Placements => ["device", "split", "stream"];

        public ChatAnswerSettings Defaults(bool isAgent, bool think) => isAgent
            ? new() { Temperature = 0, TopP = 1, TopK = 1, RepeatPenalty = 1, LongestAnswer = 1024 } : new() { Temperature = 0.35f, TopP = 0.92f, TopK = 25, RepeatPenalty = 1.1f };

        public async Task<AiResult<ChatModelFit>> ReadAsync(ChatModelTarget target, int? context, string? placement, CancellationToken ct = default)
        {
            Read.Add((context, placement));
            Target = target;
            await (Hold?.Task ?? Task.CompletedTask).WaitAsync(ct);
            return ReadFailure is { } why ? AiResult<ChatModelFit>.Fail(why) : AiResult<ChatModelFit>.Ok(new(
                Model, "Qwen3-8B-Q4_K_M",
                [
                    new(null, "As stored (Q4_K)", Gb(4.7), WeightFit.Partly, "30 of 36 layers on the GPU"),
                    new("q8_0", "Q8_0", Gb(8.1), WeightFit.DoesNotFit, "does not fit", GainsNothing: true),
                    new("q4_k", "Q4_K", Gb(4.4), WeightFit.Fits, "all layers"),
                    new("q3_k", "Q3_K", Gb(3.5), WeightFit.OnProcessor, "no layer", IsMixed: true),
                    new("q2_k", "Q2_K", 0, WeightFit.Unknown, "not planned", IsMixed: true)
                ],
                4096, 40960, "Test GPU", true, Gb(7), ["Qwen3-1.7B"], CanSaveCopy, new(@"C:\cache\converted", 2, Gb(1.5)), DateTimeOffset.Now));
        }

        public async Task<AiResult<string>> UseAsync(ChatModelTarget target, string modelPath, ChatLoadSettings load, IProgress<double>? progress = null, CancellationToken ct = default)
        {
            Progress = progress;
            Used.Add(load);
            try
            {
                await (Wait?.Task ?? Task.CompletedTask).WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                return AiResult<string>.Fail("Cancelled.");
            }

            await (Save?.Invoke(load) ?? Task.CompletedTask);
            return Answer;
        }

        public Task<AiResult<string>> SaveCopyAsync(ModelCopyRequest request, CancellationToken ct = default)
        {
            Copied = request;
            return Task.FromResult(AiResult<string>.Ok(@"E:\copies\mine.gguf"));
        }
    }

    private sealed class Leases : IModelLeaseManagerPort
    {
        public IReadOnlyList<LoadedModelLeaseInfo> GetLoadedModels() => [];

        public Task<int> UnloadIdleModelsAsync(CancellationToken ct = default) => Task.FromResult(0);

        public Task UnloadAllModelsAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task UnloadOtherTextModelsAsync(string? modelPath, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class NoChat : IChatCardPort, IPadChatPort
    {
        public Task<AiResult<ChatCardReply>> ReplyAsync(ChatCardRequest request, IProgress<string>? preview = null, CancellationToken ct = default) =>
            Task.FromResult(AiResult<ChatCardReply>.Fail("no model"));

        public Task<AiResult<PadChatReply>> ReplyAsync(PadChatRequest request, IProgress<string>? preview = null, CancellationToken ct = default) =>
            Task.FromResult(AiResult<PadChatReply>.Fail("no model"));
    }
}
