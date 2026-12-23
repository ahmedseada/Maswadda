using Maswadda.Application.Arena;
using Maswadda.Application.Ports;

namespace Maswadda.Infrastructure.Ai;

/// <summary>
/// Fallbacks for the model arena (L4.10) when the Idrak adapters are not registered: no models to run and no metrics.
/// <c>AddMaswaddaIdrakAi()</c> in Maswadda.Ai.Idrak replaces both with <c>IdrakModelRunner</c> and <c>IdrakTextMetrics</c>.
/// </summary>
public sealed class NoOpModelArenaServices : IModelRunner, ITextMetricsPort
{
    private const string Provider = "Idrak";

    public Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ListModelsAsync(ArenaTaskKind task, CancellationToken ct = default) =>
        Task.FromResult(AiResult<IReadOnlyList<ArenaModelInfo>>.NotConfigured(Provider));

    public Task<AiResult<ModelRunOutput>> GenerateAsync(string modelId, string systemPrompt, string userPrompt, ModelRunOptions options, CancellationToken ct = default) =>
        Task.FromResult(AiResult<ModelRunOutput>.NotConfigured(Provider));

    public Task<AiResult<ModelRunOutput>> FillInMiddleAsync(string modelId, string prefix, string suffix, string? language, ModelRunOptions options, CancellationToken ct = default) =>
        Task.FromResult(AiResult<ModelRunOutput>.NotConfigured(Provider));

    public Task<AiResult<ModelRunOutput>> TranscribeAsync(string modelId, string audioPath, ModelRunOptions options, CancellationToken ct = default) =>
        Task.FromResult(AiResult<ModelRunOutput>.NotConfigured(Provider));

    public Task<AiResult<ModelRunOutput>> ReadImageTextAsync(string modelId, string imagePath, ModelRunOptions options, CancellationToken ct = default) =>
        Task.FromResult(AiResult<ModelRunOutput>.NotConfigured(Provider));

    public Task ReleaseAsync(CancellationToken ct = default) => Task.CompletedTask;

    public bool IsAvailable(string metric) => false;

    public MetricScore? Score(string metric, string answer, string reference) => null;
}
