using System.Net;
using Maswadda.Ai.Idrak;
using Maswadda.App.AskText;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Maswadda.Tests.Mcp;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.AskText;

/// <summary>R4: sum up or ask the page of a link card.</summary>
[Trait("Category", "Ai")]
public sealed class AskPageTests
{
    private const string Url = "https://a.example.com/x";

    private static async Task<AiResult<string>> ReadAsync(string url, FakeHttpHandler http)
    {
        await using var hub = new IdrakMcpToolHubService(new TestSettingsService(), NullLogger<IdrakMcpToolHubService>.Instance, httpHandler: http);
        return await new WebPageText(hub).ReadAsync(url);
    }

    [Fact]
    public async Task TheWholePage_IsReadAsText_NotOnlyItsStart()
    {
        string html = $"<html><script>x()</script><body>{string.Concat(Enumerable.Repeat("<p>Some words.</p>", 3000))}<p>The end &amp; النهاية</p></body></html>";

        AiResult<string> page = await ReadAsync("a.example.com/x", new FakeHttpHandler().Route(Url, html));

        Assert.True(page.IsSuccess, page.Message);
        Assert.EndsWith("The end & النهاية", page.Value);
        Assert.DoesNotContain("x()", page.Value);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "", "needs a login")]
    [InlineData(HttpStatusCode.Forbidden, "", "needs a login")]
    [InlineData(HttpStatusCode.NotFound, "", "could not be reached")]
    [InlineData(HttpStatusCode.OK, "<script>app()</script>", "no text to read")]
    [InlineData(HttpStatusCode.OK, "%PDF-1.7 abc", "a file, not a web page")]
    public async Task APageThatCannotBeRead_SaysWhy(HttpStatusCode status, string body, string message)
    {
        AiResult<string> page = await ReadAsync(Url, new FakeHttpHandler().Route(Url, body, status));

        Assert.False(page.IsSuccess);
        Assert.Contains(message, page.Message);
    }

    [Theory]
    [InlineData("http://127.0.0.1:47615/mcp")]
    [InlineData("http://192.168.1.5/admin")]
    [InlineData("file:///C:/secret.txt")]
    public async Task OnlyPublicPages_AreFetched(string url)
    {
        var http = new FakeHttpHandler();

        Assert.False((await ReadAsync(url, http)).IsSuccess);
        Assert.Empty(http.Requested);
    }

    [Fact]
    public async Task AskingALink_FetchesItOnce_AndAnswersFromIt()
    {
        var hub = new FakeHub();
        var answers = new AskTextTests.ScriptedAnswers();
        await using PadWorkspaceHarness h = await AskTextTests.StartAsync(AskTextTests.Panel(NoPdf, answers, hub));
        AskTextViewModel panel = await OpenAsync(h, AskTextViewModel.AskPageAction);
        Assert.Empty(hub.Fetched);

        await AskTextTests.AskAsync(panel, "What is it about?");
        await AskTextTests.AskAsync(panel, "And who wrote it?");

        Assert.Equal([Url], hub.Fetched);
        Assert.Equal(AiFeatureId.AskPage, answers.Feature);
        Assert.Equal(LongTextPlace.Passage, Assert.Single(answers.Parts!).Place);
        Assert.NotNull(panel.Answer);
        Assert.Single(h.Board.Items);
    }

    [Fact]
    public async Task SummarizePage_ShowsTheSummary_AndAddsItOnlyOnRequest()
    {
        var assistant = new Summarizer(AiResult<string>.Ok("- one point"));
        await using PadWorkspaceHarness h = await AskTextTests.StartAsync(AskTextTests.Panel(NoPdf, new AskTextTests.ScriptedAnswers(), new FakeHub(), assistant));
        AskTextViewModel panel = await OpenAsync(h, AskTextViewModel.SummarizePageAction);

        Assert.Equal($"Page text of {Url}. More text.", assistant.Text);
        Assert.Equal("- one point", panel.Answer);
        Assert.False(panel.HasSources);
        Assert.Single(h.Board.Items);

        await panel.AddAsCardCommand.ExecuteAsync();
        CanvasItemViewModel note = Assert.Single(h.Board.Items, i => i.ItemType == CanvasItemType.Text);
        Assert.StartsWith("Summary: ", note.Title);
        Assert.Equal("- one point", note.TextContent);
        Assert.Single(h.Board.Connections);
    }

    [Fact]
    public async Task WithoutAModel_TheSummaryShowsItsMessage()
    {
        var assistant = new Summarizer(AiResult<string>.NotConfigured("Download Qwen3-0.6B."));
        await using PadWorkspaceHarness h = await AskTextTests.StartAsync(AskTextTests.Panel(NoPdf, new AskTextTests.ScriptedAnswers(), new FakeHub(), assistant));

        AskTextViewModel panel = await OpenAsync(h, AskTextViewModel.SummarizePageAction);

        Assert.Equal("Download Qwen3-0.6B.", panel.Message);
        Assert.False(panel.HasAnswer);
    }

    private static PdfTextTests.ScriptedPdf NoPdf => new(AiResult<PdfText>.Fail("not used"));

    private static async Task<AskTextViewModel> OpenAsync(PadWorkspaceHarness h, string action)
    {
        await h.Board.CreateLinkAtAsync(0, 0, Url);
        LinkElementViewModel link = Assert.IsType<LinkElementViewModel>(Assert.Single(h.Board.Items));
        System.Windows.Input.ICommand command = link.GetActions(h.Board.CreateActionContext()).Single(a => a.Id == action).Command!;
        if (command is AsyncRelayCommand run)
        {
            await run.ExecuteAsync();
        }
        else
        {
            command.Execute(null);
        }

        return h.Main.Preview.AskText!;
    }

    private sealed class Summarizer(AiResult<string> reply) : IAiTextAssistant
    {
        public string? Text { get; private set; }

        public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
        {
            Text = texts[0];
            return Task.FromResult(reply);
        }

        public Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
