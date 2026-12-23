using System.Windows.Input;

namespace Maswadda.App.Services.Voice;

/// <summary>The voice hotkey ("Ctrl+Shift+Space" by default; Settings → Voice input changes it).</summary>
public sealed record VoiceHotkey(Key Key, ModifierKeys Modifiers)
{
    public const string DefaultText = "Ctrl+Shift+Space";

    public static VoiceHotkey Default { get; } = new(Key.Space, ModifierKeys.Control | ModifierKeys.Shift);

    /// <summary>"Ctrl+Shift+Space" style text.</summary>
    public string Display
    {
        get
        {
            var parts = new List<string>(4);
            if (Modifiers.HasFlag(ModifierKeys.Control))
            {
                parts.Add("Ctrl");
            }

            if (Modifiers.HasFlag(ModifierKeys.Alt))
            {
                parts.Add("Alt");
            }

            if (Modifiers.HasFlag(ModifierKeys.Shift))
            {
                parts.Add("Shift");
            }

            if (Modifiers.HasFlag(ModifierKeys.Windows))
            {
                parts.Add("Win");
            }

            parts.Add(Key switch
            {
                >= Key.D0 and <= Key.D9 => ((char)('0' + (Key - Key.D0))).ToString(),
                _ => Key.ToString()
            });
            return string.Join("+", parts);
        }
    }

    /// <summary>
    /// Reads "Ctrl+Shift+Space", "Alt+V", "F9"… A key without Ctrl or Alt must be a function key, so typing is never
    /// captured; null when the text is not a usable hotkey.
    /// </summary>
    public static VoiceHotkey? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        ModifierKeys modifiers = ModifierKeys.None;
        Key? key = null;
        foreach (string raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control":
                    modifiers |= ModifierKeys.Control;
                    break;
                case "alt":
                    modifiers |= ModifierKeys.Alt;
                    break;
                case "shift":
                    modifiers |= ModifierKeys.Shift;
                    break;
                case "win" or "windows":
                    modifiers |= ModifierKeys.Windows;
                    break;
                default:
                    if (key is not null)
                    {
                        return null; // two non-modifier keys
                    }

                    key = ParseKey(raw);
                    if (key is null)
                    {
                        return null;
                    }

                    break;
            }
        }

        if (key is not { } k)
        {
            return null;
        }

        bool functionKey = k is >= Key.F1 and <= Key.F24;
        bool hasChord = (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;
        return functionKey || hasChord ? new VoiceHotkey(k, modifiers) : null;
    }

    /// <summary>The parsed hotkey, or the default when <paramref name="text"/> is not usable.</summary>
    public static VoiceHotkey ParseOrDefault(string? text) => TryParse(text) ?? Default;

    /// <summary>True when <paramref name="key"/> with <paramref name="modifiers"/> is this hotkey.</summary>
    public bool Matches(Key key, ModifierKeys modifiers) => key == Key && modifiers == Modifiers;

    private static Key? ParseKey(string raw)
    {
        if (raw.All(char.IsDigit))
        {
            return raw.Length == 1 ? Key.D0 + (raw[0] - '0') : null;
        }

        return raw.ToLowerInvariant() switch
        {
            "space" or "spacebar" => Key.Space,
            "enter" or "return" => Key.Enter,
            "`" or "backtick" or "oem3" => Key.Oem3,
            _ => Enum.TryParse(raw, ignoreCase: true, out Key parsed) && parsed != Key.None ? parsed : null
        };
    }
}
