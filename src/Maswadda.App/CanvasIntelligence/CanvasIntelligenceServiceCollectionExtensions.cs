using Maswadda.Application.CanvasIntelligence;
using Maswadda.Application.CardGraph;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Maswadda.App.CanvasIntelligence;

/// <summary>Registers the card-graph rewriter, its undo history and the embedding-driven canvas tools.</summary>
public static class CanvasIntelligenceServiceCollectionExtensions
{
    public static IServiceCollection AddMaswaddaCanvasIntelligence(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Shared card-graph services (also used by "Convert to ▸" / split / combine).
        services.TryAddSingleton<ICardPlainTextProvider>(DefaultCardPlainTextProvider.Instance);
        services.TryAddSingleton<ICanvasChangeHistory, CanvasChangeHistory>();
        services.TryAddSingleton<ICardGraphRewriter, CardGraphRewriter>();

        // Embedding-driven features (one shared embedding cache).
        services.TryAddSingleton<CardEmbeddingIndex>();
        services.TryAddSingleton<SpatialOrganizerService>();
        services.TryAddSingleton<DuplicateFinderService>();
        services.TryAddSingleton<AutoFileService>();

        services.TryAddSingleton<CanvasIntelligenceViewModel>();
        return services;
    }
}
