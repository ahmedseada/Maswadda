using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Deploy;

namespace Maswadda.App.AppWindows.Export;

/// <summary>A file of the program: where it is, and where it goes in the exported app's folder.</summary>
public sealed record ProgramFile(string Source, string Target, long Bytes);

/// <summary>
/// The files that the running Maswadda is made of, as Microsoft's own list beside it (<c>Maswadda.App.deps.json</c>) names them.
/// Nothing else in its folder is looked at. With .NET installed on this PC, an exported app can bring a copy of exactly the .NET
/// that runs now.
/// </summary>
/// <param name="Program">Without .NET when <see cref="NeedsDotNet"/>.</param>
/// <param name="DotNet">.NET's own files; empty when they cannot be copied or are in <paramref name="Program"/> already.</param>
/// <param name="NeedsDotNet">False when this Maswadda brings its own .NET, so that every copy of it is complete.</param>
/// <param name="Problem">Why nothing can be exported.</param>
/// <param name="DotNetProblem">Why no complete app can be exported.</param>
public sealed record ProgramFiles(IReadOnlyList<ProgramFile> Program, IReadOnlyList<ProgramFile> DotNet, bool NeedsDotNet, string? Problem = null, string? DotNetProblem = null)
{
    private const string App = "Maswadda.App";
    private const string Starter = "Maswadda.AppStarter.exe";

    public long ProgramBytes => Program.Sum(f => f.Bytes);

    public long CompleteBytes => ProgramBytes + DotNet.Sum(f => f.Bytes);

    /// <summary>The start program, which gets the app's name.</summary>
    public string StarterSource => Program.Single(f => f.Target == Starter).Source;

    /// <summary>What goes into the folder "Program".</summary>
    public IEnumerable<ProgramFile> FilesFor(bool complete) => Program.Where(f => f.Target != Starter).Concat(complete ? DotNet : []);

    public static ProgramFiles OfThisProgram() =>
        Read(AppContext.BaseDirectory, Path.GetDirectoryName(typeof(object).Assembly.Location) ?? string.Empty, Path.GetDirectoryName(typeof(Window).Assembly.Location) ?? string.Empty);

    /// <param name="folder">Of the program.</param>
    /// <param name="runtime">Of .NET itself, …\shared\Microsoft.NETCore.App\10.0.0; the program's own folder when it brings .NET.</param>
    /// <param name="desktop">Of its part for windows, …\shared\Microsoft.WindowsDesktop.App\10.0.0.</param>
    public static ProgramFiles Read(string folder, string runtime, string desktop)
    {
        try
        {
            List<string> names = [Starter, $"{App}.deps.json", $"{App}.runtimeconfig.json", .. Listed(Path.Combine(folder, $"{App}.deps.json")), .. Assets(folder), .. DeployHost(folder)];
            List<ProgramFile> program = [];
            foreach (string name in names.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var file = new FileInfo(Path.Combine(folder, name));
                if (!file.Exists)
                {
                    return Not($"This Maswadda cannot be copied: {Path.GetFileName(name)} is not beside it as a file of its own.");
                }

                program.Add(new ProgramFile(file.FullName, name, file.Length));
            }

            if (File.Exists(Path.Combine(folder, "hostfxr.dll")))
            {
                return new ProgramFiles(program, [], NeedsDotNet: false);
            }

            (IReadOnlyList<ProgramFile> dotnet, string? problem) = DotNetOf(runtime, desktop);
            return new ProgramFiles(program, dotnet, NeedsDotNet: true, DotNetProblem: problem);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return Not("The files of this Maswadda could not be read: " + ex.Message);
        }

        static ProgramFiles Not(string why) => new([], [], NeedsDotNet: true, why);
    }

    private static IEnumerable<string> Assets(string folder) =>
        Directory.EnumerateFiles(Path.Combine(folder, "Assets", "Mermaid")).Select(f => Path.GetRelativePath(folder, f));

    /// <summary>The administrator helper of the Deploy card, which has a folder of its own. It takes .NET from beside that folder.</summary>
    private static IEnumerable<string> DeployHost(string folder) =>
        Directory.EnumerateFiles(Path.Combine(folder, HelperFolder.Name), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f));

    /// <summary>The files the list names for Windows and this kind of processor.</summary>
    private static List<string> Listed(string list)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(list));
        string target = document.RootElement.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
        string here = "win-" + RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        List<string> files = [];
        foreach (JsonProperty library in document.RootElement.GetProperty("targets").GetProperty(target).EnumerateObject())
        {
            foreach (JsonProperty kind in library.Value.EnumerateObject())
            {
                switch (kind.Name)
                {
                    case "runtime" or "native":
                        files.AddRange(kind.Value.EnumerateObject().Select(f => Path.GetFileName(f.Name)).Where(n => n != "_._"));
                        break;
                    case "resources":
                        files.AddRange(kind.Value.EnumerateObject().Select(f => Path.Combine(f.Value.GetProperty("locale").GetString()!, Path.GetFileName(f.Name))));
                        break;
                    case "runtimeTargets":
                        files.AddRange(kind.Value.EnumerateObject().Where(f => f.Value.GetProperty("rid").GetString() is { } rid && (rid is "win" or "any" || rid == here))
                            .Select(f => f.Name.Replace('/', Path.DirectorySeparatorChar)).Where(n => Path.GetFileName(n) != "_._"));
                        break;
                }
            }
        }

        return files;
    }

    /// <summary>The installed .NET that runs now, in the layout it has there: its start program finds it by these folders.</summary>
    private static (IReadOnlyList<ProgramFile> Files, string? Problem) DotNetOf(string runtime, string desktop)
    {
        if (!Directory.Exists(runtime) || !Directory.Exists(desktop) || Path.GetFullPath(Path.Combine(runtime, "..", "..", "..")) is not { } root || !File.Exists(Path.Combine(root, "LICENSE.txt")))
        {
            return ([], "The .NET of this PC is not in its usual folder, so it cannot be copied.");
        }

        string hosts = Path.Combine(root, "host", "fxr");
        string? host = Directory.Exists(Path.Combine(hosts, Path.GetFileName(runtime))) ? Path.Combine(hosts, Path.GetFileName(runtime))
            : !Directory.Exists(hosts) ? null
            : Directory.EnumerateDirectories(hosts).Where(d => Version.TryParse(Path.GetFileName(d), out _)).MaxBy(d => Version.Parse(Path.GetFileName(d)));
        if (host is null || !File.Exists(Path.Combine(host, "hostfxr.dll")))
        {
            return ([], "The start files of this PC's .NET are missing, so it cannot be copied.");
        }

        IEnumerable<string> files = new[] { runtime, desktop, host }.SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            .Concat(new[] { "LICENSE.txt", "ThirdPartyNotices.txt" }.Select(n => Path.Combine(root, n)).Where(File.Exists));
        return ([.. files.Select(f => new ProgramFile(f, Path.Combine("dotnet", Path.GetRelativePath(root, f)), new FileInfo(f).Length))], null);
    }
}
