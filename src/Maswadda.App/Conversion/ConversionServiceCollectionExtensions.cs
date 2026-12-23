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
    /// Registers the conversion registry, planner, edge rewriter and change applier, and attaches them to the board view
    /// model. Call after <c>AddSingleton&lt;BoardViewModel&gt;()</c>: the board registration is replaced by one that
    /// builds the same view model and attaches conversion to it.
    /// </summary>
    public static IServiceCollection AddMaswaddaConversion(this IServiceCollection services)
    {
        // WAVE2-MERGE: D1 phase 2 registers ISecretProtector for Secret cards; TryAdd keeps theirs when present.
        services.TryAddSingleton<ISecretProtector, DpapiSecretProtector>();
        services.TryAddSingleton(_ => ElementConversionRegistry.CreateDefault());
        // WAVE2-MERGE: K1's near-duplicate merge must resolve this same ICardGraphRewriter (one shared edge re-pointing service).
        services.TryAddSingleton<ICardGraphRewriter, CardGraphRewriter>();
        services.TryAddSingleton(sp => new ElementConversionService(
            sp.GetRequiredService<ElementConversionRegistry>(),
            sp.GetRequiredService<ICardGraphRewriter>(),
            sp.GetRequiredService<IDateTimeProvider>(),
            sp.GetService<ISecretProtector>()));
        services.TryAddSingleton<CardGraphChangeApplier>();

        services.AddSingleton(sp =>
        {
            BoardViewModel board = ActivatorUtilities.CreateInstance<BoardViewModel>(sp);
            board.AttachConversion(sp.GetRequiredService<ElementConversionService>(), sp.GetRequiredService<CardGraphChangeApplier>());
            return board;
        });
        return services;
    }
}
