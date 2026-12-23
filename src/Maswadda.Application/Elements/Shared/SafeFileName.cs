namespace Maswadda.Application.Elements.Shared;

/// <summary>File names for element exports ("Save PNG", "Export .vcf").</summary>
public static class SafeFileName
{
    private const int MaxBaseLength = 80;

    /// <summary>
    /// Replaces characters Windows forbids with '_', trims to 80 characters and appends <paramref name="extension"/>
    /// (with or without the dot). Uses <paramref name="fallback"/> when <paramref name="baseName"/> is blank.
    /// </summary>
    public static string Create(string? baseName, string fallback, string extension)
    {
        string name = string.IsNullOrWhiteSpace(baseName) ? fallback : baseName.Trim();
        char[] invalid = Path.GetInvalidFileNameChars();
        string safe = new string(name.Select(ch => Array.IndexOf(invalid, ch) >= 0 ? '_' : ch).ToArray()).Trim().TrimEnd('.');
        if (safe.Length == 0)
        {
            safe = fallback;
        }

        if (safe.Length > MaxBaseLength)
        {
            safe = safe[..MaxBaseLength];
        }

        string ext = extension.StartsWith('.') ? extension : "." + extension;
        return safe + ext;
    }
}
