using Idrak.Abstraction.Generation;
using Idrak.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Token budget for the token pill (L1.06): counted with the chat model's own tokenizer when one is installed (a
/// heuristic otherwise), against the context a generation really gets (the tier's context length, 2048 at Tiny, capped by
/// the model's maximum), not the model's advertised maximum.
/// </summary>
/// <remarks>
/// Called on the UI thread for every selection, so it never searches for models or loads a tokenizer itself: both can take
/// seconds. That runs in the background; until it is done the last known tokenizer (or the heuristic) is used, and
/// <see cref="EstimatesChanged"/> says when a new one is ready.
/// </remarks>
public sealed class IdrakTokenCounterService : ITokenCounterPort, IDisposable
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);

    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelHost _host;
    private readonly ILogger<IdrakTokenCounterService> _logger;

    private volatile ResolvedTokenizer _current = ResolvedTokenizer.None;
    private long _nextCheck;
    private int _resolving;

    public IdrakTokenCounterService(IdrakModelLocator modelLocator, IdrakModelHost host, ILogger<IdrakTokenCounterService> logger)
    {
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _modelLocator.ModelsChanged += OnModelsChanged;
    }

    /// <inheritdoc />
    public event Action? EstimatesChanged;

    /// <inheritdoc />
    public TokenBudgetEstimate EstimateTokens(IReadOnlyList<string> texts)
    {
        ResolveInBackgroundWhenDue();
        ResolvedTokenizer current = _current;
        int limit = Math.Min(IdrakModelHost.ContextLength, current.ModelMax);
        if (texts is null || texts.Count == 0)
        {
            return new TokenBudgetEstimate(0, limit, current.Tokenizer is not null, current.ModelName);
        }

        if (current.Tokenizer is not { } tokenizer)
        {
            return TokenBudgetEstimator.Estimate(texts, limit, current.ModelName);
        }

        try
        {
            int total = texts.Where(t => !string.IsNullOrWhiteSpace(t)).Sum(t => tokenizer.Encode(t).Count + 4);
            return new TokenBudgetEstimate(total, limit, IsExactTokenizer: true, current.ModelName);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogDebug(ex, "Tokenizer encode failed; using the estimate.");
            return TokenBudgetEstimator.Estimate(texts, limit, current.ModelName);
        }
    }

    public void Dispose() => _modelLocator.ModelsChanged -= OnModelsChanged;

    private void OnModelsChanged() => Volatile.Write(ref _nextCheck, 0);

    private void ResolveInBackgroundWhenDue()
    {
        if (Environment.TickCount64 < Volatile.Read(ref _nextCheck) || Interlocked.Exchange(ref _resolving, 1) != 0)
        {
            return;
        }

        Volatile.Write(ref _nextCheck, Environment.TickCount64 + (long)CheckInterval.TotalMilliseconds);
        _ = Task.Run(() =>
        {
            bool changed = false;
            try
            {
                ResolvedTokenizer before = _current;
                ResolvedTokenizer resolved = Resolve(before);
                changed = !ReferenceEquals(before, resolved);
                _current = resolved;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(ex, "Could not find the chat model's tokenizer; keeping the last one.");
            }
            finally
            {
                Volatile.Write(ref _resolving, 0);
            }

            if (changed)
            {
                EstimatesChanged?.Invoke();
            }
        });
    }

    private ResolvedTokenizer Resolve(ResolvedTokenizer current)
    {
        DiscoveredIdrakModel? model = _modelLocator.FindChatModel();
        if (string.Equals(current.ModelPath, model?.Path, StringComparison.OrdinalIgnoreCase))
        {
            return current;
        }

        if (model is null)
        {
            return ResolvedTokenizer.None;
        }

        IPretrainedTokenizer? tokenizer = null;
        if (!model.IsGguf && Directory.Exists(model.Path))
        {
            try
            {
                IdrakPluginBootstrapper.EnsureRegistered(_logger);
                tokenizer = PretrainedTokenizers.TryLoad(model.Path);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(ex, "Could not load the tokenizer of {Model}; using the estimate.", model.Path);
            }
        }

        return new ResolvedTokenizer(model.Path, tokenizer, ReadMaxPositions(model), model.Name);
    }

    private sealed record ResolvedTokenizer(string? ModelPath, IPretrainedTokenizer? Tokenizer, int ModelMax, string? ModelName)
    {
        public static ResolvedTokenizer None { get; } = new(null, null, int.MaxValue, null);
    }

    private static int ReadMaxPositions(DiscoveredIdrakModel model)
    {
        try
        {
            string config = Path.Combine(model.Path, "config.json");
            if (File.Exists(config) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(config)) is System.Text.Json.Nodes.JsonObject json
                && ((int?)json["max_position_embeddings"] ?? (int?)json["n_positions"]) is int max and > 128)
            {
                return max;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            // Unreadable config: no cap from the model.
        }

        return int.MaxValue;
    }
}
