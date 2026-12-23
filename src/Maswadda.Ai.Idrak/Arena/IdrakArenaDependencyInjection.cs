using Maswadda.Application.Arena;
using Maswadda.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Ai.Idrak.Arena;

/// <summary>Registers the model arena's Idrak runner and Idrak's metrics, replacing the Infrastructure fallbacks.</summary>
public static class IdrakArenaDependencyInjection
{
    public static IServiceCollection AddMaswaddaIdrakArena(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IModelRunner, IdrakModelRunner>());
        services.Replace(ServiceDescriptor.Singleton<ITextMetricsPort, IdrakTextMetrics>());
        return services;
    }
}
