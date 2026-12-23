using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Idrak.Abstraction.Retrieval;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Search;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Application.Services.Extras;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Ai;

/// <summary>A catalog with a fixed set of "registered" architectures; decoder sizes come from the config's "test_params".</summary>
internal sealed class FakeArchitectureCatalog : IModelArchitectureCatalog
{
    public bool IsDecoder(string architecture) => architecture is "Qwen3ForCausalLM" or "Qwen2ForCausalLM" or "Qwen2VLForConditionalGeneration";
    public bool IsEncoder(string architecture) => architecture is "BertModel" or "BertForSequenceClassification";
    public bool IsSeq2Seq(string architecture) => architecture == "T5ForConditionalGeneration";
    public bool IsSpeechRecognizer(string architecture) => architecture == "WhisperForConditionalGeneration";
    public bool IsSpeechSynthesizer(string architecture) => architecture == "VitsModel";
    public bool IsImageModel(string architecture) => architecture == "CrnnForLineRecognition";
    public bool IsVisionLanguage(string architecture, JsonObject config) => config["vision_config"] is JsonObject;
    public long? DecoderParameters(string architecture, JsonObject config) => (long?)config["test_params"];
    public string? GgufArchitecture(string ggufArchitecture) => null;
}

internal sealed class FakeSettingsService(AppSettings initial) : ISettingsService
{
    public AppSettings Current { get; private set; } = initial;

    public event Action<AppSettings>? SettingsChanged;

    public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);

    public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        Current = settings;
        SettingsChanged?.Invoke(settings);
        return Task.CompletedTask;
    }

    public Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default) => Task.FromResult(Current = AppSettings.Default);
}

