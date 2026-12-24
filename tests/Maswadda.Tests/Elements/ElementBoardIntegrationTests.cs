using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>
/// The element framework on a real SQLite board: old boards with every legacy element type open without data loss
/// and persist the new type on the next save; actions, reactions and the element host work end to end.
/// </summary>
[Trait("Category", "Infrastructure")]
public sealed class ElementBoardIntegrationTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaElementBoardTests_{Guid.NewGuid():N}");
    private readonly MaswaddaStorageOptions _options;
    private readonly FakeDateTimeProvider _clock = new();

    public ElementBoardIntegrationTests()
    {
        Directory.CreateDirectory(_tempRoot);
        _options = new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        for (int attempt = 0; attempt < 5 && Directory.Exists(_tempRoot); attempt++)
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }

    [Fact]
    public async Task OldBoard_WithEveryLegacyType_OpensWithoutDataLoss_AndPersistsTheNewTypeOnNextSave()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        (BoardViewModel board, BoardWorkspaceService workspace, ICanvasItemRepository items) = CreateBoard(sp);
        Board pad = await workspace.CreateBoardAsync("Old Pad");

        // Fixtures written exactly as older versions stored them (legacy integer types 14-17).
        CanvasItem markdown = Legacy(pad.Id, CanvasItemType.Markdown, "Spec", "# Title\n- item");
        CanvasItem section = Legacy(pad.Id, CanvasItemType.SectionHeader, "Group", "Group related cards", border: "#6366F1");
        CanvasItem callout = Legacy(pad.Id, CanvasItemType.Callout, "Heads up", "Careful here", border: "#F59E0B", background: "#FEF3C7");
        CanvasItem browser = Legacy(pad.Id, CanvasItemType.EmbedBrowser, "Docs", "https://example.com/docs");
        foreach (CanvasItem legacy in new[] { markdown, section, callout, browser })
        {
            await items.SaveAsync(legacy);
        }

        Assert.Equal(14, await ReadStoredTypeAsync(markdown.Id));
        Assert.Equal(15, await ReadStoredTypeAsync(section.Id));
        Assert.Equal(16, await ReadStoredTypeAsync(callout.Id));
        Assert.Equal(17, await ReadStoredTypeAsync(browser.Id));

        BoardSnapshot? snapshot = await workspace.LoadBoardAsync(pad.Id);
        Assert.NotNull(snapshot);
        board.LoadSnapshot(snapshot);

        CodeElementViewModel md = Assert.IsType<CodeElementViewModel>(board.Items.Single(i => i.Id == markdown.Id));
        Assert.Equal("markdown", md.CodeLanguage);
        Assert.Equal("# Title\n- item", md.TextContent);
        Assert.Equal("Spec", md.Title);
        Assert.Equal(15, md.FontSize);
        Assert.True(md.IsTask);

        FrameElementViewModel frame = Assert.IsType<FrameElementViewModel>(board.Items.Single(i => i.Id == section.Id));
        Assert.Equal("Group related cards", frame.FrameDescription);
        Assert.Equal("#6366F1", frame.BorderColor);

        TextElementViewModel text = Assert.IsType<TextElementViewModel>(board.Items.Single(i => i.Id == callout.Id));
        Assert.Equal("Careful here", text.TextContent);
        Assert.Equal("#FEF3C7", text.BackgroundColor);
        Assert.Equal("#000000", text.EffectiveTextColor);

        LinkElementViewModel link = Assert.IsType<LinkElementViewModel>(board.Items.Single(i => i.Id == browser.Id));
        Assert.Equal("https://example.com/docs", link.Url);

        // Opening does not rewrite anything; the next save of each card persists its new type.
        Assert.Equal(14, await ReadStoredTypeAsync(markdown.Id));
        await board.SaveMovedItemsAsync(board.Items.ToList());

        Assert.Equal((int)CanvasItemType.Code, await ReadStoredTypeAsync(markdown.Id));
        Assert.Equal((int)CanvasItemType.Frame, await ReadStoredTypeAsync(section.Id));
        Assert.Equal((int)CanvasItemType.Text, await ReadStoredTypeAsync(callout.Id));
        Assert.Equal((int)CanvasItemType.Link, await ReadStoredTypeAsync(browser.Id));

        CanvasItem? reloaded = await items.GetByIdAsync(markdown.Id);
        Assert.NotNull(reloaded);
        Assert.Equal("# Title\n- item", reloaded.TextContent);
        Assert.Equal("markdown", reloaded.CodeLanguage);
    }

    [Fact]
    public async Task TextSave_ThroughTheElementHost_AlsoPersistsTheMigratedType()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        (BoardViewModel board, BoardWorkspaceService workspace, ICanvasItemRepository items) = CreateBoard(sp);
        Board pad = await workspace.CreateBoardAsync("Pad");
        CanvasItem browser = Legacy(pad.Id, CanvasItemType.EmbedBrowser, "Site", "https://a.example");
        await items.SaveAsync(browser);

        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        CanvasItemViewModel vm = board.Items.Single();
        vm.TextContent = "https://b.example";
        await vm.CommitEditsAsync();

        CanvasItem? stored = await items.GetByIdAsync(browser.Id);
        Assert.Equal("https://b.example", stored!.TextContent);
        Assert.Equal((int)CanvasItemType.Link, await ReadStoredTypeAsync(browser.Id));
    }

    [Fact]
    public async Task Reactions_AreSavedAndReloaded_WithTheCard()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        (BoardViewModel board, BoardWorkspaceService workspace, _) = CreateBoard(sp);
        Board pad = await workspace.CreateBoardAsync("Pad");
        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);

        CanvasItemViewModel? note = await board.CreateTextNoteAtAsync(0, 0, enterEditMode: false, initialText: "Hello");
        Assert.NotNull(note);
        await ((AsyncRelayCommand)note.AddReactionCommand).ExecuteAsync("🔥");
        await ((AsyncRelayCommand)note.AddReactionCommand).ExecuteAsync("🔥");
        await ((AsyncRelayCommand)note.AddReactionCommand).ExecuteAsync("👍");

        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        CanvasItemViewModel reloaded = board.Items.Single();
        Assert.Equal(2, reloaded.Reactions.Count);
        Assert.Equal(new CardReaction("🔥", 2), reloaded.Reactions[0]);
        Assert.True(reloaded.ShowReactionStrip);
    }

    [Fact]
    public async Task Actions_BaseSuppliesCommonOnes_AndElementsAppendTheirOwn()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        (BoardViewModel board, BoardWorkspaceService workspace, ICanvasItemRepository items) = CreateBoard(sp);
        Board pad = await workspace.CreateBoardAsync("Pad");
        string wav = Path.Combine(_tempRoot, "voice.wav");
        string png = Path.Combine(_tempRoot, "photo.png");
        string pdf = Path.Combine(_tempRoot, "doc.pdf");
        await File.WriteAllBytesAsync(pdf, [1, 2, 3, 4]);
        await File.WriteAllBytesAsync(wav, [1, 2, 3, 4]);
        await File.WriteAllBytesAsync(png, [1, 2, 3, 4]);

        await items.SaveAsync(Item(pad.Id, CanvasItemType.Text, "Note", "hello"));
        await items.SaveAsync(Item(pad.Id, CanvasItemType.Code, "Code", "x"));
        await items.SaveAsync(Item(pad.Id, CanvasItemType.BulletList, "List", "a\nb"));
        await items.SaveAsync(Item(pad.Id, CanvasItemType.Audio, "Voice", null, filePath: wav));
        await items.SaveAsync(Item(pad.Id, CanvasItemType.Image, "Photo", null, filePath: png));
        await items.SaveAsync(Item(pad.Id, CanvasItemType.Pdf, "Doc", null, filePath: pdf));
        await items.SaveAsync(Item(pad.Id, CanvasItemType.FolderShortcut, "Temp", _tempRoot, filePath: _tempRoot));
        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        ElementActionContext context = board.CreateActionContext();

        string[] common = ["card.rename", "card.fold", "card.task", "card.react", "card.connect", "format.border", "format.textColor", "format.background", "card.front", "card.back", "card.delete"];
        foreach (CanvasItemViewModel vm in board.Items)
        {
            IReadOnlyList<string> ids = vm.GetActions(context).Select(a => a.Id).ToList();
            Assert.All(common, id => Assert.Contains(id, ids));
            Assert.Equal("card.delete", ids[^1]);
        }

        IReadOnlyList<string> Ids(CanvasItemType type) => board.Items.Single(i => i.ItemType == type).GetActions(context).Select(a => a.Id).ToList();

        Assert.Contains("text.stylePreset", Ids(CanvasItemType.Text));
        Assert.Contains("ai.translate", Ids(CanvasItemType.Text));
        Assert.Contains("ai.speak", Ids(CanvasItemType.Text));
        Assert.Contains("card.minimal", Ids(CanvasItemType.Text));
        Assert.Contains("code.lineNumbers", Ids(CanvasItemType.Code));
        Assert.Contains("code.verifySyntax", Ids(CanvasItemType.Code));
        Assert.DoesNotContain("card.direction", Ids(CanvasItemType.Code));
        Assert.Contains("bullets.marker", Ids(CanvasItemType.BulletList));
        Assert.Contains("audio.transcribe", Ids(CanvasItemType.Audio));
        Assert.Contains("audio.splitSilence", Ids(CanvasItemType.Audio));
        Assert.Contains("card.reveal", Ids(CanvasItemType.Audio));
        Assert.Contains("ai.ocr", Ids(CanvasItemType.Image));
        Assert.DoesNotContain("ai.ocr", Ids(CanvasItemType.Pdf));
        Assert.Contains("card.preview", Ids(CanvasItemType.Pdf));
        Assert.Contains("card.openExternal", Ids(CanvasItemType.Pdf));

        ActionDescriptor vision = board.Items.Single(i => i.ItemType == CanvasItemType.Image).GetActions(context).Single(a => a.Id == "image.vision");
        Assert.Equal(4, vision.Children.Count);
        Assert.True(vision.RequiresAi);

        // Folders exist on disk as directories, so open/reveal are offered and the primary action opens the folder.
        CanvasItemViewModel folder = board.Items.Single(i => i.ItemType == CanvasItemType.FolderShortcut);
        Assert.True(folder.HasFileOnDisk);
        Assert.Equal("card.openExternal", folder.GetPrimaryAction(context)?.Id);

        // "Open in Terminal" (integrated terminal) is in the folder's context menu and on its body; other cards lack it.
        ActionDescriptor terminal = folder.GetActions(context, ActionPlacement.ContextMenu).Single(a => a.Id == "folder.openTerminal");
        Assert.NotNull(terminal.Command);
        Assert.True(Assert.IsAssignableFrom<ShortcutElementViewModel>(folder).CanOpenInTerminal);
        Assert.DoesNotContain("folder.openTerminal", Ids(CanvasItemType.Text));

        // P's staged writer adds "Write Code for This Task…" to task cards and folders through the card-action hook.
        CanvasItemViewModel? opened = null;
        board.CardActionProviders.Add(new Maswadda.App.StagedWriting.StagedWriterCardActions(card => opened = card));
        foreach (CanvasItemType type in new[] { CanvasItemType.Text, CanvasItemType.Code, CanvasItemType.BulletList, CanvasItemType.FolderShortcut })
        {
            Assert.Contains(Maswadda.App.StagedWriting.StagedWriterCardActions.WriteCodeActionId, Ids(type));
        }

        Assert.DoesNotContain(Maswadda.App.StagedWriting.StagedWriterCardActions.WriteCodeActionId, Ids(CanvasItemType.Image));
        ActionDescriptor write = board.Items.Single(i => i.ItemType == CanvasItemType.Code).GetActions(context, ActionPlacement.ContextMenu)
            .Single(a => a.Id == Maswadda.App.StagedWriting.StagedWriterCardActions.WriteCodeActionId);
        write.Command!.Execute(null);
        Assert.Equal(CanvasItemType.Code, opened?.ItemType);

        // The React action offers quick picks plus "More…".
        ActionDescriptor react = board.Items[0].GetActions(context).Single(a => a.Id == "card.react");
        Assert.True((react.Placement & ActionPlacement.Popover) != 0);
        Assert.Equal(CanvasItemViewModel.QuickReactions.Count + 1, react.Children.Count);
    }

    [Fact]
    public async Task ElementHost_FoldsAndSelects_AndConnectionsFollowTheFoldedHeight()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        (BoardViewModel board, BoardWorkspaceService workspace, ICanvasItemRepository items) = CreateBoard(sp);
        Board pad = await workspace.CreateBoardAsync("Pad");
        await items.SaveAsync(Item(pad.Id, CanvasItemType.Text, "A", "a"));
        board.LoadSnapshot((await workspace.LoadBoardAsync(pad.Id))!);
        CanvasItemViewModel card = board.Items.Single();
        IElementHost host = board;

        host.SelectElement(card);
        Assert.Same(card, board.PrimarySelectedItem);

        await host.ToggleElementFoldAsync(card);
        Assert.True(card.IsCollapsed);
        Assert.True((await items.GetByIdAsync(card.Id))!.IsCollapsed);

        // The chrome's title uses the shared InlineRename behaviour bound to the host's rename commands.
        host.BeginRenameItemCommand.Execute(card);
        Assert.True(card.IsRenamingTitle);
        card.Title = "Draft";
        host.CancelRenameItemCommand.Execute(card);
        Assert.False(card.IsRenamingTitle);
        Assert.Equal("A", card.Title);

        CanvasItemViewModel other = Assert.IsType<TextElementViewModel>(ElementRegistry.Default.CreateViewModel(
            Item(pad.Id, CanvasItemType.Text, "B", "b", x: 0, y: 600),
            new ElementServices(new FakeVaultStorageService(_tempRoot), new InlineUiDeliveryBus(), new RecordingNotificationCenter(), NullLogger.Instance)));
        using ConnectionViewModel connection = new(CanvasConnection.Create(pad.Id, card.Id, other.Id, _clock.UtcNow), card, other);
        Assert.Equal(card.Y + card.EffectiveHeight, connection.StartPoint.Y);
        other.Dispose();
    }

    private (BoardViewModel Board, BoardWorkspaceService Workspace, ICanvasItemRepository Items) CreateBoard(ServiceProvider sp)
    {
        IVaultStorageService vault = sp.GetRequiredService<IVaultStorageService>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();
        IConnectionRepository connRepo = sp.GetRequiredService<IConnectionRepository>();
        IBoardRepository boardRepo = sp.GetRequiredService<IBoardRepository>();
        IOperationTracker ops = sp.GetRequiredService<IOperationTracker>();
        var bus = new InlineUiDeliveryBus();
        var notifications = new RecordingNotificationCenter();
        var settings = new InMemorySettingsService();
        var shell = new FakeShellLauncher();
        var clipboard = new FakeClipboardPort();

        BoardWorkspaceService workspace = new(boardRepo, itemRepo, connRepo, vault, _clock, NullLogger<BoardWorkspaceService>.Instance, ops);
        ItemCaptureService capture = new(itemRepo, connRepo, vault, clipboard, _clock, NullLogger<ItemCaptureService>.Instance, ops);
        SpatialSelectionService selection = new(itemRepo, connRepo, vault, _clock, ops);
        var preview = new QuickPreviewViewModel(new QuickPreviewResolver(vault), shell, settings, bus, notifications, NullLogger<QuickPreviewViewModel>.Instance);
        var board = new BoardViewModel(workspace, capture, selection, vault, shell, _clock, settings, ops, bus, notifications, preview, NullLogger<BoardViewModel>.Instance);
        return (board, workspace, itemRepo);
    }

    private async Task<ServiceProvider> BuildProviderAsync()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(_options);
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }

    private async Task<long> ReadStoredTypeAsync(Guid itemId)
    {
        await using var connection = new SqliteConnection($"Data Source={_options.DatabasePath}");
        await connection.OpenAsync();
        await using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT item_type FROM canvas_items WHERE id = @id;";
        cmd.Parameters.AddWithValue("@id", itemId.ToString("D"));
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private CanvasItem Legacy(Guid boardId, CanvasItemType type, string title, string text, string? border = null, string? background = null) =>
        CanvasItem.Create(boardId, type, title, CanvasRect.Create(40, 40, 320, 200), StorageMode.Inline, _clock.UtcNow,
            textContent: text, zIndex: 2, borderColor: border, backgroundColor: background, fontSize: 15, isTask: true);

    private CanvasItem Item(Guid boardId, CanvasItemType type, string title, string? text, string? filePath = null, double x = 0, double y = 0) =>
        CanvasItem.Create(boardId, type, title, CanvasRect.Create(x, y, 300, 200),
            filePath is null ? StorageMode.Inline : StorageMode.ExternalLinked, _clock.UtcNow, textContent: text, filePath: filePath);
}
