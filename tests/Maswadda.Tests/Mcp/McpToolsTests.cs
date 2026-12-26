using System.Text.Json.Nodes;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Xunit;

namespace Maswadda.Tests.Mcp;

[Trait("Category", "Mcp")]
public sealed class McpToolsTests
{
    private static readonly AppSettings NoConfirm = AppSettings.Default with { McpConfirmWriteTools = false };

    private static async Task<JsonNode> CallAsync(McpToolCatalog catalog, string tool, object args)
    {
        McpToolResult result = await catalog.InvokeAsync(tool, McpTestContext.Args(args), McpCallContext.External);
        Assert.False(result.IsError, result.Content);
        return McpTestContext.Json(result);
    }

    private static Task<McpToolResult> TryAsync(McpToolCatalog catalog, string tool, object args) =>
        catalog.InvokeAsync(tool, McpTestContext.Args(args), McpCallContext.External);

    [Fact]
    public void Defaults_KeepTheServerOffAndAskBeforeEveryWrite()
    {
        Assert.False(AppSettings.Default.McpServerStartWithApp);
        Assert.True(AppSettings.Default.McpConfirmWriteTools);
        Assert.Null(AppSettings.Default.McpServerToken);
    }

    [Fact]
    public void Catalog_ServesTwelveDeduplicatedTools()
    {
        McpToolCatalog catalog = new McpTestContext().Catalog();

        Assert.Equal(
        [
            "maswadda_audio_transcribe", "maswadda_board_export", "maswadda_board_tree", "maswadda_card_upsert", "maswadda_graph_connect",
            "maswadda_media_ocr", "maswadda_media_process", "maswadda_model", "maswadda_repo_command", "maswadda_search_boards", "maswadda_status",
            "maswadda_text_utils"
        ], catalog.Tools.Select(t => t.Name));
        Assert.Equal(["maswadda_card_upsert", "maswadda_graph_connect", "maswadda_media_process", "maswadda_repo_command"],
            catalog.Tools.Where(t => t.Access == McpToolAccess.Write).Select(t => t.Name));
        Assert.All(catalog.Tools, t => Assert.Equal("object", (string?)t.InputSchema["type"]));
        Assert.Equal(Maswadda.Application.Services.Extras.TextUtilsTool.ToolDescription, catalog.Find("maswadda_text_utils")!.Description);
    }

    [Fact]
    public async Task BoardTree_ListsBoardsAndTheOpenBoardsCards()
    {
        var context = new McpTestContext();
        Board board = await context.AddBoardAsync("Plan");
        await context.AddBoardAsync("Other", open: false);
        CanvasItem note = await context.AddCardAsync(board, CanvasItemType.Text, "Idea", new string('x', 400));
        CanvasItem secret = await context.AddCardAsync(board, CanvasItemType.Secret, "API key", "sk-123");
        await context.Connections.SaveAsync(CanvasConnection.Create(board.Id, note.Id, secret.Id, context.Clock.UtcNow, "uses"));

        JsonNode tree = await CallAsync(context.Catalog(), "maswadda_board_tree", new { });

        Assert.Equal(2, tree["boards"]!.AsArray().Count);
        Assert.True((bool)tree["boards"]!.AsArray().Single(b => (string?)b!["title"] == "Plan")!["is_open"]!);
        JsonArray cards = tree["board"]!["cards"]!.AsArray();
        Assert.Equal(2, cards.Count);
        Assert.EndsWith("…", (string?)cards.Single(c => (string?)c!["title"] == "Idea")!["text"]);
        Assert.Null(cards.Single(c => (string?)c!["type"] == "secret")!["text"]);
        Assert.Equal("uses", (string?)tree["board"]!["connections"]![0]!["label"]);
    }

    [Fact]
    public async Task CardUpsert_CreatesUpdatesMovesAndMarksTasks()
    {
        var context = new McpTestContext(NoConfirm);
        Board board = await context.AddBoardAsync();
        await context.AddCardAsync(board, CanvasItemType.Text, "Existing", x: 100, y: 50);
        McpToolCatalog catalog = context.Catalog();

        JsonNode created = await CallAsync(catalog, "maswadda_card_upsert", new { type = "markdown", title = "Spec", text = "# Hello" });
        Guid id = Guid.Parse((string)created["card"]!["id"]!);
        Assert.True((bool)created["created"]!);
        CanvasItem card = (await context.Items.GetByIdAsync(id))!;
        Assert.Equal((CanvasItemType.Code, "markdown"), (card.ItemType, card.CodeLanguage));
        Assert.Equal(420, card.Bounds.X);

        await CallAsync(catalog, "maswadda_card_upsert", new { card_id = id, x = 10.0, y = 20.0, task_done = true, accent_color = "#112233", right_to_left = true });
        card = (await context.Items.GetByIdAsync(id))!;
        Assert.Equal((10.0, 20.0), (card.Bounds.X, card.Bounds.Y));
        Assert.True(card.IsTask && card.IsTaskDone);
        Assert.Equal(("#112233", ItemTextAlignment.Right), (card.AccentColor, card.TextAlignment));
        Assert.Contains(context.Bus.Posted, m => m is BoardContentChangedMessage changed && changed.BoardId == board.Id);
    }