[Trait("Category", "Ai")]
public sealed class E1ModelPolicyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaE1Policy_{Guid.NewGuid():N}");

    public E1ModelPolicyTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private void Model(string relative, string arch, long? parameters = null, int weightBytes = 64, string extraJson = "", string weightsFile = "model.safetensors")
    {
        string folder = Path.Combine(_root, relative);
        Directory.CreateDirectory(folder);
        string p = parameters is null ? string.Empty : $", \"test_params\": {parameters}";
        File.WriteAllText(Path.Combine(folder, "config.json"), $"{{\"architectures\": [\"{arch}\"]{p}{extraJson}}}");
        File.WriteAllBytes(Path.Combine(folder, weightsFile), new byte[weightBytes]);
    }

    private IdrakModelLocator Locator(AppSettings? settings = null)
    {
        var options = new IdrakAiOptions { SearchIdrakCaches = false };
        options.ExtraRoots.Add(_root);
        return new IdrakModelLocator(new FakeSettingsService(settings ?? AppSettings.Default), NullLogger<IdrakModelLocator>.Instance, options, new FakeArchitectureCatalog());
    }

    [Fact]
    public void ChatModel_IsTheSmallestWithinTheTinyGate_AndNeverTheBigOne()
    {
        Model("Qwen/Qwen3-1.7B/70d244cc86cc", "Qwen3ForCausalLM", 1_700_000_000);
        Model("Qwen/Qwen3-0.6B/c1899de289a0", "Qwen3ForCausalLM", 596_000_000);
        Model("Qwen/Qwen3-4B/1cfa9a720891", "Qwen3ForCausalLM", 4_000_000_000);

        IdrakModelLocator locator = Locator();
        SlotResolution chat = locator.Resolve(AiModelSlot.Chat);

        Assert.Equal("Qwen/Qwen3-0.6B", chat.Chosen?.Name);
        Assert.Equal(2, chat.TooBigForTier.Count);
        Assert.Contains(chat.TooBigForTier, m => m.Name == "Qwen/Qwen3-1.7B");
    }

    [Fact]
    public void StandardTier_PicksTheLargestModelThatFits()
    {
        Model("small", "Qwen3ForCausalLM", 596_000_000);
        Model("mid", "Qwen3ForCausalLM", 1_700_000_000);
        Model("huge", "Qwen3ForCausalLM", 8_000_000_000);

        SlotResolution chat = Locator().Resolve(AiModelSlot.Chat, AiModelTier.Standard);

        Assert.Equal("mid", chat.Chosen?.Name);
        Assert.Single(chat.TooBigForTier);
    }

    [Fact]
    public void VisionLanguageModels_AreNeverUsedForText_AtAnyTier()
    {
        Model("Qwen2-VL-2B", "Qwen2VLForConditionalGeneration", 400_000_000, extraJson: ", \"vision_config\": {\"depth\": 2}");

        IdrakModelLocator locator = Locator();
        DiscoveredIdrakModel vlm = Assert.Single(locator.DiscoverInstalledModels());

        Assert.Equal(IdrakModelRole.VisionLanguage, vlm.Role);
        Assert.False(vlm.IsUsable);
        Assert.Contains("vision-language", vlm.Rejection);
        foreach (AiModelTier tier in Enum.GetValues<AiModelTier>())
        {
            Assert.Null(locator.Resolve(AiModelSlot.Chat, tier).Chosen);
        }
    }

    [Fact]
    public void UnknownArchitecture_AndTorchOnlyFolders_AreRejectedWithAReason()
    {
        Model("mms-tts-ara", "MysteryForCausalLM", 50_000_000);
        Model("camelbert-sentiment", "BertForSequenceClassification", weightsFile: "pytorch_model.bin");

        List<DiscoveredIdrakModel> all = [.. Locator().DiscoverInstalledModels()];

        DiscoveredIdrakModel unknown = all.Single(m => m.Name == "mms-tts-ara");
        Assert.Equal(IdrakModelRole.Unknown, unknown.Role);
        Assert.Contains("not registered", unknown.Rejection);
        DiscoveredIdrakModel torch = all.Single(m => m.Name == "camelbert-sentiment");
        Assert.Contains(".bin", torch.Rejection);
        Assert.Null(Locator().FindChatModel());
    }

    [Fact]
    public void Roles_ComeFromRegistries_CoderTtsWhisperAndSeq2Seq()
    {
        Model("Qwen/Qwen2.5-Coder-0.5B/8123ea2e9354", "Qwen2ForCausalLM", 494_000_000);
        Model("Qwen/Qwen3-0.6B/c1899de289a0", "Qwen3ForCausalLM", 596_000_000);
        Model("facebook/mms-tts-ara/afba26a4b470", "VitsModel");
        Model("openai/whisper-base/e37978b90ca9", "WhisperForConditionalGeneration", weightBytes: 100, extraJson: ", \"d_model\": 512");
        Model("openai/whisper-small/abcdef123456", "WhisperForConditionalGeneration", weightBytes: 300, extraJson: ", \"d_model\": 768");
        Model("t5-small", "T5ForConditionalGeneration");
        Model("test-tiny-qwen", "Qwen3ForCausalLM", 2_000_000);

        IdrakModelLocator locator = Locator();

        Assert.Equal("Qwen/Qwen3-0.6B", locator.FindChatModel()?.Name);
        Assert.Equal("Qwen/Qwen2.5-Coder-0.5B", locator.FindFimModel()?.Name);
        Assert.Equal("facebook/mms-tts-ara", locator.FindVitsModel()?.Name);
        Assert.Equal("openai/whisper-base", locator.FindWhisperModel()?.Name);
        Assert.Equal("openai/whisper-small", locator.Resolve(AiModelSlot.Speech, AiModelTier.Standard).Chosen?.Name);
        DiscoveredIdrakModel t5 = locator.DiscoverInstalledModels().Single(m => m.Name == "t5-small");
        Assert.Equal(IdrakModelRole.Seq2Seq, t5.Role);
        Assert.False(t5.IsUsable);
    }

    [Fact]
    public void PartialDownloads_AreNotUsed()
    {
        Model("half", "Qwen3ForCausalLM", 596_000_000);
        File.WriteAllText(Path.Combine(_root, "half", "model-00002.safetensors.part"), "x");

        DiscoveredIdrakModel half = Assert.Single(Locator().DiscoverInstalledModels());
        Assert.Contains("not finished", half.Rejection);
    }

    [Fact]
    public void LinkedFolders_AreSearched()
    {
        string outside = Path.Combine(_root, "..", $"MaswaddaE1Linked_{Guid.NewGuid():N}", "crnn-v3.1");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "config.json"), "{\"architectures\": [\"CrnnForLineRecognition\"]}");
        File.WriteAllBytes(Path.Combine(outside, "model.safetensors"), new byte[3000]);
        try
        {
            var options = new IdrakAiOptions { SearchIdrakCaches = false };
            var locator = new IdrakModelLocator(new FakeSettingsService(AppSettings.Default with { LinkedModelFolders = outside }), NullLogger<IdrakModelLocator>.Instance, options, new FakeArchitectureCatalog());
            DiscoveredIdrakModel crnn = Assert.IsType<DiscoveredIdrakModel>(locator.FindCrnnModel());
            Assert.True(crnn.IsLinked);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(outside)!, recursive: true);
        }
    }

    [Fact]
    public void TierLimits_AreSharedWithTheModelFitRules()
    {
        Assert.Equal(AiTierLimits.TinyMaxDecoderParameters, ModelFitRules.TinyMaxParameters);
        Assert.Equal(AiTierLimits.Tiny.MaxDecoderParameters, ModelTierPolicy.Limits(AiModelTier.Tiny).MaxDecoderParameters);
        var facts = new ModelSizeFacts(3_000_000_000, 1_500_000_000, null, null, null, null);
        var laptop = new DeviceMemoryBudget("CPU", 64L << 30, false);
        Assert.Equal(ModelFitVerdict.TooLargeForTinyRule, ModelFitRules.Judge("m", "p", "Chat", facts, laptop, 2048).Verdict);
        Assert.Equal(ModelFitVerdict.Tiny, ModelFitRules.Judge("m", "p", "Chat", facts, laptop, 2048, AiModelTier.Standard).Verdict);
    }
}

