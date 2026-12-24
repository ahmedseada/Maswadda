using System.Text;
using Idrak.Abstraction;
using Idrak.Abstraction.Data;
using Idrak.Audio.Abstractions;
using Idrak.Imaging;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Extras;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Ai;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Ai;

/// <summary>The model-free Idrak extras (idrak-capabilities.md Part 2) against the real Idrak libraries.</summary>
[Trait("Category", "Ai")]
public sealed class IdrakExtrasTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _modelsDir;
    private readonly MaswaddaStorageOptions _storageOptions;

    public IdrakExtrasTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaExtrasTests_{Guid.NewGuid():N}");
        _modelsDir = Path.Combine(_tempRoot, "Models");
        Directory.CreateDirectory(_modelsDir);
        _storageOptions = new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        for (int attempt = 0; attempt < 3 && Directory.Exists(_tempRoot); attempt++)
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

    // ---- registration ----

    [Fact]
    public async Task Registration_IdrakReplacesEveryFallback()
    {
        var fallbackOnly = new ServiceCollection();
        fallbackOnly.AddMaswaddaInfrastructure(_storageOptions);
        await using (ServiceProvider plain = fallbackOnly.BuildServiceProvider())
        {
            Assert.IsType<NoOpIdrakExtrasServices>(plain.GetRequiredService<ITextSearchMatcherPort>());
            Assert.IsType<NoOpIdrakExtrasServices>(plain.GetRequiredService<IAiDoctorPort>());
            Assert.NotNull(plain.GetRequiredService<TextUtilsTool>());
            Assert.NotNull(plain.GetRequiredService<MediaProcessTool>());
        }

        await using ServiceProvider sp = await BuildProviderAsync();
        Assert.IsType<IdrakTextSearchService>(sp.GetRequiredService<ITextSearchMatcherPort>());
        Assert.IsType<IdrakTextToolsService>(sp.GetRequiredService<IBidiTextPort>());
        Assert.IsType<IdrakTextToolsService>(sp.GetRequiredService<ITextCleanerPort>());
        Assert.IsType<IdrakTextToolsService>(sp.GetRequiredService<IJsonRepairPort>());
        Assert.IsType<IdrakTextToolsService>(sp.GetRequiredService<ITemplateRenderPort>());
        Assert.IsType<IdrakTextToolsService>(sp.GetRequiredService<IPlaceholderTextPort>());
        Assert.IsType<IdrakAudioToolsService>(sp.GetRequiredService<IAudioEnhancePort>());
        Assert.IsType<IdrakAudioToolsService>(sp.GetRequiredService<ILiveAudioCleanupPort>());
        Assert.IsType<IdrakAudioToolsService>(sp.GetRequiredService<IAudioClipEditorPort>());
        Assert.IsType<IdrakSpectrogramService>(sp.GetRequiredService<ISpectrogramPort>());
        Assert.IsType<IdrakImageToolsService>(sp.GetRequiredService<IImageSmartInvertPort>());
        Assert.IsType<IdrakImageToolsService>(sp.GetRequiredService<ITextStickerPort>());
        Assert.IsType<IdrakImageToolsService>(sp.GetRequiredService<IFontPreviewPort>());
        Assert.IsType<IdrakModelFitAdvisor>(sp.GetRequiredService<IModelFitAdvisorPort>());
        Assert.IsType<IdrakEcoModeService>(sp.GetRequiredService<IEcoModePort>());
        Assert.IsType<IdrakAiDoctorService>(sp.GetRequiredService<IAiDoctorPort>());
    }

    // ---- S-C1 + S-C3 search ----

    [Fact]
    public async Task TextSearch_FindsExactFoldedRomanizedAndFuzzyHitsWithOriginalSpans()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        ITextSearchMatcherPort search = sp.GetRequiredService<ITextSearchMatcherPort>();

        const string note = "اجتماع مع أَحْمَد يوم الأحد حول تقرير المدرسة رقم ١٢ — please receive the files";

        TextSearchHit? exact = search.Find("PLEASE", note);
        Assert.Equal(TextSearchMatchKind.Exact, exact!.Kind);
        Assert.Equal("please", note.Substring(exact.Start, exact.Length));

        // Hamza, harakat and taa marbuta are folded away.
        TextSearchHit? folded = search.Find("احمد", note);
        Assert.Equal(TextSearchMatchKind.Folded, folded!.Kind);
        Assert.Equal("أَحْمَد", note.Substring(folded.Start, folded.Length));
        Assert.Equal(TextSearchMatchKind.Folded, search.Find("المدرسه", note)!.Kind);
        Assert.Equal("١٢", note.Substring(search.Find("12", note)!.Start, 2));

        // A romanized query finds the Arabic word.
        TextSearchHit? romanized = search.Find("ahmad", note, 0, TextSearchOptions.NoTypos);
        Assert.NotNull(romanized);
        Assert.Equal(TextSearchMatchKind.Romanized, romanized.Kind);
        Assert.Contains("حْمَد", note.Substring(romanized.Start, romanized.Length));
        Assert.Equal("تقرير", note.Substring(search.Find("taqrir", note, 0, TextSearchOptions.NoTypos)!.Start, 5));
        Assert.Equal(TextSearchMatchKind.Romanized, search.Find("mohamed", "رسالة من محمد", 0, TextSearchOptions.NoTypos)!.Kind);
        Assert.Equal(TextSearchMatchKind.Romanized, search.Find("ijtima", note, 0, TextSearchOptions.NoTypos)!.Kind);

        // A typo still finds the word; a quote with a small difference is located.
        TextSearchHit? fuzzy = search.Find("recieve", note);
        Assert.Equal(TextSearchMatchKind.Fuzzy, fuzzy!.Kind);
        Assert.Contains("receive", note.Substring(fuzzy.Start, fuzzy.Length));
        Assert.Null(search.Find("recieve", note, 0, TextSearchOptions.NoTypos));

        string longText = string.Join(" ", Enumerable.Repeat("filler words go here", 200)) + " the quick brown fox jumps over the lazy dog " + "tail";
        TextSearchHit? quote = search.Find("the quick brown fox jumped over the lazy dog", longText);
        Assert.NotNull(quote);
        Assert.Contains("quick brown fox jumps", longText.Substring(quote.Start, quote.Length));

        // Searching on from an offset skips earlier hits; a prepared text gives the same hits.
        PreparedSearchText prepared = search.Prepare("cat dog cat");
        Assert.Equal(8, search.Find("cat", prepared, 1)!.Start);
        Assert.Null(search.Find("zebra", prepared));
        Assert.Null(search.Romanize("English only"));
        Assert.False(string.IsNullOrWhiteSpace(search.Romanize("تقرير")));
    }

    // ---- S-C2 bidi ----

    [Fact]
    public async Task Bidi_WrapsOppositeRunsAndPreShapesArabic()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        IBidiTextPort bidi = sp.GetRequiredService<IBidiTextPort>();

        Assert.Equal("plain English", bidi.ToBidiSafe("plain English"));
        Assert.False(bidi.ContainsRightToLeft("plain English"));
        Assert.True(bidi.ContainsRightToLeft("مرحبا"));

        string safe = bidi.ToBidiSafe("ثبّت Windows 11 الآن.", rightToLeft: true);
        Assert.StartsWith("\u200F", safe);
        Assert.Contains("\u2066Windows 11\u2069", safe);
        Assert.EndsWith("الآن.", safe);

        string ltr = bidi.ToBidiSafe("Meeting: اجتماع الفريق\nsecond line");
        Assert.StartsWith("\u200E", ltr);
        Assert.Contains("\u2067اجتماع الفريق\u2069", ltr);
        Assert.Contains("\nsecond line", ltr);

        string shaped = bidi.ToPreShaped("كتب");
        Assert.Equal("\uFE90\uFE98\uFEDB", shaped); // final beh, medial teh, initial kaf: visual order, left to right
        Assert.Single(bidi.ToPreShaped("لا")); // lam-alef becomes one ligature
        Assert.Equal("abc", bidi.ToPreShaped("abc"));
    }

    // ---- S-C6 cleaner ----

    [Fact]
    public async Task Cleaner_RemovesInvisiblesFixesSpacesComposesAndKeepsJoiners()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        ITextCleanerPort cleaner = sp.GetRequiredService<ITextCleanerPort>();

        string dirty = "\uFEFFHel\u200Blo\u00A0world\u0007 cafe\u0301 مـــرحبا 👨\u200D👩";
        TextCleanResult result = cleaner.Clean(dirty);
        Assert.Equal("Hello world café مـــرحبا 👨\u200D👩", result.Text);
        Assert.Equal(1, result.Fixes[TextCleanOptions.ByteOrderMarks]);
        Assert.Equal(1, result.Fixes[TextCleanOptions.InvisibleCharacters]);
        Assert.Equal(1, result.Fixes[TextCleanOptions.OddSpaces]);
        Assert.Equal(1, result.Fixes[TextCleanOptions.ControlCharacters]);
        Assert.True(result.Fixes[TextCleanOptions.ComposeCharacters] >= 1);

        TextCleanResult all = cleaner.Clean("مـــرحبا \u200Fhi  \r\nnext\r", TextCleanOptions.All);
        Assert.Equal("مرحبا hi\nnext\n", all.Text);
        Assert.Equal(3, all.Fixes[TextCleanOptions.Tatweel]);
        Assert.Equal(1, all.Fixes[TextCleanOptions.BidiControls]);

        Assert.False(cleaner.Clean("already clean").Changed);
    }

    // ---- S-C4 JSON ----

    [Fact]
    public async Task JsonRepair_FixesBrokenJsonAndKeepsArabicReadable()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        IJsonRepairPort json = sp.GetRequiredService<IJsonRepairPort>();

        JsonRepairOutcome valid = json.Repair("{\"a\":1}");
        Assert.True(valid.IsValid);
        Assert.False(valid.WasRepaired);
        Assert.Contains("\n", valid.Text);

        JsonRepairOutcome repaired = json.Repair("{name: 'مريم', tags: ['a','b',], // comment\n}");
        Assert.True(repaired.IsValid, repaired.Error);
        Assert.True(repaired.WasRepaired);
        Assert.Contains("مريم", repaired.Text);
        Assert.True(json.IsValidJson(repaired.Text));

        JsonRepairOutcome compact = json.Repair("[1,2,]", indent: false);
        Assert.Equal("[1,2]", compact.Text);

        JsonRepairOutcome hopeless = json.Repair("   ");
        Assert.False(hopeless.IsValid);
        Assert.NotNull(hopeless.Error);
    }

    // ---- S-C5 templates ----

    [Fact]
    public async Task Templates_RenderConnectedCardsAndReportSyntaxErrors()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        ITemplateRenderPort templates = sp.GetRequiredService<ITemplateRenderPort>();

        IReadOnlyDictionary<string, object?> vars = TemplateContextBuilder.Build(
            "Sync",
            "Pad",
            [
                new TemplateSourceCard("Agenda", "Text", "Roadmap"),
                new TemplateSourceCard("Actions", "TaskList", string.Empty, Tasks: [new("Write spec", false), new("Book room", true)]),
            ],
            new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero));

        TemplateRenderOutcome example = templates.Render(TemplateContextBuilder.MeetingMinutesExample, vars);
        Assert.True(example.Succeeded, example.Error);
        Assert.Contains("# Sync — 2026-12-23", example.Output);
        Assert.Contains("## Agenda\nRoadmap", example.Output);
        Assert.Contains("- [ ] Write spec (Actions)", example.Output);
        Assert.Contains("- [x] Book room", example.Output);

        Assert.True(templates.Validate("{{ title | upper }}").Succeeded);
        TemplateRenderOutcome broken = templates.Validate("{% for x in cards %}never closed");
        Assert.False(broken.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(broken.Error));
    }

    // ---- S-C7 placeholder ----

    [Fact]
    public async Task Placeholder_GeneratesCountedReproducibleArabicAndEnglish()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        IPlaceholderTextPort lorem = sp.GetRequiredService<IPlaceholderTextPort>();

        string words = lorem.Generate(PlaceholderLanguage.English, PlaceholderUnit.Words, 12, seed: 5);
        Assert.InRange(words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length, 10, 16);
        Assert.Equal(words, lorem.Generate(PlaceholderLanguage.English, PlaceholderUnit.Words, 12, seed: 5));

        string lines = lorem.Generate(PlaceholderLanguage.Arabic, PlaceholderUnit.Lines, 4, seed: 1);
        Assert.Equal(4, lines.Split('\n').Length);
        Assert.Contains(lines, c => c is >= '\u0600' and <= '\u06FF');

        string paragraphs = lorem.Generate(PlaceholderLanguage.English, PlaceholderUnit.Paragraphs, 3, seed: 2);
        Assert.Equal(3, paragraphs.Split("\n\n").Length);
    }

    // ---- S-B1, S-B2, S-B4 audio ----

    [Fact]
    public async Task AudioTools_EnhanceMeasureTrimCutAndLiveCleanup()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        IAudioEnhancePort enhance = sp.GetRequiredService<IAudioEnhancePort>();
        IAudioClipEditorPort clips = sp.GetRequiredService<IAudioClipEditorPort>();
        ILiveAudioCleanupPort live = sp.GetRequiredService<ILiveAudioCleanupPort>();

        string voice = WriteTestTone(Path.Combine(_tempRoot, "voice.wav"), seconds: 3, leadingSilence: 0.8, trailingSilence: 0.8);

        Assert.True(enhance.ValidateChain("highpass=80, loudness=-16").IsSuccess);
        AiResult<string> rnNoise = enhance.ValidateChain(AudioEnhancePresets.CleanVoiceRnNoiseChain);
        Assert.True(rnNoise.IsSuccess, rnNoise.Message);
        AiResult<string> bad = enhance.ValidateChain("highpass=80, wobble");
        Assert.False(bad.IsSuccess);
        Assert.Contains("wobble", bad.Message);

        AiResult<AudioLoudnessReading> measured = await enhance.MeasureAsync(voice);
        Assert.True(measured.IsSuccess, measured.Message);
        Assert.NotNull(measured.Value!.IntegratedLufs);
        Assert.InRange(measured.Value.Duration.TotalSeconds, 4.5, 4.7);

        foreach (AudioEnhancePresetInfo preset in enhance.Presets)
        {
            string output = Path.Combine(_tempRoot, $"enh_{preset.Preset}.wav");
            AiResult<AudioEnhanceResult> result = await enhance.EnhanceAsync(voice, output, preset.Preset);
            Assert.True(result.IsSuccess, $"{preset.Preset}: {result.Message}");
            Assert.True(File.Exists(output));
            if (preset.Preset == AudioEnhancePreset.Podcast)
            {
                Assert.InRange(result.Value!.After.IntegratedLufs!.Value, -17.5, -14.5);
            }
        }

        AiResult<AudioEnhanceResult> custom = await enhance.EnhanceAsync(voice, Path.Combine(_tempRoot, "custom.mp3"), AudioEnhancePreset.Custom, "gain=-6");
        Assert.True(custom.IsSuccess, custom.Message);
        Assert.InRange(custom.Value!.After.SamplePeakDbfs - custom.Value.Before.SamplePeakDbfs, -7.5, -4.5);

        AiResult<AudioClipResult> trimmed = await clips.TrimSilenceAsync(voice, Path.Combine(_tempRoot, "trimmed.wav"));
        Assert.True(trimmed.IsSuccess, trimmed.Message);
        Assert.InRange(trimmed.Value!.ResultDuration.TotalSeconds, 2.9, 3.6);

        AiResult<AudioClipResult> cut = await clips.CutRangeAsync(voice, Path.Combine(_tempRoot, "cut.wav"), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2.5));
        Assert.True(cut.IsSuccess, cut.Message);
        Assert.InRange(cut.Value!.ResultDuration.TotalSeconds, 1.49, 1.51);
        Assert.False((await clips.CutRangeAsync(voice, Path.Combine(_tempRoot, "none.wav"), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(1))).IsSuccess);

        AiResult<IPcmBlockProcessor> opened = live.Open(44100, 1);
        Assert.True(opened.IsSuccess, opened.Message);
        using (IPcmBlockProcessor processor = opened.Value!)
        {
            byte[] block = new byte[4410 * 2];
            for (int i = 0; i < 4410; i++)
            {
                short s = (short)(Math.Sin(2 * Math.PI * 440 * i / 44100.0) * 8000);
                block[2 * i] = (byte)s;
                block[(2 * i) + 1] = (byte)(s >> 8);
            }

            int total = 0;
            for (int k = 0; k < 10; k++)
            {
                total += processor.Process(block).Length;
            }

            total += processor.Flush().Length;
            Assert.InRange(total, block.Length * 9, block.Length * 11);
            Assert.Contains("agc", processor.Chain);
        }

        Assert.False(live.Open(44100, 1, "loudness=-16").IsSuccess);
    }

    // ---- S-B3 spectrogram ----

    [Fact]
    public async Task Spectrogram_RendersToneAsBrightBandNearItsFrequency()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        ISpectrogramPort spectrogram = sp.GetRequiredService<ISpectrogramPort>();
        string tone = WriteTestTone(Path.Combine(_tempRoot, "tone.wav"), seconds: 2, leadingSilence: 0, trailingSilence: 0, frequency: 1000);

        AiResult<SpectrogramImage> result = await spectrogram.RenderAsync(tone, new SpectrogramRequest(MaxColumns: 300, Bands: 96));
        Assert.True(result.IsSuccess, result.Message);
        SpectrogramImage image = result.Value!;
        Assert.Equal(96, image.Height);
        Assert.InRange(image.Width, 100, 301);
        Assert.Equal(8000, image.MaxFrequency);

        ImageData decoded = ImageFileFormats.Decode(image.Png);
        Assert.Equal(image.Width, decoded.Width);
        float[] pixels = decoded.Pixels;
        int plane = decoded.Width * decoded.Height;
        int column = decoded.Width / 2;
        int brightestRow = Enumerable.Range(0, decoded.Height)
            .OrderByDescending(y => pixels[(y * decoded.Width) + column] + pixels[plane + (y * decoded.Width) + column])
            .First();
        double fromBottom = 1.0 - (brightestRow / (double)(decoded.Height - 1));
        Assert.InRange(fromBottom, 0.2, 0.55); // 1 kHz on a 0–8 kHz mel axis
    }

    // ---- S-E1 smart invert ----

    [Fact]
    public async Task SmartInvert_DetectsLineArtAndKeepsHues()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        IImageSmartInvertPort invert = sp.GetRequiredService<IImageSmartInvertPort>();

        string whiteboard = Path.Combine(_tempRoot, "whiteboard.png");
        int w = 120, h = 80, plane = w * h;
        float[] px = new float[3 * plane];
        Array.Fill(px, 0.97f);
        for (int x = 10; x < 110; x++)
        {
            for (int y = 20; y < 23; y++)
            {
                int i = (y * w) + x;
                px[i] = px[plane + i] = px[(2 * plane) + i] = 0.05f; // black stroke
            }

            for (int y = 50; y < 53; y++)
            {
                int i = (y * w) + x;
                px[i] = 0.9f;
                px[plane + i] = 0.1f;
                px[(2 * plane) + i] = 0.1f; // red marker
            }
        }

        File.WriteAllBytes(whiteboard, ImageFileFormats.EncoderNamed("png").Encode(new ImageData(px, 3, h, w)));

        AiResult<ImageInvertAnalysis> analysis = await invert.AnalyzeAsync(whiteboard);
        Assert.True(analysis.IsSuccess, analysis.Message);
        Assert.True(analysis.Value!.IsLightLineArt);

        AiResult<byte[]> rendered = await invert.RenderInvertedAsync(whiteboard);
        Assert.True(rendered.IsSuccess, rendered.Message);
        ImageData result = ImageFileFormats.Decode(rendered.Value!);
        float[] o = result.Pixels;
        int background = (5 * w) + 5, stroke = (21 * w) + 50, marker = (51 * w) + 50;
        Assert.True(o[background] < 0.2f, "the page turns dark");
        Assert.True(o[stroke] > 0.8f, "black ink turns light");
        Assert.True(o[marker] > o[plane + marker] + 0.2f && o[marker] > o[(2 * plane) + marker] + 0.2f, "red stays red");

        Assert.False((await invert.RenderInvertedAsync(Path.Combine(_tempRoot, "missing.png"))).IsSuccess);
    }

    // ---- S-E2 sticker, S-E3 font preview ----

    [Fact]
    public async Task StickerAndFontPreview_RenderArabicAndListFontFacts()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        ITextStickerPort stickers = sp.GetRequiredService<ITextStickerPort>();
        IFontPreviewPort fonts = sp.GetRequiredService<IFontPreviewPort>();
        string arial = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf");
        if (!File.Exists(arial))
        {
            return; // no system fonts on this machine
        }

        AiResult<TextStickerImage> transparent = await stickers.RenderAsync(new TextStickerRequest("العلم نور — knowledge is light", FontSize: 40));
        Assert.True(transparent.IsSuccess, transparent.Message);
        Assert.Equal(6, transparent.Value!.Png[25]); // RGBA
        Assert.True(transparent.Value.Width > 100 && transparent.Value.Height > 40);

        AiResult<TextStickerImage> filled = await stickers.RenderAsync(new TextStickerRequest("مرحبا", FontPath: arial, BackgroundHex: "#FFF8E1"));
        Assert.True(filled.IsSuccess, filled.Message);
        Assert.Equal(filled.Value!.Width, ImageFileFormats.Decode(filled.Value.Png).Width);
        Assert.False((await stickers.RenderAsync(new TextStickerRequest("  "))).IsSuccess);

        Assert.True(fonts.CanPreview(arial));
        Assert.False(fonts.CanPreview("notes.txt"));
        AiResult<FontPreview> preview = await fonts.InspectAsync(arial);
        Assert.True(preview.IsSuccess, preview.Message);
        FontFaceSummary face = preview.Value!.Faces[0];
        Assert.Contains("Arial", face.Family);
        Assert.Contains("Latin", face.CoveredScripts);
        Assert.Contains("Arabic", face.CoveredScripts);
        Assert.Contains("arab", face.OpenTypeScripts);
        Assert.NotEmpty(face.Features);
        Assert.True(face.GlyphCount > 1000);
        Assert.Equal(preview.Value.SampleWidth, ImageFileFormats.Decode(preview.Value.SamplePng).Width);
    }

    // ---- S-F1, S-F2, S-F3 device fit ----

    [Fact]
    public async Task ModelFit_IsIdraksLoadPlan_ReadWithoutLoadingTheModel()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        IModelFitAdvisorPort advisor = sp.GetRequiredService<IModelFitAdvisorPort>();

        AiResult<IReadOnlyList<ModelFitAssessment>> none = await advisor.AssessInstalledAsync();
        Assert.True(none.IsSuccess, none.Message);
        Assert.Empty(none.Value!);

        string folder = Path.Combine(_modelsDir, "tiny-qwen");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "config.json"),
            """{"architectures":["Qwen2ForCausalLM"],"num_hidden_layers":4,"num_attention_heads":8,"num_key_value_heads":2,"hidden_size":256,"intermediate_size":512,"vocab_size":1000,"max_position_embeddings":2048}""");
        WriteSafetensors(Path.Combine(folder, "model.safetensors"), ("embed", [1000, 256]), ("lm_head", [1000, 256]));

        AiResult<ModelFitAssessment> assessed = await advisor.AssessAsync(folder, contextTokens: 4096);
        Assert.True(assessed.IsSuccess, assessed.Message);
        ModelFitAssessment fit = assessed.Value!;
        Assert.Equal(IdrakLoadPlanner.SpecOf(folder)!.ParameterCount, fit.ParameterCount);   // Idrak's spec, not the file's bytes
        Assert.Equal(2048, fit.ContextTokens); // capped at the model's own limit
        Assert.True(fit.KeyValueCacheBytes > 0);
        Assert.Equal(MachineFitVerdict.Fits, fit.Verdict);
        Assert.Contains("2048 tokens", fit.Reason, StringComparison.Ordinal);

        Assert.False((await advisor.AssessAsync(Path.Combine(_modelsDir, "missing"))).IsSuccess);
    }

    [Fact]
    public async Task AiDoctor_ReportsDevicesModelsFilesAndPassesTheCpuSelfTest()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        AiResult<AiDoctorReport> report = await sp.GetRequiredService<IAiDoctorPort>().RunAsync(includeSelfTest: true);
        Assert.True(report.IsSuccess, report.Message);
        IReadOnlyList<DoctorCheck> checks = report.Value!.Checks;
        Assert.Contains(checks, c => c.Area == "Devices");
        Assert.Contains(checks, c => c.Area == "Models" && c.Name == "Chat model" && c.Status == DoctorCheckStatus.Info && c.Fix is not null);
        Assert.Contains(checks, c => c.Area == "Files" && c.Name == "RNNoise model");
        Assert.Contains(checks, c => c.Area == "Self-test" && c.Name == "CPU" && c.Status == DoctorCheckStatus.Ok);
        Assert.False(string.IsNullOrWhiteSpace(report.Value.Summary));
    }

    // ---- S-G1, S-G3 MCP tool operations ----

    [Fact]
    public async Task TextUtilsAndMediaTools_RunOnRealServices()
    {
        await using ServiceProvider sp = await BuildProviderAsync();
        TextUtilsTool text = new(
            sp.GetRequiredService<ITextSearchMatcherPort>(),
            sp.GetRequiredService<IJsonRepairPort>(),
            sp.GetRequiredService<ITextCleanerPort>());

        Assert.True(text.Run(new TextUtilsToolArgs("json_repair", "{a:1,}")).Changed);
        TextUtilsToolResult located = text.Run(new TextUtilsToolArgs("fuzzy_locate", "see the attached recipt please", Query: "receipt"));
        Assert.Equal("recipt", located.Match);
        Assert.Equal("fuzzy", located.MatchKind);
        Assert.False(string.IsNullOrWhiteSpace(text.Run(new TextUtilsToolArgs("romanize", "محمد")).Text));
        Assert.Equal("a b", text.Run(new TextUtilsToolArgs("normalize", "a\u00A0b")).Text);
        Assert.False(text.Run(new TextUtilsToolArgs("shout", "x")).Ok);
        Assert.False(text.Run(new TextUtilsToolArgs("fuzzy_locate", "x")).Ok);

        var items = new InMemoryCanvasItemRepository();
        var vault = new FakeVaultStorageService(Path.Combine(_tempRoot, "Vault"));
        Guid board = Guid.NewGuid();
        string stored = vault.AllocateVaultFilePath(board, ".wav", out string relative);
        WriteTestTone(stored, seconds: 1, leadingSilence: 0.5, trailingSilence: 0.5);
        CanvasItem audio = CanvasItem.Create(board, CanvasItemType.Audio, "Memo", new CanvasRect(0, 0, 200, 80), StorageMode.VaultManaged, DateTimeOffset.Now, filePath: relative);
        await items.SaveAsync(audio);

        var media = new MediaProcessTool(
            items,
            vault,
            sp.GetRequiredService<IAudioEnhancePort>(),
            sp.GetRequiredService<IAudioClipEditorPort>(),
            sp.GetRequiredService<IAudioProcessingPort>(),
            sp.GetRequiredService<IVaultImageCompactorPort>(),
            sp.GetRequiredService<IImageSmartInvertPort>());

        MediaProcessToolResult measured = await media.RunAsync(new MediaProcessToolArgs("audio_measure", audio.Id));
        Assert.True(measured.Ok, measured.Error);
        Assert.Contains("LUFS", measured.Summary);

        MediaProcessToolResult trimmed = await media.RunAsync(new MediaProcessToolArgs("audio_trim_silence", audio.Id));
        Assert.True(trimmed.Ok, trimmed.Error);
        Assert.True(vault.FileExists(trimmed.VaultPath!));

        MediaProcessToolResult enhanced = await media.RunAsync(new MediaProcessToolArgs("audio_enhance", audio.Id, Preset: "podcast", Format: "mp3"));
        Assert.True(enhanced.Ok, enhanced.Error);
        Assert.EndsWith(".mp3", enhanced.VaultPath);
        Assert.False((await media.RunAsync(new MediaProcessToolArgs("image_invert", audio.Id))).Ok);
    }

    // ---- helpers ----

    private Task<ServiceProvider> BuildProviderAsync() => BuildProviderAsync(_storageOptions, _modelsDir);

    internal static async Task<ServiceProvider> BuildProviderAsync(MaswaddaStorageOptions storageOptions, string modelsDir)
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(storageOptions);
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        services.AddSingleton<IClipboardPort, FakeClipboardPort>();
        ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with
        {
            EnableAiFeatures = true,
            IdrakModelsDirectory = modelsDir,
        });
        return sp;
    }

    /// <summary>Runs only when IDRAK_RNNOISE_MODEL names RNNoise's weights (.rnnn).</summary>
    [Fact]
    public async Task RnNoise_CleansAVoice_ByFileAndLive()
    {
        if (Environment.GetEnvironmentVariable("IDRAK_RNNOISE_MODEL") is not { Length: > 0 } model)
        {
            return;
        }

        await using ServiceProvider sp = await BuildProviderAsync();
        string voice = WriteTestTone(Path.Combine(_tempRoot, "voice.wav"), seconds: 2, leadingSilence: 0.5, trailingSilence: 0.5);

        AiResult<AudioEnhanceResult> enhanced = await sp.GetRequiredService<IAudioEnhancePort>()
            .EnhanceAsync(voice, Path.Combine(_tempRoot, "clean.wav"), AudioEnhancePreset.CleanVoice);
        Assert.True(enhanced.IsSuccess, enhanced.Message);
        Assert.Contains("rnnoise", enhanced.Value!.Chain);

        AudioData audio = AudioCodecs.Decode(voice);
        AudioData cleaned = IdrakAudioProcessingService.RnNoisePipeline(model).Apply(audio);
        Assert.Equal(audio.Duration.TotalSeconds, cleaned.Duration.TotalSeconds, 1);

        AiResult<IPcmBlockProcessor> live = sp.GetRequiredService<ILiveAudioCleanupPort>().Open(48000, 1);
        Assert.True(live.IsSuccess, live.Message);
        live.Value!.Dispose();
    }

    /// <summary>A mono 44.1 kHz WAV: silence, a tone with a little 50 Hz hum and noise, silence.</summary>
    private static string WriteTestTone(string path, double seconds, double leadingSilence, double trailingSilence, double frequency = 220)
    {
        const int rate = 44100;
        int lead = (int)(leadingSilence * rate), body = (int)(seconds * rate), tail = (int)(trailingSilence * rate);
        float[] samples = new float[lead + body + tail];
        var random = new Random(3);
        for (int i = 0; i < body; i++)
        {
            double t = i / (double)rate;
            samples[lead + i] = (float)((0.3 * Math.Sin(2 * Math.PI * frequency * t))
                + (0.15 * Math.Sin(2 * Math.PI * frequency * 2.01 * t))
                + (0.02 * Math.Sin(2 * Math.PI * 50 * t))
                + (0.005 * (random.NextDouble() - 0.5)));
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, AudioEncoders.For(".wav").Encode(new AudioData(samples, 1, rate), new AudioEncodeOptions { BitsPerSample = 16 }));
        return path;
    }

    /// <summary>A minimal F32 safetensors file with the given tensor shapes.</summary>
    private static void WriteSafetensors(string path, params (string Name, int[] Shape)[] tensors)
    {
        var header = new StringBuilder("{");
        long offset = 0;
        for (int i = 0; i < tensors.Length; i++)
        {
            long bytes = 4L * tensors[i].Shape.Aggregate(1L, (a, b) => a * b);
            header.Append($"\"{tensors[i].Name}\":{{\"dtype\":\"F32\",\"shape\":[{string.Join(",", tensors[i].Shape)}],\"data_offsets\":[{offset},{offset + bytes}]}}");
            header.Append(i + 1 < tensors.Length ? "," : string.Empty);
            offset += bytes;
        }

        header.Append('}');
        byte[] json = Encoding.UTF8.GetBytes(header.ToString());
        int padded = (json.Length + 7) / 8 * 8;
        using FileStream stream = File.Create(path);
        stream.Write(BitConverter.GetBytes((long)padded));
        stream.Write(json);
        stream.Write(Enumerable.Repeat((byte)' ', padded - json.Length).ToArray());
        stream.Write(new byte[offset]);
    }
}