    [Fact]
    public async Task CardUpsert_OnAnAutoCodeCard_ChangesItsLanguageWithTheText()
    {
        var context = new McpTestContext(NoConfirm);
        CanvasItem card = await context.AddCardAsync(await context.AddBoardAsync(), CanvasItemType.Code, "Code");
        AutoCodeLanguage.Set(card, "python", DateTimeOffset.UtcNow);
        await context.Items.SaveAsync(card);

        await CallAsync(context.Catalog(), "maswadda_card_upsert", new { card_id = card.Id, text = "SELECT id FROM users WHERE id = 1" });
        card = (await context.Items.GetByIdAsync(card.Id))!;
        Assert.Equal(("sql", true), (card.CodeLanguage, AutoCodeLanguage.IsOn(card)));
    }

    [Fact]
    public async Task CardUpsert_AsksFirstAndShowsWhatWillChange()
    {
        var prompt = new FakeConfirmationPrompt(false);
        var context = new McpTestContext(prompt: prompt);
        await context.AddBoardAsync();

        McpToolResult result = await TryAsync(context.Catalog(), "maswadda_card_upsert", new { type = "text", title = "Hello", text = "world" });

        Assert.Equal(McpToolErrorCode.PermissionDenied, result.ErrorCode);
        Assert.Contains("Create a Text card 'Hello': world", Assert.Single(prompt.Asked));
        Assert.Empty(await context.Items.GetByBoardIdAsync(context.Active.ActiveBoardId!.Value));
    }

    [Fact]
    public async Task CardUpsert_ValidatesKindsAndFiles()
    {
        var context = new McpTestContext(NoConfirm);
        await context.AddBoardAsync();
        McpToolCatalog catalog = context.Catalog();

        Assert.Equal(McpToolErrorCode.InvalidArguments, (await TryAsync(catalog, "maswadda_card_upsert", new { title = "x" })).ErrorCode);
        Assert.Contains("does not exist", (await TryAsync(catalog, "maswadda_card_upsert", new { type = "image", file_path = "C:\\nope\\x.png" })).Message);
        Assert.Equal(McpToolErrorCode.InvalidArguments, (await TryAsync(catalog, "maswadda_card_upsert", new { type = "section_header" })).ErrorCode);
    }

    [Fact]
    public async Task GraphConnect_ConnectsOnceAndDisconnects()
    {
        var context = new McpTestContext(NoConfirm);
        Board board = await context.AddBoardAsync();
        CanvasItem a = await context.AddCardAsync(board, CanvasItemType.Text, "A");
        CanvasItem b = await context.AddCardAsync(board, CanvasItemType.Text, "B");
        McpToolCatalog catalog = context.Catalog();

        JsonNode first = await CallAsync(catalog, "maswadda_graph_connect", new { source_id = a.Id, target_id = b.Id, label = "then" });
        JsonNode second = await CallAsync(catalog, "maswadda_graph_connect", new { source_id = a.Id, target_id = b.Id });
        Assert.True((bool)first["created"]!);
        Assert.False((bool)second["created"]!);
        Assert.Single(await context.Connections.GetByBoardIdAsync(board.Id));
        Assert.Equal(McpToolErrorCode.InvalidArguments, (await TryAsync(catalog, "maswadda_graph_connect", new { source_id = a.Id, target_id = a.Id })).ErrorCode);

        await CallAsync(catalog, "maswadda_graph_connect", new { action = "disconnect", source_id = a.Id, target_id = b.Id });
        Assert.Empty(await context.Connections.GetByBoardIdAsync(board.Id));
    }

