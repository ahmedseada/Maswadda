using Maswadda.Ai.Idrak.Search;
using Maswadda.App.Actions;
using Maswadda.App.Elements;
using Maswadda.App.Settings;
using Maswadda.Application.Ai;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp.Import;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.Ai;
using Xunit;

namespace Maswadda.Tests.Presentation;

/// <summary>How E1's AI core is wired into the element actions, search, the importer's tier gate and the Settings page.</summary>
public sealed class E1IntegrationMergeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AiActions_ThatCannotRun_AreDisabledWithTheReason_OnceTheSnapshotIsReady()
    {
        var port = new FakeReadiness();
        port.Set(AiFeatureId.Translate, AiReadinessState.ModelMissing, "Translate needs a chat model, and none is installed.");
        port.Set(AiFeatureId.Summarize, AiReadinessState.Ready, "Summarize is ready.");
        using var readiness = new AiActionReadiness(port);
        IReadOnlyList<ActionDescriptor> actions =
        [
            new ActionDescriptor("ai.translate", "Translate"),
            new ActionDescriptor("ai.summarize", "Summarize"),
            new ActionDescriptor("card.fold", "Fold")
        ];

        // Nothing is computed on the calling thread: the first menu shows the actions as they are.
        Assert.Same(actions, readiness.Apply(actions, CanvasItemType.Text));
        await readiness.RefreshAsync();

        IReadOnlyList<ActionDescriptor> applied = readiness.Apply(actions, CanvasItemType.Text);
        Assert.False(applied[0].IsEnabled);
        Assert.Equal("Translate needs a chat model, and none is installed.", applied[0].ToolTip);
        Assert.True(applied[1].IsEnabled);
        Assert.True(applied[2].IsEnabled);
    }

    [Fact]
    public void AiActions_MapToTheirFeatures_PdfOcrReadsPdfText()
    {
        Assert.Equal(AiFeatureId.ImageOcr, AiActionReadiness.FeatureFor("ai.ocr", CanvasItemType.Image));
        Assert.Equal(AiFeatureId.PdfText, AiActionReadiness.FeatureFor("ai.ocr", CanvasItemType.Pdf));
        Assert.Equal(AiFeatureId.Transcribe, AiActionReadiness.FeatureFor("audio.transcribe", CanvasItemType.Audio));
        Assert.Null(AiActionReadiness.FeatureFor("card.fold", CanvasItemType.Text));
    }

    [Fact]
    public void SearchText_UsesTheElementRendering_AndNeverIndexesSecrets()
    {
        CanvasItem note = Card(CanvasItemType.Text, "Plan", "{\"rows\":[\"alpha\"]}");
        CanvasItem secret = Card(CanvasItemType.Secret, "Bank PIN", "{\"cipher\":\"AAAA\"}");

        Assert.Equal("Plan\nrendered by the element", SearchableText.For(note, new FixedText("rendered by the element")));
        Assert.Equal("Plan\nalpha", SearchableText.For(note, new FixedText(null)));
        Assert.Equal(string.Empty, SearchableText.For(secret, new FixedText("leaked")));
        Assert.Equal(string.Empty, new ElementPlainTextPort(ElementRegistry.Default).PlainTextOf(secret));
    }

    [Fact]
    public async Task ImporterTierGate_FollowsTheTierChosenInSettings()
    {
        var settings = new FakeSettingsService(AppSettings.Default);
        var policy = new AiTierModelPolicy(settings);
        var threeB = new ModelDownloadCandidate("Qwen/Qwen2.5-3B-Instruct", 3_090_000_000, 6_170_000_000, "safetensors", null);

        Assert.Equal("Tiny", policy.TierName);
        Assert.False(ModelDownloadGate.Evaluate(threeB, policy, 64L << 30).Allowed);

        await settings.SaveAsync(AppSettings.Default with { ModelTier = AiModelTier.Standard });
        Assert.Equal("Standard", policy.TierName);
        Assert.True(ModelDownloadGate.Evaluate(threeB, policy, 64L << 30).Allowed);
        Assert.Null(new AiTierModelPolicy(new FakeSettingsService(AppSettings.Default with { ModelTier = AiModelTier.Large })).MaxParameters);
    }

    [Fact]
    public void SettingsPage_AiAndModels_HasE1sRows_AndNoLegacyDeviceOrDraftRows()
    {
        string[] gone =
        [
            nameof(AppSettings.PreferredIdrakDevice), nameof(AppSettings.TextModelDevice), nameof(AppSettings.VisionModelDevice),
            nameof(AppSettings.SpeechModelDevice), nameof(AppSettings.EmbeddingModelDevice), nameof(AppSettings.ModelTier),
            nameof(AppSettings.LinkedModelFolders), nameof(AppSettings.AiSlotDevices), nameof(AppSettings.AiDevice)
        ];
        foreach (string key in gone)
        {
            Assert.Null(SettingsCatalog.Find(key));
        }

        Assert.NotNull(SettingsCatalog.Find(nameof(AppSettings.AiMaxCpuThreads)));
        Assert.NotNull(SettingsCatalog.Find(nameof(AppSettings.EnableSearchIndexUpdates)));
        Assert.NotNull(SettingsCatalog.Find(nameof(AppSettings.KeepTinyModelsWarm)));
        Assert.False(AppSettings.Default.KeepTinyModelsWarm);
        Assert.False(AppSettings.Default.EnableBatchDropEnrichment);
    }

    private static CanvasItem Card(CanvasItemType type, string title, string text) =>
        CanvasItem.Create(Guid.NewGuid(), type, title, CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, Now, textContent: text);

    private sealed class FixedText(string? text) : ICardPlainTextPort
    {
        public string? PlainTextOf(CanvasItem item) => text;
    }

    private sealed class FakeReadiness : IAiFeatureReadinessPort
    {
        private readonly Dictionary<AiFeatureId, AiFeatureReadiness> _states = [];

        public event Action? ReadinessChanged;

        public void Set(AiFeatureId feature, AiReadinessState state, string message)
        {
            _states[feature] = new AiFeatureReadiness(feature, feature.ToString(), state, message);
            ReadinessChanged?.Invoke();
        }

        public AiFeatureReadiness Check(AiFeatureId feature) =>
            _states.TryGetValue(feature, out AiFeatureReadiness? r) ? r : new AiFeatureReadiness(feature, feature.ToString(), AiReadinessState.Ready, "ready");

        public IReadOnlyList<AiFeatureReadiness> CheckAll() => [.. Enum.GetValues<AiFeatureId>().Select(Check)];
    }
}
