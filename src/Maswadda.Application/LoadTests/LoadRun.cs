using System.Diagnostics;

namespace Maswadda.Application.LoadTests;

/// <summary>Counts every request that goes out, those after a redirect too, so that a test never sends more than was said.</summary>
public sealed class LoadBudget(int most)
{
    private int _taken;

    public int Taken => Math.Min(Volatile.Read(ref _taken), most);

    /// <summary>True when one more may go out. Ask before each.</summary>
    public bool Take() => Interlocked.Increment(ref _taken) <= most;
}

/// <summary>What became of one request, or of one whole run of a chain.</summary>
/// <param name="Milliseconds">From the start to the last byte, or to the end of the program or the chain.</param>
/// <param name="Failure">Null when it was good; else a short reason of Maswadda's own.</param>
public readonly record struct LoadAnswer(double Milliseconds, string? Failure);

/// <summary>Sends the same request, runs the same chain or starts the same command, again and again, from many threads at once.</summary>
public interface ILoadSender : IDisposable
{
    /// <summary>Null when <paramref name="budget"/> is used up, also in the middle of a chain.</summary>
    /// <exception cref="OperationCanceledException">The test was stopped. Nothing of the request is left then.</exception>
    Task<LoadAnswer?> SendAsync(LoadBudget budget, CancellationToken ct);
}

public enum LoadEnd
{
    Finished = 0,
    Stopped = 1,
    TimeLimit = 2,

    /// <summary>All requests that were said are sent, because redirects took some of them.</summary>
    RequestLimit = 3
}

/// <summary>How far a test is, to show.</summary>
/// <param name="Sent">Requests that went out, or starts of a command.</param>
/// <param name="Done">What got its result, with the warm-up: requests, or whole runs of a chain.</param>
public sealed record LoadView(string Part, int Sent, int Done, int Failed, double Seconds);

/// <summary>All runs of one target in a benchmark.</summary>
/// <param name="Typical">The median of each run, in milliseconds, in their order.</param>
public sealed record LoadRuns(IReadOnlyList<double> Typical, LoadNumbers Numbers);

/// <summary>What a test measured. Only the part of its mode is filled.</summary>
public sealed record LoadOutcome(LoadEnd End, LoadNumbers Numbers, IReadOnlyList<LoadStep> Steps, IReadOnlyList<LoadRuns> Runs);

/// <summary>
/// One test: it sends with a fixed number of workers, each with one request at a time, and notes the times apart for each worker, so
/// that measuring costs next to nothing. Nothing here knows the window; who shows it asks <see cref="Look"/> now and then.
/// </summary>
public sealed class LoadRun(LoadPlan plan, IReadOnlyList<ILoadSender> senders)
{

    /// <summary>One for each target, so that none sends what was said of the other.</summary>
    private readonly LoadBudget[] _budgets = [.. senders.Select((_, i) => new LoadBudget(plan.MostSentTo(i)))];

    private readonly long _started = Stopwatch.GetTimestamp();
    private volatile string _part = string.Empty;
    private volatile bool _isUsedUp;
    private int _failed;
    private int _done;

    public LoadPlan Plan => plan;

    public LoadView Look() => new(_part, _budgets.Sum(b => b.Taken), Volatile.Read(ref _done), Volatile.Read(ref _failed), Stopwatch.GetElapsedTime(_started).TotalSeconds);

    /// <summary>Runs in the background to its end, its limits or until <paramref name="stop"/>. It does not throw for a stop: what was measured until then is the result.</summary>
    public Task<LoadOutcome> RunAsync(CancellationToken stop) => Task.Run(() => RunCoreAsync(stop), CancellationToken.None);

    private async Task<LoadOutcome> RunCoreAsync(CancellationToken stop)
    {
        using var ends = CancellationTokenSource.CreateLinkedTokenSource(stop);
        ends.CancelAfter(plan.Limit);
        CancellationToken ct = ends.Token;
        LoadNumbers numbers = LoadNumbers.None;
        List<LoadStep> steps = [];
        List<LoadRuns> runs = [];
        switch (plan.Mode)
        {
            case LoadMode.Load:
                numbers = (await MeasureAsync(0, plan.Requests, plan.AtOnce, ct).ConfigureAwait(false)).Numbers();
                break;
            case LoadMode.Stress:
                await StressAsync(steps, ct).ConfigureAwait(false);
                numbers = steps.Count == 0 ? LoadNumbers.None : steps[^1].Numbers;
                break;
            default:
                runs = await BenchmarkAsync(ct).ConfigureAwait(false);
                numbers = runs[0].Numbers;
                break;
        }

        LoadEnd end = stop.IsCancellationRequested ? LoadEnd.Stopped : _isUsedUp ? LoadEnd.RequestLimit : ct.IsCancellationRequested ? LoadEnd.TimeLimit : LoadEnd.Finished;
        return new LoadOutcome(end, numbers, steps, runs);
    }

