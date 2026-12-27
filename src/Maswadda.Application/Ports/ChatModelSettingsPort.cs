using Maswadda.Application.Ai;

namespace Maswadda.Application.Ports;

/// <summary>Where a format would run, in Idrak's judgement.</summary>
public enum WeightFit
{
    Unknown = 0,
    Fits = 1,
    Partly = 2,
    OnProcessor = 3,
    DoesNotFit = 4
}

/// <summary>One format of a model's weights, with Idrak's own size and plan.</summary>
/// <param name="Weights">Idrak's name for it; null is as stored.</param>
/// <param name="Bytes">The weights in memory; 0 when Idrak could not tell.</param>
/// <param name="Detail">Idrak's own words.</param>
/// <param name="GainsNothing">It takes no less than what is stored.</param>
/// <param name="IsMixed">Idrak gives some parts a larger format, so it takes more than <paramref name="Bytes"/>, and measures the model first.</param>
/// <param name="IsLoaded">It is loaded now, and <paramref name="Fit"/> is how.</param>
public sealed record WeightFormat(string? Weights, string Name, long Bytes, WeightFit Fit, string Detail, bool GainsNothing = false, bool IsMixed = false, bool IsLoaded = false);

/// <summary>What Idrak keeps on the disk by itself of the models it converted.</summary>
public sealed record KeptConversions(string Folder, int Files, long Bytes);

/// <summary>What can be chosen for one model, read at <paramref name="ReadAt"/>.</summary>
/// <param name="FreeBytes">The free memory of the device then, or null when it does not say.</param>
/// <param name="Loaded">The models in memory then: they take part of it.</param>
/// <param name="CanSaveCopy">Only GGUF files can be written in another format.</param>
public sealed record ChatModelFit(
    string ModelPath,
    string ModelName,
    IReadOnlyList<WeightFormat> Formats,
    int DefaultContext,
    int MostContext,
    string Device,
    bool IsGpu,
    long? FreeBytes,
    IReadOnlyList<string> Loaded,
    bool CanSaveCopy,
    KeptConversions Kept,
    DateTimeOffset ReadAt);

/// <summary>The model a chat uses: <paramref name="Path"/> null is the one from Settings.</summary>
public sealed record ChatModelTarget(string? Path, bool IsAgent);

/// <param name="Folder">Null: beside Idrak's other models.</param>
/// <param name="Bytes">What Idrak said it takes, checked against the free disk space.</param>
public sealed record ModelCopyRequest(string ModelPath, string Weights, string Name, string? Folder, long Bytes);

/// <summary>The settings of a chat's model: its weights, its place, a smaller copy. Idrak does the work.</summary>
public interface IChatModelSettingsPort
{
    /// <summary>The names of Idrak's placements that can be chosen besides its own choice.</summary>
    IReadOnlyList<string> Placements { get; }

    /// <summary>The values the answers have when nothing is chosen.</summary>
    ChatAnswerSettings Defaults(bool isAgent, bool think);

    /// <summary>Reads every format and how it fits now. No weight is read and nothing is loaded.</summary>
    Task<AiResult<ChatModelFit>> ReadAsync(ChatModelTarget target, int? context, string? placement, CancellationToken ct = default);

    /// <summary>Loads the model as chosen, and saves the choice only when that worked.</summary>
    /// <param name="progress">From 0 to 1.</param>
    Task<AiResult<string>> UseAsync(ChatModelTarget target, string modelPath, ChatLoadSettings load, IProgress<double>? progress = null, CancellationToken ct = default);

    /// <summary>Writes a copy of a GGUF model in another format. Returns its path.</summary>
    Task<AiResult<string>> SaveCopyAsync(ModelCopyRequest request, CancellationToken ct = default);
}