[Trait("Category", "Ai")]
public sealed class E1ReadinessAndMessageTests
{
    private static readonly MachineProfileInfo Laptop8Gb = new(8, 8L << 30, 5L << 30, null, null, "CPU", 7);

    private static DiscoveredIdrakModel Chat(string name, long parameters) =>
        new(name, $@"C:\models\{name}", IdrakModelRole.Chat, "Qwen3ForCausalLM", false) { Parameters = parameters, DiskBytes = parameters * 2 };

    private static SlotResolution Resolution(AiModelSlot slot, DiscoveredIdrakModel? chosen = null, IReadOnlyList<DiscoveredIdrakModel>? tooBig = null, IReadOnlyList<DiscoveredIdrakModel>? noFit = null) =>
        new(slot, chosen, [], tooBig ?? [], noFit ?? []);

    private static AppSettings On => AppSettings.Default with { EnableAiFeatures = true };

    [Fact]
    public void AiOff_SaysHowToTurnItOn()
    {
        AiFeatureReadiness r = AiReadinessEvaluator.Evaluate(AiFeatureCatalog.Get(AiFeatureId.Summarize), AppSettings.Default, Resolution(AiModelSlot.Chat), Laptop8Gb);
        Assert.Equal(AiReadinessState.AiOff, r.State);
        Assert.False(r.CanRun);
        Assert.Contains("Enable AI features", r.Message);
        Assert.Contains(AiGuidance.SettingsPath, r.Message);
        Assert.Equal(AiFixKind.TurnOnAi, r.Fix?.Kind);
        Assert.DoesNotContain("Phase 2", r.Message);
    }

    [Fact]
    public void FeatureSwitchOff_NamesTheSwitch()
    {
        AiFeatureReadiness r = AiReadinessEvaluator.Evaluate(AiFeatureCatalog.Get(AiFeatureId.Transcribe), On with { EnableVoiceTranscription = false }, Resolution(AiModelSlot.Speech), Laptop8Gb);
        Assert.Equal(AiReadinessState.FeatureOff, r.State);
        Assert.Contains("Voice transcription", r.Message);
    }

    [Fact]
    public void MissingModel_NamesTheTinyModel_ItsSize_AndOffersTheDownload()
    {
        AiFeatureReadiness r = AiReadinessEvaluator.Evaluate(AiFeatureCatalog.Get(AiFeatureId.Transcribe), On, Resolution(AiModelSlot.Speech), Laptop8Gb);
        Assert.Equal(AiReadinessState.ModelMissing, r.State);
        Assert.Contains("whisper-base", r.Message);
        Assert.Contains("MB", r.Message);
        Assert.Equal(AiFixKind.DownloadModel, r.Fix?.Kind);
        Assert.Equal("whisper-base", r.Fix?.ModelKey);
    }

    [Fact]
    public void FimWithoutACoder_ExplainsTheChatModelCannotFillIn()
    {
        AiFeatureReadiness r = AiReadinessEvaluator.Evaluate(AiFeatureCatalog.Get(AiFeatureId.CodeCompletion), On, Resolution(AiModelSlot.Coder), Laptop8Gb, Chat("Qwen/Qwen3-0.6B", 596_000_000));
        Assert.False(r.CanRun);
        Assert.Contains("Qwen/Qwen3-0.6B is a chat model", r.Message);
        Assert.Contains("Qwen2.5-Coder-0.5B", r.Message);
        Assert.Equal("qwen2.5-coder-0.5b", r.Fix?.ModelKey);
    }

    [Fact]
    public void OnlyTooBigModels_SaysTheTierLimit_AndTheTinyAlternative()
    {
        AiFeatureReadiness r = AiReadinessEvaluator.Evaluate(AiFeatureCatalog.Get(AiFeatureId.Summarize), On, Resolution(AiModelSlot.Chat, tooBig: [Chat("Qwen/Qwen3-1.7B", 1_700_000_000)]), Laptop8Gb);
        Assert.Equal(AiReadinessState.ModelTooBigForTier, r.State);
        Assert.Contains("Qwen/Qwen3-1.7B (1.7B parameters)", r.Message);
        Assert.Contains("Tiny tier", r.Message);
        Assert.Contains("Qwen3-0.6B", r.Message);
    }

