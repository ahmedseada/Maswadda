using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using Maswadda.Application.Launcher;
using Maswadda.Infrastructure.Configuration;
using Maswadda.LauncherHost;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Infrastructure.Launcher;

/// <summary>
/// Runs every app in its own small host program (<c>Maswadda.LauncherHost</c>), which goes on without Maswadda. The host
/// runs from a copy in the data folder: from Maswadda's own folder it would keep its files from being built again.
/// </summary>
public sealed class LauncherHostProcesses(MaswaddaStorageOptions options, ILogger<LauncherHostProcesses>? logger = null) : ILauncherProcessPort
{
    private const string HostName = "Maswadda.LauncherHost";
    private const int AccessDenied = 5;

    private static readonly string[] HostFileNames = [$"{HostName}.exe", $"{HostName}.dll", $"{HostName}.runtimeconfig.json", $"{HostName}.deps.json"];
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(15);

    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;
    private readonly Lock _installing = new();
    private string? _host;

    private string Root => Path.Combine(options.DataDirectory, "Launcher");

    public async Task<LauncherStartResult> StartAsync(LauncherStart start, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        string runFolder = RunFolder(start.RunId);
        string locks = Path.Combine(Root, "Locks");
        Directory.CreateDirectory(runFolder);
        Directory.CreateDirectory(locks);
        var plan = new HostPlan
        {
            CommandLine = start.CommandLine,
            Folder = start.Folder,
            Environment = start.Variables,
            LockFile = Path.Combine(locks, $"{start.AppId:N}.lock"),
            Port = start.Port,
            ReadyTimeoutMs = (int)start.ReadyTimeout.TotalMilliseconds
        };

        using NativeProcess host = await Task.Run(() => StartHost(runFolder), ct).ConfigureAwait(false);
        try
        {
            HostReply reply = await HostPipe.AskAsync(runFolder, new HostRequest(plan), StartTimeout, ct).ConfigureAwait(false);
            return new LauncherStartResult(reply.Ok, reply.AlreadyRuns, reply.Problem);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException or TimeoutException)
        {
            // Without an answer nobody knows whether the app started, so end the host; its job ends the app with it.
            _logger.LogWarning(ex, "The host of run {RunId} did not answer.", start.RunId);
            _ = host.Kill();
            return new LauncherStartResult(false, Problem: "Its host program did not answer.");
        }
    }

    public LauncherRunState Read(Guid runId)
    {
        string runFolder = RunFolder(runId);
        HostState? state = HostFiles.ReadState(runFolder);
        if (state is null)
        {
            return new LauncherRunState(LauncherState.Stopped, LauncherOutcome.Unknown);
        }

        if (!state.HasEnded)
        {
            using NativeProcess? host = NativeProcess.Find(state.HostId, state.HostStarted);
            if (host is null)
            {
                // It may have written its last state between the two looks.
                state = HostFiles.ReadState(runFolder) ?? state;
                if (!state.HasEnded)
                {
                    return new LauncherRunState(LauncherState.Stopped, LauncherOutcome.Unknown, state.StartedAt, LastSign(runFolder));
                }
            }
        }

        LauncherOutcome outcome = state.Status switch
        {
            HostStatus.Exited => state.ExitCode == 0 ? LauncherOutcome.Ended : LauncherOutcome.Crashed,
            HostStatus.Stopped => LauncherOutcome.Stopped,
            HostStatus.Failed => LauncherOutcome.NotStarted,
            _ => LauncherOutcome.None
        };
        LauncherState now = state.Status switch
        {
            HostStatus.Starting => LauncherState.Starting,
            HostStatus.Ready => LauncherState.Ready,
            HostStatus.Running => LauncherState.Running,
            _ => outcome == LauncherOutcome.Crashed ? LauncherState.Crashed : LauncherState.Stopped
        };
        return new LauncherRunState(now, outcome, state.StartedAt, state.EndedAt, state.ExitCode, state.PortWasTaken)
        {
            ProcessIds = state.HasEnded ? [] : state.ProcessIds
        };
    }

