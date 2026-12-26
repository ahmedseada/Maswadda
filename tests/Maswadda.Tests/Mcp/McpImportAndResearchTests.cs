using System.Net.Http;
using System.Text.Json.Nodes;
using Maswadda.App.Mcp;
using Maswadda.Application.Mcp;
using Maswadda.Application.Mcp.Import;
using Maswadda.Application.Mcp.Research;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Xunit;

namespace Maswadda.Tests.Mcp;

/// <summary>Recorded API answers (trimmed) used instead of the network.</summary>
internal static class ImportFixtures
{
    public const string HfModelApi = """
        {"_id":"x","id":"Qwen/Qwen3-0.6B","author":"Qwen","lastModified":"2025-07-26T03:46:27.000Z","likes":712,"downloads":1650000,
         "library_name":"transformers","pipeline_tag":"text-generation","tags":["transformers","safetensors","qwen3","text-generation","license:apache-2.0"],
         "cardData":{"license":"apache-2.0","pipeline_tag":"text-generation"},
         "siblings":[{"rfilename":".gitattributes","size":1570},{"rfilename":"README.md","size":13963},{"rfilename":"config.json","size":726},
                     {"rfilename":"model.safetensors","size":1503300328},{"rfilename":"tokenizer.json","size":11422654}],
         "safetensors":{"parameters":{"BF16":751632384},"total":751632384}}
        """;

    public const string HfModelReadme = "---\nlicense: apache-2.0\npipeline_tag: text-generation\n---\n\n# Qwen3-0.6B\n\nQwen3 is the latest generation of large language models.";

    public const string HfGgufApi = """
        {"id":"org/big-GGUF","pipeline_tag":"text-generation","tags":[],"siblings":[
          {"rfilename":"big.Q8_0.gguf","size":8000000000},{"rfilename":"big.Q4_K_M.gguf","size":4900000000}],
         "gguf":{"total":8030261248,"architecture":"llama"}}
        """;

    public const string HfDatasetApi = """
        {"id":"rajpurkar/squad","downloads":90000,"tags":["task_categories:question-answering","language:en","size_categories:10K<n<100K","license:cc-by-sa-4.0"],
         "siblings":[{"rfilename":"plain_text/train-00000-of-00001.parquet"},{"rfilename":"README.md"}]}
        """;

    public const string GitHubRepoApi = """
        {"full_name":"dotnet/runtime","description":".NET is a cross-platform runtime.","language":"C#","stargazers_count":15000,
         "license":{"spdx_id":"MIT"},"default_branch":"main","pushed_at":"2026-12-20T10:00:00Z"}
        """;

    public const string ArchiveMetadata = """
        {"metadata":{"identifier":"alice","title":"Alice's Adventures in Wonderland","creator":"Lewis Carroll","date":"1865","mediatype":"texts",
                     "description":"A <b>classic</b> novel.<br/>Second line."},
         "files":[{"name":"alice.pdf","size":"1048576","format":"Text PDF"},{"name":"alice_djvu.txt","size":"163840"}]}
        """;

    public const string KaggleHtml = """
        <html><head><title>Titanic | Kaggle</title><meta property="og:title" content="Titanic - Machine Learning from Disaster | Kaggle">
        <meta name="description" content="Start here! Predict survival on the Titanic &amp; get familiar with ML basics"></head><body></body></html>
        """;

    public const string DuckDuckGoHtml = """
        <div class="result"><a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.com%2Fpage%3Fa%3D1&amp;rut=x">Example <b>Page</b></a>
        <a class="result__snippet" href="#">An <b>example</b> snippet.</a></div>
        <div class="result"><a class="result__a" href="http://192.168.1.5/admin">Router</a><a class="result__snippet">private</a></div>
        """;
}

/// <summary>A hand-rolled hub for research tests (no MCP connection at all).</summary>
internal sealed class FakeHub : IMcpClientHub
{
    public List<string> Fetched { get; } = [];
    public IReadOnlyList<WebSearchHit> Hits { get; set; } =
        [new("Tiny models", "https://a.example.com/tiny", "Small models run on CPUs."), new("Qwen3", "https://b.example.com/qwen", null)];

