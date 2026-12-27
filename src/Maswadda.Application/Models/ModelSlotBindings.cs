using Maswadda.Application.Ai;

namespace Maswadda.Application.Models;

/// <summary>
/// The model a user bound to a model slot (<see cref="AppSettings.AiSlotModels"/>), e.g. with the model arena's "Use this
/// model". Keys are <see cref="AiModelSlot"/> names, in the same "Slot=value;…" format as <see cref="AppSettings.AiSlotDevices"/>
/// (<see cref="AiSettingLists"/>); the locator uses a bound model while it is installed.
/// </summary>
public static class ModelSlotBindings
{
    public const string Chat = nameof(AiModelSlot.Chat);
    public const string Coder = nameof(AiModelSlot.Coder);
    public const string Speech = nameof(AiModelSlot.Speech);
    public const string CodeHelp = nameof(AiModelSlot.CodeHelp);
    public const string PadAgent = nameof(AiModelSlot.PadAgent);
    public const string LineOcr = nameof(AiModelSlot.LineOcr);

    /// <summary>Every bound slot and its model path.</summary>
    public static IReadOnlyDictionary<string, string> All(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return AiSettingLists.Map(settings.AiSlotModels);
    }

    /// <summary>The model path bound to <paramref name="slot"/>, or null when the slot is automatic.</summary>
    public static string? TryGetPath(AppSettings settings, string slot) =>
        All(settings).TryGetValue(slot, out string? path) && !string.IsNullOrWhiteSpace(path) ? path : null;

    /// <summary><paramref name="settings"/> with <paramref name="slot"/> bound to <paramref name="modelPath"/> (null clears it).</summary>
    public static AppSettings With(AppSettings settings, string slot, string? modelPath)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(slot);
        var map = new Dictionary<string, string>(AiSettingLists.Map(settings.AiSlotModels), StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            map.Remove(slot);
        }
        else
        {
            map[slot] = modelPath.Trim();
        }

        return settings with { AiSlotModels = AiSettingLists.JoinMap(map) };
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
