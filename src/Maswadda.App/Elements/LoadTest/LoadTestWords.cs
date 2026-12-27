using System.Globalization;
using System.Windows.Input;
using Maswadda.App.Actions;
using Maswadda.Application.Elements;
using Maswadda.Application.LoadTests;
using Maswadda.Infrastructure.LoadTests;

namespace Maswadda.App.Elements;

/// <summary>One number with its name.</summary>
public sealed record LoadStat(string Label, string Value, string Tip);

/// <summary>One line of the table; <paramref name="IsBad"/> marks where it broke.</summary>
public sealed record LoadTableRow(string Name, string Typical, string High, string PerSecond, string Failed, bool IsBad = false);

/// <summary>What a Load Test card says about its numbers.</summary>
internal static class LoadTestWords
{
    public static string Limits(LoadPlan plan)
    {
        string what = plan.IsCommand || plan.IsChain ? "runs" : "requests";
        string sent = plan.IsChain ? $", up to {plan.MostSent:N0} requests" : string.Empty;
        string text = plan.Mode switch
        {
            LoadMode.Load => $"{plan.Requests:N0} {what}{sent} · {plan.AtOnce} at once",
            LoadMode.Stress => $"Up to {plan.AtOnce} at once · {plan.Total:N0} {what}{(plan.IsChain ? sent : " at most")}",
            _ => $"{plan.Runs} times {plan.Requests:N0} {what}{sent} · {plan.AtOnce} at once"
        };
        return $"{text} · {Time(plan.Limit)} at most";
    }

    /// <summary>Of a chain both numbers: the runs that are done, and the requests that went out.</summary>
    public static string HowFar(LoadView view, LoadPlan plan) =>
        plan.IsChain ? $"{view.Done:N0} of {plan.Total:N0} runs, {view.Sent:N0} requests" : $"{view.Sent:N0} of {plan.Total:N0}";

    public static IReadOnlyList<ActionDescriptor> LimitChoices(LoadTestElementData data, bool isCommand, bool isChain, Func<Func<LoadTestElementData, LoadTestElementData>, ICommand> set)
    {
        int[] together = isCommand ? [1, 2, 4, 8, 16, LoadPlan.MaxCommandsAtOnce] : [1, 5, 10, 25, 50, 100, LoadPlan.MaxAtOnce];
        List<ActionDescriptor> choices = [];
        if (data.Mode == LoadMode.Stress)
        {
            choices.Add(Choice("upTo", "Up To", together[2..], data.UpTo, n => $"{n} at once", n => d => d with { UpTo = n }));
        }
        else
        {
            int[] counts = isCommand ? [10, 20, 50, 100, 500, LoadPlan.MaxCommands] : [10, 50, 100, 500, 1_000, 5_000, LoadPlan.MaxRequests];
            choices.Add(Choice("requests", isCommand ? "Runs of the Command" : isChain ? "Runs of the Chain" : "Requests", counts, data.Requests, n => n.ToString("N0", CultureInfo.InvariantCulture), n => d => d with { Requests = n }));
            choices.Add(Choice("atOnce", "At Once", together, data.AtOnce, n => $"{n}", n => d => d with { AtOnce = n }));
        }

        if (data.Mode == LoadMode.Benchmark)
        {
            choices.Add(Choice("runs", "Repeat", [LoadComparison.MinRuns, 10, LoadComparison.MaxRuns], data.Runs, n => $"{n} times", n => d => d with { Runs = n }));
        }

        choices.Add(Choice("seconds", "Time", [10, 30, 60, 120, LoadPlan.MaxSeconds], data.Seconds, n => $"{Time(TimeSpan.FromSeconds(n))} at most", n => d => d with { Seconds = n }));
        return choices;

        ActionDescriptor Choice(string id, string label, int[] values, int now, Func<int, string> name, Func<int, Func<LoadTestElementData, LoadTestElementData>> change) => new($"load.limit.{id}", label)
        {
            Children = [.. values.Select(v => new ActionDescriptor($"load.limit.{id}.{v}", name(v), set(change(v))) { IsChecked = v == now })]
        };
    }

