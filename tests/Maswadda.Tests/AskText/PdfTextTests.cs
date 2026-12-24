using Idrak.Abstraction.Data;
using Idrak.Data;
using Idrak.Data.Pdf;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Search;
using Maswadda.App.Actions;
using Maswadda.App.AskText;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Documents;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Search;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.AskText;

/// <summary>I11: the text of a PDF, page by page, kept with its card only once the user accepts it.</summary>
[Trait("Category", "Ai")]
public sealed class PdfTextTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaPdf_").FullName;

    internal static string Sample(string name) => RepoPaths.Fixture("Pdf/" + name);

    private static string Contract => Sample("contract.pdf");

    private static string Picture => Sample("picture.pdf");

    /// <summary>The pages of <paramref name="sources"/> in one new PDF, written by Idrak.</summary>
    private string Join(string? password, params string[] sources)
    {
        string path = Path.Combine(_root, $"{Guid.NewGuid():N}.pdf");
        using FileStream stream = File.Create(path);
        using IDocumentBuilder builder = new PdfWriter().Create(stream, new DocumentWriteOptions());
        if (password is not null)
        {
            builder.Encrypt(new DocumentEncryption { UserPassword = password });
        }

        List<IDocument> open = [.. sources.Select(s => DocumentFiles.Open(s))];
        foreach (IDocument source in open)
        {
            for (int i = 0; i < source.PageCount; i++)
            {
                builder.CopyPage(source, i);
            }
        }

        builder.Finish();
        open.ForEach(d => d.Dispose());
        return path;
    }

    private async Task<T> WithIdrakAsync<T>(Func<IServiceProvider, Task<T>> use, bool ai = true)
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, Guid.NewGuid().ToString("N")) });
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = ai, IdrakModelsDirectory = _root });
        return await use(sp);
    }

    private Task<AiResult<PdfText>> ReadAsync(string path, IProgress<string>? progress = null, CancellationToken ct = default, bool ai = true) =>
        WithIdrakAsync(sp => sp.GetRequiredService<IPdfTextPort>().ReadAsync(path, progress, ct), ai);

    [Fact]
    public async Task PagesWithText_AreReadWithoutAModel_InArabicAndEnglish()
    {
        var progress = new Progress();

        AiResult<PdfText> result = await ReadAsync(Contract, progress);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal([1, 2], result.Value!.Pages.Select(p => p.Page));
        Assert.Contains("The notice period is 60 days, in writing.", result.Value.Pages[0].Text);
        Assert.Contains("مدة الإشعار ستون يوما", result.Value.Pages[0].Text);
        Assert.Contains("The deposit is two months of rent", result.Value.Pages[1].Text);
        Assert.Null(result.Value.Notice);
        Assert.Contains("Reading page 2 of 2", progress.Lines);
    }

    [Fact]
    public async Task APageThatIsAPicture_KeepsTheOtherPages_AndSaysWhichModelIsMissing()
    {
        AiResult<PdfText> mixed = await ReadAsync(Join(null, Contract, Picture));
        Assert.Equal([1, 2], mixed.Value!.Pages.Select(p => p.Page));
        Assert.Equal(3, mixed.Value.PageCount);
        Assert.StartsWith("1 page without text was not read.", mixed.Value.Notice);
        Assert.Contains("OCR", mixed.Value.Notice);

        AiResult<PdfText> onlyPictures = await ReadAsync(Picture);
        Assert.Equal(AiCapabilityStatus.NotConfigured, onlyPictures.Status);
        Assert.Contains("pictures without text", onlyPictures.Message);
    }

    [Fact]
    public async Task ProtectedDamagedAndMissingFiles_SayWhatIsWrong()
    {
        string damaged = Path.Combine(_root, "damaged.pdf");
        await File.WriteAllTextAsync(damaged, "this is no PDF");

        Assert.Contains("protected with a password", (await ReadAsync(Join("secret", Contract))).Message);
        Assert.Contains("damaged or is not a PDF", (await ReadAsync(damaged)).Message);
        Assert.Contains("not found", (await ReadAsync(Path.Combine(_root, "gone.pdf"))).Message);
    }

    [Fact]
    public async Task ACancelledRead_AndAiSwitchedOff_GiveNoText()
    {
        using var cancel = new CancellationTokenSource();
        AiResult<PdfText> cancelled = await ReadAsync(Contract, new Progress(_ => cancel.Cancel()), cancel.Token);
        Assert.False(cancelled.IsSuccess);
        Assert.Null(cancelled.Value);

        Assert.False((await ReadAsync(Contract, ai: false)).IsSuccess);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadText_KeepsThePagesOnlyWhenAccepted_AsOneUndoStep(bool accept)
    {
        await using PadWorkspaceHarness h = await StartAsync(new ScriptedPdf(AiResult<PdfText>.Ok(TwoPages)), accept);
        PdfElementViewModel card = await AddPdfAsync(h);

        await RunAsync(h, card, AskTextViewModel.ReadPdfAction);

        CanvasItem stored = (await h.Items.GetByIdAsync(card.Id))!;
        if (!accept)
        {
            Assert.Empty(card.Pages);
            Assert.Null(stored.Metadata);
            return;
        }

        Assert.Equal(TwoPages.Pages, card.Pages);
        Assert.Equal("[page 1] rent\n[page 7] الوديعة", PdfCardText.SearchText(stored));
        Assert.True(await h.Board.UndoAsync());
        Assert.Empty(PdfCardText.SearchText((await h.Items.GetByIdAsync(card.Id))!));
    }

    [Fact]
    public async Task AFailedRead_LeavesTheCardAsItWas()
    {
        await using PadWorkspaceHarness h = await StartAsync(new ScriptedPdf(AiResult<PdfText>.Fail("damaged")), accept: true);
        PdfElementViewModel card = await AddPdfAsync(h);

        await RunAsync(h, card, AskTextViewModel.ReadPdfAction);

        Assert.Empty(card.Pages);
        Assert.Null((await h.Items.GetByIdAsync(card.Id))!.Metadata);
    }

    [Fact]
    public async Task PadSearch_FindsAPageOfTheText_AndNamesIt()
    {
        string filler = string.Join(' ', Enumerable.Repeat("rent is paid every month", 40));
        string text = PdfCardText.SearchText([new(1, filler), new(2, $"{filler} the deposit comes back"), new(3, filler)]);
        var index = new HybridSearchIndex();
        index.Upsert(new SearchDocument(Guid.NewGuid(), Guid.NewGuid(), CanvasItemType.Pdf, "Contract", text));

        HybridSearchHit hit = Assert.Single((await index.SearchAsync("deposit", 5, null, null, null, null, default)).Hits);
        Assert.Equal("page 2", hit.Place);

        CardSearchHit card = await WithIdrakAsync(async sp => Assert.Single(await new KeywordCardSearchProvider(sp.GetRequiredService<ITextSearchMatcherPort>())
            .SearchAsync("deposit", [new SearchableCard(Guid.NewGuid(), Guid.NewGuid(), "Pad", "Contract", text, "PDF", CanvasItemType.Pdf, default, true)], 5)));
        Assert.Equal("page 2", card.Place);
    }

    internal static PdfText TwoPages { get; } = new([new(1, "rent"), new(7, "الوديعة", ByOcr: true)], 7, null);

    internal static async Task<PdfElementViewModel> AddPdfAsync(PadWorkspaceHarness h)
    {
        await h.Board.ImportFilesAtAsync([Contract], 0, 0);
        return Assert.IsType<PdfElementViewModel>(Assert.Single(h.Board.Items));
    }

    internal static Task RunAsync(PadWorkspaceHarness h, CanvasItemViewModel card, string action) =>
        ((AsyncRelayCommand)card.GetActions(h.Board.CreateActionContext()).Single(a => a.Id == action).Command!).ExecuteAsync();

    private static async Task<PadWorkspaceHarness> StartAsync(IPdfTextPort pdf, bool accept)
    {
        PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync(
            dialogs: accept ? new ClaudeReviewLauncherTests.AlwaysYesDialogs() : new Presentation.AnswerPreviewTests.DiscardDialogs(), askText: new AskTextViewModel(pdf));
        await h.Settings.SaveAsync(h.Settings.Current with { EnableAiFeatures = true });
        h.Board.LoadSnapshot((await h.Workspace.LoadBoardAsync((await h.CreatePadAsync("Pad")).Id))!);
        return h;
    }

    internal sealed class ScriptedPdf(AiResult<PdfText> result) : IPdfTextPort
    {
        public int Reads { get; private set; }

        public Task<AiResult<PdfText>> ReadAsync(string path, IProgress<string>? progress = null, CancellationToken ct = default)
        {
            Reads++;
            return Task.FromResult(result);
        }
    }

    internal sealed class Progress(Action<string>? then = null) : IProgress<string>
    {
        public List<string> Lines { get; } = [];

        public void Report(string value)
        {
            Lines.Add(value);
            then?.Invoke(value);
        }
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }
}
