using Idrak.Abstraction;
using Idrak.Audio;
using Idrak.Audio.Abstractions;
using Idrak.Models;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Thread-safe cache and lifecycle coordinator for loaded Idrak models (<see cref="PretrainedModel"/>,
/// <see cref="ISpeechRecognizer"/>, <see cref="PretrainedEncoderModel"/>). Automatically invalidates cached
/// models when <see cref="ISettingsService"/> changes device or models directory settings.
/// </summary>
public sealed class IdrakModelHost : IDisposable
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakDeviceResolver _deviceResolver;
    private readonly ILogger<IdrakModelHost> _logger;
    private readonly SemaphoreSlim _loadGate = new(1, 1);

    private readonly Dictionary<string, PretrainedModel> _textModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ISpeechRecognizer> _speechModels = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PretrainedEncoderModel> _encoderModels = new(StringComparer.OrdinalIgnoreCase);

    private string? _lastModelsDir;
    private IdrakComputeDevice _lastDevice;
    private bool _disposed;

    public IdrakModelHost(
        ISettingsService settingsService,
        IdrakDeviceResolver deviceResolver,
        ILogger<IdrakModelHost> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _deviceResolver = deviceResolver ?? throw new ArgumentNullException(nameof(deviceResolver));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _lastModelsDir = _settingsService.Current.IdrakModelsDirectory;
        _lastDevice = _settingsService.Current.PreferredIdrakDevice;
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>Loads or returns a cached <see cref="PretrainedModel"/> (text or vision-language) for <paramref name="modelPath"/>.</summary>
    public async Task<PretrainedModel> GetOrLoadPretrainedAsync(string modelPath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);

        IdrakPluginBootstrapper.EnsureRegistered(_logger);
        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Device device = _deviceResolver.ResolveCurrent();
            string key = $"{Path.GetFullPath(modelPath)}|{device}";
            if (_textModels.TryGetValue(key, out PretrainedModel? cached))
            {
                return cached;
            }

            PretrainedModel loaded = await Task.Run(() => LoadPretrainedWithFallback(modelPath, device), ct).ConfigureAwait(false);
            _textModels[key] = loaded;
            return loaded;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>Loads or returns a cached <see cref="ISpeechRecognizer"/> (Whisper) for <paramref name="modelPath"/>.</summary>
    public async Task<ISpeechRecognizer> GetOrLoadSpeechAsync(string modelPath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);

        IdrakPluginBootstrapper.EnsureRegistered(_logger);
        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Device device = _deviceResolver.ResolveCurrent();
            string key = $"{Path.GetFullPath(modelPath)}|{device}";
            if (_speechModels.TryGetValue(key, out ISpeechRecognizer? cached))
            {
                return cached;
            }

            ISpeechRecognizer loaded = await Task.Run(() => LoadSpeechWithFallback(modelPath, device), ct).ConfigureAwait(false);
            _speechModels[key] = loaded;
            return loaded;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    /// <summary>Loads or returns a cached <see cref="PretrainedEncoderModel"/> (BERT) for <paramref name="modelPath"/>.</summary>
    public async Task<PretrainedEncoderModel> GetOrLoadEncoderAsync(string modelPath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);

        IdrakPluginBootstrapper.EnsureRegistered(_logger);
        await _loadGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Device device = _deviceResolver.ResolveCurrent();
            string key = $"{Path.GetFullPath(modelPath)}|{device}";
            if (_encoderModels.TryGetValue(key, out PretrainedEncoderModel? cached))
            {
                return cached;
            }

            PretrainedEncoderModel loaded = await Task.Run(() =>
            {
                try
                {
                    return PretrainedEncoderModel.Load(modelPath, new PretrainedEncoderOptions { Device = device });
                }
                catch (Exception ex) when (device.IsGpu)
                {
                    _logger.LogWarning(ex, "Encoder load on {Device} failed; retrying on CPU.", device);
                    return PretrainedEncoderModel.Load(modelPath, new PretrainedEncoderOptions { Device = Device.Cpu });
                }
            }, ct).ConfigureAwait(false);

            _encoderModels[key] = loaded;
            return loaded;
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
        }
        finally
        {
            _loadGate.Release();
        }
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
        bool deviceChanged = _lastDevice != updated.PreferredIdrakDevice;
        bool disabled = !updated.EnableAiFeatures;

        _lastModelsDir = updated.IdrakModelsDirectory;
        _lastDevice = updated.PreferredIdrakDevice;

        if (dirChanged || deviceChanged || disabled)
        {
            InvalidateAll();
        }
    }

    private void DisposeCachedModels()
    {
        foreach (PretrainedModel m in _textModels.Values)
        {
            try
            {
                m.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error disposing cached PretrainedModel.");
            }
        }

        _textModels.Clear();

        foreach (ISpeechRecognizer s in _speechModels.Values)
        {
            try
            {
                s.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error disposing cached ISpeechRecognizer.");
            }
        }

        _speechModels.Clear();

        foreach (PretrainedEncoderModel e in _encoderModels.Values)
        {
            try
            {
                e.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Error disposing cached PretrainedEncoderModel.");
            }
        }

        _encoderModels.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        DisposeCachedModels();
        _loadGate.Dispose();
    }
}
