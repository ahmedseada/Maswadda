using Maswadda.Application.Ports;

namespace Maswadda.Infrastructure.Ai;

/// <summary>The default <see cref="IRelatedCardsPort"/> when the Idrak AI module is not registered.</summary>
public sealed class NoOpRelatedCards : IRelatedCardsPort
{
    private const string Message = "Related cards needs the AI module that searches by meaning, which is not installed.";

    public Task<RelatedCardsResult> FindForCardAsync(Guid itemId, int top = 5, Guid? boardId = null, CancellationToken ct = default) =>
        Task.FromResult(new RelatedCardsResult([], RelatedCardsState.Unavailable, Message));

    public Task<RelatedCardsResult> FindForTextAsync(string text, int top = 5, Guid? boardId = null, CancellationToken ct = default) =>
        Task.FromResult(new RelatedCardsResult([], RelatedCardsState.Unavailable, Message));

    public Task<RelatedPairsResult> FindPairsAsync(Guid boardId, int top = 20, CancellationToken ct = default) =>
        Task.FromResult(new RelatedPairsResult([], RelatedCardsState.Unavailable, Message));
}
