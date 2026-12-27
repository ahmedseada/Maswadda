using Idrak.Text;
using System.Collections.Concurrent;
using System.Runtime;
using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Abstraction.Serving;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Idrak.Models;
using Idrak.Models.Abstractions;
using Idrak.Vision.Plugins.Crnn;
using Maswadda.Ai.Idrak.Voice;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>A loaded model held for the length of one call: it is not unloaded until the lease is disposed.</summary>
public sealed class ModelLease<T> : IDisposable where T : class
{
    private Action? _release;

    internal ModelLease(T model, string name, Action release)
    {
        Model = model;
        Name = name;
        _release = release;
    }

    public T Model { get; }

    public string Name { get; }

    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}

/// <summary>
/// Every Idrak model Maswadda loads but the voices (<see cref="IdrakVoiceHost"/>), held by Idrak's
/// <see cref="ModelHost{TModel}"/>: one load per model, leases, keep-alive, idle unload. Maswadda maps its settings to it:
/// the slot's device and the keep-alive (<see cref="KeepAlive"/>). A load
/// Idrak refuses fails with Idrak's reason: Maswadda never tries another device. After an unload Idrak's pooled blocks are returned (<see cref="ReleaseMemory"/>).
/// </summary>
public sealed class IdrakModelHost : IModelLeaseManagerPort, IDisposable
{
    /// <summary>What a key of the host loads (Idrak's host knows a model by its name alone).</summary>
    private sealed record ModelRequest(string Path, string Role, Device Device, Func<IDisposable> Load)
    {
        public string Name { get; } = DisplayName(Path);
    }

    /// <summary>A loaded model that reports when Idrak's host unloads it (the host has no event for it).</summary>
    private sealed class HostedModel(IDisposable model, Action<Exception?> unloaded) : IDisposable
    {
        public IDisposable Model { get; } = model;

        public void Dispose()
        {
            Exception? error = null;
            try
            {
                Model.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = ex;
            }

            unloaded(error);
        }
    }

    private const string TextRole = "Text";

    private readonly ISettingsService _settingsService;
    private readonly IdrakDeviceResolver _deviceResolver;
    private readonly IdrakVoiceHost _voices;
    private readonly ILogger<IdrakModelHost> _logger;
    private readonly ModelHost<HostedModel> _host;
    private readonly ConcurrentDictionary<string, ModelRequest> _requests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, WeightPlan> _placed = new(StringComparer.Ordinal);
    private readonly Lock _announceLock = new();
    private Task _announced = Task.CompletedTask;
    private int _unloadsToAnnounce;
    private AppSettings _applied;
    private volatile bool _disposed;

