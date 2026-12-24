using Idrak.Abstraction.Serving;
using Idrak.Audio.Abstractions;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak.Voice;

/// <summary>
/// The loaded voices, kept between reads by Idrak's <see cref="ModelHost{TModel}"/>. Its keep-alive comes from the user's
/// settings: <see cref="AppSettings.HeavyModelIdleMinutes"/> (negative: never unload). A changed keep-alive, or AI turned off, unloads the idle voices.
/// </summary>
public sealed class IdrakVoiceHost : IDisposable
{
    private readonly ISettingsService _settings;
    private readonly ModelHost<ISpeechSynthesizer> _host;
    private TimeSpan? _keepAlive;

    public IdrakVoiceHost(ISettingsService settings, IReadOnlyList<ISpeechSynthesisFamily>? families = null)
    {
        var options = new SpeechSynthesisLoadOptions { Families = families ?? IdrakFamilies.Synthesis };
        _host = new(path => SpokenNumbers.Use(SpeechSynthesisModels.Load(path, options)), TimeSpan.Zero);
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _keepAlive = KeepAlive(settings.Current);
        _settings.SettingsChanged += OnSettingsChanged;
    }

    /// <summary>The voices loaded now.</summary>
    public IReadOnlyList<LoadedModel> Loaded => _host.Loaded;

    /// <summary>The voice at <paramref name="path"/>, loaded on the calling thread when it is not yet.</summary>
    public ModelHost<ISpeechSynthesizer>.Lease Acquire(string path) => _host.Acquire(path, KeepAlive(_settings.Current));

    /// <summary>Unloads the voice at <paramref name="path"/> when nothing uses it; returns whether it did.</summary>
    public bool Unload(string path) => _host.Unload(path);

    public void Dispose()
    {
        _settings.SettingsChanged -= OnSettingsChanged;
        _host.Dispose();
    }

    private static TimeSpan? KeepAlive(AppSettings settings) => IdrakModelHost.KeepAlive(settings);

    private void OnSettingsChanged(AppSettings updated)
    {
        TimeSpan? keepAlive = KeepAlive(updated);
        if (updated.EnableAiFeatures && keepAlive == _keepAlive)
        {
            return;
        }

        _keepAlive = keepAlive;
        foreach (LoadedModel voice in _host.Loaded)
        {
            _host.Unload(voice.Name);
        }
    }
}
