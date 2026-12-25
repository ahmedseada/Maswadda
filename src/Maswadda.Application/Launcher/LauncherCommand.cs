using System.Security.Cryptography;
using System.Text.Json;

namespace Maswadda.Application.Launcher;

/// <summary>What a start does: run <see cref="CommandLine"/> in <see cref="Folder"/>, or let Windows open <see cref="OpenTarget"/>.</summary>
/// <param name="CanReadOutput">False for a program with windows: its output says nothing.</param>
public sealed record LauncherCommand(string CommandLine, string Folder, string? OpenTarget = null, bool CanReadOutput = true)
{
    /// <summary>Makes cmd write UTF-8 and give back the exit code of the command, not its own.</summary>
    private const string Shell = "/d /s /c \"chcp 65001>nul & ";

    /// <summary>
    /// The command for texts whose {{names}} are filled in. Unlike EnvLauncher's <c>cmd /k</c>, every form ends with the
    /// app and returns its exit code, so a failed start does not look alive.
    /// </summary>
    /// <exception cref="LauncherException">It can't be started; the message says why.</exception>
    public static LauncherCommand Create(LauncherApp filled, LauncherAppType? type, IShortcutReader? shortcuts = null)
    {
        ArgumentNullException.ThrowIfNull(filled);
        string path = filled.Path.Trim();
        string arguments = filled.Arguments.Trim();
        string own = filled.StartCommand.Trim();
        if (path.Length == 0)
        {
            throw new LauncherException("It has no folder or file yet.");
        }

        if ((path + arguments + own).AsSpan().ContainsAny("\r\n\0") || path.Contains('"', StringComparison.Ordinal))
        {
            throw new LauncherException("Its path, arguments or command has a line break or a quotation mark that can't be there.");
        }

        if (IsWebAddress(path))
        {
            return new LauncherCommand(string.Empty, string.Empty, path);
        }

        if (Directory.Exists(path))
        {
            string command = own.Length > 0 ? own : type?.StartCommand.Trim() ?? string.Empty;
            return command.Length > 0
                ? InShell(command, arguments, path)
                : throw new LauncherException("Add a start command first.");
        }

        if (own.Length == 0 && shortcuts?.Read(path) is { } target && (File.Exists(target.Path) || Directory.Exists(target.Path)) && !IsShortcut(target.Path))
        {
            LauncherCommand command = Create(filled with { Path = target.Path, Arguments = $"{target.Arguments} {arguments}" }, type);
            return command.OpenTarget is null && Directory.Exists(target.Folder) ? command with { Folder = target.Folder } : command with { OpenTarget = command.OpenTarget is null ? null : path };
        }

        string folder = Path.GetDirectoryName(path) ?? string.Empty;
        if (own.Length > 0 && Directory.Exists(folder))
        {
            return InShell(own, arguments, folder);
        }

        if (!File.Exists(path))
        {
            throw new LauncherException($"Not found: {path}");
        }

        return Path.GetExtension(path).ToUpperInvariant() switch
        {
            ".BAT" or ".CMD" => InShell($"\"{path}\"", arguments, folder),
            ".PS1" => new LauncherCommand(
                Join($"\"{Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe")}\" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{path}\"", arguments), folder),
            ".EXE" or ".COM" => new LauncherCommand(Join($"\"{path}\"", arguments), folder, CanReadOutput: !HasWindows(path)),
            _ => new LauncherCommand(string.Empty, folder, path)
        };
    }

    /// <summary>
    /// A mark of everything that a start uses. Secrets count as their encrypted text, so the mark gives nothing away.
    /// </summary>
    public static string MarkOf(LauncherApp app, LauncherAppType? type)
    {
        ArgumentNullException.ThrowIfNull(app);
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            app.Path,
            app.Arguments,
            Command = app.StartCommand.Length > 0 ? app.StartCommand : type?.StartCommand,
            app.Port,
            Variables = app.Variables.Select(v => new { v.Name, v.Stored, v.IsSecret })
        })));
    }

    public static bool IsShortcut(string path) => Path.GetExtension(path).Equals(".lnk", StringComparison.OrdinalIgnoreCase);

    public static bool IsWebAddress(string path) =>
        Uri.TryCreate(path, UriKind.Absolute, out Uri? address) && (address.Scheme == Uri.UriSchemeHttp || address.Scheme == Uri.UriSchemeHttps);

    // The full path of cmd: a file named cmd.exe in the project folder must never run instead.
    private static LauncherCommand InShell(string command, string arguments, string folder) =>
        new($"\"{Path.Combine(Environment.SystemDirectory, "cmd.exe")}\" {Shell}{Join(command, arguments)}\"", folder);

    private static string Join(string command, string arguments) => arguments.Length == 0 ? command : $"{command} {arguments}";

    /// <summary>Reads the program's header: a program for the desktop has no output to wait for.</summary>
    public static bool HasWindows(string program)
    {
        const int WindowsProgram = 2;
        try
        {
            using var reader = new BinaryReader(new FileStream(program, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            reader.BaseStream.Position = 0x3C;
            reader.BaseStream.Position = reader.ReadInt32() + 0x5C;
            return reader.ReadInt16() == WindowsProgram;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