    public IReadOnlyList<McpExternalServerState> Servers => [];
    public IReadOnlyList<McpRemoteToolInfo> Tools => [];
    public IReadOnlyList<McpHubCall> RecentCalls => [];

    public event Action? Changed
    {
        add { }
        remove { }
    }

    public bool CancelCall(Guid callId) => false;
    public Task<McpExternalServerState> ProbeAsync(string serverName, CancellationToken ct = default) => throw new NotSupportedException();
    public Task DisconnectAsync(string serverName) => Task.CompletedTask;
    public Task<AiResult<string>> CallToolAsync(string qualifiedName, JsonObject arguments, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<AiResult<string>> CallToolAsync(string qualifiedName, JsonObject arguments, Func<string, string> hide, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<AiResult<IReadOnlyList<McpRemoteToolInfo>>> ListServerToolsAsync(string serverName, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<AiResult<IReadOnlyList<WebSearchHit>>> SearchWebAsync(string query, int maxResults, CancellationToken ct = default) =>
        Task.FromResult(AiResult<IReadOnlyList<WebSearchHit>>.Ok(Hits.Take(maxResults).ToList()));

    public Task<AiResult<string>> FetchPageAsync(string url, CancellationToken ct = default)
    {
        Fetched.Add(url);
        return Task.FromResult(AiResult<string>.Ok($"Page text of {url}. More text."));
    }

    public Task<AiResult<string>> SearchWebAndSummarizeAsync(string query, CancellationToken ct = default) => throw new NotSupportedException();
    public Task<AiResult<IReadOnlyList<string>>> ListConnectedToolsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public Task<AiResult<string>> InvokeToolAsync(string toolName, string argumentsJson, CancellationToken ct = default) => throw new NotSupportedException();
}

[Trait("Category", "Mcp")]
public sealed class McpImportAndResearchTests
{
    [Theory]
    [InlineData("https://huggingface.co/Qwen/Qwen3-0.6B", ImportSourceKind.HuggingFaceModel, "Qwen/Qwen3-0.6B")]
    [InlineData("hf:Qwen/Qwen3-0.6B", ImportSourceKind.HuggingFaceModel, "Qwen/Qwen3-0.6B")]
    [InlineData("https://huggingface.co/datasets/rajpurkar/squad/viewer", ImportSourceKind.HuggingFaceDataset, "rajpurkar/squad")]
    [InlineData("github.com/dotnet/runtime", ImportSourceKind.GitHubRepository, "dotnet/runtime")]
    [InlineData("https://github.com/dotnet/runtime/blob/main/src/Program.cs", ImportSourceKind.GitHubFile, "dotnet/runtime")]
    [InlineData("https://raw.githubusercontent.com/dotnet/runtime/main/README.md", ImportSourceKind.GitHubFile, "dotnet/runtime")]
    [InlineData("https://www.kaggle.com/datasets/heptapod/titanic", ImportSourceKind.KaggleDataset, "heptapod/titanic")]
    [InlineData("https://archive.org/details/alice", ImportSourceKind.InternetArchiveItem, "alice")]
    public void ImportSource_RecognizesTheFourSources(string input, ImportSourceKind kind, string id)
    {
        Assert.True(ImportSource.TryParse(input, out ImportSource? source, out string? error), error);
        Assert.Equal((kind, id), (source!.Kind, source.Id));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a link")]
    [InlineData("https://example.com/whatever")]
    [InlineData("https://huggingface.co/spaces/x/y")]
    [InlineData("ftp://github.com/a/b")]
    public void ImportSource_RejectsOtherInput(string input) =>
        Assert.False(ImportSource.TryParse(input, out _, out _));

    [Fact]
    public void Parsers_ReadRecordedFixtures()
    {
        ImportSource.TryParse("hf:Qwen/Qwen3-0.6B", out ImportSource? hf, out _);
        ImportedDocument model = ImportParsers.HuggingFaceModel(hf!, ImportFixtures.HfModelApi, ImportFixtures.HfModelReadme);
        Assert.Equal("Qwen/Qwen3-0.6B", model.Title);
        Assert.Contains("License: apache-2.0", model.Facts);
        Assert.Contains("Parameters: 751.6M", model.Facts);
        Assert.StartsWith("# Qwen3-0.6B", model.Body);
        Assert.Equal((751632384L, 1503300328L, "safetensors"), (model.Model!.ParameterCount!.Value, model.Model.DownloadBytes!.Value, model.Model.Format));

        ImportSource.TryParse("hf:org/big-GGUF", out ImportSource? gguf, out _);
        ImportedDocument big = ImportParsers.HuggingFaceModel(gguf!, ImportFixtures.HfGgufApi, null);
        Assert.Equal(("big.Q4_K_M.gguf", 4900000000L), (big.Model!.ChosenFile, big.Model.DownloadBytes!.Value));

        ImportSource.TryParse("hf-dataset:rajpurkar/squad", out ImportSource? ds, out _);
        ImportedDocument dataset = ImportParsers.HuggingFaceDataset(ds!, ImportFixtures.HfDatasetApi, null);
        Assert.Contains("Tasks: question-answering", dataset.Facts);
        Assert.Equal(2, dataset.Files.Count);

        ImportSource.TryParse("github:dotnet/runtime", out ImportSource? gh, out _);
        Assert.Contains("License: MIT", ImportParsers.GitHubRepository(gh!, ImportFixtures.GitHubRepoApi, "# runtime").Facts);

        ImportSource.TryParse("archive:alice", out ImportSource? ia, out _);
        ImportedDocument alice = ImportParsers.InternetArchiveItem(ia!, ImportFixtures.ArchiveMetadata);
        Assert.Equal("Alice's Adventures in Wonderland", alice.Title);
        Assert.Equal("A classic novel.\nSecond line.", alice.Body);
        Assert.Equal(1048576, alice.Files[0].SizeBytes);

        ImportSource.TryParse("kaggle:heptapod/titanic", out ImportSource? kg, out _);
        ImportedDocument titanic = ImportParsers.KaggleDataset(kg!, ImportFixtures.KaggleHtml);
        Assert.Equal("Titanic - Machine Learning from Disaster", titanic.Title);
        Assert.Equal("Start here! Predict survival on the Titanic & get familiar with ML basics", titanic.Body);

        Assert.Throws<InvalidDataException>(() => ImportParsers.GitHubRepository(gh!, "<html>rate limited</html>", null));
    }

    [Fact]
    public async Task Importer_FetchesOnlyThePlannedRequests_AndPlacesConnectedCardsOnApply()
    {
        var context = new McpTestContext();
        Board board = await context.AddBoardAsync();
        ImportSource.TryParse("https://huggingface.co/Qwen/Qwen3-0.6B", out ImportSource? source, out _);
        IReadOnlyList<string> planned = RemoteImportService.PlannedRequests(source!);
        var http = new FakeHttpHandler().Route(planned[0], ImportFixtures.HfModelApi).Route(planned[1], ImportFixtures.HfModelReadme);
        var importer = new RemoteImportService(new HttpClient(http), context.Boards);

        ImportedDocument document = await importer.FetchAsync(source!);

        Assert.Equal(planned, http.Requested);
        Assert.Contains("File tree card (5 of 5 files)", RemoteImportService.DescribeCards(document));
        Assert.Empty(await context.Items.GetByBoardIdAsync(board.Id));

        ImportPlacement placement = await importer.PlaceOnBoardAsync(document, board.Id);

        IReadOnlyList<CanvasItem> cards = await context.Items.GetByBoardIdAsync(board.Id);
        Assert.Equal(3, cards.Count);
        CanvasItem main = cards.Single(c => c.Id == placement.MainCardId);
        Assert.Equal((CanvasItemType.Code, "markdown"), (main.ItemType, main.CodeLanguage));
        Assert.Contains("- Parameters: 751.6M", main.TextContent);
        Assert.Contains(cards, c => c.ItemType == CanvasItemType.Link && c.TextContent == "https://huggingface.co/Qwen/Qwen3-0.6B");
        Assert.Contains("model.safetensors (1.4 GB)", cards.Single(c => c.ItemType == CanvasItemType.TreeView).TextContent);
        Assert.Equal(2, (await context.Connections.GetByBoardIdAsync(board.Id)).Count);
    }

    [Fact]
    public async Task Importer_ExplainsMissingSources()
    {
        var context = new McpTestContext();
        ImportSource.TryParse("github:nobody/nothing", out ImportSource? source, out _);
        var importer = new RemoteImportService(new HttpClient(new FakeHttpHandler()), context.Boards);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => importer.FetchAsync(source!));

        Assert.Contains("Not found", error.Message);
    }

    [Fact]
    public void FileTree_IndentsFoldersForTheTreeViewCard()
    {
        string tree = RemoteImportService.FileTree([new ImportedFile("b/c/x.txt", 2048), new ImportedFile("a.md", null), new ImportedFile("b/y.txt", 10)]);

        Assert.Equal("a.md\nb/\n  c/\n    x.txt (2 KB)\n  y.txt (10 B)", tree.Replace("\r", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Research_ShowsPagesFirst_PreviewsThenPlacesOnlyOnApply()
    {
        var context = new McpTestContext();
        Board board = await context.AddBoardAsync();
        var hub = new FakeHub();
        var research = new WebResearchService(hub, context.Boards, context.Settings, context.Fakes);

        IReadOnlyList<WebSearchHit> pages = await research.SearchAsync("tiny models");
        Assert.Equal(2, pages.Count);
        Assert.Empty(hub.Fetched);

        var live = new Live();
        WebResearchResult preview = await research.ReadAndSummarizeAsync("tiny models", [pages[0]], preview: live);
        Assert.Equal(["answer from"], live.Texts);
        Assert.Equal(["https://a.example.com/tiny"], hub.Fetched);
        Assert.True(preview.SummarizedByModel);
        Assert.Equal("answer from 1 sources [1]", preview.Summary);
        Assert.Equal("tiny models|Tiny models, https://a.example.com/tiny", context.Fakes.Prompts[^1]);
        Assert.Contains("1 Link cards", WebResearchService.DescribeCards(preview));
        Assert.Empty(await context.Items.GetByBoardIdAsync(board.Id));

        WebResearchCluster cluster = await research.PlaceOnBoardAsync(preview, board.Id);

        IReadOnlyList<CanvasItem> cards = await context.Items.GetByBoardIdAsync(board.Id);
        CanvasItem summary = cards.Single(c => c.Id == cluster.SummaryCardId);
        Assert.Contains("## Sources", summary.TextContent);
        Assert.Contains("[Tiny models](https://a.example.com/tiny)", summary.TextContent);
        Assert.Single(cluster.LinkCardIds);
        Assert.Equal("source 1", (await context.Connections.GetByBoardIdAsync(board.Id)).Single().Label);
        Assert.Contains(context.Bus.Posted, m => m is BoardContentChangedMessage);
    }

    private sealed class Live : IProgress<string>
    {
        public List<string> Texts { get; } = [];

        public void Report(string value) => Texts.Add(value);
    }

    [Fact]
    public async Task Research_FallsBackToADigestWithoutAModel()
    {
        var context = new McpTestContext();
        context.Fakes.SummarizeWorks = false;
        var research = new WebResearchService(new FakeHub(), context.Boards, context.Settings, context.Fakes);

        WebResearchResult result = await research.ReadAndSummarizeAsync("q", await research.SearchAsync("q"));

        Assert.False(result.SummarizedByModel);
        Assert.Contains("**Tiny models** [1]: Small models run on CPUs.", result.Summary);
        Assert.Contains("no local text model", WebResearchService.ToMarkdown(result));
    }

    [Fact]
    public void SearchParsers_ReadJsonMarkdownAndDuckDuckGo_AndDropPrivateAddresses()
    {
        IReadOnlyList<WebSearchHit> json = WebSearchResultParser.Parse("""{"results":[{"title":"A","url":"https://a.com","description":"d"},{"title":"L","url":"http://localhost/x"}]}""");
        IReadOnlyList<WebSearchHit> markdown = WebSearchResultParser.Parse("1. [Alpha](https://alpha.dev/x)\n   about alpha\n- https://beta.dev/y Beta site\n- [dup](https://alpha.dev/x/)");
        IReadOnlyList<WebSearchHit> ddg = DuckDuckGoHtmlParser.Parse(ImportFixtures.DuckDuckGoHtml);

        Assert.Equal([("A", "https://a.com", "d")], json.Select(h => (h.Title, h.Url, h.Snippet)));
        Assert.Equal(["https://alpha.dev/x", "https://beta.dev/y"], markdown.Select(h => h.Url));
        Assert.Equal("about alpha", markdown[0].Snippet);
        Assert.Equal("Beta site", markdown[1].Title);
        WebSearchHit hit = Assert.Single(ddg);
        Assert.Equal(("Example Page", "https://example.com/page?a=1", "An example snippet."), (hit.Title, hit.Url, hit.Snippet));
        Assert.False(WebUrlPolicy.IsPublicHttpUrl(new Uri("http://10.0.0.1/")));
        Assert.False(WebUrlPolicy.IsPublicHttpUrl(new Uri("http://[::1]:8080/")));
        Assert.True(WebUrlPolicy.IsPublicHttpUrl(new Uri("https://huggingface.co/")));
    }

    [Fact]
    public void SearchParsers_KeepEachResultsOwnSnippet_DropAds_AndReadMarksAsPlainText()
    {
        IReadOnlyList<WebSearchHit> ddg = DuckDuckGoHtmlParser.Parse("""
            <a class="result__a" href="https://duckduckgo.com/y.js?ad_domain=ads.example&amp;u3=x">Buy now</a>
            <a class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fnone.example%2F&amp;rut=y">No snippet</a>
            <a class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fc.example%2F%25D9%2582%25D9%2587%25D9%2588%25D8%25A9%3Fq%3DC%252B%252B%2Bx&amp;rut=z"><b>قهوة</b>, <b>pre</b>fix &amp; more</a>
            <a class="result__snippet" href="#">An <b>example</b>.</a>
            """);
        IReadOnlyList<WebSearchHit> tools = WebSearchResultParser.Parse("""[{"title":"<strong>Tea</strong> &amp; List<T>","url":"https://t.example","description":"It&#39;s <strong>tea</strong>."}]""");
        WebSearchHit wiki = Assert.Single(WebSearchResultParser.Parse("- [Java](https://en.example.org/wiki/Java_(language))"));

        Assert.Equal(
            [("No snippet", "https://none.example/", null), ("قهوة, prefix & more", "https://c.example/%D9%82%D9%87%D9%88%D8%A9?q=C%2B%2B+x", "An example.")],
            ddg.Select(h => (h.Title, h.Url, h.Snippet)));
        Assert.Equal("https://c.example/قهوة?q=C%2B%2B+x", WebUrlPolicy.Readable(ddg[1].Url));
        Assert.Equal([("Tea & List<T>", "It's tea.")], tools.Select(h => (h.Title, h.Snippet!)));
        Assert.Equal("https://en.example.org/wiki/Java_(language)", wiki.Url);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(8)]
    public async Task Research_PlacesCardsThatDoNotCoverEachOther(int count)
    {
        var context = new McpTestContext();
        Board board = await context.AddBoardAsync();
        var research = new WebResearchService(new FakeHub(), context.Boards, context.Settings, context.Fakes);
        var result = new WebResearchResult("q", "s", [.. Enumerable.Range(1, count).Select(i => new WebResearchSource($"[PDF] {i}", $"https://p{i}.example/", null, null))], true);

        await research.PlaceOnBoardAsync(result, board.Id);

        IReadOnlyList<CanvasItem> cards = await context.Items.GetByBoardIdAsync(board.Id);
        Assert.Equal(count + 1, cards.Count);
        foreach (CanvasItem a in cards)
        {
            Assert.DoesNotContain(cards, b => b.Id != a.Id
                && a.Bounds.X < b.Bounds.X + b.Bounds.Width && b.Bounds.X < a.Bounds.X + a.Bounds.Width
                && a.Bounds.Y < b.Bounds.Y + b.Bounds.Height && b.Bounds.Y < a.Bounds.Y + a.Bounds.Height);
        }

        Assert.Contains(@"[\[PDF\] 1](https://p1.example/)", WebResearchService.ToMarkdown(result));
    }

    [Fact]
    public void ClientConfig_IsTheExactClaudeCodeAndStdioJson()
    {
        JsonNode claude = JsonNode.Parse(McpClientConfig.ForClaudeCode("http://127.0.0.1:47615/mcp", "T0K"))!;
        JsonNode stdio = JsonNode.Parse(McpClientConfig.ForStdioClient(@"C:\app\Maswadda.McpBridge.exe", [], "maswadda-mcp-47615", "T0K"))!;

        Assert.Equal("http", (string?)claude["mcpServers"]!["maswadda"]!["type"]);
        Assert.Equal("http://127.0.0.1:47615/mcp", (string?)claude["mcpServers"]!["maswadda"]!["url"]);
        Assert.Equal("Bearer T0K", (string?)claude["mcpServers"]!["maswadda"]!["headers"]!["Authorization"]);
        Assert.Equal(@"C:\app\Maswadda.McpBridge.exe", (string?)stdio["mcpServers"]!["maswadda"]!["command"]);
        Assert.Equal("T0K", (string?)stdio["mcpServers"]!["maswadda"]!["env"]![McpClientConfig.TokenVariable]);

        IReadOnlyList<McpExternalServerSettings> parsed = McpClientConfig.ParseServers(McpClientConfig.ForClaudeCode("http://127.0.0.1:1/mcp", "abc"));
        Assert.Equal(("maswadda", McpExternalTransport.Http, "abc"), (parsed[0].Name, parsed[0].Transport, parsed[0].BearerToken));
    }

    [Fact]
    public void WorkbenchInput_AcceptsCommandsUrlsAndPastedJson()
    {
        IReadOnlyList<McpExternalServerSettings> command = McpWorkbenchViewModel.ParseServerInput(
            "npx -y @modelcontextprotocol/server-filesystem \"C:\\My Notes\"", null, null, ["server-filesystem"]);
        IReadOnlyList<McpExternalServerSettings> url = McpWorkbenchViewModel.ParseServerInput("https://mcp.example.com/mcp", "remote", "tok", []);
        IReadOnlyList<McpExternalServerSettings> json = McpWorkbenchViewModel.ParseServerInput(
            """{"mcpServers":{"git":{"command":"uvx","args":["mcp-server-git"],"env":{"A":"1"}},"web":{"type":"http","url":"https://x.dev/mcp"}}}""", null, null, ["git"]);

        McpExternalServerSettings fs = Assert.Single(command);
        Assert.Equal(("npx", "server-filesystem-2"), (fs.Command, fs.Name));
        Assert.Equal(["-y", "@modelcontextprotocol/server-filesystem", "C:\\My Notes"], fs.Arguments);
        Assert.Equal((McpExternalTransport.Http, "remote", "tok"), (url[0].Transport, url[0].Name, url[0].BearerToken));
        Assert.Equal(["git-2", "web"], json.Select(s => s.Name));
        Assert.Equal("1", json[0].Environment["A"]);
        Assert.Contains("\"path\": \"\"", McpWorkbenchViewModel.ArgumentSkeleton("""{"type":"object","properties":{"depth":{"type":"integer"},"path":{"type":"string"}},"required":["path"]}"""));
    }
}
