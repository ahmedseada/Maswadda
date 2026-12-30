using System.Collections.Concurrent;
using System.Text.Json;
using Maswadda.Application.Deploy;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>One open pipe to the helper. Many questions can be open at once; each answer has the id of its question.</summary>
internal sealed class HelperConnection : IDisposable
{
    private const string Gone = "The helper program for IIS has ended. Connect again.";

    private readonly Stream _pipe;
    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly ConcurrentDictionary<int, Asked> _asked = new();
    private readonly CancellationTokenSource _closed = new();
    private int _last;
    private volatile bool _isOpen = true;

    private HelperConnection(Stream pipe)
    {
        _pipe = pipe;
        _ = Task.Run(ReadAsync);
    }

    public bool IsOpen => _isOpen;

    /// <summary>Waits for the helper's first word.</summary>
    public static async Task<HelperConnection> OpenAsync(Stream pipe, CancellationToken ct)
    {
        try
        {
            DeployAnswer? first = await DeployWire.ReadAsync<DeployAnswer>(pipe, DeployWire.MaxAnswer, ct).ConfigureAwait(false);
            return first is not { Id: 0 } ? throw new DeployException(Gone)
                : first.Problem is { } problem ? throw new DeployException(problem)
                : new HelperConnection(pipe);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            throw new DeployException(Gone, ex);
        }
    }

    /// <summary>Asks, and waits also after a cancel: only the helper knows whether it could still stop.</summary>
    public async Task<JsonElement?> AskAsync(DeployCommand command, IProgress<string>? steps, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int id = Interlocked.Increment(ref _last);
        var asked = new Asked(steps);
        _asked[id] = asked;
        try
        {
            if (!_isOpen)
            {
                throw new DeployException(Gone);
            }

            await SendAsync(new DeployCall(id, command)).ConfigureAwait(false);
            await using CancellationTokenRegistration cancel = ct.Register(() => _ = CancelAsync(id));
            DeployAnswer answer = await asked.Answer.Task.ConfigureAwait(false);
            if (answer.Cancelled)
            {
                ct.ThrowIfCancellationRequested();
                throw new DeployException(Gone);
            }

            return answer.Problem is { } problem ? throw new DeployException(problem) : answer.Result;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new DeployException(Gone, ex);
        }
        finally
        {
            _asked.TryRemove(id, out _);
        }
    }

    /// <summary>The helper ends when its pipe does.</summary>
    public void Dispose()
    {
        _isOpen = false;
        _closed.Cancel();
        _pipe.Dispose();
    }

    private async Task CancelAsync(int id)
    {
        try
        {
            await SendAsync(new DeployCall(id, null)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // It has ended, and whoever asked is told so.
        }
    }

    private async Task SendAsync(DeployCall call)
    {
        // Never half a message, so without a cancel.
        await _writing.WaitAsync().ConfigureAwait(false);
        try
        {
            await DeployWire.WriteAsync(_pipe, call, DeployWire.MaxCall, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    private async Task ReadAsync()
    {
        try
        {
            while (await DeployWire.ReadAsync<DeployAnswer>(_pipe, DeployWire.MaxAnswer, _closed.Token).ConfigureAwait(false) is { } answer)
            {
                if (!_asked.TryGetValue(answer.Id, out Asked? asked))
                {
                    continue;
                }

                if (answer.Step is { } step)
                {
                    asked.Steps?.Report(step);
                }
                else
                {
                    asked.Answer.TrySetResult(answer);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or OperationCanceledException)
        {
            // Over; below everybody who waits is told.
        }
        finally
        {
            _isOpen = false;
            foreach (Asked asked in _asked.Values)
            {
                asked.Answer.TrySetResult(new DeployAnswer(0, Problem: Gone));
            }
        }
    }

    private sealed record Asked(IProgress<string>? Steps)
    {
        public TaskCompletionSource<DeployAnswer> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
