using Maswadda.Application.Ai;
using Maswadda.Application.Arena;
using Maswadda.Application.Ports;

namespace Maswadda.App.ViewModels.Ai;

/// <summary>
/// The installed chat models as every choice of a model gets them. Each reading runs on a worker thread, and choices that ask
/// while one runs share it: a pad with many chats reads once.
/// </summary>
public sealed class ChatModelListing(IModelRunner models, IAiFeatureReadinessPort? readiness = null, bool hasCoders = false, ChatModelDownloads? downloads = null)
{
    private readonly Lock _gate = new();
    private Task<AiResult<IReadOnlyList<ArenaModelInfo>>>? _names;
    private Task<AiResult<IReadOnlyList<ArenaModelInfo>>>? _fits;
    private readonly Dictionary<AiFeatureId, Task<string?>> _settings = [];
    private ChatModelListing? _withCoders;

    /// <summary>The same with the models made for code, for the features that write code.</summary>
    public ChatModelListing WithCoders => hasCoders ? this : _withCoders ??= new ChatModelListing(models, readiness, hasCoders: true);

    /// <summary>More models to get; null where the choice is only among the installed ones.</summary>
    public ChatModelDownloads? Downloads => downloads;

    /// <summary>What is installed, without a word on how it fits this machine.</summary>
    public Task<AiResult<IReadOnlyList<ArenaModelInfo>>> NamesAsync() => Share(ref _names, () => ReadAsync(kind => models.ListInstalledAsync(kind)));

    /// <summary>The same with Idrak's load plan for each model, which takes longer.</summary>
    public Task<AiResult<IReadOnlyList<ArenaModelInfo>>> FitsAsync() => Share(ref _fits, () => ReadAsync(kind => models.ListModelsAsync(kind)));

    /// <summary>True when <see cref="SettingsModelAsync"/> can tell.</summary>
    public bool KnowsSettings => readiness is not null;

    /// <summary>The name of the model Settings gives <paramref name="feature"/> now, or null when none can run.</summary>
    public Task<string?> SettingsModelAsync(AiFeatureId feature)
    {
        lock (_gate)
        {
            Task<string?>? running = _settings.GetValueOrDefault(feature);
            return _settings[feature] = Share(ref running, () => Task.FromResult(readiness?.Check(feature) is { CanRun: true } ready ? ready.ModelName : null));
        }
    }

    private async Task<AiResult<IReadOnlyList<ArenaModelInfo>>> ReadAsync(Func<ArenaTaskKind, Task<AiResult<IReadOnlyList<ArenaModelInfo>>>> read)
    {
        AiResult<IReadOnlyList<ArenaModelInfo>> chat = await read(ArenaTaskKind.Chat).ConfigureAwait(false);
        if (!hasCoders || !chat.IsSuccess)
        {
            return chat;
        }

        AiResult<IReadOnlyList<ArenaModelInfo>> coders = await read(ArenaTaskKind.FillInMiddle).ConfigureAwait(false);
        return coders.IsSuccess ? AiResult<IReadOnlyList<ArenaModelInfo>>.Ok([.. chat.Value!.Concat(coders.Value!).DistinctBy(m => m.Id)]) : coders;
    }

    private Task<T> Share<T>(ref Task<T>? running, Func<Task<T>> read)
    {
        lock (_gate)
        {
            return running is { IsCompleted: false } ? running : running = Task.Run(read);
        }
    }
}
