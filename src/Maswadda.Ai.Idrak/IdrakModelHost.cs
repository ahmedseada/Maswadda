using Idrak.Abstraction;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Idrak.Models;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Thread-safe cache, workload-routed loader, and smart lease/idle keep-alive coordinator (L1.13, L1.15)
/// for loaded Idrak models (<see cref="PretrainedModel"/>, <see cref="PretrainedSeq2SeqModel"/>,
/// <see cref="ISpeechRecognizer"/>, <see cref="PretrainedEncoderModel"/>).
/// Keeps tiny FIM/embedding models warm when configured while unloading heavy VLMs/Whisper weights after idle timeout.
/// </summary>
public sealed class IdrakModelHost : IModelLeaseManagerPort, IDisposable
{
    private sealed record CachedEntry<T>(
        string Key,
        string Name,
        string Role,
        bool IsPinnedWarm,
        T Model,
        DateTimeOffset LoadedAt) where T : class, IDisposable
    {
        public DateTimeOffset LastUsedAt { get; set; } = LoadedAt;
    }

    private readonly ISettingsService _settingsService;
    private readonly IdrakDeviceResolver _deviceResolver;
    private readonly ILogger<IdrakModelHost> _logger;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly Timer _idleSweeper;

    private readonly Dictionary<string, CachedEntry<PretrainedModel>> _textModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedEntry<PretrainedSeq2SeqModel>> _seq2SeqModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedEntry<ISpeechRecognizer>> _speechModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedEntry<PretrainedEncoderModel>> _encoderModels = new(StringComparer.OrdinalIgnoreCase);

    private string? _lastModelsDir;
    private IdrakComputeDevice _lastDevice;
    private IdrakComputeDevice _lastTextDevice;
    private IdrakComputeDevice _lastVisionDevice;
    private IdrakComputeDevice _lastSpeechDevice;
    private IdrakComputeDevice _lastEmbeddingDevice;
    private bool _disposed;

