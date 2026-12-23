using Maswadda.Application.Giphy;
using Maswadda.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.Infrastructure.Giphy;

/// <summary>Registers the GIPHY client, the encrypted key store, AI phrase suggestions and the vault inserter.</summary>
public static class GiphyServiceCollectionExtensions
{
    public static IServiceCollection AddMaswaddaGiphy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // The key store encrypts with the app's single ISecretProtector (DPAPI), registered by AddMaswaddaInfrastructure.
        services.TryAddSingleton<IGiphyApiKeyStore, GiphyApiKeyStore>();
        services.TryAddSingleton<IGiphyClient, GiphyApiClient>();
        services.TryAddSingleton<GiphySuggestionService>();
        services.TryAddSingleton<GiphyInsertService>();
        return services;
    }
}