    [Fact]
    public void NotEnoughMemory_SaysWhatIsNeededAgainstWhatTheMachineHas()
    {
        var big = Chat("Qwen/Qwen3-4B", 4_000_000_000);
        var tiny = new MachineProfileInfo(4, 4L << 30, 1L << 30, null, null, "CPU", 3);
        AiFeatureReadiness r = AiReadinessEvaluator.Evaluate(AiFeatureCatalog.Get(AiFeatureId.Summarize), On with { ModelTier = AiModelTier.Standard }, Resolution(AiModelSlot.Chat, noFit: [big]), tiny);
        Assert.Equal(AiReadinessState.NotEnoughMemory, r.State);
        Assert.NotNull(r.Needed);
        Assert.Contains("free of", r.Available);
        Assert.Contains("Qwen3-0.6B", r.Message);
        Assert.Equal(AiFixKind.UseTinyAlternative, r.Fix?.Kind);
        Assert.Equal(AiModelTier.Tiny, r.Fix?.Tier);
    }

    [Fact]
    public void Ready_NamesTheModelAndTheDevice()
    {
        AiFeatureReadiness r = AiReadinessEvaluator.Evaluate(AiFeatureCatalog.Get(AiFeatureId.Summarize), On, Resolution(AiModelSlot.Chat, Chat("Qwen/Qwen3-0.6B", 596_000_000)), Laptop8Gb, deviceFor: _ => DeviceChoice.Cpu());
        Assert.True(r.CanRun);
        Assert.Contains("Qwen/Qwen3-0.6B", r.Message);
        Assert.Contains("on CPU", r.Message);
    }

    [Fact]
    public void FallbackFeatures_RunWithoutTheirModel_AndSaySo()
    {
        AiFeatureReadiness search = AiReadinessEvaluator.Evaluate(AiFeatureCatalog.Get(AiFeatureId.HybridSearch), AppSettings.Default, Resolution(AiModelSlot.Embedding), Laptop8Gb);
        Assert.Equal(AiReadinessState.ReadyWithFallback, search.State);
        Assert.Contains("keyword search only", search.Message);

        AiFeatureReadiness tag = AiReadinessEvaluator.Evaluate(AiFeatureCatalog.Get(AiFeatureId.AutoTag), On, Resolution(AiModelSlot.Chat), Laptop8Gb);
        Assert.Equal(AiReadinessState.ReadyWithFallback, tag.State);
        Assert.Contains("keyword matching", tag.Message);
    }

    [Fact]
    public void FeaturesDeclareAMinimumTier_AndEveryCurrentFeatureRunsAtTiny()
    {
        Assert.All(AiFeatureCatalog.All, f => Assert.Equal(AiModelTier.Tiny, f.MinimumTier));
        var needsStandard = AiFeatureCatalog.Get(AiFeatureId.Summarize) with { MinimumTier = AiModelTier.Standard };
        AiFeatureReadiness r = AiReadinessEvaluator.Evaluate(needsStandard, On, Resolution(AiModelSlot.Chat), Laptop8Gb);
        Assert.Equal(AiReadinessState.NeedsHigherTier, r.State);
        Assert.Equal(AiFixKind.SwitchTier, r.Fix?.Kind);
    }

    [Fact]
    public void SettingLists_RoundTrip()
    {
        Assert.Equal("Chat=cpu;Speech=cuda:0", AiSettingLists.JoinMap(AiSettingLists.Map("Speech=cuda:0; Chat=cpu")));
        Assert.Equal(2, AiSettingLists.Paths(AiSettingLists.JoinPaths(["C:/a", "D:/b", "c:/A"])).Count);
        Assert.Null(AiSettingLists.JoinPaths([]));
    }

    [Fact]
    public void Guidance_FormatsSizes_AndMapsExceptions()
    {
        Assert.Equal("1.4 GB", AiGuidance.FormatBytes(1_510_000_000));
        Assert.Equal("470 MB", AiGuidance.FormatBytes(470L << 20));
        Assert.Equal("596M", AiGuidance.FormatParameters(596_000_000));
        Assert.Equal("1.7B", AiGuidance.FormatParameters(1_700_000_000));
        Assert.Contains("ran out of memory", AiGuidance.Failed("Summarize", new OutOfMemoryException()));
        Assert.Contains("Summarize was cancelled", AiGuidance.Cancelled("Summarize"));
        Assert.DoesNotContain("Phase 2", AiResult<string>.NotConfigured().Message);
    }
}

