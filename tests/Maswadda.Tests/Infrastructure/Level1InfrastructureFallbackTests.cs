using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Infrastructure;

[Trait("Category", "Infrastructure")]
public sealed class Level1InfrastructureFallbackTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly MaswaddaStorageOptions _storageOptions;

    public Level1InfrastructureFallbackTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"MaswaddaL1InfraTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _storageOptions = new MaswaddaStorageOptions { DataDirectory = Path.Combine(_tempRoot, "Data") };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task AddMaswaddaInfrastructure_ProvidesNonThrowingFallbacksForAllLevel1Ports()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(_storageOptions);
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();

        ICardLanguagePort lang = sp.GetRequiredService<ICardLanguagePort>();
        ITokenCounterPort tokens = sp.GetRequiredService<ITokenCounterPort>();
        ICardClassifierPort classifier = sp.GetRequiredService<ICardClassifierPort>();
        IVaultImageCompactorPort compactor = sp.GetRequiredService<IVaultImageCompactorPort>();
        IImageEnhancementPort enhancer = sp.GetRequiredService<IImageEnhancementPort>();
        IAudioProcessingPort audio = sp.GetRequiredService<IAudioProcessingPort>();
        ICodeSyntaxVerifierPort syntax = sp.GetRequiredService<ICodeSyntaxVerifierPort>();
        IComputeDeviceCatalogPort devices = sp.GetRequiredService<IComputeDeviceCatalogPort>();
        IHardwareTelemetryPort telemetry = sp.GetRequiredService<IHardwareTelemetryPort>();
        IModelLeaseManagerPort leases = sp.GetRequiredService<IModelLeaseManagerPort>();

        Assert.False((await lang.TranslateAsync("Hello")).IsSuccess);
        Assert.False((await lang.CondenseTitleAsync("Long paragraph")).IsSuccess);
        Assert.False((await lang.RewriteWithPresetAsync("Notes", CardRewritePreset.ExecutiveBullets)).IsSuccess);
        Assert.False((await classifier.ClassifyCardAsync("Todo", "Buy milk")).IsSuccess);
        Assert.False((await compactor.CompactImageBytesAsync([1, 2, 3])).IsSuccess);
        Assert.False((await enhancer.ApplyEnhancementAsync("missing.png", ImageEnhancementPreset.Sharpen)).IsSuccess);
        Assert.False((await audio.CleanVoiceAsync("missing.wav", "out.wav")).IsSuccess);

        TokenBudgetEstimate est = tokens.EstimateTokens(["Hello world"]);
        Assert.True(est.TokenCount > 0);

        CodeSyntaxCheckResult okSyntax = syntax.VerifyCSharpSyntax("public class A { public int X() { return 1; } }");
        Assert.True(okSyntax.IsValid);
        CodeSyntaxCheckResult badSyntax = syntax.VerifyCSharpSyntax("public class A {");
        Assert.False(badSyntax.IsValid);

        Assert.NotEmpty(devices.GetDetectedDevices());
        Assert.Equal("CPU", telemetry.GetSnapshot().ActiveBackend);
        Assert.Empty(leases.GetLoadedModels());
        Assert.Equal(0, await leases.UnloadIdleModelsAsync());
    }

    [Fact]
    public async Task SqliteSettingsService_PersistsLevel1WorkloadAndKeepAliveSettings()
    {
        ServiceCollection services = new();
        services.AddMaswaddaInfrastructure(_storageOptions);
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();

        ISettingsService settingsService = sp.GetRequiredService<ISettingsService>();
        AppSettings updated = AppSettings.Default with
        {
            EnableAiFeatures = true,
            ModelTier = AiModelTier.Standard,
            AiDevice = "cuda:0",
            AiSlotDevices = "Speech=cpu",
            LinkedModelFolders = @"D:\models\crnn",
            AiMaxCpuThreads = 6,
            TextModelDevice = IdrakComputeDevice.Vulkan,
            VisionModelDevice = IdrakComputeDevice.Cuda,
            SpeechModelDevice = IdrakComputeDevice.Cpu,
            EmbeddingModelDevice = IdrakComputeDevice.Hip,
            KeepTinyModelsWarm = false,
            HeavyModelIdleMinutes = 12
        };

        await settingsService.SaveAsync(updated);
        AppSettings reloaded = await settingsService.LoadAsync();

        Assert.Equal(AiModelTier.Standard, reloaded.ModelTier);
        Assert.Equal("cuda:0", reloaded.AiDevice);
        Assert.Equal("cpu", Maswadda.Application.Ai.AiSettingLists.Map(reloaded.AiSlotDevices)["Speech"]);
        Assert.Equal(@"D:\models\crnn", Assert.Single(Maswadda.Application.Ai.AiSettingLists.Paths(reloaded.LinkedModelFolders)));
        Assert.Equal(updated, reloaded);
        Assert.Equal(6, reloaded.AiMaxCpuThreads);
        Assert.Equal(IdrakComputeDevice.Vulkan, reloaded.TextModelDevice);
        Assert.Equal(IdrakComputeDevice.Cuda, reloaded.VisionModelDevice);
        Assert.Equal(IdrakComputeDevice.Cpu, reloaded.SpeechModelDevice);
        Assert.Equal(IdrakComputeDevice.Hip, reloaded.EmbeddingModelDevice);
        Assert.False(reloaded.KeepTinyModelsWarm);
        Assert.Equal(12, reloaded.HeavyModelIdleMinutes);
    }
}
