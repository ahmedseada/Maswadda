using Maswadda.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Ai.Idrak.Voice;

/// <summary>Replaces the voice experiences' fallbacks with the Idrak embedding encoder, read-aloud and the model readiness check (agent M2).</summary>
public static class IdrakVoiceStudyDependencyInjection
{
    public static IServiceCollection AddMaswaddaVoiceStudyIdrak(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<ITextEmbeddingPort, IdrakTextEmbeddingService>());
        services.Replace(ServiceDescriptor.Singleton<IVoiceStudyReadinessPort, IdrakVoiceStudyReadiness>());
        services.Replace(ServiceDescriptor.Singleton<IReadAloudPort, IdrakReadAloud>());
        services.TryAddSingleton<IdrakVoiceHost>();
        return services;
    }
}
