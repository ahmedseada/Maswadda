using Maswadda.Application.Ai;
using Maswadda.Application.Arena;
using Maswadda.Application.Ports;

namespace Maswadda.App.ViewModels.Ai;

/// <summary>
/// The installed chat models as every choice of a model gets them. Each reading runs on a worker thread, and choices that ask
/// while one runs share it: a pad with many chats reads once.
/// </summary>
public sealed class ChatModelListing(IModelRunner models, IAiFeatureReadinessPort? readiness = null)
{
    private readonly Lock _gate = new();
    private Task<AiResult<IReadOnlyList<ArenaModelInfo>>>? _names;
    private Task<AiResult<IReadOnlyList<ArenaModelInfo>>>? _fits;
    private Task<string?>? _settings;

    /// <summary>What is installed, without a word on how it fits this machine.</summary>
    public Task<AiResult<IReadOnlyList<ArenaModelInfo>>> NamesAsync() => Share(ref _names, () => models.ListInstalledAsync(ArenaTaskKind.Chat));

    /// <summary>The same with Idrak's load plan for each model, which takes longer.</summary>
    public Task<AiResult<IReadOnlyList<ArenaModelInfo>>> FitsAsync() => Share(ref _fits, () => models.ListModelsAsync(ArenaTaskKind.Chat));

    /// <summary>True when <see cref="SettingsModelAsync"/> can tell.</summary>
    public bool KnowsSettings => readiness is not null;

    /// <summary>The name of the chat model Settings uses now, or null when none can run.</summary>
    public Task<string?> SettingsModelAsync() =>
        Share(ref _settings, () => Task.FromResult(readiness?.Check(AiFeatureId.ChatCard) is { CanRun: true } ready ? ready.ModelName : null));

    private Task<T> Share<T>(ref Task<T>? running, Func<Task<T>> read)
    {
        lock (_gate)
        {
            return running is { IsCompleted: false } ? running : running = Task.Run(read);
        }
    }
}
