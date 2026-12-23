using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.Application.Ports;

namespace Maswadda.Tests.TestDoubles;

/// <summary>Fakes of G's model-free element ports for the element content tests (C2).</summary>
public static class TestPng
{
    /// <summary>A valid PNG of <paramref name="width"/> × <paramref name="height"/> white pixels.</summary>
    public static byte[] Create(int width = 4, int height = 2)
    {
        byte[] pixels = Enumerable.Repeat((byte)255, width * height * 4).ToArray();
        BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
}

public sealed class FakeTextCleaner : ITextCleanerPort
{
    public TextCleanOptions LastOptions { get; private set; }

    public TextCleanResult Clean(string text, TextCleanOptions options = TextCleanOptions.Default)
    {
        LastOptions = options;
        int removed = text.Count(c => c == '\u200B');
        string clean = text.Replace("\u200B", string.Empty, StringComparison.Ordinal);
        return new TextCleanResult(clean, new Dictionary<TextCleanOptions, int> { [TextCleanOptions.InvisibleCharacters] = removed });
    }
}

public sealed class FakeTextSticker : ITextStickerPort
{
    public TextStickerRequest? LastRequest { get; private set; }

    public Task<AiResult<TextStickerImage>> RenderAsync(TextStickerRequest request, CancellationToken ct = default)
    {
        LastRequest = request;
        return Task.FromResult(AiResult<TextStickerImage>.Ok(new TextStickerImage(TestPng.Create(), 4, 2)));
    }
}

public sealed class FakeAudioEnhance : IAudioEnhancePort
{
    public List<AudioEnhancePreset> Runs { get; } = [];

    public IReadOnlyList<AudioEnhancePresetInfo> Presets { get; } =
    [
        new(AudioEnhancePreset.CleanVoice, "Clean voice", "The L1.11 voice cleanup", "denoise, loudness=-16"),
        new(AudioEnhancePreset.Podcast, "Podcast", "Warm, loud and even", "highpass=80, compress, loudness=-16")
    ];

    public AiResult<string> ValidateChain(string chain) => AiResult<string>.Ok(chain);

    public Task<AiResult<AudioLoudnessReading>> MeasureAsync(string audioPath, CancellationToken ct = default) =>
        Task.FromResult(AiResult<AudioLoudnessReading>.Ok(new AudioLoudnessReading(-23, -3, TimeSpan.FromSeconds(4))));

    public async Task<AiResult<AudioEnhanceResult>> EnhanceAsync(
        string inputPath,
        string outputPath,
        AudioEnhancePreset preset,
        string? customChain = null,
        CancellationToken ct = default)
    {
        Runs.Add(preset);
        await File.WriteAllBytesAsync(outputPath, [9, 9, 9], ct);
        return AiResult<AudioEnhanceResult>.Ok(new AudioEnhanceResult(
            outputPath,
            "chain",
            new AudioLoudnessReading(-28, -6, TimeSpan.FromSeconds(4)),
            new AudioLoudnessReading(-16, -1, TimeSpan.FromSeconds(4))));
    }
}

public sealed class FakeAudioClipEditor : IAudioClipEditorPort
{
    public (TimeSpan Start, TimeSpan End)? LastCut { get; private set; }

    public async Task<AiResult<AudioClipResult>> TrimSilenceAsync(
        string inputPath,
        string outputPath,
        double silenceDecibels = 40,
        double padSeconds = 0.15,
        CancellationToken ct = default)
    {
        await File.WriteAllBytesAsync(outputPath, [7, 7], ct);
        return AiResult<AudioClipResult>.Ok(new AudioClipResult(outputPath, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(8)));
    }

