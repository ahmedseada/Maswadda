using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// The Workbench's model list and fetcher (<see cref="IIdrakModelCatalogPort"/>): lists every model found with the
/// policy's verdict, and downloads a Hugging Face repository through <see cref="IdrakModelDownloader"/>, refused when it is
/// over the current tier's download limit.
/// </summary>
public sealed class IdrakModelCatalogService : IIdrakModelCatalogPort
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelDownloader _downloader;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakModelCatalogService> _logger;

    public IdrakModelCatalogService(
        ISettingsService settingsService,
        IdrakModelLocator modelLocator,
        IdrakModelDownloader downloader,
        IOperationTracker operations,
        ILogger<IdrakModelCatalogService> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public Task<AiResult<IReadOnlyList<string>>> ListLocalModelsAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var tier = _settingsService.Current.ModelTier;
        IReadOnlyList<string> lines =
        [
            .. _modelLocator.DiscoverInstalledModels().Select(m =>
                $"[{m.Role}] {m.Name}"
                + (m.Parameters is > 0 ? $" ({AiGuidance.FormatParameters(m.Parameters.Value)})" : string.Empty)
                + (m.Rejection is not null ? $" — not used: {m.Rejection}"
                    : !ModelTierPolicy.IsWithinTier(m, tier) ? $" — over the {AiGuidance.TierLabel(tier)} tier"
                    : string.Empty)
                + $" — {m.Path}")
        ];
        return Task.FromResult(AiResult<IReadOnlyList<string>>.Ok(lines));
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> FetchModelAsync(string modelIdOrRepo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modelIdOrRepo))
        {
            return AiResult<string>.Fail("Enter a Hugging Face repository such as Qwen/Qwen2.5-Coder-0.5B.");
        }

        string repo = modelIdOrRepo.Trim();
        if (repo.Count(c => c == '/') != 1 || repo.Contains(' ', StringComparison.Ordinal))
        {
            return AiResult<string>.Fail($"'{repo}' is not a Hugging Face repository id (owner/name).");
        }

        using IOperationHandle op = _operations.Begin("Model download", repo, 0);
        try
        {
            AiResult<string> result = await _downloader.DownloadAsync(repo, repo, _settingsService.Current.ModelTier, null, op, ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                op.Complete(result.Message);
            }
            else
            {
                op.Fail(result.Message ?? "Download refused");
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            op.Fail("Download cancelled");
            return AiResult<string>.Fail($"The download of {repo} was cancelled.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogError(ex, "Model download failed for {Repo}.", repo);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail(AiGuidance.Failed($"Downloading {repo}", ex));
        }
    }
}