    private async Task StressAsync(List<LoadStep> steps, CancellationToken ct)
    {
        _part = "Warming up";
        await MeasureAsync(0, plan.WarmUp, 1, ct).ConfigureAwait(false);
        foreach (int atOnce in plan.Steps)
        {
            if (ct.IsCancellationRequested || _isUsedUp)
            {
                return;
            }

            _part = $"{atOnce} at once";

            // A step that hangs must not take the time of all others.
            using var step = CancellationTokenSource.CreateLinkedTokenSource(ct);
            step.CancelAfter(plan.Limit / plan.Steps.Count);
            LoadNumbers numbers = (await MeasureAsync(0, plan.StepRequests(atOnce), atOnce, step.Token).ConfigureAwait(false)).Numbers();
            if (numbers.Count == 0 && (ct.IsCancellationRequested || _isUsedUp))
            {
                return;
            }

            steps.Add(new LoadStep(atOnce, numbers));
            if (LoadStress.Judge(steps[0], steps[^1]) != LoadBreak.None)
            {
                return;
            }
        }
    }

    private async Task<List<LoadRuns>> BenchmarkAsync(CancellationToken ct)
    {
        _part = "Warming up";
        for (int which = 0; which < senders.Count; which++)
        {
            await MeasureAsync(which, plan.WarmUp, plan.AtOnce, ct).ConfigureAwait(false);
        }

        Interlocked.Exchange(ref _failed, 0); // a server that was still starting is no failure
        List<double>[] typical = [.. senders.Select(_ => new List<double>())];
        Measured[] all = [.. senders.Select(_ => new Measured())];
        for (int run = 1; run <= plan.Runs; run++)
        {
            // In turn, and the other one first each time: what changes on the PC meanwhile hits both alike.
            foreach (int which in Enumerable.Range(0, senders.Count).Select(i => (i + run) % senders.Count))
            {
                if (ct.IsCancellationRequested || _isUsedUp)
                {
                    break;
                }

                _part = $"Run {run} of {plan.Runs}";
                Measured measured = await MeasureAsync(which, plan.Requests, plan.AtOnce, ct).ConfigureAwait(false);
                all[which].Add(measured);
                if (measured.Count == plan.Requests && measured.Times.Count > 0)
                {
                    typical[which].Add(LoadNumbers.Median([.. measured.Times.Order()])); // a run that was cut off is no run
                }
            }
        }

        return [.. senders.Select((_, i) => new LoadRuns(typical[i], all[i].Numbers()))];
    }

    private async Task<Measured> MeasureAsync(int which, int count, int atOnce, CancellationToken ct)
    {
        int taken = 0;
        long start = Stopwatch.GetTimestamp();
        Measured[] parts = await Task.WhenAll(Enumerable.Range(0, atOnce).Select(_ => Task.Run(WorkAsync, CancellationToken.None))).ConfigureAwait(false);
        var measured = new Measured { Seconds = Stopwatch.GetElapsedTime(start).TotalSeconds };
        foreach (Measured part in parts)
        {
            measured.Add(part);
        }

        return measured;

        async Task<Measured> WorkAsync()
        {
            var mine = new Measured();
            while (!ct.IsCancellationRequested && !_isUsedUp && Interlocked.Increment(ref taken) <= count)
            {
                try
                {
                    if (await senders[which].SendAsync(_budgets[which], ct).ConfigureAwait(false) is not { } answer)
                    {
                        _isUsedUp = true;
                        break;
                    }

                    Interlocked.Increment(ref _done);
                    if (answer.Failure is { } failure)
                    {
                        mine.Failures.Add(failure);
                        Interlocked.Increment(ref _failed);
                    }
                    else
                    {
                        mine.Times.Add(answer.Milliseconds);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break; // cut off: neither good nor failed
                }
            }

            return mine;
        }
    }

    private sealed class Measured
    {
        public List<double> Times { get; } = [];

        public List<string> Failures { get; } = [];

        public double Seconds { get; set; }

        public int Count => Times.Count + Failures.Count;

        public void Add(Measured other)
        {
            Times.AddRange(other.Times);
            Failures.AddRange(other.Failures);
            Seconds += other.Seconds;
        }

        public LoadNumbers Numbers() => LoadNumbers.From(Times, Failures, Seconds);
    }
}
