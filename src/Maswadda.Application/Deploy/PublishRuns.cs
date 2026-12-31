using System.Collections.Concurrent;
using Maswadda.Application.Launcher;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Application.Deploy;

/// <param name="Environment">Null for the usual one.</param>
public sealed record PublishItem(Guid AppId, string Name, string Source, string? Environment);

public enum PublishState
{
    Publishing,
    Done,
    Failed,
    Cancelled
}

/// <summary>One publish of a service of an Environment card, with its output.</summary>
public sealed class PublishRun : IProgress<string>
{
    private const int MaxLines = 20_000;

    private readonly Queue<string> _lines = new();
    private readonly CancellationTokenSource _cancel;
    private long _total;

    internal PublishRun(PublishItem item, DateTimeOffset startedAt, CancellationToken closing)
    {
        Item = item;
        StartedAt = startedAt;
        _cancel = CancellationTokenSource.CreateLinkedTokenSource(closing);
    }

    public Guid Id { get; } = Guid.NewGuid();

    public PublishItem Item { get; }

    public DateTimeOffset StartedAt { get; }

    public PublishState State { get; private set; }

    /// <summary>What it was published with, once that is known.</summary>
    public string Environment { get; internal set; } = string.Empty;

    /// <summary>Why it failed, or what did not work beside it, for the user.</summary>
    public string Reason { get; private set; } = string.Empty;

    /// <summary>What it waits for, for the user; null while it is built.</summary>
    public string? WaitsFor { get; internal set; }

    /// <summary>Its end, however it went; it never fails.</summary>
    public Task Ended { get; internal set; } = Task.CompletedTask;

    internal CancellationToken Token => _cancel.Token;

    /// <summary>Ends the build with everything it started. The files of this version are deleted.</summary>
    public void Cancel() => _cancel.Cancel();

    public ILauncherOutput OpenOutput() => new Reader(this);

    void IProgress<string>.Report(string value)
    {
        lock (_lines)
        {
            _lines.Enqueue(value);
            _total++;
            if (_lines.Count > MaxLines)
            {
                _lines.Dequeue();
            }
        }
    }

    internal void End(PublishState state, string reason = "")
    {
        if (reason.Length > 0)
        {
            ((IProgress<string>)this).Report(reason);
        }

        (Reason, State) = (reason, state);
    }

    private sealed class Reader(PublishRun run) : ILauncherOutput
    {
        private long _read;

        public IReadOnlyList<string> ReadNew()
        {
            lock (run._lines)
            {
                string[] next = [.. run._lines.TakeLast((int)Math.Min(run._total - _read, run._lines.Count))];
                _read = run._total;
                return next;
            }
        }

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// Publishes services of Environment cards into a Deploy card. The runs belong to the app and not to the view of a pad, so
/// they go on while another pad is open. They end with Maswadda.
/// </summary>
public sealed class PublishRuns(IDeployPublisher publisher, IDeployFiles files, IUiStateStore store, IDateTimeProvider clock, IDeployCards? cards = null, ILogger<PublishRuns>? logger = null) : IDisposable
{
    /// <summary>The environment last chosen for each service.</summary>
    public const string Key = "publish-environments";

    private readonly ILogger _logger = (ILogger?)logger ?? NullLogger.Instance;
    private readonly ConcurrentDictionary<Guid, PublishRun> _runs = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly SemaphoreSlim _remembering = new(1, 1);
    private readonly object _gate = new();

    /// <summary>Raised with the service's id when its publish started, waits, goes on or ended, on any thread.</summary>
    public event Action<Guid>? Changed;

    /// <summary>There are Deploy cards to publish into.</summary>
    public bool IsAvailable => cards is not null;

    /// <summary>The service's last publish since Maswadda started.</summary>
    public PublishRun? Find(Guid appId) => _runs.GetValueOrDefault(appId);

    public Task<PublishChoices> LookAsync(string source, CancellationToken ct = default) => publisher.LookAsync(source, ct);

    public async Task<string?> RememberedAsync(Guid appId, CancellationToken ct = default) =>
        (await store.LoadAsync<Dictionary<Guid, string>>(Key, ct).ConfigureAwait(false))?.GetValueOrDefault(appId);

