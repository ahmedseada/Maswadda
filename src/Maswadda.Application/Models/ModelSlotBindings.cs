namespace Maswadda.Application.Models;

/// <summary>
/// The model a user bound to a model slot (<see cref="AppSettings.AiSlotModels"/>), e.g. with the model arena's "Use this
/// model". Shared by everything that reads or writes a slot binding so the keys stay the same.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: (N model-arena) the slot keys match E1's AiModelSlot names (Chat, Coder, Speech; "Vision" is the VLM OCR
/// slot, which E1 may call LineOcr for CRNN). Once E1's AiModelSlot enum is merged, key by <c>slot.ToString()</c>.
/// </remarks>
public static class ModelSlotBindings
{
    public const string Chat = "Chat";
    public const string Coder = "Coder";
    public const string Speech = "Speech";
    public const string Vision = "Vision";

    /// <summary>Every bound slot and its model path.</summary>
    public static IReadOnlyDictionary<string, string> All(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return Parse(settings.AiSlotModels);
    }

    /// <summary>The model path bound to <paramref name="slot"/>, or null when the slot is automatic.</summary>
    public static string? TryGetPath(AppSettings settings, string slot) =>
        All(settings).TryGetValue(slot, out string? path) && !string.IsNullOrWhiteSpace(path) ? path : null;

    /// <summary><paramref name="settings"/> with <paramref name="slot"/> bound to <paramref name="modelPath"/> (null clears it).</summary>
    public static AppSettings With(AppSettings settings, string slot, string? modelPath)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(slot);
        var map = new Dictionary<string, string>(Parse(settings.AiSlotModels), StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            map.Remove(slot);
        }
        else
        {
            map[slot] = modelPath.Trim();
        }

        string joined = string.Join(';', map.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
        return settings with { AiSlotModels = joined.Length == 0 ? null : joined };
    }

    // "Slot=path;Slot=path". WAVE2-MERGE: (N model-arena) E1's AiSettingLists.Map/JoinMap read and write this same format.
    private static Dictionary<string, string> Parse(string? joined)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string pair in (joined ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = pair.IndexOf('=', StringComparison.Ordinal);
            if (eq > 0 && eq < pair.Length - 1)
            {
                map[pair[..eq].Trim()] = pair[(eq + 1)..].Trim();
            }
        }

        return map;
    }

    /// <summary>Whether <paramref name="modelPath"/> is the model bound to <paramref name="slot"/>.</summary>
    public static bool IsBound(AppSettings settings, string slot, string modelPath)
    {
        string? bound = TryGetPath(settings, slot);
        return bound is not null && SamePath(bound, modelPath);
    }

    public static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(a).TrimEnd('\\', '/'),
                Path.GetFullPath(b).TrimEnd('\\', '/'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