    public IdrakModelHost(ISettingsService settingsService, IdrakDeviceResolver deviceResolver, IdrakVoiceHost voices, ILogger<IdrakModelHost> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _deviceResolver = deviceResolver ?? throw new ArgumentNullException(nameof(deviceResolver));
        _voices = voices ?? throw new ArgumentNullException(nameof(voices));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _host = new ModelHost<HostedModel>(Load, TimeSpan.Zero);
        _applied = _settingsService.Current;
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>Raised whenever a model is loaded or unloaded.</summary>
    public event Action? LoadedModelsChanged;

    /// <summary>Raised with a model's full path after it is unloaded (drop generators that reference it).</summary>
    public event Action<string>? ModelUnloaded;

    /// <summary>The number of loaded models (voices apart).</summary>
    public int LoadedCount => _host.Loaded.Count;

    /// <summary>Tokens a generation may use: the context Idrak chooses a model's weights for (<see cref="AutoWeights.DefaultContext"/>).</summary>
    public static int ContextLength => AutoWeights.DefaultContext;

    /// <summary>
    /// The options a decoder is loaded with on <paramref name="device"/>: Idrak chooses the weights' format
    /// (<see cref="PretrainedOptions.AutoWeights"/>, as the idrak CLI loads without -w), the context, the run's element type
    /// and the layers' placement.
    /// </summary>
    public static PretrainedOptions TextOptions(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return new PretrainedOptions { Device = device, Families = IdrakFamilies.Text, ChatTemplateReader = JinjaChatTemplate.Reader };
    }

    /// <summary>
    /// Leases the decoder at <paramref name="modelPath"/> for one call, on <paramref name="slot"/>'s device. A run that needs more
    /// than <see cref="ContextLength"/> tokens names its <paramref name="context"/>, and Idrak chooses the weights and their place for that.
    /// </summary>
    /// <param name="chosen">
    /// How the user wants a chat to load it (M11). One copy of a model is kept: an idle one loaded in another way is unloaded
    /// first. Another feature, which has no choice, shares the copy of a chat that is answering now.
    /// </param>
    /// <param name="dropWhenCancelled">A load the caller did not wait for is unloaded when it ends.</param>
    public async Task<ModelLease<PretrainedModel>> LeaseTextAsync(
        string modelPath, IProgress<double>? progress = null, CancellationToken ct = default, AiModelSlot slot = AiModelSlot.Chat, int? context = null,
        ChatLoadSettings? chosen = null, bool dropWhenCancelled = false)
    {
        chosen = chosen is { IsDefault: false } ? chosen : null;
        if (await KeepOneCopyAsync(modelPath, slot, context, chosen, ct).ConfigureAwait(false) is { } shared)
        {
            return await AcquireAsync<PretrainedModel>(shared, _requests[shared], ct).ConfigureAwait(false);
        }

        return await LeaseAsync(
            modelPath, slot, TextRole, (path, device) => LoadText(path, device, progress, chosen?.Context ?? context, chosen), ct,
            variant: chosen is null ? Variant(context) : Variant(chosen), dropWhenCancelled: dropWhenCancelled).ConfigureAwait(false);
    }

    /// <summary>The copies of a text model in memory: how each was chosen (null: Idrak's own way), where its layers are, and whether it is in use.</summary>
    internal IReadOnlyList<(string Variant, WeightPlan? Placement, bool IsInUse)> CopiesOf(string modelPath)
    {
        string start = $"{TextRole}|{Path.GetFullPath(modelPath)}|".ToUpperInvariant();
        return [.. _host.Loaded.Where(m => m.Name.StartsWith(start, StringComparison.Ordinal))
            .Select(m => (m.Name[(m.Name.IndexOf('|', start.Length) is var at and >= 0 ? at : m.Name.Length)..], _placed.GetValueOrDefault(m.Name), m.ActiveUsers > 0))];
    }

    // Null: load it as asked. Else the key of the copy to share.
    private async Task<string?> KeepOneCopyAsync(string modelPath, AiModelSlot slot, int? context, ChatLoadSettings? chosen, CancellationToken ct)
    {
        if (chosen is null && !_host.Loaded.Any(m => m.Name.Contains(ChosenMark, StringComparison.Ordinal)))
        {
            return null; // nobody chose anything
        }

        string own = chosen is null ? string.Empty : Variant(chosen).ToUpperInvariant();
        await UnloadAsync(
            m => m.Role == TextRole && ModelSlotBindings.SamePath(_requests[m.Key].Path, modelPath)
                && (chosen is null ? m.Key.Contains(ChosenMark, StringComparison.Ordinal) : !m.Key.EndsWith(own, StringComparison.Ordinal)),
            ct).ConfigureAwait(false);
        if (chosen is not null || context is not null)
        {
            return null;
        }

        string here = $"{TextRole}|{Path.GetFullPath(modelPath)}|{IdrakDeviceResolver.ToDevice(_deviceResolver.ChooseFor(slot))}{ChosenMark}".ToUpperInvariant();
        return _host.Loaded.FirstOrDefault(m => m.Name.StartsWith(here, StringComparison.Ordinal))?.Name;
    }

    /// <summary>
    /// The user chose the model at <paramref name="modelPath"/> for a run with <paramref name="context"/>: the text models nobody is
    /// using are unloaded, also the same one loaded for a shorter context, so they do not keep their memory from it.
    /// </summary>
    internal Task UnloadForAsync(string modelPath, int context, CancellationToken ct) =>
        UnloadAsync(m => m.Role == TextRole && !(ModelSlotBindings.SamePath(_requests[m.Key].Path, modelPath) && m.Key.EndsWith(Variant(context)!, StringComparison.Ordinal)), ct);

    private const string ChosenMark = "|CHOSEN|";

    /// <summary>The end of the key of a model loaded as <paramref name="chosen"/>.</summary>
    internal static string Variant(ChatLoadSettings chosen) => $"{ChosenMark}{chosen.Context}|{chosen.Placement}|{chosen.Weights}|";

    private static string? Variant(int? context) => context is { } tokens ? $"|{tokens}" : null;

    /// <summary>Leases the Whisper (or CTC) recognizer at <paramref name="modelPath"/> for one call.</summary>
    public Task<ModelLease<ISpeechRecognizer>> LeaseSpeechAsync(string modelPath, CancellationToken ct = default) =>
        LeaseAsync(modelPath, AiModelSlot.Speech, "Speech", LoadSpeech, ct);

    /// <summary>Leases the sentence encoder at <paramref name="modelPath"/> for one call.</summary>
    public Task<ModelLease<PretrainedEncoderModel>> LeaseEncoderAsync(string modelPath, CancellationToken ct = default) =>
        LeaseAsync(modelPath, AiModelSlot.Embedding, "Embedding", LoadEncoder, ct);

    /// <summary>Leases the CRNN line reader at <paramref name="modelPath"/> for one call (on the CPU: it is 3 MB).</summary>
    public Task<ModelLease<CrnnRecognizer>> LeaseCrnnAsync(string modelPath, CancellationToken ct = default) =>
        LeaseAsync(modelPath, AiModelSlot.LineOcr, "LineOcr", (path, _) => CrnnRecognizer.Load(path, Device.Cpu), ct, cpuOnly: true);

    /// <summary>
    /// How long a model stays loaded after its last use, whatever its size: <see cref="AppSettings.HeavyModelIdleMinutes"/>;
    /// null (no limit) when that is negative.
    /// </summary>
    internal static TimeSpan? KeepAlive(AppSettings settings) =>
        settings.HeavyModelIdleMinutes < 0 ? null : TimeSpan.FromMinutes(settings.HeavyModelIdleMinutes);

    /// <inheritdoc />
    public IReadOnlyList<LoadedModelLeaseInfo> GetLoadedModels()
    {
        bool kept = KeepAlive(_settingsService.Current) is null;
        return
        [
            .. _host.Loaded.Select(m =>
            {
                ModelRequest request = _requests[m.Name];
                return new LoadedModelLeaseInfo(m.Name, request.Name, request.Role, kept, m.LoadedAt, m.ExpiresAt);
            }),
            .. _voices.Loaded.Select(v => new LoadedModelLeaseInfo(v.Name, DisplayName(v.Name), "Voice", kept, v.LoadedAt, v.ExpiresAt))
        ];
    }

    /// <inheritdoc />
    public Task<int> UnloadIdleModelsAsync(CancellationToken ct = default) => UnloadAsync(m => !m.IsPinnedWarm, ct);

    /// <inheritdoc />
    public Task UnloadAllModelsAsync(CancellationToken ct = default) => UnloadAsync(_ => true, ct);

    /// <inheritdoc />
    public Task UnloadOtherTextModelsAsync(string? modelPath, CancellationToken ct = default) =>
        UnloadAsync(m => m.Role == TextRole && (modelPath is null || !ModelSlotBindings.SamePath(_requests[m.Key].Path, modelPath)), ct);

    // Models in use stay: Idrak's Unload refuses them. Waits until the unloads are announced and their memory returned.
    private async Task<int> UnloadAsync(Func<LoadedModelLeaseInfo, bool> which, CancellationToken ct)
    {
        int models = 0, voices = 0;
        foreach (LoadedModelLeaseInfo model in GetLoadedModels().Where(which))
        {
            if (_host.Unload(model.Key))
            {
                models++;
            }
            else if (_voices.Unload(model.Key))
            {
                voices++;
            }
        }

        if (voices > 0)
        {
            Announce(ReleaseMemory);
        }

        Task announced;
        lock (_announceLock)
        {
            announced = _announced;
        }

        await announced.WaitAsync(ct).ConfigureAwait(false);
        return models + voices;
    }

    /// <summary>Leases a model on <paramref name="slot"/>'s device.</summary>
    public async Task<ModelLease<T>> LeaseAsync<T>(
        string modelPath,
        AiModelSlot slot,
        string role,
        Func<string, Device, T> loader,
        CancellationToken ct,
        bool cpuOnly = false,
        string? variant = null,
        bool dropWhenCancelled = false)
        where T : class, IDisposable
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        string fullPath = Path.GetFullPath(modelPath);
        Device on = cpuOnly ? Device.Cpu : IdrakDeviceResolver.ToDevice(_deviceResolver.ChooseFor(slot));
        return await AcquireAsync<T>($"{role}|{fullPath}|{on}{variant}".ToUpperInvariant(), new ModelRequest(fullPath, role, on, () => loader(fullPath, on)), ct, dropWhenCancelled).ConfigureAwait(false);
    }

