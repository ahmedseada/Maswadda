using Maswadda.Application.Automation;
using Maswadda.Application.StagedWriting;
using Maswadda.Application.Validation;
using Maswadda.Application.Workspaces;

namespace Maswadda.Application.AgenticCode;

/// <summary>
/// One job of an Agentic Code card: a safe copy of the folder, a worker in it, then the differences and the tests that Maswadda
/// runs itself. The user's folder is written by <see cref="ApplyAsync"/> only. The copy, the merge checks and the sandbox are
/// those of the staged writer.
/// </summary>
/// <remarks>Call it on one thread, the window's: a worker may open a terminal tab. The slow parts run in the background.</remarks>
public sealed class AgenticCodeRun
{
    /// <summary>Steps that are kept to look at.</summary>
    public const int MaxSteps = 500;

    private static readonly TimeSpan TestLimit = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private readonly Queue<CodeStep> _steps = new();
    private readonly StagedWritingSession _session;
    private readonly IValidationRunner? _tests;
    private readonly ICodeWorker _worker;
    private readonly IAsyncDisposable? _draft;
    private readonly Dictionary<string, FileStamp> _applied = new(StringComparer.OrdinalIgnoreCase);
    private readonly string _folder;
    private Dictionary<string, FileStamp> _seen = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource _stop = new();
    private Task _turn = Task.CompletedTask;
    private CodeRunPhase _phase;
    private IReadOnlyList<StagedFileDiff> _files = [];
    private IReadOnlyList<string> _failures = [];
    private CodeRunSummary? _result;
    private string? _status;
    private long _totalSteps;
    private long _version;
    private bool _isEnding;
    private string? _notStarted;
    private string? _cutShort;

    /// <param name="workspaces">Makes the safe copy.</param>
    /// <param name="tests">Builds and tests the copy in the sandbox; null: the tests are not run, and the card says so.</param>
    /// <param name="worker">Belongs to this run.</param>
    /// <param name="folder">The user's folder.</param>
    /// <param name="draft">The draft project that <paramref name="folder"/> is, removed with the run.</param>
    public AgenticCodeRun(IIsolatedWorkspaceFactory workspaces, IValidationRunner? tests, ICodeWorker worker, string folder, IAsyncDisposable? draft = null)
    {
        _session = new StagedWritingSession(workspaces, model: null) { StagesFilesOnly = true, StagingLabel = "agentic" };
        _tests = tests;
        _worker = worker ?? throw new ArgumentNullException(nameof(worker));
        _folder = folder;
        _draft = draft;
    }

    /// <summary>Raised once, on any thread, when the run is applied, discarded, stopped or could not start.</summary>
    public event Action<AgentResult, string?>? Ended;

    public string WorkerName => _worker.Name;

    public bool EndsByUser => _worker.EndsByUser;

    /// <summary>The copy is being made, or the worker gets ready.</summary>
    public bool IsLoading => Phase is CodeRunPhase.Preparing || (Phase is CodeRunPhase.Working && _worker.IsLoading);

    /// <summary>The project is a draft around code of a card, so there is no folder to apply to.</summary>
    public bool IsDraft => _draft is not null;

    public string? CopyFolder => _session.Workspace?.RootPath;

    /// <summary>The safe copy, or something the run started, is still there.</summary>
    public bool IsOpen => Phase is not (CodeRunPhase.Applied or CodeRunPhase.Discarded);

    public bool IsBusy => Phase is CodeRunPhase.Preparing or CodeRunPhase.Working or CodeRunPhase.Checking;

    /// <summary>Goes up with every change, so that who looks often can see at once that there is nothing new.</summary>
    public long Version => Interlocked.Read(ref _version);

    private CodeRunPhase Phase
    {
        get
        {
            lock (_gate)
            {
                return _phase;
            }
        }
    }

    public CodeRunView Look()
    {
        lock (_gate)
        {
            return new CodeRunView(_phase, [.. _steps], _totalSteps, _status, _files, _result, _failures);
        }
    }

    // ---------------------------------------------------------------- work

