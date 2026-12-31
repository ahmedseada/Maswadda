namespace Maswadda.DeployHost;

/// <summary>What a deploy works with.</summary>
internal sealed record DeployTouch(Guid Project, IReadOnlyList<(string Site, string Path)> Places, IReadOnlyList<string> Pools)
{
    /// <summary>The same project, a pool that both use, or one app inside the other: a change of one begins the other anew.</summary>
    public bool Meets(DeployTouch other) => Project == other.Project
        || Pools.Any(p => other.Pools.Any(o => Names.Same(p, o)))
        || Places.Any(p => other.Places.Any(o => Names.Same(p.Site, o.Site) && (IsIn(p.Path, o.Path) || IsIn(o.Path, p.Path))));

    private static bool IsIn(string inner, string outer) => (inner.TrimEnd('/') + "/").StartsWith(outer.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Who may change IIS. One at a time, in the order in which they came, because each reads IIS, changes it and can take it back. A deploy
/// that only waits for the first answer of its app lets those go on that have nothing to do with it.
/// </summary>
internal sealed class Turns
{
    private readonly Lock _gate = new();
    private readonly List<Turn> _line = [];
    private readonly List<Turn> _resting = [];
    private Turn? _now;

    /// <param name="touch">Null for a change that waits until every deploy is over.</param>
    public async Task<Turn> EnterAsync(DeployTouch? touch, CancellationToken ct)
    {
        var turn = new Turn(this, touch);
        Task mine = StandInLine(turn, first: false);
        try
        {
            await mine.WaitAsync(ct).ConfigureAwait(false);
            return turn;
        }
        catch
        {
            turn.Dispose();
            throw;
        }
    }

    internal void Rest(Turn turn)
    {
        lock (_gate)
        {
            if (_now == turn)
            {
                _now = null;
                _resting.Add(turn);
                Next();
            }
        }
    }

    internal Task TakeAgainAsync(Turn turn)
    {
        lock (_gate)
        {
            return _resting.Remove(turn) ? StandInLine(turn, first: true) : Task.CompletedTask;
        }
    }

    internal void Leave(Turn turn)
    {
        lock (_gate)
        {
            _line.Remove(turn);
            _resting.Remove(turn);
            if (_now == turn)
            {
                _now = null;
            }

            Next();
        }
    }

    private Task StandInLine(Turn turn, bool first)
    {
        lock (_gate)
        {
            turn.Come = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _line.Insert(first ? 0 : _line.Count, turn);
            Next();
            return turn.Come.Task;
        }
    }

    private void Next()
    {
        if (_now is not null)
        {
            return;
        }

        // Nobody overtakes one that it meets, so a change that waits for all of them gets its turn.
        for (int i = 0; i < _line.Count; i++)
        {
            Turn turn = _line[i];
            if (!_resting.Concat(_line.Take(i)).Any(o => Meet(o, turn)))
            {
                _now = turn;
                _line.RemoveAt(i);
                turn.Come.SetResult();
                return;
            }
        }
    }

    private static bool Meet(Turn a, Turn b) => a.Touch is null || b.Touch is null || a.Touch.Meets(b.Touch);
}

/// <summary>The right to change IIS, until it is disposed.</summary>
internal sealed class Turn(Turns turns, DeployTouch? touch) : IDisposable
{
    public DeployTouch? Touch => touch;

    internal TaskCompletionSource Come { get; set; } = null!;

    /// <summary>Until <see cref="TakeAgainAsync"/> it changes nothing.</summary>
    public void LetOthers() => turns.Rest(this);

    /// <summary>Waits only for the change that runs now.</summary>
    public Task TakeAgainAsync() => turns.TakeAgainAsync(this);

    public void Dispose() => turns.Leave(this);
}
