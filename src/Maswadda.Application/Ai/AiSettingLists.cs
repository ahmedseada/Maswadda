namespace Maswadda.Application.Ai;

/// <summary>
/// Reads and writes the AI settings stored as strings so <see cref="Models.AppSettings"/> keeps value equality:
/// <see cref="Models.AppSettings.LinkedModelFolders"/> ("a|b") and <see cref="Models.AppSettings.AiSlotDevices"/> ("Chat=cpu;Speech=cuda:0").
/// </summary>
public static class AiSettingLists
{
    /// <summary>The paths in a '|'-joined list.</summary>
    public static IReadOnlyList<string> Paths(string? joined) =>
        string.IsNullOrWhiteSpace(joined) ? [] : [.. joined.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>The '|'-joined form of <paramref name="paths"/> (null when empty).</summary>
    public static string? JoinPaths(IEnumerable<string> paths)
    {
        string joined = string.Join('|', paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));
        return joined.Length == 0 ? null : joined;
    }

    /// <summary>The slot → device map in "Slot=device;Slot=device".</summary>
    public static IReadOnlyDictionary<string, string> Map(string? joined)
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

    /// <summary>The "Slot=device;…" form of <paramref name="map"/> (null when empty).</summary>
    public static string? JoinMap(IReadOnlyDictionary<string, string> map)
    {
        ArgumentNullException.ThrowIfNull(map);
        string joined = string.Join(';', map.Where(kv => !string.IsNullOrWhiteSpace(kv.Value)).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
        return joined.Length == 0 ? null : joined;
    }
}
