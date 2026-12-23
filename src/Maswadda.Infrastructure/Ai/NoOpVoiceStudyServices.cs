using Maswadda.Application.Ports;
using Maswadda.Application.Study;
using Maswadda.Application.Voice;
using Maswadda.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Infrastructure.Ai;

/// <summary>Embedding fallback when the Idrak layer is not registered: answers are scored on key words only.</summary>
public sealed class NoOpTextEmbeddingService : ITextEmbeddingPort
{
    public Task<AiResult<TextEmbeddings>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
        Task.FromResult(AiResult<TextEmbeddings>.NotConfigured("Idrak (no embedding model service)"));
}

/// <summary>Readiness fallback when the Idrak layer is not registered: nothing AI can run, and each message says so.</summary>
public sealed class NoOpVoiceStudyReadiness : IVoiceStudyReadinessPort
{
    public CapabilityReadiness Check(VoiceStudyCapability capability) => new(
        capability,
        CanRun: false,
        VoiceStudyReadinessText.Label(capability),
        $"{VoiceStudyReadinessText.Label(capability)} can't run: the local AI layer (Idrak) is not available in this build.",
        VoiceStudyReadinessText.Fallback(capability));
}

/// <summary>Registers the voice experiences' persistence, services and model-free fallbacks (agent M2).</summary>
public static class VoiceStudyDependencyInjection
{
    public static IServiceCollection AddMaswaddaVoiceStudyFallbacks(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IFlashcardStore, SqliteFlashcardStore>();
        services.TryAddSingleton<ITextEmbeddingPort, NoOpTextEmbeddingService>();
        services.TryAddSingleton<IVoiceStudyReadinessPort, NoOpVoiceStudyReadiness>();
        // WAVE2-MERGE: bind to M1's voice service (replace this registration with an adapter over it).
        services.TryAddSingleton<IVoiceInput, RecorderVoiceInput>();
        services.TryAddSingleton<FlashcardDeckService>();
        return services;
    }
}