    public async Task<AiResult<AudioClipResult>> CutRangeAsync(
        string inputPath,
        string outputPath,
        TimeSpan start,
        TimeSpan end,
        CancellationToken ct = default)
    {
        LastCut = (start, end);
        await File.WriteAllBytesAsync(outputPath, [5], ct);
        return AiResult<AudioClipResult>.Ok(new AudioClipResult(outputPath, TimeSpan.FromSeconds(10), end - start));
    }
}

public sealed class FakeSpectrogram : ISpectrogramPort
{
    public TimeSpan Duration { get; set; } = TimeSpan.FromSeconds(20);

    public Task<AiResult<SpectrogramImage>> RenderAsync(string audioPath, SpectrogramRequest? request = null, CancellationToken ct = default) =>
        Task.FromResult(AiResult<SpectrogramImage>.Ok(new SpectrogramImage(TestPng.Create(8, 4), 8, 4, Duration, 0, 8000)));
}

public sealed class FakeImageInvert : IImageSmartInvertPort
{
    public bool IsLineArt { get; set; } = true;

    public int Renders { get; private set; }

    public Task<AiResult<ImageInvertAnalysis>> AnalyzeAsync(string imagePath, CancellationToken ct = default) =>
        Task.FromResult(AiResult<ImageInvertAnalysis>.Ok(new ImageInvertAnalysis(IsLineArt, 0.92, 0.85, 0.03)));

    public Task<AiResult<byte[]>> RenderInvertedAsync(string imagePath, int maxDimension = 2048, CancellationToken ct = default)
    {
        Renders++;
        return Task.FromResult(AiResult<byte[]>.Ok(TestPng.Create()));
    }
}

public sealed class FakeFontPreview : IFontPreviewPort
{
    public bool CanPreview(string path) => Path.GetExtension(path).ToLowerInvariant() is ".ttf" or ".otf" or ".ttc";

    public Task<AiResult<FontPreview>> InspectAsync(string fontPath, string? sampleText = null, CancellationToken ct = default) =>
        Task.FromResult(AiResult<FontPreview>.Ok(new FontPreview(
            [new FontFaceSummary("Amiri", "Regular", "TrueType", 1234, 1000, ["Arabic", "Latin"], ["arab", "latn"], ["init", "medi", "fina", "liga"])],
            TestPng.Create(),
            4,
            2)));
}

/// <summary>Case-insensitive substring matcher standing in for the Arabic-aware engine.</summary>
public sealed class FakeTextSearch : ITextSearchMatcherPort
{
    public FoldedText Fold(string text) => new(text.ToLowerInvariant(), Enumerable.Range(0, text.Length).ToList());

    public string? Romanize(string text) => null;

    public PreparedSearchText Prepare(string text) => new(text, Fold(text), null, null, null);

    public TextSearchHit? Find(string query, PreparedSearchText text, int from = 0, TextSearchOptions? options = null) => Find(query, text.Original, from, options);

    public TextSearchHit? Find(string query, string text, int from = 0, TextSearchOptions? options = null)
    {
        int index = text.IndexOf(query, from, StringComparison.OrdinalIgnoreCase);
        return index < 0 ? null : new TextSearchHit(index, query.Length, TextSearchMatchKind.Exact);
    }
}

/// <summary>Boards kept in memory (enough for a board view model in element tests).</summary>
public sealed class InMemoryBoardRepository : IBoardRepository
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Maswadda.Domain.Entities.Board> _boards = new();

    public Task<IReadOnlyList<Maswadda.Domain.Entities.Board>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<Maswadda.Domain.Entities.Board>>(_boards.Values.ToList());

    public Task<Maswadda.Domain.Entities.Board?> GetByIdAsync(Guid boardId, CancellationToken ct = default) =>
        Task.FromResult(_boards.TryGetValue(boardId, out Maswadda.Domain.Entities.Board? board) ? board : null);

