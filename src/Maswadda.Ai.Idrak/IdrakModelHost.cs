using System.Runtime;
using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Idrak.Models;
using Idrak.Vision.Plugins.Crnn;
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

/// <summary>How a decoder's weights are stored once loaded (see <see cref="IdrakModelHost.ChooseTextWeights"/>).</summary>
public enum TextWeights
{
    /// <summary>A GGUF's own packed blocks kept as they are (CPU).</summary>
    GgufPacked = 0,

    /// <summary>A GGUF re-packed to 4-bit weights so its layers fit the GPU (slower first load, fast generation).</summary>
    GgufInt4 = 1,

    /// <summary>Safetensors as bfloat16 (GPU).</summary>
    BFloat16 = 2,

    /// <summary>Safetensors as int8 (CPU).</summary>
    Int8 = 3
}

/// <summary>
/// The one loader and cache of every Idrak model Maswadda uses (L1.13, L1.15). Decoders load with int8 weights on the CPU
/// (bfloat16 on an opt-in GPU) and positions capped to the tier's context (2048 at Tiny), Whisper with an int8 KV cache.
/// Models held by a <see cref="ModelLease{T}"/> are never unloaded mid-call. Small models (Tiny-tier size) stay warm when
/// <see cref="AppSettings.KeepTinyModelsWarm"/> is on; larger ones unload after <see cref="AppSettings.HeavyModelIdleMinutes"/>.
/// Unloading disposes the model, returns Idrak's pooled CPU blocks (<see cref="ComputeResources.ReleaseCachedMemory"/>)
/// and compacts the heap, which is all the memory Idrak lets go.
/// </summary>
public sealed class IdrakModelHost : IModelLeaseManagerPort, IDisposable
{
    /// <summary>Weights at or under this size count as tiny and may be pinned warm.</summary>
    public const long WarmPinMaxDiskBytes = 2_000L << 20;

    private sealed class Entry(string key, string path, string name, string role, bool pinned, IDisposable model, DateTimeOffset loadedAt)
    {
        public string Key { get; } = key;
        public string Path { get; } = path;
        public string Name { get; } = name;
        public string Role { get; } = role;
        public bool IsPinnedWarm { get; } = pinned;
        public IDisposable Model { get; } = model;
        public DateTimeOffset LoadedAt { get; } = loadedAt;
        public DateTimeOffset LastUsedAt { get; set; } = loadedAt;
        public int ActiveLeases;
    }

    private readonly ISettingsService _settingsService;
    private readonly IdrakDeviceResolver _deviceResolver;
    private readonly ILogger<IdrakModelHost> _logger;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly Lock _mapLock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Timer _idleSweeper;
    private string _deviceSignature;
    private AiModelTier _tier;
    private bool _disposed;

