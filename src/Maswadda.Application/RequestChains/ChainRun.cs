using System.Diagnostics;
using System.Security.Cryptography;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Launcher;

namespace Maswadda.Application.RequestChains;

public enum ChainMark
{
    /// <summary>It has not run.</summary>
    None = 0,
    Waiting = 1,
    Running = 2,
    Done = 3,
    Failed = 4,
    Stopped = 5
}

/// <summary>What became of one step. <see cref="Answer"/> is as it came, with its secrets: show it only through <see cref="ChainAnswers.Lines"/>.</summary>
public sealed record ChainStepResult(string StepId, ChainMark Mark)
{
    public long Milliseconds { get; init; }

    public int Tries { get; init; }

    /// <summary>Why it failed, without a secret.</summary>
    public string? Problem { get; init; }

    /// <summary>The request as it went out, with {{names}} in place of secrets.</summary>
    public string Sent { get; init; } = string.Empty;

    public ApiAnswer? Answer { get; init; }

    /// <summary>A record prints all it holds, and an answer can hold a token.</summary>
    public override string ToString() => $"{StepId} {Mark}";
}

/// <summary>One time through the steps; with a table there is one for each row.</summary>
public sealed record ChainRowResult(int Row, IReadOnlyList<ChainStepResult> Steps, bool IsOver, ChainMemory Memory)
{
    /// <summary>A step failed that the chain does not go on after, or it was stopped.</summary>
    public bool HasFailed { get; init; }

    public override string ToString() => $"row {Row}";
}

public enum ChainEnd
{
    Finished = 0,
    Stopped = 1,
    TimeLimit = 2,
    NotAllowed = 3
}

/// <summary>Why a step failed, for whoever counts failures and must not show what a server said.</summary>
public enum ChainCause
{
    /// <summary>Its request did not go out.</summary>
    NotSent = 0,
    NoAnswer = 1,
    Status = 2,

    /// <summary>An answer that does not pass a check, or has no value to keep.</summary>
    Check = 3
}

/// <summary>The step that ended the first row that failed.</summary>
/// <param name="Number">As on the card.</param>
/// <param name="Status">Of the last answer; 0 without one.</param>
public sealed record ChainBroken(int Number, ChainCause Cause, int Status);

public sealed record ChainOutcome(ChainEnd End, IReadOnlyList<ChainRowResult> Rows, long Milliseconds)
{
    public bool IsSuccess => End == ChainEnd.Finished && Rows.All(r => !r.HasFailed);

    /// <summary>One line that says how it ended, without a secret.</summary>
    public required string Text { get; init; }

    /// <summary>Null when no row failed.</summary>
    public ChainBroken? Broken { get; init; }

    public override string ToString() => $"{End}";
}

/// <summary>A request that would go to a server the user has not seen yet, because its address came from an answer.</summary>
/// <param name="Request">The method and the server.</param>
/// <param name="Sends">The names of the secrets that go along; empty when there are none.</param>
public sealed record ChainServerQuestion(int Number, string Step, string Request, string Sends);

public sealed record ChainOptions
{
    /// <summary>The first step to run; null for the first of the chain.</summary>
    public string? From { get; init; }

    /// <summary>The only step to run.</summary>
    public string? Only { get; init; }

    /// <summary>What an earlier run kept, for a run that leaves steps out.</summary>
    public ChainMemory? Memory { get; init; }

    /// <summary>Asks the user about a new server. Without it the step fails: a hook and a load test never allow one.</summary>
    public Func<ChainServerQuestion, CancellationToken, Task<bool>>? Ask { get; init; }

    /// <summary>False when nobody looks at the answers: of each step only how it went stays, so that many runs at once don't fill the memory.</summary>
    public bool KeepsAnswers { get; init; } = true;

    public TimeSpan MaxTime { get; init; } = ChainRules.MaxTime;
}

/// <summary>
/// One run of a planned chain, off the thread that starts it. Nothing here knows the window: who shows it asks <see cref="Look"/> now
/// and then. It sends only what its plan holds, and only when that is allowed.
/// </summary>
public sealed class ChainRun
{
    /// <summary>Answers are kept to look at, up to this many characters in all.</summary>
    private const long MaxKeptText = 20_000_000;

