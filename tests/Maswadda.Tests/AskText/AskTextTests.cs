using System.Runtime.CompilerServices;
using Idrak.Abstraction.Generation;
using Idrak.Text.Retrieval;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Search;
using Maswadda.App.AskText;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.CodeCheck;
using Maswadda.Tests.Mcp;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.AskText;

/// <summary>S4: a question about a PDF, answered from the passages found, with pages that open.</summary>
[Trait("Category", "Ai")]
public sealed class AskTextTests
{
    private static readonly string Filler = string.Join(' ', Enumerable.Repeat("The tenant keeps the garden clean.", 30));

    private static readonly IReadOnlyList<LongTextPart> Contract =
    [
        new("page 1", Filler),
        new("page 2", $"{Filler} The notice period is 60 days, in writing."),
        new("page 3", "الوديعة شهران من الإيجار وتعاد خلال ثلاثين يوما.")
    ];

    [Theory]
    [InlineData("What is the notice period?", "page 2")]
    [InlineData("كم الوديعة؟", "page 3")]
    public async Task ThePassageWithTheAnswer_IsFoundByWords_WithItsPage(string question, string page)
    {
        LongTextIndex index = await LongTextIndex.BuildAsync(Contract, null, default);

        IReadOnlyList<LongTextSource> found = await index.FindAsync(question, 8, default);

        Assert.Equal((1, page), (found[0].Number, found[0].Label));
        Assert.Empty(await index.FindAsync("quantum entanglement", 8, default));
    }

    [Fact]
    public async Task APassageOfAFile_NamesTheLineItStartsOn_AndOfAWebPageItsPart()
    {
        string code = string.Join('\n', Enumerable.Range(1, 200).Select(i => i == 150 ? "int licence = Check();" : $"int a{i} = {i};"));

        LongTextSource file = (await (await LongTextIndex.BuildAsync([new("a/File.cs", code, LongTextPlace.Line)], null, default)).FindAsync("licence", 1, default))[0];
        LongTextSource web = (await (await LongTextIndex.BuildAsync([new("example.com", code, LongTextPlace.Passage)], null, default)).FindAsync("licence", 1, default))[0];

        Assert.Equal($"a/File.cs:{file.Line}", file.Label);
        string line = code.Split('\n')[file.Line!.Value - 1];
        Assert.Contains(file.Text.Split(' ')[0], line);
        Assert.InRange(file.Line.Value, 130, 150);
        Assert.StartsWith("example.com, part ", web.Label);
    }

    [Fact]
    public async Task TheModel_GetsThePassagesNumbered_AndTheCitedOnesAreMarked()
    {
        IReadOnlyList<LongTextSource> found = await (await LongTextIndex.BuildAsync(Contract, null, default)).FindAsync("notice period tenant", 3, default);
        var model = new ScriptedModel("60 days [1].");

        RagAnswer answer = await IdrakCitedAnswerService.AskAsync(model, "What is the notice period?", [.. found.Select(s => new AnswerSource(s.Label, s.Text))], default);
        LongTextAnswer result = IdrakLongTextAnswerService.Result(answer, found, "words only").Value!;

        Assert.Contains($"[1] ({found[0].Label}) ", model.Prompt);
        Assert.Equal("60 days [1].", result.Text);
        Assert.Equal("words only", result.Notice);
        Assert.Equal([1], result.Sources.Where(s => s.IsCited).Select(s => s.Number));
        Assert.Equal(found.Count, result.Sources.Count);

        RagAnswer empty = await IdrakCitedAnswerService.AskAsync(new ScriptedModel(" "), "What?", [new("page 1", "x")], default);
        Assert.False(IdrakLongTextAnswerService.Result(empty, found, null).IsSuccess);
    }

