using System.Globalization;
using System.Text;
using Maswadda.Application.Services.Extras;

namespace Maswadda.Application.Arena;

/// <summary>Arena results as Markdown tables, for the clipboard or a board card (L4.10).</summary>
public static class ArenaMarkdownExporter
{
    private const int OutputCellChars = 160;

    /// <summary>A run: a summary table per model, then each input's outputs side by side.</summary>
    public static string ToMarkdown(ArenaRunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArenaTaskInfo task = ArenaTaskCatalog.Get(run.Task);
        List<string> metricNames = MetricNames(run);
        var sb = new StringBuilder();

        sb.Append("## Model arena: ").Append(task.DisplayName).Append('\n').Append('\n');
        sb.Append("*").Append(run.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)).Append(" · ")
            .Append(run.Inputs.Count).Append(run.Inputs.Count == 1 ? " input" : " inputs").Append(" · max ")
            .Append(run.Settings.MaxTokens).Append(" tokens · temperature ")
            .Append(run.Settings.Temperature.ToString("0.##", CultureInfo.InvariantCulture)).Append(" · ")
            .Append(run.ScheduleSummary.TrimEnd('.')).Append(run.WasCancelled ? " · cancelled" : string.Empty).Append("*\n\n");

        sb.Append("| Model | Device |");
        foreach (string name in metricNames)
        {
            sb.Append(' ').Append(MetricHeader(name)).Append(" |");
        }

        sb.Append(" Latency | Tokens/s | Peak memory | Votes (W-L-T) |\n|---|---|");
        sb.Append(string.Concat(Enumerable.Repeat("---|", metricNames.Count + 4))).Append('\n');

        foreach (ArenaRunModel model in run.Models)
        {
            List<ArenaOutput> outputs = [.. run.Outputs.Where(o => string.Equals(o.ModelId, model.Id, StringComparison.OrdinalIgnoreCase))];
            List<ArenaOutput> ok = [.. outputs.Where(o => o.Succeeded)];
            sb.Append("| ").Append(Cell(model.Name)).Append(" | ").Append(Cell(ok.FirstOrDefault()?.Device ?? outputs.FirstOrDefault()?.Device ?? "—")).Append(" |");
            foreach (string name in metricNames)
            {
                MetricScore? total = Sum(ok, name);
                sb.Append(' ').Append(total is { } t ? Format(t.Value) : "—").Append(" |");
            }

            (int w, int l, int t2) = ArenaBlindVoteSession.Tally(run.Votes, model.Id);
            sb.Append(' ').Append(ok.Count > 0 ? FormatMs(ok.Average(o => o.LatencyMs)) : "—")
                .Append(" | ").Append(ok.Any(o => o.TokensPerSecond > 0) ? ok.Where(o => o.TokensPerSecond > 0).Average(o => o.TokensPerSecond!.Value).ToString("0.0", CultureInfo.InvariantCulture) : "—")
                .Append(" | ").Append(ok.Any(o => o.PeakMemoryBytes is not null) ? ModelFitRules.FormatBytes(ok.Max(o => o.PeakMemoryBytes ?? 0)) : "—")
                .Append(" | ").Append(w + l + t2 > 0 ? $"{w}-{l}-{t2}" : "—")
                .Append(outputs.Count > ok.Count ? $" ({outputs.Count - ok.Count} failed)" : string.Empty)
                .Append(" |\n");
        }

