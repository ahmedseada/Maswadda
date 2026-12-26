using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.App.Terminal;

public static class TerminalServiceCollectionExtensions
{
    /// <summary>Registers shell detection, the ConPTY factory and the terminal session service (singletons), and the sessions of the Terminal cards.</summary>
    public static IServiceCollection AddMaswaddaTerminal(this IServiceCollection services)
    {
        services.AddSingleton<IShellEnvironment, SystemShellEnvironment>();
        services.AddSingleton<ShellProfileCatalog>();
        services.AddSingleton<IPseudoTerminalFactory, ConPtyTerminalFactory>();
        services.AddSingleton(sp => new TerminalSessionService(
            sp.GetRequiredService<ShellProfileCatalog>(),
            sp.GetRequiredService<IPseudoTerminalFactory>()));
        services.AddSingleton<TerminalCardSessions>();
        return services;
    }
}
