using Maswadda.App.CanvasLayer;
using Maswadda.Application.Ports;
using Maswadda.Application.Sharing;
using Maswadda.Infrastructure.Sharing;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.Sharing;

public static class SharingServiceCollectionExtensions
{
    public static IServiceCollection AddMaswaddaSharing(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IShareTransport, TcpShareTransport>();
        services.AddSingleton<IShareAddresses, NetworkShareAddresses>();
        services.AddSingleton<IStoreChangeWatch, SqliteStoreChangeWatch>();
        services.AddSingleton<IJoinLinkRegistration, JoinLinkRegistration>();
        services.AddSingleton<ISharedFiles>(p => new SharedFiles(p.GetRequiredService<IVaultStorageService>(), key => BackgroundImageStore.Default.ResolvePath(key)));
        services.AddSingleton<PadShares>();
        services.AddSingleton<SharingHost>();
        return services;
    }
}
