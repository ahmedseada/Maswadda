namespace Maswadda.Application.Arena;

/// <summary>One A-versus-B comparison: two models' outputs for one input, shown without model names until voted.</summary>
public sealed class BlindMatchup
{
    internal BlindMatchup(ArenaInput input, ArenaOutput left, ArenaOutput right)
    {
        Input = input;
        Left = left;
        Right = right;
    }

    public ArenaInput Input { get; }

    /// <summary>The output shown as "A".</summary>
    public ArenaOutput Left { get; }

    /// <summary>The output shown as "B".</summary>
    public ArenaOutput Right { get; }

    /// <summary>The vote, once cast; model names are revealed from then on.</summary>
    public ArenaVote? Vote { get; internal set; }

    public bool IsRevealed => Vote is not null;
}

/// <summary>
/// Blind "A vs B" voting over a run (L4.10): every pair of models on every input both answered, in a shuffled order with
/// the sides shuffled too, so neither position nor name gives a model away. A matchup takes one vote; the names show
/// only after it.
/// </summary>
public sealed class ArenaBlindVoteSession
{
    private readonly List<BlindMatchup> _matchups;
    private readonly List<ArenaVote> _votes;

    /// <summary>Creates a session over <paramref name="run"/>; <paramref name="seed"/> fixes the shuffle (tests).</summary>
    public ArenaBlindVoteSession(ArenaRunRecord run, int? seed = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        Run = run;
        var random = seed is { } s ? new Random(s) : new Random();
        _votes = [.. run.Votes];

        var matchups = new List<BlindMatchup>();
        foreach (ArenaInput input in run.Inputs)
        {
            List<ArenaOutput> answered = [.. run.Models
                .Select(m => run.OutputFor(m.Id, input.Id))
                .Where(o => o is { Succeeded: true } && !string.IsNullOrWhiteSpace(o.Text))
                .Select(o => o!)];
            for (int i = 0; i < answered.Count; i++)
            {
                for (int j = i + 1; j < answered.Count; j++)
                {
                    bool swap = random.Next(2) == 1;
                    var matchup = new BlindMatchup(input, swap ? answered[j] : answered[i], swap ? answered[i] : answered[j]);
                    matchup.Vote = _votes.LastOrDefault(v => v.InputId == input.Id
                                                             && v.Involves(answered[i].ModelId)
                                                             && v.Involves(answered[j].ModelId));
                    matchups.Add(matchup);
                }
            }
        }

        // Fisher-Yates over the matchups, then the ones already voted go last.
        for (int i = matchups.Count - 1; i > 0; i--)
        {
            int k = random.Next(i + 1);
            (matchups[i], matchups[k]) = (matchups[k], matchups[i]);
        }

        _matchups = [.. matchups.OrderBy(m => m.IsRevealed)];
        CurrentIndex = _matchups.FindIndex(m => !m.IsRevealed);
        if (CurrentIndex < 0)
        {
            CurrentIndex = _matchups.Count == 0 ? -1 : 0;
        }
    }

    public ArenaRunRecord Run { get; }

    public IReadOnlyList<BlindMatchup> Matchups => _matchups;

    /// <summary>Every vote of the run (earlier ones included).</summary>
    public IReadOnlyList<ArenaVote> Votes => _votes;

    public int CurrentIndex { get; private set; }

    public BlindMatchup? Current => CurrentIndex >= 0 && CurrentIndex < _matchups.Count ? _matchups[CurrentIndex] : null;

    public int VotedCount => _matchups.Count(m => m.IsRevealed);

    public bool IsComplete => _matchups.Count > 0 && _matchups.All(m => m.IsRevealed);

    /// <summary>The run with this session's votes, ready to store.</summary>
    public ArenaRunRecord ToRecord() => Run with { Votes = [.. _votes] };

    /// <summary>Records <paramref name="choice"/> for the current matchup and reveals its names; false when it was already voted.</summary>
    public bool Vote(ArenaVoteChoice choice, DateTimeOffset at)
    {
        BlindMatchup? current = Current;
        if (current is null || current.IsRevealed)
        {
            return false;
        }

        var vote = new ArenaVote(current.Input.Id, current.Left.ModelId, current.Right.ModelId, choice, at);
        current.Vote = vote;
        _votes.Add(vote);
        return true;
    }

    /// <summary>Moves to the next matchup that has no vote yet (or the next one); false at the end.</summary>
    public bool MoveNext()
    {
        if (_matchups.Count == 0)
        {
            return false;
        }

        int next = _matchups.FindIndex(CurrentIndex + 1, m => !m.IsRevealed);
        if (next < 0)
        {
            next = _matchups.FindIndex(m => !m.IsRevealed);
        }

        if (next < 0 || next == CurrentIndex)
        {
            return false;
        }

        CurrentIndex = next;
        return true;
    }

    /// <summary>Wins, losses and ties of <paramref name="modelId"/> in <paramref name="votes"/> ("both bad" counts as neither).</summary>
    public static (int Wins, int Losses, int Ties) Tally(IEnumerable<ArenaVote> votes, string modelId)
    {
        ArgumentNullException.ThrowIfNull(votes);
        int wins = 0, losses = 0, ties = 0;
        foreach (ArenaVote vote in votes.Where(v => v.Involves(modelId)))
        {
            if (vote.Choice == ArenaVoteChoice.Tie)
            {
                ties++;
            }
            else if (string.Equals(vote.WinnerId, modelId, StringComparison.OrdinalIgnoreCase))
            {
                wins++;
            }
            else if (string.Equals(vote.LoserId, modelId, StringComparison.OrdinalIgnoreCase))
            {
                losses++;
            }
        }

        return (wins, losses, ties);
    }

    /// <summary>(wins + ties/2) / decided votes; null without any win, loss or tie.</summary>
    public static double? WinRate(int wins, int losses, int ties)
    {
        int total = wins + losses + ties;
        return total == 0 ? null : (wins + 0.5 * ties) / total;
    }
}
