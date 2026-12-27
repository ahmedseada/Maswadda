namespace Maswadda.Application.Models;

/// <summary>What a model is called by where it lies.</summary>
public static class ModelNames
{
    // What tools call the folder they write a model to: the folder above has the name.
    private static readonly HashSet<string> Nameless = new(StringComparer.OrdinalIgnoreCase) { "merged", "model", "final", "output" };

    /// <summary>The name of its folder or file, or the one of the folder above when that says nothing ("merged", a revision).</summary>
    public static string Of(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string trimmed = path.TrimEnd('/', '\\');
        string leaf = Path.GetFileName(trimmed);
        return (IsRevision(leaf) || Nameless.Contains(leaf)) && Path.GetFileName(Path.GetDirectoryName(trimmed)) is { Length: > 0 } above ? above : leaf;
    }

    /// <summary>Whether a folder is called by a revision of Hugging Face's cache.</summary>
    public static bool IsRevision(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return folder.Length is >= 7 and <= 40 && folder.All(Uri.IsHexDigit);
    }
}
