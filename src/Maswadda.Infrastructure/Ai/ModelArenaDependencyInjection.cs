using Maswadda.Application.Arena;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Infrastructure.Ai;

/// <summary>Registers the local model arena (L4.10): its run store, services and the fallbacks Maswadda.Ai.Idrak replaces.</summary>
public static class ModelArenaDependencyInjection
{
    public static IServiceCollection AddMaswaddaModelArena(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<NoOpModelArenaServices>();
        services.TryAddSingleton<IModelRunner>(sp => sp.GetRequiredService<NoOpModelArenaServices>());
        services.TryAddSingleton<ITextMetricsPort>(sp => sp.GetRequiredService<NoOpModelArenaServices>());

        services.TryAddSingleton<IArenaResultStore, JsonArenaResultStore>();
        services.TryAddSingleton<ModelArenaService>();
        services.TryAddSingleton<ArenaModelBinding>();
        return services;
    }
}