    [Fact]
    public async Task WithoutAChatModel_TheReadinessMessageIsTheResult()
    {
        string root = Directory.CreateTempSubdirectory("MaswaddaAsk_").FullName;
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = root });
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(settings.Current with { EnableAiFeatures = true, IdrakModelsDirectory = root });

        AiResult<LongTextAnswer> result = await sp.GetRequiredService<ILongTextAnswerPort>().AskAsync(AiFeatureId.AskPdf, Contract, "What is the notice period?");

        Assert.Equal(AiCapabilityStatus.NotConfigured, result.Status);
        Assert.Equal(sp.GetRequiredService<IAiFeatureReadinessPort>().Check(AiFeatureId.AskPdf).Message, result.Message);
    }

    [Fact]
    public async Task AskingAPdf_ReadsItOnce_ShowsTheAnswer_AndAPageOpensThePreview()
    {
        var pdf = new PdfTextTests.ScriptedPdf(AiResult<PdfText>.Ok(PdfTextTests.TwoPages));
        var answers = new ScriptedAnswers();
        await using PadWorkspaceHarness h = await StartAsync(pdf, answers);
        (PdfElementViewModel card, AskTextViewModel panel) = await OpenAsync(h);
        Assert.True(panel.ShowOnCanvas);
        Assert.False(panel.AskCommand.CanExecute(null));

        await AskAsync(panel, "How much is the deposit?");
        Assert.Equal("Two months [2].", panel.Answer);
        Assert.Equal(["page 1", "page 7"], answers.Parts!.Select(p => p.Label));
        Assert.Equal(["[2] page 7"], panel.Sources.Select(s => s.Label));
        await AskAsync(panel, "And the rent?");
        Assert.Equal(1, pdf.Reads);

        int opened = 0;
        h.Main.Preview.PreviewTargetChanged += (_, _) => opened = h.Main.Preview.PdfPage ?? 0;
        panel.Sources[0].OpenCommand.Execute(null);
        Assert.Equal(7, opened);
        Assert.True(panel.ShowInPreview);
        Assert.False(panel.ShowOnCanvas);

        // Nothing was written: not the text that was read, and no card.
        Assert.Empty(card.Pages);
        Assert.Single(h.Board.Items);
    }

    [Fact]
    public async Task TheAnswer_BecomesALinkedCard_OnlyOnRequest_AndUndoTakesItAway()
    {
        await using PadWorkspaceHarness h = await StartAsync(new PdfTextTests.ScriptedPdf(AiResult<PdfText>.Ok(PdfTextTests.TwoPages)), new ScriptedAnswers());
        (PdfElementViewModel card, AskTextViewModel panel) = await OpenAsync(h);
        await AskAsync(panel, "How much is the deposit?");

        await panel.AddAsCardCommand.ExecuteAsync();

        CanvasItemViewModel note = Assert.Single(h.Board.Items, i => i.ItemType == CanvasItemType.Text);
        Assert.Equal("How much is the deposit?", note.Title);
        Assert.Equal("Two months [2].\n\nSources:\n[2] page 7", note.TextContent);
        Assert.Equal((card.Id, note.Id), Assert.Single(h.Board.Connections.Select(c => (c.Source.Id, c.Target.Id))));
        Assert.True(await h.Board.UndoAsync());
        Assert.Single(h.Board.Items);
        Assert.Empty(h.Board.Connections);
    }

    [Fact]
    public async Task AFailedAnswerOrRead_ShowsWhy_AndOffersNoCard()
    {
        await using PadWorkspaceHarness h = await StartAsync(new PdfTextTests.ScriptedPdf(AiResult<PdfText>.Fail("It is protected with a password.")), new ScriptedAnswers());
        (_, AskTextViewModel panel) = await OpenAsync(h);

        await AskAsync(panel, "How much?");

        Assert.Equal("It is protected with a password.", panel.Message);
        Assert.Null(panel.Answer);
        Assert.False(panel.AddAsCardCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelOrClose_StopsTheAnswer_AndDropsIt(bool close)
    {
        var answers = new ScriptedAnswers { Wait = new TaskCompletionSource() };
        await using PadWorkspaceHarness h = await StartAsync(new PdfTextTests.ScriptedPdf(AiResult<PdfText>.Ok(PdfTextTests.TwoPages)), answers);
        (_, AskTextViewModel panel) = await OpenAsync(h);
        panel.Question = "How much?";
        Task run = panel.AskCommand.ExecuteAsync();
        Assert.NotNull(panel.Live);

        if (close)
        {
            Assert.True(panel.CloseOnEscape());
        }
        else
        {
            panel.Live!.CancelCommand.Execute(null);
        }

        Assert.True(answers.Token.IsCancellationRequested);
        answers.Wait.SetResult();
        await run;
        Assert.Null(panel.Answer);
        Assert.Null(panel.Live);
        Assert.Equal(!close, panel.IsOpen);
        Assert.Equal(!close, panel.Message is not null);
        Assert.False(close && panel.CloseOnEscape());
    }

    internal static AskTextViewModel Panel(IPdfTextPort pdf, ILongTextAnswerPort? answers = null) =>
        Panel(pdf, answers ?? new ScriptedAnswers(), new FakeHub());

    internal static AskTextViewModel Panel(IPdfTextPort pdf, ILongTextAnswerPort answers, IMcpClientHub hub, IAiTextAssistant? assistant = null) =>
        new(pdf, answers, new WebPageText(hub), assistant ?? new FakeTextAssistant(null), AskFolderTests.Reader,
            new FakeShellLauncher(), new ClaudeReviewLauncherTests.SilentNotifications(), new SynchronousUiDeliveryBus());

    internal static async Task<PadWorkspaceHarness> StartAsync(IPdfTextPort pdf, ILongTextAnswerPort answers) => await StartAsync(Panel(pdf, answers));

    internal static async Task<PadWorkspaceHarness> StartAsync(AskTextViewModel panel)
    {
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(askText: panel);
        await h.Settings.SaveAsync(h.Settings.Current with { EnableAiFeatures = true });
        h.Board.LoadSnapshot((await h.Workspace.LoadBoardAsync((await h.CreatePadAsync("Pad")).Id))!);
        return h;
    }

    private static async Task<(PdfElementViewModel Card, AskTextViewModel Panel)> OpenAsync(PadWorkspaceHarness h)
    {
        PdfElementViewModel card = await PdfTextTests.AddPdfAsync(h);
        card.GetActions(h.Board.CreateActionContext()).Single(a => a.Id == AskTextViewModel.AskPdfAction).Command!.Execute(null);
        return (card, h.Main.Preview.AskText!);
    }

    internal static Task AskAsync(AskTextViewModel panel, string question)
    {
        panel.Question = question;
        return panel.AskCommand.ExecuteAsync();
    }

    /// <summary>Answers every question from the last part of the text.</summary>
    internal sealed class ScriptedAnswers : ILongTextAnswerPort
    {
        public IReadOnlyList<LongTextPart>? Parts { get; private set; }

        public AiFeatureId Feature { get; private set; }

        public CancellationToken Token { get; private set; }

        public TaskCompletionSource? Wait { get; init; }

        public async Task<AiResult<LongTextAnswer>> AskAsync(
            AiFeatureId feature, IReadOnlyList<LongTextPart> parts, string question, IProgress<string>? preview = null, CancellationToken ct = default)
        {
            (Feature, Parts, Token) = (feature, parts, ct);
            if (Wait is not null)
            {
                await Wait.Task;
            }

            int last = parts.Count - 1;
            return AiResult<LongTextAnswer>.Ok(new LongTextAnswer("Two months [2].",
                [new(1, parts[0].Label, 0, null, parts[0].Text, false), new(2, parts[last].Label, last, 3, parts[last].Text, true)], null));
        }
    }

    private sealed class ScriptedModel(string reply) : IChatModel
    {
        public string Prompt { get; private set; } = string.Empty;

        public async IAsyncEnumerable<ChatChunk> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Prompt = request.Messages[^1].Content;
            await Task.Yield();
            yield return new ChatChunk(new ChatDelta(reply, string.Empty, []), Done: true, "stop", new ChatMessage("assistant", reply));
        }
    }
}
