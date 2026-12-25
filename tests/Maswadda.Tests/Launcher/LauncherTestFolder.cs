using System.Globalization;
using Maswadda.Application.Launcher;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Launcher;
using Maswadda.LauncherHost;
using Microsoft.Data.Sqlite;

namespace Maswadda.Tests.Launcher;

/// <summary>A temporary data folder with real hosts in it. At the end every app that is still there is ended, also after a failed test.</summary>
public sealed class LauncherTestFolder : IAsyncDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaLauncher_").FullName;

    public LauncherTestFolder()
    {
        Options = new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "data") };
        Processes = new LauncherHostProcesses(Options);
        Work = Directory.CreateDirectory(Path.Combine(_root, "work مشروع")).FullName;
    }

    public MaswaddaStorageOptions Options { get; }

    public LauncherHostProcesses Processes { get; }

    /// <summary>The folder that apps run in; its name has a space and Arabic letters.</summary>
    public string Work { get; }

    /// <summary>Quoted, for a command line.</summary>
    public static string TestProgram { get; } = $"\"{Path.Combine(AppContext.BaseDirectory, "Maswadda.LauncherTestProgram.exe")}\"";

    public static string Cmd(string command) => $"\"{Path.Combine(Environment.SystemDirectory, "cmd.exe")}\" /d /s /c \"{command}\"";

    public string AddFile(string name, string content)
    {
        string path = Path.Combine(Work, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public HostState State(Guid run) => HostFiles.ReadState(Processes.RunFolder(run)) ?? throw new InvalidOperationException("The run has no state.");

    public static bool IsAlive(int id, long started)
    {
        using NativeProcess? found = NativeProcess.Find(id, started);
        return found is not null;
    }

    public async Task<LauncherRunState> WaitAsync(Guid run, Func<LauncherRunState, bool> until, int seconds = 20)
    {
        for (int i = 0; i < seconds * 20; i++)
        {
            LauncherRunState now = Processes.Read(run);
            if (until(now))
            {
                return now;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"The run is still {Processes.Read(run)}.");
    }

    /// <summary>Everything the run has written, once <paramref name="part"/> is in it.</summary>
    public async Task<string> OutputAsync(Guid run, string part)
    {
        using ILauncherOutput output = Processes.OpenOutput(run);
        List<string> lines = [];
        for (int i = 0; i < 400; i++)
        {
            lines.AddRange(output.ReadNew());
            if (lines.Exists(l => l.Contains(part, StringComparison.Ordinal)))
            {
                break;
            }

            await Task.Delay(50);
        }

        return string.Join('\n', lines);
    }

    public static async Task<int> ReadNumberAsync(string file)
    {
        for (int i = 0; i < 400; i++)
        {
            try
            {
                if (int.TryParse(await File.ReadAllTextAsync(file), NumberStyles.None, CultureInfo.InvariantCulture, out int number))
                {
                    return number;
                }
            }
            catch (IOException)
            {
                // Not written yet.
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"{file} was not written.");
    }

    public async ValueTask DisposeAsync()
    {
        string runs = Path.Combine(Options.DataDirectory, "Launcher", "Runs");
        if (Directory.Exists(runs))
        {
            foreach (string run in Directory.GetDirectories(runs))
            {
                await Processes.StopAsync(Guid.Parse(Path.GetFileName(run)));
                if (HostFiles.ReadState(run) is { } state)
                {
                    using NativeProcess? host = NativeProcess.Find(state.HostId, state.HostStarted);
                    host?.WaitForExit(5_000);
                }
            }
        }

        SqliteConnection.ClearAllPools();
        for (int i = 0; i < 40; i++)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100);
            }
        }
    }
}
