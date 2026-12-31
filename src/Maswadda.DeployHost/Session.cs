using System.Collections.Concurrent;
using System.Text.Json;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>Answers one Maswadda over one pipe, until the pipe ends or something comes that is no message.</summary>
internal sealed class Session(Stream pipe, IisWork work, string? problem = null)
{
    private const int MostAtOnce = 64;

    private readonly SemaphoreSlim _writing = new(1, 1);
    private readonly Turns _turns = new();
    private readonly ConcurrentDictionary<int, CancellationTokenSource> _running = new();

    /// <param name="ct">Ends the session. A change that runs is taken back first.</param>
    public async Task RunAsync(CancellationToken ct)
    {
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(ct);
        List<Task> tasks = [];
        try
        {
            await SayAsync(new DeployAnswer(0, Problem: problem), ct).ConfigureAwait(false);
            while (problem is null && await DeployWire.ReadAsync<DeployCall>(pipe, DeployWire.MaxCall, ct).ConfigureAwait(false) is { } call)
            {
                if (call.Command is null)
                {
                    if (_running.TryGetValue(call.Id, out CancellationTokenSource? running))
                    {
                        await running.CancelAsync().ConfigureAwait(false);
                    }

                    continue;
                }

                tasks.RemoveAll(t => t.IsCompleted);
                var cancel = CancellationTokenSource.CreateLinkedTokenSource(ended.Token);
                if (tasks.Count >= MostAtOnce || !_running.TryAdd(call.Id, cancel))
                {
                    cancel.Dispose();
                    throw new InvalidDataException("Too much at once.");
                }

                tasks.Add(Task.Run(() => AnswerAsync(call.Id, call.Command, cancel), CancellationToken.None));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException or OperationCanceledException)
        {
            // Maswadda has gone, or this is not Maswadda. Either way it is over.
        }
        finally
        {
            await ended.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
    }

    private async Task AnswerAsync(int id, DeployCommand command, CancellationTokenSource cancel)
    {
        DeployAnswer answer;
        CancellationToken ct = cancel.Token;
        Turn? turn = null;
        try
        {
            if (!command.OnlyReads)
            {
                turn = await _turns.EnterAsync(command is DeployCommand.Deploy deploy ? work.ReachOf(deploy.Request) : null, ct).ConfigureAwait(false);
            }

            object? result = await DoAsync(id, command, turn, ct).ConfigureAwait(false);
            answer = new DeployAnswer(id, Result: result is null ? null : JsonSerializer.SerializeToElement(result, result.GetType(), DeployWire.Json));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            answer = new DeployAnswer(id, Cancelled: true);
        }
        catch (DeployException ex)
        {
            answer = new DeployAnswer(id, Problem: ex.Message);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An error of ours. Its text may hold anything, so only its kind is told.
            answer = new DeployAnswer(id, Problem: $"The helper program could not do this ({ex.GetType().Name}).");
        }
        finally
        {
            turn?.Dispose();
            _running.TryRemove(id, out _);
            cancel.Dispose();
        }

        try
        {
            await SayAsync(answer, CancellationToken.None).ConfigureAwait(false);
        }
        catch (DeployException)
        {
            await SayQuietlyAsync(new DeployAnswer(id, Problem: "The answer is too long.")).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // Maswadda has gone.
        }
    }

    private async Task<object?> DoAsync(int id, DeployCommand command, Turn? turn, CancellationToken ct)
    {
        switch (command)
        {
            case DeployCommand.Read:
                return work.Read();
            case DeployCommand.Installed:
                return work.Installed();
            case DeployCommand.Status c:
                return await work.StatusAsync(c.Projects, ct).ConfigureAwait(false);
            case DeployCommand.Changed c:
                return work.Changed(c.Project, ct);
            case DeployCommand.LetSee c:
                return work.LetSee(c.Site, c.Path);
            case DeployCommand.Log c:
                return work.Log(c.Project, c.Limit);
            case DeployCommand.Deploy c:
                return await work.DeployAsync(c.Request, step => _ = SayQuietlyAsync(new DeployAnswer(id, Step: step)), ct, turn).ConfigureAwait(false);
            case DeployCommand.FindFolder c:
                return work.FindFolder(c.Project, c.Name, c.Target, c.Folder);
            case DeployCommand.Switch c:
                return await work.SwitchAsync(c.Project, c.Version, ct).ConfigureAwait(false);
            case DeployCommand.DeleteVersion c:
                work.DeleteVersion(c.Project, c.Version);
                return null;
            case DeployCommand.Remove c:
                work.Remove(c.Project);
                return null;
            case DeployCommand.CreatePool c:
                work.CreatePool(c.Name, c.Account);
                return null;
            case DeployCommand.SetPoolAccount c:
                await work.SetPoolAccountAsync(c.Name, c.Account, ct).ConfigureAwait(false);
                return null;
            case DeployCommand.ChangePool c:
                await work.ChangePoolAsync(c.Name, c.Action, ct).ConfigureAwait(false);
                return null;
            case DeployCommand.CreateSite c:
                work.CreateSite(c.Name, c.Binding, c.Pool);
                return null;
            case DeployCommand.SetSiteBindings c:
                work.SetSiteBindings(c.Name, c.Bindings);
                return null;
            case DeployCommand.SetFolder c:
                work.SetFolder(c.Site, c.Path, c.Folder);
                return null;
            case DeployCommand.SetPoolOf c:
                await work.SetPoolOfAsync(c.Site, c.Path, c.Pool, ct).ConfigureAwait(false);
                return null;
            case DeployCommand.ChangeSite c:
                work.ChangeSite(c.Name, c.Action);
                return null;
            case DeployCommand.Variables c:
                return work.Variables(c.Project);
            case DeployCommand.RevealVariable c:
                return work.Variable(c.Project, c.Name);
            case DeployCommand.SetVariables c:
                return await work.SetVariablesAsync(c.Project, c.Changes, ct).ConfigureAwait(false);
            case DeployCommand.ComputerVariables:
                return work.ComputerVariables();
            case DeployCommand.SetComputerVariables c:
                work.SetComputerVariables(c.Changes);
                return null;
            case DeployCommand.PutComputerVariableBack c:
                work.PutComputerVariableBack(c.Name);
                return null;
            case DeployCommand.IisStart:
                return work.IisStart();
            case DeployCommand.RestartIis:
                work.RestartIis();
                return null;
            case DeployCommand.PoolSettings c:
                return work.PoolSettings(c.Pool);
            case DeployCommand.SetPoolSettings c:
                await work.SetPoolSettingsAsync(c.Pool, c.Settings, ct).ConfigureAwait(false);
                return null;
            case DeployCommand.CheckAccount c:
                return await work.CheckAccountAsync(c.Account, ct).ConfigureAwait(false);
            case DeployCommand.CheckPoolAccount c:
                return await work.CheckPoolAccountAsync(c.Pool, ct).ConfigureAwait(false);
            case DeployCommand.PoolLogins:
                return work.PoolLogins();
            default:
                throw new DeployException("The helper does not know this.");
        }
    }

    private async Task SayAsync(DeployAnswer answer, CancellationToken ct)
    {
        await _writing.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await DeployWire.WriteAsync(pipe, answer, DeployWire.MaxAnswer, ct).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    private async Task SayQuietlyAsync(DeployAnswer answer)
    {
        try
        {
            await SayAsync(answer, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or DeployException)
        {
            // Maswadda has gone; the session notices it by itself.
        }
    }
}