        sb.Append("\n### Outputs\n");
        int index = 1;
        foreach (ArenaInput input in run.Inputs)
        {
            sb.Append("\n**").Append(index++).Append(". ").Append(Inline(input.Title)).Append("**");
            if (input.HasReference)
            {
                sb.Append(" — reference: ").Append(Inline(Shorten(input.Reference!, OutputCellChars)));
            }

            sb.Append("\n\n| Model | Output |");
            foreach (string name in metricNames)
            {
                sb.Append(' ').Append(MetricHeader(name)).Append(" |");
            }

            sb.Append("\n|---|---|").Append(string.Concat(Enumerable.Repeat("---|", metricNames.Count))).Append('\n');
            foreach (ArenaRunModel model in run.Models)
            {
                ArenaOutput? output = run.OutputFor(model.Id, input.Id);
                string text = output is null ? "—" : output.Succeeded ? Shorten(output.Text, OutputCellChars) : $"failed: {output.Error}";
                sb.Append("| ").Append(Cell(model.Name)).Append(" | ").Append(Cell(text)).Append(" |");
                foreach (string name in metricNames)
                {
                    sb.Append(' ').Append(output is not null && output.Metrics.TryGetValue(name, out MetricScore s) ? Format(s.Value) : "—").Append(" |");
                }

                sb.Append('\n');
            }
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    /// <summary>A task's leaderboard.</summary>
    public static string LeaderboardToMarkdown(ArenaTaskKind task, IReadOnlyList<ArenaLeaderboardRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArenaTaskInfo info = ArenaTaskCatalog.Get(task);
        List<string> metricNames = [.. rows.SelectMany(r => r.Metrics.Keys).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => Order(info, n))];
        var sb = new StringBuilder();
        sb.Append("## Model arena leaderboard: ").Append(info.DisplayName).Append("\n\n| # | Model | Runs |");
        foreach (string name in metricNames)
        {
            sb.Append(' ').Append(MetricHeader(name)).Append(" |");
        }

        sb.Append(" Win rate | Latency | Tokens/s | Last run |\n|---|---|---|")
            .Append(string.Concat(Enumerable.Repeat("---|", metricNames.Count + 4))).Append('\n');
        foreach (ArenaLeaderboardRow row in rows)
        {
            sb.Append("| ").Append(row.Rank).Append(" | ").Append(Cell(row.ModelName)).Append(" | ").Append(row.Runs).Append(" |");
            foreach (string name in metricNames)
            {
                sb.Append(' ').Append(row.Metrics.TryGetValue(name, out double v) ? Format(v) : "—").Append(" |");
            }

            sb.Append(' ').Append(row.WinRate is { } rate ? rate.ToString("P0", CultureInfo.InvariantCulture) : "—")
                .Append(" | ").Append(row.MeanLatencyMs is { } ms ? FormatMs(ms) : "—")
                .Append(" | ").Append(row.MeanTokensPerSecond is { } tps ? tps.ToString("0.0", CultureInfo.InvariantCulture) : "—")
                .Append(" | ").Append(row.LastRun.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(" |\n");
        }

        return sb.ToString();
    }

    /// <summary>The metrics present in <paramref name="run"/>, in the task's order.</summary>
    public static List<string> MetricNames(ArenaRunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArenaTaskInfo info = ArenaTaskCatalog.Get(run.Task);
        return [.. run.Outputs.SelectMany(o => o.Metrics.Keys).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => Order(info, n))];
    }

    public static string MetricHeader(string name)
    {
        ArenaMetricInfo? info = ArenaTaskCatalog.FindMetric(name);
        return info is null ? name : $"{info.Label} {info.Arrow}";
    }

    public static string Format(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    public static string FormatMs(double ms) => ms >= 1000
        ? (ms / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s"
        : ms.ToString("0", CultureInfo.InvariantCulture) + " ms";

    private static int Order(ArenaTaskInfo info, string name)
    {
        int at = info.Metrics.ToList().FindIndex(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
        return at < 0 ? 100 : at;
    }

    private static MetricScore? Sum(IEnumerable<ArenaOutput> outputs, string name)
    {
        MetricScore? total = null;
        foreach (ArenaOutput output in outputs)
        {
            if (output.Metrics.TryGetValue(name, out MetricScore score))
            {
                total = total is { } t ? t + score : score;
            }
        }

        return total;
    }

    private static string Shorten(string text, int max)
    {
        string flat = text.Trim();
        return flat.Length <= max ? flat : flat[..max].TrimEnd() + "…";
    }

    private static string Inline(string text) => text.Replace("\r", " ").Replace("\n", " ").Trim();

    private static string Cell(string text) => Inline(text).Replace("|", "\\|");
}
