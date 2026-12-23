using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Maswadda.Infrastructure.Persistence;
using Maswadda.Infrastructure.Workspaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Validation;

public static class ValidationServiceCollectionExtensions
{
    /// <summary>
    /// Registers the shared sandbox core (allowlist + job-object runner), the shared isolated workspaces, the
    /// validation runner, badge persistence and the Validation panel (singletons).
    /// </summary>
    public static IServiceCollection AddMaswaddaValidation(this IServiceCollection services)
    {
        services.AddSingleton(CommandAllowlist.Default);
        services.AddSingleton<ISandboxedCommandRunner, ProcessSandboxedCommandRunner>();
        services.AddSingleton<IIsolatedWorkspaceFactory>(sp => new IsolatedWorkspaceFactory(
            sp.GetRequiredService<ISandboxedCommandRunner>(),
            rootDirectory: null,
            sp.GetService<ILogger<IsolatedWorkspaceFactory>>()));
        services.AddSingleton<IValidationResultRepository, SqliteValidationResultRepository>();
        services.AddSingleton<ProjectDetector>();
        services.AddSingleton<IValidationRunner>(sp => new ValidationRunner(
            sp.GetRequiredService<ISandboxedCommandRunner>(),
            sp.GetRequiredService<IIsolatedWorkspaceFactory>(),
            sp.GetRequiredService<ProjectDetector>()));
        services.AddSingleton<ValidationBadgeStore>();
        services.AddSingleton<ValidationPanelViewModel>();
        return services;
    }
}
