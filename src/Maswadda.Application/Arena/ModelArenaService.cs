using System.Collections.Concurrent;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Application.Arena;

/// <summary>What to run: the task, the enabled models, the inputs and the shared settings.</summary>
public sealed record ArenaRunRequest(
    ArenaTaskKind Task,
    IReadOnlyList<ArenaCandidate> Models,
    IReadOnlyList<ArenaInput> Inputs,
    ArenaRunSettings Settings,
    Guid? BoardId = null,
    string? BoardTitle = null);

/// <summary>
/// The local model arena (L4.10): runs the same inputs through two or more local models with identical settings, within
/// the memory budget, scores each output against its reference with the shared metrics helper, and stores the run for the
/// leaderboard.
/// </summary>
public sealed class ModelArenaService
{
    /// <summary>Instructions offered for the chat task (the last, custom, uses the user's own text).</summary>
    public static readonly IReadOnlyList<(string Name, string Instruction)> ChatPresets =
    [
        ("Summarize", "Summarize the following note as a few concise bullet points, in the note's own language (Arabic or English). Return only the summary."),
        ("Rewrite", "Rewrite the following note clearly and concisely, keeping its language and meaning. Return only the rewritten text."),
        ("Reply", "Reply helpfully and briefly to the following note, in its language."),
        ("Custom", string.Empty)
    ];

    private const string QuestionSystemPrompt =
        "Answer the question briefly and precisely, in the question's language. Reply with the answer only, no explanation.";

    private readonly IModelRunner _runner;
    private readonly ITextMetricsPort _metrics;
    private readonly IArenaResultStore _store;
    private readonly IOperationTracker _operations;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<ModelArenaService> _logger;

    public ModelArenaService(
        IModelRunner runner,
        ITextMetricsPort metrics,
        IArenaResultStore store,
        IOperationTracker operations,
        IDateTimeProvider clock,
        ILogger<ModelArenaService> logger)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _metrics = metrics ?? throw new ArgumentNullException(nameof(metrics));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Every installed model for <paramref name="task"/>, gated by <paramref name="tier"/> and the can-run check.</summary>
    public async Task<AiResult<IReadOnlyList<ArenaCandidate>>> GetCandidatesAsync(ArenaTaskKind task, AiModelTier tier, CancellationToken ct = default)
    {
        AiResult<IReadOnlyList<ArenaModelInfo>> models = await _runner.ListModelsAsync(task, ct).ConfigureAwait(false);
        return models.IsSuccess
            ? AiResult<IReadOnlyList<ArenaCandidate>>.Ok(ArenaModelGate.EvaluateAll(models.Value!, tier))
            : new AiResult<IReadOnlyList<ArenaCandidate>>(models.Status, null, models.Message);
    }

    /// <summary>How <paramref name="models"/> would be scheduled (for the window to explain before running).</summary>
    public static ArenaSchedule PlanSchedule(IReadOnlyList<ArenaCandidate> models, bool allowParallel)
    {
        ArgumentNullException.ThrowIfNull(models);
        List<ArenaScheduleItem> items = [.. models.Select(m => new ArenaScheduleItem(m.Model.Id, m.Model.EstimatedBytes))];
        long budget = models.Where(m => m.Model.BudgetBytes > 0).Select(m => m.Model.BudgetBytes).DefaultIfEmpty(0).Min();
        return ArenaScheduler.Plan(items, budget, allowParallel);
    }