    public static (string Title, string Message) Question(IReadOnlyList<LoadTarget> targets, LoadPlan plan)
    {
        List<LoadTarget> far = [.. targets.Where(t => !t.IsLocal)];
        int each = plan.Total / targets.Count;
        int number = -1;
        List<string> lines = [];
        if (far.Count > 0)
        {
            lines.Add("This is not this PC. Such a test can slow a server down or take it down for everybody who uses it. Run it only against your own server, or when its owner agreed.\n");
        }

        foreach (LoadTarget target in targets)
        {
            number++;
            if (target.IsLocal && target.Method != "DELETE")
            {
                continue;
            }

            if (target.Chain is { } chain)
            {
                lines.Add($"The chain: up to {each:N0} runs, {plan.AtOnce} at once, with up to {plan.MostSentTo(number):N0} requests in all.");
                lines.AddRange(chain.Servers.Select(s => $"• {s}"));
                if (chain.HasServerFromAnswer)
                {
                    lines.Add("One of its addresses comes from an earlier answer. In a test it goes only to this PC and to the servers named here.");
                }

                if (chain.Sends.Count > 0)
                {
                    lines.Add($"Goes along: {string.Join(", ", chain.Sends)}.");
                }
            }
            else
            {
                lines.Add($"{target.Host}: up to {each:N0} {target.Method} requests, {plan.AtOnce} at once");
            }

            if (target.Method == "DELETE")
            {
                lines.Add("DELETE removes something on that server, each time.");
            }

            if (target.SecretNames.Count > 0)
            {
                lines.Add($"The secret {string.Join(", ", target.SecretNames.Select(n => "{{" + n + "}}"))} goes along.");
            }
        }

        lines.Add($"It ends after {Time(plan.Limit)} at the latest. Maswadda asks this each time.");
        string to = targets.Count > 1 || targets[0].Chain is { Servers.Count: not 1 } ? string.Empty : $" to {HostOnly(targets[0].Host!)}";
        return ($"Send up to {plan.MostSent:N0} requests{to}?", string.Join("\n", lines));
    }

    public static LoadResult ResultOf(LoadOutcome outcome, string mark, DateTimeOffset now) => new(now, mark, outcome.End, outcome.Numbers)
    {
        Steps = outcome.Steps,
        Runs = outcome.Runs.Count > 0 ? outcome.Runs[0].Typical : [],
        OtherNumbers = outcome.Runs.Count > 1 ? outcome.Runs[1].Numbers : null,
        OtherRuns = outcome.Runs.Count > 1 ? outcome.Runs[1].Typical : []
    };

    /// <param name="names">Of the two targets of a comparison.</param>
    public static string Verdict(LoadTestElementCore core, (string First, string Second)? names, bool isChain = false)
    {
        LoadResult last = core.LastResult!;
        string text = core.Mode() switch
        {
            LoadMode.Load => last.Numbers.Failed == 0 ? $"All {last.Numbers.Count:N0}{(isChain ? " runs" : string.Empty)} were good." : Failed(last.Numbers) + ".",
            LoadMode.Stress => Stress(last),
            _ => Benchmark(core, last, names)
        };
        string end = last.End switch
        {
            LoadEnd.Stopped => " You stopped it before the end.",
            LoadEnd.TimeLimit => " It reached the time limit before the end.",
            LoadEnd.RequestLimit when isChain => " It ended when all the requests it may send were sent; a redirect counts as a request too.",
            LoadEnd.RequestLimit => " The address redirects, and each redirect counts as a request, so fewer were measured. Give the final address.",
            _ => string.Empty
        };
        return text + end;
    }

    private static LoadMode Mode(this LoadTestElementCore core) => core.Data.Mode;

    private static string Stress(LoadResult last)
    {
        if (last.Steps.Count == 0)
        {
            return string.Empty;
        }

        (LoadBreak why, int good) = LoadStress.Judge(last.Steps);
        LoadStep broken = last.Steps[Math.Min(last.Steps.Count - 1, last.Steps.TakeWhile(s => s.AtOnce <= good).Count())];
        string upTo = good == 0 ? string.Empty : $"Good up to {good} at once. ";
        return why switch
        {
            LoadBreak.Failed when broken.Numbers.Count == 0 => $"{upTo}With {broken.AtOnce} at once there was no answer in time.",
            LoadBreak.Failed => $"{upTo}With {broken.AtOnce} at once {Failed(broken.Numbers)}.",
            LoadBreak.Slow => $"{upTo}With {broken.AtOnce} at once it took {Times(broken.Numbers.Typical / last.Steps[0].Numbers.Typical)} as long as alone.",
            _ when last.End == LoadEnd.Finished => $"Good up to {good} at once, the most that was tried.",
            _ => upTo.TrimEnd()
        };
    }

    private static string Benchmark(LoadTestElementCore core, LoadResult last, (string First, string Second)? names)
    {
        List<string> parts = [];
        if (last.OtherNumbers is not null)
        {
            (string first, string second) = names ?? ("The first", "the second");
            parts.Add(core.Comparison switch
            {
                null => "Not enough whole runs to compare.",
                { Verdict: LoadVerdict.Same } => "Too close to tell apart.",
                { } c => $"“{Short(second)}” is {Difference(c)} than “{Short(first)}”."
            });
        }
        else
        {
            parts.Add(core.Comparison switch
            {
                { Verdict: LoadVerdict.Same } => "Too close to the run before to tell apart.",
                { } c => $"{char.ToUpperInvariant(Difference(c)[0])}{Difference(c)[1..]} than the run before.",
                null when last.Runs.Count < LoadComparison.MinRuns => "Not enough whole runs to compare.",
                null when core.Data.Before is { } before && before.Mark != last.Mark => "Not compared with the run before: what is measured or the numbers of requests changed.",
                null => "The next run is compared with this one."
            });
        }

        parts.AddRange(new[] { last.Numbers, last.OtherNumbers }.Where(n => n is { Failed: > 0 }).Select(n => Failed(n!) + "."));
        return string.Join(" ", parts);
    }

