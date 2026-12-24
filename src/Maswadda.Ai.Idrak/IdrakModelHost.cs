using System.Collections.Concurrent;
using System.Runtime;
using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Abstraction.Serving;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Idrak.Models;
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
/// the slot's device, the tier's context, and the keep-alive (<see cref="KeepAlive"/>). A model that cannot load on its GPU
/// is loaded on the CPU. After an unload Idrak's pooled blocks are returned (<see cref="ReleaseMemory"/>).
/// </summary>
public sealed class IdrakModelHost : IModelLeaseManagerPort, IDisposable
{
    /// <summary>Weights at or under this size count as tiny and may be pinned warm.</summary>
    public const long WarmPinMaxDiskBytes = 2_000L << 20;

    /// <summary>What a key of the host loads (Idrak's host knows a model by its name alone).</summary>
    private sealed record ModelRequest(string Path, string Role, Device Device, bool IsTiny, Func<IDisposable> Load)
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

    private readonly ISettingsService _settingsService;
    private readonly IdrakDeviceResolver _deviceResolver;
    private readonly IdrakVoiceHost _voices;
    private readonly ILogger<IdrakModelHost> _logger;
    private readonly ModelHost<HostedModel> _host;
    private readonly ConcurrentDictionary<string, ModelRequest> _requests = new(StringComparer.Ordinal);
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

    /// <summary>Tokens a generation may use at the current tier.</summary>
    public int ContextLength => ModelTierPolicy.Limits(_settingsService.Current.ModelTier).ContextLength;

    /// <summary>The KV-cache format generators use: int8 (a quarter of float32's memory, Arabic quality unchanged in tests).</summary>
    public static KeyValueFormat CacheFormat => KeyValueFormat.Int8;

    /// <summary>
    /// The options a decoder is loaded with on <paramref name="device"/> at <paramref name="contextLength"/>: Idrak chooses
    /// the weights' format (<see cref="PretrainedOptions.AutoWeights"/>: the largest that fits the device's free memory with
    /// the key/value room of the context, as the idrak CLI loads without -w), the run's element type and the layers'
    /// placement (its defaults); Maswadda only caps the positions to the tier's context.
    /// </summary>
    public static PretrainedOptions TextOptions(Device device, int contextLength)
    {
        ArgumentNullException.ThrowIfNull(device);
        return new PretrainedOptions { Device = device, MaxPositions = contextLength, AutoWeights = true, AutoWeightsContext = contextLength };
    }

    /// <summary>Leases the decoder at <paramref name="modelPath"/> for one call, on <paramref name="slot"/>'s device.</summary>
    public Task<ModelLease<PretrainedModel>> LeaseTextAsync(string modelPath, IProgress<double>? progress = null, CancellationToken ct = default, AiModelSlot slot = AiModelSlot.Chat) =>
        LeaseAsync(modelPath, slot, "Text", (path, device) => LoadText(path, device, progress), ct);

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
    /// How long a model stays loaded after its last use: <see cref="AppSettings.HeavyModelIdleMinutes"/>; null (no limit)
    /// when that is negative, or for a tiny model with <see cref="AppSettings.KeepTinyModelsWarm"/>.
    /// </summary>
    internal static TimeSpan? KeepAlive(AppSettings settings, bool isTiny) =>
        (isTiny && settings.KeepTinyModelsWarm) || settings.HeavyModelIdleMinutes < 0 ? null : TimeSpan.FromMinutes(settings.HeavyModelIdleMinutes);

    /// <inheritdoc />
    public IReadOnlyList<LoadedModelLeaseInfo> GetLoadedModels()
    {
        bool keepTiny = _settingsService.Current.KeepTinyModelsWarm;
        return
        [
            .. _host.Loaded.Select(m =>
            {
                ModelRequest request = _requests[m.Name];
                return new LoadedModelLeaseInfo(m.Name, request.Name, request.Role, request.IsTiny && keepTiny, m.LoadedAt, m.ExpiresAt);
            }),
            .. _voices.Loaded.Select(v => new LoadedModelLeaseInfo(v.Name, DisplayName(v.Name), "Voice", keepTiny, v.LoadedAt, v.ExpiresAt))
        ];
    }

    /// <inheritdoc />
    public Task<int> UnloadIdleModelsAsync(CancellationToken ct = default) => UnloadAsync(m => !m.IsPinnedWarm, ct);

    /// <inheritdoc />
    public Task UnloadAllModelsAsync(CancellationToken ct = default) => UnloadAsync(_ => true, ct);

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

