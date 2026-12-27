using Maswadda.Application.AgenticCode;
using Maswadda.Application.Automation;
using Maswadda.Application.Ports;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Elements;

/// <summary>
/// The jobs of the Agentic Code cards. They belong to the app and not to the window's view of a pad, so a job goes on while
/// another pad is open. It ends with the card, and with Maswadda. Used on the window's thread only.
/// </summary>
public sealed class AgenticCodeRuns(IIsolatedWorkspaceFactory workspaces, IValidationRunner tests, ICanvasItemRepository cards, ILogger<AgenticCodeRuns> logger, AgentRuns? agents = null) : IDisposable
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(3);

    private readonly Dictionary<Guid, AgenticCodeRun> _runs = [];
    private readonly CancellationTokenSource _closing = new();
    private bool _isWatching;

    /// <summary>The card got another run, or has none any more: the same card can be open in several windows.</summary>
    public event Action<Guid>? Changed;

    /// <summary>The card's last run since Maswadda started, or null.</summary>
    public AgenticCodeRun? Find(Guid card) => _runs.GetValueOrDefault(card);

    /// <summary>A new run for the card; the caller starts it. The one before is dropped.</summary>
    /// <param name="work">The cards and tasks it is for, and their pad; its end is then reported to <see cref="AgentRuns"/>.</param>
    public async Task<AgenticCodeRun> CreateAsync(Guid card, ICodeWorker worker, string folder, IAsyncDisposable? draft = null, (Guid Pad, IReadOnlyList<AgentWork> For)? work = null)
    {
        ObjectDisposedException.ThrowIf(_closing.IsCancellationRequested, this);
        await ForgetAsync(card);
        var run = new AgenticCodeRun(workspaces, tests, worker, folder, draft);
        _runs[card] = run;
        if (agents is not null && work is var (pad, cardsOfIt))
        {
            AgentRun started = agents.Begin(pad, worker.Name, cardsOfIt);
            run.Ended += (result, why) => agents.End(started, result, why);
        }

        Changed?.Invoke(card);
        if (!_isWatching)
        {
            _isWatching = true;
            _ = WatchAsync();
        }

        return run;
    }

    /// <summary>Ends the run with everything it started and removes its safe copy.</summary>
    public async Task ForgetAsync(Guid card)
    {
        if (_runs.Remove(card, out AgenticCodeRun? run))
        {
            Changed?.Invoke(card);
            await run.DiscardAsync();
        }
    }

    public void Dispose()
    {
        // The tabs close with the terminal, and the next start removes copies that are left.
        _closing.Cancel();
    }

    /// <summary>A worker must not go on unseen when its card, or the pad with it, was deleted.</summary>
    private async Task WatchAsync()
    {
        try
        {
            while (_runs.Values.Any(r => r.IsOpen))
            {
                await Task.Delay(CheckEvery, _closing.Token);
                foreach (Guid card in _runs.Where(r => r.Value.IsOpen).Select(r => r.Key).ToList())
                {
                    if (await Task.Run(() => cards.GetByIdAsync(card, _closing.Token)) is null)
                    {
                        await ForgetAsync(card);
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
            logger.LogWarning(ex, "Looking for the cards of running jobs failed.");
        }
        finally
        {
            _isWatching = false;
        }
    }
}
