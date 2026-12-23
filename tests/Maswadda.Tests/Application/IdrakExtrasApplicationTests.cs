using Maswadda.Application.Ports;
using Maswadda.Application.Services.Extras;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure.Ai;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Application;

/// <summary>Pure logic of the model-free Idrak extras (idrak-capabilities.md Part 2).</summary>
public sealed class IdrakExtrasApplicationTests
{
    // ---- S-B1 presets ----

    [Fact]
    public void AudioPresets_HaveLabelsChainsAndResolveCleanVoiceAndCustom()
    {
        Assert.Equal(AudioEnhancePreset.CleanVoice, AudioEnhancePresets.All[0].Preset);
        Assert.All(AudioEnhancePresets.All, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Label));
            Assert.False(string.IsNullOrWhiteSpace(p.Description));
            Assert.False(string.IsNullOrWhiteSpace(p.Chain));
        });
        Assert.Equal(AudioEnhancePresets.All.Count, AudioEnhancePresets.All.Select(p => p.Preset).Distinct().Count());

        Assert.Equal(AudioEnhancePresets.CleanVoiceRnNoiseChain, AudioEnhancePresets.ResolveChain(AudioEnhancePreset.CleanVoice, null, rnNoiseAvailable: true));
        Assert.Equal(AudioEnhancePresets.CleanVoiceSpectralChain, AudioEnhancePresets.ResolveChain(AudioEnhancePreset.CleanVoice, null, rnNoiseAvailable: false));
        Assert.Equal("gain=3", AudioEnhancePresets.ResolveChain(AudioEnhancePreset.Custom, "  gain=3 ", rnNoiseAvailable: false));
        Assert.Throws<ArgumentException>(() => AudioEnhancePresets.ResolveChain(AudioEnhancePreset.Custom, " ", rnNoiseAvailable: false));
    }

    // ---- S-B2 level meter ----

    [Fact]
    public void AudioLevelMeter_ReadsSilenceFullScaleAndHalfScale()
    {
        AudioLevelReading silence = AudioLevelMeter.Measure(new byte[200]);
        Assert.Equal(AudioLevelMeter.FloorDbfs, silence.RmsDbfs);
        Assert.Equal(0, silence.RmsFraction);
        Assert.False(silence.IsClipping);

        byte[] square = Pcm16(Enumerable.Range(0, 100).Select(i => i % 2 == 0 ? short.MaxValue : (short)-short.MaxValue));
        AudioLevelReading full = AudioLevelMeter.Measure(square);
        Assert.True(full.IsClipping);
        Assert.InRange(full.PeakDbfs, -0.1, 0);
        Assert.InRange(full.RmsDbfs, -0.1, 0);

        byte[] half = Pcm16(Enumerable.Range(0, 100).Select(i => i % 2 == 0 ? (short)16384 : (short)-16384));
        AudioLevelReading halfReading = AudioLevelMeter.Measure(half);
        Assert.False(halfReading.IsClipping);
        Assert.InRange(halfReading.PeakDbfs, -6.1, -5.9);
        Assert.InRange(halfReading.PeakFraction, 0.89, 0.91);
    }

    // ---- S-C5 template context ----

    [Fact]
    public void TemplateContextBuilder_FlattensTasksAndAddsDates()
    {
        var cards = new List<TemplateSourceCard>
        {
            new("Agenda", "Text", "Discuss the roadmap"),
            new("Actions", "TaskList", string.Empty, Tasks: [new("Write spec", false), new("Book room", true)]),
            new("Call Ali", "Text", "re: budget", IsTask: true, IsDone: false),
        };

        IReadOnlyDictionary<string, object?> vars = TemplateContextBuilder.Build(
            "Weekly sync", "Team pad", cards, new DateTimeOffset(2026, 12, 23, 9, 30, 0, TimeSpan.Zero));

        Assert.Equal("Weekly sync", vars["title"]);
        Assert.Equal("Team pad", vars["board"]);
        Assert.Equal("2026-12-23", vars["today"]);
        Assert.Equal("2026-12-23 09:30", vars["now"]);
        Assert.Equal("Wednesday", vars["weekday"]);
        Assert.Equal(3, ((List<object?>)vars["cards"]!).Count);
        Assert.Equal(3, ((List<object?>)vars["tasks"]!).Count);
        var open = (List<object?>)vars["open_tasks"]!;
        Assert.Equal(2, open.Count);
        Assert.Equal("Call Ali", ((Dictionary<string, object?>)open[1]!)["text"]);
        var done = (List<object?>)vars["done_tasks"]!;
        Assert.Equal("Actions", ((Dictionary<string, object?>)done.Single()!)["card"]);
        Assert.NotEmpty(TemplateContextBuilder.VariableHelp);
    }

    // ---- S-F1 model fit ----

    [Fact]
    public void ModelFitRules_JudgeTinyTooLargeAndTooBig()
    {
        var laptop = new DeviceMemoryBudget("CPU", 8L << 30, IsGpu: false);

        // Qwen2.5-0.5B Q4: ~400 MB, 24 layers, 2 KV heads of 64.
        var tiny = new ModelSizeFacts(400L << 20, 494_000_000, 24, 2, 64, 32768);
        Assert.Equal(2L * 24 * 2 * 64 * 4096 * 4, ModelFitRules.KeyValueCacheBytes(tiny, 4096, 4));
        ModelFitAssessment a = ModelFitRules.Judge("qwen", "p", "Chat", tiny, laptop, 4096);
        Assert.Equal(ModelFitVerdict.Tiny, a.Verdict);
        Assert.StartsWith("Tiny", a.Reason);

        // A 3B model in Q4 fits in RAM but breaks the tiny rule.
        var mid = new ModelSizeFacts(1800L << 20, 3_000_000_000, 36, 2, 128, 32768);
        Assert.Equal(ModelFitVerdict.TooLargeForTinyRule, ModelFitRules.Judge("3b", "p", "Chat", mid, laptop, 4096).Verdict);

        // A 7B model in bf16 does not fit at all.
        var big = new ModelSizeFacts(14L << 30, 7_000_000_000, 28, 4, 128, 32768);
        ModelFitAssessment b = ModelFitRules.Judge("7b", "p", "Chat", big, laptop, 4096);
        Assert.Equal(ModelFitVerdict.TooBig, b.Verdict);
        Assert.Contains("weights alone", b.Suggestion);

        // A context-heavy case is rescued by the int8 cache suggestion.
        var longContext = new ModelSizeFacts(400L << 20, 494_000_000, 24, 8, 128, 131072);
        ModelFitAssessment c = ModelFitRules.Judge("ctx", "p", "Chat", longContext, laptop, 131072);
        Assert.Equal(ModelFitVerdict.TooBig, c.Verdict);
        Assert.NotNull(c.Suggestion);

        Assert.Equal(ModelFitVerdict.Unknown, ModelFitRules.Judge("x", "p", "Chat", new ModelSizeFacts(0, null, null, null, null, null), laptop, 4096).Verdict);
        Assert.Equal("1.5 GB", ModelFitRules.FormatBytes(1536L << 20));
        Assert.Equal("494M", ModelFitRules.FormatCount(494_000_000));
        Assert.Equal("1.5B", ModelFitRules.FormatCount(1_500_000_000));
    }

    // ---- S-F2 eco mode ----

    [Fact]
    public void EcoModePolicy_CapsThreadsAndMemoryAndDefersOnBattery()
    {
        long ram = 16L << 30;
        EcoModeCaps off = EcoModePolicy.Compute(new EcoModeOptions(), 8, ram, onBattery: false);
        Assert.Equal(0, off.CpuThreads);
        Assert.Null(off.MemoryLimitBytes);
        Assert.False(off.DeferBackgroundWork);

        Assert.True(EcoModePolicy.Compute(new EcoModeOptions(), 8, ram, onBattery: true).DeferBackgroundWork);
        Assert.False(EcoModePolicy.Compute(new EcoModeOptions(PauseBackgroundAiOnBattery: false), 8, ram, onBattery: true).DeferBackgroundWork);

        EcoModeCaps mains = EcoModePolicy.Compute(new EcoModeOptions(Enabled: true), 8, ram, onBattery: false);
        Assert.Equal(4, mains.CpuThreads);
        Assert.Equal(EcoModePolicy.DefaultMemoryCapBytes, mains.MemoryLimitBytes);

        EcoModeCaps battery = EcoModePolicy.Compute(new EcoModeOptions(Enabled: true), 8, 4L << 30, onBattery: true);
        Assert.Equal(2, battery.CpuThreads);
        Assert.Equal(1L << 30, battery.MemoryLimitBytes);

        EcoModeCaps asked = EcoModePolicy.Compute(new EcoModeOptions(true, true, MaxCpuThreads: 64, MaxMemoryMegabytes: 512), 8, ram, onBattery: false);
        Assert.Equal(8, asked.CpuThreads);
        Assert.Equal(512L << 20, asked.MemoryLimitBytes);

        Assert.Contains("4 AI threads", EcoModePolicy.Describe(new EcoModeOptions(Enabled: true), mains, onBattery: false));
    }

    // ---- small records ----

    [Fact]
    public void PortRecords_MapSpansDescribeFixesAndSeek()
    {
        var folded = new FoldedText("abc", [0, 2, 3]); // original "a?bc" with one dropped character
        Assert.Equal((2, 2), folded.MapToSource(1, 2, 4));
        Assert.Equal((0, 2), folded.MapToSource(0, 1, 4));

        var fixes = new Dictionary<TextCleanOptions, int> { [TextCleanOptions.InvisibleCharacters] = 3, [TextCleanOptions.OddSpaces] = 1 };
        var clean = new TextCleanResult("x", fixes);
        Assert.True(clean.Changed);
        Assert.Equal("Removed 3 invisible characters, fixed 1 odd space", clean.Describe());
        Assert.Equal("Text was already clean", new TextCleanResult("x", new Dictionary<TextCleanOptions, int>()).Describe());

        var image = new SpectrogramImage([], 100, 10, TimeSpan.FromSeconds(10), 0, 8000);
        Assert.Equal(TimeSpan.FromSeconds(2.5), image.TimeAt(50, 200));
        Assert.Equal(TimeSpan.FromSeconds(10), image.TimeAt(500, 200));

        Assert.Equal("Everything works", new AiDoctorReport(DateTimeOffset.Now, TimeSpan.Zero, [new DoctorCheck("A", "b", DoctorCheckStatus.Ok, "c")]).Summary);
        Assert.Equal("1 problem, 0 warnings", new AiDoctorReport(DateTimeOffset.Now, TimeSpan.Zero, [new DoctorCheck("A", "b", DoctorCheckStatus.Problem, "c")]).Summary);
    }

    // ---- S-G1 media tool guards ----

    [Fact]
    public async Task MediaProcessTool_ParsesPresetsAndRejectsWrongCards()
    {
        Assert.Equal(AudioEnhancePreset.PhoneCall, MediaProcessTool.ParsePreset("phone_call"));
        Assert.Equal(AudioEnhancePreset.HumRemoval, MediaProcessTool.ParsePreset("HumRemoval"));
        Assert.Null(MediaProcessTool.ParsePreset("karaoke"));

        string root = Path.Combine(Path.GetTempPath(), $"MaswaddaMediaTool_{Guid.NewGuid():N}");
        try
        {
            var items = new InMemoryCanvasItemRepository();
            var vault = new FakeVaultStorageService(root);
            var noop = new NoOpIdrakExtrasServices();
            var tool = new MediaProcessTool(items, vault, noop, noop, new NoOpAiServices(), new NoOpAiServices(), noop);

            CanvasItem note = CanvasItem.Create(Guid.NewGuid(), CanvasItemType.Text, "Note", new CanvasRect(0, 0, 100, 100), StorageMode.Inline, DateTimeOffset.Now, "hi");
            await items.SaveAsync(note);

            MediaProcessToolResult wrongType = await tool.RunAsync(new MediaProcessToolArgs("audio_measure", note.Id));
            Assert.False(wrongType.Ok);
            Assert.Contains("not an Audio card", wrongType.Error);

            Assert.False((await tool.RunAsync(new MediaProcessToolArgs("audio_measure", Guid.NewGuid()))).Ok);
            MediaProcessToolResult unknown = await tool.RunAsync(new MediaProcessToolArgs("explode", note.Id));
            Assert.Contains("Unknown operation", unknown.Error);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static byte[] Pcm16(IEnumerable<short> samples)
    {
        short[] values = samples.ToArray();
        byte[] bytes = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
        {
            bytes[2 * i] = (byte)values[i];
            bytes[(2 * i) + 1] = (byte)(values[i] >> 8);
        }

        return bytes;
    }
}
