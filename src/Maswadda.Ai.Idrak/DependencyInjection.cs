using Maswadda.Ai.Idrak.Extras;
using Maswadda.Ai.Idrak.Voice;
using Maswadda.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Ai.Idrak;

/// <summary>Dependency injection registration for Maswadda's real Idrak local AI adapters.</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers all Idrak AI adapters, cleanly replacing any Phase 1 <c>NoOpAiServices</c> registrations.
    /// </summary>
    public static IServiceCollection AddMaswaddaIdrakAi(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        IdrakPluginBootstrapper.EnsureRegistered();

        services.TryAddSingleton<IdrakDeviceResolver>();
        services.TryAddSingleton<IdrakModelLocator>();
        services.TryAddSingleton<IdrakModelHost>();

        services.Replace(ServiceDescriptor.Singleton<IComputeDeviceCatalogPort>(sp => sp.GetRequiredService<IdrakDeviceResolver>()));
        services.Replace(ServiceDescriptor.Singleton<IModelLeaseManagerPort>(sp => sp.GetRequiredService<IdrakModelHost>()));
        services.Replace(ServiceDescriptor.Singleton<IHardwareTelemetryPort, IdrakHardwareTelemetryService>());

        services.Replace(ServiceDescriptor.Singleton<IAiCapabilities, IdrakCapabilitiesService>());

        services.TryAddSingleton<IdrakTextAssistant>();
        services.Replace(ServiceDescriptor.Singleton<IAiTextAssistant>(sp => sp.GetRequiredService<IdrakTextAssistant>()));
        services.Replace(ServiceDescriptor.Singleton<IFillInTheMiddlePort>(sp => sp.GetRequiredService<IdrakTextAssistant>()));
        services.Replace(ServiceDescriptor.Singleton<IBulletSuggestionPort>(sp => sp.GetRequiredService<IdrakTextAssistant>()));
        services.Replace(ServiceDescriptor.Singleton<ICardLanguagePort>(sp => sp.GetRequiredService<IdrakTextAssistant>()));

        services.Replace(ServiceDescriptor.Singleton<ITokenCounterPort, IdrakTokenCounterService>());
        services.Replace(ServiceDescriptor.Singleton<ICardClassifierPort, IdrakCardClassifierService>());

        services.TryAddSingleton<IdrakImageService>();
        services.Replace(ServiceDescriptor.Singleton<IVaultImageCompactorPort>(sp => sp.GetRequiredService<IdrakImageService>()));
        services.Replace(ServiceDescriptor.Singleton<IImageEnhancementPort>(sp => sp.GetRequiredService<IdrakImageService>()));

        services.Replace(ServiceDescriptor.Singleton<IAudioProcessingPort, IdrakAudioProcessingService>());
        services.Replace(ServiceDescriptor.Singleton<ICodeSyntaxVerifierPort, IdrakCodeSyntaxVerifier>());

        services.Replace(ServiceDescriptor.Singleton<IAudioTranscriptionPort, IdrakAudioTranscriptionService>());
        services.Replace(ServiceDescriptor.Singleton<ISpeechClipTranscriptionPort, IdrakSpeechClipTranscriber>());
        services.Replace(ServiceDescriptor.Singleton<IVisionOcrPort, IdrakVisionOcrService>());
        services.Replace(ServiceDescriptor.Singleton<ISemanticSearchPort, IdrakSemanticSearchService>());
        services.Replace(ServiceDescriptor.Singleton<IScratchpadToCodePipeline, IdrakScratchpadToCodePipeline>());
        services.Replace(ServiceDescriptor.Singleton<IMcpToolHubPort, IdrakMcpToolHubService>());
        services.Replace(ServiceDescriptor.Singleton<IIdrakModelCatalogPort, IdrakModelCatalogService>());

        // Level 2 Interactive Spatial Canvas Workflows (L2.01-L2.21)
        services.Replace(ServiceDescriptor.Singleton<ISpatialConversationPort, IdrakSpatialConversationService>());
        services.Replace(ServiceDescriptor.Singleton<ISpatialVisionWorkflowPort, IdrakSpatialVisionService>());
        services.Replace(ServiceDescriptor.Singleton<IBoardRasterExportPort, IdrakBoardRasterizerService>());
        services.Replace(ServiceDescriptor.Singleton<ISpatialAudioWorkflowPort, IdrakSpatialAudioService>());
        services.Replace(ServiceDescriptor.Singleton<IBatchEnrichmentQueuePort, IdrakBatchEnrichmentQueueService>());

        // Model-free extras built on Idrak (idrak-capabilities.md Part 2; see Extras/IdrakExtrasDependencyInjection.cs)
        services.AddMaswaddaIdrakExtras();

        // Narrated tour and flashcard quiz: embedding encoder and model readiness (agent M2)
        services.AddMaswaddaVoiceStudyIdrak();
        // Task checker (agent J): tier-aware local code model with a can-run report.
        services.Replace(ServiceDescriptor.Singleton<Maswadda.Application.CodeCheck.ICodeCheckModelPort, IdrakCodeCheckModel>());

        return services;
    }
}