    private async Task<ModelLease<T>> AcquireAsync<T>(string key, ModelRequest request, CancellationToken ct, bool dropWhenCancelled = false) where T : class
    {
        _requests[key] = request;
        Task<ModelHost<HostedModel>.Lease> acquiring = Task.Run(Acquire, ct);
        ModelHost<HostedModel>.Lease lease;
        try
        {
            lease = await acquiring.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Idrak's load cannot be stopped: the caller leaves now, and its lease ends when the load does.
            _ = acquiring.ContinueWith(EndUnused, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            throw;
        }

        return new ModelLease<T>((T)lease.Model.Model, request.Name, () => End(lease));

        ModelHost<HostedModel>.Lease Acquire()
        {
            ModelHost<HostedModel>.Lease acquired = _host.Acquire(key);
            if (acquired.LoadDuration > TimeSpan.Zero)
            {
                Announce(() => LoadedModelsChanged?.Invoke());
            }

            return acquired;
        }

        void EndUnused(Task<ModelHost<HostedModel>.Lease> ended)
        {
            if (ended.IsCompletedSuccessfully)
            {
                End(ended.Result);
                if (dropWhenCancelled)
                {
                    _host.Unload(key);
                }
            }
            else if (ended.Exception is { } error)
            {
                _logger.LogDebug(error, "Loading {Model} failed after its caller cancelled.", request.Path);
            }
        }

        // The settings may have changed since the model was leased.
        void End(ModelHost<HostedModel>.Lease used)
        {
            used.KeepAlive = KeepAlive(_settingsService.Current);
            used.Dispose();
        }
    }

    // Idrak's host calls this once per key, on the thread of the first caller.
    private HostedModel Load(string key)
    {
        ModelRequest request = _requests[key];
        IDisposable model = request.Load();
        if (model is PretrainedModel { Placement: { } placement })
        {
            _placed[key] = placement;
        }
        else
        {
            _placed.TryRemove(key, out _);
        }

        _logger.LogInformation("Loaded {Role} model {Name} on {Device}.", request.Role, request.Name, request.Device);
        return new HostedModel(model, error => OnUnloaded(request, error));
    }

    // Runs under the lock of Idrak's host, so what follows an unload is only queued here.
    private void OnUnloaded(ModelRequest request, Exception? error)
    {
        if (error is null)
        {
            _logger.LogInformation("Unloaded {Role} model {Name}.", request.Role, request.Name);
        }
        else
        {
            _logger.LogDebug(error, "Error disposing model {Name}.", request.Name);
        }

        Interlocked.Increment(ref _unloadsToAnnounce);
        Announce(() =>
        {
            bool last = Interlocked.Decrement(ref _unloadsToAnnounce) == 0;
            ModelUnloaded?.Invoke(request.Path);
            if (last)
            {
                ReleaseMemory();                        // once for models unloaded together
            }

            LoadedModelsChanged?.Invoke();
        });
    }

    // One after another on the thread pool, outside the lock of Idrak's host.
    private void Announce(Action action)
    {
        lock (_announceLock)
        {
            _announced = _announced.ContinueWith(_ => Run(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        void Run()
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                action();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogWarning(ex, "A listener failed on a change of the loaded models.");
            }
        }
    }

    private PretrainedModel LoadText(string path, Device device, IProgress<double>? progress, int? context, ChatLoadSettings? chosen)
    {
        PretrainedOptions options = TextOptions(device) with
        {
            AutoWeightsContext = context,
            Weights = IdrakWeights.Named(chosen?.Weights),
            WeightPlacement = IdrakWeights.PlacementNamed(chosen?.Placement),
            Progress = progress is null ? null : new Progress<PretrainedLoadProgress>(p => progress.Report(p.Fraction))
        };

        PretrainedModel model = PretrainedModel.Load(path, options);
        _logger.LogInformation(
            "Loaded {Model} on {Device}: {Notes}; placement {Placement}",
            System.IO.Path.GetFileName(path.TrimEnd('\\', '/')),
            device,
            string.Join(", ", model.Notes),
            model.Placement?.ToString() ?? "all layers on the device");
        return model;
    }

    private static ISpeechRecognizer LoadSpeech(string path, Device device)
    {
        return SpeechModels.Load(path, new SpeechModelOptions { Device = device, Families = IdrakFamilies.Speech });
    }

    private static PretrainedEncoderModel LoadEncoder(string path, Device device)
    {
        return PretrainedEncoderModel.Load(path, new PretrainedEncoderOptions { Device = device, Families = IdrakFamilies.Text });
    }

    /// <summary>Returns Idrak's pooled blocks and compacts the heap (large-object heap included).</summary>
    public static void ReleaseMemory()
    {
        try
        {
            ComputeResources.ReleaseCachedMemory();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            // A device that cannot release its cache keeps it.
        }

        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    // Idle models are unloaded when they no longer match the settings; their next use loads them as set.
    private void OnSettingsChanged(AppSettings updated)
    {
        AppSettings before = Interlocked.Exchange(ref _applied, updated);
        bool all = !updated.EnableAiFeatures || DeviceSignature(updated) != DeviceSignature(before)
            || KeepAlive(updated) != KeepAlive(before);
        bool rebound = updated.AiSlotModels != before.AiSlotModels;
        foreach (LoadedModel model in all || rebound ? _host.Loaded : [])
        {
            // A text model the user switched away from would keep its memory from the one that takes its place.
            if (all || (_requests[model.Name] is { Role: TextRole } request && !IsBound(updated, request.Path)))
            {
                _host.Unload(model.Name);
            }
        }
    }

    private static bool IsBound(AppSettings settings, string path) =>
        ModelSlotBindings.All(settings).Values.Any(bound => ModelSlotBindings.SamePath(bound, path));

    private static string DeviceSignature(AppSettings s) =>
        $"{s.PreferredIdrakDevice}|{s.TextModelDevice}|{s.VisionModelDevice}|{s.SpeechModelDevice}|{s.EmbeddingModelDevice}";

    private static string DisplayName(string fullPath) => ModelNames.Of(fullPath);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _host.Dispose();
    }
}