    [Fact]
    public async Task BoardExport_WritesTopologicalMarkdownAndASpec()
    {
        var context = new McpTestContext();
        Board board = await context.AddBoardAsync("Checkout");
        CanvasItem child = await context.AddCardAsync(board, CanvasItemType.TaskList, "Steps", "[ ] Write test\n[x] Design", x: 0, y: 0);
        CanvasItem root = await context.AddCardAsync(board, CanvasItemType.Text, "Goal", "Fix the defect", x: 0, y: 500);
        await context.AddCardAsync(board, CanvasItemType.Code, "Snippet", "var x = 1;", x: 600, y: 900);
        await context.AddCardAsync(board, CanvasItemType.Secret, "Token", "sk-secret", x: 900, y: 900);
        await context.Connections.SaveAsync(CanvasConnection.Create(board.Id, root.Id, child.Id, context.Clock.UtcNow));
        McpToolCatalog catalog = context.Catalog();

        string md = (await TryAsync(catalog, "maswadda_board_export", new { })).Content.Replace("\r", string.Empty, StringComparison.Ordinal);
        string spec = (await TryAsync(catalog, "maswadda_board_export", new { format = "spec" })).Content;

        Assert.StartsWith("# Checkout", md);
        Assert.True(md.IndexOf("## Goal", StringComparison.Ordinal) < md.IndexOf("### Steps", StringComparison.Ordinal), md);
        Assert.Contains("- [ ] Write test", md);
        Assert.Contains("```\nvar x = 1;\n```", md);
        Assert.DoesNotContain("sk-secret", md);
        Assert.Contains("## Requirements", spec);
        Assert.Contains("- Write test works and is covered by a test", spec);
    }

    [Fact]
    public async Task BoardExport_AddsMediaTextWhenAsked()
    {
        var context = new McpTestContext();
        Board board = await context.AddBoardAsync();
        await context.AddCardAsync(board, CanvasItemType.Image, "Whiteboard", filePath: context.WriteTempFile("wb.png"));

        McpToolResult result = await TryAsync(context.Catalog(), "maswadda_board_export", new { include_media_text = true });

        Assert.Contains("مرحبا OCR text", result.Content);
    }

    [Fact]
    public async Task SearchBoards_ReturnsHitsWithUrisAndHidesSecrets()
    {
        var context = new McpTestContext();
        Board board = await context.AddBoardAsync();
        CanvasItem hit = await context.AddCardAsync(board, CanvasItemType.Text, "Checkout defect", "the checkout fails");
        await context.AddCardAsync(board, CanvasItemType.Secret, "checkout token", "checkout-secret-value");

        JsonNode result = await CallAsync(context.Catalog(), "maswadda_search_boards", new { query = "checkout" });

        JsonArray hits = result["hits"]!.AsArray();
        Assert.Equal(2, hits.Count);
        Assert.Contains(hits, h => (string?)h!["uri"] == $"maswadda://board/{board.Id:D}/card/{hit.Id:D}");
        Assert.Null(hits.Single(h => (string?)h!["type"] == "secret")!["excerpt"]);
    }

    [Fact]
    public async Task MediaOcr_And_AudioTranscribe_UseThePorts()
    {
        var context = new McpTestContext();
        Board board = await context.AddBoardAsync();
        CanvasItem image = await context.AddCardAsync(board, CanvasItemType.Image, "Scan", filePath: context.WriteTempFile("scan.png"));
        CanvasItem audio = await context.AddCardAsync(board, CanvasItemType.Audio, "Memo", filePath: context.WriteTempFile("memo.wav"));
        McpToolCatalog catalog = context.Catalog();

        CanvasItem pdf = await context.AddCardAsync(board, CanvasItemType.Pdf, "Doc", filePath: context.WriteTempFile("doc.pdf"));
        Assert.Equal(McpToolErrorCode.InvalidArguments, (await TryAsync(catalog, "maswadda_media_ocr", new { card_id = pdf.Id })).ErrorCode);
        Assert.Equal("مرحبا OCR text", (string?)(await CallAsync(catalog, "maswadda_media_ocr", new { card_id = image.Id }))["text"]);
        Assert.Equal("voice note transcript", (string?)(await CallAsync(catalog, "maswadda_audio_transcribe", new { card_id = audio.Id }))["text"]);
        Assert.Equal(McpToolErrorCode.InvalidArguments, (await TryAsync(catalog, "maswadda_media_ocr", new { card_id = audio.Id })).ErrorCode);
        Assert.Equal(McpToolErrorCode.Unavailable, (await TryAsync(catalog, "maswadda_audio_transcribe", new { card_id = audio.Id, timestamps = true })).ErrorCode);
    }

