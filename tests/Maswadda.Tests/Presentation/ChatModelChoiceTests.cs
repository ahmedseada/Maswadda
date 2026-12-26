using Maswadda.App.ViewModels.Ai;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.Arena;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Ai;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>Choosing an installed model for one use (built for Ask Maswadda, meant for other features too).</summary>
[Trait("Category", "Presentation")]
public sealed class ChatModelChoiceTests
{
    internal static readonly ArenaModelInfo Small = Model("Qwen3-0.6B", 600_000_000, MachineFitVerdict.Fits);
    private static readonly ArenaModelInfo Medium = Model("Qwen3-4B", 4_000_000_000, MachineFitVerdict.Tight);
    private static readonly ArenaModelInfo Huge = Model("Qwen3-32B", 32_000_000_000, MachineFitVerdict.DoesNotFit);

    [Fact]
    public async Task EveryInstalledModel_IsOffered_SmallestFirst_WhateverItsSize()
    {
        var choice = new ChatModelChoiceViewModel(new ChatModelListing(new Installed(Huge, Small, Medium)));

        await choice.RefreshAsync("Qwen3-0.6B");

        Assert.Equal(["From Settings: Qwen3-0.6B", "Qwen3-0.6B", "Qwen3-4B", "Qwen3-32B"], choice.Options.Select(o => o.Label.Split(" · ")[0]));
        Assert.Contains("may not fit", choice.Options[3].Label);
        Assert.Null(choice.SelectedPath);
        Assert.True(choice.HasChoice);

        choice.Selected = choice.Options[3];
        Assert.Equal(Huge.Id, choice.SelectedPath);
    }

    [Fact]
    public async Task TheModelOfSettings_IsThereAtOnce_AndTheNames_WhileTheFitIsStillWorkedOut()
    {
        var models = new Installed(Small, Huge) { Fits = new() };
        var choice = new ChatModelChoiceViewModel(new ChatModelListing(models));
        Assert.Equal("Model from Settings", Assert.Single(choice.Options).Label);

        Task reading = choice.RefreshAsync("Qwen3-0.6B");
        await AskPadsPanelTests.UntilAsync(() => choice.Options.Count == 3);
        Assert.Equal(["From Settings: Qwen3-0.6B", "Qwen3-0.6B · 600M", "Qwen3-32B · 32B"], choice.Options.Select(o => o.Label));
        ChatModelOption huge = choice.Options[2];
        int changes = 0;
        choice.Options.CollectionChanged += (_, _) => changes++;
        choice.Selected = huge;
        choice.PropertyChanged += (_, e) => changes += e.PropertyName is nameof(choice.Selected) or nameof(choice.SelectedPath) ? 1 : 0;

        models.Fits.SetResult();
        await reading;

        Assert.Same(huge, choice.Options[2]);
        Assert.Contains("may not fit", huge.Label, StringComparison.Ordinal);
        Assert.Equal("Reason.", huge.Detail);
        Assert.Equal(0, changes); // the open list and the choice stay as they are, so no model is unloaded
    }

    [Fact]
    public async Task AListingThatFailed_IsReadAgain_AndManyChatsShareOne()
    {
        var models = new Installed(Small) { Failures = 1 };
        var listing = new ChatModelListing(models);
        var choice = new ChatModelChoiceViewModel(listing);
        await Assert.ThrowsAsync<IOException>(() => choice.ListAsync(withFits: true));
        await choice.ListAsync(withFits: true);
        Assert.Equal(Small.Id, choice.Options[1].Path); // one installed model is shown as well

        models.Fits = new();
        int before = models.FitReads;
        Task all = Task.WhenAll(Enumerable.Range(0, 20).Select(_ => new ChatModelChoiceViewModel(listing).ListAsync(withFits: true)));
        await AskPadsPanelTests.UntilAsync(() => models.FitReads > before);
        models.Fits.SetResult();
        await all;
        Assert.InRange(models.FitReads - before, 1, 3);
    }

    [Fact]
    public async Task AKeptModelThatIsGone_StaysChosen_AndSaysSo()
    {
        var choice = new ChatModelChoiceViewModel(new ChatModelListing(new Installed(Small)));
        choice.Keep(@"D:\models\Old");
        await choice.RefreshAsync(null);
        Assert.Equal((@"D:\models\Old", "Old · not installed"), (choice.SelectedPath, choice.Selected.Label));
    }

    [Fact]
    public async Task WhenTheSettingsModelCannotRun_TheOneInstalledModelIsOffered()
    {
        var choice = new ChatModelChoiceViewModel(new ChatModelListing(new Installed(Small)));

        await choice.RefreshAsync(null);

        Assert.True(choice.HasChoice);
        Assert.Equal(Small.Id, choice.Options[1].Path);
    }

