using Idrak.Abstraction.Generation;
using Idrak.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Token budget counter backed by Idrak's <see cref="PretrainedTokenizers"/> when a local model folder
/// is installed, falling back cleanly to <see cref="TokenBudgetEstimator"/> (L1.06).
/// </summary>
public sealed class IdrakTokenCounterService : ITokenCounterPort
{
    private readonly IdrakModelLocator _modelLocator;
    private readonly ILogger<IdrakTokenCounterService> _logger;
    private readonly Lock _cacheLock = new();

    private string? _cachedModelPath;
    private IPretrainedTokenizer? _cachedTokenizer;
    private int _cachedContextLimit = TokenBudgetEstimator.DefaultContextLimit;
    private string? _cachedModelName;

    public IdrakTokenCounterService(
        IdrakModelLocator modelLocator,
        ILogger<IdrakTokenCounterService> logger)
    {
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public TokenBudgetEstimate EstimateTokens(IReadOnlyList<string> texts)
    {
        if (texts is null || texts.Count == 0)
        {
            return new TokenBudgetEstimate(0, _cachedContextLimit, IsExactTokenizer: false, _cachedModelName);
        }

        (IPretrainedTokenizer? tokenizer, int contextLimit, string? modelName) = ResolveTokenizer();
        if (tokenizer is null)
        {
            return TokenBudgetEstimator.Estimate(texts, contextLimit, modelName);
        }

        try
        {
            int total = 0;
            foreach (string text in texts)
            {
                if (!string.IsNullOrWhiteSpace(text))
                {
                    total += tokenizer.Encode(text).Count + 4;
                }
            }

            return new TokenBudgetEstimate(total, contextLimit, IsExactTokenizer: true, modelName);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Tokenizer encode failed; falling back to heuristic estimator.");
            return TokenBudgetEstimator.Estimate(texts, contextLimit, modelName);
        }
    }

    private (IPretrainedTokenizer? Tokenizer, int ContextLimit, string? ModelName) ResolveTokenizer()
    {
        DiscoveredIdrakModel? model = _modelLocator.FindChatModel() ?? _modelLocator.FindFimModel();
        if (model is null)
        {
            return (null, TokenBudgetEstimator.DefaultContextLimit, null);
        }

        lock (_cacheLock)
        {
            if (string.Equals(_cachedModelPath, model.Path, StringComparison.OrdinalIgnoreCase))
            {
                return (_cachedTokenizer, _cachedContextLimit, _cachedModelName);
            }

            _cachedModelPath = model.Path;
            _cachedModelName = model.Name;
            _cachedContextLimit = Math.Min(32768, IdrakModelLocator.ReadMaxPositions(model, TokenBudgetEstimator.DefaultContextLimit));
            _cachedTokenizer = null;

            if (!model.IsGguf && Directory.Exists(model.Path))
            {
                try
                {
                    IdrakPluginBootstrapper.EnsureRegistered(_logger);
                    _cachedTokenizer = PretrainedTokenizers.TryLoad(model.Path);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not load tokenizer from {ModelPath}; using estimator.", model.Path);
                    _cachedTokenizer = null;
                }
            }

            return (_cachedTokenizer, _cachedContextLimit, _cachedModelName);
        }
    }
}