    /// <summary>Leases a model on <paramref name="slot"/>'s device; one that cannot load on its GPU is leased on the CPU.</summary>
    public async Task<ModelLease<T>> LeaseAsync<T>(
        string modelPath,
        AiModelSlot slot,
        string role,
        Func<string, Device, T> loader,
        CancellationToken ct,
        bool cpuOnly = false)
        where T : class, IDisposable
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        IdrakPluginBootstrapper.EnsureRegistered(_logger);
        string fullPath = Path.GetFullPath(modelPath);
        bool isTiny = WeightBytes(fullPath) <= WarmPinMaxDiskBytes;
        DeviceChoice choice = cpuOnly ? DeviceChoice.Cpu() : _deviceResolver.ChooseFor(slot);
        Device device = _deviceResolver.ToDevice(choice);
        try
        {
            return await LeaseOnAsync(device).ConfigureAwait(false);
        }
        catch (Exception ex) when (device.IsGpu && ex is not OperationCanceledException and not OutOfMemoryException and not ObjectDisposedException)
        {
            _deviceResolver.ReportFailure(choice.DeviceId, ex.Message);
            _logger.LogWarning(ex, "Loading {Model} on {Device} failed; loading it on the CPU instead.", fullPath, device);
            return await LeaseOnAsync(Device.Cpu).ConfigureAwait(false);
        }

        Task<ModelLease<T>> LeaseOnAsync(Device on) =>
            AcquireAsync<T>($"{role}|{fullPath}|{on}|{ContextLength}".ToUpperInvariant(), new ModelRequest(fullPath, role, on, isTiny, () => loader(fullPath, on)), ct);
    }

    private async Task<ModelLease<T>> AcquireAsync<T>(string key, ModelRequest request, CancellationToken ct) where T : class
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
            }
            else if (ended.Exception is { } error)
            {
                _logger.LogDebug(error, "Loading {Model} failed after its caller cancelled.", request.Path);
            }
        }

        // The settings may have changed since the model was leased.
        void End(ModelHost<HostedModel>.Lease used)
        {
            used.KeepAlive = KeepAlive(_settingsService.Current, request.IsTiny);
            used.Dispose();
        }
    }

    // Idrak's host calls this once per key, on the thread of the first caller.
    private HostedModel Load(string key)
    {
        ModelRequest request = _requests[key];
        IDisposable model = request.Load();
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

    private PretrainedModel LoadText(string path, Device device, IProgress<double>? progress)
    {
        PretrainedOptions options = TextOptions(device, ContextLength) with
        {
            Progress = progress is null ? null : new Progress<PretrainedLoadProgress>(p => progress.Report(p.Fraction))
        };

        PretrainedModel model = PretrainedModel.Load(path, options);
        _logger.LogInformation(
            "Loaded {Model} on {Device}: weights {Weights}; placement {Placement}",
            System.IO.Path.GetFileName(path.TrimEnd('\\', '/')),
            device,
            model.Weights?.ToString() ?? "as named",
            model.Placement?.ToString() ?? "all layers on the device");
        return model;
    }

    private static ISpeechRecognizer LoadSpeech(string path, Device device)
    {
        return SpeechModels.Load(path, new SpeechModelOptions { Device = device, Cache = KeyValueFormat.Int8 });
    }

    private static PretrainedEncoderModel LoadEncoder(string path, Device device)
    {
        return PretrainedEncoderModel.Load(path, new PretrainedEncoderOptions { Device = device });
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
        bool all = !updated.EnableAiFeatures || updated.ModelTier != before.ModelTier || DeviceSignature(updated) != DeviceSignature(before);
        foreach (LoadedModel model in _host.Loaded)
        {
            bool isTiny = _requests[model.Name].IsTiny;
            if (all || KeepAlive(updated, isTiny) != KeepAlive(before, isTiny))
            {
                _host.Unload(model.Name);
            }
        }
    }

    private static string DeviceSignature(AppSettings s) =>
        $"{s.PreferredIdrakDevice}|{s.TextModelDevice}|{s.VisionModelDevice}|{s.SpeechModelDevice}|{s.EmbeddingModelDevice}";

    private static string DisplayName(string fullPath)
    {
        string trimmed = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string leaf = Path.GetFileName(trimmed);
        bool revision = leaf.Length is >= 7 and <= 40 && leaf.All(Uri.IsHexDigit);
        return revision && Directory.GetParent(trimmed) is { } parent ? parent.Name : leaf;
    }

    private static long WeightBytes(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                return new FileInfo(path).Length;
            }

            return Directory.Exists(path)
                ? Directory.EnumerateFiles(path, "*.safetensors", SearchOption.TopDirectoryOnly).Sum(f => new FileInfo(f).Length)
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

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