    public async Task StopAsync(Guid runId, CancellationToken ct = default)
    {
        string runFolder = RunFolder(runId);
        if (HostFiles.ReadState(runFolder) is not { HasEnded: false } state)
        {
            return;
        }

        // Known by id and start time: a later process that got the same id is never touched.
        using NativeProcess? host = NativeProcess.Find(state.HostId, state.HostStarted);
        if (host is null)
        {
            return;
        }

        bool asked = false;
        try
        {
            asked = (await HostPipe.AskAsync(runFolder, new HostRequest(Stop: true), StopTimeout, ct).ConfigureAwait(false)).Ok;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            _logger.LogWarning(ex, "The host of run {RunId} did not take the request to stop.", runId);
        }

        if (asked && await Task.Run(() => host.WaitForExit((int)EndTimeout.TotalMilliseconds), ct).ConfigureAwait(false))
        {
            return;
        }

        // Windows ends the app and everything in its job when the host is gone.
        using NativeProcess? app = NativeProcess.Find(state.AppId, state.AppStarted);
        if (!host.Kill() && !await Task.Run(() => host.WaitForExit((int)StopTimeout.TotalMilliseconds), ct).ConfigureAwait(false))
        {
            // Windows also refuses for a program that is just ending; this one is still there.
            throw new LauncherException("It could not be stopped. If it was started by a Maswadda with administrator rights, stop it there.");
        }

        await Task.Run(() => host.WaitForExit((int)EndTimeout.TotalMilliseconds) && app?.WaitForExit((int)EndTimeout.TotalMilliseconds) != false, ct).ConfigureAwait(false);
        if (HostFiles.ReadState(runFolder) is not { HasEnded: true })
        {
            HostFiles.WriteState(runFolder, state with { Status = HostStatus.Stopped, EndedAt = DateTimeOffset.UtcNow });
        }
    }

    public ILauncherOutput OpenOutput(Guid runId) => new LauncherOutput(RunFolder(runId));

    public void DeleteFiles(Guid runId)
    {
        try
        {
            Directory.Delete(RunFolder(runId), recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not there any more, or its output is just being read: the next start tries again.
        }
    }

    public void OpenProgram(string program, string argument, string folder)
    {
        try
        {
            var start = new ProcessStartInfo(program) { WorkingDirectory = folder, UseShellExecute = true };
            start.ArgumentList.Add(argument);
            using Process? process = Process.Start(start);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            throw new LauncherException($"{Path.GetFileName(program)} could not be opened: {ex.Message}", ex);
        }
    }

    internal string RunFolder(Guid runId) => Path.Combine(Root, "Runs", runId.ToString("N"));

    /// <summary>
    /// Starts the host so that it outlives this process. Maswadda can itself be in a job, for example when a terminal or an
    /// IDE started it, and Windows would end the host with that job. So the host leaves the job, or, where the job forbids
    /// it, starts as a child of Explorer.
    /// </summary>
    private NativeProcess StartHost(string runFolder)
    {
        string program = InstallHost();
        var start = new NativeStart($"\"{program}\" \"{runFolder}\"", Path.GetDirectoryName(program)!);
        if (!NativeProcess.IsInJob())
        {
            return NativeProcess.Start(start);
        }

        try
        {
            return NativeProcess.Start(start with { LeaveJob = true });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == AccessDenied)
        {
            _logger.LogInformation("The job of Maswadda lets no program leave; the host starts through Explorer.");
        }

        if (NativeProcess.ShellId() is > 0 and int shell)
        {
            try
            {
                return NativeProcess.Start(start with { ParentId = shell });
            }
            catch (Win32Exception ex)
            {
                _logger.LogWarning(ex, "The host could not be started through Explorer.");
            }
        }

        _logger.LogWarning("The host stays in the job of Maswadda: its app may end together with the program that started Maswadda.");
        return NativeProcess.Start(start);
    }

    /// <summary>Copies the host to a folder named after its content, once per version. Returns the program there.</summary>
    private string InstallHost()
    {
        lock (_installing)
        {
            if (_host is not null && File.Exists(_host))
            {
                return _host;
            }

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Dictionary<string, byte[]> files = HostFileNames.ToDictionary(f => f, f => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, f)));
            foreach (byte[] content in files.Values)
            {
                hash.AppendData(content);
            }

            string all = Path.Combine(options.DataDirectory, "LauncherHost");
            string target = Path.Combine(all, Convert.ToHexString(hash.GetHashAndReset())[..16]);
            Directory.CreateDirectory(target);
            foreach ((string name, byte[] content) in files)
            {
                string path = Path.Combine(target, name);
                if (!File.Exists(path) || new FileInfo(path).Length != content.Length)
                {
                    string part = $"{path}.{Guid.NewGuid():N}";
                    File.WriteAllBytes(part, content);
                    File.Move(part, path, overwrite: true);
                }
            }

            RemoveOldHosts(all, target);
            return _host = Path.Combine(target, HostFileNames[0]);
        }
    }

    private static void RemoveOldHosts(string all, string current)
    {
        foreach (string old in Directory.EnumerateDirectories(all).Where(d => d != current))
        {
            try
            {
                // Windows refuses this for a program that runs, and then the rest of its folder stays too.
                File.Delete(Path.Combine(old, HostFileNames[0]));
                Directory.Delete(old, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // It still holds an app. A later version removes it.
            }
        }
    }

    private static DateTimeOffset? LastSign(string runFolder)
    {
        int part = HostFiles.LogParts(runFolder).LastOrDefault();
        string file = part > 0 ? HostFiles.LogFile(runFolder, part) : Path.Combine(runFolder, HostFiles.StateFile);
        return File.Exists(file) ? new DateTimeOffset(File.GetLastWriteTimeUtc(file)) : null;
    }
}