    [Fact]
    public async Task Model_CoversGenerateChatSummarizeRewriteAndReportsMissingEmbedder()
    {
        var context = new McpTestContext();
        McpToolCatalog catalog = context.Catalog();

        Assert.Equal("reply to hi", (string?)(await CallAsync(catalog, "maswadda_model", new { mode = "generate", prompt = "hi" }))["text"]);
        JsonNode chat = await CallAsync(catalog, "maswadda_model", new
        {
            mode = "chat",
            think = true,
            messages = new[] { new { role = "user", content = "a" }, new { role = "assistant", content = "b" }, new { role = "user", content = "c" } }
        });
        Assert.Equal("reply to c", (string?)chat["message"]!["content"]);
        Assert.Contains("2|c|True", context.Fakes.Prompts);
        Assert.Equal("summary of 2 texts", (string?)(await CallAsync(catalog, "maswadda_model", new { mode = "summarize", texts = new[] { "x", "y" } }))["text"]);
        Assert.Equal("formal: hello", (string?)(await CallAsync(catalog, "maswadda_model", new { mode = "rewrite", prompt = "hello", instruction = "formal" }))["text"]);
        Assert.Equal(McpToolErrorCode.Unavailable, (await TryAsync(catalog, "maswadda_model", new { mode = "embed", texts = new[] { "x" } })).ErrorCode);
        Assert.Equal(McpToolErrorCode.InvalidArguments, (await TryAsync(catalog, "maswadda_model", new { mode = "chat", messages = new[] { new { role = "robot", content = "x" } } })).ErrorCode);
    }

    [Fact]
    public async Task Status_ListsToolsStatsAndNeverTheToken()
    {
        var context = new McpTestContext();
        context.Monitor.SetServerStatus(new McpServerStatus(true, "http://127.0.0.1:47615/mcp", "maswadda-mcp-47615", null, 12, DateTimeOffset.UtcNow, null));
        context.Monitor.RecordRefusal(401, "missing token");
        McpToolCatalog catalog = context.Catalog();
        await catalog.InvokeAsync("maswadda_board_tree", null, McpCallContext.External);

        McpToolResult result = await catalog.InvokeAsync("maswadda_status", null, McpCallContext.External);

        JsonNode json = McpTestContext.Json(result);
        Assert.True((bool)json["server"]!["running"]!);
        Assert.Equal(12, json["tools"]!.AsArray().Count);
        Assert.Equal(1, (int)json["tools"]!.AsArray().Single(t => (string?)t!["name"] == "maswadda_board_tree")!["calls"]!);
        Assert.Equal(401, (int)json["server"]!["refusals"]![0]!["status"]!);
        Assert.DoesNotContain("token\":\"", result.Content);
    }

    [Fact]
    public async Task RepoCommand_IsLimitedToPinnedFoldersAndAllowedPrograms()
    {
        var context = new McpTestContext(NoConfirm);
        Board board = await context.AddBoardAsync();
        string repo = Directory.CreateDirectory(Path.Combine(context.VaultRoot, "repo", "src")).Parent!.FullName;
        CanvasItem pin = await context.AddCardAsync(board, CanvasItemType.FolderShortcut, "Repo", filePath: repo);
        McpToolCatalog catalog = context.Catalog();

        JsonNode byCard = await CallAsync(catalog, "maswadda_repo_command", new { folder = pin.Id.ToString(), command = "git status" });
        await CallAsync(catalog, "maswadda_repo_command", new { folder = Path.Combine(repo, "src"), command = "dotnet build", timeout_seconds = 3000 });
        Assert.Equal(0, (int)byCard["exit_code"]!);
        Assert.Equal(repo, context.Runner.Calls[0].Folder);
        Assert.Equal(Path.Combine(repo, "src"), context.Runner.Calls[1].Folder);
        Assert.Equal(TimeSpan.FromSeconds(120), context.Runner.Calls[1].Timeout);

        Assert.Equal(McpToolErrorCode.PermissionDenied, (await TryAsync(catalog, "maswadda_repo_command", new { folder = Path.GetTempPath(), command = "git status" })).ErrorCode);
        Assert.Equal(McpToolErrorCode.PermissionDenied, (await TryAsync(catalog, "maswadda_repo_command", new { folder = repo, command = "powershell -c rm" })).ErrorCode);
        Assert.Equal(2, context.Runner.Calls.Count);
    }

    [Fact]
    public async Task RepoCommand_NeverRunsUnattended()
    {
        var prompt = new FakeConfirmationPrompt(false);
        var context = new McpTestContext(prompt: prompt);
        Board board = await context.AddBoardAsync();
        string repo = Directory.CreateDirectory(Path.Combine(context.VaultRoot, "repo2")).FullName;
        await context.AddCardAsync(board, CanvasItemType.FolderShortcut, "Repo", filePath: repo);

        McpToolResult result = await TryAsync(context.Catalog(), "maswadda_repo_command", new { folder = repo, command = "git log -3" });

        Assert.Equal(McpToolErrorCode.PermissionDenied, result.ErrorCode);
        Assert.Contains("git log -3", Assert.Single(prompt.Asked));
        Assert.Empty(context.Runner.Calls);
    }

