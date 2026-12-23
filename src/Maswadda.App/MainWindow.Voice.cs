using System.Windows;
using System.Windows.Input;
using Maswadda.App.Behaviors;
using Maswadda.App.Controls;
using Maswadda.App.ViewModels;

namespace Maswadda.App;

/// <summary>
/// Voice input wiring of the main window: the voice hotkey (push-to-talk or toggle; it dictates into the focused text
/// field, or listens for a command when none is focused), Esc to cancel, the listening indicator, the toolbar's voice
/// command button, the palette's "Voice: …" commands, and the controller the mic buttons in text fields use.
/// </summary>
public partial class MainWindow
{
    private VoiceInputViewModel? _voice;

    private void InitializeVoiceInput(VoiceInputViewModel voice, VoiceSettingsViewModel voiceSettings)
    {
        _voice = voice;
        VoiceDictation.Controller = voice;
        VoiceSettingsPanel.SharedViewModel = voiceSettings;
        VoiceIndicator.DataContext = voice;
        VoiceCommandButton.DataContext = voice;

        AddHandler(PreviewKeyDownEvent, new KeyEventHandler(OnVoicePreviewKeyDown), handledEventsToo: true);
        AddHandler(PreviewKeyUpEvent, new KeyEventHandler(OnVoicePreviewKeyUp), handledEventsToo: true);
        Deactivated += OnVoiceWindowDeactivated;
        _viewModel.CommandEntryProviders.Add(VoiceCommandEntries);
        Closed += (_, _) =>
        {
            Deactivated -= OnVoiceWindowDeactivated;
            VoiceDictation.Controller = null;
            voice.Dispose();
            voiceSettings.Dispose();
        };
    }

    private void OnVoicePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_voice is not { } voice)
        {
            return;
        }

        try
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape)
            {
                if (voice.IsListening || voice.IsConfirming || voice.IsWorking)
                {
                    voice.CancelCommand.Execute(null);
                }

                return;
            }

            if (e.Handled || !voice.Hotkey.Matches(key, Keyboard.Modifiers))
            {
                return;
            }

            IDictationTarget? focused = VoiceDictation.TargetFor(Keyboard.FocusedElement);
            e.Handled = voice.OnHotkeyDown(focused, e.IsRepeat);
        }
        catch (Exception ex)
        {
            _viewModel.Notifications.ReportCrash("Voice hotkey", ex);
        }
    }

    private void OnVoicePreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_voice is not { } voice)
        {
            return;
        }

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool partOfHotkey = key == voice.Hotkey.Key
            || (key is Key.LeftCtrl or Key.RightCtrl && voice.Hotkey.Modifiers.HasFlag(ModifierKeys.Control))
            || (key is Key.LeftShift or Key.RightShift && voice.Hotkey.Modifiers.HasFlag(ModifierKeys.Shift))
            || (key is Key.LeftAlt or Key.RightAlt && voice.Hotkey.Modifiers.HasFlag(ModifierKeys.Alt))
            || (key is Key.LWin or Key.RWin && voice.Hotkey.Modifiers.HasFlag(ModifierKeys.Windows));
        if (partOfHotkey)
        {
            voice.OnHotkeyUp();
            if (key == voice.Hotkey.Key)
            {
                e.Handled = true;
            }
        }
    }

    private void OnVoiceWindowDeactivated(object? sender, EventArgs e) => _voice?.OnWindowDeactivated();

    private IEnumerable<QuickOpenEntry> VoiceCommandEntries()
    {
        if (_voice is not { } voice)
        {
            yield break;
        }

        yield return new QuickOpenEntry(
            QuickOpenKind.Command,
            VoiceCommandBadge,
            "Voice: Speak a Command",
            $"Say a command such as \"new note\" or \"ملاحظة جديدة\" (or hold {voice.HotkeyText} with no field focused)",
            voice.HotkeyText,
            () => voice.ToggleVoiceCommandCommand.Execute(null));
        yield return new QuickOpenEntry(
            QuickOpenKind.Command,
            VoiceCommandBadge,
            "Voice: Input Settings",
            "Language, hotkey, push-to-talk or toggle, microphone cleanup",
            null,
            () => _viewModel.Settings.OpenSettingsCommand.Execute(null));
    }

    /// <summary>Badge of the palette's own voice entries (voice commands do not match against them).</summary>
    internal const string VoiceCommandBadge = "MIC";
}