[Trait("Category", "Ai")]
public sealed class E1DeviceSelectionTests
{
    private static readonly IReadOnlyList<DetectedComputeDevice> Devices =
    [
        new("cpu", "cpu", "CPU", "CPU (16 threads)", null, true),
        new("cuda:0", "cuda", "CUDA", "RTX 5050", 8L << 30, true),
        new("vulkan:0", "vulkan", "Vulkan", "RTX 5050 (Vulkan)", 8L << 30, true),
        new("vulkan:1", "vulkan", "Vulkan", "Intel UHD", 2L << 30, true),
        new("hip:0", "hip", "HIP", "Radeon", null, false, "no ROCm driver")
    ];

    [Fact]
    public void Auto_KeepsTinyModelsOnTheCpu_AndNeverAssumesCuda()
    {
        Assert.Equal("cpu", DeviceSelector.Choose("auto", Devices, 900L << 20, AiModelTier.Tiny).DeviceId);
        Assert.Equal("cpu", DeviceSelector.Choose("auto", [Devices[0]], 6L << 30, AiModelTier.Standard).DeviceId);
    }

    [Fact]
    public void Auto_SendsLargerModelsToTheBestGpuThatFits()
    {
        DeviceChoice choice = DeviceSelector.Choose("auto", Devices, 4L << 30, AiModelTier.Standard);
        Assert.Equal("cuda:0", choice.DeviceId);
        Assert.Equal("cpu", DeviceSelector.Choose("auto", Devices, 20L << 30, AiModelTier.Large).DeviceId);
    }

    [Fact]
    public void ExplicitDevices_AreUsed_AndMissingOrBrokenOnesFallBackWithAReason()
    {
        Assert.Equal("vulkan:1", DeviceSelector.Choose("vulkan:1", Devices, 100L << 20, AiModelTier.Tiny).DeviceId);
        DeviceChoice missing = DeviceSelector.Choose("cuda:3", Devices, 0, AiModelTier.Tiny);
        Assert.Equal("cpu", missing.DeviceId);
        Assert.Contains("cuda:3 is not on this machine", missing.Notice);
        DeviceChoice broken = DeviceSelector.Choose("hip:0", Devices, 0, AiModelTier.Tiny);
        Assert.Contains("no ROCm driver", broken.Notice);
        DeviceChoice split = DeviceSelector.Choose("vulkan:1", Devices, 4L << 30, AiModelTier.Standard);
        Assert.Contains("splits it between the GPU and the CPU", split.Notice);
    }

    [Fact]
    public void PerSlotChoices_OverrideTheGlobalOne_AndLegacySettingsStillCount()
    {
        AppSettings s = AppSettings.Default with { AiDevice = "cpu", AiSlotDevices = "Speech=cuda:0" };
        Assert.Equal("cuda:0", DeviceSelector.SettingFor(s, AiModelSlot.Speech));
        Assert.Equal("cpu", DeviceSelector.SettingFor(s, AiModelSlot.Chat));
        Assert.Equal("vulkan", DeviceSelector.SettingFor(AppSettings.Default with { TextModelDevice = IdrakComputeDevice.Vulkan }, AiModelSlot.Chat));
        Assert.Equal("auto", DeviceSelector.SettingFor(AppSettings.Default, AiModelSlot.Embedding));
    }

    [Fact]
    public void MachineFit_UsesTheChosenDevicesMemory()
    {
        var model = new DiscoveredIdrakModel("m", "p", IdrakModelRole.Chat, "Qwen3ForCausalLM", false) { Parameters = 4_000_000_000 };
        var machine = new MachineProfileInfo(16, 24L << 30, 16L << 30, "RTX", 8L << 30, "CPU", 15);
        Assert.Equal(MachineFitVerdict.Fits, ModelTierPolicy.MachineFit(model, machine, DeviceChoice.Cpu()));
        Assert.Equal(MachineFitVerdict.Fits, ModelTierPolicy.MachineFit(model, machine, new DeviceChoice("cuda:0", "RTX", true, 12L << 30, null)));
        Assert.Equal(MachineFitVerdict.Tight, ModelTierPolicy.MachineFit(model, machine, new DeviceChoice("vulkan:1", "UHD", true, 2L << 30, null)));
    }
}

[Trait("Category", "Ai")]
public sealed class E1OutputCleaningAndOcrTests
{
    [Fact]
    public void Fim_ChatStyleReply_KeepsOnlyTheCode()
    {
        const string audit = "\n\n</think>\n\nHere's the complete implementation of the `Add` method in C#:\n\n```csharp\nreturn a + b;\n```\n\n### Explanation:\n- adds them.";
        Assert.Equal("return a + b;", ModelOutputCleaner.CleanFim(audit));
    }