    /// <summary>Tells what the percent is of: "35 % faster" can be read in two ways.</summary>
    private static string Difference(LoadComparison c)
    {
        double percent = Math.Abs(c.Factor - 1) * 100;
        string size = percent.ToString(percent < 10 ? "0.0" : "0", CultureInfo.InvariantCulture);
        return c.Verdict == LoadVerdict.Faster ? $"faster: {size} % less time" : $"slower: {size} % more time";
    }

    private static string Failed(LoadNumbers numbers) =>
        $"{numbers.Failed:N0} of {numbers.Count:N0} failed: {string.Join(", ", numbers.Reasons.Select(r => numbers.Reasons.Count == 1 ? r.Reason : $"{r.Reason} ({r.Count:N0})"))}";

    public static IReadOnlyList<LoadStat> Stats(LoadNumbers n) =>
    [
        new("Typical", TimeOf(n, n.Typical), "Half of the good answers were faster (median)"),
        new("95 %", TimeOf(n, n.High), "95 of 100 good answers were at least this fast"),
        new("Slowest", TimeOf(n, n.Slowest), "The slowest good answer"),
        new("Each second", Rate(n.PerSecond), $"{n.Count:N0} in {Seconds(n.Seconds)}")
    ];

    public static IReadOnlyList<LoadTableRow> Table(LoadTestElementCore core, (string First, string Second)? names)
    {
        LoadResult last = core.LastResult!;
        if (core.Data.Mode == LoadMode.Stress)
        {
            return [.. last.Steps.Select(s => Row($"{s.AtOnce}", s.Numbers, s.Numbers.Typical, LoadStress.Judge(last.Steps[0], s) != LoadBreak.None))];
        }

        // The middle of the runs is what is compared, so it is what stands there.
        List<LoadTableRow> rows = [Row(names?.First ?? "This run", last.Numbers, Middle(last.Runs, last.Numbers))];
        if (last.OtherNumbers is { } other)
        {
            rows.Add(Row(names?.Second ?? "The other", other, Middle(last.OtherRuns, other)));
        }
        else if (core.Data.Before is { } before && before.Mark == last.Mark)
        {
            rows.Add(Row("Before", before.Numbers, Middle(before.Runs, before.Numbers)));
        }

        return rows;

        static double Middle(IReadOnlyList<double> runs, LoadNumbers n) => runs.Count == 0 ? n.Typical : LoadNumbers.Median([.. runs.Order()]);

        static LoadTableRow Row(string name, LoadNumbers n, double typical, bool isBad = false) =>
            new(name, TimeOf(n, typical), TimeOf(n, n.High), Rate(n.PerSecond), n.Failed == 0 ? "0" : n.Failed.ToString("N0", CultureInfo.InvariantCulture), isBad);
    }

    public static string Copy(LoadTestElementViewModel card)
    {
        List<string> lines = [card.Verdict];
        lines.AddRange(card.Stats.Select(s => $"{s.Label}: {s.Value}"));
        if (card.HasTable)
        {
            lines.Add($"{(card.Mode == LoadMode.Stress ? "At once" : string.Empty)}\tTypical\t95 %\tEach second\tFailed");
            lines.AddRange(card.Table.Select(r => $"{r.Name}\t{r.Typical}\t{r.High}\t{r.PerSecond}\t{r.Failed}"));
        }

        return string.Join(Environment.NewLine, lines);
    }

    public static string Milliseconds(double ms) => ms switch
    {
        < 10 => string.Create(CultureInfo.InvariantCulture, $"{ms:0.00} ms"),
        < 100 => string.Create(CultureInfo.InvariantCulture, $"{ms:0.0} ms"),
        < 1000 => string.Create(CultureInfo.InvariantCulture, $"{ms:0} ms"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{ms / 1000:0.00} s")
    };

    public static string Seconds(double seconds) => string.Create(CultureInfo.InvariantCulture, $"{seconds:0.0} s");

    public static string Time(TimeSpan time) => time.TotalSeconds < 60 || time.Seconds != 0 ? $"{time.TotalSeconds:0} s" : $"{time.TotalMinutes:0} min";

    private static string TimeOf(LoadNumbers n, double ms) => n.Good == 0 ? "–" : Milliseconds(ms);

    private static string Rate(double perSecond) => perSecond.ToString(perSecond < 100 ? "0.0" : "N0", CultureInfo.InvariantCulture);

    private static string Times(double factor) => string.Create(CultureInfo.InvariantCulture, $"{factor:0.0} times");

    private static string Short(string name) => name.Length <= 40 ? name : $"{name[..39]}…";

    private static string HostOnly(string server) => server.Split("://", 2)[^1];
}