    public Task SaveAsync(Maswadda.Domain.Entities.Board board, CancellationToken ct = default)
    {
        _boards[board.Id] = board;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(Guid boardId, CancellationToken ct = default)
    {
        _boards.TryRemove(boardId, out _);
        return Task.CompletedTask;
    }
}

/// <summary>A board view model on in-memory storage, for element actions and derived cards.</summary>
public sealed class ElementContentBoard
{
    private ElementContentBoard(
        Maswadda.App.ViewModels.BoardViewModel board,
        Maswadda.Application.Services.BoardWorkspaceService workspace,
        InMemoryCanvasItemRepository items,
        InMemoryConnectionRepository connections)
    {
        Board = board;
        Workspace = workspace;
        Items = items;
        Connections = connections;
    }

    public Maswadda.App.ViewModels.BoardViewModel Board { get; }

    public Maswadda.Application.Services.BoardWorkspaceService Workspace { get; }

    public InMemoryCanvasItemRepository Items { get; }

    public InMemoryConnectionRepository Connections { get; }

    /// <summary>Just the board (for action contexts; nothing is loaded).</summary>
    public static Maswadda.App.ViewModels.BoardViewModel Create(
        IVaultStorageService vault,
        IUiDeliveryBus bus,
        INotificationCenter notifications,
        Maswadda.App.Elements.ElementTools? tools = null) =>
        Build(vault, bus, notifications, tools).Board;

    /// <summary>A board with one pad open holding <paramref name="cards"/> (their board id is replaced by the pad's).</summary>
    public static async Task<(ElementContentBoard Harness, Maswadda.Domain.Entities.Board Pad)> CreateWithPadAsync(
        IVaultStorageService vault,
        IUiDeliveryBus bus,
        INotificationCenter notifications,
        Maswadda.App.Elements.ElementTools? tools,
        Func<Guid, IEnumerable<Maswadda.Domain.Entities.CanvasItem>> cards)
    {
        ElementContentBoard harness = Build(vault, bus, notifications, tools);
        Maswadda.Domain.Entities.Board pad = await harness.Workspace.CreateBoardAsync("Pad");
        foreach (Maswadda.Domain.Entities.CanvasItem card in cards(pad.Id))
        {
            await harness.Items.SaveAsync(card);
        }

        harness.Board.LoadSnapshot((await harness.Workspace.LoadBoardAsync(pad.Id))!);
        return (harness, pad);
    }

    private static ElementContentBoard Build(
        IVaultStorageService vault,
        IUiDeliveryBus bus,
        INotificationCenter notifications,
        Maswadda.App.Elements.ElementTools? tools)
    {
        var clock = new FakeDateTimeProvider();
        var items = new InMemoryCanvasItemRepository();
        var connections = new InMemoryConnectionRepository();
        var boards = new InMemoryBoardRepository();
        var settings = new InMemorySettingsService();
        var shell = new FakeShellLauncher();
        var workspace = new Maswadda.Application.Services.BoardWorkspaceService(
            boards, items, connections, vault, clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<Maswadda.Application.Services.BoardWorkspaceService>.Instance);
        var capture = new Maswadda.Application.Services.ItemCaptureService(
            items, connections, vault, new FakeClipboardPort(), clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<Maswadda.Application.Services.ItemCaptureService>.Instance);
        var selection = new Maswadda.Application.Services.SpatialSelectionService(items, connections, vault, clock);
        var preview = new Maswadda.App.ViewModels.QuickPreviewViewModel(
            new Maswadda.Application.Services.QuickPreviewResolver(vault), shell, settings, bus, notifications,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Maswadda.App.ViewModels.QuickPreviewViewModel>.Instance, elementTools: tools);
        var operations = new Maswadda.Application.Services.OperationTracker(
            clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<Maswadda.Application.Services.OperationTracker>.Instance, bus);
        var board = new Maswadda.App.ViewModels.BoardViewModel(
            workspace, capture, selection, vault, shell, clock, settings, operations, bus, notifications, preview,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Maswadda.App.ViewModels.BoardViewModel>.Instance,
            elementTools: tools);
        return new ElementContentBoard(board, workspace, items, connections);
    }
}
