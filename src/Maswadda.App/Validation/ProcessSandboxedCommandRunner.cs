using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using Maswadda.Application.Validation;
using Maswadda.LauncherHost;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.App.Validation;

/// <summary>
/// The sandboxed command core: one allowlisted program, no shell, standard input closed, output captured line by
/// line with a cap, secrets scrubbed from the environment, and the process placed in the terminal's
/// <see cref="ProcessJob"/> with <see cref="ProcessJobOptions.Sandbox"/> limits (no breakaway, below-normal priority,
/// no crash dialogs). Timeout or cancel terminates the job, which ends the whole process tree; closing Maswadda ends it
/// too (kill-on-close).
/// </summary>
/// <remarks>WAVE2-MERGE: unify with E2's sandbox; maswadda_repo_command should call this through <see cref="ISandboxedCommandRunner"/>.</remarks>
public sealed class ProcessSandboxedCommandRunner : ISandboxedCommandRunner
{
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

    private readonly CommandAllowlist _allowlist;
    private readonly ILogger _logger;

    public ProcessSandboxedCommandRunner(CommandAllowlist allowlist, ILogger<ProcessSandboxedCommandRunner>? logger = null)
    {
        _allowlist = allowlist;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
    }

    /// <summary>Commands give way to the user's own programs. Tests turn it off: on a busy computer such a command can stand still for many seconds.</summary>
    public bool RunsAtLowPriority { get; init; } = true;

    /// <summary>The time that <see cref="SandboxCommand.Timeout"/> is counted in.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    public async Task<SandboxRunResult> RunAsync(SandboxCommand command, IProgress<string>? output = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (_allowlist.Validate(command, out string? program) is { } refusal)
        {
            _logger.LogWarning("Sandbox refused {Command}: {Reason}", command.Display, refusal);
            return SandboxRunResult.Refused(refusal);
        }

        if (!Directory.Exists(command.WorkingDirectory))
        {
            return SandboxRunResult.Refused($"The working folder does not exist: {command.WorkingDirectory}");
        }

        var start = new ProcessStartInfo(program!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = command.WorkingDirectory
        };
        foreach (string argument in command.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment.Clear();
        foreach (KeyValuePair<string, string> pair in SandboxEnvironment.Build(null, command.TempDirectory, command.ExtraEnvironment))
        {
            start.Environment[pair.Key] = pair.Value;
        }

        if (command.TempDirectory is { Length: > 0 } temp)
        {
            Directory.CreateDirectory(temp);
        }

        var buffer = new OutputBuffer(Math.Max(1024, command.MaxOutputChars));
        var stopwatch = Stopwatch.StartNew();
        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.Exited += (_, _) => exited.TrySetResult();
        int openStreams = 2;
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnLine(string? line)
        {
            if (line is null)
            {
                if (Interlocked.Decrement(ref openStreams) == 0)
                {
                    drained.TrySetResult();
                }

                return;
            }

            buffer.AppendLine(line);
            try
            {
                output?.Report(line);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Output listener failed.");
            }
        }

        process.OutputDataReceived += (_, e) => OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);

        ProcessJob? job = ProcessJob.TryCreate(ProcessJobOptions.Sandbox with { BelowNormalPriority = RunsAtLowPriority });
        try
        {
            try
            {
                process.Start();
            }
            catch (Win32Exception ex)
            {
                return SandboxRunResult.Refused($"Could not start {Path.GetFileName(program)}: {ex.Message}");
            }

            // Into the job straight away (before the build tools have started anything of their own).
            if (job is not null && !job.TryAssign(process.SafeHandle))
            {
                job.Dispose();
                job = null;
            }

            if (RunsAtLowPriority)
            {
                TrySetBelowNormal(process);
            }

            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            using var timeout = new CancellationTokenSource(command.Timeout, Time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            bool timedOut = false, cancelled = false;
            try
            {
                await exited.Task.WaitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancelled = ct.IsCancellationRequested;
                timedOut = !cancelled;
                buffer.AppendLine(timedOut
                    ? $"⏱ Timed out after {command.Timeout.TotalSeconds:0} s: stopping the process tree."
                    : "■ Cancelled: stopping the process tree.");
            }

            // Ends the program if it is still running and anything it left behind (build servers, test hosts).
            KillTree(process, job);
            await Task.WhenAny(drained.Task, Task.Delay(DrainTimeout)).ConfigureAwait(false);
            int? exitCode = null;
            if (!timedOut && !cancelled)
            {
                try
                {
                    exitCode = process.ExitCode;
                }
                catch (InvalidOperationException)
                {
                }
            }

            return new SandboxRunResult(exitCode, timedOut, cancelled, buffer.ToString(), buffer.Truncated, stopwatch.Elapsed) { OutputIsPartial = !drained.Task.IsCompleted };
        }
        finally
        {
            job?.Dispose();
        }
    }

    private static void TrySetBelowNormal(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Exited already, or the job already set it.
        }
    }

    private void KillTree(Process process, ProcessJob? job)
    {
        try
        {
            if (job is not null)
            {
                job.Terminate();
                job.WaitForEmpty(TimeSpan.FromSeconds(5));
            }
            else if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            _logger.LogDebug(ex, "Process tree already gone.");
        }
    }

    /// <summary>Output lines with a character cap; the newest output is kept.</summary>
    private sealed class OutputBuffer(int capacity)
    {
        private readonly StringBuilder _text = new();
        private bool _dropped;

        public bool Truncated
        {
            get
            {
                lock (_text)
                {
                    return _dropped || _text.Length > capacity;
                }
            }
        }

        public void AppendLine(string line)
        {
            lock (_text)
            {
                _text.Append(line).Append('\n');
                if (_text.Length > capacity * 2)
                {
                    // Trim in big steps so long outputs stay linear.
                    _text.Remove(0, _text.Length - capacity);
                    _dropped = true;
                }
            }
        }

        public override string ToString()
        {
            lock (_text)
            {
                bool cut = _dropped || _text.Length > capacity;
                string text = _text.Length > capacity ? _text.ToString(_text.Length - capacity, capacity) : _text.ToString();
                return cut ? "…(output over the limit: earlier lines dropped)\n" + text : text;
            }
        }
    }
}