    [Fact]
    public async Task MediaProcess_WritesANewVaultFileAndAddsAConnectedCard()
    {
        var context = new McpTestContext(NoConfirm);
        Board board = await context.AddBoardAsync();
        CanvasItem image = await context.AddCardAsync(board, CanvasItemType.Image, "Diagram", filePath: context.WriteTempFile("diagram.png"));
        McpToolCatalog catalog = context.Catalog();

        JsonNode result = await CallAsync(catalog, "maswadda_media_process", new { card_id = image.Id, operation = "image_invert" });

        string relative = (string)result["vault_path"]!;
        Assert.StartsWith(board.Id.ToString("D"), relative);
        Assert.True(File.Exists(context.Vault.ResolveAbsolutePath(relative)));
        CanvasItem created = (await context.Items.GetByIdAsync(Guid.Parse((string)result["new_card_id"]!)))!;
        Assert.Equal((CanvasItemType.Image, StorageMode.VaultManaged), (created.ItemType, created.StorageMode));
        Assert.Single(await context.Connections.GetByBoardIdAsync(board.Id));

        McpToolResult wrongKind = await TryAsync(catalog, "maswadda_media_process", new { card_id = image.Id, operation = "audio_trim_silence" });
        Assert.Equal(McpToolErrorCode.InvalidArguments, wrongKind.ErrorCode);
        Assert.Equal(McpToolErrorCode.NotFound, (await TryAsync(catalog, "maswadda_media_process", new { card_id = Guid.NewGuid(), operation = "image_invert" })).ErrorCode);
    }

    [Fact]
    public async Task MediaProcess_WritesNeedConfirmationButMeasuringDoesNot()
    {
        var prompt = new FakeConfirmationPrompt(false);
        var context = new McpTestContext(prompt: prompt);
        Board board = await context.AddBoardAsync();
        CanvasItem image = await context.AddCardAsync(board, CanvasItemType.Image, "Scan", filePath: context.WriteTempFile("scan2.png"));
        CanvasItem audio = await context.AddCardAsync(board, CanvasItemType.Audio, "Memo", filePath: context.WriteTempFile("memo3.wav"));
        McpToolCatalog catalog = context.Catalog();

        McpToolResult denied = await TryAsync(catalog, "maswadda_media_process", new { card_id = image.Id, operation = "image_compact" });
        McpToolResult measure = await TryAsync(catalog, "maswadda_media_process", new { card_id = audio.Id, operation = "audio_measure" });

        Assert.Equal(McpToolErrorCode.PermissionDenied, denied.ErrorCode);
        Assert.Single(prompt.Asked);
        Assert.NotEqual(McpToolErrorCode.PermissionDenied, measure.ErrorCode);
    }

    [Fact]
    public async Task TextUtils_RepairsLocatesRomanizesAndNormalizes()
    {
        var context = new McpTestContext();
        Board board = await context.AddBoardAsync();
        CanvasItem card = await context.AddCardAsync(board, CanvasItemType.Text, "Greeting", "the quick brown fox jumps over the lazy dog");
        CanvasItem secret = await context.AddCardAsync(board, CanvasItemType.Secret, "Key", "sk");
        McpToolCatalog catalog = context.Catalog();

        JsonNode json = await CallAsync(catalog, "maswadda_text_utils", new { operation = "json_repair", text = "{\"a\":1,}", indent = false });
        JsonNode located = await CallAsync(catalog, "maswadda_text_utils", new { operation = "fuzzy_locate", card_id = card.Id, query = "brwn fox" });
        JsonNode romanized = await CallAsync(catalog, "maswadda_text_utils", new { operation = "romanize", text = "مرحبا" });
        JsonNode normalized = await CallAsync(catalog, "maswadda_text_utils", new { operation = "normalize", text = "a\u200Bb" });

        Assert.Equal(1, (int)JsonNode.Parse((string)json["text"]!)!["a"]!);
        Assert.Equal("brown fox", (string?)located["match"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)romanized["text"]));
        Assert.Equal("ab", (string?)normalized["text"]);

        Assert.Equal(McpToolErrorCode.InvalidArguments, (await TryAsync(catalog, "maswadda_text_utils", new { operation = "fuzzy_locate", text = "x" })).ErrorCode);
        Assert.Equal(McpToolErrorCode.PermissionDenied, (await TryAsync(catalog, "maswadda_text_utils", new { operation = "normalize", card_id = secret.Id })).ErrorCode);
    }
}
