using Maswadda.Infrastructure.CodeCheck;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.Checker;

/// <summary>Registers the Checker panel and its UI-free services.</summary>
public static class CheckerServiceCollectionExtensions
{
    public static IServiceCollection AddMaswaddaChecker(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddMaswaddaCodeCheck();
        services.AddSingleton<CheckerViewModel>();
        return services;
    }
}
