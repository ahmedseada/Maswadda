using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Storage;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Infrastructure;

[Trait("Category", "Infrastructure")]
public sealed class SqlitePersistenceIntegrationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly MaswaddaStorageOptions _options;

    public SqlitePersistenceIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaInfraTests_{Guid.NewGuid():N}");
        _options = new MaswaddaStorageOptions
        {
            DataDirectory = _tempRoot
        };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();

        if (!Directory.Exists(_tempRoot))
        {
            return;
        }

        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 2)
            {
                Thread.Sleep(50);
            }
        }
    }

    [Fact]
    public async Task BoardAndItemsRoundTrip_FreshServiceProviderRestoresExactBoundsZIndexAndViewport()
    {
        Guid boardId;
        Guid item1Id;
        Guid item2Id;

        await using (ServiceProvider sp1 = await BuildInitializedProviderAsync())
        {
            BoardWorkspaceService workspace = sp1.GetRequiredService<BoardWorkspaceService>();
            ICanvasItemRepository itemRepo = sp1.GetRequiredService<ICanvasItemRepository>();

            Board board = await workspace.CreateBoardAsync("Spatial Board", "Persistence verification");
            boardId = board.Id;

            await workspace.SaveViewportAsync(boardId, ViewportState.Create(-412.75, 288.25, 1.85));
            await workspace.SetGridSnapAsync(boardId, true);

            DateTimeOffset now = DateTimeOffset.UtcNow;
            CanvasItem textCard = CanvasItem.Create(
                boardId,
                CanvasItemType.Text,
                "Design Note",
                CanvasRect.Create(123.5, -45.25, 310.5, 185.75),
                StorageMode.Inline,
                now,
                textContent: "Exact coordinate test",
                zIndex: 7,
                accentColor: "#FFB300");

            CanvasItem imageCard = CanvasItem.Create(
                boardId,
                CanvasItemType.Image,
                "Wireframe",
                CanvasRect.Create(-300.0, 512.125, 420.0, 290.5),
                StorageMode.VaultManaged,
                now.AddSeconds(1),
                textContent: "Caption under image",
                filePath: $"{boardId:D}/wireframe.png",
                originalFileName: "wireframe.png",
                mimeType: "image/png",
                fileSizeBytes: 2048,
                zIndex: 12);

            await itemRepo.SaveAsync(textCard);
            await itemRepo.SaveAsync(imageCard);
            item1Id = textCard.Id;
            item2Id = imageCard.Id;
        }

        // Clear pools and reload from a completely fresh ServiceProvider instance.
        SqliteConnection.ClearAllPools();

        await using (ServiceProvider sp2 = await BuildInitializedProviderAsync())
        {
            BoardWorkspaceService workspace = sp2.GetRequiredService<BoardWorkspaceService>();
            BoardSnapshot? snapshot = await workspace.LoadBoardAsync(boardId);

            Assert.NotNull(snapshot);
            Assert.Equal("Spatial Board", snapshot.Board.Title);
            Assert.Equal("Persistence verification", snapshot.Board.Description);
            Assert.True(snapshot.Board.IsGridSnapEnabled);
            Assert.Equal(-412.75, snapshot.Board.Viewport.PanX);
            Assert.Equal(288.25, snapshot.Board.Viewport.PanY);
            Assert.Equal(1.85, snapshot.Board.Viewport.Zoom);

            Assert.Equal(2, snapshot.Items.Count);
            CanvasItem reloaded1 = Assert.Single(snapshot.Items, i => i.Id == item1Id);
            Assert.Equal(123.5, reloaded1.Bounds.X);
            Assert.Equal(-45.25, reloaded1.Bounds.Y);
            Assert.Equal(310.5, reloaded1.Bounds.Width);
            Assert.Equal(185.75, reloaded1.Bounds.Height);
            Assert.Equal(7, reloaded1.ZIndex);
            Assert.Equal("#FFB300", reloaded1.AccentColor);
            Assert.Equal("Exact coordinate test", reloaded1.TextContent);

            CanvasItem reloaded2 = Assert.Single(snapshot.Items, i => i.Id == item2Id);
            Assert.Equal(-300.0, reloaded2.Bounds.X);
            Assert.Equal(512.125, reloaded2.Bounds.Y);
            Assert.Equal(420.0, reloaded2.Bounds.Width);
            Assert.Equal(290.5, reloaded2.Bounds.Height);
            Assert.Equal(12, reloaded2.ZIndex);
            Assert.Equal("Caption under image", reloaded2.TextContent);
            Assert.Equal(StorageMode.VaultManaged, reloaded2.StorageMode);
        }
    }

    [Fact]
    public async Task SaveBatchAsync_CommitsMultiItemDragAtomically()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();

        Board board = await workspace.CreateBoardAsync("Batch Drag Board");
        DateTimeOffset t0 = DateTimeOffset.UtcNow;

        List<CanvasItem> items =
        [
            CanvasItem.Create(board.Id, CanvasItemType.Text, "Card 1", CanvasRect.Create(10, 20, 200, 120), StorageMode.Inline, t0, zIndex: 1),
            CanvasItem.Create(board.Id, CanvasItemType.Text, "Card 2", CanvasRect.Create(110, 120, 200, 120), StorageMode.Inline, t0, zIndex: 2),
            CanvasItem.Create(board.Id, CanvasItemType.Text, "Card 3", CanvasRect.Create(210, 220, 200, 120), StorageMode.Inline, t0, zIndex: 3)
        ];

        await itemRepo.SaveBatchAsync(items);

        DateTimeOffset t1 = t0.AddSeconds(10);
        foreach (CanvasItem item in items)
        {
            item.MoveBy(75.5, -30.25, t1);
        }

        await itemRepo.SaveBatchAsync(items);

        IReadOnlyList<CanvasItem> reloaded = await itemRepo.GetByBoardIdAsync(board.Id);
        Assert.Equal(3, reloaded.Count);
        Assert.Equal(85.5, reloaded[0].Bounds.X);
        Assert.Equal(-10.25, reloaded[0].Bounds.Y);
        Assert.Equal(185.5, reloaded[1].Bounds.X);
        Assert.Equal(89.75, reloaded[1].Bounds.Y);
        Assert.Equal(285.5, reloaded[2].Bounds.X);
        Assert.Equal(189.75, reloaded[2].Bounds.Y);
    }

    [Fact]
    public async Task Connections_PersistAndCascadeDeleteWhenItemsOrBoardsAreDeleted()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();
        IConnectionRepository connRepo = sp.GetRequiredService<IConnectionRepository>();

        Board board = await workspace.CreateBoardAsync("Mind Map");
        DateTimeOffset now = DateTimeOffset.UtcNow;

        CanvasItem a = CanvasItem.Create(board.Id, CanvasItemType.Text, "A", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, now);
        CanvasItem b = CanvasItem.Create(board.Id, CanvasItemType.Text, "B", CanvasRect.Create(300, 0, 200, 100), StorageMode.Inline, now);
        CanvasItem c = CanvasItem.Create(board.Id, CanvasItemType.Text, "C", CanvasRect.Create(600, 0, 200, 100), StorageMode.Inline, now);
        await itemRepo.SaveBatchAsync([a, b, c]);

        CanvasConnection ab = CanvasConnection.Create(board.Id, a.Id, b.Id, now, "leads to", ConnectionStyle.Curved);
        CanvasConnection bc = CanvasConnection.Create(board.Id, b.Id, c.Id, now, "blocks", ConnectionStyle.Dashed);
        await connRepo.SaveAsync(ab);
        await connRepo.SaveAsync(bc);

        IReadOnlyList<CanvasConnection> initial = await connRepo.GetByBoardIdAsync(board.Id);
        Assert.Equal(2, initial.Count);

        // Deleting item A via repository triggers SQLite ON DELETE CASCADE for connection A->B while keeping B->C.
        await itemRepo.DeleteBatchAsync([a.Id]);

        IReadOnlyList<CanvasConnection> afterItemDelete = await connRepo.GetByBoardIdAsync(board.Id);
        CanvasConnection surviving = Assert.Single(afterItemDelete);
        Assert.Equal(bc.Id, surviving.Id);
        Assert.Equal("blocks", surviving.Label);
        Assert.Equal(ConnectionStyle.Dashed, surviving.Style);

        // Deleting the board removes remaining items and connections cleanly.
        await workspace.DeleteBoardAsync(board.Id);

        Assert.Null(await workspace.LoadBoardAsync(board.Id));
        Assert.Empty(await itemRepo.GetByBoardIdAsync(board.Id));
        Assert.Empty(await connRepo.GetByBoardIdAsync(board.Id));
    }

    [Fact]
    public async Task SearchAsync_FindsByTitleImageCaptionAndFilename_AndHandlesPunctuationSafely()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();

        Board board1 = await workspace.CreateBoardAsync("Primary Board");
        Board board2 = await workspace.CreateBoardAsync("Secondary Board");
        DateTimeOffset now = DateTimeOffset.UtcNow;

        CanvasItem noteByTitle = CanvasItem.Create(
            board1.Id,
            CanvasItemType.Text,
            "Telemetry Pipeline Design",
            CanvasRect.Create(0, 0, 280, 170),
            StorageMode.Inline,
            now,
            textContent: "Collect metrics safely.");

        CanvasItem imageWithCaption = CanvasItem.Create(
            board1.Id,
            CanvasItemType.Image,
            "Screenshot 01",
            CanvasRect.Create(300, 0, 320, 260),
            StorageMode.VaultManaged,
            now,
            textContent: "OAuth2 handshake diagram underneath image",
            filePath: $"{board1.Id:D}/shot.png",
            originalFileName: "shot.png");

        CanvasItem pdfByFilename = CanvasItem.Create(
            board2.Id,
            CanvasItemType.Pdf,
            "Document Card",
            CanvasRect.Create(0, 300, 260, 145),
            StorageMode.ExternalLinked,
            now,
            filePath: @"C:\docs\Quarterly_Budget_2026.pdf",
            originalFileName: "Quarterly_Budget_2026.pdf");

        await itemRepo.SaveBatchAsync([noteByTitle, imageWithCaption, pdfByFilename]);

        // Search by title
        IReadOnlyList<SearchMatch> titleHits = await workspace.SearchAsync("Telemetry");
        Assert.Contains(titleHits, m => m.ItemId == noteByTitle.Id && m.BoardId == board1.Id);

        // Search by caption underneath image
        IReadOnlyList<SearchMatch> captionHits = await workspace.SearchAsync("handshake");
        Assert.Contains(captionHits, m => m.ItemId == imageWithCaption.Id);

        // Search by original filename (global vs board-filtered)
        IReadOnlyList<SearchMatch> fileHitsGlobal = await workspace.SearchAsync("Quarterly_Budget");
        Assert.Contains(fileHitsGlobal, m => m.ItemId == pdfByFilename.Id && m.BoardId == board2.Id);

        IReadOnlyList<SearchMatch> fileHitsBoard1Only = await workspace.SearchAsync("Quarterly_Budget", board1.Id);
        Assert.Empty(fileHitsBoard1Only);

        // Punctuation, FTS5 syntax operators, quotes, and edge inputs must not throw.
        string[] trickyQueries =
        [
            "",
            "   ",
            "a",
            "---***!!!",
            "\"unterminated quote",
            "Telemetry* OR (OAuth2 AND NOT missing):^",
            "C++ / .NET 10 (preview)",
            "100% _Budget_"
        ];

        foreach (string query in trickyQueries)
        {
            IReadOnlyList<SearchMatch> results = await workspace.SearchAsync(query);
            Assert.NotNull(results);
        }
    }

    [Fact]
    public async Task LocalVaultStorageService_SaveResolveDeleteAndPathTraversalSafety_WorkAsExpected()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        IVaultStorageService vault = sp.GetRequiredService<IVaultStorageService>();
        Assert.IsType<LocalVaultStorageService>(vault);

        Guid boardId = Guid.NewGuid();
        byte[] payload = [10, 20, 30, 40, 50];

        string relPath = await vault.SaveBytesAsync(boardId, "png", payload);
        Assert.False(Path.IsPathRooted(relPath));
        Assert.True(vault.FileExists(relPath));
        Assert.Equal((long?)payload.LongLength, vault.GetFileSize(relPath));

        string absPath = vault.ResolveAbsolutePath(relPath);
        Assert.StartsWith(Path.GetFullPath(_options.VaultDirectory), absPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(payload, await File.ReadAllBytesAsync(absPath));

        await vault.DeleteManagedFileAsync(relPath);
        Assert.False(vault.FileExists(relPath));
        Assert.Null(vault.GetFileSize(relPath));

        // Path traversal attempts must be rejected.
        Assert.Throws<UnauthorizedAccessException>(() => vault.ResolveAbsolutePath(@"..\outside.txt"));
        Assert.Throws<UnauthorizedAccessException>(() => vault.ResolveAbsolutePath("sub/../../escape.txt"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => vault.DeleteManagedFileAsync(@"..\outside.txt"));
        Assert.False(vault.FileExists(@"..\outside.txt"));
        Assert.Null(vault.GetFileSize(@"..\outside.txt"));
    }

    [Fact]
    public async Task Serilog_WritesLogFilesIntoLogsDirectory()
    {
        await using (ServiceProvider sp = await BuildInitializedProviderAsync())
        {
            BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
            await workspace.CreateBoardAsync("Logged Board");
        }

        Assert.True(Directory.Exists(_options.LogsDirectory));
        string[] logFiles = Directory.GetFiles(_options.LogsDirectory, "maswadda-*.log");
        Assert.NotEmpty(logFiles);

        string combinedLogContent = string.Join(
            Environment.NewLine,
            logFiles.Select(File.ReadAllText));
        Assert.Contains("Logged Board", combinedLogContent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CanvasItem_AlignmentTypographyAndColors_RoundTripInSqlite()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();

        Board board = await workspace.CreateBoardAsync("Typography Board");
        DateTimeOffset now = DateTimeOffset.UtcNow;

        CanvasItem styled = CanvasItem.Create(
            board.Id,
            CanvasItemType.Audio,
            "Custom Audio Card",
            CanvasRect.Create(20, 40, 320, 148),
            StorageMode.VaultManaged,
            now,
            textContent: "Transcript notes",
            textAlignment: ItemTextAlignment.Center,
            fontFamily: "Georgia",
            fontSize: 18.0,
            isBold: true,
            isItalic: true,
            textColor: "#F8FAFC",
            backgroundColor: "#312E81");

        await itemRepo.SaveAsync(styled);

        CanvasItem? loaded = await itemRepo.GetByIdAsync(styled.Id);
        Assert.NotNull(loaded);
        Assert.Equal(ItemTextAlignment.Center, loaded.TextAlignment);
        Assert.Equal("Georgia", loaded.FontFamily);
        Assert.Equal(18.0, loaded.FontSize);
        Assert.True(loaded.IsBold);
        Assert.True(loaded.IsItalic);
        Assert.Equal("#F8FAFC", loaded.TextColor);
        Assert.Equal("#312E81", loaded.BackgroundColor);
    }

    [Fact]
    public async Task BoardFoldersPinningAndExtendedElementFields_PersistInSqlite()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
        ICanvasItemRepository itemRepo = sp.GetRequiredService<ICanvasItemRepository>();

        BoardFolder folder = await workspace.CreateFolderAsync("Architecture", sortOrder: 0);
        Board board = await workspace.CreateBoardAsync("Code Pad");
        board.MoveToFolder(folder.Id, DateTimeOffset.UtcNow);
        board.SetPinned(true, DateTimeOffset.UtcNow);
        board.SetShowCodeLineNumbers(false, DateTimeOffset.UtcNow);
        board.SetCanvasBackgroundStyle("GraphPaper", DateTimeOffset.UtcNow);
        await workspace.SaveBoardAsync(board);

        IReadOnlyList<BoardFolder> loadedFolders = await workspace.GetFoldersAsync();
        BoardFolder restoredFolder = Assert.Single(loadedFolders);
        Assert.Equal("Architecture", restoredFolder.Name);

        Board? loadedBoard = (await workspace.GetBoardsAsync()).FirstOrDefault(b => b.Id == board.Id);
        Assert.NotNull(loadedBoard);
        Assert.Equal(folder.Id, loadedBoard.FolderId);
        Assert.True(loadedBoard.IsPinned);
        Assert.False(loadedBoard.ShowCodeLineNumbers);
        Assert.Equal("GraphPaper", loadedBoard.CanvasBackgroundStyle);

        CanvasItem code = CanvasItem.Create(
            board.Id,
            CanvasItemType.Code,
            "Sample",
            CanvasRect.Create(10, 20, 380, 240),
            StorageMode.Inline,
            DateTimeOffset.UtcNow,
            textContent: "function test(x) { return x * 2; }",
            isCollapsed: true,
            isTask: true,
            isTaskDone: true,
            borderColor: "#10B981",
            codeLanguage: "javascript",
            showCodeLineNumbers: true,
            bulletMarkerStyle: "Numbered");

        await itemRepo.SaveAsync(code);
        CanvasItem? restoredItem = await itemRepo.GetByIdAsync(code.Id);
        Assert.NotNull(restoredItem);
        Assert.Equal(CanvasItemType.Code, restoredItem.ItemType);
        Assert.True(restoredItem.IsCollapsed);
        Assert.True(restoredItem.IsTask);
        Assert.True(restoredItem.IsTaskDone);
        Assert.Equal("#10B981", restoredItem.BorderColor);
        Assert.Equal("javascript", restoredItem.CodeLanguage);
        Assert.True(restoredItem.ShowCodeLineNumbers);
        Assert.Equal("Numbered", restoredItem.BulletMarkerStyle);

        // Deleting a folder safely ungroups its boards instead of deleting them.
        await workspace.DeleteFolderAsync(folder.Id);
        Board? ungrouped = (await workspace.GetBoardsAsync()).FirstOrDefault(b => b.Id == board.Id);
        Assert.NotNull(ungrouped);
        Assert.Null(ungrouped.FolderId);
    }

    private async Task<ServiceProvider> BuildInitializedProviderAsync()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(_options);
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();

        ServiceProvider provider = services.BuildServiceProvider();
        await provider.InitializeMaswaddaStorageAsync();
        return provider;
    }
}
