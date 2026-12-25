using System.Text.Json;

namespace Maswadda.Application.Launcher;

/// <summary>The types a new database starts with, and what a dropped folder or file most likely is.</summary>
public static class LauncherGuess
{
    public static readonly Guid DotNet = new("6f1c1b60-0001-4c1e-9a51-3d5b8f0a0001");
    public static readonly Guid Node = new("6f1c1b60-0002-4c1e-9a51-3d5b8f0a0002");
    public static readonly Guid Script = new("6f1c1b60-0003-4c1e-9a51-3d5b8f0a0003");
    public static readonly Guid Program = new("6f1c1b60-0004-4c1e-9a51-3d5b8f0a0004");
    public static readonly Guid WebAddress = new("6f1c1b60-0005-4c1e-9a51-3d5b8f0a0005");

    private const int MaxProjects = 200;

    private static readonly EnumerationOptions Search = new() { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };

    public static IReadOnlyList<LauncherAppType> DefaultTypes { get; } =
    [
        new(DotNet, ".NET", IsProject: true, "dotnet run", "sln", 0),
        new(Node, "Angular / Node", IsProject: true, "npm start", Order: 1),
        new(Script, "Script", IsProject: false, Order: 2),
        new(Program, "Program", IsProject: false, Order: 3),
        new(WebAddress, "Web address", IsProject: false, Order: 4)
    ];

    /// <summary>A new app for <paramref name="path"/>. The user sees the guess in the form and can change all of it.</summary>
    public static LauncherApp For(string path, IReadOnlyList<LauncherAppType> types)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(types);
        path = path.Trim();
        var app = new LauncherApp { Path = path };
        if (LauncherCommand.IsWebAddress(path))
        {
            return app with { Name = new Uri(path).Host, TypeId = Known(WebAddress) };
        }

        if (!Directory.Exists(path))
        {
            string ending = Path.GetExtension(path).ToUpperInvariant();
            return app with
            {
                Name = Path.GetFileNameWithoutExtension(path),
                TypeId = ending is ".BAT" or ".CMD" or ".PS1" ? Known(Script) : ending is ".EXE" or ".COM" ? Known(Program) : null
            };
        }

        app = app with { Name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) };
        try
        {
            if (File.Exists(Path.Combine(path, "package.json")))
            {
                return app with { TypeId = Known(Node), StartCommand = NodeCommand(Path.Combine(path, "package.json")) };
            }

            if (Directory.EnumerateFiles(path, "*.*proj").Any(IsDotNetProject))
            {
                return app with { TypeId = Known(DotNet) };
            }

            // `dotnet run` needs one project; beside a solution the projects are lower down.
            string? project = Directory.EnumerateFiles(path, "*.*proj", Search).Where(IsDotNetProject).Take(MaxProjects).FirstOrDefault(CanRun);
            if (project is not null)
            {
                return app with { TypeId = Known(DotNet), StartCommand = $"dotnet run --project \"{Path.GetRelativePath(path, project)}\"" };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It stays a folder without a type.
        }

        return app;

        Guid? Known(Guid id) => types.Any(t => t.Id == id) ? id : null;
    }

    private static bool IsDotNetProject(string file) => Path.GetExtension(file).ToUpperInvariant() is ".CSPROJ" or ".FSPROJ" or ".VBPROJ";

    private static bool CanRun(string project)
    {
        string text = File.ReadAllText(project);
        return text.Contains("Microsoft.NET.Sdk.Web", StringComparison.OrdinalIgnoreCase)
            || text.Contains("<OutputType>Exe", StringComparison.OrdinalIgnoreCase)
            || text.Contains("<OutputType>WinExe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Empty when the type's own command does it; <c>npm run dev</c> for tools such as Vite that have no "start".</summary>
    private static string NodeCommand(string packageFile)
    {
        try
        {
            using JsonDocument package = JsonDocument.Parse(File.ReadAllText(packageFile));
            return package.RootElement.TryGetProperty("scripts", out JsonElement scripts) && scripts.ValueKind == JsonValueKind.Object
                && !scripts.TryGetProperty("start", out _) && scripts.TryGetProperty("dev", out _) ? "npm run dev" : string.Empty;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return string.Empty;
        }
    }
}