/// <summary>Runs alone: eco mode changes Idrak's process-wide thread and memory caps.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class IdrakGlobalComputeCollection
{
    public const string Name = "Idrak global compute settings";
}

/// <summary>Eco mode (S-F2) against the real Idrak runtime, isolated from parallel tests.</summary>
[Trait("Category", "Ai")]
[Collection(IdrakGlobalComputeCollection.Name)]
public sealed class IdrakExtrasEcoModeTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaEcoTests_{Guid.NewGuid():N}");
    private readonly MaswaddaStorageOptions _storageOptions;
    private readonly string _modelsDir;

    public IdrakExtrasEcoModeTests()
    {
        _modelsDir = Path.Combine(_tempRoot, "Models");
        Directory.CreateDirectory(_modelsDir);
        _storageOptions = new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the OS temp cleaner removes leftovers.
        }
    }

    [Fact]
    public async Task EcoMode_AppliesAndRestoresRuntimeCaps()
    {
        await using ServiceProvider sp = await IdrakExtrasTests.BuildProviderAsync(_storageOptions, _modelsDir);
        IEcoModePort eco = sp.GetRequiredService<IEcoModePort>();
        int before = ComputeResources.MaxCpuThreads;
        long? memoryBefore = ComputeResources.CpuMemoryLimit;
        try
        {
            EcoModeStatus on = eco.Apply(new EcoModeOptions(Enabled: true, MaxCpuThreads: 1, MaxMemoryMegabytes: 6144));
            Assert.True(on.Enabled);
            Assert.Equal(1, ComputeResources.MaxCpuThreads);
            Assert.Equal(6144L << 20, ComputeResources.CpuMemoryLimit);
            Assert.Contains("Eco mode", on.Summary);

            EcoModeStatus off = eco.Apply(new EcoModeOptions(Enabled: false, PauseBackgroundAiOnBattery: false));
            Assert.False(off.Enabled);
            Assert.Equal(before, ComputeResources.MaxCpuThreads);
            Assert.Equal(memoryBefore, ComputeResources.CpuMemoryLimit);
            Assert.False(eco.ShouldDeferBackgroundWork);
        }
        finally
        {
            ComputeResources.MaxCpuThreads = before;
            ComputeResources.CpuMemoryLimit = memoryBefore;
        }
    }

}