    [Fact]
    public void Fim_CutsAtEndTokens_AndKeepsIndentation()
    {
        Assert.Equal("    return a + b;", ModelOutputCleaner.CleanFim("    return a + b;<|endoftext|>public static int Sub"));
        Assert.Equal("x++;", ModelOutputCleaner.CleanFim("<think>plan the loop</think>x++;<|fim_pad|><|fim_pad|>"));
        Assert.Equal("if (x) {", ModelOutputCleaner.CleanFim("```csharp\nif (x) {"));
        Assert.Equal(string.Empty, ModelOutputCleaner.CleanFim("<think>never closed"));
    }

    [Fact]
    public void DegenerateReplies_AreDetected()
    {
        Assert.True(ModelOutputCleaner.IsDegenerate("الإجابة:\nالإجابة:\nالإجابة:\nالإجابة:"));
        Assert.False(ModelOutputCleaner.IsDegenerate("- one\n- two\n- three"));
        Assert.Equal("software defect checkout", HybridSearchIndex.WithoutStopWords("software defect in the checkout"));
        Assert.Equal("in", HybridSearchIndex.WithoutStopWords("in"));
    }

    [Fact]
    public void Thinking_IsStrippedFromChatReplies()
    {
        Assert.Equal("Answer", ModelOutputCleaner.StripThinking("<think>reasoning</think>\nAnswer"));
        Assert.Equal("Answer", ModelOutputCleaner.StripThinking("stray reasoning</think> Answer"));
    }

    [Fact]
    public void OcrLines_AreOrderedTopToBottom_JoinedPerRow_InReadingDirection()
    {
        IReadOnlyList<DetectedOcrLine> lines = OcrLineAssembler.Assemble(
        [
            new OcrLineReading(2, 10, 60, 200, 20, "Due date:  15 January", 0.9),
            new OcrLineReading(0, 10, 10, 100, 20, "Invoice", 0.9),
            new OcrLineReading(1, 120, 12, 80, 20, "2041", 0.8),
            new OcrLineReading(3, 300, 110, 120, 20, "فاتورة", 0.9),
            new OcrLineReading(4, 100, 112, 120, 20, "رقم", 0.9),
            new OcrLineReading(5, 10, 160, 50, 20, "   ", 0.1)
        ]);

        Assert.Equal(5, lines.Count);
        Assert.Equal("Invoice", lines[0].Text);
        Assert.Equal("Due date: 15 January", lines.Single(l => l.Index == 2).Text);
        Assert.True(lines.Single(l => l.Index == 3).IsRightToLeft);
        Assert.Equal("Invoice 2041\nDue date: 15 January\nفاتورة رقم", OcrLineAssembler.FullText(lines));
    }
}

[Trait("Category", "Ai")]
public sealed class E1PdfTextTests
{
    private static byte[] Pdf(params string[] objects)
    {
        var sb = new StringBuilder("%PDF-1.7\n");
        for (int i = 0; i < objects.Length; i++)
        {
            sb.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }

        sb.Append("%%EOF");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    private static string Stream(string content) => $"<< /Length {content.Length} >>\nstream\n{content}\nendstream";

    private static string Flate(string content)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            z.Write(Encoding.Latin1.GetBytes(content));
        }

        string data = Encoding.Latin1.GetString(ms.ToArray());
        return $"<< /Length {data.Length} /Filter /FlateDecode >>\nstream\n{data}\nendstream";
    }

    [Fact]
    public void LiteralStrings_AreRead()
    {
        byte[] pdf = Pdf(Stream("BT /F1 12 Tf (Release checklist) Tj ET"));
        Assert.Equal("Release checklist", PdfTextExtractor.Extract(pdf));
    }

    [Fact]
    public void HexCidStrings_AreDecodedThroughToUnicode_IncludingArabicAndRanges()
    {
        const string cmap = "/CIDInit /ProcSet findresource begin begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange "
            + "2 beginbfchar <0003> <0020> <0010> <0628> endbfchar 1 beginbfrange <0020> <0022> <0041> endbfrange endcmap";
        byte[] pdf = Pdf(
            "<< /Type /Page /Resources << /Font << /F1 3 0 R >> >> /Contents 4 0 R >>",
            Stream(cmap),
            "<< /Type /Font /Subtype /Type0 /BaseFont /ABC /Encoding /Identity-H /ToUnicode 2 0 R >>",
            Flate("BT /F1 12 Tf [<00200021> -300 <0022>] TJ ET BT /F1 12 Tf <001000030010> Tj ET"));

        string text = PdfTextExtractor.Extract(pdf);

        Assert.Equal("AB C\nب ب", text);
    }

    [Fact]
    public void VisualOrderArabic_IsPutBackInReadingOrder()
    {
        Assert.Equal("خطة الربع: نقل خدمة الفوترة", PdfTextExtractor.ToLogicalOrder("ةرتوفلا ةمدخ لقن :عبرلا ةطخ"));
        Assert.Equal("خطة الربع: نقل خدمة الفوترة", PdfTextExtractor.ToLogicalOrder("خطة الربع: نقل خدمة الفوترة"));
        Assert.Equal("نقل الخدمة إلى NET 10", PdfTextExtractor.ToLogicalOrder("NET 10 ىلإ ةمدخلا لقن"));
        Assert.Equal("Quarterly plan", PdfTextExtractor.ToLogicalOrder("Quarterly plan"));
    }

    [Fact]
    public void ImageOnlyPdf_HasNoText()
    {
        byte[] pdf = Pdf("<< /Type /XObject /Subtype /Image >>", Stream("q 100 0 0 100 0 0 cm /Im1 Do Q"));
        Assert.Equal(string.Empty, PdfTextExtractor.Extract(pdf));
    }
}