    /// <summary>Runs <paramref name="request"/> and stores the result (also when cancelled part-way, marked so).</summary>
    public async Task<ArenaRunRecord> RunAsync(ArenaRunRequest request, IProgress<ArenaProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        List<ArenaCandidate> models = [.. request.Models.Where(m => m.IsEnabled)];
        if (models.Count < 2)
        {
            throw new InvalidOperationException("Pick at least two models that can run here to compare.");
        }

        if (request.Inputs.Count == 0)
        {
            throw new InvalidOperationException("There is nothing to compare yet: choose cards for the inputs first.");
        }

        ArenaSchedule schedule = PlanSchedule(models, request.Settings.AllowParallel);
        var outputs = new ConcurrentBag<ArenaOutput>();
        int total = models.Count * request.Inputs.Count;
        int done = 0;
        bool cancelled = false;
        ArenaTaskInfo task = ArenaTaskCatalog.Get(request.Task);
        using IOperationHandle op = _operations.Begin($"Model arena: {task.DisplayName}", $"{models.Count} models × {request.Inputs.Count} inputs", 0);

        try
        {
            foreach (IReadOnlyList<string> wave in schedule.Waves)
            {
                ct.ThrowIfCancellationRequested();
                IEnumerable<Task> running = wave.Select(id => models.First(m => m.Model.Id == id)).Select(model => Task.Run(async () =>
                {
                    foreach (ArenaInput input in request.Inputs)
                    {
                        ct.ThrowIfCancellationRequested();
                        progress?.Report(new ArenaProgress(Volatile.Read(ref done), total, $"{model.Model.Name}: {input.Title}"));
                        ArenaOutput output = await RunOneAsync(request.Task, model.Model, input, request.Settings, ct).ConfigureAwait(false);
                        outputs.Add(output);
                        int now = Interlocked.Increment(ref done);
                        op.Report(100.0 * now / total, $"{model.Model.Name}: {now} of {total}");
                        progress?.Report(new ArenaProgress(now, total, $"{model.Model.Name}: {input.Title}", output));
                    }
                }, ct));

                await Task.WhenAll(running).ConfigureAwait(false);

                // Sequential runs keep one model in memory at a time: release this wave before the next loads.
                if (schedule.Waves.Count > 1)
                {
                    await _runner.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }

            op.Complete($"{models.Count} models compared on {request.Inputs.Count} inputs");
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            op.Fail("Cancelled");
            await _runner.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
        }

        var record = new ArenaRunRecord
        {
            Task = request.Task,
            CreatedAt = _clock.UtcNow,
            BoardId = request.BoardId,
            BoardTitle = request.BoardTitle,
            Settings = request.Settings,
            ScheduleSummary = schedule.Summary,
            Models = [.. models.Select(m => new ArenaRunModel(m.Model.Id, m.Model.Name, m.Model.Role, m.Model.ParameterCount))],
            Inputs = request.Inputs,
            Outputs = [.. outputs
                .OrderBy(o => models.FindIndex(m => m.Model.Id == o.ModelId))
                .ThenBy(o => request.Inputs.ToList().FindIndex(i => i.Id == o.InputId))],
            WasCancelled = cancelled
        };

        if (record.Outputs.Count > 0)
        {
            await SaveAsync(record, CancellationToken.None).ConfigureAwait(false);
        }

        return record;
    }

    /// <summary>The scores of <paramref name="output"/> for <paramref name="input"/> (empty when the input has no reference).</summary>
    public IReadOnlyDictionary<string, MetricScore> Score(ArenaTaskKind task, ArenaInput input, string output)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scores = new Dictionary<string, MetricScore>(StringComparer.OrdinalIgnoreCase);
        if (!input.HasReference)
        {
            return scores;
        }

        IEnumerable<string> names = ArenaTaskCatalog.Get(task).Metrics.Select(m => m.Name);
        if (task == ArenaTaskKind.Chat)
        {
            names = [ArenaMetricNames.WordF1];
        }

        foreach (string name in names)
        {
            if (_metrics.Score(name, output ?? string.Empty, input.Reference!) is { } score)
            {
                scores[name] = score;
            }
        }

        return scores;
    }

    /// <summary>Stored runs, oldest first.</summary>
    public Task<IReadOnlyList<ArenaRunRecord>> LoadRunsAsync(CancellationToken ct = default) => _store.LoadAsync(ct);

    /// <summary>Stores (or updates) a run, e.g. after blind votes.</summary>
    public async Task SaveAsync(ArenaRunRecord run, CancellationToken ct = default)
    {
        try
        {
            await _store.SaveAsync(run, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not store arena run {RunId}.", run.Id);
            throw;
        }
    }

    private async Task<ArenaOutput> RunOneAsync(ArenaTaskKind task, ArenaModelInfo model, ArenaInput input, ArenaRunSettings settings, CancellationToken ct)
    {
        var options = new ModelRunOptions(Math.Clamp(settings.MaxTokens, 8, 4096), Math.Clamp(settings.Temperature, 0f, 2f));
        AiResult<ModelRunOutput> result;
        try
        {
            result = task switch
            {
                ArenaTaskKind.Chat => await _runner.GenerateAsync(model.Id, ChatInstruction(settings), input.Text, options, ct).ConfigureAwait(false),
                ArenaTaskKind.QuestionAnswer => await _runner.GenerateAsync(model.Id, QuestionSystemPrompt, input.Text, options, ct).ConfigureAwait(false),
                ArenaTaskKind.FillInMiddle => await _runner.FillInMiddleAsync(model.Id, input.Prefix ?? string.Empty, input.Suffix ?? string.Empty, input.Language, options, ct).ConfigureAwait(false),
                ArenaTaskKind.Transcription => await _runner.TranscribeAsync(model.Id, input.FilePath ?? string.Empty, options, ct).ConfigureAwait(false),
                ArenaTaskKind.Ocr => await _runner.ReadImageTextAsync(model.Id, input.FilePath ?? string.Empty, options, ct).ConfigureAwait(false),
                _ => AiResult<ModelRunOutput>.Fail($"Unknown task {task}.")
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Arena run of {Model} on {Input} failed.", model.Name, input.Title);
            result = AiResult<ModelRunOutput>.Fail(ex.Message);
        }

        if (ct.IsCancellationRequested)
        {
            ct.ThrowIfCancellationRequested();
        }

        if (!result.IsSuccess)
        {
            return new ArenaOutput(model.Id, input.Id, string.Empty, result.Message ?? "The model returned nothing.", 0, 0, null, null, null,
                model.DeviceName, new Dictionary<string, MetricScore>());
        }

        ModelRunOutput run = result.Value!;
        string text = run.Text.Trim();
        return new ArenaOutput(
            model.Id,
            input.Id,
            text,
            null,
            run.Latency.TotalMilliseconds,
            run.LoadTime.TotalMilliseconds,
            run.TokensPerSecond,
            run.GeneratedTokens,
            run.PeakMemoryBytes,
            run.Device,
            Score(task, input, text));
    }

    private static string ChatInstruction(ArenaRunSettings settings) =>
        string.IsNullOrWhiteSpace(settings.Instruction) ? ChatPresets[0].Instruction : settings.Instruction.Trim();
}