    public IdrakModelHost(ISettingsService settingsService, IdrakDeviceResolver deviceResolver, ILogger<IdrakModelHost> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _deviceResolver = deviceResolver ?? throw new ArgumentNullException(nameof(deviceResolver));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _deviceSignature = DeviceSignature(_settingsService.Current);
        _tier = _settingsService.Current.ModelTier;
        _settingsService.SettingsChanged += OnSettingsChanged;
        _idleSweeper = new Timer(_ => SweepIdle(force: false), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    /// <summary>Raised whenever a model is loaded or unloaded.</summary>
    public event Action? LoadedModelsChanged;

    /// <summary>Raised with a model's full path after it is unloaded (drop generators that reference it).</summary>
    public event Action<string>? ModelUnloaded;

    /// <summary>The number of loaded models.</summary>
    public int LoadedCount
    {
        get
        {
            lock (_mapLock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Tokens a generation may use at the current tier.</summary>
    public int ContextLength => ModelTierPolicy.Limits(_settingsService.Current.ModelTier).ContextLength;

    /// <summary>The KV-cache format generators use: int8 (a quarter of float32's memory, Arabic quality unchanged in tests).</summary>
    public static KeyValueFormat CacheFormat => KeyValueFormat.Int8;

    /// <summary>The options a decoder is loaded with on <paramref name="device"/> at <paramref name="contextLength"/>.</summary>
    public static PretrainedOptions TextOptions(Device device, int contextLength, bool gguf)
    {
        ArgumentNullException.ThrowIfNull(device);
        return ChooseTextWeights(gguf, device.IsGpu) switch
        {
            TextWeights.GgufInt4 => new PretrainedOptions { Device = device, KeepPacked = true, Int4 = true, MaxPositions = contextLength, WeightPlacement = "auto" },
            TextWeights.GgufPacked => new PretrainedOptions { Device = device, KeepPacked = true, MaxPositions = contextLength, WeightPlacement = "auto" },
            TextWeights.BFloat16 => new PretrainedOptions { Device = device, BFloat16 = true, MaxPositions = contextLength, WeightPlacement = "auto" },
            _ => new PretrainedOptions { Device = device, Int8 = true, MaxPositions = contextLength }
        };
    }

    /// <summary>
    /// How a decoder's weights are stored when loaded. A GGUF on a GPU loads as int4, what Idrak's CLI picks in auto mode:
    /// the weight placement sizes each layer by its load format, and without a format it sizes them as float32, so a 7B
    /// model put 0 of 28 layers on an 8 GB GPU and generated at about 0.1 token/s. On the CPU the GGUF's own packed blocks
    /// are kept (no re-quantization); safetensors load as bfloat16 on a GPU and int8 on the CPU.
    /// </summary>
    public static TextWeights ChooseTextWeights(bool gguf, bool onGpu) => (gguf, onGpu) switch
    {
        (true, true) => TextWeights.GgufInt4,
        (true, false) => TextWeights.GgufPacked,
        (false, true) => TextWeights.BFloat16,
        _ => TextWeights.Int8
    };

    /// <summary>Leases the decoder at <paramref name="modelPath"/> for one call, on <paramref name="slot"/>'s device.</summary>
    public Task<ModelLease<PretrainedModel>> LeaseTextAsync(string modelPath, IProgress<double>? progress = null, CancellationToken ct = default, AiModelSlot slot = AiModelSlot.Chat) =>
        LeaseAsync(modelPath, slot, "Text", (path, device) => LoadText(path, device, progress), ct, decoder: true);

    /// <summary>Leases the Whisper (or CTC) recognizer at <paramref name="modelPath"/> for one call.</summary>
    public Task<ModelLease<ISpeechRecognizer>> LeaseSpeechAsync(string modelPath, CancellationToken ct = default) =>
        LeaseAsync(modelPath, AiModelSlot.Speech, "Speech", LoadSpeech, ct);

    /// <summary>Leases the sentence encoder at <paramref name="modelPath"/> for one call.</summary>
    public Task<ModelLease<PretrainedEncoderModel>> LeaseEncoderAsync(string modelPath, CancellationToken ct = default) =>
        LeaseAsync(modelPath, AiModelSlot.Embedding, "Embedding", LoadEncoder, ct);

    /// <summary>Leases the CRNN line reader at <paramref name="modelPath"/> for one call (on the CPU: it is 3 MB).</summary>
    public Task<ModelLease<CrnnRecognizer>> LeaseCrnnAsync(string modelPath, CancellationToken ct = default) =>
        LeaseAsync(modelPath, AiModelSlot.LineOcr, "LineOcr", (path, _) => CrnnRecognizer.Load(path, Device.Cpu), ct, cpuOnly: true);

    /// <summary>Loads (or returns the cached) decoder without a lease (tools and tests).</summary>
    public async Task<PretrainedModel> GetOrLoadPretrainedAsync(string modelPath, IdrakWorkloadKind workload = IdrakWorkloadKind.Text, bool isTinyOrFim = false, CancellationToken ct = default)
    {
        using ModelLease<PretrainedModel> lease = await LeaseTextAsync(modelPath, null, ct).ConfigureAwait(false);
        return lease.Model;
    }

    /// <summary>Loads (or returns the cached) recognizer without a lease (tools and tests).</summary>
    public async Task<ISpeechRecognizer> GetOrLoadSpeechAsync(string modelPath, CancellationToken ct = default)
    {
        using ModelLease<ISpeechRecognizer> lease = await LeaseSpeechAsync(modelPath, ct).ConfigureAwait(false);
        return lease.Model;
    }

    /// <summary>Loads (or returns the cached) encoder without a lease (tools and tests).</summary>
    public async Task<PretrainedEncoderModel> GetOrLoadEncoderAsync(string modelPath, CancellationToken ct = default)
    {
        using ModelLease<PretrainedEncoderModel> lease = await LeaseEncoderAsync(modelPath, ct).ConfigureAwait(false);
        return lease.Model;
    }

    /// <inheritdoc />
    public IReadOnlyList<LoadedModelLeaseInfo> GetLoadedModels()
    {
        AppSettings settings = _settingsService.Current;
        int idleMinutes = settings.HeavyModelIdleMinutes;
        lock (_mapLock)
        {
            return
            [
                .. _entries.Values.Select(e =>
                {
                    bool warm = e.IsPinnedWarm && settings.KeepTinyModelsWarm;
                    return new LoadedModelLeaseInfo(
                        e.Key,
                        e.Name,
                        e.Role,
                        warm,
                        e.LoadedAt,
                        e.LastUsedAt,
                        warm || idleMinutes < 0 ? null : e.LastUsedAt.AddMinutes(idleMinutes));
                })
            ];
        }
    }

    /// <inheritdoc />
    public Task<int> UnloadIdleModelsAsync(CancellationToken ct = default) => Task.FromResult(SweepIdle(force: true));

    /// <inheritdoc />
    public Task UnloadAllModelsAsync(CancellationToken ct = default)
    {
        UnloadWhere(_ => true);
        return Task.CompletedTask;
    }

    /// <summary>Unloads every model not in use.</summary>
    public void InvalidateAll() => UnloadWhere(_ => true);

    private async Task<ModelLease<T>> LeaseAsync<T>(
        string modelPath,
        AiModelSlot slot,
        string role,
        Func<string, Device, T> loader,
        CancellationToken ct,
        bool decoder = false,
        bool cpuOnly = false)
        where T : class, IDisposable
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        IdrakPluginBootstrapper.EnsureRegistered(_logger);
        string fullPath = Path.GetFullPath(modelPath);
        long weightBytes = WeightBytes(fullPath);
        long runtimeBytes = decoder ? (long)(weightBytes * 1.1) : (long)(weightBytes * 1.5);
        DeviceChoice choice = cpuOnly ? DeviceChoice.Cpu() : _deviceResolver.ChooseFor(slot, runtimeBytes);
        Device device = _deviceResolver.ToDevice(choice);
        string key = $"{role}|{fullPath}|{device}|{ContextLength}";

        if (TryLease(key, out ModelLease<T>? cached))
        {
            return cached!;
        }

        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (TryLease(key, out cached))
            {
                return cached!;
            }

            T loaded;
            try
            {
                loaded = await Task.Run(() => loader(fullPath, device), ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (device.IsGpu && ex is not OperationCanceledException and not OutOfMemoryException)
            {
                _deviceResolver.ReportFailure(choice.DeviceId, ex.Message);
                _logger.LogWarning(ex, "Loading {Model} on {Device} failed; loading it on the CPU instead.", fullPath, device);
                device = Device.Cpu;
                key = $"{role}|{fullPath}|{device}|{ContextLength}";
                loaded = await Task.Run(() => loader(fullPath, Device.Cpu), ct).ConfigureAwait(false);
            }

            bool pinned = weightBytes <= WarmPinMaxDiskBytes;
            var entry = new Entry(key, fullPath, DisplayName(fullPath), role, pinned, loaded, DateTimeOffset.UtcNow);
            lock (_mapLock)
            {
                _entries[key] = entry;
            }

            _logger.LogInformation("Loaded {Role} model {Name} on {Device}.", role, entry.Name, device);
            LoadedModelsChanged?.Invoke();
            TryLease(key, out cached);
            return cached!;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private bool TryLease<T>(string key, out ModelLease<T>? lease) where T : class
    {
        lock (_mapLock)
        {
            if (_entries.TryGetValue(key, out Entry? entry) && entry.Model is T model)
            {
                entry.ActiveLeases++;
                entry.LastUsedAt = DateTimeOffset.UtcNow;
                lease = new ModelLease<T>(model, entry.Name, () =>
                {
                    lock (_mapLock)
                    {
                        entry.ActiveLeases--;
                        entry.LastUsedAt = DateTimeOffset.UtcNow;
                    }
                });
                return true;
            }
        }

        lease = null;
        return false;
    }

    private PretrainedModel LoadText(string path, Device device, IProgress<double>? progress)
    {
        bool gguf = path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase);
        PretrainedOptions options = TextOptions(device, ContextLength, gguf) with
        {
            Progress = progress is null ? null : new Progress<PretrainedLoadProgress>(p => progress.Report(p.Fraction))
        };

        PretrainedModel model = PretrainedModel.Load(path, options);
        _logger.LogInformation(
            "Loaded {Model} on {Device} as {Weights}: {Placement}",
            System.IO.Path.GetFileName(path.TrimEnd('\\', '/')),
            device,
            ChooseTextWeights(gguf, device.IsGpu),
            model.Placement?.ToString() ?? "all layers on the CPU");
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

    private int SweepIdle(bool force)
    {
        if (_disposed)
        {
            return 0;
        }

        AppSettings settings = _settingsService.Current;
        if (!force && settings.HeavyModelIdleMinutes < 0)
        {
            return 0;
        }

        TimeSpan timeout = TimeSpan.FromMinutes(Math.Max(0, settings.HeavyModelIdleMinutes));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return UnloadWhere(e =>
            !(settings.KeepTinyModelsWarm && e.IsPinnedWarm)
            && (force || now - e.LastUsedAt >= timeout));
    }

    private int UnloadWhere(Func<Entry, bool> predicate)
    {
        List<Entry> removed;
        lock (_mapLock)
        {
            removed = [.. _entries.Values.Where(e => e.ActiveLeases == 0 && predicate(e))];
            foreach (Entry entry in removed)
            {
                _entries.Remove(entry.Key);
            }
        }

        if (removed.Count == 0)
        {
            return 0;
        }

        foreach (Entry entry in removed)
        {
            try
            {
                entry.Model.Dispose();
                _logger.LogInformation("Unloaded {Role} model {Name}.", entry.Role, entry.Name);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(ex, "Error disposing model {Name}.", entry.Name);
            }

            ModelUnloaded?.Invoke(entry.Path);
        }

        ReleaseMemory();
        LoadedModelsChanged?.Invoke();
        return removed.Count;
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

    private void OnSettingsChanged(AppSettings updated)
    {
        string signature = DeviceSignature(updated);
        bool changed = signature != _deviceSignature || updated.ModelTier != _tier || !updated.EnableAiFeatures;
        _deviceSignature = signature;
        _tier = updated.ModelTier;
        if (changed)
        {
            UnloadWhere(_ => true);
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
        _idleSweeper.Dispose();
        _settingsService.SettingsChanged -= OnSettingsChanged;
        List<Entry> all;
        lock (_mapLock)
        {
            all = [.. _entries.Values];
            _entries.Clear();
        }

        foreach (Entry entry in all)
        {
            try
            {
                entry.Model.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(ex, "Error disposing model {Name}.", entry.Name);
            }
        }

        _loadGate.Dispose();
    }
}
