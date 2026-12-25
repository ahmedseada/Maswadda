using System.ComponentModel;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Maswadda.LauncherHost;

/// <summary>
/// Keeps one app running after Maswadda is gone: it holds the app and everything it starts in a job, writes its output and
/// its state to the run's folder, and ends it when it is asked to. If the host itself is killed, Windows closes the job and
/// ends the app too, so no app is ever left without a way to stop it.
/// </summary>
internal sealed partial class AppHost(string folder)
{
    private static readonly TimeSpan PlanTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MessageTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _stop = new();
    private HostState _state = new() { HostId = Environment.ProcessId, HostStarted = NativeProcess.StartOfCurrent(), StartedAt = DateTimeOffset.UtcNow };
    private HostPlan? _plan;
    private NativeProcess? _app;
    private ProcessJob? _job;
    private FileStream? _lock;

    // Kept open and never written to: many servers end when their standard input ends.
    private AnonymousPipeServerStream? _input;
    private AnonymousPipeServerStream? _output;

    public int Run()
    {
        using NamedPipeServerStream pipe = new(HostFiles.PipeName(folder), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        ReceivePlanAsync(pipe).GetAwaiter().GetResult();
        if (_plan is not { } plan || _app is null)
        {
            return 1;
        }

        _ = AnswerAsync(pipe);
        var reader = new Thread(() => ReadOutput(plan.MaxLogBytes)) { IsBackground = true };
        reader.Start();
        new Thread(() => WatchReady(plan)) { IsBackground = true }.Start();
        new Thread(WatchProcesses) { IsBackground = true }.Start();

        int? exitCode = WaitForEnd();
        _job!.Terminate();
        _job.WaitForEmpty(EndTimeout);
        reader.Join(EndTimeout);
        Update(s => s with
        {
            Status = exitCode is null ? HostStatus.Stopped : HostStatus.Exited,
            ExitCode = exitCode,
            ProcessIds = [],
            EndedAt = DateTimeOffset.UtcNow
        });
        _job.Dispose();
        _lock?.Dispose();
        return 0;
    }

    private async Task ReceivePlanAsync(NamedPipeServerStream pipe)
    {
        using var timeout = new CancellationTokenSource(PlanTimeout);
        try
        {
            await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            _plan = (await HostPipe.ReadAsync<HostRequest>(pipe, timeout.Token).ConfigureAwait(false))?.Start;
            await HostPipe.WriteAsync(pipe, _plan is null ? new HostReply(false, Problem: "The plan could not be read.") : Start(_plan), timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            // Maswadda went away before it got the answer. An app that already runs keeps running: the run is known.
        }
        finally
        {
            Disconnect(pipe);
        }
    }

    private HostReply Start(HostPlan plan)
    {
        try
        {
            _lock = new FileStream(plan.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new HostReply(false, AlreadyRuns: true);
        }

        try
        {
            _job = ProcessJob.TryCreate(new ProcessJobOptions { AllowBreakaway = false }) ?? throw new Win32Exception("Windows gave no job for the app, so it could not be stopped safely.");
            _state = _state with { PortWasTaken = plan.Port is { } port && Answers(port) };
            _input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            _output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
            _app = NativeProcess.Start(new NativeStart(plan.CommandLine, plan.Folder)
            {
                Environment = plan.Environment,
                Job = _job,
                Input = _input.ClientSafePipeHandle,
                Output = _output.ClientSafePipeHandle
            });
            _input.DisposeLocalCopyOfClientHandle();
            _output.DisposeLocalCopyOfClientHandle();
            Update(s => s with { AppId = _app.Id, AppStarted = _app.Started, Status = HostStatus.Starting, StartedAt = DateTimeOffset.UtcNow });
            return new HostReply(true);
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            _job?.Dispose();
            _app = null;
            Update(s => s with { Status = HostStatus.Failed, EndedAt = DateTimeOffset.UtcNow });
            return new HostReply(false, Problem: ex.Message);
        }
    }

    private async Task AnswerAsync(NamedPipeServerStream pipe)
    {
        while (true)
        {
            bool stop = false;
            try
            {
                await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                using var timeout = new CancellationTokenSource(MessageTimeout);
                HostRequest? request = await HostPipe.ReadAsync<HostRequest>(pipe, timeout.Token).ConfigureAwait(false);
                stop = request is { Stop: true };
                await HostPipe.WriteAsync(pipe, new HostReply(stop), timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                // That caller went away; wait for the next one.
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
            {
                return;
            }

            Disconnect(pipe);
            if (stop)
            {
                // Only now: this process may be gone a moment later, and its answer with it.
                _stop.Set();
            }
        }
    }

    private static void Disconnect(NamedPipeServerStream pipe)
    {
        try
        {
            if (OperatingSystem.IsWindows() && pipe.IsConnected)
            {
                // Else the caller could lose the answer it has not read yet.
                pipe.WaitForPipeDrain();
            }

            pipe.Disconnect();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException or PlatformNotSupportedException)
        {
            // It was not connected.
        }
    }

    /// <summary>The app's exit code, or null when it was stopped on request.</summary>
    private int? WaitForEnd()
    {
        using (WaitHandle ended = _app!.ExitHandle())
        {
            if (WaitHandle.WaitAny([_stop.WaitHandle, ended]) == 0)
            {
                return null;
            }
        }

        // A starter program can end well while what it started goes on: that is still the app. With an error it is over.
        int code = _app.ExitCode;
        while (code == 0 && _job!.ActiveProcessCount > 0)
        {
            if (_stop.Wait(250))
            {
                return null;
            }
        }

        return _stop.IsSet ? null : code;
    }

    private void ReadOutput(long maxBytes)
    {
        using var log = new OutputLog(folder, maxBytes);
        byte[] buffer = new byte[32 * 1024];
        List<byte> line = [];
        try
        {
            for (int read; (read = _output!.Read(buffer)) > 0;)
            {
                log.Write(buffer.AsSpan(0, read));
                for (int i = 0; i < read && _state.Status is HostStatus.Starting or HostStatus.Running; i++)
                {
                    if (buffer[i] != (byte)'\n')
                    {
                        if (line.Count < 4_000)
                        {
                            line.Add(buffer[i]);
                        }

                        continue;
                    }

                    if (ReadyLine().IsMatch(Escape().Replace(Encoding.UTF8.GetString([.. line]), string.Empty)))
                    {
                        SetReady();
                    }

                    line.Clear();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The app is gone.
        }
    }

    private void WatchReady(HostPlan plan)
    {
        long begin = Environment.TickCount64;
        while (_state.Status is HostStatus.Starting or HostStatus.Running)
        {
            if (plan.Port is { } port && !_state.PortWasTaken && Answers(port))
            {
                SetReady();
                return;
            }

            bool late = Environment.TickCount64 - begin >= plan.ReadyTimeoutMs;
            if (late)
            {
                Update(s => s.Status == HostStatus.Starting ? s with { Status = HostStatus.Running } : s);
                if (plan.Port is null || _state.PortWasTaken)
                {
                    return;
                }
            }

            Thread.Sleep(late ? 2_000 : 200);
        }
    }

    /// <summary>A server is often a child of the command that was started, and starts more while it runs.</summary>
    private void WatchProcesses()
    {
        while (!_state.HasEnded)
        {
            int[] ids = [.. _job!.ProcessIds().Order()];
            Update(s => s.HasEnded || s.ProcessIds.SequenceEqual(ids) ? s : s with { ProcessIds = ids });
            Thread.Sleep(1_000);
        }
    }

    private void SetReady() => Update(s => s.Status is HostStatus.Starting or HostStatus.Running ? s with { Status = HostStatus.Ready } : s);

    private void Update(Func<HostState, HostState> change)
    {
        lock (_gate)
        {
            HostState next = change(_state);
            if (next != _state)
            {
                _state = next;
                HostFiles.WriteState(folder, next);
            }
        }
    }

    /// <summary>True when something on this computer accepts connections on the port.</summary>
    private static bool Answers(int port)
    {
        foreach (IPAddress address in new[] { IPAddress.Loopback, IPAddress.IPv6Loopback })
        {
            using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                if (socket.ConnectAsync(address, port).Wait(250))
                {
                    return true;
                }
            }
            catch (AggregateException)
            {
                // Refused.
            }
        }

        return false;
    }

    /// <summary>Lines that mean "it is up" for common tools: ASP.NET Core, the generic host, Angular, Vite, webpack, Spring, Node.</summary>
    [GeneratedRegex(@"now listening on|application started|listening on|compiled successfully|bundle generation complete|ready in \d|started \S.* in \d|server (?:is )?running|running on https?://|local:\s+https?://|webpack compiled|press ctrl\+c to (?:shut ?down|quit|stop)", RegexOptions.IgnoreCase)]
    private static partial Regex ReadyLine();

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Escape();
}
