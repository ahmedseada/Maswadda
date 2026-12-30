using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Maswadda.LauncherHost;
using Microsoft.Extensions.Logging;

namespace Maswadda.Infrastructure.Launcher;

/// <summary>What a run shows now.</summary>
/// <param name="Lines">The last lines, the newest last.</param>
/// <param name="Total">How many lines there were in all.</param>
/// <param name="Rest">A line without an end yet, or null.</param>
/// <param name="ExitCode">Null while it runs.</param>
public sealed record CommandView(IReadOnlyList<string> Lines, long Total, string? Rest, bool IsRunning, int? ExitCode, TimeSpan Duration, bool WasStopped, bool HasLeftovers);

/// <summary>
/// The commands of the Command cards while they run, each with everything it started in one Windows job. They belong to the app
/// and not to the window's view of a pad, so a run goes on while another pad is open. It ends with the card, and with Maswadda.
/// </summary>
/// <remarks>Neither the command nor its output is written to a file or the log.</remarks>
public sealed class CommandRuns(ICanvasItemRepository cards, ILogger<CommandRuns> logger) : IDisposable
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(3);

    private readonly ConcurrentDictionary<Guid, CommandRun> _runs = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly object _gate = new();
    private bool _isWatching;

    /// <summary>A command of this card was started, by a click or by a hook. Raised on any thread.</summary>
    public event Action<Guid>? Started;

    /// <summary>The run of this card and its output were dropped. Raised on any thread.</summary>
    public event Action<Guid>? Forgotten;

    /// <summary>The card's last run since Maswadda started, or null.</summary>
    public CommandRun? Find(Guid card) => _runs.GetValueOrDefault(card);

    /// <summary>Starts <paramref name="command"/> in the shell. The card's own command that still runs is returned instead.</summary>
    /// <param name="secrets">Values that the output must not show.</param>
    /// <exception cref="LauncherException">It could not be started; the message says why.</exception>
    public async Task<CommandRun> StartAsync(Guid card, string command, string folder, IReadOnlyList<string> secrets, CancellationToken ct = default)
    {
        CommandRun run = await Task.Run(() => Start(card, command, folder, secrets), ct).ConfigureAwait(false);
        Started?.Invoke(card);
        return run;
    }

    private CommandRun Start(Guid card, string command, string folder, IReadOnlyList<string> secrets)
    {
        if (!Directory.Exists(folder))
        {
            throw new LauncherException($"The folder is not there: {folder}");
        }

        LauncherCommand start = LauncherCommand.Create(new LauncherApp { Path = folder, StartCommand = command }, type: null);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closing.IsCancellationRequested, this);
            CommandRun? before = Find(card);
            if (before is { IsRunning: true })
            {
                return before;
            }

            try
            {
                var run = new CommandRun(start, before?.TakeJob(), secrets);
                _runs[card] = run;
                if (!_isWatching)
                {
                    _isWatching = true;
                    _ = Task.Run(WatchAsync, CancellationToken.None);
                }

                return run;
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning("The command of card {Card} could not be started ({Error}).", card, ex.GetType().Name);
                throw new LauncherException("Windows could not start it: " + ex.Message);
            }
        }
    }

    /// <summary>Ends the command with everything it and earlier runs of the card started.</summary>
    public Task StopAsync(Guid card) => Task.Run(() => Find(card)?.Stop());

    /// <summary>Stops it and drops its output.</summary>
    public Task ForgetAsync(Guid card) => Task.Run(() =>
    {
        if (_runs.TryRemove(card, out CommandRun? run))
        {
            run.Dispose();
            Forgotten?.Invoke(card);
        }
    });

    public void Dispose()
    {
        lock (_gate)
        {
            _closing.Cancel();
        }

        foreach (Guid card in _runs.Keys)
        {
            if (_runs.TryRemove(card, out CommandRun? run))
            {
                run.Dispose();
            }
        }
    }

    /// <summary>A command must not go on unseen when its card, or the pad with it, was deleted.</summary>
    private async Task WatchAsync()
    {
        try
        {
            while (HasAny())
            {
                await Task.Delay(CheckEvery, _closing.Token).ConfigureAwait(false);
                foreach ((Guid card, CommandRun run) in _runs)
                {
                    if (run.IsAlive && await cards.GetByIdAsync(card, _closing.Token).ConfigureAwait(false) is null)
                    {
                        await ForgetAsync(card).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Maswadda closes.
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Looking for the cards of running commands failed.");
            lock (_gate)
            {
                _isWatching = false;
            }
        }
    }

    private bool HasAny()
    {
        lock (_gate)
        {
            return _isWatching = _runs.Any(r => r.Value.IsAlive);
        }
    }
}

/// <summary>One run of a command.</summary>
public sealed class CommandRun : IDisposable
{
    public const int MaxLines = 500;

    private const string Hidden = "•••";

    private readonly object _gate = new();
    private readonly Queue<string> _lines = new();
    private readonly OutputLines _text = new();
    private readonly IReadOnlyList<string> _secrets;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly NativeProcess _process;

    // Kept open and never written to: many programs end when their standard input ends.
    private readonly AnonymousPipeServerStream _input;
    private readonly AnonymousPipeServerStream _output;
    private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _read = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action<string>? _onLine;
    private ProcessJob? _job;
    private long _total;
    private int? _exitCode;
    private TimeSpan _duration;
    private bool _wasStopped;

    /// <param name="environment">Added to the environment of Maswadda.</param>
    /// <param name="onLine">Gets every line as it comes, one at a time and on a thread of the run; it must be quick.</param>
    internal CommandRun(LauncherCommand start, ProcessJob? job, IReadOnlyList<string> secrets, IReadOnlyDictionary<string, string>? environment = null, Action<string>? onLine = null)
    {
        _onLine = onLine;
        _secrets = [.. secrets.Where(s => s.Length > 0).OrderByDescending(s => s.Length)];
        _job = job ?? ProcessJob.TryCreate(new ProcessJobOptions { AllowBreakaway = false }) ?? throw new Win32Exception("there was no job for it, so it could not be stopped safely.");
        _input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        _output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        try
        {
            _process = NativeProcess.Start(new NativeStart(start.CommandLine, start.Folder) { Job = _job, Environment = environment, Input = _input.ClientSafePipeHandle, Output = _output.ClientSafePipeHandle });
        }
        catch
        {
            _input.Dispose();
            _output.Dispose();
            _job.Dispose();
            throw;
        }

        _input.DisposeLocalCopyOfClientHandle();
        _output.DisposeLocalCopyOfClientHandle();
        new Thread(Read) { IsBackground = true, Name = "Command output" }.Start();
        new Thread(WaitForEnd) { IsBackground = true, Name = "Command end" }.Start();
    }

    public bool IsRunning => !_ended.Task.IsCompleted;

    /// <summary>The living processes of the command and of what it started.</summary>
    public int[] ProcessIds()
    {
        lock (_gate)
        {
            return _job?.ProcessIds() ?? [];
        }
    }

    /// <summary>Its command runs, or something that it left behind.</summary>
    internal bool IsAlive => IsRunning || HasLeftovers;

    private bool HasLeftovers
    {
        get
        {
            lock (_gate)
            {
                return !IsRunning && _job is { ActiveProcessCount: > 0 };
            }
        }
    }

    /// <summary>Completes when the command has ended and what it wrote until then is here.</summary>
    public Task Ended => _ended.Task;

    public CommandView Look()
    {
        bool isRunning = IsRunning;
        bool hasLeftovers = HasLeftovers;
        lock (_gate)
        {
            return new CommandView([.. _lines], _total, _text.HasRest ? Mask(_text.Rest) : null, isRunning, isRunning ? null : _exitCode,
                isRunning ? Stopwatch.GetElapsedTime(_started) : _duration, _wasStopped, hasLeftovers);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _wasStopped |= IsRunning;
            _job?.Terminate();
        }
    }

    /// <summary>Hands the job with what this run left behind to the next run of the card, so that its Stop ends that too.</summary>
    internal ProcessJob? TakeJob()
    {
        lock (_gate)
        {
            ProcessJob? job = _job;
            _job = null;
            return job;
        }
    }

    public void Dispose()
    {
        Stop();
        TakeJob()?.Dispose();
    }

    private void Read()
    {
        byte[] buffer = new byte[64 * 1024];
        List<string> lines = [];
        try
        {
            for (int read; (read = _output.Read(buffer)) > 0;)
            {
                lines.Clear();
                lock (_gate)
                {
                    _text.Add(buffer.AsSpan(0, read), lines);
                    Keep(lines);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The pipe is gone with the program.
        }
        finally
        {
            lock (_gate)
            {
                lines.Clear();
                if (_text.HasRest)
                {
                    _text.Flush(lines);
                    Keep(lines);
                }
            }

            _output.Dispose();
            _read.TrySetResult();
        }
    }

    private void Keep(List<string> lines)
    {
        _total += lines.Count;
        if (_onLine is not null)
        {
            lines.ForEach(l => _onLine(Mask(l)));
        }

        foreach (string line in lines.Count > MaxLines ? lines.Skip(lines.Count - MaxLines) : lines)
        {
            _lines.Enqueue(Mask(line));
            if (_lines.Count > MaxLines)
            {
                _lines.Dequeue();
            }
        }
    }

    private string Mask(string line)
    {
        foreach (string secret in _secrets)
        {
            line = line.Replace(secret, Hidden, StringComparison.Ordinal);
        }

        return line;
    }

    private void WaitForEnd()
    {
        _process.WaitForExit();
        TimeSpan took = Stopwatch.GetElapsedTime(_started);
        int code = _process.ExitCode;
        _process.Dispose();

        // Something it left behind can hold the output open; its last lines are here long before this is over.
        _read.Task.Wait(TimeSpan.FromSeconds(1));
        lock (_gate)
        {
            _duration = took;
            _exitCode = code;
        }

        _input.Dispose();
        _ended.TrySetResult();
    }
}
