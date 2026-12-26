using System.Windows;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>AI answers shown while they are written: only shown, never saved before they are final and approved.</summary>
[Trait("Category", "Presentation")]
public sealed class AnswerPreviewTests
{
    private const string Original = "Original text";

    [Fact]
    public async Task APreview_ShowsTheText_ClearsOnARetry_AndClosesWithTheFinalResult()
    {
        var previews = new AnswerPreviewsViewModel(new SynchronousUiDeliveryBus());
        var steps = new Steps();

        Task<AiResult<string>> run = previews.RunAsync("Translate", steps.GenerateAsync);
        AnswerPreview shown = await steps.StartedAsync(previews);
        Assert.False(shown.HasText);

        steps.Preview.Report("مرحبا بالعالم");
        await UntilAsync(() => shown.Text == "مرحبا بالعالم");
        Assert.Equal(FlowDirection.RightToLeft, shown.Direction);

        steps.Preview.Report(string.Empty);
        await UntilAsync(() => !shown.HasText);
        steps.Preview.Report("Hello");
        await UntilAsync(() => shown.Text == "Hello");
        Assert.Equal(FlowDirection.LeftToRight, shown.Direction);

        steps.Finish.SetResult("Hello world");
        Assert.Equal("Hello world", (await run).Value);
        Assert.Empty(previews.Items);
    }

    [Fact]
    public async Task ManyPieces_UpdateTheViewAtASteadyPace_AndEndOnTheLast()
    {
        var preview = new AnswerPreview("Summarize", new SynchronousUiDeliveryBus(), _ => { });
        int updates = 0;
        preview.PropertyChanged += (_, e) => updates += e.PropertyName == nameof(AnswerPreview.Text) ? 1 : 0;

        for (int i = 1; i <= 500; i++)
        {
            preview.Report(new string('a', i));
        }

        await UntilAsync(() => preview.Text.Length == 500);
        Assert.InRange(updates, 1, 50);
    }

    [Fact]
    public async Task TheReasoning_IsOpenUntilTheAnswerStarts_AndStaysAsTheUserSetIt()
    {
        var preview = new AnswerPreview("Chat", new SynchronousUiDeliveryBus(), _ => { });
        Assert.True(preview.IsWaiting);
        preview.ReportReasoning("Let me see.");
        await UntilAsync(() => preview.Reasoning.Text == "Let me see.");
        Assert.Equal((false, true, "Thinking…"), (preview.IsWaiting, preview.Reasoning.IsOpen, preview.Reasoning.Label));

        preview.Report("On 12 May.");
        await UntilAsync(() => preview.HasText);
        Assert.Equal((false, "Reasoning"), (preview.Reasoning.IsOpen, preview.Reasoning.Label));

        preview.Reasoning.IsOpen = true;
        preview.Report(string.Empty);
        await UntilAsync(() => !preview.HasText);
        preview.Report("On 12 May, at nine.");
        await UntilAsync(() => preview.HasText);
        Assert.True(preview.Reasoning.IsOpen);
    }

    [Fact]
    public async Task ATitle_IsShownWhileItIsWritten()
    {
        var steps = new Steps();
        await using PadWorkspaceHarness h = await StartAsync(steps, accept: true);

        Task run = ((AsyncRelayCommand)h.Board.AutoTitlePrimaryCardCommand).ExecuteAsync(null);
        AnswerPreview shown = await steps.StartedAsync(h.Board.AnswerPreviews);
        steps.Preview.Report("A better");
        await UntilAsync(() => shown.Text == "A better");
        steps.Finish.SetResult("A better title");
        await run;

        await UntilAsync(() => h.Board.PrimarySelectedItem!.Title == "A better title");
    }