    /// <summary>Makes the copy and works on the job until there is something to look at.</summary>
    /// <exception cref="CodeRunException">Nothing could be started; the copy is gone again.</exception>
    public Task StartAsync(string prompt)
    {
        _turn = RunAsync();
        return _turn;

        async Task RunAsync()
        {
            CancellationToken ct = _stop.Token;
            try
            {
                Set(CodeRunPhase.Preparing, "Making a safe copy…");
                IIsolatedWorkspace copy = await Task.Run(() => _session.StageAsync(_folder, null, ct), ct);
                foreach (string note in copy.Notes)
                {
                    AddStep(CodeStep.Of(CodeStepKind.Note, note));
                }

                await TurnAsync(prompt, isFirst: true, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                await EndAsync(CodeRunPhase.Discarded);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or CodeRunException)
            {
                _notStarted = ex.Message;
                await EndAsync(CodeRunPhase.Discarded);
                throw ex as CodeRunException ?? new CodeRunException("The safe copy could not be made: " + ex.Message);
            }
            catch
            {
                _notStarted = "It ended with an error.";
                await EndAsync(CodeRunPhase.Discarded);
                throw;
            }
        }
    }

    /// <summary>Goes on in the same copy with what the user wants next.</summary>
    public Task ContinueAsync(string prompt)
    {
        if (Phase != CodeRunPhase.Ready || !_turn.IsCompleted)
        {
            return Task.CompletedTask;
        }

        _stop.Dispose();
        _stop = new CancellationTokenSource();
        _turn = TurnAsync(prompt, isFirst: false, _stop.Token);
        return _turn;
    }

    /// <summary>Hands the worker a note while it works.</summary>
    public void Note(string text)
    {
        if (Phase == CodeRunPhase.Working)
        {
            _worker.Note(text);
            AddStep(CodeStep.Of(CodeStepKind.Note, "You: " + text));
        }
    }

    /// <summary>The user says that the worker is done: Maswadda looks at the changes and runs the tests.</summary>
    public void Finish()
    {
        if (Phase == CodeRunPhase.Working)
        {
            _worker.Finish();
        }
    }

    /// <summary>Ends the worker, the tests and all they started. What was changed until then can still be looked at.</summary>
    public async Task StopAsync()
    {
        if (!IsBusy)
        {
            return;
        }

        await _stop.CancelAsync();
        await _turn.ContinueWith(static _ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>Drops the copy with everything in it.</summary>
    public async Task DiscardAsync()
    {
        await StopAsync();
        if (IsOpen)
        {
            await EndAsync(CodeRunPhase.Discarded);
        }
    }

    private async Task TurnAsync(string prompt, bool isFirst, CancellationToken ct)
    {
        Set(CodeRunPhase.Working, null);
        bool wasStopped = false;
        string? problem = null;
        try
        {
            await _worker.WorkAsync(CopyFolder!, prompt, AddStep, status => Set(CodeRunPhase.Working, status), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            wasStopped = true;
        }
        catch (CodeRunException ex) when (!isFirst)
        {
            problem = ex.Message; // what earlier turns did is still there
        }

        _cutShort = wasStopped ? "It was stopped before it was done." : problem;
        await CheckAsync(wasStopped, ct);
        if (problem is not null || wasStopped)
        {
            Set(CodeRunPhase.Ready, problem ?? "Stopped. The tests were not run.");
        }
    }

    /// <summary>Reads the differences and runs the tests of the project. What the worker says about them does not count.</summary>
    private async Task CheckAsync(bool wasStopped, CancellationToken ct)
    {
        Set(CodeRunPhase.Checking, "Looking at the changes…");
        IReadOnlyList<StagedFileDiff> files = await ReadChangesAsync();
        ValidationResult? tests = null;
        if (!wasStopped && files.Count > 0)
        {
            Show(files, null);
            tests = await RunTestsAsync(ct);
            if (!await Task.Run(IsAsSeen))
            {
                files = await ReadChangesAsync(); // some tests write files of the project
            }
        }

        IReadOnlyList<string> warnings = await WarningsAsync(files);
        lock (_gate)
        {
            _phase = CodeRunPhase.Ready;
            _status = null;
            _files = files;
            _failures = [.. (tests?.Failures ?? []).Take(20).Select(f => CodeStep.Of(CodeStepKind.Test, string.Join(": ", new[] { f.Name, f.Message }.Where(t => !string.IsNullOrWhiteSpace(t)))).Text)];
            _result = CodeRunSummary.Of(CodeRunPhase.Ready, _worker.Name, files, tests, warnings);
            _version++;
        }
    }

    private Task<IReadOnlyList<string>> WarningsAsync(IReadOnlyList<StagedFileDiff> files) =>
        Task.Run<IReadOnlyList<string>>(() => [.. _worker.Unfinished is { } why ? [CodeStep.Of(CodeStepKind.Note, why).Text] : Array.Empty<string>(), .. LostTests.Find(files)]);

    private async Task<ValidationResult?> RunTestsAsync(CancellationToken ct)
    {
        if (_tests is not { } runner || _session.Workspace is not { } copy)
        {
            return null;
        }

        var progress = new SyncProgress<ValidationProgress>(p =>
        {
            if (p.Stage is { Length: > 0 } stage)
            {
                AddStep(CodeStep.Of(CodeStepKind.Test, stage));
                Set(CodeRunPhase.Checking, stage);
            }
        });
        try
        {
            return await Task.Run(() => runner.RunInWorkspaceAsync(copy, new ValidationRunOptions { Timeout = TestLimit }, progress, ct), CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return ValidationResult.CouldNotRun(_folder, ex.Message, DateTimeOffset.Now);
        }
    }

    private Task<IReadOnlyList<StagedFileDiff>> ReadChangesAsync() => Task.Run<IReadOnlyList<StagedFileDiff>>(async () =>
    {
        // The stamps are taken first: a change after them is noticed at Apply.
        string root = CopyFolder!;
        var seen = new Dictionary<string, FileStamp>(StringComparer.OrdinalIgnoreCase);
        foreach (WorkspaceFileChange change in await _session.Workspace!.GetChangesAsync().ConfigureAwait(false))
        {
            string path = change.RelativePath.Replace('\\', '/');
            seen[path] = FileStamp.Of(StagedWritingSession.ResolveInside(root, path));
        }

        IReadOnlyList<StagedFileDiff> files = await _session.ComputeDiffsAsync().ConfigureAwait(false);
        List<StagedFileDiff> open = [.. files.Where(f => seen.ContainsKey(f.RelativePath) && !(_applied.TryGetValue(f.RelativePath, out FileStamp done) && done == seen[f.RelativePath]))];
        _seen = open.ToDictionary(f => f.RelativePath, f => seen[f.RelativePath], StringComparer.OrdinalIgnoreCase);
        return open;
    });

    private bool IsAsSeen()
    {
        string root = CopyFolder!;
        return _seen.All(s => FileStamp.Of(StagedWritingSession.ResolveInside(root, s.Key)) == s.Value);
    }

    // ---------------------------------------------------------------- apply

    /// <summary>Says for each changed file what applying it would do. Writes nothing.</summary>
    /// <exception cref="CodeRunException">The copy changed after the user looked at it.</exception>
    public async Task<IReadOnlyList<ApplyCheck>> CheckApplyAsync()
    {
        if (Phase != CodeRunPhase.Ready || _isEnding)
        {
            return [];
        }

        await MustBeAsSeenAsync();
        return await Task.Run(() => _session.CheckApplyAsync(_seen.Keys));
    }

    /// <summary>Writes the files the user chose into the folder. When none is left the copy is removed.</summary>
    /// <returns>What happened to each file.</returns>
    public async Task<IReadOnlyList<ApplyOutcome>> ApplyAsync(IReadOnlyList<ApplyDecision> decisions)
    {
        if (Phase != CodeRunPhase.Ready || _isEnding)
        {
            return [];
        }

        await MustBeAsSeenAsync();
        IReadOnlyList<ApplyOutcome> outcomes = await Task.Run(() => _session.ApplyAsync(decisions));
        HashSet<string> done = [.. outcomes.Where(o => o.Applied).Select(o => o.RelativePath), .. decisions.Where(d => !d.Check.NeedsWrite).Select(d => d.Check.RelativePath)];
        foreach (string path in done)
        {
            _applied[path] = _seen[path];
        }

        IReadOnlyList<StagedFileDiff> left = [.. _files.Where(f => !done.Contains(f.RelativePath))];
        if (left.Count == 0)
        {
            await EndAsync(CodeRunPhase.Applied);
        }
        else
        {
            Show(left, $"{done.Count} applied, {left.Count} not.");
        }

        return outcomes;
    }

    /// <summary>Ends a run whose result was taken over in another way (a draft that became cards).</summary>
    public Task CompleteAsync() => Phase == CodeRunPhase.Ready ? EndAsync(CodeRunPhase.Applied) : Task.CompletedTask;

    /// <summary>The changed files with their text, for a draft whose result becomes cards.</summary>
    public IReadOnlyList<StagedFileDiff> Files => Look().Files;

    private async Task MustBeAsSeenAsync()
    {
        if (await Task.Run(IsAsSeen))
        {
            return;
        }

        IReadOnlyList<StagedFileDiff> files = await ReadChangesAsync();
        IReadOnlyList<string> warnings = await WarningsAsync(files);
        lock (_gate)
        {
            _files = files;
            _failures = [];
            _result = CodeRunSummary.Of(CodeRunPhase.Ready, _worker.Name, files, null, warnings);
            _version++;
        }

        throw new CodeRunException("The worker changed files after you looked at them. Look at the new differences first; the tests were not run on them.");
    }

    // ---------------------------------------------------------------- state

    private void AddStep(CodeStep step)
    {
        lock (_gate)
        {
            _steps.Enqueue(step);
            if (_steps.Count > MaxSteps)
            {
                _steps.Dequeue();
            }

            _totalSteps++;
            _version++;
        }
    }

    private void Set(CodeRunPhase phase, string? status)
    {
        lock (_gate)
        {
            _phase = phase;
            _status = status;
            _version++;
        }
    }

    private void Show(IReadOnlyList<StagedFileDiff> files, string? status)
    {
        lock (_gate)
        {
            _files = files;
            _status = status;
            _version++;
        }
    }

    private async Task EndAsync(CodeRunPhase phase)
    {
        if (_isEnding)
        {
            return;
        }

        _isEnding = true;
        _worker.Dispose(); // first: a program that works in the copy keeps its folder open
        await Task.Run(() => _session.DiscardAsync());
        if (_draft is not null)
        {
            await Task.Run(async () => await _draft.DisposeAsync().ConfigureAwait(false));
        }

        lock (_gate)
        {
            _phase = phase;
            _status = null;
            _files = [];
            _result = _result is null ? null : _result with { Phase = phase };
            _version++;
        }

        (AgentResult result, string? why) = Outcome(phase);
        Ended?.Invoke(result, why);
    }

    /// <summary>Only changes that the user applied, of a worker that got to its end, with tests that did not fail, are finished work.</summary>
    private (AgentResult Result, string? Why) Outcome(CodeRunPhase phase) =>
        _notStarted is { } problem ? (AgentResult.Failed, problem)
        : phase != CodeRunPhase.Applied ? (AgentResult.Stopped, _result is null ? null : _result.FileCount == 0 ? "Nothing was changed." : "The changes were discarded.")
        : _cutShort is { } cut ? (AgentResult.Stopped, cut)
        : _result is { TestsFailed: true } ? (AgentResult.Failed, "The changes were applied, but the tests failed.")
        : _worker.Unfinished is { } unfinished ? (AgentResult.Unknown, $"The changes were applied, but: {unfinished}")
        : (AgentResult.Good, "The changes were applied.");

    private readonly record struct FileStamp(bool Exists, long Length, DateTime Written)
    {
        public static FileStamp Of(string path)
        {
            var file = new FileInfo(path);
            return file.Exists ? new FileStamp(true, file.Length, file.LastWriteTimeUtc) : default;
        }
    }
}
