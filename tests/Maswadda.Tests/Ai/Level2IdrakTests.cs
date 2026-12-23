using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Idrak.Abstraction;
using Idrak.Abstraction.Data;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Idrak.Audio.Plugins.Vits;
using Idrak.Imaging;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Ai;

[Trait("Category", "Ai")]
public sealed class Level2IdrakTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _modelsDir;
    private readonly MaswaddaStorageOptions _storageOptions;

    public Level2IdrakTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaL2IdrakTests_{Guid.NewGuid():N}");
        _modelsDir = Path.Combine(_tempRoot, "EmptyModels");
        Directory.CreateDirectory(_modelsDir);
        _storageOptions = new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") };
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
    public async Task AddMaswaddaIdrakAi_OverridesAllLevel2Ports()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();

        Assert.IsType<IdrakSpatialConversationService>(sp.GetRequiredService<ISpatialConversationPort>());
        Assert.IsType<IdrakSpatialVisionService>(sp.GetRequiredService<ISpatialVisionWorkflowPort>());
        Assert.IsType<IdrakBoardRasterizerService>(sp.GetRequiredService<IBoardRasterExportPort>());
        Assert.IsType<IdrakSpatialAudioService>(sp.GetRequiredService<ISpatialAudioWorkflowPort>());
        Assert.IsType<IdrakBatchEnrichmentQueueService>(sp.GetRequiredService<IBatchEnrichmentQueuePort>());
    }

    [Fact]
    public void LenientJsonRepair_And_ChatJson_ParseBrokenMindMapAndExportTranscript()
    {
        // L2.01: Malformed fenced JSON with single quotes, trailing commas, unclosed bracket
        const string broken = """
            Here is your graph:
            ```json
            {
              'nodes': [
                {'key': 'root', 'title': 'خطة المشروع', 'content': 'Core roadmap', 'accent': '#3B82F6',},
                {'key': 'api', 'title': 'Backend API', 'content': 'REST + SQLite'},
              ],
              'edges': [
                {'from': 'root', 'to': 'api', 'label': 'owns'}
            """;

        MindMapGraphResult? graph = IdrakSpatialConversationService.RepairAndParseMindMapJson(broken);
        Assert.NotNull(graph);
        Assert.True(graph.JsonWasRepaired);
        Assert.Equal(2, graph.Nodes.Count);
        Assert.Single(graph.Edges);
        Assert.Equal("خطة المشروع", graph.Nodes[0].Title);
        Assert.Equal("owns", graph.Edges[0].Label);

        // L2.02 + L2.03: ChatJson transcript serialization preserves thinking trace
        JsonObject transcript = IdrakSpatialConversationService.ExportTranscriptJson(
            [
                new ConversationTurnInput("user", "Design cache"),
                new ConversationTurnInput("assistant", "Use Int8 KV", Thinking: "Evaluate 6GB VRAM budget")
            ],
            enableThinking: true);

        Assert.True((bool?)transcript["enable_thinking"]);
        Assert.Equal("Evaluate 6GB VRAM budget", (string?)transcript["messages"]![1]!["reasoning_content"]);
    }

    [Fact]
    public async Task IdrakSpatialVisionService_ExecutesAllPureDotNetVisionWorkflows()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        ISpatialVisionWorkflowPort vision = sp.GetRequiredService<ISpatialVisionWorkflowPort>();

        // Synthesize a 320x240 white paper image with 2 dark horizontal text-like bands, a checkbox, and colorful border box.
        string imgPath = Path.Combine(_tempRoot, "synthetic_board.png");
        CreateSyntheticDocumentPng(imgPath);

        // L2.04: lines are segmented in pure .NET, but no text is invented without a tiny line-reader model
        AiResult<OcrLineOverlayResult> ocr = await vision.ExtractInteractiveOcrLinesAsync(imgPath);
        Assert.Equal(AiCapabilityStatus.NotConfigured, ocr.Status);
        Assert.Null(ocr.Value);
        Assert.Contains("CRNN", ocr.Message);
        Assert.Contains("Link folder", ocr.Message);

        // L2.05: Deskew / Perspective Rectifier
        AiResult<byte[]> rectified = await vision.RectifyPerspectiveAsync(imgPath);
        Assert.True(rectified.IsSuccess, rectified.Message);
        ImageData decodedRectified = ImageCodecs.Decode(rectified.Value!);
        Assert.True(decodedRectified.Width >= 16 && decodedRectified.Height >= 16);

        // L2.06: Foreground Sketch & Ink Isolator (Transparent RGBA PNG)
        AiResult<byte[]> inkCutout = await vision.IsolateForegroundInkAsync(imgPath);
        Assert.True(inkCutout.IsSuccess, inkCutout.Message);
        Assert.Equal(6, inkCutout.Value![25]); // PNG color type 6 = RGBA
        Assert.Equal(320, ImageCodecs.Decode(inkCutout.Value).Width); // a well-formed PNG (CRCs, zlib stream)

        // L2.07: Screenshot-to-UI Region Splitter
        AiResult<IReadOnlyList<CroppedRegionResult>> regions = await vision.DetectAndCropUiRegionsAsync(imgPath);
        Assert.True(regions.IsSuccess, regions.Message);
        Assert.NotEmpty(regions.Value!);
        Assert.All(regions.Value!, r => Assert.NotEmpty(r.PngBytes));

        // L2.08: Pixel-Accurate Subject Cutout Masker (Transparent RGBA PNG)
        AiResult<byte[]> subjectMask = await vision.CutoutSubjectMaskAsync(imgPath);
        Assert.True(subjectMask.IsSuccess, subjectMask.Message);
        Assert.Equal(6, subjectMask.Value![25]);

        // L2.09: Handwritten Grid & Symbol Batch Classifier (ContentFrame.Extract)
        AiResult<IReadOnlyList<ClassifiedGridSymbol>> grid = await vision.ClassifyGridAndSymbolsAsync(imgPath);
        Assert.True(grid.IsSuccess, grid.Message);
        Assert.NotEmpty(grid.Value!);

        // L2.10: Image-Driven Contrast-Safe Palette Harmony Picker (ChannelStatistics)
        AiResult<BoardPaletteHarmony> lightPalette = await vision.SamplePaletteHarmonyAsync(imgPath, darkSurface: false);
        AiResult<BoardPaletteHarmony> darkPalette = await vision.SamplePaletteHarmonyAsync(imgPath, darkSurface: true);
        Assert.True(lightPalette.IsSuccess && darkPalette.IsSuccess);
        Assert.StartsWith("#", lightPalette.Value!.AccentColorHex);
        Assert.True(lightPalette.Value.ContrastRatio >= 2.0);
        Assert.True(darkPalette.Value!.ContrastRatio >= 2.0);

        // L2.11: Scan Shadow Cleanup & Contrast Normalizer
        AiResult<byte[]> normLight = await vision.NormalizeScanLightingAsync(imgPath, darkModeTarget: false);
        AiResult<byte[]> normDark = await vision.NormalizeScanLightingAsync(imgPath, darkModeTarget: true);
        Assert.True(normLight.IsSuccess && normDark.IsSuccess);
        Assert.NotEmpty(normLight.Value!);
        Assert.NotEmpty(normDark.Value!);
    }

    [Fact]
    public async Task IdrakBoardRasterizerService_RendersArabicBidiAndStudySheetPaperStyles()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        IBoardRasterExportPort rasterizer = sp.GetRequiredService<IBoardRasterExportPort>();

        var cards = new List<BoardRasterCard>
        {
            new("مَسْوَدَّة Maswadda", "مرحبا بالعالم — Local AI 2026", 40, 40, 320, 180, "#3B82F6", "#3B82F6", "#FFFFFF", IsRtl: true),
            new("English Card", "Connected via Bidi UAX #9", 460, 80, 300, 160, "#10B981", "#10B981", "#F0FDF4", IsRtl: false)
        };
        var edges = new List<BoardRasterEdge>
        {
            new(360, 130, 460, 160, "Link", IsDashed: true)
        };

        var rendered = new Dictionary<StudySheetPaperStyle, float[]>();
        foreach (StudySheetPaperStyle style in new[] { StudySheetPaperStyle.Clean, StudySheetPaperStyle.Lined, StudySheetPaperStyle.Grid, StudySheetPaperStyle.Sticky, StudySheetPaperStyle.Archive })
        {
            AiResult<byte[]> png = await rasterizer.RasterizeBoardAsync(
                cards,
                edges,
                new BoardRasterExportOptions(Width: 960, Height: 640, Dpi: 150, PaperStyle: style, HeaderTitle: "مراجعة سريعة"));

            Assert.True(png.IsSuccess, $"Paper style {style} failed: {png.Message}");
            ImageData decoded = ImageCodecs.Decode(png.Value!);
            Assert.Equal(960, decoded.Width);
            Assert.Equal(640, decoded.Height);
            rendered[style] = decoded.Pixels;
        }

        // L2.13: every paper style really changes the sheet (a failed PaperEffects pipeline would leave it clean).
        foreach (StudySheetPaperStyle style in new[] { StudySheetPaperStyle.Lined, StudySheetPaperStyle.Grid, StudySheetPaperStyle.Sticky, StudySheetPaperStyle.Archive })
        {
            float[] clean = rendered[StudySheetPaperStyle.Clean];
            float[] styled = rendered[style];
            int differing = 0;
            for (int i = 0; i < clean.Length; i++)
            {
                if (Math.Abs(clean[i] - styled[i]) > 0.02f)
                {
                    differing++;
                }
            }

            Assert.True(differing > clean.Length / 200, $"{style} paper left the sheet almost unchanged ({differing} differing values).");
        }

        // L2.12: Arabic text is shaped and drawn (ink appears inside the RTL card), not dropped.
        float[] cleanPixels = rendered[StudySheetPaperStyle.Clean];
        Assert.Contains(cleanPixels, v => v < 0.3f);
    }

    [Fact]
    public async Task IdrakSpatialAudioService_SplitsBySilence_Subtitles_Aligns_And_StreamsLiveDictation()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        ISpatialAudioWorkflowPort audio = sp.GetRequiredService<ISpatialAudioWorkflowPort>();

        // Build a 16kHz mono WAV with two distinct spoken-like tone bursts separated by 0.8s of silence.
        string wavPath = Path.Combine(_tempRoot, "two_phrases.wav");
        CreateTwoPhraseWav(wavPath, sampleRate: 16000);

        // L2.15: Silence-based recording splitter
        AiResult<IReadOnlyList<SplitAudioSegmentResult>> split = await audio.SplitAudioBySilenceAsync(
            Guid.NewGuid(),
            wavPath,
            minSilenceSeconds: 0.4,
            maxSegmentSeconds: 20.0);

        Assert.True(split.IsSuccess, split.Message);
        Assert.Equal(2, split.Value!.Count);

        // L2.17: Automatic .srt and .vtt subtitle generation from segments
        var segments = new List<TimestampedTranscriptSegment>
        {
            new(1, 0.2, 1.0, "مرحبا بكم"),
            new(2, 1.8, 2.6, "Second phrase")
        };
        AiResult<SubtitleExportResult> srt = await audio.GenerateSubtitlesAsync(wavPath, segments, vtt: false);
        AiResult<SubtitleExportResult> vtt = await audio.GenerateSubtitlesAsync(wavPath, segments, vtt: true);
        Assert.True(srt.IsSuccess && vtt.IsSuccess);
        Assert.Contains("00:00:00,200 --> 00:00:01,000", srt.Value!.Content);
        Assert.StartsWith("WEBVTT", vtt.Value!.Content);
        Assert.Contains("00:00:01.800 --> 00:00:02.600", vtt.Value.Content);

        // L2.19: Forced audio-to-script word alignment
        AiResult<IReadOnlyList<AlignedScriptWord>> aligned = await audio.AlignAudioToScriptAsync(
            wavPath,
            "Hello world this is Maswadda audio test");
        Assert.True(aligned.IsSuccess, aligned.Message);
        Assert.Equal(7, aligned.Value!.Count);
        Assert.True(aligned.Value[^1].EndSeconds > aligned.Value[0].StartSeconds);

        // L2.18: UromanArabicRomanizer registered + graceful NotConfigured when VITS weights absent
        IdrakPluginBootstrapper.EnsureRegistered();
        ITextRomanizer uroman = TextRomanizers.Get(VitsPlugin.UromanArabic);
        Assert.NotNull(uroman);
        Assert.Equal("mrhba", uroman.Romanize("مرحبا"));
        AiResult<SpeechSynthesisResult> tts = await audio.SynthesizeSpeechAsync(Guid.NewGuid(), "مرحبا");
        Assert.Equal(AiCapabilityStatus.NotConfigured, tts.Status);

        // L2.14: LiveTranscriber streaming with scripted fake recognizer
        using var fakeRecognizer = new ScriptedSpeechRecognizer();
        var liveUpdates = new List<LiveDictationUpdate>();
        await foreach (LiveDictationUpdate upd in IdrakSpatialAudioService.StreamWithRecognizerAsync(
            fakeRecognizer,
            GenerateLiveAudioChunks(),
            AppSettings.Default with { LiveDictationStepSeconds = 0.4, LiveDictationSilenceSeconds = 0.5 }))
        {
            liveUpdates.Add(upd);
        }

        Assert.Contains(liveUpdates, u => u.SegmentEnded && !string.IsNullOrWhiteSpace(u.FullSegment));
    }

    [Fact]
    public async Task BatchEnrichmentQueue_ExtractsImagePdfAndAudioText_AndSkipsTextCards()
    {
        await using ServiceProvider sp = await BuildInitializedProviderAsync();
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        var sources = new FakeEnrichmentSources();
        using var queue = new IdrakBatchEnrichmentQueueService(
            settings,
            sources,
            sources,
            sources,
            sp.GetRequiredService<IOperationTracker>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<IdrakBatchEnrichmentQueueService>.Instance);

        string png = Path.Combine(_tempRoot, "scan.png");
        string pdf = Path.Combine(_tempRoot, "doc.pdf");
        string wav = Path.Combine(_tempRoot, "memo.wav");
        await File.WriteAllBytesAsync(png, [1]);
        await File.WriteAllBytesAsync(pdf, [2]);
        await File.WriteAllBytesAsync(wav, [3]);

        var enriched = new List<BatchItemEnrichedEvent>();
        queue.ItemEnriched += evt => { lock (enriched) { enriched.Add(evt); } };

        Guid boardId = Guid.NewGuid();
        Guid imageId = Guid.NewGuid(), pdfId = Guid.NewGuid(), audioId = Guid.NewGuid();
        queue.EnqueueItems(
        [
            new BatchEnrichItemRequest(boardId, imageId, CanvasItemType.Image, png, null, "Scan"),
            new BatchEnrichItemRequest(boardId, pdfId, CanvasItemType.Pdf, pdf, null, "Doc"),
            new BatchEnrichItemRequest(boardId, audioId, CanvasItemType.Audio, wav, null, "Memo"),
            new BatchEnrichItemRequest(boardId, Guid.NewGuid(), CanvasItemType.Text, null, "Already text", "Note")
        ]);

        await queue.FlushAsync();
        Assert.Equal(3, enriched.Count);
        Assert.Equal("Line one\nLine two", enriched.Single(e => e.ItemId == imageId).ExtractedText);
        Assert.Equal("PDF text layer", enriched.Single(e => e.ItemId == pdfId).ExtractedText);
        Assert.Equal("Hello there", enriched.Single(e => e.ItemId == audioId).ExtractedText);
        Assert.Equal(4, queue.CurrentProgress.Completed);
        Assert.Equal(0, queue.CurrentProgress.Failed);
        Assert.False(queue.CurrentProgress.IsRunning);
    }

    [Fact]
    public void PerspectiveRectifier_FindsAngledPageCorners_AndFlattensIt()
    {
        // A bright, angled page on a dark desk.
        const int w = 320, h = 240;
        (double X, double Y)[] corners = [(60, 40), (262, 58), (248, 204), (48, 188)];
        float[] px = new float[3 * w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                float v = InsideConvexQuad(corners, x + 0.5, y + 0.5) ? 0.95f : 0.12f;
                int i = y * w + x;
                px[i] = v;
                px[w * h + i] = v;
                px[2 * w * h + i] = v;
            }
        }

        var image = new ImageData(px, 3, h, w);
        (double X, double Y)[]? quad = PerspectiveRectifier.FindPageQuad(image);
        Assert.NotNull(quad);
        for (int i = 0; i < 4; i++)
        {
            Assert.InRange(quad[i].X, corners[i].X - 4, corners[i].X + 4);
            Assert.InRange(quad[i].Y, corners[i].Y - 4, corners[i].Y + 4);
        }

        ImageData flat = PerspectiveRectifier.Rectify(image, quad);
        Assert.InRange(flat.Width, 195, 215);
        Assert.InRange(flat.Height, 140, 160);

        // The rectified page is paper all over: no dark desk left in its interior.
        int plane = flat.Width * flat.Height;
        float minInterior = 1f;
        for (int y = 4; y < flat.Height - 4; y++)
        {
            for (int x = 4; x < flat.Width - 4; x++)
            {
                minInterior = Math.Min(minInterior, flat.Pixels[y * flat.Width + x]);
            }
        }

        Assert.True(plane > 0);
        Assert.True(minInterior > 0.8f, $"Desk pixels remained inside the rectified page (min {minInterior}).");

        // A page that already fills the frame has nothing to rectify.
        var full = new ImageData(Enumerable.Repeat(0.95f, 3 * w * h).ToArray(), 3, h, w);
        Assert.Null(PerspectiveRectifier.FindPageQuad(full));
    }

    private static bool InsideConvexQuad((double X, double Y)[] q, double x, double y)
    {
        for (int i = 0; i < 4; i++)
        {
            (double X, double Y) a = q[i];
            (double X, double Y) b = q[(i + 1) % 4];
            if ((b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X) < 0)
            {
                return false;
            }
        }

        return true;
    }

    private sealed class FakeEnrichmentSources : ISpatialVisionWorkflowPort, IVisionOcrPort, ISpatialAudioWorkflowPort
    {
        private static Task<AiResult<T>> Unused<T>() => Task.FromResult(AiResult<T>.Fail("not used by the queue"));

        public Task<AiResult<OcrLineOverlayResult>> ExtractInteractiveOcrLinesAsync(string imagePath, CancellationToken ct = default) =>
            Task.FromResult(AiResult<OcrLineOverlayResult>.Ok(new OcrLineOverlayResult(10, 10, 0, [], "Line one\nLine two")));

        public Task<AiResult<string>> ExtractTextOrDescribeAsync(string imageOrPdfPath, CancellationToken ct = default) =>
            Task.FromResult(imageOrPdfPath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                ? AiResult<string>.Ok("PDF text layer")
                : AiResult<string>.Fail("images go through line OCR"));

        public Task<AiResult<IReadOnlyList<TimestampedTranscriptSegment>>> TranscribeWithTimestampsAsync(string audioFilePath, CancellationToken ct = default) =>
            Task.FromResult(AiResult<IReadOnlyList<TimestampedTranscriptSegment>>.Ok(
                [new TimestampedTranscriptSegment(1, 0, 0.5, "Hello"), new TimestampedTranscriptSegment(2, 0.5, 1, "there")]));

        public Task<AiResult<byte[]>> RectifyPerspectiveAsync(string imagePath, CancellationToken ct = default) => Unused<byte[]>();
        public Task<AiResult<byte[]>> IsolateForegroundInkAsync(string imagePath, CancellationToken ct = default) => Unused<byte[]>();
        public Task<AiResult<IReadOnlyList<CroppedRegionResult>>> DetectAndCropUiRegionsAsync(string imagePath, CancellationToken ct = default) => Unused<IReadOnlyList<CroppedRegionResult>>();
        public Task<AiResult<byte[]>> CutoutSubjectMaskAsync(string imagePath, CancellationToken ct = default) => Unused<byte[]>();
        public Task<AiResult<IReadOnlyList<ClassifiedGridSymbol>>> ClassifyGridAndSymbolsAsync(string imagePath, CancellationToken ct = default) => Unused<IReadOnlyList<ClassifiedGridSymbol>>();
        public Task<AiResult<BoardPaletteHarmony>> SamplePaletteHarmonyAsync(string imagePath, bool darkSurface = false, CancellationToken ct = default) => Unused<BoardPaletteHarmony>();
        public Task<AiResult<byte[]>> NormalizeScanLightingAsync(string imagePath, bool darkModeTarget = false, CancellationToken ct = default) => Unused<byte[]>();

        public IAsyncEnumerable<LiveDictationUpdate> StreamLiveDictationAsync(IAsyncEnumerable<LiveAudioChunk> audioChunks, CancellationToken ct = default) =>
            AsyncEnumerable.Empty<LiveDictationUpdate>();

        public IAsyncEnumerable<LiveDictationUpdate> StreamMicrophoneDictationAsync(CancellationToken ct = default) =>
            AsyncEnumerable.Empty<LiveDictationUpdate>();

        public Task<AiResult<IReadOnlyList<SplitAudioSegmentResult>>> SplitAudioBySilenceAsync(Guid boardId, string audioFilePath, double minSilenceSeconds = 0.6, double maxSegmentSeconds = 45.0, CancellationToken ct = default) => Unused<IReadOnlyList<SplitAudioSegmentResult>>();
        public Task<AiResult<SubtitleExportResult>> GenerateSubtitlesAsync(string mediaFilePath, IReadOnlyList<TimestampedTranscriptSegment>? existingSegments = null, bool vtt = false, CancellationToken ct = default) => Unused<SubtitleExportResult>();
        public Task<AiResult<SpeechSynthesisResult>> SynthesizeSpeechAsync(Guid boardId, string text, string? languageHint = null, float rate = 1.0f, CancellationToken ct = default) => Unused<SpeechSynthesisResult>();
        public Task<AiResult<IReadOnlyList<AlignedScriptWord>>> AlignAudioToScriptAsync(string audioFilePath, string scriptText, CancellationToken ct = default) => Unused<IReadOnlyList<AlignedScriptWord>>();
    }

    private async Task<ServiceProvider> BuildInitializedProviderAsync()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(_storageOptions);
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();

        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(AppSettings.Default with
        {
            EnableAiFeatures = true,
            EnableBatchDropEnrichment = true,
            IdrakModelsDirectory = _modelsDir
        });
        return sp;
    }

    private static void CreateSyntheticDocumentPng(string path)
    {
        int w = 320, h = 240;
        float[] px = new float[3 * w * h];
        Array.Fill(px, 0.96f); // Light paper background

        void FillBox(int x0, int y0, int bw, int bh, float r, float g, float b)
        {
            for (int y = y0; y < Math.Min(h, y0 + bh); y++)
            {
                for (int x = x0; x < Math.Min(w, x0 + bw); x++)
                {
                    int idx = y * w + x;
                    px[idx] = r;
                    px[w * h + idx] = g;
                    px[2 * w * h + idx] = b;
                }
            }
        }

        // Two dark text lines
        FillBox(30, 35, 220, 14, 0.08f, 0.08f, 0.10f);
        FillBox(30, 75, 190, 14, 0.08f, 0.08f, 0.10f);

        // Checkbox square outline at (30, 120)
        FillBox(30, 120, 28, 3, 0.1f, 0.1f, 0.1f);
        FillBox(30, 145, 28, 3, 0.1f, 0.1f, 0.1f);
        FillBox(30, 120, 3, 28, 0.1f, 0.1f, 0.1f);
        FillBox(55, 120, 3, 28, 0.1f, 0.1f, 0.1f);

        // Colored accent block on right
        FillBox(190, 120, 90, 70, 0.15f, 0.45f, 0.85f);

        byte[] bytes = ImageEncoders.Get("png").Encode(new ImageData(px, 3, h, w));
        File.WriteAllBytes(path, bytes);
    }

    private static void CreateTwoPhraseWav(string path, int sampleRate)
    {
        int totalSamples = sampleRate * 3; // 3 seconds
        float[] samples = new float[totalSamples];

        // Phrase 1: 0.2s -> 1.0s
        for (int i = (int)(0.2 * sampleRate); i < (int)(1.0 * sampleRate); i++)
        {
            samples[i] = 0.45f * MathF.Sin(2 * MathF.PI * 440f * i / sampleRate);
        }

        // Silence: 1.0s -> 1.8s (0.8s)
        // Phrase 2: 1.8s -> 2.6s
        for (int i = (int)(1.8 * sampleRate); i < (int)(2.6 * sampleRate); i++)
        {
            samples[i] = 0.45f * MathF.Sin(2 * MathF.PI * 520f * i / sampleRate);
        }

        var audio = new AudioData(samples, 1, sampleRate);
        using FileStream fs = File.Create(path);
        AudioEncoders.Get("wav").Encode(audio, fs, new AudioEncodeOptions { BitsPerSample = 16 });
    }

    private static async IAsyncEnumerable<LiveAudioChunk> GenerateLiveAudioChunks(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        int sr = 16000;
        int block = 3200; // 0.2s per chunk

        // 0.8s of speech
        for (int k = 0; k < 4; k++)
        {
            ct.ThrowIfCancellationRequested();
            float[] s = new float[block];
            for (int i = 0; i < block; i++)
            {
                s[i] = 0.5f * MathF.Sin(2 * MathF.PI * 330f * i / sr);
            }

            yield return new LiveAudioChunk(s, sr, 1);
            await Task.Delay(5, ct);
        }

        // 0.8s of silence to trigger SilenceSeconds split
        for (int k = 0; k < 4; k++)
        {
            ct.ThrowIfCancellationRequested();
            yield return new LiveAudioChunk(new float[block], sr, 1);
            await Task.Delay(5, ct);
        }
    }

    private sealed class ScriptedSpeechRecognizer : ISpeechRecognizer
    {
        public Device Device => Device.Cpu;
        public IReadOnlySet<string> Languages { get; } = new HashSet<string>(["en", "ar"]);

        public Transcription Transcribe(
            AudioData audio,
            TranscriptionOptions? options = null,
            IProgress<TranscriptionProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            var seg = new TranscriptSegment(0, audio.Duration.TotalSeconds, "Hello Maswadda live note", -0.1f, []);
            var stats = new TranscriptionStats(audio.Duration, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, 0, 1, 1);
            return new Transcription("Hello Maswadda live note", "en", [seg], stats);
        }

        public async IAsyncEnumerable<TranscriptSegment> TranscribeStream(
            IAsyncEnumerable<AudioData> chunks,
            TranscriptionOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public void Dispose()
        {
        }
    }
}
