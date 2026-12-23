namespace Maswadda.Application.Models;

/// <summary>The language speech is transcribed in (voice input, dictation and voice commands).</summary>
/// <remarks>Persisted by name in the settings JSON.</remarks>
public enum VoiceLanguage
{
    /// <summary>Whisper detects the language of each phrase (Arabic and English both work).</summary>
    Auto = 0,
    Arabic = 1,
    English = 2
}

/// <summary>How the voice hotkey starts and stops listening.</summary>
public enum VoiceActivationMode
{
    /// <summary>Listen while the hotkey is held; releasing it finishes the phrase.</summary>
    PushToTalk = 0,

    /// <summary>Press once to start and again to stop (a command also stops after its first pause).</summary>
    Toggle = 1
}