    /// <summary>Asks which Deploy card when there are several, then publishes in the background. Call it on the UI thread.</summary>
    /// <returns>False when the user chose no card.</returns>
    public async Task<bool> StartAsync(Guid boardId, Guid nearCardId, IReadOnlyList<PublishItem> items, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (cards is null || items.All(i => IsPublishing(i.AppId)))
        {
            return cards is not null;
        }

        if (await cards.ChooseAsync(boardId, nearCardId, ct) is not { } card)
        {
            return false;
        }

        List<PublishRun> started = [];
        lock (_gate)
        {
            // Asked again: a second click can have come while the question was open.
            foreach (PublishItem item in items.Where(i => !IsPublishing(i.AppId)))
            {
                var run = new PublishRun(item, clock.UtcNow, _closing.Token) { Environment = item.Environment ?? string.Empty };
                _runs[item.AppId] = run;
                started.Add(run);
                run.Ended = Task.Run(() => RunAsync(run, boardId, card), CancellationToken.None);
            }
        }

        started.ForEach(r => Changed?.Invoke(r.Item.AppId));
        await RememberAsync(started, ct).ConfigureAwait(false);
        return true;
    }

    public void Dispose() => _closing.Cancel();

    private bool IsPublishing(Guid appId) => Find(appId) is { State: PublishState.Publishing };

    private async Task RunAsync(PublishRun run, Guid boardId, Guid card)
    {
        (PublishItem item, CancellationToken ct) = (run.Item, run.Token);
        try
        {
            PublishChoices choices = await publisher.LookAsync(item.Source, ct).ConfigureAwait(false);
            string environment = run.Environment = item.Environment ?? choices.Environments.FirstOrDefault() ?? string.Empty;
            Guid project = await cards!.ProjectIdAsync(boardId, card, item.Source, ct).ConfigureAwait(false);
            var added = new DeployProject { Id = project, Name = item.Name, Kind = choices.Kind, Source = item.Source, Environment = environment };
            IReadOnlyList<VariableChange> variables = await cards.BuildVariablesAsync(card, added, ct).ConfigureAwait(false);
            DeployVersion version = await files.AddAsync(card, project, environment,
                (folder, stop) => publisher.PublishAsync(new PublishRequest(item.Source, environment, folder, variables, new Waits(this, run)), run, stop), ct).ConfigureAwait(false);
            try
            {
                await cards.AddVersionAsync(boardId, card, added, version, ct).ConfigureAwait(false);
            }
            catch
            {
                await files.DeleteAsync(card, project, version.Id, CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            run.End(PublishState.Done, await CopyAsync(run, card, project, version).ConfigureAwait(false) ?? string.Empty);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            run.End(PublishState.Cancelled);
        }
        catch (DeployException ex)
        {
            run.End(PublishState.Failed, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Publishing the service {AppId} failed.", item.AppId);
            run.End(PublishState.Failed, "It could not be published because of an unexpected problem. The log of Maswadda says more.");
        }

        Changed?.Invoke(item.AppId);
    }

    private sealed class Waits(PublishRuns runs, PublishRun run) : IProgress<string?>
    {
        public void Report(string? value)
        {
            run.WaitsFor = value;
            runs.Changed?.Invoke(run.Item.AppId);
        }
    }

    /// <summary>The version is on the card already, so nothing here makes the publish a failed one.</summary>
    private async Task<string?> CopyAsync(PublishRun run, Guid card, Guid project, DeployVersion version)
    {
        try
        {
            return await cards!.CopyToFolderAsync(card, project, version, run, run.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (run.Token.IsCancellationRequested)
        {
            return "The copy to the publish folder was cancelled. The version is on the Deploy card.";
        }
    }

    private async Task RememberAsync(IReadOnlyList<PublishRun> runs, CancellationToken ct)
    {
        await _remembering.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Dictionary<Guid, string> all = await store.LoadAsync<Dictionary<Guid, string>>(Key, ct).ConfigureAwait(false) ?? [];
            foreach (PublishItem item in runs.Select(r => r.Item).Where(i => i.Environment is not null))
            {
                all[item.AppId] = item.Environment!;
            }

            await store.SaveAsync(Key, all, ct).ConfigureAwait(false);
        }
        finally
        {
            _remembering.Release();
        }
    }
}
