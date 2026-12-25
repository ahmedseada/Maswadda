using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Maswadda.LauncherHost;

/// <summary>
/// What the host starts. It is sent over the pipe and never written down: <see cref="Environment"/> can hold secrets.
/// </summary>
public sealed record HostPlan
{
    public required string CommandLine { get; init; }

    public required string Folder { get; init; }

    /// <summary>Added to the environment that the host got from Maswadda.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>Held open while the app runs, so that no second copy of the app can start.</summary>
    public required string LockFile { get; init; }

    public int? Port { get; init; }

    /// <summary>How long the app counts as starting when nothing says that it is up.</summary>
    public int ReadyTimeoutMs { get; init; } = 20_000;

    public long MaxLogBytes { get; init; } = 8 * 1024 * 1024;

    /// <summary>A record's own text would show the secrets.</summary>
    public override string ToString() => nameof(HostPlan);
}

public enum HostStatus
{
    Starting = 0,
    Ready = 1,

    /// <summary>It runs, but nothing said that it is up.</summary>
    Running = 2,

    /// <summary>It ended by itself, with <see cref="HostState.ExitCode"/>.</summary>
    Exited = 3,
    Stopped = 4,

    /// <summary>It could not be started.</summary>
    Failed = 5
}

/// <summary>The state file of one run. A process is known by its id and its start time together: Windows uses ids again.</summary>
public sealed record HostState
{
    public int HostId { get; init; }

    public long HostStarted { get; init; }

    public int AppId { get; init; }

    public long AppStarted { get; init; }

    /// <summary>The app and everything it started, so that the Ports window can name them.</summary>
    public IReadOnlyList<int> ProcessIds { get; init; } = [];

    public HostStatus Status { get; init; }

    public int? ExitCode { get; init; }

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>The port already answered before the app started, so its answer says nothing about the app.</summary>
    public bool PortWasTaken { get; init; }

    public bool HasEnded => Status is HostStatus.Exited or HostStatus.Stopped or HostStatus.Failed;
}

public sealed record HostRequest(HostPlan? Start = null, bool Stop = false)
{
    public override string ToString() => nameof(HostRequest);
}

public sealed record HostReply(bool Ok, bool AlreadyRuns = false, string? Problem = null);

/// <summary>The files and the pipe that Maswadda and a host share. The folder of a run is named after the run's id.</summary>
public static class HostFiles
{
    public const string StateFile = "state.json";
    private const string LogPrefix = "output-";

    public static string PipeName(string runFolder) => $"Maswadda.Launcher.{Path.GetFileName(Path.TrimEndingDirectorySeparator(runFolder))}";

    public static string LogFile(string runFolder, int part) =>
        Path.Combine(runFolder, string.Create(CultureInfo.InvariantCulture, $"{LogPrefix}{part:D6}.log"));

    /// <summary>The numbers of the log parts that are there, oldest first.</summary>
    public static IReadOnlyList<int> LogParts(string runFolder)
    {
        try
        {
            return [.. Directory.EnumerateFiles(runFolder, LogPrefix + "*.log")
                .Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f)[LogPrefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out int part) ? part : 0)
                .Where(p => p > 0).Order()];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    /// <summary>The state, or null when there is none that can be read.</summary>
    public static HostState? ReadState(string runFolder)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var stream = new FileStream(Path.Combine(runFolder, StateFile), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return JsonSerializer.Deserialize<HostState>(stream);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The host is just replacing the file.
                Thread.Sleep(20);
            }
        }

        return null;
    }

    /// <summary>Replaces the state file in one step, so a reader never gets half of it.</summary>
    public static void WriteState(string runFolder, HostState state)
    {
        string path = Path.Combine(runFolder, StateFile);
        string next = path + ".new";
        File.WriteAllBytes(next, JsonSerializer.SerializeToUtf8Bytes(state));
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(next, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 100)
            {
                Thread.Sleep(20);
            }
        }
    }
}

/// <summary>One request and one answer over the pipe, each a line of JSON. Only the same Windows user gets through.</summary>
public static class HostPipe
{
    private const int MaxLine = 4 * 1024 * 1024;

    public static async Task<HostReply> AskAsync(string runFolder, HostRequest request, TimeSpan timeout, CancellationToken ct = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        await using var pipe = new NamedPipeClientStream(".", HostFiles.PipeName(runFolder), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(limit.Token).ConfigureAwait(false);
        await WriteAsync(pipe, request, limit.Token).ConfigureAwait(false);
        return await ReadAsync<HostReply>(pipe, limit.Token).ConfigureAwait(false) ?? new HostReply(false, Problem: "The host gave no answer.");
    }

    public static async Task WriteAsync<T>(Stream pipe, T message, CancellationToken ct)
    {
        byte[] line = [.. JsonSerializer.SerializeToUtf8Bytes(message), (byte)'\n'];
        await pipe.WriteAsync(line, ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<T?> ReadAsync<T>(Stream pipe, CancellationToken ct)
        where T : class
    {
        using var line = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        while (line.Length < MaxLine)
        {
            int read = await pipe.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            // Each side sends one line and then waits, so a line end can only be the last byte.
            line.Write(buffer, 0, read);
            if (buffer[read - 1] == (byte)'\n')
            {
                break;
            }
        }

        try
        {
            return line.Length == 0 ? null : JsonSerializer.Deserialize<T>(Encoding.UTF8.GetString(line.ToArray()));
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
