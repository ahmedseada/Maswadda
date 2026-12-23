namespace Maswadda.Application.Arena;

/// <summary>A model's score in one run, for the leaderboard's history over time.</summary>
public sealed record ArenaHistoryPoint(Guid RunId, DateTimeOffset At, double? PrimaryMetric, int Wins, int Losses, int Ties);

/// <summary>One model's standing on a task across every stored run.</summary>
/// <param name="Rank">1 for the best.</param>
/// <param name="ModelId">The model's path.</param>
/// <param name="ModelName">Its display name.</param>
/// <param name="Runs">Runs it took part in.</param>
/// <param name="Answers">Inputs it answered without error.</param>
/// <param name="Failures">Inputs it failed on.</param>
/// <param name="Metrics">Each metric over all its scored answers (errors summed over reference lengths, as Idrak does).</param>
/// <param name="Wins">Blind votes won.</param>
/// <param name="Losses">Blind votes lost.</param>
/// <param name="Ties">Blind votes tied.</param>
/// <param name="MeanLatencyMs">Mean inference time per answer.</param>
/// <param name="MeanTokensPerSecond">Mean generation speed, when reported.</param>
/// <param name="PeakMemoryBytes">The highest peak memory seen.</param>
/// <param name="LastRun">When it last ran.</param>
/// <param name="History">Its score per run, oldest first.</param>
public sealed record ArenaLeaderboardRow(
    int Rank,
    string ModelId,
    string ModelName,
    int Runs,
    int Answers,
    int Failures,
    IReadOnlyDictionary<string, double> Metrics,
    int Wins,
    int Losses,
    int Ties,
    double? MeanLatencyMs,
    double? MeanTokensPerSecond,
    long? PeakMemoryBytes,
    DateTimeOffset LastRun,
    IReadOnlyList<ArenaHistoryPoint> History)
{
    public double? WinRate => ArenaBlindVoteSession.WinRate(Wins, Losses, Ties);

    /// <summary>Whether its primary score improved (+1), got worse (-1) or held (0) between its last two runs.</summary>
    public int Trend(bool lowerIsBetter)
    {
        List<double> scored = [.. History.Where(h => h.PrimaryMetric is not null).Select(h => h.PrimaryMetric!.Value)];
        if (scored.Count < 2)
        {
            return 0;
        }

        double delta = scored[^1] - scored[^2];
        if (Math.Abs(delta) < 1e-9)
        {
            return 0;
        }

        return (delta < 0) == lowerIsBetter ? 1 : -1;
    }
}

/// <summary>The per-task leaderboard over every stored run (L4.10).</summary>
public static class ArenaLeaderboard
{
    /// <summary>
    /// Ranks every model that ran <paramref name="task"/> in <paramref name="runs"/>: by the task's primary score when the
    /// model has one (direction-aware), then by blind-vote win rate, then by speed.
    /// </summary>
    public static IReadOnlyList<ArenaLeaderboardRow> Build(IEnumerable<ArenaRunRecord> runs, ArenaTaskKind task)
    {
        ArgumentNullException.ThrowIfNull(runs);
        List<ArenaRunRecord> taskRuns = [.. runs.Where(r => r.Task == task).OrderBy(r => r.CreatedAt)];
        string? primary = PrimaryMetricName(task, taskRuns);
        bool lowerIsBetter = primary is not null && (ArenaTaskCatalog.FindMetric(primary)?.LowerIsBetter ?? false);

        var rows = new List<ArenaLeaderboardRow>();
        foreach (IGrouping<string, (ArenaRunRecord Run, ArenaRunModel Model)> group in taskRuns
                     .SelectMany(r => r.Models.Select(m => (Run: r, Model: m)))
                     .GroupBy(x => x.Model.Id, StringComparer.OrdinalIgnoreCase))
        {
            string modelId = group.Key;
            var totals = new Dictionary<string, MetricScore>(StringComparer.OrdinalIgnoreCase);
            var history = new List<ArenaHistoryPoint>();
            int answers = 0, failures = 0, wins = 0, losses = 0, ties = 0;
            double latencySum = 0;
            int latencyCount = 0;
            double speedSum = 0;
            int speedCount = 0;
            long? peak = null;

            foreach ((ArenaRunRecord run, _) in group)
            {
                var runTotals = new Dictionary<string, MetricScore>(StringComparer.OrdinalIgnoreCase);
                foreach (ArenaOutput output in run.Outputs.Where(o => string.Equals(o.ModelId, modelId, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!output.Succeeded)
                    {
                        failures++;
                        continue;
                    }

                    answers++;
                    latencySum += output.LatencyMs;
                    latencyCount++;
                    if (output.TokensPerSecond is { } tps && tps > 0)
                    {
                        speedSum += tps;
                        speedCount++;
                    }

                    if (output.PeakMemoryBytes is { } bytes)
                    {
                        peak = Math.Max(peak ?? 0, bytes);
                    }

                    foreach ((string name, MetricScore score) in output.Metrics)
                    {
                        runTotals[name] = runTotals.TryGetValue(name, out MetricScore sum) ? sum + score : score;
                        totals[name] = totals.TryGetValue(name, out MetricScore all) ? all + score : score;
                    }
                }

                (int w, int l, int t) = ArenaBlindVoteSession.Tally(run.Votes, modelId);
                wins += w;
                losses += l;
                ties += t;
                double? runPrimary = primary is not null && runTotals.TryGetValue(primary, out MetricScore p) ? p.Value : null;
                history.Add(new ArenaHistoryPoint(run.Id, run.CreatedAt, runPrimary, w, l, t));
            }

            ArenaRunModel latest = group.Last().Model;
            rows.Add(new ArenaLeaderboardRow(
                0,
                modelId,
                latest.Name,
                group.Select(x => x.Run.Id).Distinct().Count(),
                answers,
                failures,
                totals.ToDictionary(kv => kv.Key, kv => kv.Value.Value, StringComparer.OrdinalIgnoreCase),
                wins,
                losses,
                ties,
                latencyCount > 0 ? latencySum / latencyCount : null,
                speedCount > 0 ? speedSum / speedCount : null,
                peak,
                group.Max(x => x.Run.CreatedAt),
                history));
        }

        IEnumerable<ArenaLeaderboardRow> ordered = rows
            .OrderBy(r => primary is not null && r.Metrics.ContainsKey(primary) ? 0 : 1)
            .ThenBy(r => primary is not null && r.Metrics.TryGetValue(primary, out double v) ? (lowerIsBetter ? v : -v) : 0)
            .ThenByDescending(r => r.WinRate ?? -1)
            .ThenBy(r => r.MeanLatencyMs ?? double.MaxValue)
            .ThenBy(r => r.ModelName, StringComparer.OrdinalIgnoreCase);

        return [.. ordered.Select((r, i) => r with { Rank = i + 1 })];
    }

    /// <summary>
    /// The score <paramref name="task"/> is ranked by: the task's own primary metric, or (for chat) word F1 when any
    /// output was scored against a reference; null when only votes can rank it.
    /// </summary>
    public static string? PrimaryMetricName(ArenaTaskKind task, IEnumerable<ArenaRunRecord> runs)
    {
        if (ArenaTaskCatalog.Get(task).PrimaryMetric is { } metric)
        {
            return metric.Name;
        }

        return runs.SelectMany(r => r.Outputs).Any(o => o.Metrics.ContainsKey(ArenaMetricNames.WordF1))
            ? ArenaMetricNames.WordF1
            : null;
    }
}