    [Fact]
    public async Task ChosenModel_IsKept_WhenTheListIsReadAgain()
    {
        var choice = new ChatModelChoiceViewModel(new ChatModelListing(new Installed(Small, Medium)));
        await choice.RefreshAsync("Qwen3-0.6B");
        choice.Selected = choice.Options[2];

        await choice.RefreshAsync("Qwen3-4B");

        Assert.Equal(Medium.Id, choice.SelectedPath);
    }

    [Fact]
    public async Task AskMaswadda_SendsTheRequestToTheChosenModel()
    {
        var text = new Recorder();
        var ask = new AskMaswaddaViewModel(new BoardCommandPlanner(text), new BoardCommandExecutor(), new Pad(), new Silent(), models: new ChatModelListing(new Installed(Small, Medium)));
        ask.Begin("give my stuff some room");
        for (int i = 0; i < 200 && ask.ModelChoice.Options.Count < 3; i++)
        {
            await Task.Delay(10);
        }

        ask.ModelChoice.Selected = ask.ModelChoice.Options[2];
        await ask.SubmitAsync();

        Assert.Equal(Medium.Id, text.Last!.ModelPath);
    }

    private static ArenaModelInfo Model(string name, long parameters, MachineFitVerdict fit) =>
        new($@"D:\models\{name}", name, "Chat", false, parameters, parameters * 2, 0, "CPU", fit, "Reason.");

    internal sealed class Installed(params ArenaModelInfo[] models) : IModelRunner
    {
        /// <summary>Keeps the load plans waiting.</summary>
        public TaskCompletionSource? Fits { get; set; }

        public int Failures { get; set; }

        public int FitReads { get; private set; }

        public Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ListInstalledAsync(ArenaTaskKind task, CancellationToken ct = default) =>
            Failures-- > 0 ? throw new IOException("The disk is busy.")
                : Task.FromResult(AiResult<IReadOnlyList<ArenaModelInfo>>.Ok([.. models.Select(m => m with { FitVerdict = MachineFitVerdict.Unknown, FitReason = m.Name })]));

        public async Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ListModelsAsync(ArenaTaskKind task, CancellationToken ct = default)
        {
            FitReads++;
            await (Fits?.Task ?? Task.CompletedTask);
            return AiResult<IReadOnlyList<ArenaModelInfo>>.Ok(models);
        }

        public Task<AiResult<ModelRunOutput>> GenerateAsync(string modelId, string systemPrompt, string userPrompt, ModelRunOptions options, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<ModelRunOutput>> FillInMiddleAsync(string modelId, string prefix, string suffix, string? language, ModelRunOptions options, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<ModelRunOutput>> TranscribeAsync(string modelId, string audioPath, ModelRunOptions options, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<ModelRunOutput>> ReadImageTextAsync(string modelId, string imagePath, ModelRunOptions options, CancellationToken ct = default) => throw new NotSupportedException();

        public Task ReleaseAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Recorder : IAiTextAssistant
    {
        public AiTextRequest? Last { get; private set; }

        public AiTextModelStatus GetTextModelStatus() => new(true, "Qwen3-0.6B", "ready");

        public Task<AiResult<string>> GenerateAsync(AiTextRequest request, CancellationToken ct = default)
        {
            Last = request;
            return Task.FromResult(AiResult<string>.Ok("""{"clarify":"Which cards?"}"""));
        }

        public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Silent : INotificationCenter
    {
        public void Publish(string title, string message, ToastSeverity severity = ToastSeverity.Info, NotificationCategory category = NotificationCategory.System, string? details = null)
        {
        }

        public void ReportCrash(string context, Exception exception)
        {
        }
    }

    private sealed class Pad : IBoardCommandSurface
    {
        public BoardCommandBoardState? CaptureState() => BoardCommandHeldOutSet.Board;

        public Task UpdateItemsAsync(IReadOnlyList<BoardCommandItemState> states, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<Guid> CreateItemAsync(CanvasItemType type, string title, string? text, double x, double y, CancellationToken ct = default) => throw new NotSupportedException();

        public Task DeleteCreatedItemsAsync(IReadOnlyList<Guid> itemIds, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<Guid> ConnectAsync(Guid fromItemId, Guid toItemId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task DeleteConnectionAsync(Guid connectionId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<Guid> CreateFolderAsync(string name, CancellationToken ct = default) => throw new NotSupportedException();

        public Task DeleteFolderAsync(Guid folderId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task MovePadToFolderAsync(Guid padId, Guid? folderId, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
