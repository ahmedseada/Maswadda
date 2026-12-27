using Maswadda.Ai.Idrak.Arena;
using Maswadda.Ai.Idrak.Extras;
using Maswadda.Ai.Idrak.Proposals;
using Maswadda.Ai.Idrak.Search;
using Maswadda.Ai.Idrak.Voice;
using Maswadda.Application.Databases;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Ai.Idrak;

/// <summary>Dependency injection registration for Maswadda's Idrak local AI adapters.</summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers every Idrak AI adapter over the NoOp defaults: the shared adapter base's services (model locator and tier
    /// policy, device resolver, model host, readiness), every L1/L2 service, L3.08 hybrid search (with the card repository
    /// decorated so the index follows card changes) and the AI models setup service.
    /// </summary>
    /// <param name="configure">Discovery options (tests turn off the search of Idrak's real caches).</param>
    public static IServiceCollection AddMaswaddaIdrakAi(this IServiceCollection services, Action<IdrakAiOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        IdrakDevices.UseFastestByDefault();
        IdrakDevices.LendMemory();


        var options = new IdrakAiOptions();
        configure?.Invoke(options);
        services.Replace(ServiceDescriptor.Singleton(options));

        // Shared adapter base
        services.TryAddSingleton<IModelArchitectureCatalog>(IdrakArchitectureCatalog.Instance);
        services.TryAddSingleton<IComputeDeviceSource, IdrakComputeDeviceSource>();
        services.TryAddSingleton(sp => new IdrakDeviceResolver(
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<IdrakDeviceResolver>>(),
            sp.GetRequiredService<IComputeDeviceSource>(),
            sp.GetService<IEcoModePort>()));
        services.TryAddSingleton(sp => new IdrakModelLocator(
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<IdrakModelLocator>>(),
            sp.GetRequiredService<IdrakAiOptions>(),
            sp.GetRequiredService<IModelArchitectureCatalog>()));
        services.TryAddSingleton<IdrakModelHost>();
        services.TryAddSingleton<IMachineProfileProvider, MachineProfileProvider>();
        services.TryAddSingleton<IdrakFeatureReadinessService>();
        services.TryAddSingleton<IdrakAiContext>();
        services.TryAddSingleton<IdrakModelDownloader>();

        services.Replace(ServiceDescriptor.Singleton<IAiFeatureReadinessPort>(sp => sp.GetRequiredService<IdrakFeatureReadinessService>()));
        services.Replace(ServiceDescriptor.Singleton<IComputeDeviceCatalogPort>(sp => sp.GetRequiredService<IdrakDeviceResolver>()));
        services.Replace(ServiceDescriptor.Singleton<IModelLeaseManagerPort>(sp => sp.GetRequiredService<IdrakModelHost>()));
        services.Replace(ServiceDescriptor.Singleton<IHardwareTelemetryPort, IdrakHardwareTelemetryService>());
        services.Replace(ServiceDescriptor.Singleton<IAiCapabilities, IdrakCapabilitiesService>());
        services.TryAddSingleton<IdrakAiModelSetupService>();
        services.Replace(ServiceDescriptor.Singleton<IAiModelSetupPort>(sp => sp.GetRequiredService<IdrakAiModelSetupService>()));

        // Level 1 / Phase 2 services
        services.TryAddSingleton<IdrakTextAssistant>();
        services.Replace(ServiceDescriptor.Singleton<IAiTextAssistant>(sp => sp.GetRequiredService<IdrakTextAssistant>()));
        services.Replace(ServiceDescriptor.Singleton<IFillInTheMiddlePort>(sp => sp.GetRequiredService<IdrakTextAssistant>()));
        services.Replace(ServiceDescriptor.Singleton<IBulletSuggestionPort>(sp => sp.GetRequiredService<IdrakTextAssistant>()));
        services.Replace(ServiceDescriptor.Singleton<ICardLanguagePort>(sp => sp.GetRequiredService<IdrakTextAssistant>()));

        services.TryAddSingleton<ICitedAnswerPort, IdrakCitedAnswerService>();
        services.TryAddSingleton<IdrakWritingHelpService>();
        services.TryAddSingleton<IWritingHelpPort>(sp => sp.GetRequiredService<IdrakWritingHelpService>());
        services.TryAddSingleton<ICodeHelpPort, CodeHelp.IdrakCodeHelpService>();
        services.TryAddSingleton<IWeekSummaryPort, IdrakWeekSummaryService>();
        services.TryAddSingleton<IAskDatabasePort, IdrakAskDatabaseService>();
        services.TryAddSingleton<Maswadda.Application.FillCard.IFillCardPort, FillCard.IdrakFillCardService>();
        services.TryAddSingleton<ITaskStepsPort, IdrakTaskStepsService>();
        services.TryAddSingleton<IActionItemsPort, IdrakActionItemsService>();
        services.TryAddSingleton<ICardSuggestionsPort, IdrakCardSuggestionsService>();
        services.TryAddSingleton<IMeetingPagePort, IdrakMeetingPageService>();
        services.TryAddSingleton<Maswadda.Application.Slides.ISlidesPort, IdrakSlidesService>();
        services.Replace(ServiceDescriptor.Singleton<ITokenCounterPort, IdrakTokenCounterService>());
        services.Replace(ServiceDescriptor.Singleton<ICardClassifierPort, IdrakCardClassifierService>());

        services.TryAddSingleton<IdrakImageService>();
        services.Replace(ServiceDescriptor.Singleton<IVaultImageCompactorPort>(sp => sp.GetRequiredService<IdrakImageService>()));
        services.Replace(ServiceDescriptor.Singleton<IImageEnhancementPort>(sp => sp.GetRequiredService<IdrakImageService>()));

        services.Replace(ServiceDescriptor.Singleton<IAudioProcessingPort, IdrakAudioProcessingService>());
        services.Replace(ServiceDescriptor.Singleton<ICodeSyntaxVerifierPort, IdrakCodeSyntaxVerifier>());

        services.Replace(ServiceDescriptor.Singleton<IAudioTranscriptionPort, IdrakAudioTranscriptionService>());
        services.Replace(ServiceDescriptor.Singleton<ILiveTranscriptionPort, IdrakLiveTranscriber>());
        services.Replace(ServiceDescriptor.Singleton<IMicrophoneCapturePort, IdrakMicrophoneCapture>());
        services.Replace(ServiceDescriptor.Singleton<IVisionOcrPort, IdrakVisionOcrService>());
        services.Replace(ServiceDescriptor.Singleton<IScratchpadToCodePipeline, IdrakScratchpadToCodePipeline>());
        services.Replace(ServiceDescriptor.Singleton<IMcpToolHubPort, IdrakMcpToolHubService>());
        services.Replace(ServiceDescriptor.Singleton<IIdrakModelCatalogPort, IdrakModelCatalogService>());

        // L3.08 hybrid search: the card repository is decorated so the index follows saves and deletes.
        services.TryAddSingleton<SearchIndexChangeFeed>();
        DecorateCardRepository(services);
        services.TryAddSingleton<IVectorSearchPort, IdrakVectorSearch>();
        services.TryAddSingleton<IKeywordSearchPort, IdrakKeywordSearch>();
        services.TryAddSingleton<IdrakHybridSearchService>();
        services.Replace(ServiceDescriptor.Singleton<IHybridSearchPort>(sp => sp.GetRequiredService<IdrakHybridSearchService>()));
        services.Replace(ServiceDescriptor.Singleton<ISemanticSearchPort>(sp => sp.GetRequiredService<IdrakHybridSearchService>()));
        services.Replace(ServiceDescriptor.Singleton<IRelatedCardsPort>(sp => sp.GetRequiredService<IdrakHybridSearchService>()));

        services.TryAddSingleton<IAskPadsPort, IdrakAskPadsService>();

        // Level 2 Interactive Spatial Canvas Workflows (L2.01-L2.21)
        services.TryAddSingleton<IdrakSpatialConversationService>();
        services.Replace(ServiceDescriptor.Singleton<ISpatialConversationPort>(sp => sp.GetRequiredService<IdrakSpatialConversationService>()));
        services.TryAddSingleton<IPadChatPort, IdrakPadChatService>();
        services.TryAddSingleton<IChatCardPort, IdrakChatCardService>();
        services.TryAddSingleton<IPadAgentPort, PadAgent.IdrakPadAgentService>();
        services.TryAddSingleton<IChatModelSettingsPort, IdrakChatModelSettingsService>();
        services.Replace(ServiceDescriptor.Singleton<ISpatialVisionWorkflowPort, IdrakSpatialVisionService>());
        services.Replace(ServiceDescriptor.Singleton<IBoardRasterExportPort, IdrakBoardRasterizerService>());
        services.Replace(ServiceDescriptor.Singleton<ISpatialAudioWorkflowPort, IdrakSpatialAudioService>());
        services.Replace(ServiceDescriptor.Singleton<IBatchEnrichmentQueuePort, IdrakBatchEnrichmentQueueService>());

        // Model-free extras built on Idrak (idrak-capabilities.md Part 2; see Extras/IdrakExtrasDependencyInjection.cs)
        services.AddMaswaddaIdrakExtras();

        // Narrated tour and flashcard quiz: embedding encoder and model readiness (agent M2)
        services.AddMaswaddaVoiceStudyIdrak();

        // Local model arena (L4.10): specific-model runner and Idrak's evaluation metrics (see Arena/)
        services.AddMaswaddaIdrakArena();
        // Task checker (agent J): local code model with a can-run report.
        services.Replace(ServiceDescriptor.Singleton<Maswadda.Application.CodeCheck.ICodeCheckModelPort, IdrakCodeCheckModel>());

        // Staged writer: the repository's file list for its plan prompt, through Idrak's coding tools.
        services.TryAddSingleton<IRepoFileList, IdrakRepoFileList>();

        // Agentic Code: a model on this computer does the job, with Idrak's coding agent.
        services.TryAddSingleton<Maswadda.Application.AgenticCode.ICodeModelWorkers, AgenticCode.IdrakCodeModelWorkers>();

        // Event cards: what Idrak itself reports.
        services.TryAddSingleton<Maswadda.Application.Automation.IModelEventSource, Automation.IdrakModelEvents>();

        services.TryAddSingleton<Maswadda.Application.Documents.IPdfTextPort, IdrakPdfTextService>();
        services.TryAddSingleton<IdrakLongTextAnswerService>();
        services.TryAddSingleton<Maswadda.Application.Documents.ILongTextAnswerPort>(sp => sp.GetRequiredService<IdrakLongTextAnswerService>());

        return services;
    }

    private static void DecorateCardRepository(IServiceCollection services)
    {
        ServiceDescriptor? inner = services.LastOrDefault(d => d.ServiceType == typeof(ICanvasItemRepository));
        if (inner is null || inner.ImplementationType == typeof(IndexingCanvasItemRepository))
        {
            return;
        }

        services.Remove(inner);
        services.AddSingleton<ICanvasItemRepository>(sp => new IndexingCanvasItemRepository(
            (ICanvasItemRepository)Create(sp, inner),
            sp.GetRequiredService<SearchIndexChangeFeed>()));
    }

    private static object Create(IServiceProvider sp, ServiceDescriptor descriptor) =>
        descriptor.ImplementationInstance
        ?? descriptor.ImplementationFactory?.Invoke(sp)
        ?? ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!);
}
