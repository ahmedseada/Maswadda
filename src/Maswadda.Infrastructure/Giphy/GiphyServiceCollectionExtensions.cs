using Maswadda.Application.Elements;
using Maswadda.Application.Giphy;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Infrastructure.Giphy;

/// <summary>Registers the GIPHY client, the encrypted key store, AI phrase suggestions and the vault inserter.</summary>
public static class GiphyServiceCollectionExtensions
{
    public static IServiceCollection AddMaswaddaGiphy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // WAVE2-MERGE: D1 registers the same DPAPI protector for Secret elements; TryAdd keeps a single registration.
        services.TryAddSingleton<ISecretProtector, DpapiSecretProtector>();

        services.TryAddSingleton<IGiphyApiKeyStore, GiphyApiKeyStore>();
        services.TryAddSingleton<IGiphyClient, GiphyApiClient>();
        services.TryAddSingleton<GiphySuggestionService>();
        services.TryAddSingleton<GiphyInsertService>();
        return services;
    }
}
