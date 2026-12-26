using System.Text.Json;

namespace Maswadda.Infrastructure.Configuration;

/// <summary>
/// This program is an exported card or pad ("Export as App"): a small file beside its program files says so. It shows only
/// <paramref name="Target"/> and keeps its data in a folder of its own.
/// </summary>
/// <param name="Target">The card or pad, as a shortcut names it; null when the file cannot be read.</param>
/// <param name="DataDirectory">The folder "Data" beside the folder with the program files.</param>
public sealed record ExportedApp(string? Target, string DataDirectory)
{
    public const string FileName = "exported-app.json";

    /// <summary>The folder of an exported app with its program files.</summary>
    public const string ProgramFolder = "Program";

    public const string DataFolder = "Data";

    /// <summary>Null in an ordinary Maswadda.</summary>
    public static ExportedApp? Current { get; } = Read(AppContext.BaseDirectory);

    /// <summary>What <see cref="FileName"/> holds: which card or pad, and nothing about where it came from.</summary>
    public static string FileFor(string target) => JsonSerializer.Serialize(new Content(target));

    /// <summary>A file that is damaged still makes it an exported app: it must never open another Maswadda's data instead.</summary>
    public static ExportedApp? Read(string programFolder)
    {
        string file = Path.Combine(programFolder, FileName);
        if (!File.Exists(file))
        {
            return null;
        }

        string? target = null;
        try
        {
            target = JsonSerializer.Deserialize<Content>(File.ReadAllText(file))?.Target;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // The program says that it cannot open.
        }

        return new ExportedApp(target, Path.GetFullPath(Path.Combine(programFolder, "..", DataFolder)));
    }

    private sealed record Content(string? Target);
}