/// <summary>
/// A deterministic embedder: three heavily weighted topic dimensions (counts of topic words) plus 256 hashed word buckets,
/// so texts on one topic are close and unrelated texts are nearly orthogonal.
/// </summary>
internal sealed class TopicEmbedder : IEmbedder
{
    private static readonly string[][] Topics =
    [
        ["bug", "defect", "error", "crash", "خلل"],
        ["holiday", "vacation", "trip", "travel", "سفر"],
        ["grocery", "milk", "food", "bread"]
    ];

    public int Calls { get; private set; }

    public int TextsEmbedded { get; private set; }

    public ValueTask<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        Calls++;
        TextsEmbedded += texts.Count;
        return ValueTask.FromResult(texts.Select(Vector).ToArray());
    }

    private static float[] Vector(string text)
    {
        var v = new float[3 + 256];
        for (int t = 0; t < Topics.Length; t++)
        {
            v[t] = 5f * Topics[t].Count(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
        }

        foreach (string word in text.ToLowerInvariant().Split([' ', ',', ':', '.'], StringSplitOptions.RemoveEmptyEntries))
        {
            uint hash = 2166136261u;
            foreach (char c in word)
            {
                hash = (hash ^ c) * 16777619u;
            }

            v[3 + (int)(hash % 256)] += 1f;
        }

        return v;
    }
}

[Trait("Category", "Ai")]
public sealed class E1HybridSearchIndexTests
{
    private static readonly Guid BoardA = Guid.NewGuid();
    private static readonly Guid BoardB = Guid.NewGuid();

