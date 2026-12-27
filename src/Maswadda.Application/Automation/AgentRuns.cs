using System.Text.Json.Serialization;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.Application.Automation;

/// <summary>How the run of an agent ended, as far as Maswadda knows it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AgentResult>))]
public enum AgentResult
{
    /// <summary>It ended, and Maswadda cannot tell how. That never counts as finished work.</summary>
    Unknown = 0,

    Good,
    Failed,
    Stopped
}

/// <summary>An open task as it was given to an agent. Rows have no ids, so the text and how often it was there tell it apart.</summary>
/// <param name="Sent">Open rows with this text that were given.</param>
/// <param name="Open">Open rows with this text in the list at that time.</param>
/// <param name="All">Rows with this text in the list at that time, ticked ones too.</param>
public sealed record AgentTask(string Text, int Sent, int Open, int All);

/// <summary>A card a run was started for, with the open tasks of it that were given; none for a card without tasks.</summary>
public sealed record AgentWork(Guid CardId, IReadOnlyList<AgentTask> Tasks)
{
    public static AgentWork On(Guid cardId) => new(cardId, []);

    /// <param name="list">All rows of the list as they are now.</param>
    /// <param name="given">Which of them the agent gets.</param>
    public static AgentWork On(Guid cardId, IReadOnlyList<TaskListRow> list, Func<TaskListRow, bool>? given = null) => new(cardId,
    [
        .. list.Where(r => r.Text.Trim().Length > 0).GroupBy(r => r.Text.Trim())
            .Select(g => new AgentTask(g.Key, g.Count(r => !r.IsDone && given?.Invoke(r) != false), g.Count(r => !r.IsDone), g.Count()))
            .Where(t => t.Sent > 0)
    ]);

    /// <summary>
    /// Ticks the given tasks in <paramref name="text"/> that are certainly the same rows. A row that was edited or deleted is not
    /// found, and one of several with the same text cannot be told from the others.
    /// </summary>
    /// <param name="row">Only this task; null for all.</param>
    /// <returns>The new text, how many were ticked, how many were ticked already, and how many were left because they cannot be told.</returns>
    public (string Text, int Ticked, int Done, int Left) Tick(string? text, string? row = null)
    {
        string next = text ?? string.Empty;
        IReadOnlyList<TaskListRow> rows = TaskListText.Parse(next);
        (int ticked, int done, int left) = (0, 0, 0);
        foreach (AgentTask task in Tasks.Where(t => row is null || t.Text == row))
        {
            List<TaskListRow> same = [.. rows.Where(r => r.Text.Trim() == task.Text)];
            List<TaskListRow> open = [.. same.Where(r => !r.IsDone)];
            if (task.Sent != task.Open || same.Count != task.All || open.Count > task.Open)
            {
                left += task.Sent;
                continue;
            }

            foreach (TaskListRow found in open)
            {
                next = TaskListText.SetRowDone(next, found.RowIndex, done: true);
            }

            ticked += open.Count;
            done += task.Sent - open.Count;
        }

        return (next, ticked, done, left);
    }
}

/// <summary>A run of an agent that Maswadda started, and what it was started for.</summary>
/// <param name="Agent">Its name, for example "Claude Code".</param>
public sealed record AgentRun(Guid Id, Guid PadId, string Agent, IReadOnlyList<AgentWork> For)
{
    public AgentWork? WorkOn(Guid cardId) => For.FirstOrDefault(w => w.CardId == cardId);
}

/// <summary>The end of a run.</summary>
/// <param name="Why">A short reason for the user, or null.</param>
public sealed record AgentRunEnd(AgentRun Run, AgentResult Result, string? Why)
{
    public string Title => Result switch
    {
        AgentResult.Good => $"{Run.Agent} finished",
        AgentResult.Failed => $"{Run.Agent} failed",
        AgentResult.Stopped => $"{Run.Agent} was stopped",
        _ => $"{Run.Agent} ended, and Maswadda can't tell how"
    };
}

/// <summary>
/// The runs of agents that Maswadda started and that have not ended. Whoever starts one says what it is for, and says how it ended
/// only when that is known: from a process, from the user's Apply or Discard, or from an answer; never from silence or from words on
/// a screen. The open runs are stored, so that a run that was cut off by the end of Maswadda ends as stopped at the next start.
/// </summary>
public sealed class AgentRuns(IUiStateStore? store = null)
{
    public const string StateKey = "agent-runs";

    private readonly Dictionary<Guid, AgentRun> _open = [];
    private readonly object _gate = new();
    private readonly SemaphoreSlim _saving = new(1, 1);
    private IReadOnlyList<AgentRun> _cutOff = [];
    private bool _isLoaded;

    /// <summary>Raised on the thread that reported the end; it must only hand over.</summary>
    public event Action<AgentRunEnd>? Ended;

    public IReadOnlyList<AgentRun> Open
    {
        get
        {
            lock (_gate)
            {
                return [.. _open.Values];
            }
        }
    }

    /// <summary>Storing the open runs, for tests.</summary>
    public Task Saving { get; private set; } = Task.CompletedTask;

    public AgentRun Begin(Guid padId, string agent, IReadOnlyList<AgentWork> work)
    {
        var run = new AgentRun(Guid.NewGuid(), padId, agent, work);
        lock (_gate)
        {
            _open[run.Id] = run;
        }

        Save();
        return run;
    }

    /// <summary>The run is over. Only the first call for a run counts.</summary>
    public void End(AgentRun run, AgentResult result, string? why = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        lock (_gate)
        {
            if (!_open.Remove(run.Id))
            {
                return;
            }
        }

        Save();
        Ended?.Invoke(new AgentRunEnd(run, result, why));
    }

    /// <summary>Reports the runs that were open when Maswadda ended the last time. Call it once, when somebody listens.</summary>
    public async Task ReportCutOffAsync()
    {
        await _saving.WaitAsync().ConfigureAwait(false);
        try
        {
            await LoadAsync().ConfigureAwait(false);
        }
        finally
        {
            _saving.Release();
        }

        IReadOnlyList<AgentRun> cutOff = Interlocked.Exchange(ref _cutOff, []);
        if (cutOff.Count == 0)
        {
            return;
        }

        Save();
        foreach (AgentRun run in cutOff)
        {
            Ended?.Invoke(new AgentRunEnd(run, AgentResult.Stopped, "Maswadda was closed while it worked."));
        }
    }

    private void Save() => Saving = store is null ? Task.CompletedTask : Task.Run(SaveAsync);

    private async Task SaveAsync()
    {
        await _saving.WaitAsync().ConfigureAwait(false);
        try
        {
            await LoadAsync().ConfigureAwait(false); // what the last start left must not be written over before it was reported
            await store!.SaveAsync(StateKey, new State([.. _cutOff, .. Open])).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The runs hold in memory, and the next change writes them again.
        }
        finally
        {
            _saving.Release();
        }
    }

    private async Task LoadAsync()
    {
        if (_isLoaded || store is null)
        {
            return;
        }

        State? state = await store.LoadAsync<State>(StateKey).ConfigureAwait(false);
        _cutOff = state?.Runs ?? [];
        _isLoaded = true;
    }

    private sealed record State(IReadOnlyList<AgentRun> Runs);
}
