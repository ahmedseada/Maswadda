using Maswadda.App.ViewModels;
using Maswadda.Application.Elements;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.App.Conversion;

public static class ConversionServiceCollectionExtensions
{
    /// <summary>
    /// Registers the conversion registry and planner and attaches the planner to the board view model. Plans are written
    /// through the shared card-graph rewriter (K1, <c>AddMaswaddaCanvasIntelligence</c>), which re-points lines and records
    /// one undo step per conversion. Call after <c>AddSingleton&lt;BoardViewModel&gt;()</c>: the board registration is
    /// replaced by one that builds the same view model and attaches conversion to it.
    /// </summary>
    public static IServiceCollection AddMaswaddaConversion(this IServiceCollection services)
    {
        // WAVE2-MERGE: D1 phase 2 registers ISecretProtector for Secret cards; TryAdd keeps theirs when present.
        services.TryAddSingleton<ISecretProtector, DpapiSecretProtector>();
        services.TryAddSingleton(_ => ElementConversionRegistry.CreateDefault());
        services.TryAddSingleton(sp => new ElementConversionService(
            sp.GetRequiredService<ElementConversionRegistry>(),
            sp.GetRequiredService<IDateTimeProvider>(),
            sp.GetService<ISecretProtector>()));

        services.AddSingleton(sp =>
        {
            BoardViewModel board = ActivatorUtilities.CreateInstance<BoardViewModel>(sp);
            board.AttachConversion(sp.GetRequiredService<ElementConversionService>());
            return board;
        });
        return services;
    }
}
