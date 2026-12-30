using System.Text.Json;

namespace Maswadda.Infrastructure.Configuration;

/// <summary>
/// This program is an exported card or pad ("Export as App"): a small file beside its program files says so. It shows only
/// <paramref name="Target"/> and keeps its data in a folder of its own.
/// </summary>
/// <param name="Target">The card or pad, as a shortcut names it; null when the file cannot be read.</param>
/// <param name="DataDirectory">The folder "Data" beside the folder with the program files.</param>
/// <param name="AsAdministrator">It has a card that manages IIS, so its start asks Windows for an administrator.</param>
public sealed record ExportedApp(string? Target, string DataDirectory, bool AsAdministrator = false)
{
    public const string FileName = "exported-app.json";

    /// <summary>The folder of an exported app with its program files.</summary>
    public const string ProgramFolder = "Program";

    public const string DataFolder = "Data";

    /// <summary>Null in an ordinary Maswadda.</summary>
    public static ExportedApp? Current { get; } = Read(AppContext.BaseDirectory);

    /// <summary>What <see cref="FileName"/> holds: which card or pad, whether it asks for an administrator, and nothing about where it came from.</summary>
    public static string FileFor(string target, bool asAdministrator = false) => JsonSerializer.Serialize(new Content(target, asAdministrator));

    /// <summary>A file that is damaged still makes it an exported app: it must never open another Maswadda's data instead.</summary>
    public static ExportedApp? Read(string programFolder)
    {
        string file = Path.Combine(programFolder, FileName);
        if (!File.Exists(file))
        {
            return null;
        }

        Content? content = null;
        try
        {
            content = JsonSerializer.Deserialize<Content>(File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // The program says that it cannot open.
        }

        return new ExportedApp(content?.Target, Path.GetFullPath(Path.Combine(programFolder, "..", DataFolder)), content?.AsAdministrator == true);
    }

    private sealed record Content(string? Target, bool AsAdministrator = false);
}
