using Maswadda.Application.Ports;

namespace Maswadda.Application.Arena;

/// <summary>Settings a runner applies identically to every model in a run.</summary>
/// <param name="MaxTokens">Most tokens to generate.</param>
/// <param name="Temperature">Sampling temperature (0: greedy).</param>
/// <param name="Language">Transcription language ("ar", "en"), null to detect.</param>
public sealed record ModelRunOptions(int MaxTokens = 256, float Temperature = 0f, string? Language = null);

/// <summary>One model call's output and measurements.</summary>
/// <param name="Text">The output.</param>
/// <param name="Latency">Inference time, excluding the load.</param>
/// <param name="LoadTime">Time to load the model (zero when it was already loaded).</param>
/// <param name="TokensPerSecond">Generation speed, when reported.</param>
/// <param name="GeneratedTokens">Tokens generated, when known.</param>
/// <param name="PeakMemoryBytes">Peak process (or device) memory during the call.</param>
/// <param name="Device">The device the model ran on.</param>
public sealed record ModelRunOutput(
    string Text,
    TimeSpan Latency,
    TimeSpan LoadTime,
    double? TokensPerSecond,
    int? GeneratedTokens,
    long? PeakMemoryBytes,
    string Device);

/// <summary>
/// Runs a SPECIFIC local model (by id, its folder or .gguf path) rather than the automatically resolved one, so the arena
/// can put two models through identical inputs and settings (L4.10).
/// </summary>
/// <remarks>The Idrak implementation runs on the shared adapter base (lease by path on the slot's device).</remarks>
public interface IModelRunner
{
    /// <summary>The same models by name and size only, without waiting for the load plans.</summary>
    Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ListInstalledAsync(ArenaTaskKind task, CancellationToken ct = default) => ListModelsAsync(task, ct);

    /// <summary>Installed models that can do <paramref name="task"/>, with Idrak's load plan for each.</summary>
    Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ListModelsAsync(ArenaTaskKind task, CancellationToken ct = default);

    /// <summary>Chat generation: <paramref name="systemPrompt"/> + <paramref name="userPrompt"/>.</summary>
    Task<AiResult<ModelRunOutput>> GenerateAsync(string modelId, string systemPrompt, string userPrompt, ModelRunOptions options, CancellationToken ct = default);

    /// <summary>Fill-in-the-middle: the code between <paramref name="prefix"/> and <paramref name="suffix"/>.</summary>
    Task<AiResult<ModelRunOutput>> FillInMiddleAsync(string modelId, string prefix, string suffix, string? language, ModelRunOptions options, CancellationToken ct = default);

    /// <summary>Speech to text for <paramref name="audioPath"/>.</summary>
    Task<AiResult<ModelRunOutput>> TranscribeAsync(string modelId, string audioPath, ModelRunOptions options, CancellationToken ct = default);

    /// <summary>The text in the image at <paramref name="imagePath"/>.</summary>
    Task<AiResult<ModelRunOutput>> ReadImageTextAsync(string modelId, string imagePath, ModelRunOptions options, CancellationToken ct = default);

    /// <summary>Releases the models the runner loaded, so the next sequential model has the memory.</summary>
    Task ReleaseAsync(CancellationToken ct = default);
}

/// <summary>Persists finished arena runs (and their votes) for the leaderboard.</summary>
public interface IArenaResultStore
{
    /// <summary>Every stored run, oldest first.</summary>
    Task<IReadOnlyList<ArenaRunRecord>> LoadAsync(CancellationToken ct = default);

    /// <summary>Adds <paramref name="run"/>, or replaces the stored run with its id (e.g. after new votes).</summary>
    Task SaveAsync(ArenaRunRecord run, CancellationToken ct = default);
}