    [Fact]
    public async Task Cancel_ClosesThePreviewAtOnce_StopsTheGeneration_AndChangesNothing()
    {
        var steps = new Steps();
        await using PadWorkspaceHarness h = await StartAsync(steps, accept: true);
        CanvasItemViewModel card = h.Board.PrimarySelectedItem!;

        Task run = ((AsyncRelayCommand<string>)h.Board.TranslatePrimaryCardCommand).ExecuteAsync("Arabic");
        AnswerPreview shown = await steps.StartedAsync(h.Board.AnswerPreviews);
        steps.Preview.Report("half an answer");
        await UntilAsync(() => shown.HasText);
        Assert.Equal(Original, card.TextContent);

        shown.CancelCommand.Execute(null);
        Assert.Empty(h.Board.AnswerPreviews.Items);
        await run;

        Assert.True(steps.Token.IsCancellationRequested);
        await AssertUntouchedAsync(h, card);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheCard_ChangesOnlyWhenTheFinalTextIsAccepted(bool accept)
    {
        var steps = new Steps();
        await using PadWorkspaceHarness h = await StartAsync(steps, accept);
        CanvasItemViewModel card = h.Board.PrimarySelectedItem!;

        Task run = ((AsyncRelayCommand<string>)h.Board.RewritePrimaryAsCommand).ExecuteAsync("ActionChecklist");
        await steps.StartedAsync(h.Board.AnswerPreviews);
        steps.Preview.Report("- [ ] ha");
        await AssertUntouchedAsync(h, card);
        steps.Finish.SetResult("- [ ] final");
        await run;

        if (accept)
        {
            Assert.Equal("- [ ] final", card.TextContent);
            Assert.Equal("- [ ] final", (await h.Items.GetByIdAsync(card.Id))!.TextContent);
        }
        else
        {
            await AssertUntouchedAsync(h, card);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnAcceptedTranslationOrRewrite_IsOneUndoStep(bool translate)
    {
        var steps = new Steps();
        await using PadWorkspaceHarness h = await StartAsync(steps, accept: true);
        CanvasItemViewModel card = h.Board.PrimarySelectedItem!;
        ItemTextAlignment alignment = card.Model.TextAlignment;

        Task run = translate
            ? ((AsyncRelayCommand<string>)h.Board.TranslatePrimaryCardCommand).ExecuteAsync("Arabic")
            : ((AsyncRelayCommand<string>)h.Board.RewritePrimaryAsCommand).ExecuteAsync("FormalArabic");
        await steps.StartedAsync(h.Board.AnswerPreviews);
        steps.Finish.SetResult("النص النهائي");
        await run;
        Assert.Equal("النص النهائي", (await h.Items.GetByIdAsync(card.Id))!.TextContent);

        Assert.True(await h.Board.UndoAsync());
        CanvasItem restored = (await h.Items.GetByIdAsync(card.Id))!;
        Assert.Equal(Original, restored.TextContent);
        Assert.Equal(alignment, restored.TextAlignment);
        Assert.Equal(Original, h.Board.Items.Single(i => i.Id == card.Id).TextContent);

        Assert.True(await h.Board.RedoAsync());
        Assert.Equal("النص النهائي", (await h.Items.GetByIdAsync(card.Id))!.TextContent);
    }

    [Fact]
    public async Task AThreadReply_AddsNoCardUntilItIsFinal()
    {
        var steps = new Steps();
        await using PadWorkspaceHarness h = await StartAsync(steps, accept: true);

        Task run = h.Board.BranchConversationAsync(h.Board.PrimarySelectedItem!);
        AnswerPreview shown = await steps.StartedAsync(h.Board.AnswerPreviews);
        steps.Preview.Report("half");
        await UntilAsync(() => shown.Text == "half");
        Assert.Single(h.Board.Items);

        steps.Finish.SetResult("The whole reply");
        await run;

        await UntilAsync(() => h.Board.Items.Count == 2);
        Assert.Contains(h.Board.Items, i => i.TextContent == "The whole reply");
    }

    private static async Task<PadWorkspaceHarness> StartAsync(Steps steps, bool accept)
    {
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(
            dialogs: accept ? new ClaudeReviewLauncherTests.AlwaysYesDialogs() : new DiscardDialogs(), cardLanguage: steps, conversation: steps);
        await h.Settings.SaveAsync(h.Settings.Current with { EnableAiFeatures = true, EnableThinkingReasoningCards = false });
        Board pad = await h.CreatePadAsync("Pad");
        h.Board.LoadSnapshot((await h.Workspace.LoadBoardAsync(pad.Id))!);
        await h.Board.CreateTextNoteWithContentAsync(0, 0, "Note", Original);
        h.History.ForgetPad(pad.Id);
        return h;
    }

    private static async Task AssertUntouchedAsync(PadWorkspaceHarness h, CanvasItemViewModel card)
    {
        Assert.Equal(Original, card.TextContent);
        Assert.Equal(Original, (await h.Items.GetByIdAsync(card.Id))!.TextContent);
        Assert.False(h.Board.CanUndo);
    }

    private static async Task UntilAsync(Func<bool> reached)
    {
        for (int i = 0; i < 500 && !reached(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(reached());
    }

    /// <summary>A generation the test drives: it reports pieces, then finishes or is cancelled.</summary>
    private sealed class Steps : ICardLanguagePort, ISpatialConversationPort
    {
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IProgress<string> Preview { get; private set; } = null!;

        public CancellationToken Token { get; private set; }

        public TaskCompletionSource<string> Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AnswerPreview> StartedAsync(AnswerPreviewsViewModel previews)
        {
            await _started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return Assert.Single(previews.Items);
        }

        public async Task<AiResult<string>> GenerateAsync(IProgress<string>? preview, CancellationToken ct)
        {
            Preview = preview!;
            Token = ct;
            _started.SetResult();
            return AiResult<string>.Ok(await Finish.Task.WaitAsync(ct));
        }

        public Task<AiResult<string>> TranslateAsync(string text, TranslationTargetLanguage targetLanguage, IProgress<string>? preview, CancellationToken ct = default) =>
            GenerateAsync(preview, ct);

        public Task<AiResult<string>> RewriteWithPresetAsync(string text, CardRewritePreset preset, IProgress<string>? preview, CancellationToken ct = default) =>
            GenerateAsync(preview, ct);

        public async Task<AiResult<BranchedReplyResult>> GenerateBranchedReplyAsync(
            IReadOnlyList<ConversationTurnInput> ancestorHistory, string prompt, bool enableThinking, IProgress<string>? preview, CancellationToken ct = default) =>
            AiResult<BranchedReplyResult>.Ok(new BranchedReplyResult((await GenerateAsync(preview, ct)).Value!, null, 1));

        public Task<AiResult<string>> TranslateAsync(string text, TranslationTargetLanguage targetLanguage = TranslationTargetLanguage.AutoFlip, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<AiResult<string>> CondenseTitleAsync(string text, int maxWords, IProgress<string>? preview, CancellationToken ct = default) =>
            GenerateAsync(preview, ct);

        public Task<AiResult<string>> CondenseTitleAsync(string text, int maxWords = 6, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<string>> RewriteWithPresetAsync(string text, CardRewritePreset preset, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<MindMapGraphResult>> GenerateMindMapGraphAsync(string prompt, int maxNodes = 8, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<AiResult<BranchedReplyResult>> GenerateBranchedReplyAsync(
            IReadOnlyList<ConversationTurnInput> ancestorHistory, string prompt, bool enableThinking = true, CancellationToken ct = default) => throw new NotSupportedException();
    }

    internal sealed class DiscardDialogs : IDialogService
    {
        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm", string cancelLabel = "Cancel", DialogTone tone = DialogTone.Warning) =>
            Task.FromResult(false);

        public Task<string?> PromptAsync(string title, string message, string initialValue = "", string placeholder = "", string confirmLabel = "Save", string cancelLabel = "Cancel") =>
            Task.FromResult<string?>(null);

        public Task AlertAsync(string title, string message, string buttonLabel = "OK", DialogTone tone = DialogTone.Info) => Task.CompletedTask;

        public Task<DialogChoice?> PickAsync(string title, string message, IReadOnlyList<DialogChoice> choices, string confirmLabel = "Choose", string? selectedKey = null, string filterPlaceholder = "Type to filter") =>
            Task.FromResult<DialogChoice?>(null);
    }
}