    private static SearchDocument Doc(string text, Guid? board = null, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), board ?? BoardA, CanvasItemType.Text, text.Split(':')[0], text);

    [Fact]
    public async Task KeywordOnly_FindsWordMatches_AndNothingForUnrelatedQueries()
    {
        var index = new HybridSearchIndex();
        SearchDocument payment = Doc("Payment gateway bug blocks the release");
        index.Upsert(payment);
        index.Upsert(Doc("Holiday trip to Alexandria in August"));

        HybridSearchResult hit = await index.SearchAsync("payment", 5, null, null, null, "keyword only", default);
        HybridSearchResult none = await index.SearchAsync("vacation", 5, null, null, null, "keyword only", default);

        Assert.Equal(HybridSearchMode.KeywordOnly, hit.Mode);
        Assert.Equal(payment.ItemId, Assert.Single(hit.Hits).ItemId);
        Assert.Equal(1, hit.Hits[0].KeywordRank);
        Assert.Empty(none.Hits);
        Assert.Equal("keyword only", none.Notice);
    }

    [Fact]
    public async Task Hybrid_FindsByMeaning_FusesRanks_AndDropsUnrelatedVectorHits()
    {
        var index = new HybridSearchIndex();
        SearchDocument bug = Doc("Payment gateway bug blocks the release");
        SearchDocument trip = Doc("Holiday trip to Alexandria in August");
        SearchDocument groceries = Doc("Grocery list: milk, eggs, bread");
        index.Upsert(bug);
        index.Upsert(trip);
        index.Upsert(groceries);
        var embedder = new TopicEmbedder();

        HybridSearchResult vacation = await index.SearchAsync("vacation", 5, null, embedder, "topics", null, default);
        HybridSearchResult defect = await index.SearchAsync("software defect", 5, null, embedder, "topics", null, default);

        Assert.Equal(HybridSearchMode.Hybrid, vacation.Mode);
        Assert.Equal(trip.ItemId, vacation.Hits[0].ItemId);
        Assert.Null(vacation.Hits[0].KeywordRank);
        Assert.Equal(1, vacation.Hits[0].VectorRank);
        Assert.DoesNotContain(vacation.Hits, h => h.ItemId == groceries.ItemId);
        Assert.Equal(bug.ItemId, defect.Hits[0].ItemId);
    }

    [Fact]
    public async Task Incremental_AddEditDelete_ReEmbedsOnlyTheChangedCard()
    {
        var index = new HybridSearchIndex();
        Guid id = Guid.NewGuid();
        index.Upsert(Doc("Grocery list: milk, eggs, bread"));
        index.Upsert(Doc("Holiday trip to Alexandria in August"));
        var embedder = new TopicEmbedder();
        await index.SearchAsync("milk", 5, null, embedder, "topics", null, default);
        int afterFirstBuild = embedder.TextsEmbedded;

        index.Upsert(Doc("Kubernetes cluster upgrade notes", id: id));
        HybridSearchResult added = await index.SearchAsync("Kubernetes", 5, null, embedder, "topics", null, default);
        Assert.Equal(id, added.Hits[0].ItemId);
        Assert.Equal(afterFirstBuild + 2, embedder.TextsEmbedded);             // the new card and the query

        index.Upsert(Doc("Postgres migration plan", id: id));
        Assert.DoesNotContain((await index.SearchAsync("Kubernetes", 5, null, embedder, "topics", null, default)).Hits, h => h.ItemId == id);
        Assert.Equal(id, (await index.SearchAsync("Postgres", 5, null, embedder, "topics", null, default)).Hits[0].ItemId);

        Assert.True(index.Remove(id));
        Assert.Empty((await index.SearchAsync("Postgres", 5, null, embedder, "topics", null, default)).Hits);
    }

    [Fact]
    public async Task BoardFilter_AndBoardRemoval_Work()
    {
        var index = new HybridSearchIndex();
        index.Upsert(Doc("Release notes for board A", BoardA));
        SearchDocument b = Doc("Release notes for board B", BoardB);
        index.Upsert(b);

        HybridSearchResult onlyB = await index.SearchAsync("release", 5, BoardB, null, null, null, default);
        Assert.Equal(b.ItemId, Assert.Single(onlyB.Hits).ItemId);

        Assert.Equal(1, index.RemoveBoard(BoardB));
        Assert.Empty((await index.SearchAsync("release", 5, BoardB, null, null, null, default)).Hits);
    }

    [Fact]
    public void SearchableText_SkipsSecrets_AndReducesJsonToReadableText()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        CanvasItem secret = CanvasItem.Create(BoardA, (CanvasItemType)30, "Bank PIN", CanvasRect.Create(0, 0, 100, 100), StorageMode.Inline, now, textContent: "{\"cipher\":\"AAAA\"}");
        CanvasItem table = CanvasItem.Create(BoardA, CanvasItemType.Text, "Plan", CanvasRect.Create(0, 0, 100, 100), StorageMode.Inline, now,
            textContent: "{\"rows\":[{\"id\":\"6f1c2a1e-0c6b-4a87-9b67-2f6c3c9b8a11\",\"text\":\"Ship login\",\"color\":\"#3B82F6\",\"done\":true,\"size\":\"12\"}]}");

        Assert.Equal(string.Empty, SearchableText.For(secret));
        Assert.Equal("Plan\nShip login", SearchableText.For(table));
    }
}

[Trait("Category", "Ai")]
public sealed class E1HybridSearchServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaE1Search_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task CardSaves_EditsAndDeletes_ReachTheIndex_AndPausingHoldsThem()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        BoardWorkspaceService workspace = sp.GetRequiredService<BoardWorkspaceService>();
        ICanvasItemRepository items = sp.GetRequiredService<ICanvasItemRepository>();
        IHybridSearchPort search = sp.GetRequiredService<IHybridSearchPort>();

        Board board = await workspace.CreateBoardAsync("Search board");
        CanvasItem card = CanvasItem.Create(board.Id, CanvasItemType.Text, "Ops", CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: "Kubernetes cluster upgrade");
        await items.SaveAsync(card);

        HybridSearchResult first = await search.SearchAsync("kubernetes");
        Assert.Equal(card.Id, Assert.Single(first.Hits).ItemId);
        Assert.Equal(HybridSearchMode.KeywordOnly, first.Mode);
        Assert.Contains("AI", first.Notice);

        card.UpdateText("Postgres migration", DateTimeOffset.UtcNow);
        await items.SaveAsync(card);
        Assert.Empty((await search.SearchAsync("kubernetes")).Hits);
        Assert.Single((await search.SearchAsync("postgres")).Hits);

        search.PauseIndexing();
        await items.DeleteBatchAsync([card.Id]);
        HybridSearchResult paused = await search.SearchAsync("postgres");
        Assert.Single(paused.Hits);
        Assert.Contains("paused", paused.Notice);
        Assert.Equal(1, search.Status.PendingChanges);

        search.ResumeIndexing();
        Assert.Empty((await search.SearchAsync("postgres")).Hits);
    }
}
