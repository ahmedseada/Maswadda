using System.Diagnostics;
using System.IO;
using System.Text;
using Maswadda.App.Terminal.Native;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.App.Sandbox;

/// <summary>
/// <see cref="ISandboxedCommandRunner"/> for Windows: no shell (an .exe resolved on PATH, arguments passed as a list),
/// the working folder checked against the allowed roots (or a fresh temporary copy of the root), a scrubbed environment,
/// a timeout, capped output, and the terminal's kill-on-close <see cref="ProcessJob"/> so the whole process tree ends
/// on timeout, cancellation or app exit.
/// </summary>
public sealed class SandboxedCommandRunner(ILogger<SandboxedCommandRunner>? logger = null) : ISandboxedCommandRunner
{
    /// <summary>Folders never copied into an isolated copy (build output, dependencies, tool state).</summary>
    public static readonly IReadOnlySet<string> SkippedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".vs", ".idea", "bin", "obj", "node_modules", "packages", "TestResults", ".claude"
    };

    /// <summary>The user's variables passed on; everything else (tokens, keys, proxies) is dropped.</summary>
    private static readonly string[] PassedVariables =
    [
        "SystemRoot", "windir", "SystemDrive", "PATH", "PATHEXT", "TEMP", "TMP", "USERPROFILE", "USERNAME", "HOMEDRIVE", "HOMEPATH",
        "APPDATA", "LOCALAPPDATA", "ProgramData", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "CommonProgramFiles",
        "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE", "OS", "ComSpec", "DOTNET_ROOT", "NUGET_PACKAGES", "JAVA_HOME"
    ];

    private const long MaxCopyBytes = 512L << 20;
    private const int MaxCopyFiles = 30_000;

    private readonly ILogger _logger = logger ?? NullLogger<SandboxedCommandRunner>.Instance;

    public async Task<SandboxedCommandResult> RunAsync(SandboxedCommandRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string working;
        string root;
        try
        {
            working = Normalize(request.WorkingDirectory);
            root = request.AllowedRoots.Select(Normalize).FirstOrDefault(r => IsInside(working, r))
                ?? throw new UnauthorizedAccessException($"'{working}' is outside the folders this command may use.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException or IOException or NotSupportedException)
        {
            return Refuse(ex.Message, request.WorkingDirectory);
        }

        string name = Path.GetFileNameWithoutExtension(request.Executable);
        if (!request.AllowedExecutables.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return Refuse($"'{name}' is not an allowed program (allowed: {string.Join(", ", request.AllowedExecutables)}).", working);
        }

        string? executable = ResolveExecutable(request.Executable);
        if (executable is null)
        {
            return Refuse($"'{request.Executable}' was not found as an .exe on PATH (scripts such as .cmd need a shell and are not run).", working);
        }

        string? copy = null;
        try
        {
            if (request.Isolation == SandboxIsolation.IsolatedCopy)
            {
                copy = Path.Combine(Path.GetTempPath(), "Maswadda-sandbox", Guid.NewGuid().ToString("N")[..12]);
                string? refusal = await Task.Run(() => CopyTree(root, copy, ct), ct).ConfigureAwait(false);
                if (refusal is not null)
                {
                    return Refuse(refusal, working);
                }

                working = Path.Combine(copy, Path.GetRelativePath(root, working));
            }

            return await RunProcessAsync(request, executable, working, copy, ct).ConfigureAwait(false);
        }
        finally
        {
            if (copy is not null && !request.KeepIsolatedCopy)
            {
                TryDelete(copy);
            }
        }
    }

    /// <summary>Copies <paramref name="source"/> into <paramref name="target"/> without <see cref="SkippedFolders"/>; a refusal when it is too big.</summary>
    public static string? CopyTree(string source, string target, CancellationToken ct = default)
    {
        long bytes = 0;
        int files = 0;
        var pending = new Stack<string>([source]);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string folder = pending.Pop();
            string destination = Path.Combine(target, Path.GetRelativePath(source, folder));
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.EnumerateFiles(folder))
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                bytes += info.Length;
                if (++files > MaxCopyFiles || bytes > MaxCopyBytes)
                {
                    return $"The folder is too big for an isolated copy (over {MaxCopyFiles:N0} files or {MaxCopyBytes >> 20} MB without build output).";
                }

                info.CopyTo(Path.Combine(destination, info.Name), overwrite: true);
            }

            foreach (string sub in Directory.EnumerateDirectories(folder))
            {
                var info = new DirectoryInfo(sub);
                if (!SkippedFolders.Contains(info.Name) && (info.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    pending.Push(sub);
                }
            }
        }

        return null;
    }

    private async Task<SandboxedCommandResult> RunProcessAsync(SandboxedCommandRequest request, string executable, string working, string? copy, CancellationToken ct)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = working,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in request.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment.Clear();
        foreach (string variable in PassedVariables)
        {
            if (Environment.GetEnvironmentVariable(variable) is { } value)
            {
                start.Environment[variable] = value;
            }
        }

        start.Environment["CI"] = "1";
        start.Environment["NO_COLOR"] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        foreach ((string key, string value) in request.Environment ?? new Dictionary<string, string>())
        {
            start.Environment[key] = value;
        }

        var output = new CappedOutput(Math.Max(1000, request.MaxOutputCharacters));
        var clock = Stopwatch.StartNew();
        using ProcessJob? job = ProcessJob.TryCreate();
        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        void OnLine(object _, DataReceivedEventArgs e)
        {
            if (e.Data is null)
            {
                return;
            }

            output.Add(e.Data);
            try
            {
                request.OutputLine?.Invoke(e.Data);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "A sandbox output listener threw.");
            }
        }

        process.OutputDataReceived += OnLine;
        process.ErrorDataReceived += OnLine;
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return Refuse($"Could not start '{executable}': {ex.Message}", working);
        }

        job?.TryAssign(process.SafeHandle);
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(request.Timeout);
        bool timedOut = false;
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !ct.IsCancellationRequested;
            Kill(process, job);
            if (!timedOut)
            {
                throw;
            }
        }

        process.WaitForExit(2000);
        _logger.LogInformation("{Requester} ran {Program} in {Folder}: {Status} in {Seconds:0.0} s.", request.Requester, Path.GetFileName(executable), working,
            timedOut ? "timed out" : $"exit {process.ExitCode}", clock.Elapsed.TotalSeconds);
        return new SandboxedCommandResult(timedOut ? null : process.ExitCode, timedOut, false, output.Text(), clock.Elapsed, working, copy);
    }

    private static void Kill(Process process, ProcessJob? job)
    {
        if (job is not null)
        {
            job.Terminate();
            job.WaitForEmpty(TimeSpan.FromSeconds(3));
            return;
        }

        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static string? ResolveExecutable(string executable)
    {
        if (Path.IsPathFullyQualified(executable))
        {
            return File.Exists(executable) && executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? executable : null;
        }

        string file = executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? executable : executable + ".exe";
        foreach (string folder in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(folder.Trim().Trim('"'), file);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (ArgumentException)
            {
            }
        }

        return null;
    }

    private static string Normalize(string path) =>
        Path.GetFullPath(path.Trim().Trim('"')).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsInside(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static SandboxedCommandResult Refuse(string why, string folder) => new(null, false, true, why, TimeSpan.Zero, folder, null);

    private void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not delete the sandbox copy {Folder}.", folder);
        }
    }

    /// <summary>Keeps the first and the last half of the allowed characters, and counts what was cut.</summary>
    private sealed class CappedOutput(int max)
    {
        private readonly Lock _gate = new();
        private readonly StringBuilder _head = new();
        private readonly LinkedList<string> _tail = new();
        private int _tailLength;
        private long _cut;

        public void Add(string line)
        {
            lock (_gate)
            {
                if (_head.Length + line.Length + 1 <= max / 2)
                {
                    _head.AppendLine(line);
                    return;
                }

                _tail.AddLast(line);
                _tailLength += line.Length + 1;
                while (_tailLength > max / 2 && _tail.Count > 1)
                {
                    _cut += _tail.First!.Value.Length + 1;
                    _tailLength -= _tail.First.Value.Length + 1;
                    _tail.RemoveFirst();
                }
            }
        }

        public string Text()
        {
            lock (_gate)
            {
                var sb = new StringBuilder(_head.ToString());
                if (_cut > 0)
                {
                    sb.Append("… (").Append(_cut).AppendLine(" characters cut) …");
                }

                foreach (string line in _tail)
                {
                    sb.AppendLine(line);
                }

                return sb.ToString().TrimEnd();
            }
        }
    }
}
