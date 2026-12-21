using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Application;

[Trait("Category", "Application")]
public sealed class ItemCaptureAndSelectionTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _sourceFilesDir;
    private readonly InMemoryCanvasItemRepository _items;
    private readonly InMemoryConnectionRepository _connections;
    private readonly FakeVaultStorageService _vault;
    private readonly FakeClipboardPort _clipboard;
    private readonly FakeDateTimeProvider _clock;
    private readonly ItemCaptureService _captureService;
    private readonly SpatialSelectionService _selectionService;
    private readonly QuickPreviewResolver _previewResolver;

    public ItemCaptureAndSelectionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaAppTests_{Guid.NewGuid():N}");
        _sourceFilesDir = Path.Combine(_tempRoot, "SourceFiles");
        Directory.CreateDirectory(_sourceFilesDir);

        _items = new InMemoryCanvasItemRepository();
        _connections = new InMemoryConnectionRepository();
        _vault = new FakeVaultStorageService(Path.Combine(_tempRoot, "Vault"));
        _clipboard = new FakeClipboardPort();
        _clock = new FakeDateTimeProvider();

        _captureService = new ItemCaptureService(
            _items,
            _connections,
            _vault,
            _clipboard,
            _clock,
            NullLogger<ItemCaptureService>.Instance);

        _selectionService = new SpatialSelectionService(_items, _connections, _vault, _clock);
        _previewResolver = new QuickPreviewResolver(_vault);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task CreateTextNoteAsync_PersistsInlineTextCard()
    {
        Guid boardId = Guid.NewGuid();

        CanvasItem item = await _captureService.CreateTextNoteAsync(
            boardId,
            x: 120,
            y: 80,
            text: "Brainstorm bullet points",
            title: "Ideas",
            zIndex: 4);

        CanvasItem? reloaded = await _items.GetByIdAsync(item.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(boardId, reloaded.BoardId);
        Assert.Equal(CanvasItemType.Text, reloaded.ItemType);
        Assert.Equal(StorageMode.Inline, reloaded.StorageMode);
        Assert.Equal("Ideas", reloaded.Title);
        Assert.Equal("Brainstorm bullet points", reloaded.TextContent);
        Assert.Equal(120, reloaded.Bounds.X);
        Assert.Equal(80, reloaded.Bounds.Y);
        Assert.Equal(280, reloaded.Bounds.Width);
        Assert.Equal(170, reloaded.Bounds.Height);
        Assert.Equal(4, reloaded.ZIndex);
    }

    [Fact]
    public async Task PasteFromClipboardAsync_HandlesTextUrlImageAndFiles()
    {
        Guid boardId = Guid.NewGuid();

        // 1. Plain text
        _clipboard.NextPayload = new ClipboardPayload(
            ClipboardPayloadKind.Text,
            Text: "  First line title\nSecond line details  ");
        IReadOnlyList<CanvasItem> textResult = await _captureService.PasteFromClipboardAsync(boardId, 10, 20, baseZIndex: 1);
        CanvasItem textItem = Assert.Single(textResult);
        Assert.Equal(CanvasItemType.Text, textItem.ItemType);
        Assert.Equal("First line title", textItem.Title);
        Assert.Equal("First line title\nSecond line details", textItem.TextContent);
        Assert.Equal(StorageMode.Inline, textItem.StorageMode);

        // 2. Web URL -> CanvasItemType.Link
        _clipboard.NextPayload = new ClipboardPayload(
            ClipboardPayloadKind.Text,
            Text: "  https://learn.microsoft.com/dotnet/  ");
        IReadOnlyList<CanvasItem> linkResult = await _captureService.PasteFromClipboardAsync(boardId, 40, 50, baseZIndex: 2);
        CanvasItem linkItem = Assert.Single(linkResult);
        Assert.Equal(CanvasItemType.Link, linkItem.ItemType);
        Assert.Equal("https://learn.microsoft.com/dotnet/", linkItem.Title);
        Assert.Equal("https://learn.microsoft.com/dotnet/", linkItem.TextContent);
        Assert.Equal(StorageMode.Inline, linkItem.StorageMode);

        // 3. Clipboard PNG image -> stored in vault
        byte[] pngBytes = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 1];
        _clipboard.NextPayload = new ClipboardPayload(
            ClipboardPayloadKind.ImagePng,
            ImagePngBytes: pngBytes,
            ImageWidth: 300,
            ImageHeight: 200);
        IReadOnlyList<CanvasItem> imageResult = await _captureService.PasteFromClipboardAsync(boardId, 80, 90, baseZIndex: 3);
        CanvasItem imageItem = Assert.Single(imageResult);
        Assert.Equal(CanvasItemType.Image, imageItem.ItemType);
        Assert.Equal(StorageMode.VaultManaged, imageItem.StorageMode);
        Assert.Equal("image/png", imageItem.MimeType);
        Assert.Equal((long?)pngBytes.LongLength, imageItem.FileSizeBytes);
        Assert.NotNull(imageItem.FilePath);
        Assert.True(_vault.FileExists(imageItem.FilePath));
        Assert.Equal(300, imageItem.Bounds.Width);
        Assert.Equal(276, imageItem.Bounds.Height);

        // 4. Copied files
        string copiedFile = CreateSampleFile("notes.md", "# Heading");
        _clipboard.NextPayload = new ClipboardPayload(
            ClipboardPayloadKind.Files,
            FilePaths: [copiedFile]);
        IReadOnlyList<CanvasItem> filesResult = await _captureService.PasteFromClipboardAsync(boardId, 100, 110, baseZIndex: 4);
        CanvasItem fileItem = Assert.Single(filesResult);
        Assert.Equal(CanvasItemType.Text, fileItem.ItemType);
        Assert.Equal(StorageMode.ExternalLinked, fileItem.StorageMode);
        Assert.Equal(copiedFile, fileItem.FilePath);
        Assert.Equal("# Heading", fileItem.TextContent);
    }

    [Fact]
    public async Task ImportFilesAsync_ParallelBatchCascadesCoordinatesAndClassifiesAllTypes()
    {
        Guid boardId = Guid.NewGuid();
        string img = CreateSampleFile("diagram.png", "png-data");
        string aud = CreateSampleFile("meeting.mp3", "mp3-data");
        string vid = CreateSampleFile("clip.mp4", "mp4-data");
        string pdf = CreateSampleFile("spec.pdf", "pdf-data");
        string txt = CreateSampleFile("readme.txt", "hello world");
        string bin = CreateSampleFile("archive.bin", "binary-data");
        string missing = Path.Combine(_sourceFilesDir, "does-not-exist.png");

        IReadOnlyList<CanvasItem> imported = await _captureService.ImportFilesAsync(
            boardId,
            [img, aud, vid, pdf, txt, bin, missing],
            startX: 100,
            startY: 200,
            copyToVault: true,
            baseZIndex: 10);

        Assert.Equal(6, imported.Count);
        Assert.Equal(CanvasItemType.Image, imported[0].ItemType);
        Assert.Equal(CanvasItemType.Audio, imported[1].ItemType);
        Assert.Equal(CanvasItemType.Video, imported[2].ItemType);
        Assert.Equal(CanvasItemType.Pdf, imported[3].ItemType);
        Assert.Equal(CanvasItemType.Text, imported[4].ItemType);
        Assert.Equal(CanvasItemType.File, imported[5].ItemType);
        Assert.Equal("hello world", imported[4].TextContent);

        for (int i = 0; i < imported.Count; i++)
        {
            Assert.Equal(100 + (i * 28.0), imported[i].Bounds.X);
            Assert.Equal(200 + (i * 28.0), imported[i].Bounds.Y);
            Assert.Equal(10 + i, imported[i].ZIndex);
            Assert.Equal(StorageMode.VaultManaged, imported[i].StorageMode);
            Assert.NotNull(imported[i].FilePath);
            Assert.True(_vault.FileExists(imported[i].FilePath!));
        }
    }

    [Fact]
    public async Task SaveVoiceNoteAndEmbedLinkedFile_PersistExpectedMetadata()
    {
        Guid boardId = Guid.NewGuid();
        byte[] wavBytes = [82, 73, 70, 70, 1, 2, 3, 4];
        string relWavPath = await _vault.SaveBytesAsync(boardId, ".wav", wavBytes);

        CanvasItem voiceItem = await _captureService.SaveVoiceNoteAsync(
            boardId,
            relWavPath,
            durationMs: 4250,
            x: 50,
            y: 60,
            zIndex: 2);

        Assert.Equal(CanvasItemType.Audio, voiceItem.ItemType);
        Assert.Equal(StorageMode.VaultManaged, voiceItem.StorageMode);
        Assert.Equal("audio/wav", voiceItem.MimeType);
        Assert.Equal((long?)4250, voiceItem.DurationMs);
        Assert.Equal((long?)wavBytes.LongLength, voiceItem.FileSizeBytes);
        Assert.Equal(relWavPath, voiceItem.FilePath);

        string externalFile = CreateSampleFile("linked.pdf", "pdf-bytes-12345");
        IReadOnlyList<CanvasItem> imported = await _captureService.ImportFilesAsync(
            boardId,
            [externalFile],
            startX: 10,
            startY: 10,
            copyToVault: false);
        CanvasItem linkedItem = Assert.Single(imported);
        Assert.Equal(StorageMode.ExternalLinked, linkedItem.StorageMode);
        Assert.Equal(externalFile, linkedItem.FilePath);

        CanvasItem? embedded = await _captureService.EmbedLinkedFileAsync(linkedItem.Id);
        Assert.NotNull(embedded);
        Assert.Equal(StorageMode.VaultManaged, embedded.StorageMode);
        Assert.NotEqual(externalFile, embedded.FilePath);
        Assert.NotNull(embedded.FilePath);
        Assert.True(_vault.FileExists(embedded.FilePath));
        Assert.Equal((long?)new FileInfo(externalFile).Length, embedded.FileSizeBytes);
    }

    [Fact]
    public async Task ConnectItemsAsync_SavesValidatedConnection()
    {
        Guid boardId = Guid.NewGuid();
        CanvasItem a = await _captureService.CreateTextNoteAsync(boardId, 0, 0, "A");
        CanvasItem b = await _captureService.CreateTextNoteAsync(boardId, 350, 0, "B");

        CanvasConnection conn = await _captureService.ConnectItemsAsync(
            boardId,
            a.Id,
            b.Id,
            label: "  leads to  ",
            style: ConnectionStyle.Straight);

        IReadOnlyList<CanvasConnection> saved = await _connections.GetByBoardIdAsync(boardId);
        CanvasConnection persisted = Assert.Single(saved);
        Assert.Equal(conn.Id, persisted.Id);
        Assert.Equal("leads to", persisted.Label);
        Assert.Equal(ConnectionStyle.Straight, persisted.Style);
    }

    [Fact]
    public async Task SpatialSelectionService_MarqueeMoveZOrderAndDelete_WorkCorrectly()
    {
        Guid boardId = Guid.NewGuid();
        CanvasItem a = await _captureService.CreateTextNoteAsync(boardId, 0, 0, "A", zIndex: 1);
        CanvasItem b = await _captureService.CreateTextNoteAsync(boardId, 150, 100, "B", zIndex: 3);
        CanvasItem c = await _captureService.CreateTextNoteAsync(boardId, 900, 900, "C", zIndex: 5);

        byte[] imgBytes = [1, 2, 3, 4];
        string imgRelPath = await _vault.SaveBytesAsync(boardId, ".png", imgBytes);
        CanvasItem vaultImage = CanvasItem.Create(
            boardId,
            CanvasItemType.Image,
            "Vault Img",
            CanvasRect.Create(200, 120, 200, 150),
            StorageMode.VaultManaged,
            _clock.UtcNow,
            filePath: imgRelPath,
            zIndex: 2);
        await _items.SaveAsync(vaultImage);

        IReadOnlyList<CanvasItem> allItems = [a, b, c, vaultImage];

        // Marquee intersection
        CanvasRect marquee = CanvasRect.FromPoints(50, 50, 300, 250);
        IReadOnlyList<CanvasItem> selected = _selectionService.FindItemsInMarquee(allItems, marquee);
        Assert.Equal(3, selected.Count);
        Assert.Contains(a, selected);
        Assert.Contains(b, selected);
        Assert.Contains(vaultImage, selected);
        Assert.DoesNotContain(c, selected);

        // Multi-item move preserving offsets
        _clock.Advance(TimeSpan.FromSeconds(5));
        await _selectionService.MoveByDeltaAsync([a, b], 40, -15);
        Assert.Equal(40, a.Bounds.X);
        Assert.Equal(-15, a.Bounds.Y);
        Assert.Equal(190, b.Bounds.X);
        Assert.Equal(85, b.Bounds.Y);
        Assert.Equal(150, b.Bounds.X - a.Bounds.X);
        Assert.Equal(100, b.Bounds.Y - a.Bounds.Y);

        // BringToFront / SendToBack
        await _selectionService.BringToFrontAsync(a, allItems);
        Assert.Equal(6, a.ZIndex);

        await _selectionService.SendToBackAsync(c, allItems);
        Assert.Equal(1, c.ZIndex);

        // DeleteItemsAsync cleans up connections and managed vault files while keeping surviving connections
        await _captureService.ConnectItemsAsync(boardId, vaultImage.Id, b.Id, "link-to-delete");
        CanvasConnection survivingConn = await _captureService.ConnectItemsAsync(boardId, b.Id, c.Id, "keep");

        await _selectionService.DeleteItemsAsync([vaultImage]);

        Assert.Null(await _items.GetByIdAsync(vaultImage.Id));
        Assert.False(_vault.FileExists(imgRelPath));
        Assert.Contains(imgRelPath, _vault.DeletedRelativePaths);

        IReadOnlyList<CanvasConnection> remainingConns = await _connections.GetByBoardIdAsync(boardId);
        CanvasConnection kept = Assert.Single(remainingConns);
        Assert.Equal(survivingConn.Id, kept.Id);
    }

    [Fact]
    public async Task QuickPreviewResolver_ResolvesExpectedPreviewKindsAndMissingFiles()
    {
        Guid boardId = Guid.NewGuid();

        CanvasItem textItem = await _captureService.CreateTextNoteAsync(boardId, 0, 0, "Hello");
        PreviewDescriptor textPreview = _previewResolver.Resolve(textItem);
        Assert.Equal(PreviewKind.Text, textPreview.Kind);
        Assert.True(textPreview.IsSupported);
        Assert.Equal("Hello", textPreview.TextContent);

        CanvasItem linkItem = CanvasItem.Create(
            boardId,
            CanvasItemType.Link,
            "https://example.com",
            CanvasRect.Create(0, 0, 280, 120),
            StorageMode.Inline,
            _clock.UtcNow,
            textContent: "https://example.com");
        PreviewDescriptor linkPreview = _previewResolver.Resolve(linkItem);
        Assert.Equal(PreviewKind.Text, linkPreview.Kind);
        Assert.True(linkPreview.IsSupported);

        string imgPath = CreateSampleFile("pic.png", "png");
        string audPath = CreateSampleFile("clip.wav", "wav");
        string vidPath = CreateSampleFile("clip.mp4", "mp4");
        string pdfPath = CreateSampleFile("doc.pdf", "pdf");
        string binPath = CreateSampleFile("data.bin", "bin");

        AssertPreview(CanvasItemType.Image, imgPath, PreviewKind.Image, expectSupported: true);
        AssertPreview(CanvasItemType.Audio, audPath, PreviewKind.Audio, expectSupported: true);
        AssertPreview(CanvasItemType.Video, vidPath, PreviewKind.Video, expectSupported: true);
        AssertPreview(CanvasItemType.Pdf, pdfPath, PreviewKind.Pdf, expectSupported: true);
        AssertPreview(CanvasItemType.File, binPath, PreviewKind.None, expectSupported: false);

        string missingPath = Path.Combine(_sourceFilesDir, "missing.png");
        CanvasItem missingItem = CanvasItem.Create(
            boardId,
            CanvasItemType.Image,
            "Missing",
            CanvasRect.Create(0, 0, 200, 150),
            StorageMode.ExternalLinked,
            _clock.UtcNow,
            filePath: missingPath);
        PreviewDescriptor missingPreview = _previewResolver.Resolve(missingItem);
        Assert.Equal(PreviewKind.None, missingPreview.Kind);
        Assert.False(missingPreview.IsSupported);
        Assert.NotNull(missingPreview.StatusMessage);
        Assert.Contains("not found", missingPreview.StatusMessage, StringComparison.OrdinalIgnoreCase);

        void AssertPreview(CanvasItemType type, string path, PreviewKind expectedKind, bool expectSupported)
        {
            CanvasItem item = CanvasItem.Create(
                boardId,
                type,
                Path.GetFileName(path),
                CanvasRect.Create(0, 0, 200, 150),
                StorageMode.ExternalLinked,
                _clock.UtcNow,
                filePath: path);
            PreviewDescriptor descriptor = _previewResolver.Resolve(item);
            Assert.Equal(expectedKind, descriptor.Kind);
            Assert.Equal(expectSupported, descriptor.IsSupported);
            Assert.Equal(Path.GetFullPath(path), descriptor.ResolvedPath);
        }
    }

    private string CreateSampleFile(string fileName, string content)
    {
        string path = Path.Combine(_sourceFilesDir, fileName);
        File.WriteAllText(path, content);
        return path;
    }
}