    private readonly ChainPlan _plan;
    private readonly ChainOptions _options;
    private readonly IApiRequestPort _http;
    private readonly CommandApprovals _approvals;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;
    private readonly List<PlannedStep> _steps;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly Lock _gate = new();
    private readonly List<ChainRowResult> _rows = [];
    private long _keptText;
    private int _isUsed;

    internal ChainRun(ChainPlan plan, ChainOptions options, IApiRequestPort http, CommandApprovals approvals, Func<TimeSpan, CancellationToken, Task> wait)
    {
        (_plan, _options, _http, _approvals, _wait) = (plan, options, http, approvals, wait);
        int first = options.From is null ? 0 : plan.Steps.ToList().FindIndex(s => s.Step.Id == options.From);
        _steps = [.. plan.Steps.Skip(Math.Max(0, first)).Where(s => options.Only is null || s.Step.Id == options.Only)];
        if (first < 0 || _steps.Count == 0)
        {
            throw new ApiRequestException("This step is switched off.");
        }

        if (_steps.FirstOrDefault(s => s.Problem is not null) is { } broken)
        {
            throw new ApiRequestException(broken.Problem!);
        }

        IsPart = _steps.Count < plan.Steps.Count;
        ISet<string> keptHere = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PlannedStep step in _steps)
        {
            string needs = string.Join('\n', step.Data.Query.Concat(step.Data.Headers).Concat(step.Data.Form).Where(r => r.On).Select(r => r.Secret ? step.Secrets.Get(step.SecretsOf, ApiRequestRules.RowKey(r.Id)) : r.Value)
                .Concat([step.Data.Address, step.Data.Body, step.Step.Value, step.Data.SignIn == ApiSignIn.Bearer ? step.Secrets.Get(step.SecretsOf, ApiRequestRules.TokenKey) : null]));
            foreach (string name in Variables.VariableSyntax.Names(needs).Where(n => step.KeptBefore.ContainsKey(n) && !keptHere.Contains(n) && options.Memory?.TryGet(n, out _) != true))
            {
                throw new ApiRequestException($"Step {step.Number} needs {{{{{name}}}}}, which step {step.KeptBefore[name]} keeps. Run that one first.");
            }

            keptHere.UnionWith(step.Step.Keep.Select(k => k.Name));
        }
    }

    /// <summary>It leaves steps out.</summary>
    public bool IsPart { get; }

    /// <summary>The rows so far, the running one last.</summary>
    public IReadOnlyList<ChainRowResult> Look()
    {
        lock (_gate)
        {
            return [.. _rows];
        }
    }

    /// <summary>Runs in the background to its end, to its limits or until <paramref name="stop"/>. It throws for none of them. One run object runs once.</summary>
    public Task<ChainOutcome> RunAsync(CancellationToken stop = default)
    {
        return Interlocked.Exchange(ref _isUsed, 1) != 0 ? throw new InvalidOperationException("This run was started already.") : Task.Run(() => RunCoreAsync(stop), CancellationToken.None);
    }

    private async Task<ChainOutcome> RunCoreAsync(CancellationToken stop)
    {
        if (!await Automation.RequestChainRunner.IsAllowedAsync(_plan, _approvals, stop).ConfigureAwait(false))
        {
            return End(ChainEnd.NotAllowed, "It was changed or never allowed. Click Run on its card once and answer its question.");
        }

        using var ends = CancellationTokenSource.CreateLinkedTokenSource(stop);
        ends.CancelAfter(_options.MaxTime);
        for (int row = 0; row < _plan.Rows.Count; row++)
        {
            // Only a run that leaves steps out may use what was kept before: a whole one never sends an old token.
            var memory = IsPart && _options.Memory is { } before ? before.Copy() : new ChainMemory();
            var results = new ChainRowResult(row, [.. _steps.Select(s => new ChainStepResult(s.Step.Id, ChainMark.Waiting))], IsOver: false, memory);
            lock (_gate)
            {
                _rows.Add(results);
            }

            bool hasFailed = false;
            for (int i = 0; i < _steps.Count && !hasFailed; i++)
            {
                Set(row, i, new ChainStepResult(_steps[i].Step.Id, ChainMark.Running));
                ChainStepResult result = await DoAsync(_steps[i], _plan.Rows[row], memory, r => Set(row, i, r), stop, ends.Token).ConfigureAwait(false);
                Set(row, i, Limited(result));
                hasFailed = result.Mark == ChainMark.Stopped || ends.IsCancellationRequested || (result.Mark == ChainMark.Failed && !_steps[i].Step.GoesOn);
            }

            lock (_gate)
            {
                _rows[row] = _rows[row] with { IsOver = true, HasFailed = hasFailed, Memory = _options.KeepsAnswers ? memory : new ChainMemory() };
            }

            if (ends.IsCancellationRequested)
            {
                return stop.IsCancellationRequested ? End(ChainEnd.Stopped, "Stopped. A server may have received the last request already.")
                    : End(ChainEnd.TimeLimit, $"Stopped after {_options.MaxTime.TotalMinutes:0.#} minutes.");
            }
        }

        return End(ChainEnd.Finished, Summary()) with { Broken = Broken() };
    }

    private async Task<ChainStepResult> DoAsync(PlannedStep step, IReadOnlyDictionary<string, ChainValue> row, ChainMemory memory, Action<ChainStepResult> show, CancellationToken stop, CancellationToken ends)
    {
        var filler = new ChainFiller(step, row, _plan.Variables, memory);
        var result = new ChainStepResult(step.Step.Id, ChainMark.Running);
        long started = Stopwatch.GetTimestamp();
        try
        {
            string request = filler.Show(step.Data);
            result = result with { Sent = request };
            ApiCall call = await filler.BuildAsync(step.Data).ConfigureAwait(false);
            foreach (ApiHeader header in call.Headers.Where(h => h.IsSecret))
            {
                memory.Hide(header.Value); // some servers send it back
            }

            await CheckServerAsync(step, call, filler, request, ends).ConfigureAwait(false);
            (string expected, string shownExpected) = (filler.ForSending(step.Step.Value).Text, filler.ForShowing(step.Step.Value));
            int tries = ChainRules.TriesOf(step.Step, step.Data.Method);
            for (int done = 1; ; done++)
            {
                string? problem;
                long took = 0;
                ApiAnswer? answer = null;
                try
                {
                    answer = await _http.SendAsync(call, ends).ConfigureAwait(false);
                    took = answer.Milliseconds;
                    problem = ChainAnswers.Check(answer, step.Step, expected, shownExpected, memory) ?? Keep(answer, step.Step, memory);
                }
                catch (ApiRequestException ex)
                {
                    problem = ex.Message;
                }

                result = result with { Answer = answer, Tries = done, Milliseconds = tries == 1 ? took : (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, Problem = problem is null ? null : memory.Mask(problem) };
                if (problem is null)
                {
                    return result with { Mark = ChainMark.Done };
                }

                if (done >= tries)
                {
                    return result with { Mark = ChainMark.Failed, Problem = tries == 1 ? result.Problem : $"{result.Problem} Asked {done} times." };
                }

                show(Limited(result));
                await _wait(TimeSpan.FromSeconds(step.Step.EverySeconds), ends).ConfigureAwait(false);
            }
        }
        catch (ApiRequestException ex)
        {
            return result with { Mark = ChainMark.Failed, Problem = memory.Mask(ex.Message) };
        }
        catch (OperationCanceledException) when (ends.IsCancellationRequested)
        {
            return result with { Mark = stop.IsCancellationRequested ? ChainMark.Stopped : ChainMark.Failed, Problem = stop.IsCancellationRequested ? null : "The time for the whole chain is over." };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return result with { Mark = ChainMark.Failed, Problem = "The saved values of this step could not be read." };
        }
    }

    /// <summary>
    /// The last look before a request goes out, with its real address. A server outside this PC that the user has not seen is asked about,
    /// and secrets go only where the user allowed them.
    /// </summary>
    private async Task CheckServerAsync(PlannedStep step, ApiCall call, ChainFiller filler, string shown, CancellationToken ct)
    {
        string server = ApiSecretGuard.ServerOf(call.Address);
        string mark = ChainPlanner.MarkOf([_plan.Mark, "server", server]);
        bool isSeen = _plan.Servers.Contains(server) || ChainPlan.IsThisComputer(call.Address) || await _approvals.HasAsync(mark, ct).ConfigureAwait(false);
        ApiServerQuestion? question = step.Guard.Check(server, call.IsAddressSecret && !step.IsServerFromAnswer, filler.UsedKeys, filler.UsedVariables);
        if (!isSeen || question is not null)
        {
            string sends = ChainPlanner.SendsText(shown);
            if (_options.Ask is not { } ask)
            {
                throw new ApiRequestException($"It would go to {server}, which you have not allowed for this chain. Click Run on its card once and answer its question.");
            }

            if (!await ask(new ChainServerQuestion(step.Number, step.Name, $"{call.Method} {server}", sends), ct).WaitAsync(ct).ConfigureAwait(false))
            {
                throw new ApiRequestException($"Not sent: you did not allow {server}.");
            }

            if (question is not null)
            {
                step.Guard.Allow(question);
            }

            await _approvals.AddAsync(mark, ct).ConfigureAwait(false);
        }

        step.Guard.Claim(server, call.IsAddressSecret, filler.UsedKeys);
    }

    private static string? Keep(ApiAnswer answer, ChainStep step, ChainMemory memory)
    {
        List<(string Name, ChainValue Value)> found = [];
        foreach (ChainKeep keep in step.Keep)
        {
            (ChainValue? value, string? problem) = ChainAnswers.Read(answer, keep);
            if (value is null)
            {
                return problem;
            }

            found.Add((keep.Name, value));
        }

        found.ForEach(f => memory.Keep(f.Name, f.Value));
        return null;
    }

    /// <summary>A long table of long answers must not fill the memory.</summary>
    private ChainStepResult Limited(ChainStepResult result)
    {
        if (!_options.KeepsAnswers)
        {
            return result with { Sent = string.Empty, Answer = result.Answer is { } answer ? new ApiAnswer { Status = answer.Status } : null };
        }

        if (result.Answer?.Body is not { } body || result.Mark == ChainMark.Running)
        {
            return result;
        }

        _keptText += body.Length;
        return _keptText <= MaxKeptText ? result : result with { Answer = result.Answer with { Body = null, IsJson = false } };
    }

    private void Set(int row, int step, ChainStepResult result)
    {
        lock (_gate)
        {
            _rows[row] = _rows[row] with { Steps = [.. _rows[row].Steps.Select((s, i) => i == step ? result : s)] };
        }
    }

    private string Summary()
    {
        IReadOnlyList<ChainRowResult> rows = Look();
        List<ChainRowResult> failed = [.. rows.Where(r => r.HasFailed)];
        if (failed.Count == 0)
        {
            int skipped = rows.Sum(r => r.Steps.Count(s => s.Mark == ChainMark.Failed));
            return (rows.Count == 1 ? _steps.Count == 1 ? "1 step done" : $"{_steps.Count} steps done" : $"All {rows.Count} rows done") + (skipped == 0 ? string.Empty : $", {skipped} failed and it went on");
        }

        ChainRowResult first = failed[0];
        (PlannedStep step, ChainStepResult broken) = BrokenOf(first);
        string where = $"Step {step.Number} failed: {broken.Problem}";
        return rows.Count == 1 ? where : $"{failed.Count} of {rows.Count} rows failed. Row {first.Row + 1}: {where}";
    }

    private (PlannedStep Step, ChainStepResult Result) BrokenOf(ChainRowResult row)
    {
        ChainStepResult broken = row.Steps.Last(s => s.Mark == ChainMark.Failed);
        return (_steps.First(s => s.Step.Id == broken.StepId), broken);
    }

    private ChainBroken? Broken()
    {
        if (Look().FirstOrDefault(r => r.HasFailed) is not { } row)
        {
            return null;
        }

        (PlannedStep step, ChainStepResult result) = BrokenOf(row);
        return new ChainBroken(step.Number, result.Tries == 0 ? ChainCause.NotSent : result.Answer is not { } answer ? ChainCause.NoAnswer
            : ChainAnswers.IsGood(answer.Status, step.Step) ? ChainCause.Check : ChainCause.Status, result.Answer?.Status ?? 0);
    }

    private ChainOutcome End(ChainEnd end, string text) => new(end, Look(), (long)Stopwatch.GetElapsedTime(_started).TotalMilliseconds) { Text = text };
}
