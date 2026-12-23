using System.Windows.Input;
using Maswadda.App.Services.Voice;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>
/// Settings → Voice input: language, push-to-talk or toggle, hotkey, live cleanup, voice commands, spoken confirmations,
/// and a readiness line (microphone, Whisper model). Changes apply at once.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: B2 owns the Settings page. Replace this panel with these descriptors in SettingsCatalog (category
/// "Audio &amp; voice", or AiModels section "Voice"), keeping the readiness line and "Try it" box as a custom row:
///   ChoiceSettingDescriptor(nameof(AppSettings.VoiceLanguage), …, "Speech language", "Auto detects Arabic or English per phrase.",
///       EnumOptions&lt;VoiceLanguage&gt;(Auto "Auto (Arabic or English)", Arabic "العربية", English "English"), s => s.VoiceLanguage, EnumSetter(...))
///   ChoiceSettingDescriptor(nameof(AppSettings.VoiceActivationMode), …, "Hotkey mode", "Push-to-talk: hold the hotkey while speaking. Toggle: press to start and again to stop.", ...)
///   TextSettingDescriptor(nameof(AppSettings.VoiceHotkey), …, "Voice hotkey", "Dictates into the focused field, or listens for a command when no field is focused.",
///       validate with VoiceHotkey.TryParse) { Placeholder = "Ctrl+Shift+Space" }
///   ToggleSettingDescriptor(nameof(AppSettings.CleanMicrophoneWhileRecording), …, "Clean microphone audio", "Hum cut, noise suppression and level control while recording voice notes and listening.")
///   ToggleSettingDescriptor(nameof(AppSettings.EnableVoiceCommands), …, "Voice commands", "With no text field focused, the hotkey listens for a command (\"new note\", \"ملاحظة جديدة\").")
///   ToggleSettingDescriptor(nameof(AppSettings.VoiceSpokenConfirmations), …, "Spoken confirmations", "Answer \"Run this?\" with yes / نعم or no / لا.")
///   existing: LiveDictationSilenceSeconds ("Pause that ends a phrase"), LiveDictationStepSeconds ("Live preview interval").
///   All with Keywords ["voice", "speech", "microphone", "dictation", "whisper"] and EnabledWhen = AiOn.
/// </remarks>
public sealed class VoiceSettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISettingsService _settings;
    private readonly IVoiceInputService _voice;
    private readonly IUiDeliveryBus _bus;
    private readonly ILogger<VoiceSettingsViewModel> _logger;
    private string _hotkeyText = VoiceHotkey.DefaultText;
    private string _hotkeyError = string.Empty;
    private string _readinessText = string.Empty;
    private bool _isReady;

    public VoiceSettingsViewModel(ISettingsService settings, IVoiceInputService voice, IUiDeliveryBus bus, ILogger<VoiceSettingsViewModel> logger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _voice = voice ?? throw new ArgumentNullException(nameof(voice));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _hotkeyText = VoiceHotkey.ParseOrDefault(settings.Current.VoiceHotkey).Display;
        CheckReadinessCommand = new RelayCommand(RefreshReadiness);
        ApplyHotkeyCommand = new AsyncRelayCommand(ApplyHotkeyAsync);
        _settings.SettingsChanged += OnSettingsChanged;
        RefreshReadiness();
    }

    public IReadOnlyList<VoiceLanguage> Languages { get; } = Enum.GetValues<VoiceLanguage>();

    public IReadOnlyList<VoiceActivationMode> ActivationModes { get; } = Enum.GetValues<VoiceActivationMode>();

    public ICommand CheckReadinessCommand { get; }

    public ICommand ApplyHotkeyCommand { get; }

    public VoiceLanguage Language
    {
        get => _settings.Current.VoiceLanguage;
        set => Save(s => s with { VoiceLanguage = value });
    }

    public VoiceActivationMode ActivationMode
    {
        get => _settings.Current.VoiceActivationMode;
        set => Save(s => s with { VoiceActivationMode = value });
    }

    public bool CleanMicrophone
    {
        get => _settings.Current.CleanMicrophoneWhileRecording;
        set => Save(s => s with { CleanMicrophoneWhileRecording = value });
    }

    public bool EnableVoiceCommands
    {
        get => _settings.Current.EnableVoiceCommands;
        set => Save(s => s with { EnableVoiceCommands = value });
    }

    public bool SpokenConfirmations
    {
        get => _settings.Current.VoiceSpokenConfirmations;
        set => Save(s => s with { VoiceSpokenConfirmations = value });
    }

    /// <summary>The hotkey being typed; applied on Enter or when the box loses focus.</summary>
    public string HotkeyText
    {
        get => _hotkeyText;
        set => SetProperty(ref _hotkeyText, value);
    }

    public string HotkeyError
    {
        get => _hotkeyError;
        private set => SetProperty(ref _hotkeyError, value);
    }

    /// <summary>Whether voice input can run now, and why not (microphone, AI switch, Whisper model).</summary>
    public string ReadinessText
    {
        get => _readinessText;
        private set => SetProperty(ref _readinessText, value);
    }

    public bool IsReady
    {
        get => _isReady;
        private set => SetProperty(ref _isReady, value);
    }

    public void Dispose() => _settings.SettingsChanged -= OnSettingsChanged;

    private async Task ApplyHotkeyAsync()
    {
        if (VoiceHotkey.TryParse(HotkeyText) is not { } hotkey)
        {
            HotkeyError = "Use a chord with Ctrl or Alt (for example Ctrl+Shift+Space or Alt+V), or a function key (F9).";
            return;
        }

        HotkeyError = string.Empty;
        HotkeyText = hotkey.Display;
        if (!string.Equals(_settings.Current.VoiceHotkey, hotkey.Display, StringComparison.Ordinal))
        {
            await _settings.SaveAsync(_settings.Current with { VoiceHotkey = hotkey.Display });
        }
    }

    private void Save(Func<AppSettings, AppSettings> change)
    {
        AppSettings updated = change(_settings.Current);
        if (updated == _settings.Current)
        {
            return;
        }

        _ = SaveAsync(updated);
    }

    private async Task SaveAsync(AppSettings updated)
    {
        try
        {
            await _settings.SaveAsync(updated);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save voice settings.");
        }
    }

    private void RefreshReadiness()
    {
        VoiceReadiness readiness = _voice.CheckReadiness();
        IsReady = readiness.CanRun;
        ReadinessText = readiness.CanRun ? $"Ready. {readiness.Message}" : $"Can't run: {readiness.Describe()}";
    }

    private void OnSettingsChanged(AppSettings settings) => _ = _bus.RunOnUiAsync(() =>
    {
        OnPropertyChanged(nameof(Language));
        OnPropertyChanged(nameof(ActivationMode));
        OnPropertyChanged(nameof(CleanMicrophone));
        OnPropertyChanged(nameof(EnableVoiceCommands));
        OnPropertyChanged(nameof(SpokenConfirmations));
        RefreshReadiness();
    });
}