    public IdrakModelHost(
        ISettingsService settingsService,
        IdrakDeviceResolver deviceResolver,
        ILogger<IdrakModelHost> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _deviceResolver = deviceResolver ?? throw new ArgumentNullException(nameof(deviceResolver));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        AppSettings current = _settingsService.Current;
        _lastModelsDir = current.IdrakModelsDirectory;
        _lastDevice = current.PreferredIdrakDevice;
        _lastTextDevice = current.TextModelDevice;
        _lastVisionDevice = current.VisionModelDevice;
        _lastSpeechDevice = current.SpeechModelDevice;
        _lastEmbeddingDevice = current.EmbeddingModelDevice;
        _settingsService.SettingsChanged += OnSettingsChanged;

        _idleSweeper = new Timer(_ => _ = SweepIdleAsync(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }

    /// <summary>Raised whenever cached model leases are loaded or unloaded.</summary>
    public event Action? LoadedModelsChanged;

    /// <summary>Total number of currently cached models across all roles.</summary>
    public int LoadedCount
    {
        get
        {
            if (!_loadGate.Wait(TimeSpan.FromMilliseconds(200)))
            {
                return 0;
            }

            try
            {
                return _textModels.Count + _seq2SeqModels.Count + _speechModels.Count + _encoderModels.Count;
            }
            finally
            {
                _loadGate.Release();
            }
        }
    }

    /// <summary>Loads or returns a cached <see cref="PretrainedModel"/> (text or vision-language) for <paramref name="modelPath"/>.</summary>
    public Task<PretrainedModel> GetOrLoadPretrainedAsync(string modelPath, CancellationToken ct = default) =>
        GetOrLoadPretrainedAsync(modelPath, IdrakWorkloadKind.Text, isTinyOrFim: false, ct);

    /// <summary>Loads or returns a cached <see cref="PretrainedModel"/> routed to <paramref name="workload"/>.</summary>
    public Task<PretrainedModel> GetOrLoadPretrainedAsync(
        string modelPath,
        IdrakWorkloadKind workload,
        bool isTinyOrFim = false,
        CancellationToken ct = default)
    {
        string role = workload == IdrakWorkloadKind.Vision
            ? "VisionVlm"
            : isTinyOrFim ? "FimTiny" : "TextLlm";
        bool pinned = isTinyOrFim && _settingsService.Current.KeepTinyModelsWarm;

        return GetOrLoadCoreAsync(
            _textModels,
            modelPath,
            workload,
            role,
            pinned,
            LoadPretrainedWithFallback,
            ct);
    }

    /// <summary>Loads or returns a cached <see cref="PretrainedSeq2SeqModel"/> (T5/mT5) for <paramref name="modelPath"/>.</summary>
    public Task<PretrainedSeq2SeqModel> GetOrLoadSeq2SeqAsync(string modelPath, CancellationToken ct = default) =>
        GetOrLoadCoreAsync(
            _seq2SeqModels,
            modelPath,
            IdrakWorkloadKind.Text,
            "Seq2Seq",
            isPinnedWarm: _settingsService.Current.KeepTinyModelsWarm,
            (path, device) =>
            {
                try
                {
                    return PretrainedSeq2SeqModel.Load(path, new PretrainedEncoderOptions { Device = device });
                }
                catch (Exception ex) when (device.IsGpu)
                {
                    _logger.LogWarning(ex, "Seq2Seq load on {Device} failed; retrying on CPU.", device);
                    return PretrainedSeq2SeqModel.Load(path, new PretrainedEncoderOptions { Device = Device.Cpu });
                }
            },
            ct);

    /// <summary>Loads or returns a cached <see cref="ISpeechRecognizer"/> (Whisper) for <paramref name="modelPath"/>.</summary>
    public Task<ISpeechRecognizer> GetOrLoadSpeechAsync(string modelPath, CancellationToken ct = default) =>
        GetOrLoadCoreAsync(
            _speechModels,
            modelPath,
            IdrakWorkloadKind.Speech,
            "SpeechWhisper",
            isPinnedWarm: false,
            LoadSpeechWithFallback,
            ct);

    /// <summary>Loads or returns a cached <see cref="PretrainedEncoderModel"/> (BERT) for <paramref name="modelPath"/>.</summary>
    public Task<PretrainedEncoderModel> GetOrLoadEncoderAsync(string modelPath, CancellationToken ct = default) =>
        GetOrLoadCoreAsync(
            _encoderModels,
            modelPath,
            IdrakWorkloadKind.Embedding,
            "EmbeddingEncoder",
            isPinnedWarm: _settingsService.Current.KeepTinyModelsWarm,
            (path, device) =>
            {
                try
                {
                    return PretrainedEncoderModel.Load(path, new PretrainedEncoderOptions { Device = device });
                }
                catch (Exception ex) when (device.IsGpu)
                {
                    _logger.LogWarning(ex, "Encoder load on {Device} failed; retrying on CPU.", device);
                    return PretrainedEncoderModel.Load(path, new PretrainedEncoderOptions { Device = Device.Cpu });
                }
            },
            ct);

    /// <inheritdoc />
    public IReadOnlyList<LoadedModelLeaseInfo> GetLoadedModels()
    {
        if (!_loadGate.Wait(TimeSpan.FromSeconds(1)))
        {
            return [];
        }

        try
        {
            int idleMinutes = _settingsService.Current.HeavyModelIdleMinutes;
            var list = new List<LoadedModelLeaseInfo>();

            void Collect<T>(Dictionary<string, CachedEntry<T>> map) where T : class, IDisposable
            {
                foreach (CachedEntry<T> entry in map.Values)
                {
                    DateTimeOffset? expiresAt = entry.IsPinnedWarm || idleMinutes < 0
                        ? null
                        : entry.LastUsedAt.AddMinutes(idleMinutes);

                    list.Add(new LoadedModelLeaseInfo(
                        entry.Key,
                        entry.Name,
                        entry.Role,
                        entry.IsPinnedWarm,
                        entry.LoadedAt,
                        entry.LastUsedAt,
                        expiresAt));
                }
            }

            Collect(_textModels);
            Collect(_seq2SeqModels);
            Collect(_speechModels);
            Collect(_encoderModels);
            return list;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<int> UnloadIdleModelsAsync(CancellationToken ct = default)
    {
        if (_disposed)
        {
            return 0;
        }

        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            int unloaded = UnloadIdleCore(forceUnloadNonPinned: true);
            if (unloaded > 0)
            {
                LoadedModelsChanged?.Invoke();
            }

            return unloaded;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task UnloadAllModelsAsync(CancellationToken ct = default)
    {
        if (_disposed)
        {
            return;
        }

        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            DisposeCachedModels();
            LoadedModelsChanged?.Invoke();
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>Clears and disposes all cached models.</summary>
    public void InvalidateAll()
    {
        if (!_loadGate.Wait(TimeSpan.FromSeconds(2)))
        {
            return;
        }

        try
        {
            DisposeCachedModels();
            LoadedModelsChanged?.Invoke();
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private async Task<T> GetOrLoadCoreAsync<T>(
        Dictionary<string, CachedEntry<T>> map,
        string modelPath,
        IdrakWorkloadKind workload,
        string role,
        bool isPinnedWarm,
        Func<string, Device, T> loader,
        CancellationToken ct) where T : class, IDisposable
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);

        IdrakPluginBootstrapper.EnsureRegistered(_logger);
        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Device device = _deviceResolver.ResolveForWorkload(workload);
            string fullPath = Path.GetFullPath(modelPath);
            string key = $"{fullPath}|{device}";
            DateTimeOffset now = DateTimeOffset.UtcNow;

            if (map.TryGetValue(key, out CachedEntry<T>? cached))
            {
                cached.LastUsedAt = now;
                return cached.Model;
            }

            T loaded = await Task.Run(() => loader(modelPath, device), ct).ConfigureAwait(false);
            string displayName = Path.GetFileName(fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            map[key] = new CachedEntry<T>(key, displayName, role, isPinnedWarm, loaded, now);
            LoadedModelsChanged?.Invoke();
            return loaded;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private async Task SweepIdleAsync()
    {
        if (_disposed)
        {
            return;
        }

        if (!await _loadGate.WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            int unloaded = UnloadIdleCore(forceUnloadNonPinned: false);
            if (unloaded > 0)
            {
                LoadedModelsChanged?.Invoke();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Idle model sweep ignored exception.");
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private int UnloadIdleCore(bool forceUnloadNonPinned)
    {
        AppSettings settings = _settingsService.Current;
        if (!forceUnloadNonPinned && settings.HeavyModelIdleMinutes < 0)
        {
            return 0;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        TimeSpan timeout = TimeSpan.FromMinutes(Math.Max(0, settings.HeavyModelIdleMinutes));
        int count = 0;

        count += PruneMap(_textModels, now, timeout, settings.KeepTinyModelsWarm, forceUnloadNonPinned);
        count += PruneMap(_seq2SeqModels, now, timeout, settings.KeepTinyModelsWarm, forceUnloadNonPinned);
        count += PruneMap(_speechModels, now, timeout, settings.KeepTinyModelsWarm, forceUnloadNonPinned);
        count += PruneMap(_encoderModels, now, timeout, settings.KeepTinyModelsWarm, forceUnloadNonPinned);
        return count;
    }

    private int PruneMap<T>(
        Dictionary<string, CachedEntry<T>> map,
        DateTimeOffset now,
        TimeSpan timeout,
        bool keepTinyWarm,
        bool forceUnloadNonPinned) where T : class, IDisposable
    {
        if (map.Count == 0)
        {
            return 0;
        }

        var toRemove = new List<string>();
        foreach ((string key, CachedEntry<T> entry) in map)
        {
            if (keepTinyWarm && entry.IsPinnedWarm)
            {
                continue;
            }

            if (forceUnloadNonPinned || now - entry.LastUsedAt >= timeout)
            {
                toRemove.Add(key);
            }
        }

        foreach (string key in toRemove)
        {
            if (map.Remove(key, out CachedEntry<T>? removed))
            {
                try
                {
                    removed.Model.Dispose();
                    _logger.LogInformation("Unloaded idle Idrak model lease '{Name}' ({Role}).", removed.Name, removed.Role);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Error disposing unloaded model '{Name}'.", removed.Name);
                }
            }
        }

        return toRemove.Count;
    }

    private PretrainedModel LoadPretrainedWithFallback(string modelPath, Device device)
    {
        var options = new PretrainedOptions
        {
            Device = device,
            AutoWeights = true,
            MaxPositions = 4096
        };

        try
        {
            return PretrainedModel.Load(modelPath, options);
        }
        catch (Exception ex) when (device.IsGpu)
        {
            _logger.LogWarning(ex, "Loading model {ModelPath} on {Device} failed; retrying on CPU.", modelPath, device);
            return PretrainedModel.Load(modelPath, options with { Device = Device.Cpu });
        }
    }

    private ISpeechRecognizer LoadSpeechWithFallback(string modelPath, Device device)
    {
        var options = new SpeechModelOptions
        {
            Device = device
        };

        try
        {
            return SpeechModels.Load(modelPath, options);
        }
        catch (Exception ex) when (device.IsGpu)
        {
            _logger.LogWarning(ex, "Loading speech model {ModelPath} on {Device} failed; retrying on CPU.", modelPath, device);
            return SpeechModels.Load(modelPath, options with { Device = Device.Cpu });
        }
    }

    private void OnSettingsChanged(AppSettings updated)
    {
        bool dirChanged = !string.Equals(_lastModelsDir, updated.IdrakModelsDirectory, StringComparison.OrdinalIgnoreCase);
        bool deviceChanged = _lastDevice != updated.PreferredIdrakDevice
            || _lastTextDevice != updated.TextModelDevice
            || _lastVisionDevice != updated.VisionModelDevice
            || _lastSpeechDevice != updated.SpeechModelDevice
            || _lastEmbeddingDevice != updated.EmbeddingModelDevice;
        bool disabled = !updated.EnableAiFeatures;

        _lastModelsDir = updated.IdrakModelsDirectory;
        _lastDevice = updated.PreferredIdrakDevice;
        _lastTextDevice = updated.TextModelDevice;
        _lastVisionDevice = updated.VisionModelDevice;
        _lastSpeechDevice = updated.SpeechModelDevice;
        _lastEmbeddingDevice = updated.EmbeddingModelDevice;

        if (dirChanged || deviceChanged || disabled)
        {
            InvalidateAll();
        }
    }

    private void DisposeCachedModels()
    {
        DisposeMap(_textModels);
        DisposeMap(_seq2SeqModels);
        DisposeMap(_speechModels);
        DisposeMap(_encoderModels);
    }

    private void DisposeMap<T>(Dictionary<string, CachedEntry<T>> map) where T : class, IDisposable
    {
        foreach (CachedEntry<T> entry in map.Values)
        {
            try
            {
                entry.Model.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error disposing cached model '{Name}'.", entry.Name);
            }
        }

        map.Clear();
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
        DisposeCachedModels();
        _loadGate.Dispose();
    }
}
